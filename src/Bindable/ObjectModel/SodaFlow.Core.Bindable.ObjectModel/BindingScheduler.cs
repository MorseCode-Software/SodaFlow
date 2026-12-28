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
///         user closes it. The actions behind it in the same item then run in that
///         loop, before the actions of each later transaction.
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
    private const int LargestKeptScratch = 1024;

    // The five kinds of job, one delegate each for the life of this scheduler. Each kind has a callback
    // of its own, thus a batch needs no field for it.
    private readonly SendOrPostCallback runAction;
    private readonly SendOrPostCallback runRefresh;
    private readonly SendOrPostCallback runRefreshes;
    private readonly SendOrPostCallback runMixedBatch;
    private readonly SendOrPostCallback runQuestion;

    // The batch that runs, and the index of its first action that did not start. A handler can open a
    // dialog, whose message loop runs jobs inside this one. Such a job finds here the older actions,
    // and runs them first. Only the binding thread touches these fields and those below.
    private List<Action>? runningBatch;
    private int nextAction;

    // The writes that stayed out in a refresh with nothing behind it. See Hold.
    private List<(object Owner, Action Send)>? heldWrites;

    // True while the item of runQuestion is in the queue. See AskForAMessageLoop.
    private bool questionPosted;

    // The scratch of PutReadOnlyFirst. It is empty between two calls.
    private List<Action> writableAndOther = [];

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
    ///     True while the binding thread runs the refresh of a bindable. It is false
    ///     in each other action, such as a handler of <c>ListenOn</c>: a handler can
    ///     open a dialog, and the user writes values in it. It is also false in a
    ///     refresh after a job ran inside it, because a dialog is open then. Read
    ///     this on the binding thread.
    /// </summary>
    internal bool IsRefreshing { get; private set; }

    /// <summary>
    ///     True in a refresh with nothing behind it in its item. A write that stays
    ///     out goes to <see cref="Hold" /> then.
    /// </summary>
    // An item with more actions posts a question at its start. A message loop runs that question before
    // each input of the user, and IsRefreshing is false after it. Thus, a write before it is the answer
    // of a control.
    internal bool HoldsWrites => this.runningBatch is not { Count: > 1 };

    /// <summary>
    ///     Keeps a write until it is known if a control or the user made it.
    /// </summary>
    // The value has an update on its way, in a job of its own. Where a message loop delivered the write,
    // that loop runs that job inside this refresh, and each job sends the held writes first. Where a
    // control made the write, the refresh ends first, and its end drops the write.
    internal void Hold(object owner, Action send) => (this.heldWrites ??= []).Add((owner, send));

    /// <summary>
    ///     Drops the held writes of a value that sends a newer write now.
    /// </summary>
    internal void DropHeld(object owner)
    {
        if (this.heldWrites is not { } writes)
        {
            return;
        }

        for (int i = writes.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(objA: writes[i].Owner, objB: owner))
            {
                writes.RemoveAt(i);
            }
        }
    }

    // A job on the stack that can have actions behind it, or a refresh whose state a new job must end.
    private bool IsInJob => this.runningBatch != null || this.IsRefreshing;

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
        if (state is not Action action)
        {
            return;
        }

        if (this.IsInJob)
        {
            this.RunEach([action]);

            return;
        }

        action();
    }

    private void RunRefresh(object? state)
    {
        if (state is not Action action)
        {
            return;
        }

        if (this.IsInJob)
        {
            this.RunEach([action]);

            return;
        }

        this.IsRefreshing = true;

        try
        {
            action();
        }
        finally
        {
            this.IsRefreshing = false;
            this.heldWrites = null;
        }
    }

    // Runs each action of one item, also after an action throws. The binding thread then gets each
    // change of the transaction. The throw leaves the item after that, as the contract on Post
    // requires. RunEach does the same for each batch. This loop is for a batch of refreshes, which is
    // the usual one, and it tests no action.
    private void RunRefreshes(object? state)
    {
        if (state is not List<Action> actions)
        {
            return;
        }

        if (this.IsInJob)
        {
            this.RunEach(actions);

            return;
        }

        List<ExceptionDispatchInfo>? failures = null;

        // The loop catches each throw, thus the state goes back on each path with no finally. The try is
        // here and not in Run, because a method with a try does not inline.
        this.IsRefreshing = true;
        this.runningBatch = actions;
        this.AskForAMessageLoop(actions);

        for (this.nextAction = 0; this.nextAction < actions.Count;)
        {
            try
            {
                actions[this.nextAction++]();
            }
            catch (Exception e)
            {
                (failures ??= []).Add(ExceptionDispatchInfo.Capture(e));
            }
        }

        this.runningBatch = null;
        this.IsRefreshing = false;
        this.heldWrites = null;

        if (failures != null)
        {
            ThrowEach(failures);
        }
    }

    // As RunRefreshes, for a batch that also has other actions, or that has the refresh of a read-only
    // value after one of a writable value.
    private void RunMixedBatch(object? state)
    {
        if (state is not List<Action> actions)
        {
            return;
        }

        this.PutReadOnlyFirst(actions);
        this.RunEach(actions);
    }

    // Moves each refresh of a read-only value before the first refresh of a writable value. The other
    // actions keep their sequence. Each action then finds at least the refreshes that came before it
    // in the sequence of the posts.
    //
    // A control answers a new list with a write of its selected item, where the new list does not
    // hold the item that it has. A control also refuses a selected item that its list does not hold,
    // and writes null. Thus, the list comes first.
    private void PutReadOnlyFirst(List<Action> actions)
    {
        int next = actions.FindIndex(static action => action.Target is IWritableRefresh);

        if (next < 0)
        {
            return;
        }

        for (int i = next; i < actions.Count; i++)
        {
            Action action = actions[i];

            if (action.Target is IReadOnlyRefresh)
            {
                actions[next++] = action;
            }
            else
            {
                this.writableAndOther.Add(action);
            }
        }

        foreach (Action action in this.writableAndOther)
        {
            actions[next++] = action;
        }

        this.writableAndOther.Clear();

        if (this.writableAndOther.Capacity > LargestKeptScratch)
        {
            this.writableAndOther = [];
        }
    }

    // Posts an item that finds a message loop, where actions wait behind the one that runs. A dialog
    // that an action opens then runs those actions at once, before the user writes. Without this item,
    // they wait until a different job comes.
    private void AskForAMessageLoop(List<Action> actions)
    {
        if (actions.Count < 2 || this.questionPosted)
        {
            return;
        }

        this.questionPosted = true;

        try
        {
            this.context.Post(d: this.runQuestion, state: null);
        }
        catch (Exception)
        {
            // The context refused the item, as a WinForms control does after its handle is gone. The
            // batch must run, and it does not need the answer.
            this.questionPosted = false;
        }
    }

    // Does nothing where no job is on the stack, which is the usual condition.
    private void RunQuestion(object? state)
    {
        this.questionPosted = false;

        if (this.IsInJob)
        {
            this.RunEach([]);
        }
    }

    // Runs a batch of any actions. Where a job is on the stack, a message loop runs in its action,
    // because a dialog is open. The rest of the batch of that job is older than this one. Thus,
    // it runs here first, and does not wait until the dialog closes. The held writes are older too.
    private void RunEach(List<Action> actions)
    {
        List<ExceptionDispatchInfo>? failures = null;
        List<Action>? outerBatch = this.runningBatch;

        if (outerBatch != null)
        {
            actions.InsertRange(
                index: 0,
                collection: outerBatch.GetRange(index: this.nextAction, count: outerBatch.Count - this.nextAction));
        }

        if (this.heldWrites != null)
        {
            actions.InsertRange(index: 0, collection: this.heldWrites.ConvertAll(static heldWrite => heldWrite.Send));
            this.heldWrites = null;
        }

        this.runningBatch = actions;
        this.AskForAMessageLoop(actions);

        for (this.nextAction = 0; this.nextAction < actions.Count;)
        {
            Action action = actions[this.nextAction++];

            this.IsRefreshing = action.Target is IPostedRefresh;
            Run(action: action, failures: ref failures);
        }

        this.IsRefreshing = false;
        this.heldWrites = null;
        this.runningBatch = outerBatch;
        this.nextAction = outerBatch?.Count ?? 0;

        if (failures != null)
        {
            ThrowEach(failures);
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
