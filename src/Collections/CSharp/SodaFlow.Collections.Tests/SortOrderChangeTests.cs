using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     A new order for a sort stage. Where the new order is the previous order in
///     the opposite direction, the stage can turn the list that it holds and does
///     not sort each key again.
///     No code reached that path while this class calculated its result and then
///     discarded it.
/// </summary>
public sealed class SortOrderChangeTests
{
    /// <summary>
    ///     Shared instances, because reversing is only offered for orders built
    ///     from the same ones.
    /// </summary>
    private static readonly IComparer<int> ScoreComparer = Comparer<int>.Default;

    private static readonly IComparer<int> KeyComparer = Comparer<int>.Default;

    private static KeyOrder<int, ItemIdentity, ItemState> ByName { get; } =
        KeyOrder<int, ItemIdentity, ItemState>.By(static (_, state) => state.Name);

    private static ReactiveCollection<int, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream,
        params Item<ItemIdentity, ItemState>[] initial) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems: initial,
            editsStream);

    private static List<int> KeysOf(ReactiveCollection<int, ItemIdentity, ItemState> view) =>
        TestUtil.Keys(view.KeysCell.Sample());

    private static KeyOrder<int, ItemIdentity, ItemState> ByScore(bool isDescending) =>
        KeyOrder<int, ItemIdentity, ItemState>.By(
            selector: static (_, state) => state.Score,
            sortComparer: ScoreComparer,
            keyComparer: KeyComparer,
            isDescending: isDescending);

    [Test]
    public async Task ReversingAnOrderReversesTheView()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                TestUtil.Item(number: 1, name: "one", score: 10),
                TestUtil.Item(number: 2, name: "two", score: 30),
                TestUtil.Item(number: 3, name: "three", score: 20));

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink = Cell.CreateSink(ByScore(isDescending: false));

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(orderCellSink);

        await Assert.That(KeysOf(sorted)).IsEquivalentTo(expected: [1, 3, 2], ordering: CollectionOrdering.Matching);

        orderCellSink.Send(ByScore(isDescending: true));

        await Assert.That(KeysOf(sorted)).IsEquivalentTo(expected: [2, 3, 1], ordering: CollectionOrdering.Matching);

        // This reverses the list again, thus a reversed list is also correct for a second
        // reversal.
        orderCellSink.Send(ByScore(isDescending: false));

        await Assert.That(KeysOf(sorted)).IsEquivalentTo(expected: [1, 3, 2], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     The key orders from the factories with no comparer share one comparer, thus
    ///     a cell that moves between them reverses the list that the stage holds.
    /// </summary>
    [Test]
    public async Task ReversingAKeyOrderReversesTheView()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                TestUtil.Item(number: 2, name: "two", score: 10),
                TestUtil.Item(number: 3, name: "three", score: 30),
                TestUtil.Item(number: 1, name: "one", score: 20));

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink =
            Cell.CreateSink(KeyOrder<int, ItemIdentity, ItemState>.ByKey());

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(orderCellSink);

        await Assert.That(KeysOf(sorted)).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);

        orderCellSink.Send(KeyOrder<int, ItemIdentity, ItemState>.ByKeyDescending());

        await Assert.That(KeysOf(sorted)).IsEquivalentTo(expected: [3, 2, 1], ordering: CollectionOrdering.Matching);

        orderCellSink.Send(KeyOrder<int, ItemIdentity, ItemState>.ByKey());

        await Assert.That(KeysOf(sorted)).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A stage that gets its order in the opposite direction keeps the items with
    ///     equal sort values in the order of their keys, as a new descending sort
    ///     does. It does not turn the list that it held, which also turns those items.
    ///     An edit after the reversal uses the same rule.
    /// </summary>
    [Test]
    public async Task ReversingAnOrderKeepsTiedItemsInKeyOrder()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                TestUtil.Item(number: 1, name: "one", score: 10),
                TestUtil.Item(number: 2, name: "two", score: 20),
                TestUtil.Item(number: 3, name: "three", score: 10),
                TestUtil.Item(number: 4, name: "four", score: 20),
                TestUtil.Item(number: 5, name: "five", score: 30),
                TestUtil.Item(number: 6, name: "six", score: 10));

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink = Cell.CreateSink(ByScore(isDescending: false));

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(orderCellSink);

        await Assert.That(KeysOf(sorted))
            .IsEquivalentTo(expected: [1, 3, 6, 2, 4, 5], ordering: CollectionOrdering.Matching);

        orderCellSink.Send(ByScore(isDescending: true));

        // This is not [5, 4, 2, 6, 3, 1], which is the list in the opposite direction.
        await Assert.That(KeysOf(sorted))
            .IsEquivalentTo(expected: [5, 2, 4, 1, 3, 6], ordering: CollectionOrdering.Matching);

        // A key with a sort value equal to a second key goes in the order of the two keys.
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 0, name: "zero", score: 20)));

        await Assert.That(KeysOf(sorted))
            .IsEquivalentTo(expected: [5, 0, 2, 4, 1, 3, 6], ordering: CollectionOrdering.Matching);

        // This reverses the order again.
        orderCellSink.Send(ByScore(isDescending: false));

        await Assert.That(KeysOf(sorted))
            .IsEquivalentTo(expected: [1, 3, 6, 0, 2, 4, 5], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A stage that reversed its list must hold the new order, and not the order
    ///     of its construction. A filter below it builds from the order of its
    ///     upstream collection, thus that filter shows the error when the stage keeps
    ///     the previous order.
    /// </summary>
    [Test]
    public async Task AReversedStageCarriesTheNewOrderDownstream()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                TestUtil.Item(number: 1, name: "one", score: 10),
                TestUtil.Item(number: 2, name: "two", score: 30),
                TestUtil.Item(number: 3, name: "three", score: 20));

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink = Cell.CreateSink(ByScore(isDescending: false));

        // Each key agrees with the predicate, thus the filter holds the full list in the order of
        // its upstream collection.
        ReactiveCollection<int, ItemIdentity, ItemState> passing =
            collection.SortBy(orderCellSink).Filter(static (_, state) => state.Score > 0);

        await Assert.That(KeysOf(passing)).IsEquivalentTo(expected: [1, 3, 2], ordering: CollectionOrdering.Matching);

        orderCellSink.Send(ByScore(isDescending: true));

        await Assert.That(KeysOf(passing)).IsEquivalentTo(expected: [2, 3, 1], ordering: CollectionOrdering.Matching);

        // A subsequent edit also sorts in the new order, and not in the order of the construction
        // of the list.
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 4, name: "four", score: 25)));

        await Assert.That(KeysOf(passing))
            .IsEquivalentTo(expected: [2, 4, 3, 1], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A new order with the same direction that reads a different value is not the
    ///     previous order, and the list that the stage holds is not in that new order.
    /// </summary>
    /// <remarks>
    ///     This code compares two orders with the selector from the caller, and also
    ///     with the comparers and the direction. A test of the comparers and the sort
    ///     key types alone reads two orders with different values through the same
    ///     comparers as one order, and the stage then reported nothing.
    /// </remarks>
    [Test]
    public async Task AnIdenticallyDirectedOrderOverADifferentValueIsNotTreatedAsTheSameOrder()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                TestUtil.Item(number: 1, name: "one", score: 10),
                TestUtil.Item(number: 2, name: "two", score: 30),
                TestUtil.Item(number: 3, name: "three", score: 20));

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink = Cell.CreateSink(ByScore(isDescending: false));

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(orderCellSink);

        await Assert.That(KeysOf(sorted)).IsEquivalentTo(expected: [1, 3, 2], ordering: CollectionOrdering.Matching);

        // The ascending lengths are "one" at 3 and "two" at 3, with key 1 before key 2 because the
        // key is the last level, and then "three" at 5.
        orderCellSink.Send(
            KeyOrder<int, ItemIdentity, ItemState>.By(
                selector: static (_, state) => state.Name.Length,
                sortComparer: ScoreComparer,
                keyComparer: KeyComparer,
                isDescending: false));

        await Assert.That(KeysOf(sorted)).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A new order in the opposite direction that reads a different value is not
    ///     the previous order in the opposite direction, and a reversal of the list
    ///     does not put it in that new order.
    /// </summary>
    /// <remarks>
    ///     The reversal has the test of an equivalence: the same selector, the same
    ///     comparers, the same key equality comparer, and the opposite direction.
    ///     Without the selector in that test, the stage reversed its list for an order
    ///     on a different value.
    /// </remarks>
    [Test]
    public async Task AnOppositeOrderOverADifferentValueIsNotTreatedAsAReversal()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                TestUtil.Item(number: 1, name: "one", score: 10),
                TestUtil.Item(number: 2, name: "two", score: 30),
                TestUtil.Item(number: 3, name: "three", score: 20));

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink = Cell.CreateSink(ByScore(isDescending: false));

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(orderCellSink);

        await Assert.That(KeysOf(sorted)).IsEquivalentTo(expected: [1, 3, 2], ordering: CollectionOrdering.Matching);

        // This has the same sort key type, the same two comparers, and the opposite direction, and
        // it reads the length of the name and not the score. The ascending scores are 1, 3, and 2.
        // The descending lengths are "three" at 5, "one" at 3, and "two" at 3, which is key 3, and
        // then key 1 before key 2 because the key is the last level.
        orderCellSink.Send(
            KeyOrder<int, ItemIdentity, ItemState>.By(
                selector: static (_, state) => state.Name.Length,
                sortComparer: ScoreComparer,
                keyComparer: KeyComparer,
                isDescending: true));

        await Assert.That(KeysOf(sorted)).IsEquivalentTo(expected: [3, 1, 2], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     An order that is equivalent to the order that the stage holds is no
    ///     change, thus the stage reports nothing. The same instance and a new
    ///     instance from the same selector and comparers are each equivalent.
    /// </summary>
    [Test]
    public async Task AnEquivalentOrderReportsNothing()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        KeyOrder<int, ItemIdentity, ItemState> ascending = ByScore(isDescending: false);
        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink = Cell.CreateSink(ascending);

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = Scores(editsStreamSink).SortBy(orderCellSink);

        await Assert.That(KeysOf(sorted))
            .IsEquivalentTo(expected: [1, 4, 3, 2, 5], ordering: CollectionOrdering.Matching);

        int keyChanges = 0;
        int itemChanges = 0;
        int keys = 0;
        IListener keyChangesListener = sorted.KeyChangesStream.Listen(_ => keyChanges++);
        IListener itemChangesListener = sorted.ItemChangesStream.Listen(_ => itemChanges++);
        IListener keysListener = sorted.KeysCell.Updates().Listen(_ => keys++);

        orderCellSink.Send(ascending);
        orderCellSink.Send(ByScore(isDescending: false));

        keysListener.Dispose();
        itemChangesListener.Dispose();
        keyChangesListener.Dispose();

        await Assert.That(keyChanges).IsEqualTo(0);
        await Assert.That(itemChanges).IsEqualTo(0);
        await Assert.That(keys).IsEqualTo(0);

        await Assert.That(KeysOf(sorted))
            .IsEquivalentTo(expected: [1, 4, 3, 2, 5], ordering: CollectionOrdering.Matching);
    }

    private static ReactiveCollection<int, ItemIdentity, ItemState> Scores(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream) =>
        Create(
            editsStream: editsStream,
            TestUtil.Item(number: 1, name: "one", score: 10),
            TestUtil.Item(number: 2, name: "two", score: 40),
            TestUtil.Item(number: 3, name: "three", score: 30),
            TestUtil.Item(number: 4, name: "four", score: 20),
            TestUtil.Item(number: 5, name: "five", score: 50));

    /// <summary>
    ///     A new order above a filter changes the positions of its members and does
    ///     not change the members. Thus, the filter moves its members to the new order
    ///     and does not test each item above it against its predicate again.
    /// </summary>
    [Test]
    public async Task AFilterBelowANewOrderDoesNotTestItsPredicateAgain()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink = Cell.CreateSink(ByScore(isDescending: false));

        int tests = 0;

        ReactiveCollection<int, ItemIdentity, ItemState> passing =
            Scores(editsStreamSink)
                .SortBy(orderCellSink)
                .Filter((_, state) =>
                {
                    // ReSharper disable once AccessToModifiedClosure
                    tests++;

                    return state.Score >= 20;
                });

        await Assert.That(KeysOf(passing))
            .IsEquivalentTo(expected: [4, 3, 2, 5], ordering: CollectionOrdering.Matching);

        List<bool> resets = [];
        IListener listener = passing.KeyChangesStream.Listen(change => resets.Add(change.IsReset));

        tests = 0;

        // This is the same order in the opposite direction, and the sort answers it with a
        // reversal of its list.
        orderCellSink.Send(ByScore(isDescending: true));

        await Assert.That(KeysOf(passing))
            .IsEquivalentTo(expected: [5, 2, 3, 4], ordering: CollectionOrdering.Matching);

        // This is a different order, and the sort answers it with a new sort of each key.
        orderCellSink.Send(ByName);

        await Assert.That(KeysOf(passing))
            .IsEquivalentTo(expected: [5, 4, 3, 2], ordering: CollectionOrdering.Matching);

        listener.Dispose();

        await Assert.That(tests).IsEqualTo(0);

        // This is also a reset, because each position can be different, thus a consumer reads all
        // of the keys.
        await Assert.That(resets).IsEquivalentTo(expected: [true, true], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnIdentityFilterBelowANewOrderDoesNotTestItsPredicateAgain()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink = Cell.CreateSink(ByScore(isDescending: false));

        int tests = 0;

        ReactiveCollection<int, ItemIdentity, ItemState> odds =
            Scores(editsStreamSink)
                .SortBy(orderCellSink)
                .FilterByIdentity(identity =>
                {
                    // ReSharper disable once AccessToModifiedClosure
                    tests++;

                    return identity.Number % 2 == 1;
                });

        await Assert.That(KeysOf(odds)).IsEquivalentTo(expected: [1, 3, 5], ordering: CollectionOrdering.Matching);

        tests = 0;

        orderCellSink.Send(ByScore(isDescending: true));
        orderCellSink.Send(ByName);

        await Assert.That(tests).IsEqualTo(0);
        await Assert.That(KeysOf(odds)).IsEquivalentTo(expected: [5, 1, 3], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     Only a transaction that changed the order and nothing else is a change of
    ///     order. An edit in the same transaction can move items into the filter or
    ///     out of it, thus the filter must then test again.
    /// </summary>
    [Test]
    public async Task AFilterBelowANewOrderStillTestsAnEditInTheSameTransaction()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink = Cell.CreateSink(ByScore(isDescending: false));

        ReactiveCollection<int, ItemIdentity, ItemState> passing =
            Scores(editsStreamSink).SortBy(orderCellSink).Filter(static (_, state) => state.Score >= 20);

        await Assert.That(KeysOf(passing))
            .IsEquivalentTo(expected: [4, 3, 2, 5], ordering: CollectionOrdering.Matching);

        Transaction.RunVoid(() =>
        {
            orderCellSink.Send(ByScore(isDescending: true));

            // A new score moves key 1 into the filter and moves key 4 out of it.
            editsStreamSink.Send(TestUtil.Score(key: 1, score: 35).CombineWith(TestUtil.Score(key: 4, score: 5)));
        });

        await Assert.That(KeysOf(passing))
            .IsEquivalentTo(expected: [5, 2, 1, 3], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A filter whose own predicate changes in the same transaction as the
    ///     order above it.
    /// </summary>
    [Test]
    public async Task AFilterBelowANewOrderAppliesItsOwnNewPredicateInTheSameTransaction()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink = Cell.CreateSink(ByScore(isDescending: false));
        CellSink<int> thresholdCellSink = Cell.CreateSink(20);

        ReactiveCollection<int, ItemIdentity, ItemState> passing =
            Scores(editsStreamSink)
                .SortBy(orderCellSink)
                .Filter(criteriaCell: thresholdCellSink, predicate: static (limit, _, state) => state.Score >= limit);

        Transaction.RunVoid(() =>
        {
            orderCellSink.Send(ByScore(isDescending: true));
            thresholdCellSink.Send(40);
        });

        await Assert.That(KeysOf(passing)).IsEquivalentTo(expected: [5, 2], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A change of order continues down the chain, through each stage that it does
    ///     not change.
    ///     A second filter also keeps its members, and a sort with its own order keeps
    ///     its list. It stops at a window, because a change of the order above a
    ///     window changes the keys in the window.
    /// </summary>
    [Test]
    public async Task EveryStageBelowANewOrderHoldsWhatItShould()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink = Cell.CreateSink(ByScore(isDescending: false));

        int tests = 0;

        ReactiveCollection<int, ItemIdentity, ItemState> first =
            Scores(editsStreamSink).SortBy(orderCellSink).Filter(static (_, state) => state.Score >= 20);

        ReactiveCollection<int, ItemIdentity, ItemState> second =
            first.Filter((identity, _) =>
            {
                // ReSharper disable once AccessToModifiedClosure
                tests++;

                return identity.Number != 3;
            });

        ReactiveCollection<int, ItemIdentity, ItemState> byNumber =
            second.SortByIdentity(static identity => identity.Number);

        ReactiveCollection<int, ItemIdentity, ItemState> firstTwo = second.Slice(offset: 0, limit: 2);

        ReactiveCollection<int, ItemIdentity, ItemState> belowTheWindow =
            firstTwo.Filter(static (_, state) => state.Score >= 0);

        await Assert.That(KeysOf(second)).IsEquivalentTo(expected: [4, 2, 5], ordering: CollectionOrdering.Matching);
        await Assert.That(KeysOf(byNumber)).IsEquivalentTo(expected: [2, 4, 5], ordering: CollectionOrdering.Matching);

        await Assert.That(KeysOf(belowTheWindow))
            .IsEquivalentTo(expected: [4, 2], ordering: CollectionOrdering.Matching);

        tests = 0;

        orderCellSink.Send(ByScore(isDescending: true));

        await Assert.That(tests).IsEqualTo(0);
        await Assert.That(KeysOf(first)).IsEquivalentTo(expected: [5, 2, 3, 4], ordering: CollectionOrdering.Matching);
        await Assert.That(KeysOf(second)).IsEquivalentTo(expected: [5, 2, 4], ordering: CollectionOrdering.Matching);
        await Assert.That(KeysOf(byNumber)).IsEquivalentTo(expected: [2, 4, 5], ordering: CollectionOrdering.Matching);
        await Assert.That(KeysOf(firstTwo)).IsEquivalentTo(expected: [5, 2], ordering: CollectionOrdering.Matching);

        await Assert.That(KeysOf(belowTheWindow))
            .IsEquivalentTo(expected: [5, 2], ordering: CollectionOrdering.Matching);

        // After the change of order, each stage sorts an edit in the new order.
        editsStreamSink.Send(TestUtil.Score(key: 4, score: 45));

        await Assert.That(KeysOf(second)).IsEquivalentTo(expected: [5, 4, 2], ordering: CollectionOrdering.Matching);
        await Assert.That(KeysOf(byNumber)).IsEquivalentTo(expected: [2, 4, 5], ordering: CollectionOrdering.Matching);

        await Assert.That(KeysOf(belowTheWindow))
            .IsEquivalentTo(expected: [5, 4], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A stage that gets its order in the opposite direction reads the list
    ///     that it holds from its end. A <c>Take</c> or a <c>Slice</c> below it then
    ///     reads each position through the run of equal sort values that holds that
    ///     position. This test has runs of one item, two items, and more items, and
    ///     runs at the start and at the end of the list. It compares the reversed
    ///     stage and the windows below it with a sort built in the new direction.
    ///     It does that at each offset of the page. It does that again after each
    ///     edit. The edits add a key to the run at each end, make a run, split a run,
    ///     and remove a key. It does all that for an order that compares the keys of
    ///     two items with equal scores, and for an order that compares their arrivals.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task WindowsBelowAReversedSortHoldWhatTheyHoldBelowASortBuiltInThatDirection(bool tiesByArrival)
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        // Ascending, the runs are 10 (three items), 20 (one item), 30 (two items), 40 (one item),
        // 50 (four items), and 60 (two items).
        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                TestUtil.Item(number: 9, name: "nine", score: 50),
                TestUtil.Item(number: 1, name: "one", score: 10),
                TestUtil.Item(number: 12, name: "twelve", score: 60),
                TestUtil.Item(number: 4, name: "four", score: 20),
                TestUtil.Item(number: 6, name: "six", score: 30),
                TestUtil.Item(number: 3, name: "three", score: 10),
                TestUtil.Item(number: 11, name: "eleven", score: 50),
                TestUtil.Item(number: 7, name: "seven", score: 40),
                TestUtil.Item(number: 2, name: "two", score: 10),
                TestUtil.Item(number: 13, name: "thirteen", score: 60),
                TestUtil.Item(number: 5, name: "five", score: 30),
                TestUtil.Item(number: 8, name: "eight", score: 50),
                TestUtil.Item(number: 10, name: "ten", score: 50));

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink =
            Cell.CreateSink(ScoreOrder(tiesByArrival: tiesByArrival, isDescending: false));

        CellSink<int> offsetCellSink = Cell.CreateSink(0);

        Windows reversed = Windows.Below(sorted: collection.SortBy(orderCellSink), offsetCell: offsetCellSink);

        Windows built =
            Windows.Below(
                sorted: collection.SortBy(ScoreOrder(tiesByArrival: tiesByArrival, isDescending: true)),
                offsetCell: offsetCellSink);

        // A listener on each window, thus each window updates at each edit, as it does below a
        // bound list.
        List<IListener> listeners =
        [
            reversed.Page.KeysCell.Listen(static _ =>
            {
            }),
            reversed.Top.KeysCell.Listen(static _ =>
            {
            }),
            built.Page.KeysCell.Listen(static _ =>
            {
            }),
            built.Top.KeysCell.Listen(static _ =>
            {
            })
        ];

        try
        {
            orderCellSink.Send(ScoreOrder(tiesByArrival: tiesByArrival, isDescending: true));

            // In a run, an order by arrival keeps the sequence of the items in the list above. An
            // order by key puts the numbers in ascending order.
            List<int> expectedKeys =
                tiesByArrival
                    ? [12, 13, 9, 11, 8, 10, 7, 6, 5, 4, 1, 3, 2]
                    : [12, 13, 8, 9, 10, 11, 7, 5, 6, 4, 1, 2, 3];

            await Assert.That(KeysOf(reversed.Sorted))
                .IsEquivalentTo(expected: expectedKeys, ordering: CollectionOrdering.Matching);

            await AssertSameWindows(reversed: reversed, built: built, offsetCellSink: offsetCellSink);

            CollectionEdit<int, ItemIdentity, ItemState>[] edits =
            [
                // Into the run at the start of the list, and then into the run at its end.
                TestUtil.Score(key: 4, score: 60),
                TestUtil.Score(key: 7, score: 10),

                // A run of one item at each end.
                TestUtil.Score(key: 5, score: 70),
                TestUtil.Score(key: 6, score: 5),

                // Out of the middle of the long run, which splits nothing, and then a key that
                // goes before each key of that run.
                TestUtil.Score(key: 9, score: 45),
                TestUtil.Add(TestUtil.Item(number: 0, name: "zero", score: 50)),
                TestUtil.Remove(10),
                TestUtil.Remove(12, 4)
            ];

            foreach (CollectionEdit<int, ItemIdentity, ItemState> edit in edits)
            {
                editsStreamSink.Send(edit);

                await AssertSameWindows(reversed: reversed, built: built, offsetCellSink: offsetCellSink);
            }
        }
        finally
        {
            foreach (IListener listener in listeners)
            {
                listener.Dispose();
            }
        }
    }

    /// <summary>
    ///     An order by score. Two items with equal scores are in the sequence of
    ///     their arrival, or in the sequence of their keys.
    /// </summary>
    private static KeyOrder<int, ItemIdentity, ItemState> ScoreOrder(bool tiesByArrival, bool isDescending) =>
        tiesByArrival
            ? KeyOrder<int, ItemIdentity, ItemState>.By(
                selector: static (_, state) => state.Score,
                sortComparer: ScoreComparer,
                isDescending: isDescending)
            : ByScore(isDescending: isDescending);

    /// <summary>
    ///     Compares the two sorts by enumeration and by index, the two <c>Take</c>
    ///     windows, and the two pages at each offset. The page also answers for
    ///     each key, which reads the position of that key in the sort.
    /// </summary>
    private static async Task AssertSameWindows(Windows reversed, Windows built, CellSink<int> offsetCellSink)
    {
        OrderedKeys<int, ItemIdentity, ItemState> expected = built.Sorted.KeysCell.Sample();
        OrderedKeys<int, ItemIdentity, ItemState> actual = reversed.Sorted.KeysCell.Sample();

        // The test must measure the stage that reads its list from the end, and not a new build,
        // which hides an incorrect read. The type is private to the library, thus the test reads
        // its name.
        await Assert.That(actual.GetType().Name).Contains("ReversedKeys");

        await Assert.That(TestUtil.Keys(actual))
            .IsEquivalentTo(expected: TestUtil.Keys(expected), ordering: CollectionOrdering.Matching);

        await Assert.That(actual.Count).IsEqualTo(expected.Count);

        for (int index = 0; index < expected.Count; index++)
        {
            await Assert.That(actual[index]).IsEqualTo(expected[index]);
        }

        await Assert.That(KeysOf(reversed.Top))
            .IsEquivalentTo(expected: KeysOf(built.Top), ordering: CollectionOrdering.Matching);

        for (int offset = 0; offset <= expected.Count; offset++)
        {
            offsetCellSink.Send(offset);

            List<int> expectedPage = KeysOf(built.Page);

            await Assert.That(KeysOf(reversed.Page))
                .IsEquivalentTo(expected: expectedPage, ordering: CollectionOrdering.Matching);

            OrderedKeys<int, ItemIdentity, ItemState> page = reversed.Page.KeysCell.Sample();

            foreach (int key in expected)
            {
                await Assert.That(page.Contains(key)).IsEqualTo(expectedPage.Contains(key));
            }
        }
    }

    /// <summary>A sort, and a page of four keys and a <c>Take</c> of five keys below it.</summary>
    private sealed record Windows(
        ReactiveCollection<int, ItemIdentity, ItemState> Sorted,
        ReactiveCollection<int, ItemIdentity, ItemState> Page,
        ReactiveCollection<int, ItemIdentity, ItemState> Top)
    {
        internal static Windows Below(ReactiveCollection<int, ItemIdentity, ItemState> sorted, Cell<int> offsetCell) =>
            new(
                Sorted: sorted,
                Page: sorted.Slice(offsetCell: offsetCell, limitCell: Cell.Constant(4)),
                Top: sorted.Take(5));
    }
}
