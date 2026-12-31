using System;
using System.Collections.Generic;

namespace SodaFlow.Async;

// This part holds the strategy with a limit on the count of the operations that run. It also holds
// the count of the Running items, which more strategies of this factory read. MapAsyncUtility.cs
// holds the four strategies of 6.0.
internal static partial class AsyncConcurrencyStrategyFactory
{
    /// <summary>
    ///     At most <paramref name="maxConcurrency" /> operations run at a time. A send
    ///     above that limit goes to the queue. When an operation ends, the first item
    ///     of the queue starts. The results come in the sequence of their ends.
    /// </summary>
    /// <typeparam name="TUnit">
    ///     The type of the calling wrapper for a value that this strategy does not
    ///     use. See <see cref="Parallel{TUnit}" />.
    /// </typeparam>
    /// <param name="maxConcurrency">
    ///     The most operations that run at one time. It is one or more. A value of
    ///     one gives the schedule of <see cref="Queue{TUnit}" />.
    /// </param>
    /// <returns>A strategy instance with no state, for use by more than one call.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     <paramref name="maxConcurrency" /> is less than one.
    /// </exception>
    internal static AsyncConcurrencyStrategyBase<TUnit> ParallelWithLimit<TUnit>(int maxConcurrency)
    {
        if (maxConcurrency < 1)
        {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(maxConcurrency),
                actualValue: maxConcurrency,
                message: "The limit on the operations that run at one time must be one or more.");
        }

        return new ParallelWithLimitStrategy<TUnit>(maxConcurrency);
    }

    // The count of the Running items. The queue of the pipeline counts them, thus this does not walk
    // it. A list from a test has no count, thus the loop below reads it.
    private static int RunningCountOf<TInput>(IReadOnlyList<AsyncTrackedItem<TInput>> tracked)
    {
        if (tracked is IAsyncTrackedQueue<TInput> queue)
        {
            return queue.RunningCount;
        }

        int running = 0;

        // ReSharper disable once LoopCanBeConvertedToQuery - Done for performance reasons.
        // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
        for (int i = 0; i < tracked.Count; i++)
        {
            if (tracked[i].Status == AsyncItemStatus.Running)
            {
                running++;
            }
        }

        return running;
    }

    // The Queue strategy with more than one operation at a time. The pipeline keeps the queue in the
    // sequence of the admissions, thus this strategy holds no state of its own, as Queue does.
    private sealed class ParallelWithLimitStrategy<TUnit>(in int maxConcurrency)
        : AsyncConcurrencyStrategy<TUnit, object?>
    {
        private readonly int maxConcurrency = maxConcurrency;

        protected override object? CreateState() => null;

        protected internal override AsyncStrategyStep<TUnit, object?> Admit(
            object? state,
            AsyncQueuedItem<TUnit> incoming,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(
                state: state,
                start: RunningCountOf(tracked) < this.maxConcurrency

                    // Above the limit, the item keeps the Queued status, and a cancellation can
                    // remove it during the wait. The pipeline holds it, thus this strategy does not.
                    ? [new AsyncToStart<TUnit>(incoming)]
                    : AsyncToStart<TUnit>.None);

        protected internal override AsyncStrategyResult<TUnit, object?> OnCompleted(
            object? state,
            AsyncQueuedItem<TUnit> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(state: state, publish: true, next: this.StartTheFreeSlots(tracked));

        protected internal override AsyncStrategyStep<TUnit, object?> OnCanceled(
            object? state,
            IReadOnlyList<AsyncQueuedItem<TUnit>> canceled,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(state: state, start: this.StartTheFreeSlots(tracked));

        // The first Queued items, one for each free slot. `tracked` holds no item that ended. The queue
        // of the pipeline gives its first Queued item with no walk. Thus, a queue with no Queued item
        // and an end that frees one slot cost no walk. Only more than one free slot and a Queued item
        // make the walk below.
        private IReadOnlyList<AsyncToStart<TUnit>> StartTheFreeSlots(IReadOnlyList<AsyncTrackedItem<TUnit>> tracked)
        {
            int free = this.maxConcurrency - RunningCountOf(tracked);

            if (free <= 0)
            {
                return AsyncToStart<TUnit>.None;
            }

            if (tracked is IAsyncTrackedQueue<TUnit> queue)
            {
                if (queue.FirstQueued is not { } first)
                {
                    return AsyncToStart<TUnit>.None;
                }

                if (free == 1)
                {
                    return [new AsyncToStart<TUnit>(first.Item)];
                }
            }

            // A foreach, and not the index: the index of a long queue makes an array of the queue.
            // This strategy starts the items in the sequence of the admissions. Thus, the Running
            // items are at the start of the queue, and the walk stops at the last item to start.
            List<AsyncToStart<TUnit>>? next = null;

            // ReSharper disable once LoopCanBePartlyConvertedToQuery - Done for performance reasons.
            foreach (AsyncTrackedItem<TUnit> each in tracked)
            {
                if (each.Status != AsyncItemStatus.Queued)
                {
                    continue;
                }

                (next ??= []).Add(new AsyncToStart<TUnit>(each.Item));

                if (next.Count == free)
                {
                    break;
                }
            }

            return next ?? AsyncToStart<TUnit>.None;
        }
    }
}
