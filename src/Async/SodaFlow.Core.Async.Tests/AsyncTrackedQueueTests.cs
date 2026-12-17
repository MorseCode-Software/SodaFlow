using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using QueuedItem = SodaFlow.Async.AsyncQueuedItem<int>;
using TrackedItem = SodaFlow.Async.AsyncTrackedItem<int>;

namespace SodaFlow.Async.Tests;

// The queue of a pipeline is a tree. Queue and QueuePerGroup read its counts and its index, and do
// not walk the list. These tests compare the two paths. They also show that a transaction that
// fails leaves the queue and its index as they were.
public sealed class AsyncTrackedQueueTests
{
    // Random queues, each held two times: as a plain list, which the strategy walks, and as a list
    // with the index of the strategy. Admit, OnCompleted, and OnCanceled give the same starts from the
    // two. With the index, the strategy reads no group again: each item holds the group that the
    // index calculated at its admission.
    [Test]
    [Arguments(1)]
    [Arguments(3)]
    [Arguments(20)]
    public async Task QueuePerGroup_TheIndexGivesTheStartsOfTheWalk(int groupCount)
    {
        Random random = new(Seed: groupCount);
        StrongBox<int> reads = new(0);
        int differences = 0;
        int startsCompared = 0;
        int readsWithTheIndex = 0;
        using AsyncItemCancellationSource cancellation = new();

        AsyncConcurrencyStrategyBase<int> strategy =
            AsyncConcurrencyStrategyFactory.QueuePerGroup<object, int, int>(
                getGroup: v =>
                {
                    reads.Value++;

                    return v % groupCount;
                },
                groupComparer: EqualityComparer<int>.Default);

        IStateManager<int> walking = strategy.CreateStateManager();
        IStateManager<int> indexed = strategy.CreateStateManager();
        long sequence = 0;

        for (int run = 0; run < 300; run++)
        {
            IndexedList queue = new(walking.CreateIndex());

            if (queue.Index is null)
            {
                throw new InvalidOperationException("QueuePerGroup makes an index.");
            }

            // A queue that the pipeline can hold: a group has one Running item at most, and it is
            // before each Queued item of its group.
            for (int step = random.Next(60); step > 0; step--)
            {
                if (random.Next(3) > 0)
                {
                    queue.Add(NewItem(random.Next(1000)));
                }
                else if (queue.Count > 0)
                {
                    TrackedItem picked = queue[random.Next(queue.Count)];

                    if (picked.Status == AsyncItemStatus.Queued
                        && !queue.Any(t => t.Status == AsyncItemStatus.Running && SameGroup(a: t, b: picked)))
                    {
                        queue.Promote(picked);
                    }
                    else
                    {
                        queue.Remove(picked);
                    }
                }
            }

            List<TrackedItem> plain = [.. queue];

            // As in the pipeline, Admit reads the queue before the add of `incoming`.
            QueuedItem incoming = NewItem(random.Next(1000));

            Compare(
                walk: Transaction.Run(() => walking.Admit(incoming: incoming, tracked: plain)),
                index: () => Transaction.Run(() => indexed.Admit(incoming: incoming, tracked: queue)));

            plain.Add(queue.Add(incoming));

            if (queue.Count > 1)
            {
                TrackedItem ended = queue[random.Next(queue.Count)];
                queue.Remove(ended);
                plain.Remove(ended);

                Compare(
                    walk: Completed(manager: walking, item: ended.Item, tracked: plain),
                    index: () => Completed(manager: indexed, item: ended.Item, tracked: queue));
            }

            List<QueuedItem> canceled = [];

            for (int i = random.Next(Math.Min(val1: queue.Count, val2: 15)); i > 0; i--)
            {
                TrackedItem picked = queue[random.Next(queue.Count)];
                queue.Remove(picked);
                plain.Remove(picked);
                canceled.Add(picked.Item);
            }

            Compare(
                walk: Transaction.Run(() => walking.OnCanceled(canceled: canceled, tracked: plain)),
                index: () => Transaction.Run(() => indexed.OnCanceled(canceled: canceled, tracked: queue)));
        }

        await Assert.That(differences).IsEqualTo(0);
        await Assert.That(startsCompared).IsGreaterThan(100);
        await Assert.That(readsWithTheIndex).IsEqualTo(0);

        return;

        void Compare(IReadOnlyCollection<AsyncToStart<int>> walk, Func<IReadOnlyList<AsyncToStart<int>>> index)
        {
            int before = reads.Value;
            IReadOnlyList<AsyncToStart<int>> fromIndex = index();
            readsWithTheIndex += reads.Value - before;
            startsCompared += walk.Count;

            if (!walk.Select(static s => s.Item).SequenceEqual(fromIndex.Select(static s => s.Item)))
            {
                differences++;
            }
        }

        QueuedItem NewItem(int value)
        {
            int group = value % groupCount;

            return new QueuedItem(
                id: Guid.NewGuid(),
                sequence: ++sequence,
                indexKey: group,
                value: value,
                cancellation: cancellation,
                reportCancelFailure: static e => throw e,
                endIfQueued: static _ => { });
        }

        bool SameGroup(TrackedItem a, TrackedItem b) => a.Item.Value % groupCount == b.Item.Value % groupCount;
    }

