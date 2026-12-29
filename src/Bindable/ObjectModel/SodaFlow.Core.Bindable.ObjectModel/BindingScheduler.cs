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
///         An action that SodaFlow posts while no transaction is open goes to the
///         context as an item of its own.
///     </para>
///     <para>
///         An action can open a modal dialog, which runs a message loop until it
///         closes. The handlers of <c>ListenOn</c> that wait behind that action get
///         their values in the loop, before the values of later transactions. A
///         bindable value or a command that waits behind it shows its update after
///         the dialog closes.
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
    private static readonly SendOrPostCallback Callback =
        static state =>
        {
            Action? a = state as Action;
            a?.Invoke();
        };

    // Runs the actions that wait in the job below. See CloseBatch.
    private static readonly SendOrPostCallback RunWaitingActionsCallback =
        static _ =>
        {
            if (runningJob is { Actions: not null } job)
            {
                ThrowFailures(RunJob(job: job, actions: new Batch()));
            }
        };

    private static readonly Action NoAction = static () => { };

    // The job on the stack of this thread. A job is the run of one item of the context. A message loop
    // in an action, such as the loop of a modal dialog, runs a job inside that job. This is per thread
    // and not a field, because a job finds here only a job below it on its own stack.
    [ThreadStatic]
    private static RunningJob? runningJob;

    // The actions that the open transaction posted, and that transaction. Only a thread in a
    // transaction reads or writes these fields, and a transaction holds the lock of the full
    // process. Thus, they are usual fields.
    private Batch? batch;

    // The number of actions that the batch had when the context got it. See SendBatch.
    private int batchCountAtSend;

    private TransactionInternal? batchTransaction;

    // A batch that ran, for the next transaction to use. Thus, a transaction makes no batch and no
    // array. A thread in a transaction takes it, and the lock of the transactions puts those
    // threads in sequence. The binding thread gives a batch back after it ran, and a sender
    // gives back a batch that the context refused. A race between them only leaves a batch to the
    // collector. It never gives one batch to two transactions.
    private Batch? spareBatch;

    // A batch that grew past this capacity is not kept, thus a burst does not keep a large array.
    private const int SpareBatchCapacity = 64;

    // SodaFlow captures this with the context, because the two identify the binding thread in
    // different ways and one alone is not sufficient. It comes from the building thread.
    // Capture runs on the binding thread. A caller that supplies
    // a context of a different thread makes this identifier incorrect, and makes the test more
    // permissive. That is the direction with no risk.
    private readonly int bindingThreadId;

    private readonly SynchronizationContext context;

    // One delegate each for the life of this scheduler. Before, each batch made one.
    private readonly Action closeBatch;

    private readonly Action sendBatch;

    private readonly SendOrPostCallback runBatch;

    private readonly SendOrPostCallback runOpenBatch;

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
        this.closeBatch = this.CloseBatch;
        this.sendBatch = this.SendBatch;
        this.runBatch = this.RunBatch;
        this.runOpenBatch = this.RunOpenBatch;
    }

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
            this.context.Post(d: Callback, state: action);

            return;
        }

        if (!ReferenceEquals(objA: this.batchTransaction, objB: transaction))
        {
            this.batch = this.TakeSpareBatch();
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
            transaction.AfterLast(commit: this.sendBatch, discard: this.sendBatch);
        }

        // ReSharper disable once NullableWarningSuppressionIsUsed - The code above sets the batch with its transaction.
        this.batch!.Add(action);
    }

    private void RunBatch(object? state)
    {
        if (state is not Batch actions)
        {
            return;
        }

        List<ExceptionDispatchInfo>? failures = RunJob(job: runningJob ??= new RunningJob(), actions: actions);

        // The batch goes back to this scheduler before the throw.
        this.GiveBackBatch(actions);
        ThrowFailures(failures);
    }

    // The context can start a batch while its transaction still adds actions to it. The transaction is
    // then on a different thread, or an after-last action runs a message loop. The batch runs nothing
    // here, and the close posts it again. See CloseBatch.
    private void RunOpenBatch(object? state)
    {
        if (state is Batch actions && actions.TryStart())
        {
            this.RunBatch(actions);
        }
    }

    // Runs each action of one job, also after an action throws. The binding thread then gets each
    // change of the transaction. The caller throws the failures after that, as the contract on Post
    // requires.
    //
    // Where a job is below this one on the stack, an action of that job opened a message loop. The
    // actions of ListenOn that wait in it are from an earlier transaction. Thus, they run first, and
    // each handler gets its values in sequence. The refreshes of bindables stay in the job below. A
    // refresh gives the newest value of its bindable, thus it can run later. It must also run later. A
    // control can wait behind the loop for the change before it, such as the new list of a selected
    // item.
    //
    // This takes the waiting actions out of the job below. Thus, only the top job of the stack can
    // have waiting actions, and no list of the jobs below is necessary.
    private static List<ExceptionDispatchInfo>? RunJob(RunningJob job, Batch actions)
    {
        if (job.Actions is { } actionsBelow)
        {
            actions.InsertActionsThatWait(source: actionsBelow, start: job.Next);
            job.Actions = null;
        }

        // Where a job has one action, no action can wait behind it. Most jobs are of this kind, and a
        // write of the batch to the job costs a write barrier.
        if (actions.Count > 1)
        {
            job.Actions = actions;
        }

        List<ExceptionDispatchInfo>? failures = null;

        for (int i = 0; i < actions.Count; i++)
        {
            job.Next = i + 1;

            try
            {
                actions[i]();
            }
            catch (Exception e)
            {
                (failures ??= []).Add(ExceptionDispatchInfo.Capture(e));
            }
        }

        // The loop catches each throw, thus this needs no finally.
        job.Actions = null;

        return failures;
    }

    private static void ThrowFailures(List<ExceptionDispatchInfo>? failures)
    {
        if (failures == null)
        {
            return;
        }

        if (failures.Count == 1)
        {
            failures[0].Throw();
        }

        throw new AggregateException(failures.Select(static failure => failure.SourceException));
    }

    // Sends the batch of the open transaction to the context. ListenOn posts in an after-last action,
    // which can be behind this one. The batch must hold that post, thus it stays open until the
    // after-last actions that wait now ran.
    //
    // The context gets the batch now, and not at the close. A ListenOn with a post function that is
    // not this scheduler then keeps its place behind the bindables.
    private void SendBatch()
    {
        if (this.batch is not { } actions || this.batchTransaction is not { } transaction)
        {
            return;
        }

        if (!transaction.HasAfterLastActions)
        {
            this.ForgetBatch();
            this.PostBatch(callback: this.runBatch, actions: actions);

            return;
        }

        this.batchCountAtSend = actions.Count;
        actions.Open();

        try
        {
            this.PostBatch(callback: this.runOpenBatch, actions: actions);
        }
        catch
        {
            this.ForgetBatch();

            throw;
        }

        transaction.AfterLast(commit: this.closeBatch, discard: this.closeBatch);
    }

    // Closes a batch that the context has. An action that comes after this starts a new batch.
    private void CloseBatch()
    {
        if (this.batch is not { } actions)
        {
            return;
        }

        // The batch can run immediately after the close, thus this reads it before.
        bool hasNewActions = actions.Count > this.batchCountAtSend;
        this.ForgetBatch();

        if (actions.CloseAndTellIfSkipped())
        {
            this.PostBatch(callback: this.runBatch, actions: actions);

            return;
        }

        if (!hasNewActions)
        {
            return;
        }

        // A bindable of the batch can open a modal dialog. This item then runs the actions of
        // ListenOn in the loop of the dialog. Without it, they wait until the dialog closes, and one
        // of them can be the action that closes it. With no dialog, the item does nothing.
        try
        {
            this.context.Post(d: RunWaitingActionsCallback, state: null);
        }
        catch (Exception)
        {
            // The context accepted the batch, thus each action of it runs.
        }
    }

    private void ForgetBatch()
    {
        this.batch = null;
        this.batchTransaction = null;
    }

    private void PostBatch(SendOrPostCallback callback, Batch actions)
    {
        try
        {
            this.context.Post(d: callback, state: actions);
        }
        catch
        {
            // The context refused the batch, as a WinForms control does after its handle is gone. No
            // action of the batch runs. After a commit, no discard runs either. Thus, each bindable of
            // the batch keeps the flag of its posted refresh, and posts nothing at its next update.
            // The caller gets the exception of the Post, as before.
            TellEachDropped(actions: actions);
            this.GiveBackBatch(actions);

            throw;
        }
    }

    // Only a thread in a transaction calls this. See spareBatch.
    private Batch TakeSpareBatch()
    {
        Batch? spare = Volatile.Read(ref this.spareBatch);

        if (spare == null)
        {
            return new Batch();
        }

        Volatile.Write(location: ref this.spareBatch, value: null);

        return spare;
    }

    // A caller gives a batch back here when no action of it can run any more. See spareBatch.
    private void GiveBackBatch(Batch actions)
    {
        if (actions.Capacity <= SpareBatchCapacity && Volatile.Read(ref this.spareBatch) == null)
        {
            actions.Clear();
            Volatile.Write(location: ref this.spareBatch, value: actions);
        }
    }

    // Tells each bindable of an item that the context refused that its refresh does not run. A
    // bindable posts one delegate, and it is the target of that delegate. Each other action does
    // not run, and this tells nothing to its owner.
    private static void TellEachDropped(Batch actions)
    {
        for (int i = 0; i < actions.Count; i++)
        {
            if (actions[i].Target is IPostedRefresh postedRefresh)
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

    // The state of the job that is on the stack of a thread. Each thread keeps one, thus a job
    // allocates nothing.
    private sealed class RunningJob
    {
        // The batch that runs, where an action of ListenOn can wait in it. Null after a job in a message
        // loop took those actions. Thus, each later job in that loop reads only this field.
        internal Batch? Actions;

        // The index of the next action of that batch.
        internal int Next;
    }

    // The actions of one transaction. This is not a List<Action>, because the state of the batch then
    // needs a second object. This has the size of a List<Action>.
    private sealed class Batch
    {
        private const int Closed = 0;
        private const int IsOpen = 1;
        private const int Skipped = 2;

        private const int FirstCapacity = 4;

        private Action[] actions = new Action[FirstCapacity];

        // Closed, but where the context got the batch before its transaction added each action. Only the
        // run of such a batch reads this.
        private int state;

        internal int Capacity => this.actions.Length;

        internal int Count { get; private set; }

        internal Action this[int index] => this.actions[index];

        internal void Add(Action action)
        {
            if (this.Count == this.actions.Length)
            {
                this.Grow(this.Count + 1);
            }

            this.actions[this.Count] = action;
            this.Count++;
        }

        internal void Clear()
        {
            Array.Clear(array: this.actions, index: 0, length: this.Count);
            this.Count = 0;
        }

        // The post to the context gives this write to the binding thread.
        internal void Open() => this.state = IsOpen;

        // Closes the batch. Gives true where the context started the batch before that. This is a full
        // fence. Thus, a thread that finds the batch closed also finds each of its actions.
        internal bool CloseAndTellIfSkipped() =>
            Interlocked.Exchange(location1: ref this.state, value: Closed) == Skipped;

        // Gives true where the batch is complete. In the other condition, this tells the transaction to
        // post the batch again. See CloseAndTellIfSkipped.
        internal bool TryStart() =>
            Volatile.Read(ref this.state) == Closed
            || Interlocked.CompareExchange(location1: ref this.state, value: Skipped, comparand: IsOpen) == Closed;

        // Takes the actions of the source from the start index, but not the refreshes of bindables, and
        // puts them before the actions of this batch. In the source, NoAction replaces each one.
        internal void InsertActionsThatWait(Batch source, int start)
        {
            int waiting = 0;

            for (int i = start; i < source.Count; i++)
            {
                if (source.actions[i].Target is not IPostedRefresh)
                {
                    waiting++;
                }
            }

            if (waiting == 0)
            {
                return;
            }

            if (this.Count + waiting > this.actions.Length)
            {
                this.Grow(this.Count + waiting);
            }

            Array.Copy(
                sourceArray: this.actions,
                sourceIndex: 0,
                destinationArray: this.actions,
                destinationIndex: waiting,
                length: this.Count);

            this.Count += waiting;
            int next = 0;

            for (int i = start; i < source.Count; i++)
            {
                if (source.actions[i].Target is not IPostedRefresh)
                {
                    this.actions[next] = source.actions[i];
                    source.actions[i] = NoAction;
                    next++;
                }
            }
        }

        private void Grow(int needed) =>
            Array.Resize(
                array: ref this.actions,
                newSize: Math.Max(val1: this.actions.Length * 2, val2: needed));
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
