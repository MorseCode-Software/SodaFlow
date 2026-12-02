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
///         An item stays in the tracked items until its end runs, and each
///         transaction of the pipeline copies the tracked items. Each operation at
///         the limit can put more admissions on the pool than ends. In one queue,
///         the ends then wait behind the admissions. The tracked items increase,
///         each transaction costs more, and the pipeline gets slower while the
///         queue increases. Thus, the ends have a queue of their own.
///     </para>
///     <para>
///         Each call puts one unit of work in a queue and one work item on the
///         pool. Each work item runs one unit: the oldest end, or the oldest
///         other unit where no end waits. Thus, each unit runs one time, and a
///         unit that blocks its thread holds only that thread, as one work item
///         for each unit does.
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

    private readonly ConcurrentQueue<Action> ends = new();
    private readonly ConcurrentQueue<Action> others = new();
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
    ///     Runs the end of an item before each other unit that waits.
    /// </summary>
    /// <param name="work">The work. It must not throw.</param>
    internal void RunEnd(Action work)
    {
        this.ends.Enqueue(work);
        this.post(this.runOne);
    }

    /// <summary>
    ///     Runs an admission or a disposal after each end that waits.
    /// </summary>
    /// <param name="work">The work. It must not throw.</param>
    internal void Run(Action work)
    {
        this.others.Enqueue(work);
        this.post(this.runOne);
    }

    // Each call above adds one unit before it posts one work item. Thus, a queue has a unit for each
    // work item that runs.
    private void RunOne()
    {
        if (this.ends.TryDequeue(out Action? work) || this.others.TryDequeue(out work))
        {
            work();
        }
    }
}
