using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     Manages transactions.
/// </summary>
internal sealed class TransactionInternal
{
    // These fields use [ThreadStatic] and not ThreadLocal<T>. Almost all public entry points
    // read them. A thread-static field is a TLS access with no table, but ThreadLocal<T>.Value uses a
    // generic slot table. This code does not use the other members of ThreadLocal, which are
    // Values, IsValueCreated, value factories, and disposal. Thus, the two are equivalent here.
    [ThreadStatic] private static TransactionInternal? localTransaction;

    [ThreadStatic] private static bool runningOnStartHooks;

    /// <summary>
    ///     The largest number of steps of one chain of deferred work that a
    ///     transaction runs when it closes. The drain counts the depth of the
    ///     splits, and the generations of the posts. The items of one split are at
    ///     a depth one more than the transaction that split them. The posts that
    ///     one generation makes are the next generation.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A value that goes back to its own source through a split goes one
    ///         depth more each time. A posted action that posts makes one more
    ///         generation each time. With nothing to stop it, the drain in
    ///         <see cref="Close" /> does not end. The thread that closed the
    ///         transaction stays in it, and nothing throws. When one of the two
    ///         counts is at this limit, the drain stops and throws
    ///         <see cref="DeferredChainLimitException" />.
    ///     </para>
    ///     <para>
    ///         The limit is on the depth of the chain and not on the number of
    ///         deferred transactions. A split of one list of a million items is a
    ///         million transactions at one depth. The chains below two items of a
    ///         split each have their own depth.
    ///     </para>
    ///     <para>
    ///         The depth starts again at each post, because a post runs only after
    ///         each split of the transaction that made it. The posts wait for the
    ///         chain of splits, thus one count for the two kinds is not the product
    ///         of the two depths.
    ///     </para>
    ///     <para>
    ///         The number is a decision and not a measurement. A chain with no end
    ///         fails in a short time. A chain that has an end after more steps than
    ///         this fails also.
    ///     </para>
    /// </remarks>
    internal const int DeferredChainLimit = 100_000;

    /// <summary>
    ///     The largest depth of the after-release runs on one thread. At this
    ///     depth, a new root transaction throws
    ///     <see cref="DeferredChainLimitException" /> before its body runs.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         An after-release action, such as the release of a post, runs after
    ///         the lock is free and can open a transaction. The after-release work of
    ///         that transaction runs in the action, before the transaction
    ///         returns. Thus, a release that posts again on each failure goes one
    ///         level deeper on the stack each time. With no limit, a chain of about
    ///         2,000 levels fills a stack of 1 MB, and the process ends.
    ///     </para>
    ///     <para>
    ///         The limit refuses the next transaction, and it drops no work that is
    ///         in a queue. A post that it refuses does not run its action or its
    ///         release, and its caller gets the exception. Each release in a queue
    ///         runs.
    ///     </para>
    ///     <para>
    ///         The number is a decision and not a measurement. Most of the library
    ///         nests two levels at most, and a retry from a timer starts again at no
    ///         depth. The pipeline of MapAsync nests one level for each call of
    ///         Execute before the first await of an operation. At this limit, it does
    ///         that work on the thread pool. See
    ///         <see cref="IsAtTheAfterReleaseDepthLimit" />.
    ///     </para>
    /// </remarks>
    internal const int AfterReleaseDepthLimit = 32;

    // A coarse lock. SodaFlow holds it for the complete transaction.
    //
    // The library gives one transaction at a time across the process. This is a guarantee and not
    // an accident of the implementation. It makes a transaction atomic across threads and keeps
    // the sequence of updates the same on each run. Thus, a caller needs no synchronization. A
    // smaller lock, or many locks, changes the threading behavior of the library, also if
    // that looks like a good correction for contention. The remarks on the public
    // SodaFlow.Transaction class give the guarantee and its results.
    private static readonly object TransactionLock = new();

    // Each change replaces the array, and no change writes into it. RunStartHooks reads the field
    // one time and runs that array. Thus, a hook that adds or removes a hook changes the next
    // transaction, and not the current run. Each write holds TransactionLock.
    private static Action[] onStartHooks = [];

    // The actions that AfterReleaseImpl holds until the lock is free. Only the thread that holds
    // TransactionLock reads or writes this, thus the lock guards it. A field on each transaction
    // cost eight bytes for each transaction. A thread-static list cost a TLS access for each
    // transaction, and on .NET Framework that measured more than the eight bytes.
    private static List<Action>? afterReleaseQueue;

    // The work that a failed transaction leaves, which AfterFailureImpl holds. Only the discard of a
    // failed transaction adds to it, and the thread that holds TransactionLock runs each discard.
    // Thus, the lock guards it, as it guards afterReleaseQueue. A root takes it in Apply, and a
    // child in the Close of its root, before the next posted action. See RunAfterFailure.
    private static List<IAfterFailure>? afterFailureQueue;

    // The sample list that the sample phase runs, or null. A sample that throws stops that run. The
    // discard of the failure then gives each sample in the list to its action, also the samples that
    // ran. Each action uses its own state to find if it ran. See ISampleAction.Discard. Only the
    // thread that holds TransactionLock reads or writes this, as with afterFailureQueue.
    private static SpillList<SampleEntry>? samplesInRun;

    // The depth of the after-release runs on this thread. See AfterReleaseDepthLimit.
    [ThreadStatic] private static int afterReleaseDepth;

    // An empty stack of open rounds for the next drain on this thread. A drain that nests its
    // splits takes it, and gives it back at its end. Thus, only the first such drain on a thread
    // allocates a stack. A drain that takes it leaves null here, thus two drains never share one.
    [ThreadStatic] private static Stack<OpenRound>? spareOpenRounds;

    // The number of threads that are in an after-release run. A new root transaction reads the
    // thread-static depth only where this is not zero. Thus, the usual transaction reads one static
    // field and no TLS, which costs more on .NET Framework. A thread in a run counts itself before
    // it runs an action, thus it always sees its own count.
    private static int threadsInAfterRelease;

    // The largest queue that a transaction gives back as a spare. A spare stays alive for the
    // life of the process, thus a queue that a large transaction made must not stay. Above this
    // size, the entries of a transaction cost more than its queue, and a new queue is a small part
    // of that cost. A queue doubles from four entries, thus a queue can have this size.
    private const int SpareCapacity = 64;

    // The largest number of entries in the list or the queue of a transaction. The entries after
    // it go to the overflow of that list or queue, which keeps them in arrays that do not copy. A
    // list or a queue doubles into a new array and copies. Above about 85,000 bytes, that array
    // goes on the large object heap, and enough of them start a collection of generation 2. An
    // array of this many entries of the largest type, LastEntry, is 48 KB. Thus, no queue of a
    // transaction puts an array on the large object heap. A small transaction does not use an
    // overflow, and its path stays as before.
    internal const int LargestQueue = 2048;

    // An empty queue of each type from a transaction that committed. Each send uses the send
    // queue and the last queue. A graph that a transaction builds uses the targets, and a lazy
    // hold or a lazy sample uses the sample queue. The batch of a binding scheduler and the start
    // of a MapAsync item use the after-last queue. Before, each transaction made its queues again.
    // A transaction takes a spare at its first use and sets the field here to null. A transaction gives a queue back
    // only after it sets its own field to null. Thus, a queue has one owner at a time, and no
    // code keeps a reference to a queue after it goes back. A child, or a transaction that a start
    // hook opens, finds null here while a different transaction holds the spare, and makes its
    // own queue. Only the thread that holds TransactionLock reads or writes these, thus the lock
    // guards them, as it guards afterReleaseQueue. See GiveBackQueues.
    private static List<SendEntry>? spareSendQueue;
    private static SpillQueue<LastEntry>? spareLastQueue;
    private static SpillQueue<LastEntry>? spareAfterLastQueue;
    private static SpillList<SampleEntry>? spareSampleQueue;
    private static SpillList<Node.Target>? spareTargets;

    // The link actions of the transaction that closes, in the sequence that the transaction queued
    // them. Only the thread that holds TransactionLock reads or writes this list, as with the spares
    // above. Thus, a transaction carries no field for it. Each transaction starts and ends with an
    // empty list.
    private static readonly List<LinkEntry> LinkActions = [];

    // The last id given. Only the thread that holds the transaction lock changes it.
    private static long lastId;

    private static readonly EntryPriorityQueue PrioritizedQueue = new();

    // The message of a send that the transaction refuses before its last phase. See RefusesSend.
    private const string SendInACallback =
        "Send may not be called inside a callback, such as a listener or the function of Map. To send from there, "
        + "call Transaction.Post (Transaction.post in F#), which sends after this transaction, or compute the value "
        + "in the graph.";

    // The message of the throw in the last phase. See Phase.LastPhase.
    internal const string LastPhaseReadsNoValue =
        "The last phase of a transaction reads no value. It only commits and publishes the values that the drain "
        + "computed. Thus, a last action or an after-last action must not send, queue a sample, or force the first "
        + "value of a cell.";

    private readonly bool hasParentTransaction;
    internal int InCallback;

    // The actions that run after the last actions. Only the scheduler of a binding uses this today,
    // to send its posts after the outcome of the transaction is known.
    private SpillQueue<LastEntry>? afterLastQueue;

    // The throws that came after the commit. The commit starts after the link actions ran. A last
    // action and an after-last action run after that point. A posted and a split action each run in
    // a transaction of their own, after this transaction committed. Thus, a throw from one of them
    // does not stop the others and does not fail this transaction. The throws come out together
    // after the drain.
    //
    // This is a field and not a local of Close. Thus, the catches of Close read no local, and Close
    // compiles as it did before it kept these throws.
    private List<Exception>? deferredFailures;

    private bool isElevated;

    private SpillQueue<LastEntry>? lastQueue;
    private bool obtainedLock;

    // SodaFlow allocates this at the first read of Outcome. A transaction that no code asks about
    // allocates nothing for it.
    private TransactionOutcome? outcome;

    // The phase of this transaction. See Phase.
    private Phase phase;

    // The posted actions that this transaction runs when it closes, and the splits below with
    // them. A posted action and a split item each run in a child of the transaction that closes.
    // The child gets the two queues of that transaction, and no queue of its own. Thus, the work
    // that a child defers is at the end of each queue, after the count at the start of the child.
    // A child that fails removes nothing itself. The transaction removes each entry after that
    // count, and runs the release of each post that it removes. See ExecuteInNewTransaction.
    //
    // Before, a child that failed left its posts and its splits in these queues, and they ran.
    // The first transaction always dropped the work that it deferred, thus the two paths did not
    // agree.
    private Queue<PostEntry>? postQueue;

    // The nodes whose rank changed while they had entries in the queue. See CheckRegen.
    private List<Node>? rerankNodes;

    private SpillList<SampleEntry>? sampleQueue;

    // SodaFlow allocates all of these on first use and not in the constructor. It creates a
    // transaction for each send that is not already in one, and most transactions use only two
    // of these fields. Thus, eager allocation of all seven fields was most of the cost of an
    // empty transaction. The set and the split queue were the largest part of that cost.
    private List<SendEntry>? sendQueue;

    // The splits, in the sequence of their arrival. Close puts the splits of one round in the
    // sequence of their positions, and runs the splits of one position in one child transaction.
    //
    // Before, this was a dictionary from a position to one delegate that joined the splits of
    // that position. A child had no way to remove its own splits from that delegate. Each round of
    // splits also allocated a dictionary and an array of its keys. Each split after the first at
    // one position allocated a larger delegate.
    private List<SplitEntry>? splitQueue;
    private SpillList<Node.Target>? targetsToActivate;

    private TransactionInternal()
    {
    }

    // A child is made in the Close of its parent, thus this thread holds the transaction lock.
    // It gets the two queues of that parent, and holds no reference to the parent. See postQueue.
    private TransactionInternal(Queue<PostEntry>? postQueue, List<SplitEntry>? splitQueue)
    {
        this.hasParentTransaction = true;
        this.Id = TransactionIdSequence.Next(ref lastId);
        this.postQueue = postQueue;
        this.splitQueue = splitQueue;
    }