    // Queue with the counts of the tree gives the starts that Queue gives with a walk.
    [Test]
    public async Task Queue_TheCountsGiveTheStartsOfTheWalk()
    {
        Random random = new(Seed: 5);
        int differences = 0;
        int startsCompared = 0;
        using AsyncItemCancellationSource cancellation = new();
        IStateManager<int> walking = AsyncConcurrencyStrategyFactory.Queue<int>().CreateStateManager();
        IStateManager<int> counted = AsyncConcurrencyStrategyFactory.Queue<int>().CreateStateManager();
        long sequence = 0;

        for (int run = 0; run < 300; run++)
        {
            IndexedList queue = new(index: null);

            for (int step = random.Next(30); step > 0; step--)
            {
                TrackedItem? first = queue.Count > 0 ? queue[0] : null;

                if (random.Next(3) > 0 || first is null)
                {
                    queue.Add(NewItem());
                }
                else if (first.Status == AsyncItemStatus.Queued && random.Next(2) == 0)
                {
                    queue.Promote(first);
                }
                else
                {
                    queue.Remove(queue[random.Next(queue.Count)]);
                }
            }

            List<TrackedItem> plain = [.. queue];
            QueuedItem incoming = NewItem();

            Compare(
                walk: Transaction.Run(() => walking.Admit(incoming: incoming, tracked: plain)),
                count: Transaction.Run(() => counted.Admit(incoming: incoming, tracked: queue)));

            if (queue.Count > 0)
            {
                TrackedItem ended = queue[random.Next(queue.Count)];
                queue.Remove(ended);
                plain.Remove(ended);

                Compare(
                    walk: Completed(manager: walking, item: ended.Item, tracked: plain),
                    count: Completed(manager: counted, item: ended.Item, tracked: queue));
            }
        }

        await Assert.That(differences).IsEqualTo(0);
        await Assert.That(startsCompared).IsGreaterThan(100);

        return;

        void Compare(IReadOnlyCollection<AsyncToStart<int>> walk, IEnumerable<AsyncToStart<int>> count)
        {
            startsCompared += walk.Count;

            if (!walk.Select(static s => s.Item).SequenceEqual(count.Select(static s => s.Item)))
            {
                differences++;
            }
        }

        QueuedItem NewItem() =>
            new(
                id: Guid.NewGuid(),
                sequence: ++sequence,
                indexKey: null,
                value: 0,
                cancellation: cancellation,
                reportCancelFailure: static e => throw e,
                endIfQueued: static _ => { });
    }

    // A transaction that fails and admits a value leaves the queue as it was. With Queue, a
    // subsequent value waits for the Running one and starts at its end.
    [Test]
    public async Task Queue_AFailedAdmissionLeavesTheQueueAsItWas()
    {
        using TestPipeline pipeline = new(AsyncConcurrencyStrategyFactory.Queue<int>());

        pipeline.Source.Send(1);
        await AssertFailedSend(pipeline: pipeline, value: 2);
        pipeline.Source.Send(3);

        await Assert.That(pipeline.Items).IsEqualTo("Count = 2: 1 (Running), 3 (Queued)");

        pipeline.Operation.Release(input: 1, result: 10);
        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(3));

