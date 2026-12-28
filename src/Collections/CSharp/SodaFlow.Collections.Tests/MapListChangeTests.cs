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
///     Covers <c>ListChangesStream</c> and <c>ItemsCell</c> of <c>Map</c>: the
///     operations of each change, a reset of the view, a disposal, a failure, and
///     the agreement of the two in each transaction.
/// </summary>
public sealed class MapListChangeTests
{
    private static ReactiveCollection<int, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream,
        int count) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems:
            [
                .. Enumerable.Range(start: 1, count: count)
                    .Select(static number => TestUtil.Item(number: number, name: "item " + number, score: 10 * number))
            ],
            editsStream);

    private static string Describe(ListOperation<Row> operation) =>
        operation.Kind switch
        {
            ListOperationKind.Insert => $"insert {operation.Item.Key} at {operation.Index}",
            ListOperationKind.Remove => $"remove {operation.Item.Key} at {operation.Index}",
            ListOperationKind.Move => $"move {operation.Item.Key} from {operation.OldIndex} to {operation.Index}",
            _ => $"replace {operation.OldItem?.Key} with {operation.Item.Key} at {operation.Index}"
        };

    private static string Describe(ListChange<Row> change) =>
        change.IsReset
            ? $"reset to {string.Join(separator: ", ", values: change.ResetItems.Select(static row => row.Key))}"
            : string.Join(separator: "; ", values: change.Operations.Select(Describe));

    private static string Describe(ViewOperation<int> operation) =>
        operation switch
        {
            ViewInsert<int> insert => $"insert {insert.Key} at {insert.Index}",
            ViewRemove<int> remove => $"remove {remove.Key} at {remove.Index}",
            ViewMove<int> move => $"move {move.Key} from {move.FromIndex} to {move.ToIndex}",
            _ => "update"
        };

    private static List<int> KeysOf(IEnumerable<Row> rows) => [.. rows.Select(static row => row.Key)];

    // An insert, a removal, and a move of the view each give one operation of the rows, with the
    // indexes of the view.
    [Test]
    public async Task EachInsertRemovalAndMoveOfTheViewGivesOneOperation()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> sortedCollection =
            Create(editsStream: editsStreamSink, count: 5).SortBy(static (_, state) => state.Score);

        using MappedItems<Row> rows = sortedCollection.Map(static key => new Row(key));
        List<string> viewChanges = [];
        List<string> listChanges = [];

        using IListener viewListener =
            sortedCollection.KeyChangesStream.Listen(change =>
                viewChanges.Add(
                    string.Join(
                        separator: "; ",
                        values: change.Operations
                            .Where(static operation => operation is not ViewUpdate<int>)
                            .Select(Describe))));

        using IListener listListener = rows.ListChangesStream.Listen(change => listChanges.Add(Describe(change)));

        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 6, name: "six", score: 25)));
        editsStreamSink.Send(TestUtil.Remove(2));
        editsStreamSink.Send(TestUtil.Score(key: 1, score: 45));

        await Assert.That(listChanges)
            .IsEquivalentTo(
                expected: ["insert 6 at 2", "remove 2 at 1", "move 1 from 0 to 3"],
                ordering: CollectionOrdering.Matching);

        await Assert.That(listChanges).IsEquivalentTo(expected: viewChanges, ordering: CollectionOrdering.Matching);

        await Assert.That(KeysOf(rows.ItemsCell.Sample()))
            .IsEquivalentTo(expected: [6, 3, 4, 1, 5], ordering: CollectionOrdering.Matching);
    }

    // An update of the view moves no row. The row reads its own state, thus the rows do not change.
    [Test]
    public async Task AnUpdateOfTheViewGivesNoChange()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> sortedCollection =
            Create(editsStream: editsStreamSink, count: 5).SortBy(static (_, state) => state.Score);

        using MappedItems<Row> rows = sortedCollection.Map(static key => new Row(key));
        int viewChanges = 0;
        int listChanges = 0;
        using IListener viewListener = sortedCollection.KeyChangesStream.Listen(_ => viewChanges++);
        using IListener listListener = rows.ListChangesStream.Listen(_ => listChanges++);
        IReadOnlyList<Row> before = rows.ItemsCell.Sample();

        editsStreamSink.Send(TestUtil.Rename(key: 3, name: "three"));
        editsStreamSink.Send(TestUtil.Score(key: 3, score: 31));

        await Assert.That(viewChanges).IsEqualTo(2);
        await Assert.That(listChanges).IsEqualTo(0);
        await Assert.That(ReferenceEquals(objA: rows.ItemsCell.Sample(), objB: before)).IsTrue();
    }

    // A removal and an add of one key in one edit replaces its item. The root gives a removal and an
    // insert of the key. The row is the same object, thus the two are one move, or nothing when the
    // key stays at its position.
    [Test]
    public async Task ARemovalAndAnInsertOfOneKeyAreOneMoveOrNothing()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStream: editsStreamSink, count: 3);
        using MappedItems<Row> rows = collection.Map(static key => new Row(key));
        List<string> listChanges = [];
        using IListener listListener = rows.ListChangesStream.Listen(change => listChanges.Add(Describe(change)));
        Row second = rows.ItemsCell.Sample()[1];

        editsStreamSink.Send(TestUtil.Remove(2).CombineWith(TestUtil.Add(TestUtil.Item(number: 2, name: "two again", score: 20))));
        IReadOnlyList<Row> afterTheMove = rows.ItemsCell.Sample();
        editsStreamSink.Send(TestUtil.Remove(2).CombineWith(TestUtil.Add(TestUtil.Item(number: 2, name: "two once more", score: 20))));

        await Assert.That(listChanges).IsEquivalentTo(expected: ["move 2 from 1 to 2"], ordering: CollectionOrdering.Matching);
        await Assert.That(KeysOf(afterTheMove)).IsEquivalentTo(expected: [1, 3, 2], ordering: CollectionOrdering.Matching);
        await Assert.That(ReferenceEquals(objA: afterTheMove[2], objB: second)).IsTrue();
        await Assert.That(ReferenceEquals(objA: rows.ItemsCell.Sample(), objB: afterTheMove)).IsTrue();
    }

    // A reset of the view with few differences is a diff. A one-row scroll of a slice is one removal
    // at the top and one insert at the end.
    [Test]
    public async Task AOneRowScrollOfASliceIsOneRemovalAndOneInsert()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<int> offsetCellSink = Cell.CreateSink(0);

        ReactiveCollection<int, ItemIdentity, ItemState> pageCollection =
            Create(editsStream: editsStreamSink, count: 20)
                .SortBy(static (_, state) => state.Score)
                .Slice(offsetCell: offsetCellSink, limitCell: Cell.Constant(5));

        using MappedItems<Row> rows = pageCollection.Map(static key => new Row(key));
        List<string> listChanges = [];
        using IListener listListener = rows.ListChangesStream.Listen(change => listChanges.Add(Describe(change)));

        offsetCellSink.Send(1);

        await Assert.That(listChanges)
            .IsEquivalentTo(expected: ["remove 1 at 0; insert 6 at 4"], ordering: CollectionOrdering.Matching);

        await Assert.That(KeysOf(rows.ItemsCell.Sample()))
            .IsEquivalentTo(expected: [2, 3, 4, 5, 6], ordering: CollectionOrdering.Matching);
    }

    // A new order of a small view is a diff of moves only, and the moves are the fewest.
    [Test]
    public async Task ANewOrderOfASmallViewIsMoves()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink =
            Cell.CreateSink(KeyOrder<int, ItemIdentity, ItemState>.By(static (_, state) => state.Score));

        using MappedItems<Row> rows =
            Create(editsStream: editsStreamSink, count: 5).SortBy(orderCellSink).Map(static key => new Row(key));

        List<string> listChanges = [];
        using IListener listListener = rows.ListChangesStream.Listen(change => listChanges.Add(Describe(change)));
        IReadOnlyList<Row> before = rows.ItemsCell.Sample();

        orderCellSink.Send(KeyOrder<int, ItemIdentity, ItemState>.ByDescending(static (_, state) => state.Score));

        await Assert.That(listChanges)
            .IsEquivalentTo(
                expected: ["move 1 from 0 to 4; move 2 from 0 to 3; move 3 from 0 to 2; move 4 from 0 to 1"],
                ordering: CollectionOrdering.Matching);

        await Assert.That(rows.ItemsCell.Sample())
            .IsEquivalentTo(expected: before.Reverse(), ordering: CollectionOrdering.Matching);
    }

    // A reset above the limits of the diff is a reset of the rows, with the new rows.
    [Test]
    public async Task ALargeResetOfTheViewGivesAReset()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<int> offsetCellSink = Cell.CreateSink(0);

        ReactiveCollection<int, ItemIdentity, ItemState> pageCollection =
            Create(editsStream: editsStreamSink, count: 200)
                .SortBy(static (_, state) => state.Score)
                .Slice(offsetCell: offsetCellSink, limitCell: Cell.Constant(50));

        using MappedItems<Row> rows = pageCollection.Map(static key => new Row(key));
        List<ListChange<Row>> listChanges = [];
        using IListener listListener = rows.ListChangesStream.Listen(listChanges.Add);

        // A page turn: fifty removals and fifty inserts, more than the rows of the page.
        offsetCellSink.Send(50);

        await Assert.That(listChanges.Count).IsEqualTo(1);
        await Assert.That(listChanges[0].IsReset).IsTrue();
        await Assert.That(listChanges[0].Operations).IsEmpty();
        await Assert.That(listChanges[0].Count).IsEqualTo(50);

        await Assert.That(KeysOf(listChanges[0].ResetItems))
            .IsEquivalentTo(expected: Enumerable.Range(start: 51, count: 50), ordering: CollectionOrdering.Matching);

        await Assert.That(rows.ItemsCell.Sample()).IsEquivalentTo(expected: listChanges[0].ResetItems, ordering: CollectionOrdering.Matching);
    }

    // A scroll of forty rows in a page of two hundred is eighty operations: fewer than the rows of the
    // page, and more than the limit of a diff. It is a reset of the rows.
    [Test]
    public async Task AResetAboveTheLimitOfOperationsGivesAReset()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<int> offsetCellSink = Cell.CreateSink(0);

        ReactiveCollection<int, ItemIdentity, ItemState> pageCollection =
            Create(editsStream: editsStreamSink, count: 400)
                .SortBy(static (_, state) => state.Score)
                .Slice(offsetCell: offsetCellSink, limitCell: Cell.Constant(200));

        using MappedItems<Row> rows = pageCollection.Map(static key => new Row(key));
        List<ListChange<Row>> listChanges = [];
        using IListener listListener = rows.ListChangesStream.Listen(listChanges.Add);

        offsetCellSink.Send(32);
        offsetCellSink.Send(72);

        await Assert.That(listChanges.Count).IsEqualTo(2);
        await Assert.That(listChanges[0].IsReset).IsFalse().Because("a scroll of 32 rows is 64 operations");
        await Assert.That(listChanges[0].Operations.Count).IsEqualTo(64);
        await Assert.That(listChanges[1].IsReset).IsTrue().Because("a scroll of 40 rows is 80 operations");

        await Assert.That(KeysOf(rows.ItemsCell.Sample()))
            .IsEquivalentTo(expected: Enumerable.Range(start: 73, count: 200), ordering: CollectionOrdering.Matching);
    }

    // The disposal empties the rows in its transaction, and the change is a reset with no items.
    [Test]
    public async Task ADisposalGivesAResetWithNoItems()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        MappedItems<Row> rows = Create(editsStream: editsStreamSink, count: 3).Map(static key => new Row(key));
        List<ListChange<Row>> listChanges = [];
        using IListener listListener = rows.ListChangesStream.Listen(listChanges.Add);

        rows.Dispose();
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 9, name: "nine", score: 90)));

        await Assert.That(listChanges.Count).IsEqualTo(1);
        await Assert.That(listChanges[0].IsReset).IsTrue();
        await Assert.That(listChanges[0].ResetItems).IsEmpty();
        await Assert.That(listChanges[0].Count).IsEqualTo(0);
        await Assert.That(rows.ItemsCell.Sample()).IsEmpty();
    }

    // A listener that throws fails the transaction after the change of the rows. The rows go back, a
    // listener on the scheduler gets nothing, and the next change applies to the rows from before.
    [Test]
    public async Task ATransactionThatFailsGivesNoChange()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> sortedCollection =
            Create(editsStream: editsStreamSink, count: 5).SortBy(static (_, state) => state.Score);

        using MappedItems<Row> rows = sortedCollection.Map(static key => new Row(key));
        StrongBox<bool> fail = new(true);
        List<Action> posted = [];
        List<Row> mirror = [.. rows.ItemsCell.Sample()];
        IReadOnlyList<Row> before = rows.ItemsCell.Sample();

        using IListener failureListener =
            rows.ListChangesStream.Listen(_ =>
            {
                if (fail.Value)
                {
                    throw new InvalidOperationException("fail");
                }
            });

        using IListener mirrorListener = rows.ListChangesStream.ListenOn(post: posted.Add, handler: change => change.ApplyTo(mirror));

        await Assert.That(() => editsStreamSink.Send(TestUtil.Score(key: 1, score: 35)))
            .ThrowsExactly<InvalidOperationException>();

        int postedByTheFailure = posted.Count;
        IReadOnlyList<Row> afterTheFailure = rows.ItemsCell.Sample();
        fail.Value = false;
        editsStreamSink.Send(TestUtil.Score(key: 2, score: 45));

        foreach (Action action in posted)
        {
            action();
        }

        await Assert.That(postedByTheFailure).IsEqualTo(0);
        await Assert.That(ReferenceEquals(objA: afterTheFailure, objB: before)).IsTrue();
        await Assert.That(KeysOf(mirror)).IsEquivalentTo(expected: [1, 3, 4, 2, 5], ordering: CollectionOrdering.Matching);
        await Assert.That(rows.ItemsCell.Sample()).IsEquivalentTo(expected: mirror, ordering: CollectionOrdering.Matching);
    }

    // A snapshot in the transaction of a change gives the items from before that transaction, also
    // when the rows changed in it.
    [Test]
    public async Task ASnapshotInTheTransactionOfAChangeGivesTheItemsFromBefore()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> sortedCollection =
            Create(editsStream: editsStreamSink, count: 5).SortBy(static (_, state) => state.Score);

        using MappedItems<Row> rows = sortedCollection.Map(static key => new Row(key));
        List<int>? sampled = null;

        // The snapshot comes from the change of the rows, thus it runs after the rows changed in the
        // transaction. A read of the items from before builds them from the rows and the steps of the
        // transaction, or takes the items that an earlier read built. The model check below covers
        // the first path.
        using IListener probeListener =
            rows.ListChangesStream.Snapshot(cell: rows.ItemsCell, f: static (_, items) => KeysOf(items))
                .Listen(keys => sampled = keys);

        editsStreamSink.Send(TestUtil.Score(key: 1, score: 35));
        editsStreamSink.Send(TestUtil.Remove(4));

        await Assert.That(sampled).IsEquivalentTo(expected: [2, 3, 1, 4, 5], ordering: CollectionOrdering.Matching);
        await Assert.That(KeysOf(rows.ItemsCell.Sample())).IsEquivalentTo(expected: [2, 3, 1, 5], ordering: CollectionOrdering.Matching);
    }

    // The items are built for each kind of reader: a sample, a listener, and a cell that reads them.
    // Each one agrees with the keys of the view.
    [Test]
    public async Task EachReaderOfTheItemsGetsTheRowsOfTheView()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> sortedCollection =
            Create(editsStream: editsStreamSink, count: 5).SortBy(static (_, state) => state.Score);

        using MappedItems<Row> rows = sortedCollection.Map(static key => new Row(key));
        List<int> listened = [];

        Cell<string> joinedCell =
            rows.ItemsCell.Map(static items =>
                string.Join(separator: ",", values: items.Select(static row => row.Key)));

        List<string> joined = [];

        editsStreamSink.Send(TestUtil.Score(key: 5, score: 5));
        List<int> sampledWithNoReader = KeysOf(rows.ItemsCell.Sample());

        using IListener itemsListener = rows.ItemsCell.Listen(items => listened = KeysOf(items));
        using IListener joinedListener = joinedCell.Listen(joined.Add);
        editsStreamSink.Send(TestUtil.Score(key: 1, score: 25));
        editsStreamSink.Send(TestUtil.Rename(key: 2, name: "two"));

        await Assert.That(sampledWithNoReader).IsEquivalentTo(expected: [5, 1, 2, 3, 4], ordering: CollectionOrdering.Matching);
        await Assert.That(listened).IsEquivalentTo(expected: [5, 2, 1, 3, 4], ordering: CollectionOrdering.Matching);
        await Assert.That(joined).IsEquivalentTo(expected: ["5,1,2,3,4", "5,2,1,3,4"], ordering: CollectionOrdering.Matching);

        await Assert.That(KeysOf(rows.ItemsCell.Sample()))
            .IsEquivalentTo(expected: TestUtil.Keys(sortedCollection.KeysCell.Sample()), ordering: CollectionOrdering.Matching);
    }

    // A model of the rows: each change, applied to a copy of the rows, gives the items after each
    // transaction. The edits are random, through a filter, a sort with a new order, and a window. Some
    // transactions fail, and a read in each transaction must give the items from before it.
    [Test]
    public async Task EachChangeAppliedToACopyGivesTheItems()
    {
        List<string> failures = [];
        int resets = 0;
        int diffs = 0;

        for (int seed = 0; seed < 300 && failures.Count == 0; seed++)
        {
            (int seedResets, int seedDiffs) = RunTheModel(seed: seed, failures: failures);
            resets += seedResets;
            diffs += seedDiffs;
        }

        await Assert.That(failures).IsEmpty();
        await Assert.That(resets).IsGreaterThan(0).Because("the edits include a reset above the limits");
        await Assert.That(diffs).IsGreaterThan(0).Because("the edits include changes by operations");
    }

    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the class, which each caller gives.
    private static (int Resets, int Diffs) RunTheModel(int seed, List<string> failures)
    {
        Random random = new(Seed: seed);

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<int> thresholdCellSink = Cell.CreateSink(0);
        CellSink<int> offsetCellSink = Cell.CreateSink(0);
        CellSink<int> limitCellSink = Cell.CreateSink(30);

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink =
            Cell.CreateSink(KeyOrder<int, ItemIdentity, ItemState>.By(static (_, state) => state.Score));

        ReactiveCollection<int, ItemIdentity, ItemState> sortedCollection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                    keySelector: TestUtil.KeyOf,
                    initialItems:
                    [
                        .. Enumerable.Range(start: 1, count: random.Next(maxValue: 120))
                            .Select(number => TestUtil.Item(number: number, name: "item", score: random.Next(100)))
                    ],
                    editsStreamSink)
                .Filter(
                    criteriaCell: thresholdCellSink,
                    predicate: static (threshold, _, state) => state.Score >= threshold)
                .SortBy(orderCellSink);

        ReactiveCollection<int, ItemIdentity, ItemState> viewCollection =
            (seed % 3) switch
            {
                0 => sortedCollection,
                1 => sortedCollection.Take(limitCellSink),
                _ => sortedCollection.Slice(offsetCell: offsetCellSink, limitCell: limitCellSink)
            };

        using MappedItems<Row> rows = viewCollection.Map(project: static key => new Row(key), retainedBeyondTheView: 8);
        List<Row> mirror = [.. rows.ItemsCell.Sample()];
        List<Action> posted = [];
        int resets = 0;
        int diffs = 0;

        using IListener mirrorListener =
            rows.ListChangesStream.ListenOn(
                post: posted.Add,
                handler: change =>
                {
                    if (change.Count != CountAfter(change: change, countBefore: mirror.Count))
                    {
                        failures.Add($"seed {seed}: the count {change.Count} does not agree with the operations");
                    }

                    change.ApplyTo(mirror);

                    if (change.IsReset)
                    {
                        resets++;
                    }
                    else
                    {
                        diffs++;
                    }
                });

        // Some transactions fail after the change of the rows. A listener that throws fails them.
        StrongBox<bool> fail = new(false);

        using IListener failureListener =
            rows.ListChangesStream.Listen(_ =>
            {
                if (fail.Value)
                {
                    throw new InvalidOperationException("fail");
                }
            });

        // A probe in each transaction that changes the rows reads the items, after the change of the
        // rows. It must read the items from before the transaction.
        IReadOnlyList<Row>? probed = null;

        using IListener probeListener =
            rows.ListChangesStream.Snapshot(cell: rows.ItemsCell, f: static (_, items) => items)
                .Listen(items => probed = items);

        int nextKey = 1_000;

        for (int step = 0; step < 40 && failures.Count == 0; step++)
        {
            // The mirror holds the items of the last commit. A read of the items keeps the items of
            // that version. Thus, only some steps read them after the transaction, and a read in the
            // next transaction then builds the items from before it.
            List<Row> before = [.. mirror];
            bool readAfter = random.Next(2) == 0;
            fail.Value = random.Next(6) == 0;

            try
            {
                RunOneTransaction();
            }
            catch (InvalidOperationException exception) when (exception.Message == "fail")
            {
            }

            if (probed is not null && !probed.SequenceEqual(before))
            {
                failures.Add($"seed {seed}, step {step}: a read in the transaction did not give the items from before");
            }

            probed = null;

            foreach (Action action in posted)
            {
                action();
            }

            posted.Clear();

            if (!readAfter)
            {
                continue;
            }

            IReadOnlyList<Row> items = rows.ItemsCell.Sample();
            List<int> viewKeys = TestUtil.Keys(viewCollection.KeysCell.Sample());

            if (!items.SequenceEqual(mirror))
            {
                failures.Add(
                    $"seed {seed}, step {step}: [{string.Join(separator: ", ", values: KeysOf(mirror))}] "
                    + $"for [{string.Join(separator: ", ", values: KeysOf(items))}]");
            }

            if (!KeysOf(items).SequenceEqual(viewKeys))
            {
                failures.Add($"seed {seed}, step {step}: the items are not the keys of the view");
            }
        }

        return (resets, diffs);

        // A sink takes one send in each transaction. Thus, the edits of one transaction go into one edit,
        // and each cell gets its last value.
        void RunOneTransaction() =>
            Transaction.RunVoid(() =>
            {
                CollectionEdit<int, ItemIdentity, ItemState> combined = CollectionEdit<int, ItemIdentity, ItemState>.Empty;
                HashSet<int> touched = [];
                int? threshold = null;
                int? offset = null;
                int? limit = null;
                KeyOrder<int, ItemIdentity, ItemState>? order = null;

                for (int edit = random.Next(minValue: 1, maxValue: 4); edit > 0; edit--)
                {
                    List<int> storeKeys = [.. TestUtil.Keys(sortedCollection.KeysCell.Sample()).Where(key => !touched.Contains(key))];

                    switch (random.Next(10))
                    {
                        case 0:
                        case 1:
                        {
                            int count = random.Next(minValue: 1, maxValue: random.Next(4) == 0 ? 80 : 4);

                            combined = combined.CombineWith(
                                TestUtil.Add(
                                [
                                    .. Enumerable.Range(start: nextKey, count: count)
                                        .Select(number => TestUtil.Item(number: number, name: "new", score: random.Next(100)))
                                ]));

                            touched.UnionWith(Enumerable.Range(start: nextKey, count: count));
                            nextKey += count;

                            break;
                        }
                        case 2:
                        {
                            int[] removed = [.. storeKeys.Where(_ => random.Next(8) == 0)];
                            combined = combined.CombineWith(TestUtil.Remove(removed));
                            touched.UnionWith(removed);

                            break;
                        }
                        case 3:
                        case 4:
                        case 5:
                            if (storeKeys.Count > 0)
                            {
                                int key = storeKeys[random.Next(storeKeys.Count)];
                                combined = combined.CombineWith(TestUtil.Score(key: key, score: random.Next(100)));
                                touched.Add(key);
                            }

                            break;
                        case 6:
                            threshold = random.Next(40);
                            break;
                        case 7:
                            order = random.Next(2) == 0
                                ? KeyOrder<int, ItemIdentity, ItemState>.ByDescending(static (_, state) => state.Score)
                                : KeyOrder<int, ItemIdentity, ItemState>.By(static (_, state) => state.Score);

                            break;
                        case 8:
                        {
                            int scroll = random.Next(minValue: -3, maxValue: 4) * (random.Next(4) == 0 ? 20 : 1);
                            offset = Math.Max(val1: 0, val2: offsetCellSink.Sample() + scroll);

                            break;
                        }
                        default:
                            limit = random.Next(minValue: 0, maxValue: 90);
                            break;
                    }
                }

                editsStreamSink.Send(combined);

                if (threshold is { } newThreshold)
                {
                    thresholdCellSink.Send(newThreshold);
                }

                if (order is not null)
                {
                    orderCellSink.Send(order);
                }

                if (offset is { } newOffset)
                {
                    offsetCellSink.Send(newOffset);
                }

                if (limit is { } newLimit)
                {
                    limitCellSink.Send(newLimit);
                }
            });
    }

    private static int CountAfter(ListChange<Row> change, int countBefore)
    {
        if (change.IsReset)
        {
            return change.ResetItems.Count;
        }

        return countBefore
            + change.Operations.Sum(static operation =>
                operation.Kind switch
                {
                    ListOperationKind.Insert => 1,
                    ListOperationKind.Remove => -1,
                    _ => 0
                });
    }

    /// <summary>The object of one row. The tests compare rows by reference.</summary>
    /// <param name="key">The key of the row.</param>
    private sealed class Row(in int key)
    {
        public int Key { get; } = key;
    }
}
