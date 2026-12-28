using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using JetBrains.Annotations;

namespace SodaFlow.Bindable.ObjectModel;

/// <summary>
///     Moves notifications to the thread that the binding engine needs.
/// </summary>
[PublicAPI]
public interface IBindingScheduler
{
    /// <summary>
    ///     Whether the calling thread is the one this scheduler posts to.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         This answer is an estimate. An implementation that cannot tell MUST
    ///         return <see langword="true" />. An incorrect <see langword="true" />
    ///         only gives up a diagnostic. An incorrect <see langword="false" />
    ///         throws on correct code. Answer <see langword="false" /> only when you
    ///         know that the thread is the incorrect one.
    ///     </para>
    ///     <para>
    ///         A scheduler that has no thread of its own runs work on the thread that
    ///         calls it.
    ///         Such a scheduler answers <see langword="true" /> in all conditions.
    ///     </para>
    /// </remarks>
    bool CheckAccess();

    /// <summary>
    ///     Puts <paramref name="action" /> in the queue for the binding thread. An
    ///     implementation MUST keep the first-in first-out sequence. It MUST NOT run
    ///     the action immediately while a transaction is open. It MUST run the action
    ///     of a transaction also when that transaction fails.
    /// </summary>
    /// <param name="action">The action to run.</param>
    /// <remarks>
    ///     <para>
    ///         An implementation MUST NOT wait for the action to complete. SodaFlow
    ///         calls this method in a transaction, and a wait for the binding thread
    ///         there can cause a deadlock. Put the action in the queue and return. Do
    ///         not send it and wait.
    ///     </para>
    ///     <para>
    ///         The post of a dispatcher is asynchronous, thus an implementation on a
    ///         message loop obeys this rule. A scheduler that you write yourself, or
    ///         one on a primitive that sends and waits, must be careful.
    ///     </para>
    ///     <para>
    ///         An implementation does not have to hold the action until the
    ///         transaction ends. A bindable value that runs its action before the
    ///         transaction ran its last actions reads its cell, and that read waits
    ///         for the transaction. The schedulers in this package hold the actions
    ///         of a transaction and send them together after its last actions.
    ///     </para>
    ///     <para>
    ///         An implementation that drops the actions of a transaction that fails
    ///         loses them. A bindable value posts a refresh again at its next update,
    ///         and that refresh shows the value of its cell. An action that is not a
    ///         refresh does not come again, such as the notification of a command that
    ///         a caller disposed. A dispatcher keeps each post. The schedulers in this
    ///         package run the actions of a transaction after it ends, also when it
    ///         fails.
    ///     </para>
    ///     <para>
    ///         An action can throw. A writable value posts the throw of a write that
    ///         failed, because a binding engine discards a throw from a setter. See
    ///         <see cref="IWritableBindableValue{T}" />. Let that throw out of the
    ///         action, as a dispatcher does. A scheduler that catches it and continues
    ///         hides the defect again.
    ///     </para>
    /// </remarks>
    void Post(Action action);
}

