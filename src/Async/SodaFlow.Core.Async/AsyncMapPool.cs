using System;
using System.Collections.Concurrent;
using System.Threading;

namespace SodaFlow.Async;

/// <summary>
///     Runs the work that a MapAsync pipeline cannot do at the depth limit of the
///     core, on the thread pool. The end of an item runs before each admission
///     and disposal that waits.
/// </summary>
/// <remarks>
///     <para>
///         An item stays in the tracked items until its end runs. Each operation
///         at the limit can put more admissions on the pool than ends. In one
///         queue, the ends then wait behind the admissions, and the tracked items
///         increase with no limit. Thus, the ends have a queue of their own.
///     </para>
///     <para>
///         Each call puts one unit of work in a queue and one work item on the
///         pool. Each work item runs one unit: the oldest end, or the oldest
///         other unit where no end waits. Thus, each unit runs one time, and a
///         unit that blocks its thread holds only that thread, as one work item
///         for each unit does.
///     </para>
///     <para>
///         An admission or a disposal runs in a transaction that the work item
///         opens. The work item takes the unit from the queue in that
///         transaction, thus while it holds the transaction lock. Thus, these
///         units commit in the sequence of the calls, also when several threads
///         of the pool run them. An end runs with no transaction open, because
///         the end opens the transactions that it needs.
///     </para>
///     <para>
///         <see cref="Shared" /> is one instance for the process, as the thread
///         pool is. Pipelines of different types can call Execute on each other.
///         Thus, an end of one pipeline also goes before the admissions of a
///         different pipeline.
///     </para>
/// </remarks>
internal sealed class AsyncMapPool
{
    /// <summary>
    ///     The instance that puts its work items on the thread pool.
    /// </summary>
    internal static readonly AsyncMapPool Shared =
        new(post: static run =>
            ThreadPool.QueueUserWorkItem(callBack: static state => (state as Action)?.Invoke(), state: run));

    private readonly ConcurrentQueue<WorkUnit> ends = new();
    private readonly ConcurrentQueue<WorkUnit> others = new();
    private readonly Action<Action> post;
    private readonly Action runOne;

    /// <summary>
    ///     Makes an instance that gives its work items to <paramref name="post" />.
    /// </summary>
    /// <param name="post">
    ///     Runs a work item on a different thread, after this call returns. A
    ///     test gives a function that keeps the work items, and then runs them
    ///     in a sequence.
    /// </param>
    internal AsyncMapPool(Action<Action> post)
    {
        this.post = post;
        this.runOne = this.RunOne;
    }

    /// <summary>
    ///     Runs the end of an item before each other unit that waits, with no
    ///     transaction open.
    /// </summary>
    /// <param name="work">The work.</param>
    /// <param name="onFailure">Gets a throw from <paramref name="work" />. It must not throw.</param>
    internal void RunEnd(Action work, Action<Exception> onFailure)
    {
        this.ends.Enqueue(new WorkUnit(work: work, onFailure: onFailure, context: ExecutionContext.Capture()));
        this.post(this.runOne);
    }

    /// <summary>
    ///     Runs an admission or a disposal after each end that waits, in a
    ///     transaction of its own.
    /// </summary>
    /// <param name="work">The work, which runs in the transaction.</param>
    /// <param name="onFailure">
    ///     Gets the exception where the transaction fails, after the transaction
    ///     lock is free. It must not throw.
    /// </param>
    internal void Run(Action work, Action<Exception> onFailure)
    {
        this.others.Enqueue(new WorkUnit(work: work, onFailure: onFailure, context: ExecutionContext.Capture()));
        this.post(this.runOne);
    }

    /// <summary>
    ///     Gives work that runs after the release of a transaction to the pool, as an
    ///     end, where this thread is at the depth limit of the core.
    /// </summary>
    /// <remarks>
    ///     At the limit, a new transaction on this thread throws. Thus, work that can
    ///     open a transaction, such as a send, a sample, or the start of an operation,
    ///     goes to a thread of the pool, where the depth is zero. Below the limit, the
    ///     caller runs the work on this thread, and this method makes no object.
    /// </remarks>
    /// <typeparam name="TState">The type of the state of the work.</typeparam>
    /// <param name="state">The state that <paramref name="work" /> gets.</param>
    /// <param name="work">The work, with no transaction open.</param>
    /// <param name="onFailure">
    ///     Gets a throw from <paramref name="work" /> on the pool, where the throw
    ///     has no caller. It must not throw.
    /// </param>
    /// <returns>True where the pool got the work. The caller then does not run it.</returns>
    internal static bool RunsOnThePoolAtTheLimit<TState>(
        TState state,
        Action<TState> work,
        Action<TState, Exception> onFailure)
    {
        if (!TransactionInternal.IsAtTheAfterReleaseDepthLimit())
        {
            return false;
        }

        RunEndOnThePool(state: state, work: work, onFailure: onFailure);

        return true;
    }