    /// <summary>
    ///     A number that no other transaction has. A <see cref="CaptureSlot{T}" />
    ///     records it, thus a read in a different transaction gives no value. A
    ///     root transaction gets it when it gets the transaction lock, and a child
    ///     when its parent makes it. Thus, the count changes only on the thread that
    ///     holds the lock. It is never zero.
    /// </summary>
    internal long Id { get; private set; }

    /// <summary>
    ///     Tells you if there is a current transaction.
    /// </summary>
    /// <returns>
    ///     <code>true</code> if there is a current transaction, or
    ///     <code>false</code>.
    /// </returns>
    internal static bool HasCurrentTransaction() => localTransaction != null;

    /// <summary>
    ///     True when this thread is at <see cref="AfterReleaseDepthLimit" />. A new
    ///     root transaction then throws <see cref="DeferredChainLimitException" />.
    /// </summary>
    /// <remarks>
    ///     The pipeline of MapAsync reads this before it opens a transaction for an
    ///     admission, an end, or a disposal. At the limit, it does that work on the
    ///     thread pool, where the depth is zero. An end that it cannot send leaves a
    ///     Task with no result.
    /// </remarks>
    internal static bool IsAtTheAfterReleaseDepthLimit() =>
        threadsInAfterRelease != 0 && afterReleaseDepth >= AfterReleaseDepthLimit;

    /// <summary>
    ///     Gives the current transaction, or <code>null</code>.
    /// </summary>
    /// <returns>The current transaction, or <code>null</code>.</returns>
    internal static TransactionInternal? GetCurrentTransaction() => localTransaction;

    /// <summary>
    ///     The transaction that is open on this thread, for code that runs only in
    ///     one and has no reference to it.
    /// </summary>
    /// <exception cref="InvalidOperationException">No transaction is open on this thread.</exception>
    internal static TransactionInternal CurrentTransaction() =>
        localTransaction ?? throw new InvalidOperationException("No transaction is open on this thread.");

    // The state-passing Apply, so a run with no open transaction allocates no closure and no
    // delegate for the call. Before, this was Apply((_, _) => f()), and RunVoid added a second
    // closure and delegate of its own.
    internal static T RunImpl<T>([InstantHandle] Func<T> f) => Apply(code: static (_, _, f) => f(), state: f);

    internal static void RunVoidImpl([InstantHandle] Action action) =>
        Apply(
            code: static (_, _, action) =>
            {
                action();

                return UnitInternal.Value;
            },
            state: action);

    internal static T Apply<T>([InstantHandle] Func<TransactionInternal, bool, T> code) =>
        Apply(code: static (transaction, created, c) => c(arg1: transaction, arg2: created), state: code);

    /// <summary>
    ///     Runs the code in a new transaction, with a state for the code, as
    ///     <see cref="Apply{TState,TResult}" /> does when no transaction is open.
    /// </summary>
    /// <remarks>
    ///     This is for code that must not run in an open transaction, at a point
    ///     where the caller makes sure that none is open. An example is an action
    ///     after a release. <see cref="Apply{TState,TResult}" /> runs its code in
    ///     the open transaction, thus an error in that guarantee goes unseen there.
    ///     This method throws before it changes the open transaction. The test is
    ///     the test that gives <c>createdNewTransaction</c>, thus a start hook,
    ///     where no transaction is current, opens a new transaction as before.
    /// </remarks>
    /// <exception cref="InvalidOperationException">A transaction is open on this thread.</exception>
    internal static TResult ApplyInNewTransaction<TState, TResult>(
        [InstantHandle] Func<TransactionInternal, TState, TResult> code,
        TState state)
    {
        if (localTransaction != null)
        {
            throw new InvalidOperationException("This code must run in a new transaction, but a transaction is open.");
        }

        return Apply(
            code: static (transaction, _, s) => s.Code(arg1: transaction, arg2: s.State),
            state: (Code: code, State: state));
    }

    /// <summary>
    ///     Runs the code in the open transaction, or in a new one, with a state for
    ///     the code. A caller with a static lambda then allocates no closure and no
    ///     delegate, which matters for a send from outside a transaction.
    /// </summary>
    internal static TResult Apply<TState, TResult>(
        [InstantHandle] Func<TransactionInternal, bool, TState, TResult> code,
        TState state)
    {
        TransactionInternal? transaction = localTransaction;

        if (transaction == null && IsAtTheAfterReleaseDepthLimit())
        {
            throw new DeferredChainLimitException(
                DeferredChainLimitException.MessageForDepth(AfterReleaseDepthLimit));
        }

        TResult? returnValue = default;
        Exception? exception = null;
        TransactionInternal? newTransaction = transaction;
        List<Action>? afterRelease = null;

        // The throws of the work after the failure and of the releases. They come after the
        // exception of the transaction, in one list.
        List<Exception>? laterFailures = null;

        try
        {
            bool createdNewTransaction = newTransaction == null;

            if (newTransaction == null)
            {
                newTransaction = new TransactionInternal();

                localTransaction = newTransaction;
            }

            EnsureElevated(newTransaction);

            returnValue = code(arg1: newTransaction, arg2: createdNewTransaction, arg3: state);
        }
        catch (Exception e)
        {
            exception = e;
        }

        try
        {
            if (transaction == null && newTransaction != null)
            {
                try
                {
                    if (exception == null)
                    {
                        newTransaction.Close();
                    }
                    else
                    {
                        // A throw from the body fails the transaction. No send that the body made
                        // runs, and the discards run as they do when a listener throws. See
                        // Discard.
                        newTransaction.Discard(exception);

                        // The throws of the discards come after the cause, and before the throws of
                        // the work after the failure.
                        laterFailures = newTransaction.deferredFailures;
                    }
                }
                catch (Exception e)
                {
                    exception = exception == null ? e : new AggregateException(exception, e);
                }

                // The work that the failure left runs before the lock is free. See
                // RunAfterFailure.
                if (afterFailureQueue != null)
                {
                    RunAfterFailure(ref laterFailures);
                }
            }
        }
        finally
        {
            if (transaction == null)
            {
                if (newTransaction is { obtainedLock: true })
                {
                    // The queue comes out before the lock is free. After that, a different thread
                    // can get the lock and add to it.
                    if (afterReleaseQueue != null)
                    {
                        afterRelease = afterReleaseQueue;
                        afterReleaseQueue = null;
                    }

                    Monitor.Exit(TransactionLock);
                }

                localTransaction = null;
            }
        }

        if (afterRelease != null)
        {
            RunAfterRelease(actions: afterRelease, failures: ref laterFailures);
        }

        if (laterFailures != null)
        {
            exception = CauseThen(cause: exception, failures: laterFailures);
        }

        if (exception != null)
        {
            ExceptionDispatchInfo.Capture(exception).Throw();
        }

        // ReSharper disable once NullableWarningSuppressionIsUsed - returnValue must be non-null if exception
        // is null.
        return returnValue!;
    }

    /// <summary>
    ///     Runs an action on this thread after the transaction that holds the lock
    ///     releases it.
    /// </summary>
    /// <remarks>
    ///     The action runs also when that transaction fails, because the code that
    ///     asks for it has run. Where this thread has no open transaction, the action
    ///     runs now. A throw from an action does not stop the actions after it, and
    ///     it does not replace an exception of the transaction.
    /// </remarks>
    /// <param name="action">The action to run with no transaction open.</param>
    internal static void AfterReleaseImpl(Action action)
    {
        // This thread holds the lock where a transaction is open or start hooks run. A transaction
        // that a hook opens sees no open transaction, but the transaction of the hook holds the lock.
        if (localTransaction == null && !runningOnStartHooks)
        {
            action();
            return;
        }

        (afterReleaseQueue ??= []).Add(action);
    }

    /// <summary>
    ///     Holds work that a failed transaction leaves, until the failure completes.
    /// </summary>
    /// <remarks>
    ///     Call this only from the discard of a failed transaction. The item runs in
    ///     one new transaction, after the discard and before the lock is free. A
    ///     child runs its items before the next posted action of its root.
    /// </remarks>
    /// <param name="item">The work to run after the failure.</param>
    internal static void AfterFailureImpl(IAfterFailure item) => (afterFailureQueue ??= []).Add(item);

    // Runs the work that a failure left, in one new transaction, and adds each throw to failures.
    // The thread holds the lock, thus no transaction of a different thread runs between the
    // failure and this work. A throw from one item does not stop the items after it, and the
    // transaction commits the work of the other items. A failure of the new transaction can leave
    // work too. That work does not run, thus each failure opens one transaction at most.
    private static void RunAfterFailure(ref List<Exception>? failures)
    {
        List<IAfterFailure>? items = afterFailureQueue;
        afterFailureQueue = null;

        if (items == null)
        {
            return;
        }

        TransactionInternal? failed = localTransaction;

        // The start hooks do not run, as for the transaction of a split. A hook can send, or a timer
        // can fire an alarm that is due. That send must reach each switch, thus it waits for the next
        // transaction. The thread holds the lock, thus this transaction does not enter it.
        TransactionInternal transaction = new()
        {
            isElevated = true,
            Id = TransactionIdSequence.Next(ref lastId)
        };

        localTransaction = transaction;

        try
        {
            foreach (IAfterFailure item in items)
            {
                try
                {
                    item.AfterFailure(transaction);
                }
                catch (Exception e)
                {
                    (failures ??= []).Add(e);
                }
            }

            try
            {
                transaction.Close();
            }
            catch (Exception e)
            {
                (failures ??= []).Add(e);
            }
        }
        finally
        {
            localTransaction = failed;
            afterFailureQueue = null;
        }
    }

    // The exception that the caller gets: the cause first, then each throw after it. One exception
    // stays as it is.
    // ReSharper disable once SuggestBaseTypeForParameter - Both callers give the list, and Insert on a
    // List<T> costs less than a call through an interface.
    private static Exception CauseThen(Exception? cause, List<Exception> failures)
    {
        if (cause != null)
        {
            failures.Insert(index: 0, item: cause);
        }

        return failures.Count == 1 ? failures[0] : new AggregateException(failures);
    }

