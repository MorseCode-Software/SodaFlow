using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     Covers <c>MappedItems.MergeStreams</c>: the streams that it follows, the
///     stream that wins a transaction, and the transaction in which a new list
///     takes effect. It also checks that the merge gives the same results as the
///     switch of a merge.
/// </summary>
public sealed class MergeStreamsTests
{
    private static ReactiveCollection<int, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> edits,
        IEnumerable<int> numbers) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems:
            [
                .. numbers.Select(static number =>
                    TestUtil.Item(number: number, name: "item " + number, score: 10 * number))
            ],
            edits);

    // The rows of a view in the order of the score. The stream of a key is the same at each
    // projection of that key, thus a test can send into it after an eviction.
    private static MappedItems<Row> Rows(ReactiveCollection<int, ItemIdentity, ItemState> collection, Sinks sinks) =>
        collection
            .SortBy(static (_, state) => state.Score)
            .Map(key => new Row(Key: key, Events: sinks.For(key)));

    private static Stream<string> TheSwitchOfAMerge(MappedItems<Row> rows) =>
        rows.Items.Map(static items => items.Select(static Stream<string> (row) => row.Events).OrElse()).SwitchS();

    [Test]
    public async Task AMergeGivesTheFiringOfEachRow()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> edits =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows = Rows(collection: Create(edits: edits, numbers: [1, 2, 3]), sinks: sinks);

        List<string> merged = [];
        using IListener listener = rows.MergeStreams(static row => row.Events).Listen(merged.Add);

        sinks.For(2).Send("two");
        sinks.For(3).Send("three");
        sinks.For(1).Send("one");

        await Assert.That(merged).IsEquivalentTo(expected: ["two", "three", "one"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ARowThatLeftStopsAndARowThatCameStarts()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> edits =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows = Rows(collection: Create(edits: edits, numbers: [1, 2, 3]), sinks: sinks);

        List<string> merged = [];
        using IListener listener = rows.MergeStreams(static row => row.Events).Listen(merged.Add);

        edits.Send(TestUtil.Remove(1));
        edits.Send(TestUtil.Add(TestUtil.Item(number: 4, name: "four", score: 40)));

        sinks.For(1).Send("one");
        sinks.For(4).Send("four");
        sinks.For(2).Send("two");

        await Assert.That(merged).IsEquivalentTo(expected: ["four", "two"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheRowEarlierInTheListWinsATransaction()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> edits =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows = Rows(collection: Create(edits: edits, numbers: [1, 2, 3]), sinks: sinks);

        List<string> merged = [];
        using IListener listener = rows.MergeStreams(static row => row.Events).Listen(merged.Add);

        Transaction.RunVoid(() =>
        {
            sinks.For(3).Send("three");
            sinks.For(2).Send("two");
        });

        // A new score moves row 3 to the front. Row 2 keeps its link, at its new position.
        edits.Send(TestUtil.Score(key: 3, score: 5));

        Transaction.RunVoid(() =>
        {
            sinks.For(2).Send("two again");
            sinks.For(3).Send("three again");
        });

        await Assert.That(merged)
            .IsEquivalentTo(expected: ["two", "three again"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ANewListTakesEffectAtTheCommitOfItsTransaction()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> edits =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows = Rows(collection: Create(edits: edits, numbers: [1, 2]), sinks: sinks);

        List<string> merged = [];
        using IListener listener = rows.MergeStreams(static row => row.Events).Listen(merged.Add);

        // The row that leaves gives its firing of the transaction, and the row that comes gives none.
        Transaction.RunVoid(() =>
        {
            edits.Send(TestUtil.Remove(1));
            sinks.For(1).Send("one as it leaves");
        });

        Transaction.RunVoid(() =>
        {
            edits.Send(TestUtil.Add(TestUtil.Item(number: 3, name: "three", score: 30)));
            sinks.For(3).Send("three as it comes");
        });

        sinks.For(3).Send("three");

        await Assert.That(merged)
            .IsEquivalentTo(expected: ["one as it leaves", "three"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TwoRowsWithOneStreamGiveItOneTime()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> edits =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        StreamSink<string> shared = Stream.CreateSink<string>();

        using MappedItems<Row> rows =
            Create(edits: edits, numbers: [1, 2, 3]).Map(key => new Row(Key: key, Events: key == 3 ? Stream.CreateSink<string>() : shared));

        List<string> merged = [];
        using IListener listener = rows.MergeStreams(static row => row.Events).Listen(merged.Add);

        shared.Send("shared");

        // One row that gives the stream leaves, and the other keeps it.
        edits.Send(TestUtil.Remove(1));
        shared.Send("still shared");

        edits.Send(TestUtil.Remove(2));
        shared.Send("gone");

        await Assert.That(merged)
            .IsEquivalentTo(expected: ["shared", "still shared"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ASelectorThatThrowsFailsItsTransactionAndKeepsTheListFromBefore()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> edits =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows = Rows(collection: Create(edits: edits, numbers: [1, 2]), sinks: sinks);

        List<string> merged = [];

        using IListener listener =
            rows.MergeStreams(static row =>
                    row.Key == 3 ? throw new InvalidOperationException("no stream") : row.Events)
                .Listen(merged.Add);

        await Assert.That(() => edits.Send(TestUtil.Add(TestUtil.Item(number: 3, name: "three", score: 30))))
            .Throws<InvalidOperationException>();

        sinks.For(1).Send("one");

        // The edit after the failure works, and the merge follows it.
        edits.Send(TestUtil.Remove(2));
        sinks.For(2).Send("two");
        sinks.For(1).Send("one again");

        await Assert.That(merged)
            .IsEquivalentTo(expected: ["one", "one again"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AMergeThatLinksAgainFollowsTheListOfThatTime()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> edits =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows = Rows(collection: Create(edits: edits, numbers: [1, 2]), sinks: sinks);

        Stream<string> merge = rows.MergeStreams(static row => row.Events);
        List<string> merged = [];

        IListener first = merge.Listen(merged.Add);
        sinks.For(1).Send("one");
        first.Dispose();

        // With no listener, a firing unlinks the merge at the end of its transaction.
        sinks.For(1).Send("one with no listener");
        edits.Send(TestUtil.Remove(1));
        edits.Send(TestUtil.Add(TestUtil.Item(number: 3, name: "three", score: 30)));

        using IListener second = merge.Listen(merged.Add);

        sinks.For(1).Send("one after it left");
        sinks.For(3).Send("three");
        sinks.For(2).Send("two");

        await Assert.That(merged)
            .IsEquivalentTo(expected: ["one", "three", "two"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ADisposalLeavesTheMergeWithNoStream()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> edits =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        MappedItems<Row> rows = Rows(collection: Create(edits: edits, numbers: [1, 2]), sinks: sinks);

        List<string> merged = [];
        using IListener listener = rows.MergeStreams(static row => row.Events).Listen(merged.Add);

        sinks.For(1).Send("one");
        rows.Dispose();
        sinks.For(1).Send("one after the disposal");
        sinks.For(2).Send("two after the disposal");

        await Assert.That(merged).IsEquivalentTo(expected: ["one"], ordering: CollectionOrdering.Matching);
    }

    // The output holds each link to a stream with a weak view, as each operator does. Thus, the sinks
    // of the rows, which live on, do not keep a merge that nothing holds.
    [Test]
    public async Task TheStreamOfARowDoesNotKeepTheMergeAlive()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> edits =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows = Rows(collection: Create(edits: edits, numbers: [1, 2]), sinks: sinks);

        WeakReference merge = MergeAndDrop(rows: rows, sinks: sinks);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        await Assert.That(merge.IsAlive).IsFalse();

        // The sinks and the rows stay alive to here. Thus, the garbage collector frees only the
        // merge.
        sinks.For(1).Send("one");
        GC.KeepAlive(rows);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference MergeAndDrop(MappedItems<Row> rows, Sinks sinks)
    {
        Stream<string> merge = rows.MergeStreams(static row => row.Events);
        List<string> merged = [];

        merge.Listen(merged.Add).Dispose();
        sinks.For(1).Send("one");

        return new WeakReference(merge);
    }

    // The two forms see the same edits and the same firings, and give the same values. Each step is
    // one transaction, with zero or more edits and zero or more firings in a random order. Thus, a
    // row can leave, come, or move in the transaction of its firing.
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task TheMergeGivesWhatTheSwitchOfAMergeGives(int seed)
    {
        Random random = new(seed);

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> edits =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();
        HashSet<int> present = [.. Enumerable.Range(start: 1, count: 20)];

        using MappedItems<Row> rows =
            Rows(collection: Create(edits: edits, numbers: [.. present]), sinks: sinks);

        List<string> merged = [];
        List<string> switched = [];
        using IListener mergeListener = rows.MergeStreams(static row => row.Events).Listen(merged.Add);
        using IListener switchListener = TheSwitchOfAMerge(rows).Listen(switched.Add);

        for (int step = 0; step < 400; step++)
        {
            List<Action> actions = [];
            bool edited = false;
            HashSet<int> fired = [];

            // A sink takes one send in each transaction. Thus, a step makes one edit at most, and
            // fires each key one time at most.
            for (int count = random.Next(5); count > 0; count--)
            {
                int key = 1 + random.Next(30);
                int kind = edited ? 3 : random.Next(4);
                int score = random.Next(500);

                switch (kind)
                {
                    case 0 when !present.Contains(key):
                        edited = present.Add(key);

                        actions.Add(() =>
                            edits.Send(TestUtil.Add(TestUtil.Item(number: key, name: "k" + key, score: score))));

                        break;
                    case 1 when present.Contains(key):
                        edited = present.Remove(key);
                        actions.Add(() => edits.Send(TestUtil.Remove(key)));
                        break;
                    case 2 when present.Contains(key):
                        edited = true;
                        actions.Add(() => edits.Send(TestUtil.Score(key: key, score: score)));
                        break;
                    default:
                        if (fired.Add(key))
                        {
                            string value = $"{step}:{key}";
                            actions.Add(() => sinks.For(key).Send(value));
                        }

                        break;
                }
            }

            Transaction.RunVoid(() =>
            {
                foreach (Action action in actions)
                {
                    action();
                }
            });
        }

        await Assert.That(merged.Count).IsGreaterThan(100);
        await Assert.That(merged).IsEquivalentTo(expected: switched, ordering: CollectionOrdering.Matching);
    }

    private sealed record Row(int Key, StreamSink<string> Events);

    private sealed class Sinks
    {
        private readonly Dictionary<int, StreamSink<string>> sinks = [];

        internal StreamSink<string> For(int key)
        {
            if (!this.sinks.TryGetValue(key: key, value: out StreamSink<string>? sink))
            {
                sink = Stream.CreateSink<string>();
                this.sinks.Add(key: key, value: sink);
            }

            return sink;
        }
    }
}
