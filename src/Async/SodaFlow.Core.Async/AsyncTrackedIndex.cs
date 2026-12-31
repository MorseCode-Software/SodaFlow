using System.Collections.Generic;

namespace SodaFlow.Async;

// The queue of a MapAsync pipeline, as the execution engine gives it to a strategy. The strategies
// of the library read these members and do not walk the list. A custom strategy gets the same
// object, through IReadOnlyList only.
internal interface IAsyncTrackedQueue<TInput> : IReadOnlyList<AsyncTrackedItem<TInput>>
{
    /// <summary>True when an item of the queue has the Running status.</summary>
    bool HasRunning { get; }

    /// <summary>The count of the items of the queue with the Running status.</summary>
    int RunningCount { get; }

    /// <summary>
    ///     The first item of the queue with the Queued status, in the sequence of
    ///     the admissions, or null where there is none.
    /// </summary>
    AsyncTrackedItem<TInput>? FirstQueued { get; }

    /// <summary>
    ///     The index that the strategy of the pipeline made, with the items of this
    ///     queue in it. It is null where that strategy made none, and while the
    ///     queue is short. See <see cref="AsyncTrackedIndex{TInput}" />.
    /// </summary>
    AsyncTrackedIndex<TInput>? Index { get; }
}

/// <summary>
///     An immutable index of the queue of a MapAsync pipeline, which a strategy of
///     the library makes for its own questions about that queue. The execution
///     engine keeps it with a long queue, and gives it each edit of the queue.
///     Thus, the index and the queue always hold the same items.
/// </summary>
/// <remarks>
///     <para>
///         Each edit gives a new index, and the index before the edit stays as
///         it was. A transaction that fails discards the queue that it made, and
///         the index with it, as for each other value of a cell.
///     </para>
///     <para>
///         While the queue is long, the engine calls <see cref="KeyOf" /> for
///         each admitted value before the call of Admit. It keeps the key in
///         <see cref="AsyncQueuedItem{TInput}.IndexKey" />. The other methods
///         read that key. For an item with no key, they calculate the
///         key again.
///     </para>
/// </remarks>
/// <typeparam name="TInput">The input type of the strategy.</typeparam>
internal abstract class AsyncTrackedIndex<TInput>
{
    /// <summary>Calculates the key of a value at its admission.</summary>
    internal abstract object? KeyOf(TInput value);

    /// <summary>Gives the index with <paramref name="item" /> in it, with the Queued status.</summary>
    internal abstract AsyncTrackedIndex<TInput> Add(AsyncQueuedItem<TInput> item);

    /// <summary>Gives the index with <paramref name="item" /> changed from Queued to Running.</summary>
    internal abstract AsyncTrackedIndex<TInput> Promote(AsyncQueuedItem<TInput> item);

    /// <summary>Gives the index without <paramref name="item" />, which has <paramref name="status" />.</summary>
    internal abstract AsyncTrackedIndex<TInput> Remove(AsyncQueuedItem<TInput> item, AsyncItemStatus status);

    /// <summary>
    ///     Gives an index of the same strategy with each item of
    ///     <paramref name="items" />, and no other item. The engine calls it after
    ///     one edit removes many items from a long queue.
    /// </summary>
    /// <param name="items">
    ///     The items, each with its status, in the sequence of the admissions.
    /// </param>
    internal abstract AsyncTrackedIndex<TInput> Rebuild(IReadOnlyCollection<AsyncTrackedItem<TInput>> items);
}