    // Runs the actions that the transaction held, after the lock is free, and adds each throw to
    // failures. The caller puts the exception of the transaction first, thus no code loses one.
    private static void RunAfterRelease(List<Action> actions, ref List<Exception>? failures)
    {
        if (afterReleaseDepth++ == 0)
        {
            Interlocked.Increment(ref threadsInAfterRelease);
        }

        try
        {
            foreach (Action action in actions)
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    (failures ??= []).Add(e);
                }
            }
        }
        finally
        {
            if (--afterReleaseDepth == 0)
            {
                Interlocked.Decrement(ref threadsInAfterRelease);
            }
        }
    }

    private static void EnsureElevated(TransactionInternal? transaction)
    {
        if (transaction is { isElevated: false })
        {
            transaction.isElevated = true;

            if (!runningOnStartHooks)
            {
                if (!transaction.hasParentTransaction)
                {
                    Monitor.Enter(TransactionLock);
                    transaction.obtainedLock = true;
                }

                RunStartHooks(transaction);
            }

            // After the lock. A transaction that a start hook opens does not get the lock, but the
            // transaction of the hook holds it on this thread.
            if (transaction.Id == 0)
            {
                transaction.Id = TransactionIdSequence.Next(ref lastId);
            }
        }
    }

    internal static IDisposable OnStartImpl(Action action)
    {
        lock (TransactionLock)
        {
            onStartHooks = [.. onStartHooks, action];
        }

        return new StartHookRegistration(action);
    }

    private static void RunStartHooks(TransactionInternal transaction)
    {
        Action[] hooks = onStartHooks;

        if (hooks.Length > 0)
        {
            try
            {
                localTransaction = null;
                runningOnStartHooks = true;

                // The array from the start of the run. A hook that adds a hook replaces the field,
                // and the new hook runs from the next transaction. A hook that removes a hook does
                // the same, thus each hook of this array runs one time here. No other thread can
                // write the field here, because each write takes the transaction lock and this
                // thread holds it.
                foreach (Action hook in hooks)
                {
                    hook();
                }
            }
            finally
            {
                localTransaction = transaction;
                runningOnStartHooks = false;
            }
        }
    }

    internal void Send(SendEntry entry)
    {
        if (this.RefusesSend)
        {
            this.ThrowRefusedSend();
        }

        (this.sendQueue ??= TakeSpare(ref spareSendQueue)).Add(entry);
    }

    // Not inlined, thus the test in Send stays small. A send in the last phase, or after it, gets
    // the message of the last phase. That includes a send in Discard.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowRefusedSend() =>
        throw new InvalidOperationException(this.phase >= Phase.LastPhase ? LastPhaseReadsNoValue : SendInACallback);

    internal void AddTargetToActivate(Node.Target target)
    {
        SpillList<Node.Target> targets = this.targetsToActivate ??= TakeSpare(ref spareTargets);

        if (targets.Count < LargestQueue)
        {
            targets.Add(target);
        }
        else
        {
            (targets.More ??= new BlockQueue<Node.Target>()).Add(target);
        }
    }

    // A node can come here two times before the next CheckRegen, when two links change its rank.
    // CheckRegen then moves its entries two times, in the same sequence, which changes no result.
    // A flag on the node cannot prevent this. A child transaction keeps a list of its own, and
    // must move the entries in its own drain.
    internal void AddRerankNode(Node node) => (this.rerankNodes ??= []).Add(node);

    internal void Prioritized(Node node, Action<TransactionInternal> action) =>
        this.Prioritized(new ActionEntry(node: node, action: action));

    /// <summary>
    ///     Queues an action on a node, and an alternative action for a
    ///     transaction that fails before the first action runs.
    /// </summary>
    /// <remarks>
    ///     See <see cref="Last(Action, Action)" /> for the cause.
    /// </remarks>
    internal void Prioritized(Node node, Action<TransactionInternal> action, Action discard) =>
        this.Prioritized(new DiscardableActionEntry(node: node, action: action, discard: discard));

    // ReSharper disable once MemberCanBeMadeStatic.Global - This is static to discourage this method from being called
    // outside of a transaction.
    internal void Prioritized(Entry e) =>
        // No lock. Only the thread that holds the transaction lock touches the queue. This method,
        // CheckRegen, and the two drains in Close run in a transaction, and a child transaction
        // runs on the thread of its parent. A change of rank also occurs only in a transaction,
        // because Link takes one. A lock was here, on a rank lock that Link also took. It cost a
        // Monitor.Enter and a Monitor.Exit for each entry, and it guarded nothing that the
        // transaction lock does not guard.
        PrioritizedQueue.Enqueue(e);

    internal void Sample(Action action)
    {
        this.ThrowIfInLastPhase();

        SpillList<SampleEntry> samples = this.sampleQueue ??= TakeSpare(ref spareSampleQueue);

        if (samples.Count < LargestQueue)
        {
            samples.Add(new SampleEntry(action: action, sampler: null));
        }
        else
        {
            Spill(samples: samples, action: action, sampler: null);
        }
    }

    /// <summary>
    ///     The same for an object that reads for itself. This allocates no delegate,
    ///     as <see cref="Last(ILastAction)" /> does not.
    /// </summary>
    internal void Sample(ISampleAction sampler)
    {
        this.ThrowIfInLastPhase();

        SpillList<SampleEntry> samples = this.sampleQueue ??= TakeSpare(ref spareSampleQueue);

        if (samples.Count < LargestQueue)
        {
            samples.Add(new SampleEntry(action: null, sampler: sampler));
        }
        else
        {
            Spill(samples: samples, action: null, sampler: sampler);
        }
    }

    /// <summary>
    ///     True after Close or Discard activated the links that the body made. A
    ///     new link is then active immediately.
    /// </summary>
    internal bool TargetsAreActivated => this.phase != Phase.Body;

    /// <summary>
    ///     True while an after-last action waits. An after-last action reads this to
    ///     find if it is the last one. Its own entry left the queue before it ran.
    /// </summary>
    internal bool HasAfterLastActions => this.afterLastQueue is { } queue && (queue.Count > 0 || queue.More != null);

    /// <summary>
    ///     True in the drain, and only there.
    /// </summary>
    internal bool InDrain => this.phase == Phase.TargetsActivated;

    /// <summary>
    ///     True where a send throws: in a callback, and from the drain on. Close runs the sends of
    ///     the body before the drain, thus a send in the drain has no step that runs it. Code that
    ///     sends where this is true posts the send. See <see cref="Phase.Sending" />.
    /// </summary>
    internal bool RefusesSend => this.InCallback > 0 || this.phase >= Phase.TargetsActivated;

    /// <summary>
    ///     True in the last phase. The link actions run in this phase, before the other
    ///     last actions. See <see cref="LastLink" />.
    /// </summary>
    internal bool InLastPhase => this.phase == Phase.LastPhase;

    /// <summary>
    ///     Throws when this transaction is in its last phase. A sample action and the
    ///     force of a first value call this. A send tests RefusesSend.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    ///     The transaction is in its last phase.
    /// </exception>
    internal void ThrowIfInLastPhase()
    {
        // Not after the last phase. A discard can read a cell for the first time there. See
        // Phase.AfterTheLastPhase.
        if (this.phase is Phase.LastPhase or Phase.CommittingLast)
        {
            ThrowInLastPhase();
        }
    }

    // Not inlined, thus the test in each caller stays small.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInLastPhase() => throw new InvalidOperationException(LastPhaseReadsNoValue);

    /// <summary>
    ///     Adds an action that runs after all prioritized actions.
    /// </summary>
    /// <param name="action">The action that runs after all prioritized actions.</param>
    internal void Last(Action action) =>
        (this.lastQueue ??= TakeQueue(ref spareLastQueue))
            .Enqueue(new LastEntry(commit: action, discard: null, lastAction: null));

    /// <summary>
    ///     Adds an action that runs after all prioritized actions, and an
    ///     alternative action for a transaction that fails.
    /// </summary>
    /// <remarks>
    ///     Use this where the first action resets state that tells the code to
    ///     queue the action again. A transaction that fails does not run the last
    ///     actions. Without <paramref name="discard" />, that state stays set. Thus,
    ///     each subsequent transaction finds that the action is in the queue.
    /// </remarks>
    /// <param name="commit">The action that runs after all prioritized actions.</param>
    /// <param name="discard">
    ///     The action that runs when the transaction fails before
    ///     <paramref name="commit" /> runs.
    /// </param>
    internal void Last(Action commit, Action discard) =>
        (this.lastQueue ??= TakeQueue(ref spareLastQueue))
            .Enqueue(new LastEntry(commit: commit, discard: discard, lastAction: null));

    /// <summary>
    ///     The same for an object that commits and resets itself. A behavior queues
    ///     one of these in each transaction that updates it, thus two delegates here
    ///     were two allocations for each hold.
    /// </summary>
    internal void Last(ILastAction lastAction) =>
        (this.lastQueue ??= TakeQueue(ref spareLastQueue))
            .Enqueue(new LastEntry(commit: null, discard: null, lastAction: lastAction));

    /// <summary>
    ///     Adds a last action that makes a link, which can throw. Close runs
    ///     each such action before the other last actions. When one throws, each
    ///     action before it removes its link again, thus the transaction keeps
    ///     no link from a selection that it then discards.
    /// </summary>
    /// <remarks>
    ///     This makes the last queue too. Thus, Close reads the list only when the
    ///     last queue is there, and an empty transaction does not read it.
    /// </remarks>
    internal void LastLink(ILinkAction linkAction)
    {
        this.lastQueue ??= TakeQueue(ref spareLastQueue);
        LinkActions.Add(new LinkEntry(action: linkAction, undo: null));
    }

    // Two switches can change places in one transaction. Then the new link of one switch and the
    // previous link of the other make a cycle, and the graph after the transaction has none. The
    // walk of the new link then stops that previous link, because its action did not link yet. See
    // ICycleBreak.
    //
    // When an action throws, each action before it removes its new link, in the reverse sequence.
    // Then each action that stopped a previous link links it again. Thus, no previous link meets a
    // new link in the undo. The action that threw and each action after it discard. The failure
    // path of the transaction then discards the other last actions, which did not run. The entry
    // keeps the undo of each action. Thus, the clear of the list forgets each undo, and a success
    // needs no second pass.
    private void RunLinkActions()
    {
        int i = 0;

        try
        {
            for (; i < LinkActions.Count; i++)
            {
                ILinkAction action = LinkActions[i].Action;
                LinkActions[i] = new LinkEntry(action: action, undo: action.Link(this));
            }
        }
        catch
        {
            try
            {
                for (int j = i - 1; j >= 0; j--)
                {
                    if (LinkActions[j].Undo is { } undo)
                    {
                        LinkActions[j].Action.Unlink(transaction: this, undo: undo);
                    }
                }

                // The previous graph had no cycle, thus a link of it again does not throw
                // DependencyCycleException. A different throw must not skip the actions after it. An
                // action that stopped no link does nothing here.
                for (int r = 0; r < LinkActions.Count; r++)
                {
                    try
                    {
                        LinkActions[r].Action.Reattach(this);
                    }
                    catch (Exception failure)
                    {
                        this.DeferDiscardFailure(failure);
                    }
                }

                // A discard that throws must not replace the throw of the link, or skip the
                // discards after it. See Discard.
                for (int k = i; k < LinkActions.Count; k++)
                {
                    try
                    {
                        LinkActions[k].Action.Discard();
                    }
                    catch (Exception failure)
                    {
                        this.DeferDiscardFailure(failure);
                    }
                }
            }
            finally
            {
                ClearLinkActions();
            }

            throw;
        }

        ClearLinkActions();
    }

    private static void ClearLinkActions()
    {
        LinkActions.Clear();

        if (LinkActions.Capacity > SpareCapacity)
        {
            LinkActions.Capacity = SpareCapacity;
        }
    }

    /// <summary>
    ///     Adds an action that runs after all last actions, and an alternative
    ///     action for a transaction that fails, which runs after all discard actions.
    /// </summary>
    /// <remarks>
    ///     Use this where an action gives work to a different thread, and that work
    ///     reads <see cref="Outcome" />. The outcome is known before these actions
    ///     run, in each condition. The same rules as for a last action apply: the
    ///     action must not send, sample, or queue a prioritized action. A throw
    ///     from this action does not cause the transaction to fail, because the
    ///     transaction already set the Committed outcome. The actions after it run,
    ///     and then the posted actions run. The caller of the transaction then gets
    ///     the exception. This action can queue a last action. That last action
    ///     commits in the same Close, after the after-last actions that are in the
    ///     queue. A throw from that commit is the same as a throw from an
    ///     after-last action.
    /// </remarks>
    internal void AfterLast(Action commit, Action discard) =>
        (this.afterLastQueue ??= TakeQueue(ref spareAfterLastQueue))
            .Enqueue(new LastEntry(commit: commit, discard: discard, lastAction: null));

    /// <summary>
    ///     The outcome of this transaction, for code that runs after it on a
    ///     different thread.
    /// </summary>
    /// <remarks>
    ///     See <see cref="TransactionOutcome" /> for what a failed outcome tells
    ///     that code to do, and why that is correct in each condition.
    /// </remarks>
    internal TransactionOutcome Outcome => this.outcome ??= new TransactionOutcome();

    /// <summary>
    ///     The outcome of the transaction that is open on this thread.
    /// </summary>
    /// <exception cref="InvalidOperationException">No transaction is open.</exception>
    internal static TransactionOutcome CurrentOutcome() =>
        localTransaction?.Outcome
        ?? throw new InvalidOperationException("CurrentOutcome must be called from within a transaction.");

    /// <summary>
    ///     Add an action to run after all last actions.
    /// </summary>
    /// <param name="action">The action to run after all last actions.</param>
    /// <param name="onFailure">
    ///     The action to run where <paramref name="action" /> keeps no promise, with
    ///     the exception that is the cause. Null where the caller gave none.
    /// </param>
    private void Post(Action<TransactionInternal> action, Action<Exception>? onFailure) =>
        (this.postQueue ??= new Queue<PostEntry>()).Enqueue(new PostEntry(action: action, onFailure: onFailure));

    // Gives one release to the after-release queue. Each caller holds the transaction lock, thus
    // the release runs on this thread after the lock is free, with no transaction open. A send or
    // a post from the release then opens a transaction of its own, and it arrives. Before, the
    // release ran in place, in a transaction that had drained its sends or that failed, and a
    // send from it went nowhere. Apply keeps the order of the exceptions: the cause
    // first, and a throw from a release after it. A throw from a release does not stop the
    // releases after it.
    private static void ReleaseAfterTheLock(Action<Exception> onFailure, Exception cause) =>
        AfterReleaseImpl(() => onFailure(cause));

    /// <summary>
    ///     Adds one item of a split, to run in a child transaction after all last
    ///     actions.
    /// </summary>
    /// <param name="index">The position of the item in its split.</param>
    /// <param name="items">The items of the split, which send the item at that position.</param>
    internal void Split(int index, ISplitItems items)
    {
        List<SplitEntry> queue = this.splitQueue ??= [];

        queue.Add(new SplitEntry(index: index, sequence: queue.Count, items: items));
    }

    /// <summary>
    ///     Posts an action with a state. A caller gives the state here and captures
    ///     nothing in a closure. When no transaction is open, the action runs now in
    ///     a new transaction, and the post allocates nothing. When a transaction is
    ///     open, the post puts the action and the state in one closure for the queue,
    ///     which holds one delegate type. Before, a post when no transaction was open
    ///     allocated four objects. Two put the action in the delegate type of the
    ///     queue, and two captured it for Apply.
    /// </summary>
    internal static void PostImpl<TState>(Action<TState> action, TState state, Action<Exception>? onFailure = null) =>
        Apply(
            code: static (transaction, createdNewTransaction, s) =>
            {
                if (!createdNewTransaction)
                {
                    transaction.Post(action: _ => s.Action(s.State), onFailure: s.OnFailure);

                    return UnitInternal.Value;
                }

                // No transaction was open, thus the action runs now, in the transaction that Apply
                // made. A throw from it goes to the caller. The release gets that throw, and runs
                // after Apply releases the lock.
                try
                {
                    s.Action(s.State);
                }
                catch (Exception e) when (s.OnFailure != null)
                {
                    ReleaseAfterTheLock(onFailure: s.OnFailure, cause: e);

                    throw;
                }

                return UnitInternal.Value;
            },
            state: (Action: action, State: state, OnFailure: onFailure));

    internal static void PostImpl(Action action, Action<Exception>? onFailure = null) =>
        PostImpl(action: static a => a(), state: action, onFailure: onFailure);

    // If the priority queue holds entries when SodaFlow changes the rank of a node, SodaFlow must
    // build the queue again to keep it correct.
    //
    // The entries of one node must keep their sequence. An operator that sends one time for each
    // transaction queues its send when its first input entry runs. That send must run after each
    // input entry of the node. See OnceGate. Thus, this moves each entry of the node. That
    // includes an entry that the node got after the change of rank. Such an entry is already at
    // the new rank, and the earlier entries must not go behind it.
    //
    // Node.Entries is in the sequence of the queue until a removal moves an entry in it. After
    // that, the queue gives the sequence.
    private void CheckRegen()
    {
        if (this.rerankNodes is not { Count: > 0 } nodes)
        {
            return;
        }

        // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
        for (int i = 0; i < nodes.Count; i++)
        {
            Node node = nodes[i];

            if (node.Entries is not { Count: > 0 } entries)
            {
                continue;
            }

            if (node.EntriesMoved && entries.Count > 1)
            {
                PrioritizedQueue.ChangeRankInSequence(node: node, nodeEntries: entries);
                continue;
            }

            // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
            for (int j = 0; j < entries.Count; j++)
            {
                PrioritizedQueue.ChangeRank(e: entries[j], newRank: node.Rank);
            }
        }

        nodes.Clear();
    }

    private void Close()
    {
        // The entry of the drain that runs now. The catch reads it. See CanContinueAfter.
        Entry? running = null;

    // The catch goes back to this point after a last action throws. The try then goes to the
    // drain of the last queue. The phases before the drain ran already. A second run executes the
    // work that a last action queued, where the check below must fail the transaction.
    Start:

        try
        {
            if (this.phase == Phase.CommittingLast)
            {
                goto CommitLast;
            }

            EnsureElevated(this);

            if (this.targetsToActivate != null)
            {
                foreach (Node.Target target in this.targetsToActivate)
                {
                    target.IsActivated = true;
                }

                if (this.targetsToActivate.More != null)
                {
                    ActivateOverflow(this.targetsToActivate.More);
                }
            }

            if (this.sendQueue != null)
            {
                this.phase = Phase.Sending;

                // ReSharper disable once ForCanBeConvertedToForeach
                for (int i = 0; i < this.sendQueue.Count; i++)
                {
                    this.sendQueue[i].Run(this);
                }

                this.sendQueue.Clear();
            }

            this.phase = Phase.TargetsActivated;

            while (!PrioritizedQueue.IsEmpty() || this.sampleQueue?.Count > 0)
            {
                while (!PrioritizedQueue.IsEmpty())
                {
                    this.CheckRegen();

                    // ReSharper disable once NullableWarningSuppressionIsUsed - PrioritizedQueue.Dequeue() will not
                    // return null if PrioritizedQueue.IsEmpty() is false.
                    running = PrioritizedQueue.Dequeue()!;

                    // Remove the entry from its node before it runs. An action can increase the rank
                    // of its own node, and a change of rank puts each entry of the node in the queue
                    // again. An action can also throw. The node then holds an entry that did not
                    // complete, and the next change of rank runs it in a subsequent transaction.
                    running.Dispose();
                    running.Execute(this);
                }

                SpillList<SampleEntry>? sq = this.sampleQueue;
                this.sampleQueue = null;

                if (sq != null)
                {
                    // A sample that throws fails the transaction, and the samples after it in the list
                    // do not run. The discard reads the full list here, also the samples that ran. See
                    // Discard. A sample that reads a loop with no definition does not throw. See
                    // RunSamples.
                    samplesInRun = sq;
                    this.RunSamples(sq);
                    samplesInRun = null;

                    // A sample that this list ran can queue a sample. That sample goes to a
                    // different list, because the field is null here. Thus, no code reads this
                    // list after the loop, and it goes back here. A sample that throws stops the
                    // loop, and the list does not go back.
                    GiveBack(list: sq, spare: ref spareSampleQueue);
                }
            }

            // The last phase starts here. See Phase.LastPhase.
            this.phase = Phase.LastPhase;

            // An empty transaction has no last queue, and this test skips the loop and the overflow
            // with one compare. Without it, the JIT tested the field for null two times, and an
            // empty transaction measured about 1 ns slower on .NET 10.
            if (this.lastQueue == null)
            {
                goto Committed;
            }

            // A link action can throw. Thus, the link actions run first, before a last action
            // commits a state. The failure path does not reset such a state.
            if (LinkActions.Count > 0)
            {
                this.RunLinkActions();
            }

            // The link actions ran, thus the transaction commits from here. A last action that
            // throws does not fail the transaction, and the last actions after it commit. The phase
            // tells the catch below that a last action threw. Close holds no second try and no
            // second catch for these actions. On .NET 10, each of them made Close slower.
            this.phase = Phase.CommittingLast;

        // After a throw, the drain starts again here. The entry that threw left the queue before
        // its commit, thus the drain does not commit it again.
        CommitLast:

            while (this.lastQueue?.Count > 0)
            {
                this.lastQueue.Dequeue().Commit(this);
            }

            if (this.lastQueue?.More != null)
            {
                this.CommitOverflow(this.lastQueue);
            }

            this.phase = Phase.LastPhase;

        Committed:

            // The last actions ran, thus the outcome is known from here. The after-last actions,
            // and the work that they give to other threads, can read it. The test below covers
            // these actions too.
            //
            // A last action that threw can leave its cell without the value that the transaction
            // computed. Thus, the outcome is then Failed, and code that carried a value reads the
            // cell. Before this point, only a last action adds to the deferred failures.
            this.outcome?.MarkLastActionsRan(lastActionThrew: this.deferredFailures != null);

            // An after-last action can queue a last action, and that last action can queue an
            // after-last action. This loop runs each of them, until the two queues are empty. The
            // last queue is empty at each test of the loop. The drain above empties it, and each
            // cycle of the loop ends with a drain of it. Thus, the loop tests only the after-last
            // queue.
            //
            // A throw from one of these actions does not fail the transaction, and the actions
            // after it run. See CommitNext. Close holds no try for these actions, thus
            // the loop compiles as it did when a throw failed the transaction.
            while (this.afterLastQueue?.Count > 0)
            {
                while (this.afterLastQueue?.Count > 0)
                {
                    this.CommitNext(queue: this.afterLastQueue, isLastQueue: false);
                }

                if (this.afterLastQueue?.More != null)
                {
                    this.CommitEach(queue: this.afterLastQueue, isLastQueue: false);
                }

                while (this.lastQueue?.Count > 0)
                {
                    this.CommitNext(queue: this.lastQueue, isLastQueue: true);
                }

                if (this.lastQueue?.More != null)
                {
                    this.CommitEach(queue: this.lastQueue, isLastQueue: true);
                }
            }

            // The last phase stops here.
            this.phase = Phase.AfterTheLastPhase;

            // A last action and an after-last action run after the drain, thus work that they queue
            // on this transaction has no drain to run in. A prioritized entry stayed in the static
            // queue and ran in the next transaction. That is a different instant, and it can be on
            // a different thread. This fails the transaction, and the catch below discards the
            // entry. Only the failure path removes the entry from the static queue. Thus, this check
            // fails the transaction also where the last actions committed. A send and a sample
            // action throw earlier, at the call. See ThrowIfInLastPhase. The test of their queues
            // stays as a second check.
            if (!PrioritizedQueue.IsEmpty() || this.sendQueue?.Count > 0 || this.sampleQueue?.Count > 0)
            {
                throw new InvalidOperationException(
                    "A last action or an after-last action queued work on its transaction. These actions run after the drain, thus they must not send, sample, or queue a prioritized action.");
            }

            // The sends and the last actions of this transaction ran. Thus, no code of this
            // transaction reads the two queues after this point. The queues go back here, and not
            // at the end, thus each child of the drain below can take them.
            this.GiveBackQueues();

            if (!this.hasParentTransaction)
            {
                // Runs one posted action, or the splits of one position, in a child transaction.
                // A caller gives the action, or the list with the range of the splits.
                // A child that committed throws a ChildCommittedFailures, with the throws of its
                // after-last actions. This method does not catch it. See DeferFailure.
                void ExecuteInNewTransaction(
                    Action<TransactionInternal>? action,
                    // ReSharper disable once SuggestBaseTypeForParameter - The one caller gives the list, and the
                    // indexer of a List<T> costs less than a call through an interface.
                    List<SplitEntry>? splits,
                    int first,
                    int end,
                    bool runStartHooks)
                {
                    // The child puts the work that it defers after these counts. See postQueue.
                    int firstPost = this.postQueue?.Count ?? 0;
                    int firstSplit = this.splitQueue?.Count ?? 0;

                    TransactionInternal transaction = new(postQueue: this.postQueue, splitQueue: this.splitQueue);

                    try
                    {
                        if (!runStartHooks)
                        {
                            // This prevents the start hooks from running.
                            transaction.isElevated = true;
                        }

                        localTransaction = transaction;

                        // A throw from the action fails the child, as a throw from the body of a
                        // transaction fails that transaction in Apply. Before, a finally closed the
                        // child, and the close propagated the sends that the action made before
                        // the throw. Thus, a posted action that sent and then threw put its value
                        // in the graph. The same action with no transaction open did not, because
                        // that one runs through Apply.
                        try
                        {
                            if (action != null)
                            {
                                action(transaction);
                            }
                            else if (splits != null)
                            {
                                // One transaction for the splits of one position, in the sequence
                                // of their arrival. A throw from one stops the splits after it,
                                // as it did when one delegate joined them.
                                for (int i = first; i < end; i++)
                                {
                                    SplitEntry entry = splits[i];

                                    entry.Items.Send(transaction: transaction, index: entry.Index);
                                }
                            }
                        }
                        catch (Exception actionException)
                        {
                            transaction.Discard(actionException);
                            transaction.ThrowCauseThenDeferred(actionException);

                            throw;
                        }

                        transaction.Close();
                    }
                    // A child that committed is not a failure, thus this catch does not remove its
                    // work. Its exception goes to the drain, and DeferFailure takes its queues. A
                    // catch of its own here changed the path with no throw. See DeferFailure.
                    catch (Exception childFailure) when (childFailure is not ChildCommittedFailures)
                    {
                        this.TakeQueuesOf(transaction);
                        this.DropChildWork(firstPost: firstPost, firstSplit: firstSplit, cause: childFailure);

                        // The work that the failure of the child left runs before the next posted
                        // action. See RunAfterFailure.
                        List<Exception>? laterFailures = null;

                        if (afterFailureQueue != null)
                        {
                            RunAfterFailure(ref laterFailures);
                        }

                        if (laterFailures != null)
                        {
                            throw CauseThen(cause: childFailure, failures: laterFailures);
                        }

                        throw;
                    }
                    finally
                    {
                        localTransaction = this;
                    }

                    // The child committed. The queues hold its posts and its splits, and the
                    // drain here runs them.
                    this.TakeQueuesOf(transaction);
                }

                // The splits run depth first. A round is the items of the splits of one
                // transaction, in the sequence of their positions, and the items of one position
                // run in one child. The splits of that child are a round of their own. It runs
                // before the next position of the round that made it. A posted action runs only
                // when no round is open. Thus, each item of a transaction comes before each post
                // of that transaction, and each post is a time of its own, as in the specification.
                //
                // Before, a round held the splits of each child of the round before, and the drain
                // grouped them by their positions alone. Thus, the items of different parents
                // shared a transaction, and a stream fired more than one time in it. The posts ran
                // before each round.
                //
                // The round that runs now, the start of its next position, and its depth. The
                // depth of a round of the transaction or of a post is one. The rounds below it
                // that have positions left are on the stack. A split of one level, the usual
                // case, needs no stack, and allocates nothing more than before.
                List<SplitEntry>? round = null;
                int next = 0;
                int depth = 0;
                Stack<OpenRound>? open = null;

                // The generations of posts that this drain started. The second count is the posts
                // of the current generation that stay in the queue. A post that one of those makes
                // goes to the end of the queue, and is in the next generation. The counts are
                // locals, thus a post and a split are the same size as before.
                int generations = 0;
                int postsLeft = 0;

                while (true)
                {
                    if (round == null)
                    {
                        if (this.splitQueue is { Count: > 0 } queued)
                        {
                            // The splits of the transaction, or of the post that ran last. Their
                            // children put their splits in a new list.
                            round = queued;
                            next = 0;
                            depth = 1;
                            this.splitQueue = null;
                            SortByPosition(round);
                        }
                        else if (this.postQueue?.Count > 0)
                        {
                            if (postsLeft == 0)
                            {
                                // At the limit, CountStep removes the posts, and the loop ends.
                                if (!this.CountStep(count: ref generations, failures: ref this.deferredFailures))
                                {
                                    continue;
                                }

                                postsLeft = this.postQueue.Count;
                            }

                            postsLeft--;

                            PostEntry entry = this.postQueue.Dequeue();

                            try
                            {
                                ExecuteInNewTransaction(
                                    action: entry.Action,
                                    splits: null,
                                    first: 0,
                                    end: 0,
                                    runStartHooks: true);
                            }
                            catch (Exception e)
                            {
                                // A child that failed kept no promise, thus the release of its
                                // entry runs, after the lock is free. A throw from the release
                                // comes after the throws of the drain.
                                if (this.DeferFailure(e) && entry.OnFailure != null)
                                {
                                    ReleaseAfterTheLock(onFailure: entry.OnFailure, cause: e);
                                }
                            }

                            continue;
                        }
                        else
                        {
                            break;
                        }
                    }

                    int groupStart = next;

                    for (next++; next < round.Count && round[next].Index == round[groupStart].Index; next++)
                    {
                    }

                    try
                    {
                        ExecuteInNewTransaction(
                            action: null,
                            splits: round,
                            first: groupStart,
                            end: next,
                            runStartHooks: false);
                    }
                    catch (Exception e)
                    {
                        this.DeferFailure(e);
                    }

                    if (this.splitQueue is { Count: > 0 } childSplits)
                    {
                        // The splits of that child come before the next position of this round.
                        // The limit is on the depth, and not on the number of rounds. At the
                        // limit, CountStep removes the posts and the splits of the queues, and the
                        // rounds that are open go too.
                        int childDepth = depth;

                        if (!this.CountStep(count: ref childDepth, failures: ref this.deferredFailures))
                        {
                            round.Clear();
                            round = null;
                            DropOpenRounds(open);

                            continue;
                        }

                        if (next < round.Count)
                        {
                            (open ??= TakeOpenRounds()).Push(new OpenRound(round: round, next: next, depth: depth));
                            this.splitQueue = null;
                        }
                        else
                        {
                            // This round is done. Its list, empty, takes the splits of the next
                            // child. Thus, a chain of defers uses two lists in turn, and the stack
                            // stays empty.
                            round.Clear();
                            this.splitQueue = round;
                        }

                        round = childSplits;
                        next = 0;
                        depth = childDepth;
                        SortByPosition(round);
                    }
                    else if (next == round.Count)
                    {
                        // This round is done. Its list, empty, takes the splits of the next child,
                        // if no list does. The round below it continues.
                        round.Clear();
                        this.splitQueue ??= round;

                        if (open?.Count > 0)
                        {
                            OpenRound below = open.Pop();

                            round = below.Round;
                            next = below.Next;
                            depth = below.Depth;
                        }
                        else
                        {
                            round = null;
                        }
                    }
                }

                // The stack is empty here. The next drain on this thread uses it.
                if (open != null)
                {
                    spareOpenRounds = open;
                }
            }
        }
        catch (Exception transactionException)
        {
            // A last action threw. The transaction committed, thus the throw goes to the deferred
            // failures, and the drain continues at the next entry. A second catch with a filter
            // made the frame of Close larger.
            if (this.phase == Phase.CommittingLast)
            {
                (this.deferredFailures ??= []).Add(transactionException);

                goto Start;
            }

            if (this.CanContinueAfter(transactionException))
            {
                // The entry that threw reads the same loop at each later firing. It stops here, as a
                // link of one input stops in SendEntry (O82). Only the drain continues, thus the
                // entry is the one that threw.
                running?.StopAfterALoopNotDefined();

                goto Start;
            }

            this.Discard(transactionException);
            this.ThrowCauseThenDeferred(transactionException);

            throw;
        }

        // Outside the catch above, because this transaction committed. A discard here made its
        // outcome show a failure, although each value that it sent stays in the graph.
        if (this.deferredFailures != null)
        {
            this.ThrowDeferred();
        }
    }

    // True where an entry of the drain read a loop that no code can define. The entry gives no
    // value, and the drain continues at the next entry. SendEntry and ReplayEntry catch this for a
    // link, and stop it. This is for each other entry, such as the function of a Lift. The entry left
    // the queue before it ran, thus it does not run again. A send that throws stays in the send
    // queue, and a sample that throws stays in samplesInRun. Those fail the transaction.
    //
    // A catch in each entry is on the path of each firing, also of one that does not throw.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool CanContinueAfter(Exception failure) =>
        this.phase == Phase.TargetsActivated
        && this.sendQueue is not { Count: > 0 }
        && samplesInRun == null
        && SwitchFailure.IsLoopNotDefined(failure);

    // A last action or an after-last action can throw, and then a check after it can fail the
    // transaction. The caller then gets the cause first, and then each throw before it. With no
    // such throw, this returns, and the catch throws the cause.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowCauseThenDeferred(Exception cause)
    {
        if (this.deferredFailures != null)
        {
            throw CauseThen(cause: cause, failures: this.deferredFailures);
        }
    }

    // Adds the throw of a posted or a split child to the deferred failures, and gives true where
    // the child failed. A child that committed throws a ChildCommittedFailures. Its posts and its
    // splits stay, and this takes its queues, as the child method does where no throw occurs.
    //
    // Before, the child method caught this exception itself. That catch gave the try of the child
    // a second exit, and the JIT then made the path with no throw longer.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool DeferFailure(Exception failure)
    {
        if (failure is ChildCommittedFailures childFailures)
        {
            this.TakeQueuesOf(childFailures.Child);
            (this.deferredFailures ??= []).AddRange(childFailures.Failures);

            return false;
        }

        (this.deferredFailures ??= []).Add(failure);

        return true;
    }

    // A transaction that committed gives the throws that came after its commit in one exception.
    // One throw stays as it is. A child gives them to its parent in a ChildCommittedFailures. Thus,
    // the parent keeps the posts and the splits of the child.
    //
    // Before, the child gave the list back from a second method, and the parent kept it in a local
    // and a ref parameter. A posted action was then about 3% slower on .NET 10 on Windows. Now the
    // child throws, and only a child with a failure pays for that. Close also keeps no list in a
    // local, and its catch reads no local.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowDeferred()
    {
        // ReSharper disable once NullableWarningSuppressionIsUsed - Close calls this only where the list is not null.
        List<Exception> failures = this.deferredFailures!;

        if (this.hasParentTransaction)
        {
            throw new ChildCommittedFailures(failures: failures, child: this);
        }

        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }

        throw new AggregateException(failures);
    }

    // Commits the next after-last action, or last action that an after-last action queued. The
    // transaction sets the Committed outcome before these actions run. Thus, a throw does not fail
    // the transaction, and does not discard the actions after it. The throw goes to the deferred
    // failures. Before, a throw went to the failure path. The failure path discarded the after-last
    // actions that were in the queue, on a transaction that committed. Thus, an after-last action
    // after the throw did not run. Examples are the start of a MapAsync item and the post of a
    // different ListenOn.
    //
    // isLastQueue is true where the queue holds last actions. An after-last action queued them, thus
    // they commit after the outcome became Committed. A throw from one can leave its cell without
    // the value that the transaction computed. Thus, the outcome then becomes Failed. A reader that
    // read Committed before the throw uses the carried value. Today, only the scheduler of a binding
    // queues such a last action.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CommitNext(SpillQueue<LastEntry> queue, bool isLastQueue)
    {
        // The entry leaves the queue before its commit, as in the other drains.
        LastEntry entry = queue.Dequeue();

        try
        {
            entry.Commit(this);
        }
        catch (Exception e)
        {
            (this.deferredFailures ??= []).Add(e);

            if (isLastQueue)
            {
                this.outcome?.MarkFailed();
            }
        }
    }

    // Commits each entry of the queue and of its overflow. A throw goes to the deferred failures,
    // and the entries after it commit. See CommitNext for isLastQueue.
    private void CommitEach(SpillQueue<LastEntry> queue, bool isLastQueue)
    {
        while (queue.Count > 0)
        {
            LastEntry entry = queue.Dequeue();

            try
            {
                entry.Commit(this);
            }
            catch (Exception e)
            {
                (this.deferredFailures ??= []).Add(e);

                if (isLastQueue)
                {
                    this.outcome?.MarkFailed();
                }
            }
        }

        if (queue.More is not { } overflow)
        {
            return;
        }

        while (overflow.Count > 0)
        {
            LastEntry entry = overflow.Take();

            try
            {
                entry.Commit(this);
            }
            catch (Exception e)
            {
                (this.deferredFailures ??= []).Add(e);

                if (isLastQueue)
                {
                    this.outcome?.MarkFailed();
                }
            }
        }

        queue.EndOverflow();
    }

    /// <summary>
    ///     The failure path. Gives the releases to the after-release queue, runs the
    ///     discards, and forgets the work of this transaction. A discard that throws
    ///     does not stop this method. Each such throw goes to the deferred failures,
    ///     and the caller throws the cause first and then those throws. A throw from
    ///     a release comes after them, in an <see cref="AggregateException" />, when
    ///     the releases run after the lock is free.
    /// </summary>
    /// <remarks>
    ///     Close comes here when a step of the transaction throws, and Apply comes
    ///     here when the body of the transaction throws. The two give the same
    ///     result: no send of the transaction reaches the graph, and each cell holds
    ///     its previous value.
    /// </remarks>
    private void Discard(Exception transactionException)
    {
        // Before each release and each discard. Thus, an action that one of those gives to a
        // different thread reads the correct answer.
        this.outcome?.MarkFailed();

        // A failure discards the sends of this transaction, and not the graph that it made. A link
        // that the body made is inactive until Close activates it, and Close does not run after a
        // throw from the body. Thus, this activates those links, as Close does first. Otherwise, a
        // stream or a cell that this transaction made never fires. A cache that keeps such an
        // object, as a collection keeps its router, then fails for each later transaction.
        if (this.targetsToActivate != null)
        {
            foreach (Node.Target target in this.targetsToActivate)
            {
                target.IsActivated = true;
            }

            if (this.targetsToActivate.More != null)
            {
                ActivateOverflow(this.targetsToActivate.More);
            }

            this.targetsToActivate = null;
        }

        // This also stops the last phase, because the discard is not part of that phase. A throw in
        // the last phase comes here. The code above in Discard does not read the phase. It only
        // writes the outcome and the IsActivated field of each link. Thus, one write here is enough.
        // The discard is not the drain, thus InDrain is false from here.
        this.phase = Phase.AfterTheLastPhase;

        // The releases come first. Each entry that remains here kept no promise, because this
        // transaction stops before it runs, and the queues below hold that deferred work. An
        // entry that ran, and an entry that threw, are out of the queue and are not here.
        //
        // A child holds the queues of its root, and the posts of the root and of each other child
        // are in them. Thus, a child releases nothing here. Its root removes what the child added,
        // and gives those releases to the after-release queue. See DropChildWork. Each release runs
        // after the lock is free. See ReleaseAfterTheLock.
        while (!this.hasParentTransaction && this.postQueue?.Count > 0)
        {
            if (this.postQueue.Dequeue().OnFailure is { } onFailure)
            {
                ReleaseAfterTheLock(onFailure: onFailure, cause: transactionException);
            }
        }

        // All of these become null and SodaFlow does not call Clear. The transaction
        // stops here, thus this releases the queues and not to empty them for a
        // second use. Clear keeps the list or the queue, and its backing array, at the
        // capacity that the failed transaction made. The scope of the parent holds a nested
        // transaction until the parent completes. Null is already the correct empty state,
        // because SodaFlow allocates each of these on first use and each reader tests
        // for null. Thus, no later code can fail on it. A failed transaction gives no queue back
        // as a spare. See GiveBackQueues.
        this.sendQueue = null;

        // Each discard below has a try of its own. A throw must not leave work of this transaction
        // in the static queues, where the next transaction runs it. It must also not skip the
        // discards after it, because each discard resets the state that queued its action. The
        // caller gives the cause first and each throw of a discard after it. See
        // ThrowCauseThenDeferred.
        while (!PrioritizedQueue.IsEmpty())
        {
            // ReSharper disable once NullableWarningSuppressionIsUsed - PrioritizedQueue.Dequeue() will not
            // return null if PrioritizedQueue.IsEmpty() is false.
            Entry e = PrioritizedQueue.Dequeue()!;

            try
            {
                e.Discard(transactionException);
            }
            catch (Exception failure)
            {
                this.DeferDiscardFailure(failure);
            }

            e.Dispose();
        }

        // A sample action that did not run reads no value. An action that ran does nothing in its
        // discard. The discard of an action that did not run can give work to the
        // transaction that the failure opens. See RunAfterFailure. The list that ran when a sample
        // threw comes first, because its samples came first.
        if (samplesInRun is { } inRun)
        {
            samplesInRun = null;
            DiscardSamples(samples: inRun, samplePhaseThrew: true);
        }

        if (this.sampleQueue is { } samples)
        {
            this.sampleQueue = null;
            DiscardSamples(samples: samples, samplePhaseThrew: false);
        }

        // A link action that did not run makes no link, and its discard removes its pin.
        if (LinkActions.Count > 0)
        {
            foreach (LinkEntry link in LinkActions)
            {
                try
                {
                    link.Action.Discard();
                }
                catch (Exception failure)
                {
                    this.DeferDiscardFailure(failure);
                }
            }

            ClearLinkActions();
        }

        // A last action that did not run commits nothing. Its discard action resets the state
        // that the commit resets, thus the next transaction starts as if this one did not occur.
        while (this.lastQueue?.Count > 0)
        {
            this.DiscardOne(this.lastQueue.Dequeue());
        }

        if (this.lastQueue?.More is { } moreLast)
        {
            DiscardOverflow(transaction: this, overflow: moreLast);
        }

        this.lastQueue = null;

        while (this.afterLastQueue?.Count > 0)
        {
            this.DiscardOne(this.afterLastQueue.Dequeue());
        }

        if (this.afterLastQueue?.More is { } moreAfterLast)
        {
            DiscardOverflow(transaction: this, overflow: moreAfterLast);
        }

        this.afterLastQueue = null;

        // A child keeps the two fields. Its root reads them after this, for a queue that the
        // child made. See TakeQueuesOf.
        if (!this.hasParentTransaction)
        {
            this.postQueue = null;
            this.splitQueue = null;
        }

        // A throw from a release comes after the exception of the transaction, when the releases
        // run after the lock is free. See RunAfterRelease.
    }

    // Takes a spare list, or makes a list when a different transaction holds the spare.
    // Takes a spare list, or makes a list when a different transaction holds the spare.
    private static SpillList<T> TakeSpare<T>(ref SpillList<T>? spare)
    {
        SpillList<T>? list = spare;

        if (list == null)
        {
            return [];
        }

        spare = null;

        return list;
    }

    // Gives a list back as the spare, as GiveBack does for a plain list. A list with an overflow
    // has more than SpareCapacity entries, thus it does not go back.
    private static void GiveBack<T>(SpillList<T> list, ref SpillList<T>? spare)
    {
        if (spare == null && list.Capacity <= SpareCapacity)
        {
            list.Clear();
            spare = list;
        }
    }

    // Adds a sample to the overflow of its list. A sample goes to the overflow only when the list is
    // full. The list does not get entries during the run of its samples, thus the overflow cannot
    // get a sample before the list is full.
    //
    // Each add calls this only from the branch that a small transaction does not use, and gives
    // the fields and not an entry. The constructor of SampleEntry takes its parameters by
    // reference. A second call to it in the add gives the JIT a call that it does not inline. The
    // parameters then have addresses, and the JIT cannot use their constant values. On .NET 10,
    // the same shape in the add of a last entry cost a send to a fan-out of eight maps about 7%.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Spill(SpillList<SampleEntry> samples, Action? action, ISampleAction? sampler) =>
        (samples.More ??= new BlockQueue<SampleEntry>()).Add(new SampleEntry(action: action, sampler: sampler));

    // Activates the targets of an overflow. The sequence of the targets has no effect here.
    private static void ActivateOverflow(BlockQueue<Node.Target> targets)
    {
        foreach (Node.Target target in targets)
        {
            target.IsActivated = true;
        }
    }

    // Discards each sample action of a list and of its overflow. An entry that ran discards too, and
    // a sample that has a value does nothing there.
    private static void DiscardSamples(SpillList<SampleEntry> samples, bool samplePhaseThrew)
    {
        foreach (SampleEntry s in samples)
        {
            s.Discard(samplePhaseThrew);
        }

        if (samples.More is { } overflow)
        {
            foreach (SampleEntry s in overflow)
            {
                s.Discard(samplePhaseThrew);
            }
        }
    }

    // Discards the entries of an overflow, after the entries of its queue.
    private static void DiscardOverflow(TransactionInternal transaction, BlockQueue<LastEntry> overflow)
    {
        while (overflow.Count > 0)
        {
            transaction.DiscardOne(overflow.Take());
        }
    }

    // Discards one last entry or after-last entry, and keeps its throw. See Discard.
    private void DiscardOne(in LastEntry entry)
    {
        try
        {
            entry.Discard(this);
        }
        catch (Exception failure)
        {
            this.DeferDiscardFailure(failure);
        }
    }

    // Keeps the throw of a discard. The caller of the transaction gets it after the cause. See
    // Discard.
    private void DeferDiscardFailure(Exception failure) => (this.deferredFailures ??= []).Add(failure);

    private static List<T> TakeSpare<T>(ref List<T>? spare)
    {
        List<T>? list = spare;

        if (list == null)
        {
            return [];
        }

        spare = null;

        return list;
    }

    // Gives a list back as the spare, clear, when no spare is there and when the list is not
    // larger than SpareCapacity. The caller sets its own field to null first. See GiveBackQueues.
    private static void GiveBack<T>(List<T> list, ref List<T>? spare)
    {
        if (spare == null && list.Capacity <= SpareCapacity)
        {
            list.Clear();
            spare = list;
        }
    }

    // Takes a spare queue of last entries, or makes a queue when a different transaction holds
    // the spare. The last queue and the after-last queue each have a spare.
    private static SpillQueue<LastEntry> TakeQueue(ref SpillQueue<LastEntry>? spare)
    {
        SpillQueue<LastEntry>? queue = spare;

        if (queue == null)
        {
            return new SpillQueue<LastEntry>();
        }

        spare = null;

        return queue;
    }

    // Gives a queue of last entries back as the spare, clear, as GiveBack does for a list.
    private static void GiveBack(SpillQueue<LastEntry> queue, ref SpillQueue<LastEntry>? spare)
    {
        if (spare == null && queue.Capacity <= SpareCapacity)
        {
            queue.Clear();
            spare = queue;
        }
    }

    /// <summary>
    ///     Gives the queues of a committed transaction back as spares, for the
    ///     next transaction.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A queue goes back clear. An entry in a spare keeps its objects alive,
    ///         and the next transaction runs it. The last queue and the after-last
    ///         queue are empty here, because Close drains the two until both are
    ///         empty. That includes a last action that an after-last action adds.
    ///         The list of targets holds each target of this transaction, because
    ///         Close reads it and does not clear it. The sample loop in Close gives
    ///         back each sample list after it ran.
    ///     </para>
    ///     <para>
    ///         A failed transaction does not come here. Its queues can hold entries
    ///         that did not run, and the failure path is rare. Thus, Discard sets
    ///         them to null, as before.
    ///     </para>
    ///     <para>
    ///         A queue goes back only when no spare is there, and only when it is not
    ///         larger than <see cref="SpareCapacity" />. Otherwise, the collector
    ///         takes it, as before.
    ///     </para>
    /// </remarks>
    private void GiveBackQueues()
    {
        if (this.sendQueue is { } sends)
        {
            this.sendQueue = null;
            GiveBack(list: sends, spare: ref spareSendQueue);
        }

        // Close activated each target before the sends. A link after that point is active when
        // it is made, and it does not come to this list. Thus, no code reads the list after this.
        if (this.targetsToActivate is { } targets)
        {
            this.targetsToActivate = null;
            GiveBack(list: targets, spare: ref spareTargets);
        }

        if (this.lastQueue is { } lasts)
        {
            this.lastQueue = null;
            GiveBack(queue: lasts, spare: ref spareLastQueue);
        }

        if (this.afterLastQueue is { } afterLasts)
        {
            this.afterLastQueue = null;
            GiveBack(queue: afterLasts, spare: ref spareAfterLastQueue);
        }
    }

    // Runs the samples of a list, and then of its overflow, in sequence. A sample that reads a loop
    // with no definition gives no value, as an entry of the drain does, and the next sample runs
    // (B189). Each later read of that value throws the same exception. Each other throw stops the
    // run and fails the transaction. The catch is around the loop and not in each sample, as in the
    // drain. A sample that does not throw runs as before.
    private void RunSamples(SpillList<SampleEntry> samples)
    {
        int next = 0;

        while (true)
        {
            try
            {
                // ReSharper disable once ForCanBeConvertedToForeach - The catch reads the position.
                for (; next < samples.Count; next++)
                {
                    samples[next].Run(this);
                }

                break;
            }
            catch (Exception failure) when (SwitchFailure.IsLoopNotDefined(failure))
            {
                next++;
            }
        }

        if (samples.More != null)
        {
            this.RunOverflow(samples.More);
        }
    }

    // Runs the samples of an overflow, in sequence, after the samples of its list. A loop with no
    // definition gives no value here too. The overflow has no index, thus the run starts again after
    // each such throw and goes past the samples that ran. Only a list above LargestQueue has an
    // overflow.
    private void RunOverflow(BlockQueue<SampleEntry> samples)
    {
        int ran = 0;

        while (true)
        {
            try
            {
                int position = 0;

                foreach (SampleEntry s in samples)
                {
                    if (position++ < ran)
                    {
                        continue;
                    }

                    s.Run(this);
                    ran++;
                }

                return;
            }
            catch (Exception failure) when (SwitchFailure.IsLoopNotDefined(failure))
            {
                ran++;
            }
        }
    }

    // Commits the entries of an overflow, after a drain emptied its queue. A commit can add an
    // entry. While the overflow holds entries, the add goes to it. Thus, the entries keep their
    // sequence, and the queue stays empty. When the overflow is empty, this removes it, and the
    // next add goes to the queue again.
    private void CommitOverflow(SpillQueue<LastEntry> queue)
    {
        if (queue.More is not { } overflow)
        {
            return;
        }

        while (overflow.Count > 0)
        {
            overflow.Take().Commit(this);
        }

        queue.EndOverflow();
    }

    // Counts one more step of a chain of deferred work, and gives false at the limit. There, the
    // drain stops. This removes the work that remains, and none of that work started. A post in it
    // does not run, thus its release runs, with the exception of the limit as the cause. The
    // transactions of the steps before this one committed, and their values stay in the graph.
    private bool CountStep(ref int count, ref List<Exception>? failures)
    {
        if (count < DeferredChainLimit)
        {
            count++;

            return true;
        }

        DeferredChainLimitException limit = new(DeferredChainLimitException.MessageFor(DeferredChainLimit));

        (failures ??= []).Add(limit);

        // Each post that remains gets the end of the limit. Its release runs after the lock is
        // free, with no transaction open. Thus, a post from a release runs then, in a transaction
        // of its own, and not in this drain.
        while (this.postQueue?.Count > 0)
        {
            if (this.postQueue.Dequeue().OnFailure is { } onFailure)
            {
                ReleaseAfterTheLock(onFailure: onFailure, cause: limit);
            }
        }

        this.splitQueue?.Clear();

        return false;
    }

    // A child that found no queue here made one for itself. This transaction keeps that queue as
    // its own. Thus, the drain finds the work of that child, and each child after it adds to the
    // same queue.
    private void TakeQueuesOf(TransactionInternal child)
    {
        this.postQueue ??= child.postQueue;
        this.splitQueue ??= child.splitQueue;
    }

    // Removes from the two queues each entry after the counts at the start of a child, because
    // the child failed. Each post that goes kept no promise, thus its release runs, with the
    // failure of the child as the cause, after the lock is free. The caller throws the cause, as
    // the caller of Discard does. A throw from a release comes after it. See RunAfterRelease.
    private void DropChildWork(int firstPost, int firstSplit, Exception cause)
    {
        Queue<PostEntry>? posts = this.postQueue;

        // A release runs after the lock is free, thus it adds nothing to this queue. One pass
        // keeps the posts from before the child and releases the others.
        if (posts != null && posts.Count > firstPost)
        {
            // A queue gives no access to its end. This removes each entry. It adds the entries
            // from before the child again, in their sequence, and releases the others. A child
            // fails rarely, thus this read of the full queue is not a cost of the usual path.
            int count = posts.Count;

            for (int i = 0; i < count; i++)
            {
                PostEntry entry = posts.Dequeue();

                if (i < firstPost)
                {
                    posts.Enqueue(entry);

                    continue;
                }

                if (entry.OnFailure != null)
                {
                    ReleaseAfterTheLock(onFailure: entry.OnFailure, cause: cause);
                }
            }
        }

        if (this.splitQueue is { } splits && splits.Count > firstSplit)
        {
            splits.RemoveRange(index: firstSplit, count: splits.Count - firstSplit);
        }
    }

    // Puts the splits of one round in the sequence of their positions, and keeps the sequence of
    // arrival for one position. One split gives its items in the sequence of their positions.
    // Thus, the usual round needs no sort, and the test for that allocates nothing.
    private static void SortByPosition(List<SplitEntry> round)
    {
        for (int i = 1; i < round.Count; i++)
        {
            if (round[i].Index < round[i - 1].Index)
            {
                round.Sort(SplitEntry.ByPosition);

                return;
            }
        }
    }

    // One split: the position of its item, its number in the sequence of arrival, and the items that
    // send the item. A readonly struct of sixteen bytes, because a transaction makes one for each
    // item of each split.
    private readonly struct SplitEntry(in int index, in int sequence, in ISplitItems items)
    {
        // The sort of the list is not stable, thus the sequence of arrival is part of the key.
        // One delegate for the process: a sort then allocates no delegate.
        internal static readonly Comparison<SplitEntry> ByPosition =
            static (x, y) => x.Index != y.Index ? x.Index.CompareTo(y.Index) : x.sequence.CompareTo(y.sequence);

        private readonly int sequence = sequence;

        public int Index { get; } = index;

        public ISplitItems Items { get; } = items;
    }

    // Removes the actions of the rounds that are open, at the limit of the depth. The rounds are
    // locals of the drain, thus nothing keeps them after it. This removes their actions now, because
    // the posts and the releases after the limit run while the drain is on the stack.
    private static void DropOpenRounds(Stack<OpenRound>? open)
    {
        while (open?.Count > 0)
        {
            open.Pop().Round.Clear();
        }
    }

    // Gives the spare stack of this thread, or a new one, and leaves no spare. See spareOpenRounds.
    private static Stack<OpenRound> TakeOpenRounds()
    {
        Stack<OpenRound> open = spareOpenRounds ?? new Stack<OpenRound>();

        spareOpenRounds = null;

        return open;
    }

    // A round of splits that has positions left, below the round that runs now. Next is the start
    // of its next position, and Depth is its depth in the tree of the splits.
    private readonly struct OpenRound(List<SplitEntry> round, int next, int depth)
    {
        public List<SplitEntry> Round { get; } = round;

        public int Next { get; } = next;

        public int Depth { get; } = depth;
    }

    // One posted action, with the action to run where the posted one keeps no promise. A readonly
    // struct, because a transaction makes one for each posted action, and the type is private.
    private readonly struct PostEntry(Action<TransactionInternal> action, Action<Exception>? onFailure)
    {
        public Action<TransactionInternal> Action { get; } = action;

        // Null where the caller of Post gave no release. Most posted actions keep no promise to
        // code that waits, thus most entries have none.
        public Action<Exception>? OnFailure { get; } = onFailure;
    }

    // The phases of a transaction, in their sequence. One field of one byte holds the phase. Before,
    // two flags made each transaction 8 bytes larger, and each send makes a transaction.
    private enum Phase : byte
    {
        // The body runs. A link that the body makes is inactive until Close or Discard activates it.
        Body,

        // Close runs the sends of the body. The links that the body made are active. The function
        // that combines two sends to one sink runs here, and a send from that function joins the
        // queue. A transaction with no send skips this phase.
        Sending,

        // The drain. The links that the body made are active, and a new link is active
        // immediately. Close sets this after the sends of the body. A send throws in this phase,
        // because no step runs it. See RefusesSend. Before, a send from the function of a lift or
        // a merge got into the queue. The late-work check then failed the transaction after its
        // last actions committed (B160).
        TargetsActivated,

        // From the end of the drain through the after-last loop. The last phase reads no value. It
        // only commits and publishes the values that the drain computed. User code does not run in
        // it, thus this rule applies to the code of SodaFlow. A send, a sample action, and the force
        // of a first value throw in it. See ThrowIfInLastPhase. A prioritized action is not guarded
        // here, because it is on the path of each firing. The late-work check at the end of Close
        // fails a transaction that queues one in this phase.
        LastPhase,

        // Part of the last phase: Close commits the last queue. A last action that throws then does
        // not fail the transaction. The catch of Close adds the throw to the deferred failures, and
        // starts the try again at the drain. See Close. This is a phase and not a flag, because a
        // fifth field of one byte made each transaction 8 bytes larger.
        CommittingLast,

        // After the last phase: the late-work check, the posted actions, and the splits. Discard also
        // sets this. A send throws in it, because no drain follows. A sample action and the force
        // of a first value do not throw in it. The work of a discard can read a cell for the first
        // time. Before, the phase went back to TargetsActivated here.
        AfterTheLastPhase
    }

    // The throws of a posted child that committed, and that child. The child throws this from its
    // Close, and its parent adds the throws to the deferred failures. No code outside this class
    // catches it.
    private sealed class ChildCommittedFailures(in List<Exception> failures, in TransactionInternal child) : Exception
    {
        public TransactionInternal Child { get; } = child;

        public List<Exception> Failures { get; } = failures;
    }

    // The handle that OnStartImpl gives. A disposal removes the hook from the next transaction
    // on, and a second disposal does nothing.
    private sealed class StartHookRegistration(in Action hook) : IDisposable
    {
        // Null after the disposal that removed the hook.
        private Action? hook = hook;

        public void Dispose()
        {
            lock (TransactionLock)
            {
                if (this.hook is not { } removed)
                {
                    return;
                }

                this.hook = null;

                int index = Array.IndexOf(array: onStartHooks, value: removed);
                Action[] hooks = new Action[onStartHooks.Length - 1];

                Array.Copy(
                    sourceArray: onStartHooks,
                    sourceIndex: 0,
                    destinationArray: hooks,
                    destinationIndex: 0,
                    length: index);

                Array.Copy(
                    sourceArray: onStartHooks,
                    sourceIndex: index + 1,
                    destinationArray: hooks,
                    destinationIndex: index,
                    length: hooks.Length - index);

                onStartHooks = hooks;
            }
        }
    }

    // One queued send, with its values as fields. A closure and a delegate were two objects for
    // each send from outside a transaction, and this is one.
    internal abstract class SendEntry
    {
        internal abstract void Run(TransactionInternal transaction);
    }

    // One last action, with the alternative action for a transaction that fails. A readonly
    // struct, because a transaction makes one for each last action, and the type is private.
    // Three fields, as before the object form: a fourth field made the queue's array larger,
    // which showed as 32 bytes on each send.
    private readonly struct LastEntry(in Action? commit, in Action? discard, in ILastAction? lastAction)
    {
        // Null for an entry that holds an object in place of delegates.
        private readonly Action? commit = commit;

        // Null where the last action leaves no state that a failure must reset.
        private readonly Action? discard = discard;

        // An object that commits and resets itself, where two delegates cost two allocations.
        private readonly ILastAction? lastAction = lastAction;

        // One method for each phase and both types of entry, thus each queue runs an entry in the
        // same manner, whichever type it holds.
        public void Commit(TransactionInternal transaction)
        {
            this.commit?.Invoke();
            this.lastAction?.Commit(transaction);
        }

        public void Discard(TransactionInternal transaction)
        {
            this.discard?.Invoke();
            this.lastAction?.Discard(transaction);
        }
    }

    // One sample action: a delegate, or an object that reads for itself.
    private readonly struct SampleEntry(in Action? action, in ISampleAction? sampler)
    {
        private readonly Action? action = action;
        private readonly ISampleAction? sampler = sampler;

        public void Run(TransactionInternal transaction)
        {
            this.action?.Invoke();
            this.sampler?.Sample(transaction);
        }

        // A delegate has no discard.
        public void Discard(bool samplePhaseThrew) => this.sampler?.Discard(samplePhaseThrew);
    }

    internal abstract class Entry : IDisposable
    {
        public readonly Node Node;
        public bool InPq;
        public Entry? PqNext;
        public Entry? PqPrev;
        public int PqRank;

        // The position of this entry in Node.Entries. Thus, removal needs no examination and no
        // move. A value of -1 means "not in the list". This also makes a second call to
        // Dispose do nothing, and prevents the removal of the entry that is now at that
        // position.
        private int nodeEntryIndex;

        // An entry on a node of the null rank goes into no list, as an entry on the rank-zero node
        // does not. The rank of such a node does not change, and a rerank is the only reader of the
        // list. Before, the list of the shared null node of each type grew to the largest transaction
        // and kept its size (O61).
        protected Entry(Node node)
        {
            this.Node = node;
            this.PqRank = node.Rank;
            this.nodeEntryIndex = node.Rank == Node.NullRank ? -1 : node.AddEntry(this);
        }

        // An entry on the shared rank-zero node. It goes into no list, because the rank of the
        // node does not change, and a rerank is the only reader of the list. Dispose then finds
        // the index below zero and does nothing.
        // ReSharper disable once UnusedMember.Global - SwitchSAction.FirstSelection calls it with no
        // base call written.
        protected Entry()
        {
            this.Node = Node.RankZero;
            this.nodeEntryIndex = -1;
        }

        public void Dispose()
        {
            int index = this.nodeEntryIndex;

            if (index < 0)
            {
                return;
            }

            this.nodeEntryIndex = -1;

            // Move the last entry into this position and do not move the entries after it. A wide
            // fan-in makes the repeated RemoveAt(0) that this code replaces quadratic in the
            // number of entries. Cell.Lift on N cells is such a fan-in, because it links all N
            // cells to one node.
            //
            // The move changes the sequence of the list, and a change of rank must keep the
            // sequence of the entries of a node. Thus, the node records the move, and CheckRegen
            // then reads the sequence from the queue. The record costs one write here, and only
            // for a node that has two or more entries.
            // ReSharper disable once NullableWarningSuppressionIsUsed - Node.AddEntry() was called in the constructor
            // so this.Node.Entries cannot be null here.
            List<Entry> entries = this.Node.Entries!;
            int last = entries.Count - 1;

            if (index != last)
            {
                Entry moved = entries[last];
                entries[index] = moved;
                moved.nodeEntryIndex = index;
                this.Node.EntriesMoved = true;
            }

            entries.RemoveAt(last);
        }

        // Puts this entry at a position of Node.Entries. EntryPriorityQueue.ChangeRankInSequence
        // writes the list again in the sequence of the queue.
        internal void MoveInNode(List<Entry> entries, int index)
        {
            entries[index] = this;
            this.nodeEntryIndex = index;
        }

        // A subclass holds the state that the queued work needs, as fields. Thus, a caller on a
        // frequent path does not allocate a closure and a delegate and also the entry.
        public abstract void Execute(TransactionInternal transaction);

        // A transaction that fails calls this, and not Execute, for each entry that did not run. The
        // cause is the exception that failed the transaction.
        public virtual void Discard(Exception cause)
        {
        }

        // Execute read a loop with no definition, and the drain continues. No code can define that
        // loop, thus each later run throws the same exception. An entry whose operator has more
        // than one input stops that operator here. See OnceGate.
        public virtual void StopAfterALoopNotDefined()
        {
        }
    }

    // The general entry. Use it at a call site that runs one time for each construction, or
    // one time for each transaction, because such a site gets no benefit from the removal of the
    // delegate.
    private sealed class ActionEntry(in Node node, in Action<TransactionInternal> action) : Entry(node)
    {
        private readonly Action<TransactionInternal> action = action;

        public override void Execute(TransactionInternal transaction) => this.action(transaction);
    }

    private sealed class DiscardableActionEntry(Node node, Action<TransactionInternal> action, Action discard)
        : Entry(node)
    {
        // ReSharper disable once ReplaceWithPrimaryConstructorParameter - This field is needed so action is not
        // captured into a mutable variable.
        private readonly Action<TransactionInternal> action = action;

        // ReSharper disable once ReplaceWithPrimaryConstructorParameter - This field is needed so discard is not
        // captured into a mutable variable.
        private readonly Action discard = discard;

        public override void Execute(TransactionInternal transaction) => this.action(transaction);

        public override void Discard(Exception cause) => this.discard();
    }

    // A list of a transaction, and its overflow. See LargestQueue. The overflow is on the list and
    // not on the transaction, because each send makes a transaction, and a field there costs each
    // of them. A list goes back as a spare only below SpareCapacity, thus never with an overflow.
    // This derives from List and does not hold one. Thus, an add calls the same method as an add
    // to a plain list, and the path of a small transaction stays as it was.
    private sealed class SpillList<T> : List<T>
    {
        internal BlockQueue<T>? More { get; set; }
    }

    // A queue of a transaction, and its overflow, as SpillList is for a list. This is a ring buffer
    // of its own, and not a Queue. A Queue tests for a full array in each add, and a test for room
    // came after that test. On .NET 10, that was four more instructions on each stream that fires,
    // and a send through a Choose measured about 3% slower. Here, one compare in Enqueue does the
    // two tests. Internal for its tests.
    internal sealed class SpillQueue<T>
    {
        private int head;
        private T[] items = [];

        // Enqueue takes its slow path at this count. It is the length of the array while the
        // overflow is empty, and 0 while the overflow holds entries. Thus, while the overflow
        // holds entries, each add goes to it, and the entries keep their sequence.
        private int limit;
        private int tail;

        internal int Capacity => this.items.Length;

        internal int Count { get; private set; }

        internal BlockQueue<T>? More { get; private set; }

        internal void Clear()
        {
            if (this.Count > 0)
            {
                Array.Clear(array: this.items, index: 0, length: this.items.Length);
            }

            this.Count = 0;
            this.head = 0;
            this.tail = 0;
        }

        internal T Dequeue()
        {
            if (this.Count == 0)
            {
                ThrowEmpty();
            }

            T[] array = this.items;
            int index = this.head;
            T item = array[index];

            // The entry goes out of the array. Thus, the array does not keep its objects alive.
            // ReSharper disable once NullableWarningSuppressionIsUsed - The slot is out of the queue, and only an add writes it before a later read.
            array[index] = default!;
            int next = index + 1;
            this.head = next == array.Length ? 0 : next;
            this.Count--;

            return item;
        }

        internal void Enqueue(T item)
        {
            if (this.Count >= this.limit)
            {
                this.EnqueueSlow(item);

                return;
            }

            T[] array = this.items;
            int index = this.tail;
            array[index] = item;
            int next = index + 1;
            this.tail = next == array.Length ? 0 : next;
            this.Count++;
        }

        // The overflow is empty. The next add goes to the array again.
        internal void EndOverflow()
        {
            this.More = null;
            this.limit = this.items.Length;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowEmpty() => throw new InvalidOperationException("The queue is empty.");

        // An add that finds the array full, or an overflow that holds entries. The array doubles up
        // to LargestQueue entries. After that, the add starts the overflow.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void EnqueueSlow(T item)
        {
            if (this.More != null)
            {
                this.More.Add(item);

                return;
            }

            if (this.items.Length >= LargestQueue)
            {
                this.More = new BlockQueue<T>();
                this.More.Add(item);
                this.limit = 0;

                return;
            }

            this.Grow();
            this.Enqueue(item);
        }

        // Copies the entries to an array of two times the length, from the head, and starts them
        // at 0.
        private void Grow()
        {
            T[] array = this.items;
            T[] grown = new T[array.Length == 0 ? 4 : array.Length * 2];

            if (this.Count > 0)
            {
                int first = Math.Min(val1: this.Count, val2: array.Length - this.head);

                Array.Copy(
                    sourceArray: array,
                    sourceIndex: this.head,
                    destinationArray: grown,
                    destinationIndex: 0,
                    length: first);

                Array.Copy(
                    sourceArray: array,
                    sourceIndex: 0,
                    destinationArray: grown,
                    destinationIndex: first,
                    length: this.Count - first);
            }

            this.items = grown;
            this.head = 0;
            this.tail = this.Count;
            this.limit = grown.Length;
        }
    }
}

