using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     Covers the last level of a sort with no key comparer. Two keys with equal
///     sort values stay in the sequence of their arrival, and the sort compares no
///     two keys. Thus, the type of the keys needs no order.
/// </summary>
public sealed class ArrivalTieBreakTests
{
    // A key type with no order. Its default comparer throws when it first compares two keys.
    private sealed record NoOrder(int Value);

    private static ReactiveCollection<NoOrder, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<NoOrder, ItemIdentity, ItemState>> editsStream,
        IEnumerable<Item<ItemIdentity, ItemState>> items) =>
        ReactiveCollection<NoOrder, ItemIdentity, ItemState>.Create(
            keySelector: static identity => new NoOrder(identity.Number),
            initialItems: items,
            editsStream);

    private static List<int> Numbers(ReactiveCollection<NoOrder, ItemIdentity, ItemState> view) =>
        [.. view.KeysCell.Sample().Select(static key => key.Value)];

    private static CollectionEdit<NoOrder, ItemIdentity, ItemState> Score(int number, int score) =>
        CollectionEdit<NoOrder, ItemIdentity, ItemState>.Update(
            key: new NoOrder(number),
            transform: state => state with { Score = score });

    // The sequence of the items is 3, 1, 2, 4, which is not the order of their numbers.
    private static Item<ItemIdentity, ItemState>[] Tied() =>
    [
        TestUtil.Item(number: 3, name: "c", score: 10),
        TestUtil.Item(number: 1, name: "a", score: 10),
        TestUtil.Item(number: 2, name: "b", score: 5),
        TestUtil.Item(number: 4, name: "d", score: 10)
    ];

    [Test]
    public async Task ASortOfKeysWithNoOrderBuildsWithATieAndKeepsTheArrival()
    {
        ReactiveCollection<NoOrder, ItemIdentity, ItemState> collection =
            Create(editsStream: Stream.Never<CollectionEdit<NoOrder, ItemIdentity, ItemState>>(), items: Tied());

        await Assert.That(Numbers(collection.SortBy(static (_, state) => state.Score)))
            .IsEquivalentTo(expected: [2, 3, 1, 4], ordering: CollectionOrdering.Matching);

        await Assert.That(Numbers(collection.SortByIdentity(static identity => identity.Code.Length)))
            .IsEquivalentTo(expected: [3, 1, 2, 4], ordering: CollectionOrdering.Matching);
    }

    // The direction applies to the sort values only. Two keys with equal sort values keep the
    // sequence of their arrival in each direction, as a stable sort keeps them.
    [Test]
    public async Task ADescendingSortKeepsTheArrivalOfTiedKeys()
    {
        ReactiveCollection<NoOrder, ItemIdentity, ItemState> collection =
            Create(editsStream: Stream.Never<CollectionEdit<NoOrder, ItemIdentity, ItemState>>(), items: Tied());

        await Assert.That(Numbers(collection.SortByDescending(static (_, state) => state.Score)))
            .IsEquivalentTo(expected: [3, 1, 4, 2], ordering: CollectionOrdering.Matching);
    }

    // The default comparer of the keys threw at this update, in the transaction of the send, and
    // the store kept the score from before.
    [Test]
    public async Task AnUpdateThatMakesATieMovesTheKeyByItsArrival()
    {
        StreamSink<CollectionEdit<NoOrder, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<NoOrder, ItemIdentity, ItemState>>();

        ReactiveCollection<NoOrder, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                items:
                [
                    TestUtil.Item(number: 3, name: "c", score: 30),
                    TestUtil.Item(number: 1, name: "a", score: 10),
                    TestUtil.Item(number: 2, name: "b", score: 20)
                ]);

        ReactiveCollection<NoOrder, ItemIdentity, ItemState> view = collection.SortBy(static (_, state) => state.Score);
        using IListener listener = view.KeysCell.Listen(static _ => { });

        editsStreamSink.Send(Score(number: 3, score: 10));
        List<int> afterOneTie = Numbers(view);
        editsStreamSink.Send(Score(number: 2, score: 10));

        await Assert.That(afterOneTie).IsEquivalentTo(expected: [3, 1, 2], ordering: CollectionOrdering.Matching);
        await Assert.That(Numbers(view)).IsEquivalentTo(expected: [3, 1, 2], ordering: CollectionOrdering.Matching);
    }

    // A key that an edit removes and then adds is a new arrival. It goes after the keys with the
    // same sort value, in two transactions and in one.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AKeyThatLeavesAndComesBackIsANewArrival(bool inOneTransaction)
    {
        StreamSink<CollectionEdit<NoOrder, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<NoOrder, ItemIdentity, ItemState>>();

        ReactiveCollection<NoOrder, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, items: Tied());

        ReactiveCollection<NoOrder, ItemIdentity, ItemState> view = collection.SortBy(static (_, state) => state.Score);
        using IListener listener = view.KeysCell.Listen(static _ => { });

        CollectionEdit<NoOrder, ItemIdentity, ItemState> remove =
            CollectionEdit<NoOrder, ItemIdentity, ItemState>.Remove(new NoOrder(3));

        CollectionEdit<NoOrder, ItemIdentity, ItemState> add =
            CollectionEdit<NoOrder, ItemIdentity, ItemState>.Add(TestUtil.Item(number: 3, name: "c", score: 10));

        if (inOneTransaction)
        {
            editsStreamSink.Send(remove.CombineWith(add));
        }
        else
        {
            editsStreamSink.Send(remove);
            editsStreamSink.Send(add);
        }

        await Assert.That(Numbers(view)).IsEquivalentTo(expected: [2, 1, 4, 3], ordering: CollectionOrdering.Matching);
    }

    // A change of the direction of the order reads the list from its end. The keys with equal sort
    // values keep the sequence of their arrival, which a list in the opposite direction does not.
    [Test]
    public async Task AChangeOfDirectionKeepsTheArrivalOfTiedKeys()
    {
        ReactiveCollection<NoOrder, ItemIdentity, ItemState> collection =
            Create(editsStream: Stream.Never<CollectionEdit<NoOrder, ItemIdentity, ItemState>>(), items: Tied());

        Func<ItemIdentity, ItemState, int> byScore = static (_, state) => state.Score;

        CellSink<KeyOrder<NoOrder, ItemIdentity, ItemState>> orderCellSink =
            Cell.CreateSink(KeyOrder<NoOrder, ItemIdentity, ItemState>.By(byScore));

        ReactiveCollection<NoOrder, ItemIdentity, ItemState> view = collection.SortBy(orderCellSink);
        using IListener listener = view.KeysCell.Listen(static _ => { });

        orderCellSink.Send(KeyOrder<NoOrder, ItemIdentity, ItemState>.ByDescending(byScore));
        List<int> descending = Numbers(view);
        orderCellSink.Send(KeyOrder<NoOrder, ItemIdentity, ItemState>.By(byScore));

        await Assert.That(descending).IsEquivalentTo(expected: [3, 1, 4, 2], ordering: CollectionOrdering.Matching);
        await Assert.That(Numbers(view)).IsEquivalentTo(expected: [2, 3, 1, 4], ordering: CollectionOrdering.Matching);
    }

    // A second level decides between the keys that the first level ranks equal. The arrival decides
    // between the keys that each level ranks equal.
    [Test]
    public async Task TheArrivalIsTheLastLevelAfterEachOtherLevel()
    {
        ReactiveCollection<NoOrder, ItemIdentity, ItemState> collection =
            Create(
                editsStream: Stream.Never<CollectionEdit<NoOrder, ItemIdentity, ItemState>>(),
                items:
                [
                    TestUtil.Item(number: 3, name: "x", score: 1),
                    TestUtil.Item(number: 1, name: "x", score: 1),
                    TestUtil.Item(number: 4, name: "a", score: 1),
                    TestUtil.Item(number: 2, name: "x", score: 1)
                ]);

        KeyOrder<NoOrder, ItemIdentity, ItemState> order =
            KeyOrder<NoOrder, ItemIdentity, ItemState>
                .ByDescending(static (_, state) => state.Score)
                .ThenBy(static (_, state) => state.Name);

        await Assert.That(Numbers(collection.SortBy(order)))
            .IsEquivalentTo(expected: [4, 3, 1, 2], ordering: CollectionOrdering.Matching);
    }

    // The overloads with a comparer for the sort value and none for the keys.
    [Test]
    public async Task ASortWithASortComparerAndNoKeyComparerKeepsTheArrival()
    {
        ReactiveCollection<NoOrder, ItemIdentity, ItemState> collection =
            Create(editsStream: Stream.Never<CollectionEdit<NoOrder, ItemIdentity, ItemState>>(), items: Tied());

        IComparer<int> reversed = Comparer<int>.Create(static (x, y) => y.CompareTo(x));

        List<int> byState =
            Numbers(collection.SortBy(selector: static (_, state) => state.Score, sortComparer: reversed, isDescending: false));

        List<int> byIdentity =
            Numbers(
                collection.SortByIdentity(
                    selector: static identity => identity.Number % 2,
                    sortComparer: reversed,
                    isDescending: true));

        List<int> byOrder =
            Numbers(
                collection.SortBy(
                    KeyOrder<NoOrder, ItemIdentity, ItemState>.By(
                        selector: static (_, state) => state.Score,
                        sortComparer: reversed,
                        isDescending: false)));

        List<int> byIdentityOrder =
            Numbers(
                collection.SortBy(
                    KeyOrder<NoOrder, ItemIdentity, ItemState>.ByIdentity(
                        selector: static identity => identity.Number % 2,
                        sortComparer: reversed,
                        isDescending: true)));

        await Assert.That(byState).IsEquivalentTo(expected: [3, 1, 4, 2], ordering: CollectionOrdering.Matching);
        await Assert.That(byIdentity).IsEquivalentTo(expected: [2, 4, 3, 1], ordering: CollectionOrdering.Matching);
        await Assert.That(byOrder).IsEquivalentTo(expected: [3, 1, 4, 2], ordering: CollectionOrdering.Matching);

        await Assert.That(byIdentityOrder)
            .IsEquivalentTo(expected: [2, 4, 3, 1], ordering: CollectionOrdering.Matching);
    }

    // A new build of a sort takes the arrival numbers from the set of the stage above when that set
    // holds them. It takes them from the snapshot when that set does not. Each order here ranks all
    // the keys equal. Thus, the result is the keys of the stage above in the sequence of their
    // arrival. That is true at the first build and at a build for a new order. A set with a key
    // comparer holds no arrival number, and a slice gives no entries.
    [Test]
    [Arguments("the collection")]
    [Arguments("a sort that reads the arrival")]
    [Arguments("a sort read from its end")]
    [Arguments("a sort with a key comparer")]
    [Arguments("a filter")]
    [Arguments("a filter of a sort")]
    [Arguments("a slice of a sort")]
    public async Task ASortOverEachStageReadsTheArrivalOfEachKey(string above)
    {
        ReactiveCollection<NoOrder, ItemIdentity, ItemState> collection =
            Create(editsStream: Stream.Never<CollectionEdit<NoOrder, ItemIdentity, ItemState>>(), items: Tied());

        Func<ItemIdentity, ItemState, int> byScore = static (_, state) => state.Score;

        CellSink<KeyOrder<NoOrder, ItemIdentity, ItemState>> orderAboveCellSink =
            Cell.CreateSink(KeyOrder<NoOrder, ItemIdentity, ItemState>.By(byScore));

        ReactiveCollection<NoOrder, ItemIdentity, ItemState> sorted = collection.SortBy(orderAboveCellSink);

        ReactiveCollection<NoOrder, ItemIdentity, ItemState> stage =
            above switch
            {
                "the collection" => collection,
                "a sort that reads the arrival" or "a sort read from its end" => sorted,
                "a sort with a key comparer" =>
                    collection.SortBy(
                        selector: byScore,
                        sortComparer: Comparer<int>.Default,
                        keyComparer: Comparer<NoOrder>.Create(static (x, y) => y.Value.CompareTo(x.Value)),
                        isDescending: false),
                "a filter" => collection.Filter(static (_, state) => state.Score == 10),
                "a filter of a sort" => sorted.Filter(static (_, state) => state.Score == 10),
                "a slice of a sort" => sorted.Take(3),
                _ => throw new ArgumentOutOfRangeException(paramName: nameof(above), message: above)
            };

        CellSink<KeyOrder<NoOrder, ItemIdentity, ItemState>> orderCellSink =
            Cell.CreateSink(KeyOrder<NoOrder, ItemIdentity, ItemState>.ByIdentity(static _ => 0));

        ReactiveCollection<NoOrder, ItemIdentity, ItemState> view = stage.SortBy(orderCellSink);
        using IListener listener = view.KeysCell.Listen(static _ => { });
        List<int> atTheFirstBuild = Numbers(view);

        if (above == "a sort read from its end")
        {
            orderAboveCellSink.Send(KeyOrder<NoOrder, ItemIdentity, ItemState>.ByDescending(byScore));
        }

        orderCellSink.Send(KeyOrder<NoOrder, ItemIdentity, ItemState>.ByIdentity(static _ => 1));

        int[] expected =
            above switch
            {
                "a filter" or "a filter of a sort" => [3, 1, 4],
                "a slice of a sort" => [3, 1, 2],
                _ => [3, 1, 2, 4]
            };

        await Assert.That(atTheFirstBuild).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
        await Assert.That(Numbers(view)).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    // A new build in the transaction of an edit reads the arrival numbers of that transaction. The
    // key that the edit removes and adds is the last arrival, in the entries of the stage above.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ANewBuildWithARemovalAndAnAddReadsTheNewArrival(bool overASort)
    {
        StreamSink<CollectionEdit<NoOrder, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<NoOrder, ItemIdentity, ItemState>>();

        ReactiveCollection<NoOrder, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, items: Tied());

        ReactiveCollection<NoOrder, ItemIdentity, ItemState> stage =
            overASort ? collection.SortBy(static (_, state) => state.Score) : collection;

        CellSink<KeyOrder<NoOrder, ItemIdentity, ItemState>> orderCellSink =
            Cell.CreateSink(KeyOrder<NoOrder, ItemIdentity, ItemState>.ByIdentity(static _ => 0));

        ReactiveCollection<NoOrder, ItemIdentity, ItemState> view = stage.SortBy(orderCellSink);
        using IListener listener = view.KeysCell.Listen(static _ => { });

        Transaction.RunVoid(() =>
        {
            editsStreamSink.Send(
                CollectionEdit<NoOrder, ItemIdentity, ItemState>.Remove(new NoOrder(3))
                    .CombineWith(
                        CollectionEdit<NoOrder, ItemIdentity, ItemState>.Add(
                            TestUtil.Item(number: 3, name: "c", score: 10))));

            orderCellSink.Send(KeyOrder<NoOrder, ItemIdentity, ItemState>.ByIdentity(static _ => 1));
        });

        await Assert.That(Numbers(view)).IsEquivalentTo(expected: [1, 2, 4, 3], ordering: CollectionOrdering.Matching);
    }

    // A key comparer from the caller is the last level, as before. The comparer then gives the
    // order of the keys, and the arrival decides nothing.
    [Test]
    public async Task AKeyComparerFromTheCallerBreaksTheTie()
    {
        ReactiveCollection<NoOrder, ItemIdentity, ItemState> collection =
            Create(editsStream: Stream.Never<CollectionEdit<NoOrder, ItemIdentity, ItemState>>(), items: Tied());

        IComparer<NoOrder> byValue = Comparer<NoOrder>.Create(static (x, y) => x.Value.CompareTo(y.Value));

        List<int> sorted =
            Numbers(
                collection.SortBy(
                    selector: static (_, state) => state.Score,
                    sortComparer: Comparer<int>.Default,
                    keyComparer: byValue,
                    isDescending: true));

        await Assert.That(sorted).IsEquivalentTo(expected: [1, 3, 4, 2], ordering: CollectionOrdering.Matching);
    }

    // An order by key compares two keys. With no comparer and a key type with no order, the call
    // throws, and the message names the type. Before, the default comparer threw when it first
    // compared two keys, in the transaction of an edit, and its message named no type.
    [Test]
    public async Task AnOrderByKeyWithNoComparerThrowsAtTheCallForKeysWithNoOrder()
    {
        ReactiveCollection<NoOrder, ItemIdentity, ItemState> collection =
            Create(editsStream: Stream.Never<CollectionEdit<NoOrder, ItemIdentity, ItemState>>(), items: Tied());

        List<Func<object>> calls =
        [
            collection.SortByKey,
            collection.SortByKeyDescending,
            static () => KeyOrder<NoOrder, ItemIdentity, ItemState>.ByKey(),
            static () => KeyOrder<NoOrder, ItemIdentity, ItemState>.ByKeyDescending()
        ];

        List<string> messages = [];

        foreach (Func<object> call in calls)
        {
            try
            {
                _ = call();
                messages.Add("no throw");
            }
            catch (InvalidOperationException e)
            {
                // CompareInfo, because net472 has no string.Contains with a comparison.
                bool namesTheType =
                    CultureInfo.InvariantCulture.CompareInfo.IndexOf(
                        source: e.Message,
                        value: nameof(NoOrder),
                        options: CompareOptions.Ordinal)
                    >= 0;

                messages.Add(namesTheType ? "names the type" : e.Message);
            }
        }

        await Assert.That(messages)
            .IsEquivalentTo(
                expected: ["names the type", "names the type", "names the type", "names the type"],
                ordering: CollectionOrdering.Matching);

        // Keys that have an order sort by key as before.
        ReactiveCollection<int, ItemIdentity, ItemState> ordered =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: Tied(),
                Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>());

        await Assert.That(TestUtil.Keys(ordered.SortByKey().KeysCell.Sample()))
            .IsEquivalentTo(expected: [1, 2, 3, 4], ordering: CollectionOrdering.Matching);
    }
}
