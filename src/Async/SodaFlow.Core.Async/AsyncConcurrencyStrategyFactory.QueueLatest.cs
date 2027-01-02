using System.Collections.Generic;

namespace SodaFlow.Async;

// The strategy that keeps only the newest send while an operation runs.
internal static partial class AsyncConcurrencyStrategyFactory
{
    /// <summary>
    ///     One operation or no operation runs at a time, and one send or no send
    ///     waits. A send while an operation runs replaces the send that waits, and
    ///     the replaced send ends as canceled. When the operation ends, the send that
    ///     waits starts.
    /// </summary>
    /// <typeparam name="TUnit">
    ///     The type of the calling wrapper for a value that this strategy does not
    ///     use. See <see cref="Parallel{TUnit}" />.
    /// </typeparam>
    /// <returns>A strategy instance with no state, for use by more than one call.</returns>
    internal static AsyncConcurrencyStrategyBase<TUnit> QueueLatest<TUnit>() =>
        QueueLatestStrategy<TUnit>.Instance;

    // The pipeline keeps the item that waits in its queue, thus this strategy holds no state. A send
    // cancels each older item that waits, and a cancel waits for the commit of its transaction. Thus,
    // in that transaction and in the next one, the queue can hold an older item with the Queued status.
    // IsCancelRequested is true for such an item, and the start takes the newest item that no cancel
    // holds.
    private sealed class QueueLatestStrategy<TUnit>
        : AsyncConcurrencyStrategy<TUnit, object?>
    {
        internal static readonly QueueLatestStrategy<TUnit> Instance = new();

        private QueueLatestStrategy()
        {
        }

        protected override object? CreateState() => null;

        protected internal override AsyncStrategyStep<TUnit, object?> Admit(
            object? state,
            AsyncQueuedItem<TUnit> incoming,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked)
        {
            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < tracked.Count; i++)
            {
                if (tracked[i].Status == AsyncItemStatus.Queued)
                {
                    // A second cancel of an item does nothing. See AsyncQueuedItem.Cancel.
                    tracked[i].Item.Cancel();
                }
            }

            return new AsyncStrategyStep<TUnit, object?>(
                state: state,
                start: RunningCountOf(tracked) == 0
                    ? [new AsyncToStart<TUnit>(incoming)]
                    : AsyncToStart<TUnit>.None);
        }

        protected internal override AsyncStrategyResult<TUnit, object?> OnCompleted(
            object? state,
            AsyncQueuedItem<TUnit> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(state: state, publish: true, next: StartTheNewest(tracked));

        protected internal override AsyncStrategyStep<TUnit, object?> OnCanceled(
            object? state,
            IReadOnlyList<AsyncQueuedItem<TUnit>> canceled,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(state: state, start: StartTheNewest(tracked));

        // The newest Queued item that no cancel holds, where no item runs. The queue holds at most one
        // Running item, one item that waits, and the items that a cancel removes after this
        // transaction. Thus, the walk from the end is short.
        private static IReadOnlyList<AsyncToStart<TUnit>> StartTheNewest(
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked)
        {
            if (RunningCountOf(tracked) > 0)
            {
                return AsyncToStart<TUnit>.None;
            }

            for (int i = tracked.Count - 1; i >= 0; i--)
            {
                if (tracked[i] is { Status: AsyncItemStatus.Queued, Item.IsCancelRequested: false } each)
                {
                    return [new AsyncToStart<TUnit>(each.Item)];
                }
            }

            return AsyncToStart<TUnit>.None;
        }
    }
}