/// <summary>
///     Posts through a captured <see cref="SynchronizationContext" />. This works
///     with no change for WPF, which uses <c>DispatcherSynchronizationContext</c>,
///     and for Avalonia, which uses <c>AvaloniaSynchronizationContext</c>. The
///     <see cref="SynchronizationContext" /> must run items one at a time and not
///     in parallel. Its Post() method must not run the SendOrPostCallback delegate
///     directly, because that makes this scheduler re-entrant.
/// </summary>
/// <remarks>
///     <para>
///         All the actions that one transaction posts go to the context as one
///         item, in the sequence of the posts. Thus, the binding thread gets all the
///         changes of a transaction in one turn of its message loop, and no other
///         work runs between them. A control that gets two related values, such as
///         a list and its selected item, can then apply the two together.
///     </para>
///     <para>
///         One rule changes that sequence. A value that the view can write shows its
///         update after each value that the view can only read. Thus, a control gets
///         its new list before its new selected item, in either sequence of the
///         sends.
///     </para>
///     <para>
///         An action that SodaFlow posts while no transaction is open goes to the
///         context as an item of its own.
///     </para>
///     <para>
///         An action can open a modal dialog, which runs a message loop until the
///         user closes it. Each posted action behind it in the same item then runs
///         in that loop, before the items of later transactions. The updates of
///         bindable values behind it wait until the action returns.
///     </para>
///     <para>
///         The Post of a context can throw, as a WinForms control does after its
///         handle is gone. The exception then comes out of the code that sent, and
///         the actions of that item do not run. Each bindable value and command of
///         that item shows the next update of its cell when the context works
///         again.
///     </para>
/// </remarks>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public sealed class SynchronizationContextBindingScheduler : IBindingScheduler
{
    // The actions that the open transaction posted, and that transaction. Only a thread in a
    // transaction reads or writes these fields, and a transaction holds the lock of the full
    // process. Thus, they are usual fields.
    private List<Action>? batch;

    // True where the batch has only the refreshes of bindables, and no refresh of a read-only value
    // comes after one of a writable value. The batch then runs in the sequence of its posts.
    private bool batchIsPlain;
    private bool batchHasWritable;

    private TransactionInternal? batchTransaction;

    // SodaFlow captures this with the context, because the two identify the binding thread in
    // different ways and one alone is not sufficient. It comes from the building thread.
    // Capture runs on the binding thread. A caller that supplies
    // a context of a different thread makes this identifier incorrect, and makes the test more
    // permissive. That is the direction with no risk.
    private readonly int bindingThreadId;

    private readonly SynchronizationContext context;

    private const int FirstBatchCapacity = 4;

    // The five kinds of job, one delegate each for the life of this scheduler. Each kind has a callback
    // of its own, thus a batch needs no field for it.
    private readonly SendOrPostCallback runAction;
    private readonly SendOrPostCallback runRefresh;
    private readonly SendOrPostCallback runRefreshes;
    private readonly SendOrPostCallback runMixedBatch;
    private readonly SendOrPostCallback runQuestion;

    // The jobs on the stack of this thread. It is per thread and not a field, because a context can run
    // its items on more than one thread.
    [ThreadStatic]
    private static JobStack? currentJobs;

    // True while the item of runQuestion is in the queue. See Ask.
    private bool questionPosted;

    // True while the context gets the item of runQuestion.
    private bool postsQuestion;

    // One delegate each for the life of this scheduler. Before, each batch made one.
    private readonly Action sendBatch;
    private readonly Action sendBatchLast;

    /// <summary>
    ///     Creates an instance that posts through the given synchronization context.
    /// </summary>
    /// <param name="context">The context to post to. This is usually the UI thread.</param>
    /// <exception cref="ArgumentNullException"><paramref name="context" /> is null.</exception>
    /// <remarks>
    ///     The <see cref="SynchronizationContext" /> must run items one at a time and
    ///     not in parallel. Its Post() method must not run the SendOrPostCallback
    ///     delegate directly, because that makes this scheduler re-entrant.
    /// </remarks>
    public SynchronizationContextBindingScheduler(SynchronizationContext context)
    {
        this.context = context ?? throw new ArgumentNullException(nameof(context));
        this.bindingThreadId = Environment.CurrentManagedThreadId;
        this.sendBatch = this.SendBatch;
        this.sendBatchLast = this.SendBatchLast;
        this.runAction = this.RunAction;
        this.runRefresh = this.RunRefresh;
        this.runRefreshes = this.RunRefreshes;
        this.runMixedBatch = this.RunMixedBatch;
        this.runQuestion = this.RunQuestion;
    }

    /// <summary>
    ///     True where a write that comes now is the answer of a control to a refresh.
    ///     False where a message loop can have delivered it, because the user can
    ///     write in a dialog that a handler opened. Read this on the binding thread.
    /// </summary>
    // A message loop shows in two ways. WPF gives each loop and each job a new context. Thus, the context
    // of the start of the job shows that no loop runs. A context that makes no copies shows nothing. There,
    // a loop runs the question of the job before each input of the user. Where neither one tells, the
    // answer is false: a selection that a control clears does less harm than a text of the user that is lost.
    internal static bool IsAnswerOfAControl =>
        currentJobs is { Job: { IsRefresh: true } job }
        && ReferenceEquals(objA: job.Context, objB: SynchronizationContext.Current)
        && (job.HasOwnContext || job.QuestionWaits);

    private static JobStack Jobs => currentJobs ??= new JobStack();

    // ReSharper disable once InheritdocConsiderUsage
    /// <summary>
    ///     Whether the calling thread is the one this scheduler posts to.
    /// </summary>
    /// <remarks>
    ///     The answer is yes when the calling thread is the thread that made this
    ///     scheduler. The answer is also yes when the current context is the captured
    ///     context. A nested message loop, or a copy that carries a priority, can
    ///     supply a different context on the same thread. The method answers no only
    ///     when the two tests fail. See
    ///     <see cref="IBindingScheduler.CheckAccess()" />.
    /// </remarks>
    // This method compares the thread first, and that sequence is necessary. On .NET Framework, a
    // read of SynchronizationContext.Current goes through the execution context and is slow. This
    // test measured 13.0ns with the context first and 3.1ns with the thread first. That is most of
    // a checked read of a bindable value on that platform, which is 18.3ns against 6.4ns. On .NET 8,
    // the same change is 2.3ns against 1.3ns. BindableValueBenchmarks in SodaFlow.Benchmarks
    // supplies these numbers, and it runs on the two runtimes for this cause.
    public bool CheckAccess() =>
        Environment.CurrentManagedThreadId == this.bindingThreadId
        || ReferenceEquals(objA: SynchronizationContext.Current, objB: this.context);

    /// <summary>
    ///     Posts through the captured context.
    /// </summary>
    /// <param name="action">The action to run on the binding thread.</param>
    /// <exception cref="ArgumentNullException"><paramref name="action" /> is null.</exception>
    /// <remarks>
    ///     This method always posts and never sends, also when the caller is on the
    ///     binding thread. Thus, it obeys the contract on
    ///     <see cref="IBindingScheduler.Post" />.
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    public void Post(Action action)
    {
        ThrowHelper.ThrowIfNull(argument: action, paramName: nameof(action));

        TransactionInternal? transaction = TransactionInternal.GetCurrentTransaction();

        if (transaction == null)
        {
            this.context.Post(d: this.runAction, state: action);

            return;
        }

        this.AddToBatch(action: action, transaction: transaction);
        this.batchIsPlain = false;
    }

    /// <summary>
    ///     Posts the refresh of a bindable. A scheduler from outside this package
    ///     gets it as each other action.
    /// </summary>
    internal static void PostRefresh(
        IBindingScheduler scheduler,
        Action refresh,
        TransactionInternal? transaction,
        RefreshKind kind)
    {
        if (scheduler is not SynchronizationContextBindingScheduler batchScheduler)
        {
            scheduler.Post(refresh);

            return;
        }

        if (transaction == null)
        {
            batchScheduler.context.Post(d: batchScheduler.runRefresh, state: refresh);

            return;
        }

        batchScheduler.AddToBatch(action: refresh, transaction: transaction);

        batchScheduler.batchIsPlain &= kind != RefreshKind.ReadOnlyValue || !batchScheduler.batchHasWritable;
        batchScheduler.batchHasWritable |= kind == RefreshKind.WritableValue;
    }

    private void AddToBatch(Action action, TransactionInternal transaction)
    {
        if (!ReferenceEquals(objA: this.batchTransaction, objB: transaction))
        {
            // The first Add of an empty list gets an array of this size too, but in a slower step.
            this.batch = new List<Action>(FirstBatchCapacity);
            this.batchIsPlain = true;
            this.batchHasWritable = false;
            this.batchTransaction = transaction;

            // The batch goes to the context after the transaction sends all its updates, and
            // before the work that the transaction posts. That work runs in transactions of its
            // own, and their batches must come after this one. A transaction that stops does not
            // run its last actions, but it runs their discard actions. Thus, the discard sends the
            // batch then, as this scheduler sent each action before it made batches. An empty post
            // with a release did this before. Each post runs in a transaction of its own, which
            // runs the start hooks a second time.
            //
            // AfterLast and not Last. A posted action can read the outcome of the transaction, and
            // the outcome is known after each last action and each discard. A Last put the send
            // before some of those, in the sequence of the listeners. The binding thread can then
            // run the batch before the transaction knows that it failed.
            transaction.AfterLast(commit: this.sendBatchLast, discard: this.sendBatch);
        }

        // ReSharper disable once NullableWarningSuppressionIsUsed - The code above sets the batch with its transaction.
        this.batch!.Add(action);
    }

    private void RunAction(object? state)
    {
        if (state is Action action)
        {
            Jobs.Waiting.Enqueue(action);
            this.RunWaitingActions();
        }
    }

    // Where no job is on the stack, nothing waits.
    private void RunQuestion(object? state)
    {
        // A context that runs a post at once is not a message loop.
        if (this.postsQuestion)
        {
            this.postsQuestion = false;

            return;
        }

        this.questionPosted = false;
        this.RunWaitingActions();
    }

    private void RunWaitingActions()
    {
        List<ExceptionDispatchInfo>? failures = null;

        JobStack jobs = Jobs;
        EndJob(jobs: jobs, outer: this.StartJob(jobs: jobs, ownWaiting: 0, failures: ref failures));

        if (failures != null)
        {
            ThrowEach(failures);
        }
    }

    // Starts a job, and runs the waiting actions of the jobs below it. Gives the state of the job below.
    private Job StartJob(JobStack jobs, int ownWaiting, ref List<ExceptionDispatchInfo>? failures)
    {
        Job outer = jobs.Job;
        SynchronizationContext? current = SynchronizationContext.Current;

        // A copy that the job before did not have. An application can make WPF use one copy again, and the
        // context then shows nothing. The first job of a thread does not know that.
        jobs.Job = new Job
        {
            Context = current,
            HasOwnContext = jobs.LastContext != null
                && current?.GetType() == this.context.GetType()
                && !ReferenceEquals(objA: current, objB: this.context)
                && !ReferenceEquals(objA: current, objB: jobs.LastContext)
        };

        jobs.LastContext = current;

        while (jobs.Waiting.Count > ownWaiting)
        {
            Run(action: jobs.Waiting.Dequeue(), failures: ref failures);
        }

        return outer;
    }

    // The job below knows now that a message loop runs, and its question gives no answer after this.
    private static void EndJob(JobStack jobs, Job outer)
    {
        outer.QuestionWaits = false;
        jobs.Job = outer;
    }

    // Posts an item, the question, where a handler of this job can open a dialog and the job needs to know:
    // an action waits that must run in the dialog, or the context does not show a message loop.
    private void Ask(JobStack jobs, int count)
    {
        if (count < 2 || (jobs.Job.HasOwnContext && jobs.Waiting.Count == 0))
        {
            return;
        }

        if (!this.questionPosted)
        {
            this.postsQuestion = true;

            try
            {
                this.context.Post(d: this.runQuestion, state: null);
                this.questionPosted = this.postsQuestion;
            }
            catch (Exception)
            {
                // The context refused the item, as a WinForms control does after its handle is gone. The
                // batch must run, and it does not need the answer.
            }

            this.postsQuestion = false;
        }

        jobs.Job.QuestionWaits = this.questionPosted;
    }

    private void RunRefresh(object? state)
    {
        if (state is not Action refresh)
        {
            return;
        }

        List<ExceptionDispatchInfo>? failures = null;
        JobStack jobs = Jobs;
        Job outer = this.StartJob(jobs: jobs, ownWaiting: 0, failures: ref failures);

        jobs.Job.IsRefresh = true;
        Run(action: refresh, failures: ref failures);
        EndJob(jobs: jobs, outer: outer);

        if (failures != null)
        {
            ThrowEach(failures);
        }
    }

    // Runs each action of one item, also after an action throws. The binding thread then gets each
    // change of the transaction. The throw leaves the item after that, as the contract on Post
    // requires.
    private void RunRefreshes(object? state)
    {
        if (state is not List<Action> actions)
        {
            return;
        }

        List<ExceptionDispatchInfo>? failures = null;

        // The loop catches each throw, thus the state goes back on each path with no finally. The try is
        // here and not in Run, because a method with a try does not inline.
        JobStack jobs = Jobs;
        Job outer = this.StartJob(jobs: jobs, ownWaiting: 0, failures: ref failures);
        jobs.Job.IsRefresh = true;
        this.Ask(jobs: jobs, count: actions.Count);

        // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
        for (int i = 0; i < actions.Count; i++)
        {
            try
            {
                actions[i]();
            }
            catch (Exception e)
            {
                (failures ??= []).Add(ExceptionDispatchInfo.Capture(e));
            }
        }

        EndJob(jobs: jobs, outer: outer);

        if (failures != null)
        {
            ThrowEach(failures);
        }
    }

    // As RunRefreshes, for a batch that also has other actions, or that has the refresh of a read-only
    // value after one of a writable value.
    //
    // A control answers a new list with a write of its selected item, where the new list does not
    // hold the item that it has. A control also refuses a selected item that its list does not hold,
    // and writes null. Thus, the list comes first. The first pass runs the actions before the first
    // refresh of a writable value, and each refresh of a read-only value. The second pass runs the
    // others. Each action then finds at least the refreshes that came before it in the sequence of
    // the posts.
    private void RunMixedBatch(object? state)
    {
        if (state is not List<Action> actions)
        {
            return;
        }

        List<ExceptionDispatchInfo>? failures = null;
        int firstWritable = actions.Count;
        int ownWaiting = 0;
        JobStack jobs = Jobs;

        // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
        for (int i = 0; i < actions.Count; i++)
        {
            if (actions[i].Target is not IPostedRefresh)
            {
                jobs.Waiting.Enqueue(actions[i]);
                ownWaiting++;
            }
        }

        Job outer = this.StartJob(jobs: jobs, ownWaiting: ownWaiting, failures: ref failures);
        this.Ask(jobs: jobs, count: actions.Count);

        for (int i = 0; i < actions.Count; i++)
        {
            Action action = actions[i];

            if (firstWritable == actions.Count && action.Target is IWritableRefresh)
            {
                firstWritable = i;
            }

            if (i < firstWritable || action.Target is IReadOnlyRefresh)
            {
                RunMixed(jobs: jobs, action: action, failures: ref failures);
            }
        }

        for (int i = firstWritable; i < actions.Count; i++)
        {
            if (actions[i].Target is not IReadOnlyRefresh)
            {
                RunMixed(jobs: jobs, action: actions[i], failures: ref failures);
            }
        }

        EndJob(jobs: jobs, outer: outer);

        if (failures != null)
        {
            ThrowEach(failures);
        }
    }

    private static void RunMixed(JobStack jobs, Action action, ref List<ExceptionDispatchInfo>? failures)
    {
        if (action.Target is IPostedRefresh)
        {
            jobs.Job.IsRefresh = true;
            Run(action: action, failures: ref failures);
            jobs.Job.IsRefresh = false;
        }
        else if (jobs.Waiting.Count > 0)
        {
            // The first one that waits is this action. Nothing waits where a job inside a refresh of this
            // batch ran before, because that job ran each waiting action.
            Run(action: jobs.Waiting.Dequeue(), failures: ref failures);
        }
    }

    private static void ThrowEach(List<ExceptionDispatchInfo> failures)
    {
        if (failures.Count == 1)
        {
            failures[0].Throw();
        }

        throw new AggregateException(failures.Select(static failure => failure.SourceException));
    }

    private static void Run(Action action, ref List<ExceptionDispatchInfo>? failures)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            (failures ??= []).Add(ExceptionDispatchInfo.Capture(e));
        }
    }

    // ListenOn posts in an after-last action too, and it can be behind this one. The batch goes to
    // the end of the queue one time, thus it takes the actions of ListenOn also. One time only,
    // because the batch of a second scheduler does the same.
    private void SendBatchLast()
    {
        if (this.batchTransaction is { HasAfterLastActions: true } transaction)
        {
            transaction.AfterLast(commit: this.sendBatch, discard: this.sendBatch);
        }
        else
        {
            this.SendBatch();
        }
    }

    // Sends the batch of the open transaction to the context. The transaction can call this two
    // times, from its last actions and from the release of its post. Only the first call sends.
    private void SendBatch()
    {
        List<Action>? actions = this.batch;
        bool isPlain = this.batchIsPlain;
        this.batch = null;
        this.batchTransaction = null;

        if (actions == null)
        {
            return;
        }

        try
        {
            this.context.Post(d: isPlain ? this.runRefreshes : this.runMixedBatch, state: actions);
        }
        catch
        {
            // The context refused the batch, as a WinForms control does after its handle is gone. No
            // action of the batch runs. After a commit, no discard runs either. Thus, each bindable of
            // the batch keeps the flag of its posted refresh, and posts nothing at its next update.
            // The caller gets the exception of the Post, as before.
            TellEachDropped(actions: actions);

            throw;
        }
    }

    // Tells each bindable of an item that the context refused that its refresh does not run. A
    // bindable posts one delegate, and it is the target of that delegate. Each other action does
    // not run, and this tells nothing to its owner.
    private static void TellEachDropped(List<Action> actions)
    {
        foreach (Action action in actions)
        {
            if (action.Target is IPostedRefresh postedRefresh)
            {
                postedRefresh.Dropped();
            }
        }
    }

    /// <summary>Captures the synchronization context of the current thread.</summary>
    /// <exception cref="InvalidOperationException">This thread has no context.</exception>
    public static SynchronizationContextBindingScheduler Capture()
    {
        SynchronizationContext? context = SynchronizationContext.Current;

        if (context == null)
        {
            throw new InvalidOperationException(
                "No SynchronizationContext is installed on the current thread. Capture the scheduler "
                + "from the UI thread, or supply an explicit IBindingScheduler.");
        }

        return new SynchronizationContextBindingScheduler(context);
    }

    // A handler can open a dialog, whose message loop runs a job inside a job.
    private sealed class JobStack
    {
        // The actions of the jobs on the stack that did not start and that are no refreshes, in the
        // sequence of the posts. A job inside a job runs them first, thus a handler of ListenOn gets its
        // values in the sequence of the transactions. The refreshes wait for the action that opened the
        // dialog. A control can get its selected item before its list if they do not (B163).
        internal readonly Queue<Action> Waiting = new();

        /// <summary>The innermost job.</summary>
        internal Job Job;

        internal SynchronizationContext? LastContext;
    }

    /// <summary>What <see cref="IsAnswerOfAControl" /> reads.</summary>
    private struct Job
    {
        internal SynchronizationContext? Context;
        internal bool HasOwnContext;
        internal bool IsRefresh;
        internal bool QuestionWaits;
    }
}

