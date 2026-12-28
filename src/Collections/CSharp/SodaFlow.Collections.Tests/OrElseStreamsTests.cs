using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     Covers <c>OrElseStreams</c> on the items of a map: the streams that it follows, the
///     stream that wins a transaction, and the transaction in which a new list
///     takes effect. It also checks that the merge gives the same results as the
///     switch of a merge.
/// </summary>
public sealed class OrElseStreamsTests
{
    private static ReactiveCollection<int, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream,
        IEnumerable<int> numbers) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems:
            [
                .. numbers.Select(static number =>
                    TestUtil.Item(number: number, name: "item " + number, score: 10 * number))
            ],
            editsStream);

    // The rows of a view in the order of the score. The stream of a key is the same at each
    // projection of that key, thus a test can send into it after an eviction.
    private static MappedItems<Row> Rows(ReactiveCollection<int, ItemIdentity, ItemState> collection, Sinks sinks) =>
        collection
            .SortBy(static (_, state) => state.Score)
            .Map(key => new Row(Key: key, EventsStreamSink: sinks.For(key)));

    private static Stream<string> TheSwitchOfAMerge(MappedItems<Row> rows) =>
        rows.ItemsCell.Map(static items => items.Select(static Stream<string> (row) => row.EventsStreamSink).OrElse())
            .SwitchS();

    [Test]
    public async Task AMergeGivesTheFiringOfEachRow()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows =
            Rows(collection: Create(editsStream: editsStreamSink, numbers: [1, 2, 3]), sinks: sinks);

        List<string> merged = [];
        using IListener listener = rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink).Listen(merged.Add);

        sinks.For(2).Send("two");
        sinks.For(3).Send("three");
        sinks.For(1).Send("one");

        await Assert.That(merged).IsEquivalentTo(expected: ["two", "three", "one"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ARowThatLeftStopsAndARowThatCameStarts()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows =
            Rows(collection: Create(editsStream: editsStreamSink, numbers: [1, 2, 3]), sinks: sinks);

        List<string> merged = [];
        using IListener listener = rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink).Listen(merged.Add);

        editsStreamSink.Send(TestUtil.Remove(1));
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 4, name: "four", score: 40)));

        sinks.For(1).Send("one");
        sinks.For(4).Send("four");
        sinks.For(2).Send("two");

        await Assert.That(merged).IsEquivalentTo(expected: ["four", "two"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheRowEarlierInTheListWinsATransaction()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows =
            Rows(collection: Create(editsStream: editsStreamSink, numbers: [1, 2, 3]), sinks: sinks);

        List<string> merged = [];
        using IListener listener = rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink).Listen(merged.Add);

        Transaction.RunVoid(() =>
        {
            sinks.For(3).Send("three");
            sinks.For(2).Send("two");
        });

        // A new score moves row 3 to the front. Row 2 keeps its link, at its new position.
        editsStreamSink.Send(TestUtil.Score(key: 3, score: 5));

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
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows =
            Rows(collection: Create(editsStream: editsStreamSink, numbers: [1, 2]), sinks: sinks);

        List<string> merged = [];
        using IListener listener = rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink).Listen(merged.Add);

        // The row that leaves gives its firing of the transaction, and the row that comes gives none.
        Transaction.RunVoid(() =>
        {
            editsStreamSink.Send(TestUtil.Remove(1));
            sinks.For(1).Send("one as it leaves");
        });

        Transaction.RunVoid(() =>
        {
            editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 3, name: "three", score: 30)));
            sinks.For(3).Send("three as it comes");
        });

        sinks.For(3).Send("three");

        await Assert.That(merged)
            .IsEquivalentTo(expected: ["one as it leaves", "three"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TwoRowsWithOneStreamGiveItOneTime()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        StreamSink<string> sharedStreamSink = Stream.CreateSink<string>();

        using MappedItems<Row> rows =
            Create(editsStream: editsStreamSink, numbers: [1, 2, 3]).Map(key => new Row(Key: key, EventsStreamSink: key == 3 ? Stream.CreateSink<string>() : sharedStreamSink));

        List<string> merged = [];
        using IListener listener = rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink).Listen(merged.Add);

        sharedStreamSink.Send("shared");

        // One row that gives the stream leaves, and the other keeps it.
        editsStreamSink.Send(TestUtil.Remove(1));
        sharedStreamSink.Send("still shared");

        editsStreamSink.Send(TestUtil.Remove(2));
        sharedStreamSink.Send("gone");

        await Assert.That(merged)
            .IsEquivalentTo(expected: ["shared", "still shared"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ASelectorThatThrowsFailsItsTransactionAndKeepsTheListFromBefore()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows =
            Rows(collection: Create(editsStream: editsStreamSink, numbers: [1, 2]), sinks: sinks);

        List<string> merged = [];

        using IListener listener =
            rows.ItemsCell.OrElseStreams(static row =>
                    row.Key == 3 ? throw new InvalidOperationException("no stream") : row.EventsStreamSink)
                .Listen(merged.Add);

        await Assert.That(() => editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 3, name: "three", score: 30))))
            .Throws<InvalidOperationException>();

        sinks.For(1).Send("one");

        // The edit after the failure works, and the merge follows it.
        editsStreamSink.Send(TestUtil.Remove(2));
        sinks.For(2).Send("two");
        sinks.For(1).Send("one again");

        await Assert.That(merged)
            .IsEquivalentTo(expected: ["one", "one again"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AMergeThatLinksAgainFollowsTheListOfThatTime()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows =
            Rows(collection: Create(editsStream: editsStreamSink, numbers: [1, 2]), sinks: sinks);

        Stream<string> mergeStream = rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink);
        List<string> merged = [];

        IListener firstListener = mergeStream.Listen(merged.Add);
        sinks.For(1).Send("one");
        firstListener.Dispose();

        // With no listener, a firing unlinks the merge at the end of its transaction.
        sinks.For(1).Send("one with no listener");
        editsStreamSink.Send(TestUtil.Remove(1));
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 3, name: "three", score: 30)));

        using IListener secondListener = mergeStream.Listen(merged.Add);

        sinks.For(1).Send("one after it left");
        sinks.For(3).Send("three");
        sinks.For(2).Send("two");

        await Assert.That(merged)
            .IsEquivalentTo(expected: ["one", "three", "two"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ADisposalLeavesTheMergeWithNoStream()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        MappedItems<Row> rows = Rows(collection: Create(editsStream: editsStreamSink, numbers: [1, 2]), sinks: sinks);

        List<string> merged = [];
        using IListener listener = rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink).Listen(merged.Add);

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
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows =
            Rows(collection: Create(editsStream: editsStreamSink, numbers: [1, 2]), sinks: sinks);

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
    // ReSharper disable once SuggestBaseTypeForParameter - Each caller has a projection, and the helper is for one.
    private static WeakReference MergeAndDrop(MappedItems<Row> rows, Sinks sinks)
    {
        Stream<string> mergeStream = rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink);
        List<string> merged = [];

        mergeStream.Listen(merged.Add).Dispose();
        sinks.For(1).Send("one");

        return new WeakReference(mergeStream);
    }

    // The two forms see the same edits and the same firings, and give the same values. Each step is
    // one transaction, with zero or more edits and zero or more firings in a random order. Thus, a
    // row can leave, come, or move in the transaction of its firing.
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task TheMergeGivesWhatTheSwitchOfAMergeGives(int seed) =>
        await CompareWithTheIdiom(
            seed: seed,
            merge: static rows => rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink),
            idiom: TheSwitchOfAMerge);

    // MergeStreams on the same steps. The idiom maps each stream to a collection of one value, and
    // merges with a concatenation. Thus, the order of a transaction is the order of the rows.
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task MergeStreamsGivesWhatTheSwitchOfAMergeWithAConcatenationGives(int seed) =>
        await CompareWithTheIdiom(
            seed: seed,
            merge: static rows => rows.ItemsCell.MergeStreams(static row => row.EventsStreamSink).Map(Joined),
            idiom: static rows =>
                rows.ItemsCell
                    .Map(static items =>
                        items
                            .Select(static row =>
                                row.EventsStreamSink.Map(static IReadOnlyCollection<string> (value) => [value]))
                            .Merge(static IReadOnlyCollection<string> (left, right) => [.. left, .. right]))
                    .SwitchS()
                    .Map(Joined));

    private static string Joined(IReadOnlyCollection<string> values) => string.Join(separator: "|", values: values);

    private static async Task CompareWithTheIdiom(
        int seed,
        Func<MappedItems<Row>, Stream<string>> merge,
        Func<MappedItems<Row>, Stream<string>> idiom)
    {
        Random random = new(seed);

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();
        HashSet<int> present = [.. Enumerable.Range(start: 1, count: 20)];

        using MappedItems<Row> rows =
            Rows(collection: Create(editsStream: editsStreamSink, numbers: [.. present]), sinks: sinks);

        List<string> merged = [];
        List<string> switched = [];
        using IListener mergeListener = merge(rows).Listen(merged.Add);
        using IListener switchListener = idiom(rows).Listen(switched.Add);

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
                            editsStreamSink.Send(
                                TestUtil.Add(TestUtil.Item(number: key, name: "k" + key, score: score))));

                        break;
                    case 1 when present.Contains(key):
                        edited = present.Remove(key);
                        actions.Add(() => editsStreamSink.Send(TestUtil.Remove(key)));
                        break;
                    case 2 when present.Contains(key):
                        edited = true;
                        actions.Add(() => editsStreamSink.Send(TestUtil.Score(key: key, score: score)));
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

    // The merge unlinked with a row in the set of its switch, and the row then left. A wait on the
    // merge roots itself in that set. The set of a stream that left must not keep the merge alive.
    // Only the sink of the row lives on, as in the switch of a merge, which nothing else holds.
    [Test]
    public async Task ARowThatLeftWhileTheMergeWasUnlinkedDoesNotKeepAWaitOnTheMerge()
    {
        Sinks sinks = new();

        WeakReference merge = WaitOnAMergeWhoseRowLeft(sinks);

        CollectAll();

        await Assert.That(merge.IsAlive)
            .IsFalse()
            .Because("the sink of the row that left holds no set of the merge");

        // The sink of the row that left stays alive to here.
        sinks.For(1).Send("one");
    }

    // The merge had a listener when its one row left, and the listener then went. Nothing fired.
    // The removal of the row takes its set out of the merge, thus a wait on the merge that nothing
    // else holds is not kept alive by the sink of the row that left.
    [Test]
    public async Task ARowThatLeftWhileTheMergeWasLinkedDoesNotKeepAWaitOnTheMerge()
    {
        Sinks sinks = new();

        WeakReference merge = WaitOnAMergeWhoseRowLeftWhileLinked(sinks);

        CollectAll();

        await Assert.That(merge.IsAlive)
            .IsFalse()
            .Because("the sink of the row that left holds no set of the merge");

        // The sink of the row that left stays alive to here.
        sinks.For(1).Send("one");
    }

    // A row that comes with a stream that ranks above the list, and that stream fires later in the
    // same transaction. The new list takes effect at the commit, thus the firing does not come out,
    // and the link in the last phase queues no firing of that transaction.
    [Test]
    public async Task ARowThatComesWithADeepStreamThatFiresInItsTransactionGivesNothingAndDoesNotThrow()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();
        Stream<string> deepStream = sinks.For(3);

        for (int depth = 0; depth < 100; depth++)
        {
            deepStream = deepStream.Map(static value => value);
        }

        using MappedItems<Stream<string>> rows =
            StreamRows(
                collection: Create(editsStream: editsStreamSink, numbers: [1, 2]),
                streamOf: key => key == 3 ? deepStream : sinks.For(key));

        List<string> merged = [];
        using IListener listener = rows.ItemsCell.OrElseStreams(static stream => stream).Listen(merged.Add);

        Transaction.RunVoid(() =>
        {
            editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 3, name: "three", score: 30)));
            sinks.For(3).Send("three as it comes");
        });

        sinks.For(3).Send("three");

        await Assert.That(merged).IsEquivalentTo(expected: ["three"], ordering: CollectionOrdering.Matching);
    }

    // A listener that comes in the transaction of a firing links the merge again. The switch gives
    // that firing, thus the merge gives it too.
    [Test]
    public async Task AListenerThatLinksTheMergeAfterAFiringOfItsTransactionGetsThatFiring()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows =
            Rows(collection: Create(editsStream: editsStreamSink, numbers: [1, 2]), sinks: sinks);

        Stream<string> mergeStream = rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink);
        mergeStream.Listen(static _ => { }).Dispose();
        sinks.For(1).Send("one with no listener");

        List<string> merged = [];
        IListener? listener = null;

        // The handler of the firing runs in the drain, after the row fired.
        // ReSharper disable once AccessToDisposedClosure - The handler runs in the send below, before the disposal.
        using (sinks.For(1).Listen(_ => listener ??= mergeStream.Listen(merged.Add)))
        {
            sinks.For(1).Send("one");
        }

        sinks.For(1).Send("two");
        listener?.Dispose();

        await Assert.That(merged).IsEquivalentTo(expected: ["one", "two"], ordering: CollectionOrdering.Matching);
    }

    // The stream of the row that comes is a map with no link to its source: a firing with no
    // listener unlinked it. Its source is a deep stream, which fires in the drain after the list.
    // The merge pins the map when the list fires. Thus, the map links again in the drain, and the
    // link in the last phase replays nothing.
    [Test]
    public async Task ARowThatComesWithAnUnlinkedMapOfADeepStreamThatFiresInItsTransactionDoesNotThrow()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();
        Stream<string> deepStream = sinks.For(3);

        for (int depth = 0; depth < 100; depth++)
        {
            deepStream = deepStream.Map(static value => value);
        }

        // A listener keeps the deep stream linked. Thus, it fires in the drain, after the list.
        using IListener deepListener = deepStream.Listen(static _ => { });
        Stream<string> mappedStream = deepStream.Map(static value => value);

        mappedStream.Listen(static _ => { }).Dispose();
        sinks.For(3).Send("three with no listener");

        await Assert.That(LinkCount(deepStream)).IsEqualTo(1);

        using MappedItems<Stream<string>> rows =
            StreamRows(
                collection: Create(editsStream: editsStreamSink, numbers: [1, 2]),
                streamOf: key => key == 3 ? mappedStream : sinks.For(key));

        List<string> merged = [];
        using IListener listener = rows.ItemsCell.OrElseStreams(static stream => stream).Listen(merged.Add);

        Transaction.RunVoid(() =>
        {
            editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 3, name: "three", score: 30)));
            sinks.For(3).Send("three as it comes");
        });

        sinks.For(3).Send("three");

        await Assert.That(merged).IsEquivalentTo(expected: ["three"], ordering: CollectionOrdering.Matching);
    }

    // The merge unpins a map at the commit. Thus, after its row left, a firing of its sink with no
    // other listener unlinks the map from its sink.
    [Test]
    public async Task AMapThatCameAndLeftUnlinksFromItsSink()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();
        Stream<string> mappedStream = sinks.For(3).Map(static value => value);

        using MappedItems<Stream<string>> rows =
            StreamRows(
                collection: Create(editsStream: editsStreamSink, numbers: [1, 2]),
                streamOf: key => key == 3 ? mappedStream : sinks.For(key));

        using IListener listener = rows.ItemsCell.OrElseStreams(static stream => stream).Listen(static _ => { });

        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 3, name: "three", score: 30)));

        await Assert.That(LinkCount(sinks.For(3))).IsEqualTo(1);

        editsStreamSink.Send(TestUtil.Remove(3));
        sinks.For(3).Send("three with no listener");

        await Assert.That(LinkCount(sinks.For(3)))
            .IsEqualTo(0)
            .Because("the map has no listener and no pin");
    }

    // A wait on the merge roots itself in the sets of the linked streams. Thus, the sink of a row
    // keeps the wait alive when nothing else holds the merge, the rows, or the collection.
    [Test]
    public async Task TheSinkOfARowKeepsAWaitOnTheMergeAlive()
    {
        Sinks sinks = new();

        Task<string> wait = WaitOnAMergeThatNothingHolds(sinks);

        CollectAll();
        sinks.For(1).Send("one");

        await Assert.That(wait.IsCompleted).IsTrue();
        await Assert.That(await wait).IsEqualTo("one");
    }

    // The same with three rows, where only the sink of the last row lives on. Each linked stream
    // holds the wait, not only the first one.
    [Test]
    public async Task TheSinkOfTheLastOfThreeRowsKeepsAWaitOnTheMergeAlive()
    {
        (Task<string> wait, StreamSink<string> lastStreamSink) = WaitOnAMergeThatOnlyTheLastSinkHolds();

        CollectAll();
        lastStreamSink.Send("three");

        await Assert.That(wait.IsCompleted).IsTrue();
        await Assert.That(await wait).IsEqualTo("three");
    }

    // Two rows with two maps of one sink share one set. The set stays while one of the two rows
    // stays.
    [Test]
    public async Task ASetThatTwoRowsShareStaysWhenOneOfThemLeaves()
    {
        StreamSink<string> sharedStreamSink = Stream.CreateSink<string>();

        Task<string> wait = WaitOnTwoMapsOfOneSinkAfterOneLeft(sharedStreamSink);

        CollectAll();
        sharedStreamSink.Send("shared");

        await Assert.That(wait.IsCompleted).IsTrue();
        await Assert.That(await wait).IsEqualTo("shared");
    }

    // With no listener, a firing unlinks the merge in the last phase, before the commit of a new
    // list in the same transaction. The commit then links nothing.
    [Test]
    public async Task AnUnlinkBeforeTheCommitOfANewListLeavesNoLink()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows =
            Rows(collection: Create(editsStream: editsStreamSink, numbers: [1, 2, 3]), sinks: sinks);

        Stream<string> mergeStream = rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink);
        mergeStream.Listen(static _ => { }).Dispose();

        Transaction.RunVoid(() =>
        {
            sinks.For(1).Send("one with no listener");
            editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 4, name: "four", score: 40)));
        });

        int[] links = [.. Enumerable.Range(start: 1, count: 4).Select(key => LinkCount(sinks.For(key)))];

        await Assert.That(links).IsEquivalentTo(expected: [0, 0, 0, 0], ordering: CollectionOrdering.Matching);

        GC.KeepAlive(mergeStream);
    }

    // The merge selects its first list in the drain, after the body. A body that throws stops the
    // drain, but the merge that it built stays in the graph. Thus, the merge selects its first list
    // after the failure, and each stream of the list then reaches the output.
    [Test]
    public async Task AMergeThatABodyThatThrowsMadeSendsTheFiringsOfItsRows()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows =
            Rows(collection: Create(editsStream: editsStreamSink, numbers: [1, 2]), sinks: sinks);

        List<Cell<string>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    // ReSharper disable once AccessToDisposedClosure - The body runs in the call, before the disposal.
                    made.Add(rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink).Hold("none"));
                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        sinks.For(2).Send("two");

        await Assert.That(made[0].Sample()).IsEqualTo("two");

        sinks.For(1).Send("one");

        await Assert.That(made[0].Sample()).IsEqualTo("one");
    }

    // The same for a merge with no listener, which a later transaction links.
    [Test]
    public async Task AMergeThatABodyThatThrowsMadeFiresInALaterTransaction()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows =
            Rows(collection: Create(editsStream: editsStreamSink, numbers: [1, 2]), sinks: sinks);

        List<Stream<string>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    // ReSharper disable once AccessToDisposedClosure - The body runs in the call, before the disposal.
                    made.Add(rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink));
                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        List<string> merged = [];

        using (made[0].Listen(merged.Add))
        {
            sinks.For(1).Send("one");
            sinks.For(2).Send("two");
        }

        await Assert.That(merged).IsEquivalentTo(expected: ["one", "two"], ordering: CollectionOrdering.Matching);
    }

    // The body adds a listener to the merge, then removes it. The merge selects after the failure.
    // The first firing after that finds no listener, and it unlinks the output and each row. The
    // merge then selects again at its next link.
    [Test]
    public async Task AMergeWithNoListenerAfterAFailureUnlinksEachRowAndSelectsAtItsNextLink()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows =
            Rows(collection: Create(editsStream: editsStreamSink, numbers: [1, 2]), sinks: sinks);

        List<Stream<string>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    // ReSharper disable once AccessToDisposedClosure - The body runs in the call, before the disposal.
                    Stream<string> mergeStream = rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink);

                    made.Add(mergeStream);
                    mergeStream.Listen(static _ => { }).Dispose();
                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        sinks.For(1).Send("one with no listener");

        int[] links = [LinkCount(sinks.For(1)), LinkCount(sinks.For(2))];

        List<string> merged = [];

        using (made[0].Listen(merged.Add))
        {
            sinks.For(2).Send("two");
        }

        await Assert.That(links).IsEquivalentTo(expected: [0, 0], ordering: CollectionOrdering.Matching);
        await Assert.That(merged).IsEquivalentTo(expected: ["two"], ordering: CollectionOrdering.Matching);
    }

    // A posted action runs in a transaction of its own, which fails in the same manner.
    [Test]
    public async Task AMergeThatAPostedActionThatThrowsMadeSendsTheFiringsOfItsRows()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        using MappedItems<Row> rows =
            Rows(collection: Create(editsStream: editsStreamSink, numbers: [1, 2]), sinks: sinks);

        List<Cell<string>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                    Transaction.Post(() =>
                    {
                        // ReSharper disable once AccessToDisposedClosure - The body runs in the call, before the disposal.
                        made.Add(rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink).Hold("none"));
                        throw new InvalidOperationException("posted");
                    })))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("posted");

        sinks.For(1).Send("one");

        await Assert.That(made[0].Sample()).IsEqualTo("one");
    }

    private static MappedItems<Stream<string>> StreamRows(
        ReactiveCollection<int, ItemIdentity, ItemState> collection,
        Func<int, Stream<string>> streamOf) =>
        collection
            .SortBy(static (_, state) => state.Score)
            .Map(streamOf);

    private static void CollectAll()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    // The number of links in the node of a stream. The node is internal to SodaFlow.Core, thus this
    // reads it by reflection.
    private static int LinkCount<T>(Stream<T> stream)
    {
        object node =
            typeof(Stream<T>)
                .GetField(name: "Node", bindingAttr: BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(stream)
            ?? throw new InvalidOperationException("The stream has no field with the name Node.");

        object targets =
            node.GetType()
                .GetMethod(name: "GetListenersCopy", bindingAttr: BindingFlags.Instance | BindingFlags.NonPublic)
                ?.Invoke(obj: node, parameters: null)
            ?? throw new InvalidOperationException("The node has no method with the name GetListenersCopy.");

        return targets.GetType()
                .GetProperty(name: "Count", bindingAttr: BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(targets) is int count
            ? count
            : throw new InvalidOperationException("The targets have no Count.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference WaitOnAMergeWhoseRowLeft(Sinks sinks)
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        MappedItems<Row> rows = Rows(collection: Create(editsStream: editsStreamSink, numbers: [1]), sinks: sinks);
        Stream<string> mergeStream = rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink);

        mergeStream.Listen(static _ => { }).Dispose();
        sinks.For(1).Send("one with no listener");
        editsStreamSink.Send(TestUtil.Remove(1));
        _ = mergeStream.ListenOnceAsync();

        return new WeakReference(mergeStream);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference WaitOnAMergeWhoseRowLeftWhileLinked(Sinks sinks)
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        MappedItems<Row> rows = Rows(collection: Create(editsStream: editsStreamSink, numbers: [1]), sinks: sinks);
        Stream<string> mergeStream = rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink);

        IListener listener = mergeStream.Listen(static _ => { });
        editsStreamSink.Send(TestUtil.Remove(1));
        listener.Dispose();
        _ = mergeStream.ListenOnceAsync();

        return new WeakReference(mergeStream);
    }

    // The sinks of the first two rows go with this frame. The caller keeps the sink of the third.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Task<string> Wait, StreamSink<string> Last) WaitOnAMergeThatOnlyTheLastSinkHolds()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Sinks sinks = new();

        MappedItems<Row> rows =
            Rows(collection: Create(editsStream: editsStreamSink, numbers: [1, 2, 3]), sinks: sinks);

        return (rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink).ListenOnceAsync(), sinks.For(3));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<string> WaitOnAMergeThatNothingHolds(Sinks sinks)
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        MappedItems<Row> rows = Rows(collection: Create(editsStream: editsStreamSink, numbers: [1, 2]), sinks: sinks);

        return rows.ItemsCell.OrElseStreams(static row => row.EventsStreamSink).ListenOnceAsync();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<string> WaitOnTwoMapsOfOneSinkAfterOneLeft(Stream<string> sharedStream)
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Stream<string> firstStream = sharedStream.Map(static value => "first " + value);
        Stream<string> secondStream = sharedStream.Map(static value => value);

        MappedItems<Stream<string>> rows =
            StreamRows(
                collection: Create(editsStream: editsStreamSink, numbers: [1, 2]),
                streamOf: key => key == 1 ? firstStream : secondStream);

        Task<string> wait = rows.ItemsCell.OrElseStreams(static stream => stream).ListenOnceAsync();
        editsStreamSink.Send(TestUtil.Remove(1));

        return wait;
    }

    private sealed record Row(int Key, StreamSink<string> EventsStreamSink);

    private sealed class Sinks
    {
        private readonly Dictionary<int, StreamSink<string>> sinks = [];

        internal StreamSink<string> For(int key)
        {
            if (!this.sinks.TryGetValue(key: key, value: out StreamSink<string>? streamSink))
            {
                streamSink = Stream.CreateSink<string>();
                this.sinks.Add(key: key, value: streamSink);
            }

            return streamSink;
        }
    }
}
