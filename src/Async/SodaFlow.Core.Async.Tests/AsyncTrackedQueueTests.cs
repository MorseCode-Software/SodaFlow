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
using Entry = SodaFlow.Async.AsyncMapExecutionManager<int, int, int>.Entry;
using QueuedItem = SodaFlow.Async.AsyncQueuedItem<int>;
using TrackedItem = SodaFlow.Async.AsyncTrackedItem<int>;
using TrackedQueue = SodaFlow.Async.AsyncMapExecutionManager<int, int, int>.TrackedQueue;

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

    // A removal in one pass gives the same queue as a removal of each entry. The two have the same
    // entries in the same sequence, the same counts, and the same index, and each agrees with a model.
    // The lengths are on each side of the array limit and of the tree limit. The removals include
    // none, all, one, the first, the last, each other entry, and each Running entry. They also include
    // counts on each side of the fraction that selects the one-pass path, and counts that make the
    // queue an array again. Some lists are out of sequence, hold an entry two times, or hold entries
    // that the queue does not hold. Subsequent edits of the two queues also agree. A group count of
    // zero is Queue, which makes no index.
    [Test]
    [Arguments(0, false)]
    [Arguments(1, false)]
    [Arguments(3, false)]
    [Arguments(20, false)]
    [Arguments(20, true)]
    public async Task ARemovalInOnePassGivesTheQueueOfARemovalOfEachEntry(int groupCount, bool sharedHashCodes)
    {
        Random random = new(Seed: groupCount + (sharedHashCodes ? 100 : 0));
        using AsyncItemCancellationSource cancellation = new();
        long sequence = 0;
        int differences = 0;
        int comparisons = 0;

        IStateManager<int> manager =
            (groupCount == 0
                ? AsyncConcurrencyStrategyFactory.Queue<int>()
                : AsyncConcurrencyStrategyFactory.QueuePerGroup<object, int, int>(
                    getGroup: v => v % groupCount,
                    groupComparer: sharedHashCodes ? new SharedHashCodes() : EqualityComparer<int>.Default))
            .CreateStateManager();

        foreach (int length in new[] { 64, 65, 80, 127, 128, 129, 130, 200, 1000, 3000 })
        {
            TrackedQueue queue = TrackedQueue.Empty(manager.CreateIndex());

            for (int i = Math.Max(val1: length, val2: 129); i > 0; i--)
            {
                queue = queue.Add(NewEntry(queue));
            }

            queue = queue.Promote([.. queue.ToEntryArray().Where(_ => random.Next(5) == 0)]);
            queue = queue.RemoveEachFromTree([.. queue.ToEntryArray().Take(queue.Count - length)]);

            Entry[] entries = queue.ToEntryArray();
            int fraction = length / 4;

            List<Entry[]> removals =
            [
                [],
                entries,
                [entries[random.Next(length)]],
                [entries[0]],
                [entries[length - 1]],
                [.. entries.Where(static (_, i) => i % 2 == 0)],
                [.. entries.Where(static e => e.Status == AsyncItemStatus.Running)],
                Pick(fraction - 1),
                Pick(fraction),
                Pick(fraction + 1),
                Pick(length - 65),
                Pick(length - 64),
                Pick(length - 63),
                [.. entries.Where(_ => random.Next(2) == 0)],
                [.. entries.Where(static (_, i) => i % 2 == 1).Reverse()],
                [.. entries.Where(static (_, i) => i % 3 == 0).SelectMany(static e => new[] { e, e })],
                [.. entries.Where(static (_, i) => i % 2 == 0), .. Strangers()]
            ];

            foreach (Entry[] removed in removals)
            {
                Entry[] expected = [.. entries.Where(e => !removed.Any(r => r.Sequence == e.Sequence && r.Id == e.Id))];
                TrackedQueue each = queue.RemoveEachFromTree(removed);
                TrackedQueue onePass = queue.RemoveInOnePass(removed);

                Compare(each: each, onePass: onePass, expected: expected);

                // Subsequent edits: three admissions, a promotion, and an end.
                for (int i = 0; i < 3; i++)
                {
                    Entry added = NewEntry(each);
                    each = each.Add(added);
                    onePass = onePass.Add(added);
                }

                Entry[] current = each.ToEntryArray();
                Entry[] promoted = [.. current.Where(static e => e.Status == AsyncItemStatus.Queued).Take(1)];
                each = each.Promote(promoted);
                onePass = onePass.Promote(promoted);

                Entry[] ended = [each.ToEntryArray()[random.Next(each.Count)]];
                each = each.Remove(ended);
                onePass = onePass.Remove(ended);

                Compare(each: each, onePass: onePass, expected: each.ToEntryArray());
            }

            // A removal gives a new queue and leaves this one as it was.
            if (!queue.ToEntryArray().SequenceEqual(entries))
            {
                differences++;
            }

            continue;

            Entry[] Pick(int count) =>
                count <= 0 ? [] : [.. entries.OrderBy(_ => random.Next()).Take(count).OrderBy(static e => e.Sequence)];

            // Two entries that the queue does not hold. The first has the key of an entry of the queue,
            // with a different id.
            Entry[] Strangers()
            {
                Entry other = NewEntry(queue);

                Entry sameKey = new(
                    value: other.Value,
                    tracked: new TrackedItem(
                        item: new QueuedItem(
                            id: Guid.NewGuid(),
                            sequence: entries[1].Sequence,
                            indexKey: other.Tracked.Item.IndexKey,
                            value: other.Value,
                            cancellation: cancellation,
                            reportCancelFailure: static e => throw e,
                            endIfQueued: static _ => { }),
                        status: AsyncItemStatus.Queued),
                    completion: null);

                return [sameKey, other];
            }
        }

        await Assert.That(differences).IsEqualTo(0);
        await Assert.That(comparisons).IsEqualTo(340);

        return;

        void Compare(TrackedQueue each, TrackedQueue onePass, IReadOnlyCollection<Entry> expected)
        {
            comparisons++;

            // The form of a queue, and thus whether it has an index, depends on its history as well
            // as on its length. Thus, the model gives the index only where the queue has one.
            string? modelIndex =
                each.Index is null ? null : ModelIndex(index: manager.CreateIndex(), entries: expected);

            // A promotion makes a new entry in each queue, thus the test compares the items and
            // their status, and not the entries.
            (QueuedItem, AsyncItemStatus)[] expectedItems =
                [.. expected.Select(static e => (e.Tracked.Item, e.Status))];

            bool agrees =
                each.Select(static t => (t.Item, t.Status)).SequenceEqual(expectedItems)
                && onePass.Select(static t => (t.Item, t.Status)).SequenceEqual(expectedItems)
                && onePass.ToEntryArray().Select(static e => (e.Tracked.Item, e.Status)).SequenceEqual(expectedItems)
                && Enumerable.Range(start: 0, count: onePass.Count)
                    .All(i => (onePass[i].Item, onePass[i].Status) == expectedItems[i])
                && each.Count == expected.Count
                && onePass.Count == expected.Count
                && each.HasRunning == expected.Any(static e => e.Status == AsyncItemStatus.Running)
                && onePass.HasRunning == each.HasRunning
                && each.RunningCount == expected.Count(static e => e.Status == AsyncItemStatus.Running)
                && onePass.RunningCount == each.RunningCount
                && each.FirstQueued?.Item
                == expected.FirstOrDefault(static e => e.Status == AsyncItemStatus.Queued)?.Tracked.Item
                && onePass.FirstQueued?.Item == each.FirstQueued?.Item
                && each.Index?.ToString() == modelIndex
                && onePass.Index?.ToString() == modelIndex;

            if (!agrees)
            {
                differences++;
            }
        }

        Entry NewEntry(TrackedQueue into)
        {
            int value = random.Next(1000);

            return new Entry(
                value: value,
                tracked: new TrackedItem(
                    item: new QueuedItem(
                        id: Guid.NewGuid(),
                        sequence: ++sequence,
                        indexKey: into.KeyOf(value),
                        value: value,
                        cancellation: cancellation,
                        reportCancelFailure: static e => throw e,
                        endIfQueued: static _ => { }),
                    status: AsyncItemStatus.Queued),
                completion: null);
        }
    }