/// <summary>
///     The action of a link that can stop, to break a cycle that a new link makes. It can
///     also be the owner of the demand node that the link goes into. See
///     Node.LinkAfterTheCycleBreaks.
/// </summary>
internal interface ICycleBreak
{
    /// <summary>
    ///     Stops the link if it can stop in this transaction. The owner of the link
    ///     then makes its selection again later in the transaction.
    /// </summary>
    /// <param name="transaction">The open transaction.</param>
    /// <param name="link">The link on the path of the cycle.</param>
    /// <returns>True when the link stopped.</returns>
    bool TryBreak(TransactionInternal transaction, Node.Target link);
}

/// <summary>
///     A last action that makes a link, which can throw
///     <see cref="DependencyCycleException" />. See
///     <see cref="TransactionInternal.LastLink" />.
/// </summary>
internal interface ILinkAction
{
    /// <summary>Makes the link.</summary>
    /// <returns>
    ///     The value that <see cref="Unlink" /> needs, or null when no link
    ///     replaced an earlier link.
    /// </returns>
    object? Link(TransactionInternal transaction);

    /// <summary>
    ///     Removes the link that <see cref="Link" /> made. A link action after
    ///     this one threw. The transaction then calls <see cref="Reattach" />.
    /// </summary>
    void Unlink(TransactionInternal transaction, object undo);