    /// <summary>
    ///     Does the same as
    ///     <see cref="RunsOnThePoolAtTheLimit{TState}" />, some levels before the
    ///     limit.
    /// </summary>
    /// <remarks>
    ///     The start of an operation uses this. The code of the operation can send, and
    ///     the work that follows from that send can send again, one level deeper. Thus,
    ///     that work needs room below the limit.
    /// </remarks>
    /// <typeparam name="TState">The type of the state of the work.</typeparam>
    /// <param name="state">The state that <paramref name="work" /> gets.</param>
    /// <param name="work">The work, with no transaction open.</param>
    /// <param name="onFailure">
    ///     Gets a throw from <paramref name="work" /> on the pool, where the throw
    ///     has no caller. It must not throw.
    /// </param>
    /// <returns>True where the pool got the work. The caller then does not run it.</returns>
    internal static bool RunsOnThePoolNearTheLimit<TState>(
        TState state,
        Action<TState> work,
        Action<TState, Exception> onFailure)
    {
        if (!TransactionInternal.IsNearTheAfterReleaseDepthLimit())
        {
            return false;
        }

        RunEndOnThePool(state: state, work: work, onFailure: onFailure);

        return true;
    }

    // A method of its own, thus only the path at the limit makes the closures.
    private static void RunEndOnThePool<TState>(TState state, Action<TState> work, Action<TState, Exception> onFailure) =>
        Shared.RunEnd(work: () => work(state), onFailure: failure => onFailure(arg1: state, arg2: failure));

    private static void RunAlone(WorkUnit unit)
    {
        try
        {
            unit.Run();
        }
        catch (Exception failure)
        {
            unit.Fail(failure);
        }
    }

    private static InvalidOperationException NoUnit(Exception? failure) =>
        new(
            message: "A work item of the MapAsync pool found no unit to run. Each call adds one unit and then posts one work item, thus this is a defect in SodaFlow.",
            innerException: failure);

    // Each call above adds one unit and then posts one work item, and each work item takes one unit.
    // An end that comes after the test of the ends below posts a work item of its own. That work item
    // takes an end first. Thus, a work item that finds no end always finds an admission.
    private void RunOne()
    {
        if (this.ends.TryDequeue(out WorkUnit end))
        {
            RunAlone(end);

            return;
        }

        bool tried = false;
        bool took = false;
        WorkUnit taken = default;

        try
        {
            TransactionInternal.Apply(
                code: (_, _) =>
                {
                    tried = true;
                    took = this.others.TryDequeue(out taken);

                    if (took)
                    {
                        taken.Run();
                    }

                    return UnitInternal.Value;
                });
        }
        catch (Exception failure)
        {
            // A start hook can fail the transaction before the body runs. The units leave in
            // sequence, thus that transaction is the transaction of the oldest admission, which
            // fails. Its unit must leave the queue, because no other work item takes it. A body that
            // found no unit does not try again. A unit that comes after the body is for a different
            // work item.
            if (!took && (tried || !this.others.TryDequeue(out taken)))
            {
                throw NoUnit(failure);
            }

            taken.Fail(failure);

            return;
        }

        if (!took)
        {
            throw NoUnit(failure: null);
        }
    }

    // The pool gives a work item the execution context of the call that posted it. A work item can
    // take the unit of a different call. Thus, each unit keeps the context of its own call.
    private readonly struct WorkUnit(in Action work, in Action<Exception> onFailure, in ExecutionContext? context)
    {
        private readonly Action work = work;
        private readonly Action<Exception> onFailure = onFailure;
        private readonly ExecutionContext? context = context;

        // On .NET Framework, a captured context can run one time, and a context that ran cannot give a
        // copy. Thus, Run takes the copy before the first use, and Fail can use the initial one. A
        // later runtime makes no copy.
        public void Run() =>
            AsyncMapContext.Run(
                context: this.context?.CreateCopy(),
                code: static work => work(),
                state: this.work);

        public void Fail(Exception failure) =>
            AsyncMapContext.Run(
                context: this.context,
                code: static state => state.OnFailure(state.Failure),
                state: (OnFailure: this.onFailure, Failure: failure));
    }
}
