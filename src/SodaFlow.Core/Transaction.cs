using System;
using System.Collections.Generic;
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
    ///     transaction runs when it closes. The drain counts the rounds of splits.
    ///     It also counts the generations of posts after the last round. The posts
    ///     that one generation makes are the next generation.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A value that goes back to its own source through a split makes one
    ///         more round each time. A posted action that posts makes one more
    ///         generation each time. With nothing to stop it, the drain in
    ///         <see cref="Close" /> does not end. The thread that closed the
    ///         transaction stays in it, and nothing throws. When one of the two
    ///         counts is at this limit, the drain stops and throws
    ///         <see cref="DeferredChainLimitException" />.
    ///     </para>
    ///     <para>
    ///         The limit is on the depth of the chain and not on the number of
    ///         deferred transactions. A split of one list of a million items is a
    ///         million transactions in one round.
    ///     </para>
    ///     <para>
    ///         The count of generations starts again after each round. Each step of
    ///         a chain of splits can make a chain of posts. One count for the two
    ///         kinds is then the product of the two depths.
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

    // Each change replaces the array with a compare-exchange, and no change writes into it.
    // RunStartHooks reads the field one time and runs that array. Thus, a hook that adds or
    // removes a hook changes the next transaction, and not the current run. An add takes no lock,
    // thus it frees no lock and runs no action of PostWhenFree. A removal takes TransactionLock,
    // thus it waits for a run of the hooks on a different thread. See StartHookRegistration.
    private static Action[] onStartHooks = [];

    // The actions that AfterReleaseImpl holds until the lock is free. Only the thread that holds
    // TransactionLock reads or writes this, thus the lock guards it. A field on each transaction
    // cost eight bytes for each transaction. A thread-static list cost a TLS access for each
    // transaction, and on .NET Framework that measured more than the eight bytes.
    private static List<Action>? afterReleaseQueue;

    // The depth of the after-release runs on this thread. See AfterReleaseDepthLimit.
    [ThreadStatic] private static int afterReleaseDepth;

    // True on this thread from the TryEnter of TryApply until its transaction holds the lock. The
    // transaction then gives back the hold of TryApply, before the start hooks. See TryApply.
    [ThreadStatic] private static bool heldByTryApply;

    // The number of holds of TryApply on all threads. A new root transaction reads the
    // thread-static flag only where this is not zero, as with threadsInAfterRelease. A thread
    // counts its hold before it sets the flag, thus it always sees its own count.
    private static int holdsOfTryApply;

    // The actions that wait for the lock to be free, the last added first. See PostWhenFree. Each
    // add and each take is an atomic exchange, thus this needs no lock.
    private static WhenFreeNode? whenFree;

    // True on this thread while it runs the actions of PostWhenFree that it took. See RunWhenFree.
    [ThreadStatic] private static bool runningWhenFree;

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
    private static Queue<LastEntry>? spareLastQueue;
    private static Queue<LastEntry>? spareAfterLastQueue;
    private static List<SampleEntry>? spareSampleQueue;
    private static List<Node.Target>? spareTargets;

    // The last id given. Only the thread that holds the transaction lock changes it.
    private static long lastId;

    private static readonly EntryPriorityQueue PrioritizedQueue = new();

    private readonly bool hasParentTransaction;
    internal bool ActivatedTargets;
    internal int InCallback;

    // The actions that run after the last actions. Only the scheduler of a binding uses this today,
    // to send its posts after the outcome of the transaction is known.
    private Queue<LastEntry>? afterLastQueue;
    private bool isElevated;
    private Queue<LastEntry>? lastQueue;
    private bool obtainedLock;

    // SodaFlow allocates this at the first read of Outcome. A transaction that no code asks about
    // allocates nothing for it.
    private TransactionOutcome? outcome;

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

    private List<SampleEntry>? sampleQueue;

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
    private List<Node.Target>? targetsToActivate;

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
        Apply(code: static (trans, created, c) => c(arg1: trans, arg2: created), state: code);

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
            code: static (trans, _, s) => s.Code(arg1: trans, arg2: s.State),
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
        List<Action>? whenFreeActions = null;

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
                }
            }
        }
        catch (Exception e)
        {
            exception = exception == null ? e : new AggregateException(exception, e);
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

                    whenFreeActions = ExitTheLock();
                }

                localTransaction = null;
            }
        }

        if (afterRelease != null)
        {
            exception = RunAfterRelease(actions: afterRelease, cause: exception);
        }

        if (whenFreeActions != null)
        {
            exception = RunWhenFree(actions: whenFreeActions, cause: exception);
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
    ///     Runs the code as <see cref="Apply{TState,TResult}" /> does, but only when
    ///     the transaction lock is free or this thread holds it.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A thread that must not wait for a different thread calls this. The
    ///         thread of a message loop is an example. A listener in a transaction on
    ///         a different thread can wait for that thread. A wait for the lock then
    ///         never ends. When a different thread holds the lock, this runs nothing
    ///         and answers false. The caller can then give its work to
    ///         <see cref="PostWhenFree" />.
    ///     </para>
    ///     <para>
    ///         This takes the lock with a TryEnter, and then calls
    ///         <see cref="Apply{TState,TResult}" /> with no change. Its transaction
    ///         takes the lock again, and then gives back the hold of the TryEnter
    ///         before the start hooks run. Thus, the actions after the release run
    ///         with the lock free, as they do after
    ///         <see cref="Apply{TState,TResult}" />. This is also true when a start
    ///         hook throws or calls TryApply. Where a transaction is open on this
    ///         thread, this thread holds the lock, and the TryEnter succeeds.
    ///     </para>
    /// </remarks>
    /// <param name="code">The code to run in the transaction.</param>
    /// <param name="state">The state for the code.</param>
    /// <param name="result">The result of the code, or the default when this answers false.</param>
    /// <returns>
    ///     True when the code ran. False when a different thread holds the lock.
    /// </returns>
    internal static bool TryApply<TState, TResult>(
        [InstantHandle] Func<TransactionInternal, bool, TState, TResult> code,
        TState state,
        out TResult result)
    {
        if (!Monitor.TryEnter(TransactionLock))
        {
            // ReSharper disable once NullableWarningSuppressionIsUsed - The answer false says that the result has no value, as with TryGetValue.
            result = default!;

            return false;
        }

        // The flag holds one hold. Where a TryApply on this thread has not yet given back its
        // hold, this TryApply puts back its flag at the end. No code runs in that interval now,
        // because the transaction gives back the hold before the start hooks. This keeps the flag
        // right if that order changes.
        bool heldBefore = heldByTryApply;

        Interlocked.Increment(ref holdsOfTryApply);
        heldByTryApply = true;

        Exception? exception = null;

        try
        {
            result = Apply(
                code: static (transaction, created, s) =>
                {
                    // In an open transaction or in a start hook, no new transaction takes the lock.
                    // This thread still holds the lock after this, thus no action waits for it.
                    _ = ReleaseTheHoldOfTryApply();

                    return s.Code(arg1: transaction, arg2: created, arg3: s.State);
                },
                state: (Code: code, State: state));
        }
        catch (Exception e)
        {
            exception = e;

            // ReSharper disable once NullableWarningSuppressionIsUsed - The throw below leaves this method, thus no caller reads the result.
            result = default!;
        }

        // The transaction did not take the lock, such as at the depth limit. This hold is then the
        // last one, and the actions that wait for a free lock run here.
        List<Action>? whenFreeActions = ReleaseTheHoldOfTryApply();

        heldByTryApply = heldBefore;

        if (whenFreeActions != null)
        {
            exception = RunWhenFree(actions: whenFreeActions, cause: exception);
        }

        if (exception != null)
        {
            ExceptionDispatchInfo.Capture(exception).Throw();
        }

        return true;
    }

    // Answers with the actions that wait for a free lock, where this frees it. See ExitTheLock.
    private static List<Action>? ReleaseTheHoldOfTryApply()
    {
        if (!heldByTryApply)
        {
            return null;
        }

        heldByTryApply = false;
        Interlocked.Decrement(ref holdsOfTryApply);

        return ExitTheLock();
    }

    /// <summary>
    ///     Runs the action on the thread that next frees the transaction lock, after
    ///     it frees it. Where the lock is free now, the action runs now, on this
    ///     thread.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A caller whose <see cref="TryApply{TState,TResult}" /> answered false
    ///         calls this. Thus, the caller does not wait for the lock, and it does
    ///         not try again in a loop. The action runs one time, when the lock is
    ///         free. It runs with no transaction open, as an action after the release
    ///         does. It must not wait, because it runs on a thread that the caller does
    ///         not choose. Post the work to the correct thread.
    ///     </para>
    ///     <para>
    ///         Each thread that frees the lock takes the actions that wait, and runs
    ///         them in the sequence of their adds. That sequence holds among the
    ///         actions that one release takes, and not across two releases. When no
    ///         action waits, the release of a root transaction pays the read of one
    ///         static field. On .NET Framework and .NET Standard, it also pays a full
    ///         fence. A throw from an action does not stop the
    ///         actions after it. It comes out of the call that freed the lock, after
    ///         the exception of that transaction. A throw from an action after the
    ///         release does the same.
    ///     </para>
    ///     <para>
    ///         The actions came from different threads. Thus, the first run of them on a thread
    ///         starts at depth zero of the actions after the release. It does not start at the
    ///         depth of that thread. An action can free the lock again, as an action that runs a
    ///         transaction does. That release takes the actions that wait then, and runs them
    ///         inside the action. That nested run counts up from the depth of the first run. Thus,
    ///         <see cref="AfterReleaseDepthLimit" /> bounds the recursion.
    ///     </para>
    /// </remarks>
    /// <param name="action">The action to run when the lock is free.</param>
    internal static void PostWhenFree(Action action)
    {
        WhenFreeNode node = new(action);
        WhenFreeNode? head = Volatile.Read(ref whenFree);

        while (true)
        {
            node.Next = head;

            WhenFreeNode? found = Interlocked.CompareExchange(location1: ref whenFree, value: node, comparand: head);

            if (ReferenceEquals(objA: found, objB: head))
            {
                break;
            }

            head = found;
        }

        // The thread that held the lock can free it after the try of the caller and before the add.
        // That thread then did not find this action. A second try finds the lock free in that case.
        // Where a different thread holds the lock now, that thread finds the action when it frees
        // the lock.
#if NET5_0_OR_GREATER
        // A thread that frees the lock reads the list after its release, with no fence. Its
        // processor can do that read before the write of the release. This barrier is a full fence
        // on each processor of the process. It comes after the add and before the second try. Thus,
        // one of two things occurs. The releasing thread reads the list after the barrier, and
        // finds this action. Or it read the list before the barrier. The barrier then makes its
        // release visible, and the second try finds the lock free. Thus, a release pays only a
        // volatile read. This barrier costs some microseconds, and only a failed try pays it.
        Interlocked.MemoryBarrierProcessWide();
#endif
        if (!Monitor.TryEnter(TransactionLock))
        {
            return;
        }

        RunNow(ExitTheLock());
    }

    // Frees one hold of the lock. Where the lock is then free and actions wait for that, this takes
    // them and answers with them, the first added first. That sequence holds among the actions of
    // one take. The caller runs them with RunWhenFree.
    private static List<Action>? ExitTheLock()
    {
        Monitor.Exit(TransactionLock);

        // A thread that adds an action and then finds the lock held relies on this read. The read
        // must see the action when that thread found the lock held. Thus, the read must come after
        // the release. Monitor.Exit only orders the writes before it. A processor, also on x64, can
        // then do this read before the write of the release. On .NET 5 or a newer .NET, the
        // barrier in PostWhenFree keeps that order. On the other targets, this full fence keeps it.
        // No test on x64 finds the removal of the barrier or the fence. Only a processor with a
        // weaker memory order, such as ARM64, can show the lost action.
#if !NET5_0_OR_GREATER
        Interlocked.MemoryBarrier();
#endif

        if (Volatile.Read(ref whenFree) == null || Monitor.IsEntered(TransactionLock))
        {
            return null;
        }

        WhenFreeNode? node = Interlocked.Exchange(location1: ref whenFree, value: null);
        List<Action> actions = [];

        for (; node != null; node = node.Next)
        {
            actions.Add(node.Action);
        }

        actions.Reverse();

        return actions;
    }

    // Runs the actions that ExitTheLock took, and throws a throw from them.
    private static void RunNow(List<Action>? actions)
    {
        if (actions == null)
        {
            return;
        }

        Exception? exception = RunWhenFree(actions: actions, cause: null);

        if (exception != null)
        {
            ExceptionDispatchInfo.Capture(exception).Throw();
        }
    }

    // Runs the actions that ExitTheLock took, and answers with the exception to throw, as
    // RunAfterRelease does. The actions came from different threads, and do not continue a chain
    // of actions after the release on this thread. Thus, the first run on this thread starts at
    // depth zero. Otherwise, a thread near the depth limit fails a transaction of an action that a
    // different thread gave. A nested run keeps the depth that the first run counted up to. Thus,
    // the depth limit still bounds the recursion.
    private static Exception? RunWhenFree(List<Action> actions, Exception? cause)
    {
        if (runningWhenFree)
        {
            return RunAfterRelease(actions: actions, cause: cause);
        }

        int depth = afterReleaseDepth;
        afterReleaseDepth = 0;
        runningWhenFree = true;

        try
        {
            return RunAfterRelease(actions: actions, cause: cause);
        }
        finally
        {
            runningWhenFree = false;
            afterReleaseDepth = depth;
        }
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

    // Runs the actions that the transaction held, after the lock is free, and answers with the
    // exception to throw. A throw from an action comes after the exception of the transaction, in
    // one AggregateException, thus no code loses either one.
    private static Exception? RunAfterRelease(List<Action> actions, Exception? cause)
    {
        List<Exception>? failures = null;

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

        if (failures == null)
        {
            return cause;
        }

        if (cause != null)
        {
            failures.Insert(index: 0, item: cause);
            return new AggregateException(failures);
        }

        return failures.Count == 1 ? failures[0] : new AggregateException(failures);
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

                    // Before the start hooks. A hook can call TryApply, and an action after the
                    // release must run with the lock free also when a hook throws. This thread
                    // still holds the lock after this, thus no action waits for it.
                    if (holdsOfTryApply != 0)
                    {
                        _ = ReleaseTheHoldOfTryApply();
                    }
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

    // An add takes no lock. A release of the lock here runs the actions of PostWhenFree. A throw
    // from one of them then leaves this call after the add. The caller then gets no registration,
    // and the hook stays. A transaction that runs the hooks now keeps its array, thus the hook runs
    // from the next transaction.
    internal static IDisposable OnStartImpl(Action action)
    {
        Action[] hooks = Volatile.Read(ref onStartHooks);

        while (true)
        {
            Action[] found = Interlocked.CompareExchange(
                location1: ref onStartHooks,
                value: [.. hooks, action],
                comparand: hooks);

            if (ReferenceEquals(objA: found, objB: hooks))
            {
                return new StartHookRegistration(action);
            }

            hooks = found;
        }
    }

    private static void RunStartHooks(TransactionInternal transaction)
    {
        Action[] hooks = Volatile.Read(ref onStartHooks);

        if (hooks.Length > 0)
        {
            try
            {
                localTransaction = null;
                runningOnStartHooks = true;

                // The array from the start of the run. A hook that adds a hook replaces the field,
                // and the new hook runs from the next transaction. A hook that removes a hook does
                // the same, thus each hook of this array runs one time here. An add on a different
                // thread can replace the field here, and its hook runs from the next transaction.
                // A removal on a different thread takes the transaction lock, thus it waits for
                // this run.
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

    internal void Send(SendEntry entry) => (this.sendQueue ??= TakeSpare(ref spareSendQueue)).Add(entry);

    internal void AddTargetToActivate(Node.Target target) =>
        (this.targetsToActivate ??= TakeSpare(ref spareTargets)).Add(target);

    // A node can come here two times before the next CheckRegen, when two links change its rank.
    // CheckRegen then moves its entries two times, in the same sequence, which changes no result.
    // A flag on the node cannot prevent this. A child transaction keeps a list of its own, and
    // must move the entries in its own drain.
    internal void AddRerankNode(Node node) => (this.rerankNodes ??= []).Add(node);

    internal void Prioritized(Node node, Action<TransactionInternal> action) =>
        this.Prioritized(new ActionEntry(node: node, action: action));

    /// <summary>
    ///     Queues an action at rank zero, on the shared node that nothing links into.
    ///     See <see cref="Node.RankZero" />.
    /// </summary>
    internal void PrioritizedAtRankZero(Action<TransactionInternal> action) =>
        this.Prioritized(new ActionEntry(action));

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

    internal void Sample(Action action) =>
        (this.sampleQueue ??= TakeSpare(ref spareSampleQueue)).Add(new SampleEntry(action: action, sampler: null));

    /// <summary>
    ///     The same for an object that reads for itself. This allocates no delegate,
    ///     as <see cref="Last(ILastAction)" /> does not.
    /// </summary>
    internal void Sample(ISampleAction sampler) =>
        (this.sampleQueue ??= TakeSpare(ref spareSampleQueue)).Add(new SampleEntry(action: null, sampler: sampler));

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
    ///     were two allocations for each hold. A lazy sample queues one for each
    ///     value it takes, with a commit that does nothing.
    /// </summary>
    internal void Last(ILastAction lastAction) =>
        (this.lastQueue ??= TakeQueue(ref spareLastQueue))
            .Enqueue(new LastEntry(commit: null, discard: null, lastAction: lastAction));

    /// <summary>
    ///     Adds an action that runs after all last actions, and an alternative
    ///     action for a transaction that fails, which runs after all discard actions.
    /// </summary>
    /// <remarks>
    ///     Use this where an action gives work to a different thread, and that work
    ///     reads <see cref="Outcome" />. The outcome is known before these actions
    ///     run, in each condition. The same rules as for a last action apply: the
    ///     action must not send, sample, or queue a prioritized action. An action
    ///     that throws fails the transaction, and the actions after it in the
    ///     queue do not run. Their discard actions run in the failure path. This
    ///     action can queue a last action. That last action commits in the same
    ///     Close, after the after-last actions that are in the queue. A throw from
    ///     that commit fails the transaction, as a throw from an after-last action
    ///     does.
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
    // send from it went nowhere. RunAfterRelease keeps the order of the exceptions: the cause
    // first, and a throw from a release after it. A throw from a release does not stop the
    // releases after it.
    private static void ReleaseAfterTheLock(Action<Exception> onFailure, Exception cause) =>
        AfterReleaseImpl(() => onFailure(cause));

    /// <summary>
    ///     Add an action to run after all last actions.
    /// </summary>
    /// <param name="index">The order index in which to run the action.</param>
    /// <param name="action">The action to run after all last actions.</param>
    internal void Split(int index, Action<TransactionInternal> action)
    {
        List<SplitEntry> queue = this.splitQueue ??= [];

        queue.Add(new SplitEntry(index: index, sequence: queue.Count, action: action));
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
            code: static (trans, createdNewTransaction, s) =>
            {
                if (!createdNewTransaction)
                {
                    trans.Post(action: _ => s.Action(s.State), onFailure: s.OnFailure);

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
        // The throws of the posted and split actions. Each one runs in a transaction of its own,
        // after this transaction committed. Thus, a throw from one does not stop the others and does
        // not fail this transaction. The throws come out together after the drain.
        List<Exception>? deferredFailures = null;

        try
        {
            EnsureElevated(this);

            if (this.targetsToActivate != null)
            {
                foreach (Node.Target target in this.targetsToActivate)
                {
                    target.IsActivated = true;
                }
            }

            this.ActivatedTargets = true;

            if (this.sendQueue != null)
            {
                // ReSharper disable once ForCanBeConvertedToForeach
                for (int i = 0; i < this.sendQueue.Count; i++)
                {
                    this.sendQueue[i].Run(this);
                }

                this.sendQueue.Clear();
            }

            while (!PrioritizedQueue.IsEmpty() || this.sampleQueue?.Count > 0)
            {
                while (!PrioritizedQueue.IsEmpty())
                {
                    this.CheckRegen();

                    // ReSharper disable once NullableWarningSuppressionIsUsed - PrioritizedQueue.Dequeue() will not
                    // return null if PrioritizedQueue.IsEmpty() is false.
                    Entry e = PrioritizedQueue.Dequeue()!;

                    // Remove the entry from its node before it runs. An action can increase the rank
                    // of its own node, and a change of rank puts each entry of the node in the queue
                    // again. An action can also throw. The node then holds an entry that did not
                    // complete, and the next change of rank runs it in a subsequent transaction.
                    e.Dispose();
                    e.Execute(this);
                }

                List<SampleEntry>? sq = this.sampleQueue;
                this.sampleQueue = null;

                if (sq != null)
                {
                    foreach (SampleEntry s in sq)
                    {
                        s.Run(this);
                    }

                    // A sample that this list ran can queue a sample. That sample goes to a
                    // different list, because the field is null here. Thus, no code reads this
                    // list after the loop, and it goes back here. A sample that throws stops the
                    // loop, and the list does not go back.
                    GiveBack(list: sq, spare: ref spareSampleQueue);
                }
            }

            // The largest count of the queue. A queue does not give its capacity on each target
            // framework, and GiveBackQueues needs the size. A last action can add a last action,
            // thus the count can increase in this loop.
            int lastPeak = 0;

            while (this.lastQueue?.Count > 0)
            {
                lastPeak = Math.Max(val1: lastPeak, val2: this.lastQueue.Count);
                this.lastQueue.Dequeue().Commit(this);
            }

            // The last actions ran, thus the outcome is known from here. The after-last actions,
            // and the work that they give to other threads, can read it. The test below covers
            // these actions too.
            this.outcome?.MarkCommitted();

            // An after-last action can queue a last action, and that last action can queue an
            // after-last action. This loop runs each of them, until the two queues are empty. The
            // outcome stays committed. Before, a last action that an after-last action queued
            // did not commit and did not discard: no drain came after it, and the check below
            // does not read the last queue. The last queue is empty at each test of the loop. The
            // drain above empties it, and each cycle of the loop ends with a drain of it. Thus, the
            // loop tests only the after-last queue. The largest count of each queue includes this
            // loop, because an action in it can add to either queue.
            int afterLastPeak = 0;

            while (this.afterLastQueue?.Count > 0)
            {
                while (this.afterLastQueue?.Count > 0)
                {
                    afterLastPeak = Math.Max(val1: afterLastPeak, val2: this.afterLastQueue.Count);
                    this.afterLastQueue.Dequeue().Commit(this);
                }

                while (this.lastQueue?.Count > 0)
                {
                    lastPeak = Math.Max(val1: lastPeak, val2: this.lastQueue.Count);
                    this.lastQueue.Dequeue().Commit(this);
                }
            }

            // A last action runs after the drain, thus work that it queues on this transaction has
            // no drain to run in. A prioritized entry stayed in the static queue and ran in the
            // next transaction. That is a different instant, and it can be on a different
            // thread. A send or a sample did not run. This fails the transaction, and the catch
            // below discards the entry.
            if (!PrioritizedQueue.IsEmpty() || this.sendQueue?.Count > 0 || this.sampleQueue?.Count > 0)
            {
                throw new InvalidOperationException(
                    "A last action queued work on its transaction. A last action runs after the drain, thus it must not send, sample, or queue a prioritized action.");
            }

            // The sends and the last actions of this transaction ran. Thus, no code of this
            // transaction reads the two queues after this point. The queues go back here, and not
            // at the end, thus each child of the drain below can take them.
            this.GiveBackQueues(lastPeak: lastPeak, afterLastPeak: afterLastPeak);

            if (!this.hasParentTransaction)
            {
                // Runs one posted action, or the splits of one position, in a child transaction.
                // A caller gives the action, or the list with the range of the splits.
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
                                    splits[i].Action(transaction);
                                }
                            }
                        }
                        catch (Exception actionException)
                        {
                            transaction.Discard(actionException);

                            throw;
                        }

                        transaction.Close();
                    }
                    catch (Exception childFailure)
                    {
                        this.TakeQueuesOf(transaction);
                        this.DropChildWork(firstPost: firstPost, firstSplit: firstSplit, cause: childFailure);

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

                // The list of the round before, empty, for the splits of the next round. The
                // drain uses two lists in turn, thus a chain of rounds allocates no more.
                List<SplitEntry>? spareSplits = null;

                // The rounds of splits that this drain started, and the generations of posts that
                // it started after the last round. The third count is the posts of the current
                // generation that stay in the queue. A post that one of those makes goes to the
                // end of the queue, and is in the next generation. The counts are locals, thus a
                // post and a split are the same size as before.
                int rounds = 0;
                int generations = 0;
                int postsLeft = 0;

                while (this.postQueue?.Count > 0 || this.splitQueue?.Count > 0)
                {
                    while (this.postQueue?.Count > 0)
                    {
                        if (postsLeft == 0)
                        {
                            if (!this.CountStep(count: ref generations, failures: ref deferredFailures))
                            {
                                break;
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
                            (deferredFailures ??= []).Add(e);

                            // This entry kept no promise, thus its own release runs, after the lock
                            // is free. A throw from the release comes after the throws of the drain.
                            if (entry.OnFailure != null)
                            {
                                ReleaseAfterTheLock(onFailure: entry.OnFailure, cause: e);
                            }
                        }
                    }

                    List<SplitEntry>? round = this.splitQueue;

                    // At the limit, CountStep removes the splits, and the loop ends.
                    if (round == null
                        || round.Count == 0
                        || !this.CountStep(count: ref rounds, failures: ref deferredFailures))
                    {
                        continue;
                    }

                    // The posts that this round makes are a chain of their own, thus their count
                    // starts again. See DeferredChainLimit.
                    generations = 0;

                    // The children of this round put their splits in the other list, and the
                    // next round runs those.
                    this.splitQueue = spareSplits;

                    SortByPosition(round);

                    for (int groupStart = 0; groupStart < round.Count;)
                    {
                        int groupEnd = groupStart + 1;

                        while (groupEnd < round.Count && round[groupEnd].Index == round[groupStart].Index)
                        {
                            groupEnd++;
                        }

                        try
                        {
                            ExecuteInNewTransaction(
                                action: null,
                                splits: round,
                                first: groupStart,
                                end: groupEnd,
                                runStartHooks: false);
                        }
                        catch (Exception e)
                        {
                            (deferredFailures ??= []).Add(e);
                        }

                        groupStart = groupEnd;
                    }

                    // Clear and not null. The list holds the actions of the round, and the next
                    // round uses it again.
                    round.Clear();
                    spareSplits = round;
                }
            }
        }
        catch (Exception transactionException)
        {
            this.Discard(transactionException);

            throw;
        }

        // Outside the catch above, because this transaction committed. A discard here made its
        // outcome show a failure, although each value that it sent stays in the graph.
        if (deferredFailures != null)
        {
            if (deferredFailures.Count == 1)
            {
                ExceptionDispatchInfo.Capture(deferredFailures[0]).Throw();
            }

            throw new AggregateException(deferredFailures);
        }
    }

    /// <summary>
    ///     The failure path. Gives the releases to the after-release queue, runs the
    ///     discards, and forgets the work of this transaction. The caller throws the
    ///     cause. A throw from a release comes after the cause, in an
    ///     <see cref="AggregateException" />, when the releases run after the lock
    ///     is free.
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

            this.targetsToActivate = null;
        }

        this.ActivatedTargets = true;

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

        while (!PrioritizedQueue.IsEmpty())
        {
            // ReSharper disable once NullableWarningSuppressionIsUsed - PrioritizedQueue.Dequeue() will not
            // return null if PrioritizedQueue.IsEmpty() is false.
            Entry e = PrioritizedQueue.Dequeue()!;
            e.Discard(transactionException);
            e.Dispose();
        }

        this.sampleQueue = null;

        // A last action that did not run commits nothing. Its discard action resets the state
        // that the commit resets, thus the next transaction starts as if this one did not occur.
        while (this.lastQueue?.Count > 0)
        {
            this.lastQueue.Dequeue().Discard(this);
        }

        this.lastQueue = null;

        while (this.afterLastQueue?.Count > 0)
        {
            this.afterLastQueue.Dequeue().Discard(this);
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
    private static Queue<LastEntry> TakeQueue(ref Queue<LastEntry>? spare)
    {
        Queue<LastEntry>? queue = spare;

        if (queue == null)
        {
            return new Queue<LastEntry>();
        }

        spare = null;

        return queue;
    }

    // Gives a queue of last entries back as the spare, clear, as GiveBack does for a list. A queue
    // gives no capacity on each target framework, thus the caller gives the largest count of the
    // queue in its drain.
    private static void GiveBack(Queue<LastEntry> queue, int peak, ref Queue<LastEntry>? spare)
    {
        if (spare == null && Math.Max(val1: peak, val2: queue.Count) <= SpareCapacity)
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
    /// <param name="lastPeak">The largest count of the last queue in its drain.</param>
    /// <param name="afterLastPeak">The largest count of the after-last queue in its drain.</param>
    private void GiveBackQueues(int lastPeak, int afterLastPeak)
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
            GiveBack(queue: lasts, peak: lastPeak, spare: ref spareLastQueue);
        }

        if (this.afterLastQueue is { } afterLasts)
        {
            this.afterLastQueue = null;
            GiveBack(queue: afterLasts, peak: afterLastPeak, spare: ref spareAfterLastQueue);
        }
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

    // One split: the position of its item, its number in the sequence of arrival, and the action
    // that sends the item. A readonly struct of sixteen bytes, because a transaction makes one for
    // each item of each split.
    private readonly struct SplitEntry(in int index, in int sequence, in Action<TransactionInternal> action)
    {
        // The sort of the list is not stable, thus the sequence of arrival is part of the key.
        // One delegate for the process: a sort then allocates no delegate.
        internal static readonly Comparison<SplitEntry> ByPosition =
            static (x, y) => x.Index != y.Index ? x.Index.CompareTo(y.Index) : x.sequence.CompareTo(y.sequence);

        private readonly int sequence = sequence;

        public int Index { get; } = index;

        public Action<TransactionInternal> Action { get; } = action;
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

    // The handle that OnStartImpl gives. A disposal removes the hook from the next transaction
    // on, and a second disposal does nothing.
    private sealed class StartHookRegistration(in Action hook) : IDisposable
    {
        // Null after the disposal that removed the hook.
        private Action? hook = hook;

        // The removal takes the lock. Thus, it waits for a run of the hooks on a different thread.
        // After the disposal, the hook runs in no transaction, except in one of this thread. An add
        // takes no lock, thus the removal also replaces the array with a compare-exchange. The hook
        // is out of the array before the release. A throw from an action of PostWhenFree at the
        // release then leaves no hook behind.
        public void Dispose()
        {
            Monitor.Enter(TransactionLock);

            try
            {
                if (this.hook is not { } removed)
                {
                    return;
                }

                this.hook = null;

                Action[] hooks = Volatile.Read(ref onStartHooks);

                while (true)
                {
                    Action[] found = Interlocked.CompareExchange(
                        location1: ref onStartHooks,
                        value: Without(hooks: hooks, removed: removed),
                        comparand: hooks);

                    if (ReferenceEquals(objA: found, objB: hooks))
                    {
                        break;
                    }

                    hooks = found;
                }
            }
            finally
            {
                // An action of PostWhenFree can wait for this release.
                RunNow(ExitTheLock());
            }
        }

        private static Action[] Without(Action[] hooks, Action removed)
        {
            int index = Array.IndexOf(array: hooks, value: removed);
            Action[] remaining = new Action[hooks.Length - 1];

            Array.Copy(
                sourceArray: hooks,
                sourceIndex: 0,
                destinationArray: remaining,
                destinationIndex: 0,
                length: index);

            Array.Copy(
                sourceArray: hooks,
                sourceIndex: index + 1,
                destinationArray: remaining,
                destinationIndex: index,
                length: remaining.Length - index);

            return remaining;
        }
    }

    // An action that waits for the lock to be free. See PostWhenFree.
    private sealed class WhenFreeNode(Action action)
    {
        public Action Action { get; } = action;

        public WhenFreeNode? Next { get; set; }
    }

    // One queued send, with its values as fields. A closure and a delegate were two objects for
    // each send from outside a transaction, and this is one.
    internal abstract class SendEntry
    {
        internal abstract void Run(TransactionInternal trans);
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
        public void Commit(TransactionInternal trans)
        {
            this.commit?.Invoke();
            this.lastAction?.Commit(trans);
        }

        public void Discard(TransactionInternal trans)
        {
            this.discard?.Invoke();
            this.lastAction?.Discard(trans);
        }
    }

    // One sample action: a delegate, or an object that reads for itself.
    private readonly struct SampleEntry(in Action? action, in ISampleAction? sampler)
    {
        private readonly Action? action = action;
        private readonly ISampleAction? sampler = sampler;

        public void Run(TransactionInternal trans)
        {
            this.action?.Invoke();
            this.sampler?.Sample(trans);
        }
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

        protected Entry(Node node)
        {
            this.Node = node;
            this.PqRank = node.Rank;
            this.nodeEntryIndex = node.AddEntry(this);
        }

        // An entry on the shared rank-zero node. It goes into no list, because the rank of the
        // node does not change, and a rerank is the only reader of the list. Dispose then finds
        // the index below zero and does nothing.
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
        public abstract void Execute(TransactionInternal trans);

        // A transaction that fails calls this, and not Execute, for each entry that did not run. The
        // cause is the exception that failed the transaction.
        public virtual void Discard(Exception cause)
        {
        }
    }

    // The general entry. Use it at a call site that runs one time for each construction, or
    // one time for each transaction, because such a site gets no benefit from the removal of the
    // delegate.
    private sealed class ActionEntry : Entry
    {
        private readonly Action<TransactionInternal> action;

        public ActionEntry(Node node, Action<TransactionInternal> action)
            : base(node) =>
            this.action = action;

        public ActionEntry(Action<TransactionInternal> action) => this.action = action;

        public override void Execute(TransactionInternal trans) => this.action(trans);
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

        public override void Execute(TransactionInternal trans) => this.action(trans);

        public override void Discard(Exception cause) => this.discard();
    }
}

/// <summary>
///     An object that a transaction commits or resets at its end, registered with
///     <see cref="TransactionInternal.Last(ILastAction)" />. A behavior is one, thus
///     a hold allocates no delegate for its update. A lazy sample is one whose
///     commit does nothing, thus a value it takes registers no delegate.
/// </summary>
internal interface ILastAction
{
    /// <summary>Applies the state that the transaction gave this object.</summary>
    void Commit(TransactionInternal trans);

    /// <summary>Forgets the state that the failed transaction gave this object.</summary>
    void Discard(TransactionInternal trans);
}

/// <summary>
///     An object that reads a value in the sample phase of a transaction, registered
///     with <see cref="TransactionInternal.Sample(ISampleAction)" />.
/// </summary>
internal interface ISampleAction
{
    /// <summary>Reads the value at the end of the transaction.</summary>
    void Sample(TransactionInternal trans);
}
