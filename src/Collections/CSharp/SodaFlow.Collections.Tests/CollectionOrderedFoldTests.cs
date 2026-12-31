using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     The ordered fold over a collection. Most tests fold the names of the items
///     into one text in the order of the view. That combine is associative and not
///     commutative, thus a value in the wrong order fails the test.
/// </summary>
public sealed class CollectionOrderedFoldTests
{
    [Test]
    public async Task AnOrderedFoldOfNoItemsGivesTheEmptyValue()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStreamSink);

        // The empty value here is not an identity of the combine. The fold combines only the values
        // of items, thus the empty value is never a part of a value of items.
        Cell<string> namesCell =
            collection.OrderedFold(
                select: static (_, state) => state.Name,
                empty: "-",
                combine: static (a, b) => a + b);

        Cell<string> codesCell =
            collection.OrderedFoldByIdentity(
                select: static identity => identity.Code,
                empty: "-",
                combine: static (a, b) => a + b);

        await Assert.That(namesCell.Sample()).IsEqualTo("-");
        await Assert.That(codesCell.Sample()).IsEqualTo("-");

        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 1, name: "a", score: 1)));

        await Assert.That(namesCell.Sample()).IsEqualTo("a");
        await Assert.That(codesCell.Sample()).IsEqualTo("C1");

        editsStreamSink.Send(TestUtil.Remove(1));

        await Assert.That(namesCell.Sample()).IsEqualTo("-");
        await Assert.That(codesCell.Sample()).IsEqualTo("-");
    }

    [Test]
    public async Task AnOrderedFoldGivesAMaximum()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    TestUtil.Item(number: 1, name: "a", score: 10),
                    TestUtil.Item(number: 2, name: "b", score: 30),
                    TestUtil.Item(number: 3, name: "c", score: 20)
                ]);

        Cell<int?> bestCell =
            collection.OrderedFold<int, ItemIdentity, ItemState, int?>(
                select: static (_, state) => state.Score,
                empty: null,
                combine: static (a, b) => Math.Max(val1: a ?? int.MinValue, val2: b ?? int.MinValue));

        List<int?> values = [bestCell.Sample()];

        // A maximum cannot remove a value. Thus, the fold must find the next maximum when the
        // largest value becomes less, and when its item goes.
        editsStreamSink.Send(TestUtil.Score(key: 2, score: 5));
        values.Add(bestCell.Sample());

        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 4, name: "d", score: 40)));
        values.Add(bestCell.Sample());

        editsStreamSink.Send(TestUtil.Remove(4));
        values.Add(bestCell.Sample());

        editsStreamSink.Send(TestUtil.Remove(1, 2, 3));
        values.Add(bestCell.Sample());

        int?[] expected = [30, 20, 40, 20, null];

        await Assert.That(values).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnOrderedFoldFollowsTheOrderOfASortThroughEachKindOfOperation()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    TestUtil.Item(number: 1, name: "a", score: 10),
                    TestUtil.Item(number: 2, name: "b", score: 20),
                    TestUtil.Item(number: 3, name: "c", score: 30)
                ]);

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(static (_, state) => state.Score);
        Cell<string> namesCell = Names(sorted);

        await Assert.That(namesCell.Sample()).IsEqualTo("abc");

        // An insert between two items.
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 4, name: "d", score: 25)));
        await Assert.That(namesCell.Sample()).IsEqualTo("abdc");

        // A move: a new score puts the first item last.
        editsStreamSink.Send(TestUtil.Score(key: 1, score: 40));
        await Assert.That(namesCell.Sample()).IsEqualTo("bdca");

        // An update that does not move its item.
        editsStreamSink.Send(TestUtil.Rename(key: 4, name: "D"));
        await Assert.That(namesCell.Sample()).IsEqualTo("bDca");

        // A removal.
        editsStreamSink.Send(TestUtil.Remove(3));
        await Assert.That(namesCell.Sample()).IsEqualTo("bDa");

        // A move and a rename of the item that moves, in one edit.
        editsStreamSink.Send(
            CollectionEdit<int, ItemIdentity, ItemState>.Update(
                key: 1,
                transform: static _ => new ItemState(Name: "A", Score: 0)));

        await Assert.That(namesCell.Sample()).IsEqualTo("AbD");
        await Assert.That(namesCell.Sample()).IsEqualTo(NamesOf(sorted));
    }

    [Test]
    public async Task AnOrderedFoldFollowsANewSortOrderAndNewFilterCriteria()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    TestUtil.Item(number: 1, name: "a", score: 10),
                    TestUtil.Item(number: 2, name: "b", score: 30),
                    TestUtil.Item(number: 3, name: "c", score: 20),
                    TestUtil.Item(number: 4, name: "d", score: 40)
                ]);

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink =
            Cell.CreateSink(KeyOrder<int, ItemIdentity, ItemState>.By(static (_, state) => state.Score));

        CellSink<int> leastCellSink = Cell.CreateSink(0);

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(orderCellSink);

        ReactiveCollection<int, ItemIdentity, ItemState> filtered =
            sorted.Filter(criteriaCell: leastCellSink, predicate: static (least, _, state) => state.Score >= least);

        Cell<string> sortedCell = Names(sorted);
        Cell<string> filteredCell = Names(filtered);
        Cell<string> codesCell = Codes(filtered);

        await Assert.That(sortedCell.Sample()).IsEqualTo("acbd");

        // A new order is a reset of the sort, and of each stage below it.
        orderCellSink.Send(KeyOrder<int, ItemIdentity, ItemState>.ByDescending(static (_, state) => state.Score));
        await Assert.That(sortedCell.Sample()).IsEqualTo("dbca");
        await Assert.That(filteredCell.Sample()).IsEqualTo("dbca");
        await Assert.That(codesCell.Sample()).IsEqualTo("C4C2C3C1");

        orderCellSink.Send(KeyOrder<int, ItemIdentity, ItemState>.By(static (_, state) => state.Name));
        await Assert.That(sortedCell.Sample()).IsEqualTo("abcd");

        // New criteria of the filter.
        leastCellSink.Send(25);
        await Assert.That(filteredCell.Sample()).IsEqualTo("bd");
        await Assert.That(codesCell.Sample()).IsEqualTo("C2C4");

        leastCellSink.Send(15);
        await Assert.That(filteredCell.Sample()).IsEqualTo("bcd");
        await Assert.That(codesCell.Sample()).IsEqualTo("C2C3C4");

        // A new order and new criteria in one transaction.
        Transaction.RunVoid(() =>
        {
            orderCellSink.Send(KeyOrder<int, ItemIdentity, ItemState>.ByDescending(static (_, state) => state.Name));
            leastCellSink.Send(0);
        });

        await Assert.That(filteredCell.Sample()).IsEqualTo("dcba");
        await Assert.That(codesCell.Sample()).IsEqualTo("C4C3C2C1");
    }

    [Test]
    public async Task AnOrderedFoldFollowsAWindow()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    TestUtil.Item(number: 1, name: "a", score: 10),
                    TestUtil.Item(number: 2, name: "b", score: 20),
                    TestUtil.Item(number: 3, name: "c", score: 30),
                    TestUtil.Item(number: 4, name: "d", score: 40),
                    TestUtil.Item(number: 5, name: "e", score: 50)
                ]);

        CellSink<int> limitCellSink = Cell.CreateSink(3);
        CellSink<int> offsetCellSink = Cell.CreateSink(1);

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(static (_, state) => state.Score);
        ReactiveCollection<int, ItemIdentity, ItemState> top = sorted.Take(limitCellSink);

        ReactiveCollection<int, ItemIdentity, ItemState> page =
            sorted.Slice(offsetCell: offsetCellSink, limitCell: limitCellSink);

        Cell<string> topCell = Names(top);
        Cell<string> pageCell = Names(page);
        Cell<string> pageCodesCell = Codes(page);

        await Assert.That(topCell.Sample()).IsEqualTo("abc");
        await Assert.That(pageCell.Sample()).IsEqualTo("bcd");

        // An add at the front pushes the last item out of each window.
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 6, name: "f", score: 0)));
        await Assert.That(topCell.Sample()).IsEqualTo("fab");
        await Assert.That(pageCell.Sample()).IsEqualTo("abc");
        await Assert.That(pageCodesCell.Sample()).IsEqualTo("C1C2C3");

        // An edit moves an item out of the windows.
        editsStreamSink.Send(TestUtil.Score(key: 1, score: 60));
        await Assert.That(topCell.Sample()).IsEqualTo("fbc");
        await Assert.That(pageCell.Sample()).IsEqualTo("bcd");
        await Assert.That(pageCodesCell.Sample()).IsEqualTo("C2C3C4");

        // New limits are a reset of each window.
        limitCellSink.Send(2);
        await Assert.That(topCell.Sample()).IsEqualTo("fb");
        await Assert.That(pageCell.Sample()).IsEqualTo("bc");

        offsetCellSink.Send(3);
        await Assert.That(pageCell.Sample()).IsEqualTo("de");
        await Assert.That(pageCodesCell.Sample()).IsEqualTo("C4C5");
        await Assert.That(pageCell.Sample()).IsEqualTo(NamesOf(page));
    }

    [Test]
    public async Task AnOrderedFoldByIdentitySendsNothingAtAnEditThatMovesNothing()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    TestUtil.Item(number: 1, name: "a", score: 10),
                    TestUtil.Item(number: 2, name: "b", score: 20),
                    TestUtil.Item(number: 3, name: "c", score: 30)
                ]);

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(static (_, state) => state.Score);
        int selects = 0;

        Cell<string> codesCell =
            sorted.OrderedFoldByIdentity(
                select: identity =>
                {
                    selects++;
                    return identity.Code;
                },
                empty: string.Empty,
                combine: static (a, b) => a + b);

        List<string> seen = [];
        IListener listener = codesCell.Updates().Listen(seen.Add);

        await Assert.That(codesCell.Sample()).IsEqualTo("C1C2C3");
        await Assert.That(selects).IsEqualTo(3);

        // A rename, and a new score that keeps the order. Neither moves a key.
        editsStreamSink.Send(TestUtil.Rename(key: 2, name: "B"));
        editsStreamSink.Send(TestUtil.Score(key: 2, score: 25));

        await Assert.That(seen).IsEmpty();

        // A new score that moves a key. The move takes its value along, thus select does not run.
        editsStreamSink.Send(TestUtil.Score(key: 1, score: 50));

        await Assert.That(seen).IsEquivalentTo(expected: ["C2C3C1"], ordering: CollectionOrdering.Matching);
        await Assert.That(selects).IsEqualTo(3);

        listener.Dispose();
    }

    [Test]
    public async Task AFailedTransactionLeavesTheCommittedValue()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    TestUtil.Item(number: 1, name: "a", score: 10),
                    TestUtil.Item(number: 2, name: "b", score: 20)
                ]);

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(static (_, state) => state.Score);
        Cell<string> namesCell = Names(sorted);
        Cell<string> codesCell = Codes(sorted);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    editsStreamSink.Send(
                        TestUtil.Add(TestUtil.Item(number: 3, name: "c", score: 0))
                            .CombineWith(TestUtil.Score(key: 1, score: 30)));

                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        await Assert.That(namesCell.Sample()).IsEqualTo("ab");
        await Assert.That(codesCell.Sample()).IsEqualTo("C1C2");

        // The next edit starts from the committed tree.
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 3, name: "c", score: 15)));

        await Assert.That(namesCell.Sample()).IsEqualTo("acb");
        await Assert.That(codesCell.Sample()).IsEqualTo("C1C3C2");
    }

    // The first value comes from the committed keys and the committed store. The fold then reads a
    // change of the same transaction from the changes. Thus, the fold applies such a change one
    // time, and a removal finds its key in the first value.
    [Test]
    public async Task AnOrderedFoldBuiltBeforeAnEditInTheSameTransactionAppliesTheEditOneTime()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    TestUtil.Item(number: 1, name: "a", score: 10),
                    TestUtil.Item(number: 2, name: "b", score: 20)
                ]);

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(static (_, state) => state.Score);

        (Cell<string> namesCell, Cell<string> codesCell) =
            Transaction.Run(() =>
            {
                (Cell<string>, Cell<string>) cells = (Names(sorted), Codes(sorted));

                editsStreamSink.Send(
                    TestUtil.Remove(1)
                        .CombineWith(TestUtil.Add(TestUtil.Item(number: 3, name: "c", score: 5)))
                        .CombineWith(TestUtil.Score(key: 2, score: 1)));

                return cells;
            });

        await Assert.That(namesCell.Sample()).IsEqualTo("bc");
        await Assert.That(codesCell.Sample()).IsEqualTo("C2C3");
    }

    [Test]
    public async Task AChangeOfManyKeysGivesTheSameValueAsTheItems()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, initial: [TestUtil.Item(number: 1, name: "a", score: 10)]);

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(static (_, state) => state.Score);
        Cell<string> namesCell = Names(sorted);

        // More operations than a path for each is worth. The fold builds its tree again.
        editsStreamSink.Send(
            TestUtil.Add(
            [
                .. Enumerable.Range(start: 2, count: 60)
                    .Select(static n => TestUtil.Item(number: n, name: $"{n},", score: 100 - n))
            ]));

        await Assert.That(namesCell.Sample()).IsEqualTo(NamesOf(sorted));

        editsStreamSink.Send(TestUtil.Remove([.. Enumerable.Range(start: 2, count: 50)]));

        await Assert.That(namesCell.Sample()).IsEqualTo(NamesOf(sorted));
    }

    /// <summary>
    ///     Each fold of each view against a fold of its keys and its snapshot, after
    ///     each step of random edits, new orders, new criteria, and new windows. Each
    ///     seed gives a different sequence, and the same sequence at each run.
    /// </summary>
    [Test]
    public async Task EachOrderedFoldMatchesAFoldOfItsKeysAfterRandomEdits()
    {
        int checks = 0;

        for (int seed = 1; seed <= 300; seed++)
        {
            checks += await CheckOneSeed(seed);
        }

        await Assert.That(checks).IsGreaterThan(100_000);
    }

    private static async Task<int> CheckOneSeed(int seed)
    {
        Random random = new(seed);

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        // The first items. Some seeds start with many items, thus an edit of one key goes on a path
        // of the tree and not to a new build.
        int count = random.Next(2) == 0 ? random.Next(5) : 20 + random.Next(60);
        HashSet<int> present = [];
        List<Item<ItemIdentity, ItemState>> initial = [];

        for (int index = 0; index < count; index++)
        {
            int key = random.Next(minValue: 1, maxValue: 120);

            if (present.Add(key))
            {
                initial.Add(TestUtil.Item(number: key, name: Letter(random), score: random.Next(50)));
            }
        }

        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStream: editsStreamSink, initial: [.. initial]);

        KeyOrder<int, ItemIdentity, ItemState>[] orders =
        [
            KeyOrder<int, ItemIdentity, ItemState>.By(static (_, state) => state.Score),
            KeyOrder<int, ItemIdentity, ItemState>.ByDescending(static (_, state) => state.Score),
            KeyOrder<int, ItemIdentity, ItemState>.By(static (_, state) => state.Name),
            KeyOrder<int, ItemIdentity, ItemState>.ByKey()
        ];

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink = Cell.CreateSink(orders[0]);
        CellSink<int> leastCellSink = Cell.CreateSink(10);
        CellSink<int> offsetCellSink = Cell.CreateSink(2);
        CellSink<int> limitCellSink = Cell.CreateSink(8);

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(orderCellSink);

        ReactiveCollection<int, ItemIdentity, ItemState>[] views =
        [
            collection,
            sorted,
            collection.SortBy(static (_, state) => state.Score),
            sorted.Filter(criteriaCell: leastCellSink, predicate: static (least, _, state) => state.Score >= least),
            sorted.Take(limitCellSink),
            sorted.Slice(offsetCell: offsetCellSink, limitCell: limitCellSink),
            collection.SortBy(static (_, state) => state.Score).Slice(offset: 3, limit: 10),
            collection.Filter(static (_, state) => state.Score % 3 != 0).SortBy(orderCellSink).Take(12)
        ];

        List<(ReactiveCollection<int, ItemIdentity, ItemState> View, Cell<string> Names, Cell<string> Codes)> folds =
            [.. views.Select(static view => (view, Names(view), Codes(view)))];

        int checks = 0;

        for (int step = 0; step < 60; step++)
        {
            // A fold built later starts from the keys and the store at that time.
            if (step == 20)
            {
                folds.AddRange(views.Select(static view => (view, Names(view), Codes(view))));
            }

            Transaction.RunVoid(() =>
            {
                if (Edit(random: random, present: present, step: step) is { } edit)
                {
                    editsStreamSink.Send(edit);
                }

                if (random.Next(8) == 0)
                {
                    orderCellSink.Send(orders[random.Next(orders.Length)]);
                }

                if (random.Next(8) == 0)
                {
                    leastCellSink.Send(random.Next(40));
                }

                if (random.Next(8) == 0)
                {
                    offsetCellSink.Send(random.Next(6));
                }

                if (random.Next(8) == 0)
                {
                    limitCellSink.Send(random.Next(15));
                }
            });

            foreach ((ReactiveCollection<int, ItemIdentity, ItemState> view, Cell<string> names, Cell<string> codes)
                     in folds)
            {
                (List<int> keys, CollectionSnapshot<int, ItemIdentity, ItemState> snapshot) =
                    Transaction.Run(() => (view.KeysCell.Sample().ToList(), view.SnapshotCell.Sample()));

                string expectedNames = string.Concat(keys.Select(key => NameOf(snapshot: snapshot, key: key)));

                string expectedCodes = string.Concat(keys.Select(key => snapshot.Identities[key].Code));

                string because = $"seed {seed}, step {step}";

                await Assert.That(names.Sample()).IsEqualTo(expectedNames).Because(because);
                await Assert.That(codes.Sample()).IsEqualTo(expectedCodes).Because(because);

                checks += 2;
            }
        }

        return checks;
    }

    /// <summary>
    ///     One random edit: adds, removals, new scores, new names, and
    ///     replacements of an identity. Some edits name many keys.
    /// </summary>
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the class, which each caller gives.
    private static CollectionEdit<int, ItemIdentity, ItemState>? Edit(Random random, HashSet<int> present, int step)
    {
        List<CollectionEdit<int, ItemIdentity, ItemState>> parts = [];
        int keys = random.Next(5) == 0 ? 30 : 3;

        foreach (int key in Enumerable.Range(start: 1, count: 120).Where(_ => random.Next(120) < keys))
        {
            if (!present.Contains(key))
            {
                parts.Add(TestUtil.Add(TestUtil.Item(number: key, name: Letter(random), score: random.Next(50))));
                present.Add(key);

                continue;
            }

            switch (random.Next(5))
            {
                case 0:
                    parts.Add(TestUtil.Remove(key));
                    present.Remove(key);

                    break;

                case 1:
                    parts.Add(TestUtil.Rename(key: key, name: Letter(random)));

                    break;

                case 2:
                    parts.Add(
                        TestUtil.Remove(key)
                            .CombineWith(
                                TestUtil.Add(
                                    new Item<ItemIdentity, ItemState>(
                                        identity: new ItemIdentity(Number: key, Code: $"R{step}"),
                                        state: new ItemState(Name: Letter(random), Score: random.Next(50))))));

                    break;

                default:
                    parts.Add(TestUtil.Score(key: key, score: random.Next(50)));

                    break;
            }
        }

        return parts.Count == 0 ? null : parts.Aggregate(static (left, right) => left.CombineWith(right));
    }

    private static string Letter(Random random) => ((char)('a' + random.Next(26))).ToString();

    private static ReactiveCollection<int, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream,
        params Item<ItemIdentity, ItemState>[] initial) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems: initial,
            editsStream);

    /// <summary>The names of the items of a view, in its order.</summary>
    private static Cell<string> Names(ReactiveCollection<int, ItemIdentity, ItemState> view) =>
        view.OrderedFold(select: static (_, state) => state.Name, empty: string.Empty, combine: static (a, b) => a + b);

    /// <summary>The codes of the identities of a view, in its order.</summary>
    private static Cell<string> Codes(ReactiveCollection<int, ItemIdentity, ItemState> view) =>
        view.OrderedFoldByIdentity(
            select: static identity => identity.Code,
            empty: string.Empty,
            combine: static (a, b) => a + b);

    /// <summary>The names from the keys and the snapshot of a view, with no fold.</summary>
    private static string NamesOf(ReactiveCollection<int, ItemIdentity, ItemState> view) =>
        Transaction.Run(() =>
        {
            CollectionSnapshot<int, ItemIdentity, ItemState> snapshot = view.SnapshotCell.Sample();

            return string.Concat(view.KeysCell.Sample().Select(key => NameOf(snapshot: snapshot, key: key)));
        });

    private static string NameOf(CollectionSnapshot<int, ItemIdentity, ItemState> snapshot, int key) =>
        snapshot.States.TryGetState(key: key, state: out ItemState? state) ? state.Name : "?";
}