#if NET
    // The reference assemblies of net472 do not have the read of the bytes that a thread allocated.
    // Thus, this test is for the newer targets only. The queue is the same code on each target.
    //
    // A removal of many entries from a long queue walks the queue one time. Before, it removed each
    // entry from the tree and from the index, and each removal copied one path of each. The removal
    // of each entry of a queue of 10,000 then allocated megabytes.
    [Test]
    [Arguments(0)]
    [Arguments(8)]
    public async Task ARemovalOfManyEntriesFromALongQueueAllocatesLinearly(int groupCount)
    {
        using AsyncItemCancellationSource cancellation = new();

        IStateManager<int> manager =
            (groupCount == 0
                ? AsyncConcurrencyStrategyFactory.Queue<int>()
                : AsyncConcurrencyStrategyFactory.QueuePerGroup<object, int, int>(getGroup: v => v % groupCount))
            .CreateStateManager();

        TrackedQueue queue = TrackedQueue.Empty(manager.CreateIndex());

        for (int i = 1; i <= 10_000; i++)
        {
            queue = queue.Add(
                new Entry(
                    value: i,
                    tracked: new TrackedItem(
                        item: new QueuedItem(
                            id: Guid.NewGuid(),
                            sequence: i,
                            indexKey: queue.KeyOf(i),
                            value: i,
                            cancellation: cancellation,
                            reportCancelFailure: static e => throw e,
                            endIfQueued: static _ => { }),
                        status: AsyncItemStatus.Queued),
                    completion: null));
        }

        Entry[] all = queue.ToEntryArray();
        Entry[] half = [.. all.Where(static (_, i) => i % 2 == 0)];

        // A first removal of each kind, so that the code is ready before the measurement.
        _ = queue.Remove(all);
        _ = queue.Remove(half);

        long before = GC.GetAllocatedBytesForCurrentThread();
        TrackedQueue empty = queue.Remove(all);
        long allBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        before = GC.GetAllocatedBytesForCurrentThread();
        TrackedQueue halfLeft = queue.Remove(half);
        long halfBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(empty.Count).IsEqualTo(0);
        await Assert.That(halfLeft.Count).IsEqualTo(5_000);
        await Assert.That(allBytes).IsLessThan(4_096).Because("no entry stays, thus the removal builds nothing");

        await Assert.That(halfBytes)
            .IsLessThan(5_000L * 200)
            .Because("the removal builds one node for each entry that stays, and the index of those entries");
    }

    // The admission that makes the queue long changes the array of entries to a tree. One build makes
    // the tree, and one build makes the index. Before, the change added each entry to the tree and to
    // the index one at a time. The admission of item 129 then took 67,040 bytes with no group, and
    // 142,136 bytes with 8 groups.
    [Test]
    [Arguments(0)]
    [Arguments(8)]
    public async Task TheAdmissionThatMakesAQueueLongBuildsItsTreeInOnePass(int groupCount)
    {
        using AsyncItemCancellationSource cancellation = new();

        IStateManager<int> manager = QueueManager(groupCount);

        // A first growth, so that the code is ready before the measurement.
        TrackedQueue first = QueueOf(manager: manager, count: 128, cancellation: cancellation);
        _ = first.Add(NewQueuedEntry(into: first, sequence: 129, cancellation: cancellation));

        TrackedQueue queue = QueueOf(manager: manager, count: 128, cancellation: cancellation);
        Entry last = NewQueuedEntry(into: queue, sequence: 129, cancellation: cancellation);

        long before = GC.GetAllocatedBytesForCurrentThread();
        TrackedQueue grown = queue.Add(last);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

        Entry[] entries = grown.ToEntryArray();

        long[] expectedSequences = [.. Enumerable.Range(start: 1, count: 129).Select(static i => (long)i)];
        string? expectedIndex = ModelIndex(index: manager.CreateIndex(), entries: entries);

        await Assert.That(entries.Select(static e => e.Sequence))
            .IsEquivalentTo(expected: expectedSequences, ordering: CollectionOrdering.Matching);

        await Assert.That(grown.Index?.ToString()).IsEqualTo(expectedIndex);

        await Assert.That(bytes)
            .IsLessThan(129L * 300)
            .Because("the growth builds one node for each entry, and the index of those entries");
    }

    // O70: the shape of the tree that the growth builds decides what each admission after it copies.
    // Two equal halves took 64 bytes more for each admission at 200 entries, and 128 bytes more with 8
    // groups. The limits are the bytes of a queue whose tree came from one add for each entry.
    [Test]
    [Arguments(0, 14_080L)]
    [Arguments(8, 28_384L)]
    public async Task AnAdmissionToALongQueueAllocatesNoMoreThanAfterOneAddForEachEntry(int groupCount, long limit)
    {
        const int admissions = 20;

        using AsyncItemCancellationSource cancellation = new();

        IStateManager<int> manager = QueueManager(groupCount);
        long bytes = 0;

        // The first pass makes the code ready before the measurement of the second one.
        for (int pass = 0; pass < 2; pass++)
        {
            TrackedQueue queue = QueueOf(manager: manager, count: 200, cancellation: cancellation);
            Entry[] next = new Entry[admissions];

            for (int i = 0; i < admissions; i++)
            {
                next[i] = NewQueuedEntry(into: queue, sequence: 201 + i, cancellation: cancellation);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();

            // ReSharper disable once LoopCanBeConvertedToQuery - Aggregate allocates an enumerator, and this test counts only the bytes of the admissions.
            foreach (Entry entry in next)
            {
                queue = queue.Add(entry);
            }

            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(bytes).IsLessThanOrEqualTo(limit);
    }

    private static IStateManager<int> QueueManager(int groupCount) =>
        (groupCount == 0
            ? AsyncConcurrencyStrategyFactory.Queue<int>()
            : AsyncConcurrencyStrategyFactory.QueuePerGroup<object, int, int>(getGroup: v => v % groupCount))
        .CreateStateManager();

    private static TrackedQueue QueueOf(IStateManager<int> manager, int count, AsyncItemCancellationSource cancellation)
    {
        TrackedQueue queue = TrackedQueue.Empty(manager.CreateIndex());

        for (int i = 1; i <= count; i++)
        {
            queue = queue.Add(NewQueuedEntry(into: queue, sequence: i, cancellation: cancellation));
        }

        return queue;
    }

    private static Entry NewQueuedEntry(TrackedQueue into, int sequence, AsyncItemCancellationSource cancellation) =>
        new(
            value: sequence,
            tracked: new TrackedItem(
                item: new QueuedItem(
                    id: Guid.NewGuid(),
                    sequence: sequence,
                    indexKey: into.KeyOf(sequence),
                    value: sequence,
                    cancellation: cancellation,
                    reportCancelFailure: static e => throw e,
                    endIfQueued: static _ => { }),
                status: AsyncItemStatus.Queued),
            completion: null);
#endif

    // Gives the text of the index of `entries`, built with one call for each edit.
    private static string? ModelIndex(AsyncTrackedIndex<int>? index, IEnumerable<Entry> entries)
    {
        if (index is null)
        {
            return null;
        }

        foreach (Entry entry in entries)
        {
            index = index.Add(entry.Tracked.Item);

            if (entry.Status == AsyncItemStatus.Running)
            {
                index = index.Promote(entry.Tracked.Item);
            }
        }

        return index.ToString();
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

        public int RunningCount => this.items.Count(static t => t.Status == AsyncItemStatus.Running);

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

    // Gives one hash code to each third group, thus several groups share a bucket of the index.
    private sealed class SharedHashCodes : IEqualityComparer<int>
    {
        public bool Equals(int x, int y) => x == y;

        public int GetHashCode(int obj) => obj % 3;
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

        public string Items => this.status.ItemsCell.Sample().ToString();

        public int Count => this.status.ItemsCell.Sample().Count;

        public void Dispose() => this.status.Dispose();
    }
}