        await Assert.That(pipeline.Items).IsEqualTo("Count = 1: 3 (Running)");
        await Assert.That(pipeline.Operation.HasStarted(2)).IsFalse();
    }

    // A transaction that fails and admits, and thus starts, the first value of a group leaves the
    // index with no Running item for that group. Thus, the next value of the group starts
    // immediately.
    [Test]
    public async Task QueuePerGroup_AFailedAdmissionLeavesTheIndexAsItWas()
    {
        using TestPipeline pipeline =
            new(AsyncConcurrencyStrategyFactory.QueuePerGroup<object, int, int>(getGroup: static v => v / 10));

        pipeline.Source.Send(21);
        await AssertFailedSend(pipeline: pipeline, value: 11);

        await Assert.That(pipeline.Items).IsEqualTo("Count = 1: 21 (Running)");

        pipeline.Source.Send(12);
        pipeline.Source.Send(13);
        pipeline.Source.Send(22);

        await Assert.That(pipeline.Items).IsEqualTo("Count = 4: 21 (Running), 12 (Running), 13 (Queued), 22 (Queued)");

        pipeline.Operation.Release(input: 12, result: 120);
        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(13));

        await Assert.That(pipeline.Items).IsEqualTo("Count = 3: 21 (Running), 13 (Running), 22 (Queued)");
        await Assert.That(pipeline.Operation.HasStarted(11)).IsFalse();
    }

    // A strategy reads the queue by Count, by its index, and by enumeration. The three agree, and
    // give the items in the sequence of their admissions after ends in the middle of the queue. The
    // lengths include a short queue, a long queue, and a queue that was long and is short again. The
    // pipeline holds a short queue and a long queue in different forms.
    [Test]
    [Arguments(40)]
    [Arguments(300)]
    public async Task AStrategyReadsTheQueueInTheSequenceOfTheAdmissions(int count)
    {
        RecordingStrategy strategy = new();
        using TestPipeline pipeline = new(strategy);

        for (int i = 1; i <= count; i++)
        {
            pipeline.Source.Send(i);
        }

        // An end of each third item.
        ReleaseWhere(static i => i % 3 == 2);
        pipeline.Source.Send(count + 1);

        await AssertTheRecord(Enumerable.Range(start: 1, count: count).Where(static i => i % 3 != 2));

        // Ends that keep a few items.
        ReleaseWhere(static i => i % 3 == 0 || (i % 3 == 1 && i > 30));
        pipeline.Source.Send(count + 2);

        await AssertTheRecord(
            Enumerable.Range(start: 1, count: 30).Where(static i => i % 3 == 1).Append(count + 1));

        return;

        void ReleaseWhere(Func<int, bool> ends)
        {
            foreach (int i in Enumerable.Range(start: 1, count: count).Where(ends))
            {
                pipeline.Operation.Release(input: i, result: i);
            }
        }

        async Task AssertTheRecord(IEnumerable<int> values)
        {
            int[] expected = [.. values];

            TestUtil.WaitUntil(() => strategy.ByIndex.Length == expected.Length);

            await Assert.That(strategy.ByIndex).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);

            await Assert.That(strategy.ByEnumeration)
                .IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
        }
    }

    // A long queue of groups, through each end until it is empty. Each group starts its items in the
    // sequence of their admissions, one at a time, while the queue changes between the array and the tree.
    [Test]
    public async Task QueuePerGroup_ALongQueueStartsEachGroupInSequence()
    {
        using TestPipeline pipeline =
            new(AsyncConcurrencyStrategyFactory.QueuePerGroup<object, int, int>(getGroup: static v => v / 1000));

        for (int k = 0; k < 100; k++)
        {
            for (int g = 0; g < 3; g++)
            {
                pipeline.Source.Send(g * 1000 + k);
            }
        }

        int wrongStarts = 0;
        int counts = 0;

        for (int k = 0; k < 100; k++)
        {
            for (int g = 0; g < 3; g++)
            {
                int value = g * 1000 + k;

                if (!pipeline.Operation.HasStarted(value) || pipeline.Operation.HasStarted(value + 1))
                {
                    wrongStarts++;
                }

                if (pipeline.Count != 300 - k * 3 - g)
                {
                    counts++;
                }

                pipeline.Operation.Release(input: value, result: value);
            }
        }

        TestUtil.WaitUntil(() => pipeline.Count == 0);

        await Assert.That(wrongStarts).IsEqualTo(0);
        await Assert.That(counts).IsEqualTo(0);
    }

    private static IReadOnlyList<AsyncToStart<int>> Completed(
        IStateManager<int> manager,
        QueuedItem item,
        IReadOnlyList<TrackedItem> tracked) =>
        Transaction.Run(() =>
            manager.OnCompleted(item: item, completion: AsyncCompletion.Succeeded(), tracked: tracked).Next);

    private static async Task AssertFailedSend(TestPipeline pipeline, int value) =>
        await Assert.That(() => Transaction.RunVoid(() =>
            {
                pipeline.Source.Send(value);

                throw new InvalidOperationException(message: "body");
            }))
            .Throws<InvalidOperationException>();

    // A queue for a strategy, as a list with the index of the strategy. The tests above keep the list
    // and the index in step, as the pipeline does.
    private sealed class IndexedList(AsyncTrackedIndex<int>? index) : IAsyncTrackedQueue<int>
    {
        private readonly List<TrackedItem> items = [];

        public AsyncTrackedIndex<int>? Index { get; private set; } = index;

        public int Count => this.items.Count;

        public bool HasRunning => this.items.Exists(static t => t.Status == AsyncItemStatus.Running);

        public TrackedItem? FirstQueued => this.items.Find(static t => t.Status == AsyncItemStatus.Queued);

        public TrackedItem this[int index] => this.items[index];

        public TrackedItem Add(QueuedItem item)
        {
            TrackedItem tracked = new(item: item, status: AsyncItemStatus.Queued);
            this.items.Add(tracked);
            this.Index = this.Index?.Add(item);

            return tracked;
        }

        public void Promote(TrackedItem tracked)
        {
            this.items[this.items.IndexOf(tracked)] = tracked.WithStatus(AsyncItemStatus.Running);
            this.Index = this.Index?.Promote(tracked.Item);
        }

        public void Remove(TrackedItem tracked)
        {
            this.items.Remove(tracked);
            this.Index = this.Index?.Remove(item: tracked.Item, status: tracked.Status);
        }

        public IEnumerator<TrackedItem> GetEnumerator() => this.items.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
    }

    // Starts each value at its admission, and records the queue that its last Admit read.
    private sealed class RecordingStrategy : AsyncConcurrencyStrategy<int, object?>
    {
        public int[] ByIndex { get; private set; } = [];

        public int[] ByEnumeration { get; private set; } = [];

        protected override object? CreateState() => null;

        protected internal override AsyncStrategyStep<int, object?> Admit(
            object? state,
            QueuedItem incoming,
            IReadOnlyList<TrackedItem> tracked)
        {
            int[] byIndex = new int[tracked.Count];

            for (int i = 0; i < byIndex.Length; i++)
            {
                byIndex[i] = tracked[i].Item.Value;
            }

            this.ByIndex = byIndex;
            this.ByEnumeration = [.. tracked.Select(static t => t.Item.Value)];

            return new AsyncStrategyStep<int, object?>(state: state, start: [new AsyncToStart<int>(incoming)]);
        }

        protected internal override AsyncStrategyResult<int, object?> OnCompleted(
            object? state,
            QueuedItem item,
            AsyncCompletion completion,
            IReadOnlyList<TrackedItem> tracked) =>
            new(state: state, publish: true, next: AsyncToStart<int>.None);

        protected internal override AsyncStrategyStep<int, object?> OnCanceled(
            object? state,
            IReadOnlyList<QueuedItem> canceled,
            IReadOnlyList<TrackedItem> tracked) =>
            new(state: state, start: AsyncToStart<int>.None);
    }

    private sealed class TestPipeline : IDisposable
    {
        private readonly AsyncMapStatus<int, int> status;

        public TestPipeline(AsyncConcurrencyStrategyBase<int> strategy) =>
            this.status =
                this.Source.MapAsyncImpl(
                    results: Stream.CreateSink<int>(),
                    errors: Stream.CreateSink<Exception>(),
                    handleException: TestUtil.Unexpected,
                    createDeliveryException: TestDeliveryException.Create,
                    createEndNotRecordedException: TestEndNotRecordedException.Create,
                    operation: this.Operation.Operation,
                    strategy: strategy,
                    inputConverter: static v => v);

        public StreamSink<int> Source { get; } = Stream.CreateSink<int>();

        public ControlledOperation<int, int> Operation { get; } = new();

        public string Items => this.status.Items.Sample().ToString();

        public int Count => this.status.Items.Sample().Count;

        public void Dispose() => this.status.Dispose();
    }
}