/// <summary>
///     Runs all work on the calling thread. Use this in a unit test, where a
///     notification must be visible immediately and there is no UI thread.
/// </summary>
/// <remarks>
///     This scheduler runs work on the calling thread, but not while a transaction
///     is open. <see cref="IBindingScheduler.Post" /> does not let an action run in
///     a transaction. An action that a transaction posts runs after that
///     transaction ends, and before the <c>Send</c> that made it returns. A
///     <c>Send</c> in a handler that this scheduler runs is different. Its action
///     waits for the end of that handler, as on a dispatcher, and runs before the
///     first <c>Send</c> returns.
/// </remarks>
// A scheduler that always runs on the calling thread raises PropertyChanged in the transaction,
// because SodaFlow calls the source-changed handlers from a listener callback. A handler can then
// come back into the graph. A scheduler on a dispatcher cannot do that. Thus, a test scheduler
// that can do it tests a sequence that the true scheduler never makes.
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public sealed class ImmediateBindingScheduler : IBindingScheduler
{
    /// <summary>The one instance. The instance holds no state.</summary>
    public static readonly ImmediateBindingScheduler Instance = new();

    // True while an action of this scheduler runs on this thread. A post from that action goes to
    // `waiting`, and the run that is on the stack runs it after the action. Thus, a chain of
    // notifications, where each handler sends, does not nest. Before, each notification ran in
    // the transaction of the send before it, one level deeper, and at 32 levels the core refused
    // the next transaction.
    //
    // The state is per thread, because this scheduler runs each action on the thread that posts
    // it. One queue for each thread keeps each action on its thread, and needs no lock.
    [ThreadStatic]
    private static bool running;

    // The posts that wait for the action that runs now, in the sequence of the posts. The run
    // makes the queue at the first such post, and sets it to null at its end, on each path. Thus,
    // a thread keeps no queue between runs.
    [ThreadStatic]
    private static Queue<Action>? waiting;

    private ImmediateBindingScheduler()
    {
    }

    // ReSharper disable once InheritdocConsiderUsage
    /// <remarks>
    ///     This is always true. The scheduler runs work on the thread that supplies
    ///     it. Thus, each thread is its binding thread and no answer can be incorrect.
    /// </remarks>
    public bool CheckAccess() => true;

    /// <summary>
    ///     Runs the action on the calling thread, with no transaction open. When a
    ///     transaction is open, the action runs after that transaction ends.
    /// </summary>
    /// <param name="action">The action to run.</param>
    /// <exception cref="ArgumentNullException"><paramref name="action" /> is null.</exception>
    /// <remarks>
    ///     <para>
    ///         The action of a transaction runs also when that transaction fails, as a
    ///         post to a dispatcher does.
    ///     </para>
    ///     <para>
    ///         When no transaction is open, the action runs immediately. This scheduler
    ///         does not open a transaction for the action. Thus, a send from the action
    ///         goes into a transaction of its own, as it does on a dispatcher.
    ///     </para>
    ///     <para>
    ///         A post while an action of this scheduler runs on this thread waits for
    ///         the end of that action. A post to a dispatcher also waits for the end of
    ///         the action that runs. Thus, the notification of a send in a handler comes after
    ///         that handler returns, and not before that send returns. The first action
    ///         runs each action that waits, in sequence, before it returns.
    ///     </para>
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    public void Post(Action action)
    {
        ThrowHelper.ThrowIfNull(argument: action, paramName: nameof(action));

        if (running)
        {
            (waiting ??= new Queue<Action>()).Enqueue(action);

            return;
        }

        // The action runs on this thread with no transaction open, also when a transaction fails. The
        // post queue of a transaction discards its actions at a failure, and a bindable value then
        // kept its refresh flag set and did not refresh again. A transaction around the action holds
        // the lock while a handler runs, and puts each send of the handler into one transaction.
        TransactionInternal.AfterReleaseImpl(() => RunWithTheWaitingActions(action));
    }

    // Runs the action, and then each action that a post added to the queue while this run was on
    // the stack. Each action runs at the depth of the first one. A throw does not stop the actions
    // after it.
    private static void RunWithTheWaitingActions(Action action)
    {
        List<Exception>? failures = null;

        running = true;

        try
        {
            Run(action: action, failures: ref failures);

            while (waiting is { Count: > 0 } queue)
            {
                Run(action: queue.Dequeue(), failures: ref failures);
            }
        }
        finally
        {
            waiting = null;
            running = false;
        }

        if (failures is null)
        {
            return;
        }

        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }

        throw new AggregateException(failures);
    }

    private static void Run(Action action, ref List<Exception>? failures)
    {
        try
        {
            action();
        }
        catch (Exception failure)
        {
            (failures ??= []).Add(failure);
        }
    }
}

/// <summary>The schedulers that this package gives.</summary>
/// <remarks>
///     No scheduler applies to the full process, and a bindable never selects one
///     for itself.
///     Give one to the factory at the construction of the application, such as
///     <see cref="SynchronizationContextBindingScheduler.Capture" /> on the UI
///     thread, and give that factory to each view model. Thus, the thread that
///     builds a view model does not change the thread that its notifications go
///     to.
/// </remarks>
[PublicAPI]
public static class BindingScheduler
{
    /// <summary>A scheduler for a test and for a host with no UI.</summary>
    public static IBindingScheduler Immediate => ImmediateBindingScheduler.Instance;
}