    /// <summary>
    ///     Makes again each previous link that a break of a cycle stopped before
    ///     <see cref="Link" /> ran. A link action threw, and the transaction removed
    ///     each new link before this call. An action that stopped no link does nothing.
    /// </summary>
    void Reattach(TransactionInternal transaction);

    /// <summary>
    ///     The transaction failed before <see cref="Link" /> ran, or
    ///     <see cref="Link" /> threw.
    /// </summary>
    void Discard();
}

/// <summary>
///     A link action and the value that its undo needs.
/// </summary>
internal readonly struct LinkEntry(in ILinkAction action, in object? undo)
{
    public readonly ILinkAction Action = action;
    public readonly object? Undo = undo;
}

/// <summary>
///     An object that a transaction commits or resets at its end, registered with
///     <see cref="TransactionInternal.Last(ILastAction)" />. A behavior is one, thus
///     a hold allocates no delegate for its update.
/// </summary>
internal interface ILastAction
{
    /// <summary>Applies the state that the transaction gave this object.</summary>
    /// <remarks>
    ///     A commit must not throw. A commit that throws does not stop the
    ///     other commits, and the transaction stays committed. No discard runs,
    ///     also for the object that threw. Thus, this object must not stay half
    ///     done after a throw. The caller of the transaction gets the exception
    ///     after the posted actions.
    /// </remarks>
    void Commit(TransactionInternal transaction);

    /// <summary>Forgets the state that the failed transaction gave this object.</summary>
    void Discard(TransactionInternal transaction);
}

/// <summary>
///     An object that reads a value in the sample phase of a transaction, registered
///     with <see cref="TransactionInternal.Sample(ISampleAction)" />.
/// </summary>
internal interface ISampleAction
{
    /// <summary>Reads the value in the sample phase of the transaction.</summary>
    void Sample(TransactionInternal transaction);

    /// <summary>
    ///     The transaction failed, and its sample phase did not complete. A discard
    ///     must not throw.
    /// </summary>
    /// <param name="samplePhaseThrew">
    ///     True when an action of the sample phase threw. The caller of the
    ///     transaction then gets that exception. This action can be after that one,
    ///     or before it, or the one that threw.
    /// </param>
    void Discard(bool samplePhaseThrew);
}
