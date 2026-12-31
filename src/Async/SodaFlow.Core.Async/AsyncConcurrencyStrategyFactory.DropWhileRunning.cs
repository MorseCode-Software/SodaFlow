using System.Collections.Generic;

namespace SodaFlow.Async;

// The strategy that refuses a send while an operation runs.
internal static partial class AsyncConcurrencyStrategyFactory
{
    /// <summary>
    ///     One operation or no operation runs at a time. A send while an operation
    ///     runs does not start, and it ends as canceled.
    /// </summary>
    /// <typeparam name="TUnit">
    ///     The type of the calling wrapper for a value that this strategy does not
    ///     use. See <see cref="Parallel{TUnit}" />.
    /// </typeparam>
    /// <returns>A strategy instance with no state, for use by more than one call.</returns>
    internal static AsyncConcurrencyStrategyBase<TUnit> DropWhileRunning<TUnit>() =>
        DropWhileRunningStrategy<TUnit>.Instance;

    // A refused send ends as canceled, thus its Execute Task ends, and OnCanceled gets it. That is the
    // method for a strategy to refuse a value that the remarks of Execute give. No item waits, thus
    // no end starts an item.
    private sealed class DropWhileRunningStrategy<TUnit>
        : AsyncConcurrencyStrategy<TUnit, object?>
    {
        internal static readonly DropWhileRunningStrategy<TUnit> Instance = new();

        private DropWhileRunningStrategy()
        {
        }

        protected override object? CreateState() => null;

        protected internal override AsyncStrategyStep<TUnit, object?> Admit(
            object? state,
            AsyncQueuedItem<TUnit> incoming,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked)
        {
            if (RunningCountOf(tracked) == 0)
            {
                return new AsyncStrategyStep<TUnit, object?>(
                    state: state,
                    start: [new AsyncToStart<TUnit>(incoming)]);
            }

            // The cancel waits for the commit of this transaction. The pipeline then removes the
            // item, which has the Queued status. See AsyncQueuedItem.Cancel.
            incoming.Cancel();

            return new AsyncStrategyStep<TUnit, object?>(state: state, start: AsyncToStart<TUnit>.None);
        }

        protected internal override AsyncStrategyResult<TUnit, object?> OnCompleted(
            object? state,
            AsyncQueuedItem<TUnit> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(state: state, publish: true, next: AsyncToStart<TUnit>.None);

        protected internal override AsyncStrategyStep<TUnit, object?> OnCanceled(
            object? state,
            IReadOnlyList<AsyncQueuedItem<TUnit>> canceled,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(state: state, start: AsyncToStart<TUnit>.None);
    }
}
