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
///     The fold over a collection. Each test reads the value of the fold after
///     each edit. Thus, a test fails where the fold and the items of the
///     collection disagree.
/// </summary>
public sealed class CollectionFoldTests
{
    /// <summary>
    ///     Fold and FoldByIdentity are the previous names of UnorderedFold and
    ///     UnorderedFoldByIdentity. Each gives the same cell as its new name, at the
    ///     start and after each edit.
    /// </summary>
    [Test]
    public async Task ThePreviousNamesGiveTheSameCellsAsTheNewNames()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    TestUtil.Item(number: 1, name: "a", score: 10), TestUtil.Item(number: 2, name: "b", score: 5)
                ]);

        Cell<int> newTotalCell =
            collection.UnorderedFold(select: static (_, state) => state.Score, zero: 0, add: static (a, b) => a + b, subtract: static (a, b) => a - b);

        Cell<int> newNumbersCell =
            collection.UnorderedFoldByIdentity(select: static identity => identity.Number, zero: 0, add: static (a, b) => a + b, subtract: static (a, b) => a - b);

#pragma warning disable CS0618 // This test calls the previous names on purpose.
        Cell<int> oldTotalCell = collection.Fold(select: static (_, state) => state.Score, zero: 0, add: static (a, b) => a + b, subtract: static (a, b) => a - b);

        Cell<int> oldNumbersCell =
            collection.FoldByIdentity(select: static identity => identity.Number, zero: 0, add: static (a, b) => a + b, subtract: static (a, b) => a - b);
#pragma warning restore CS0618

        List<(int Total, int Numbers)> oldValues = [(oldTotalCell.Sample(), oldNumbersCell.Sample())];
        List<(int Total, int Numbers)> newValues = [(newTotalCell.Sample(), newNumbersCell.Sample())];

        editsStreamSink.Send(CollectionEdit<int, ItemIdentity, ItemState>.Add(TestUtil.Item(number: 3, name: "c", score: 100)));
        oldValues.Add((oldTotalCell.Sample(), oldNumbersCell.Sample()));
        newValues.Add((newTotalCell.Sample(), newNumbersCell.Sample()));

        editsStreamSink.Send(CollectionEdit<int, ItemIdentity, ItemState>.Remove(1));
        oldValues.Add((oldTotalCell.Sample(), oldNumbersCell.Sample()));
        newValues.Add((newTotalCell.Sample(), newNumbersCell.Sample()));

        (int Total, int Numbers)[] expected = [(15, 3), (115, 6), (105, 5)];

        await Assert.That(newValues).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
        await Assert.That(oldValues).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task FoldOfNoItemsIsZero()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStreamSink);
        Cell<int> totalCell = Transaction.Run(() => Total(collection));

        await Assert.That(Transaction.Run(totalCell.Sample)).IsEqualTo(0);
    }

    [Test]
    public async Task FoldStartsFromTheItemsThatTheCollectionHolds()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    TestUtil.Item(number: 1, name: "a", score: 10), TestUtil.Item(number: 2, name: "b", score: 5)
                ]);

        // The fold is built after the collection, thus it reads the store and does not wait for an
        // edit. Without that read, this value is 0 until something changes.
        Cell<int> totalCell = Transaction.Run(() => Total(collection));

        await Assert.That(Transaction.Run(totalCell.Sample)).IsEqualTo(15);
    }

    [Test]
    public async Task AnAddAnUpdateAndARemovalEachMoveTheFold()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, initial: [TestUtil.Item(number: 1, name: "a", score: 10)]);

        Cell<int> totalCell = Transaction.Run(() => Total(collection));

        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 2, name: "b", score: 5)));

        await Assert.That(Transaction.Run(totalCell.Sample))
            .IsEqualTo(15)
            .Because("an add adds its own value");

        // An update must remove the previous value of the key. Without that, this value is 15 + 7.
        editsStreamSink.Send(TestUtil.Score(key: 2, score: 7));

        await Assert.That(Transaction.Run(totalCell.Sample))
            .IsEqualTo(17)
            .Because("an update replaces the value of its key");

        editsStreamSink.Send(TestUtil.Remove(1));

        await Assert.That(Transaction.Run(totalCell.Sample))
            .IsEqualTo(7)
            .Because("a removal removes the value of its key");

        editsStreamSink.Send(TestUtil.Remove(2));

        await Assert.That(Transaction.Run(totalCell.Sample))
            .IsEqualTo(0)
            .Because("an empty collection folds to zero");
    }

    // FromAdds and FromRemoves make an edit of each value of a plain stream.
    [Test]
    public async Task TheEditsOfFromAddsAndFromRemovesMoveTheFold()
    {
        StreamSink<Item<ItemIdentity, ItemState>> addsStreamSink = Stream.CreateSink<Item<ItemIdentity, ItemState>>();
        StreamSink<int> removesStreamSink = Stream.CreateSink<int>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: CollectionEdit<int, ItemIdentity, ItemState>
                    .FromAdds(addsStreamSink)
                    .OrElse(CollectionEdit<int, ItemIdentity, ItemState>.FromRemoves(removesStreamSink)),
                initial: [TestUtil.Item(number: 1, name: "a", score: 10)]);

        Cell<int> totalCell = Transaction.Run(() => Total(collection));

        addsStreamSink.Send(TestUtil.Item(number: 2, name: "b", score: 5));
        int afterTheAdd = Transaction.Run(totalCell.Sample);
        removesStreamSink.Send(1);
        int afterTheRemoval = Transaction.Run(totalCell.Sample);

        await Assert.That(afterTheAdd).IsEqualTo(15);
        await Assert.That(afterTheRemoval).IsEqualTo(5);
    }

    [Test]
    public async Task AnEditOfSeveralKeysInOneTransactionMovesTheFoldOneTime()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    TestUtil.Item(number: 1, name: "a", score: 10), TestUtil.Item(number: 2, name: "b", score: 5)
                ]);

        Cell<int> totalCell = Transaction.Run(() => Total(collection));
        List<int> seen = [];
        IListener listener = Transaction.Run(() => totalCell.Updates().Listen(seen.Add));

        // One edit that adds a key, updates a key, and removes a key.
        editsStreamSink.Send(
            TestUtil.Add(TestUtil.Item(number: 3, name: "c", score: 100))
                .CombineWith(TestUtil.Score(key: 1, score: 1))
                .CombineWith(TestUtil.Remove(2)));

        await Assert.That(Transaction.Run(totalCell.Sample)).IsEqualTo(101);

        await Assert.That(seen)
            .IsEquivalentTo([101])
            .Because("one change of the collection gives one value, and not one for each key in it");

        listener.Dispose();
    }

    [Test]
    public async Task AFoldOfAViewFollowsThatViewAndNotTheStore()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    TestUtil.Item(number: 1, name: "a", score: 10), TestUtil.Item(number: 2, name: "b", score: 1)
                ]);

        // The filter accepts a score of 5 and above.
        ReactiveCollection<int, ItemIdentity, ItemState> high =
            Transaction.Run(() => collection.Filter(static (_, state) => state.Score >= 5));

        Cell<int> totalCell = Transaction.Run(() => Total(high));
        Cell<int> storeTotalCell = Transaction.Run(() => Total(collection));

        await Assert.That(Transaction.Run(totalCell.Sample))
            .IsEqualTo(10)
            .Because("the view holds one item at the start");

        // An update of an item that the filter refuses, and that the filter refuses again. The fold
        // of the view must not move. A fold that reads each new state, with no test for the items
        // of the view, adds a value that the view does not hold.
        editsStreamSink.Send(TestUtil.Score(key: 2, score: 2));

        await Assert.That(Transaction.Run(totalCell.Sample))
            .IsEqualTo(10)
            .Because("an item outside the view adds nothing");

        await Assert.That(Transaction.Run(storeTotalCell.Sample))
            .IsEqualTo(12)
            .Because("the store holds it");

        // The same item enters the view.
        editsStreamSink.Send(TestUtil.Score(key: 2, score: 6));

        await Assert.That(Transaction.Run(totalCell.Sample))
            .IsEqualTo(16)
            .Because("an item that enters the view adds its value");

        // And leaves it again.
        editsStreamSink.Send(TestUtil.Score(key: 2, score: 0));

        await Assert.That(Transaction.Run(totalCell.Sample))
            .IsEqualTo(10)
            .Because("an item that leaves the view removes its value");
    }

    [Test]
    public async Task AFoldSurvivesAResetOfItsView()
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

        CellSink<int> limitCellSink = Cell.CreateSink(1);

        // A change of a limit builds the stage again and reports a reset, which carries no
        // operations. A fold that reads the operations of a change sees nothing here.
        ReactiveCollection<int, ItemIdentity, ItemState> window =
            Transaction.Run(() => collection.SortByKey().Take(limitCellSink.AsCell()));

        Cell<int> totalCell = Transaction.Run(() => Total(window));

        await Assert.That(Transaction.Run(totalCell.Sample))
            .IsEqualTo(10)
            .Because("the window holds the first item");

        limitCellSink.Send(2);

        await Assert.That(Transaction.Run(totalCell.Sample))
            .IsEqualTo(30)
            .Because("a reset adds the item that entered");

        limitCellSink.Send(3);
        await Assert.That(Transaction.Run(totalCell.Sample)).IsEqualTo(60);

        limitCellSink.Send(1);

        await Assert.That(Transaction.Run(totalCell.Sample))
            .IsEqualTo(10)
            .Because("a reset removes the items that left");

        // An edit after a reset moves the fold by its own keys.
        editsStreamSink.Send(TestUtil.Score(key: 1, score: 11));
        await Assert.That(Transaction.Run(totalCell.Sample)).IsEqualTo(11);
    }

    [Test]
    public async Task AFoldCanCountTheItems()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, initial: [TestUtil.Item(number: 1, name: "a", score: 10)]);

        Cell<int> countCell =
            Transaction.Run(() =>
                collection.UnorderedFold(
                    select: static (_, _) => 1,
                    zero: 0,
                    add: static (a, b) => a + b,
                    subtract: static (a, b) => a - b));

        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 2, name: "b", score: 5)));
        await Assert.That(Transaction.Run(countCell.Sample)).IsEqualTo(2);

        // An update names a key that the collection holds, thus the count does not change.
        editsStreamSink.Send(TestUtil.Score(key: 2, score: 7));

        await Assert.That(Transaction.Run(countCell.Sample))
            .IsEqualTo(2)
            .Because("an update adds no item");

        editsStreamSink.Send(TestUtil.Remove(1));
        await Assert.That(Transaction.Run(countCell.Sample)).IsEqualTo(1);
    }

    [Test]
    public async Task AFoldOfAViewRemovesTheValueOfAReplacedItemOneTime()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    TestUtil.Item(number: 1, name: "a", score: 10), TestUtil.Item(number: 2, name: "b", score: 20)
                ]);

        ReactiveCollection<int, ItemIdentity, ItemState> high =
            Transaction.Run(() => collection.Filter(static (_, state) => state.Score >= 5));

        Cell<int> totalCell = Transaction.Run(() => Total(high));

        // One edit removes key 2 and adds it again. The view names key 2 as a removal and as an
        // add. A fold that removes the previous value for each of the two gives 10 - 20 + 7.
        editsStreamSink.Send(
            TestUtil.Remove(2).CombineWith(TestUtil.Add(TestUtil.Item(number: 2, name: "c", score: 7))));

        await Assert.That(Transaction.Run(totalCell.Sample)).IsEqualTo(17);
    }

    [Test]
    public async Task AFoldOfAWindowFollowsTheKeysThatAnAddMovesInTheWindow()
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

        ReactiveCollection<int, ItemIdentity, ItemState> lowest =
            Transaction.Run(() => collection.SortBy(static (_, state) => state.Score).Take(2));

        Cell<int> totalCell = Transaction.Run(() => Total(lowest));

        await Assert.That(Transaction.Run(totalCell.Sample)).IsEqualTo(30);

        // The new item goes to the first position. The window removes each key after the common
        // part and inserts the keys again. Thus, key 1 is a removal and an add of one change.
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 4, name: "d", score: 1)));

        await Assert.That(Transaction.Run(totalCell.Sample))
            .IsEqualTo(11)
            .Because("the window holds the scores 1 and 10");
    }

    [Test]
    public async Task TheSelectOfAFoldReadsTheIdentityAndTheState()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, initial: [TestUtil.Item(number: 1, name: "a", score: 10)]);

        Cell<int> weightedCell = Transaction.Run(() => Weighted(collection));

        await Assert.That(Transaction.Run(weightedCell.Sample)).IsEqualTo(110);

        editsStreamSink.Send(TestUtil.Score(key: 1, score: 20));
        await Assert.That(Transaction.Run(weightedCell.Sample)).IsEqualTo(120);

        // The replacement changes the identity of key 1. The fold must remove the value of the
        // previous identity. A fold that reads the identity after the change for the two values
        // removes 1120 in place of 120. It gives 120 - 1120 + 1130 = 130.
        editsStreamSink.Send(
            TestUtil.Remove(1)
                .CombineWith(
                    TestUtil.Add(
                        new Item<ItemIdentity, ItemState>(
                            identity: new ItemIdentity(Number: 1, Code: "R1"),
                            state: new ItemState(Name: "r", Score: 30)))));

        await Assert.That(Transaction.Run(weightedCell.Sample)).IsEqualTo(1130);
    }

    [Test]
    public async Task AFoldByIdentitySendsNoValueAtAnEditOfAState()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    TestUtil.Item(number: 1, name: "a", score: 10), TestUtil.Item(number: 2, name: "b", score: 5)
                ]);

        Cell<int> countCell =
            Transaction.Run(() =>
                collection.UnorderedFoldByIdentity(
                    select: static _ => 1,
                    zero: 0,
                    add: static (a, b) => a + b,
                    subtract: static (a, b) => a - b));

        List<int> seen = [];
        IListener listener = Transaction.Run(() => countCell.Updates().Listen(seen.Add));

        await Assert.That(Transaction.Run(countCell.Sample)).IsEqualTo(2);

        // An edit of the states of the two keys. A fold that reads each change sends 2 again here.
        editsStreamSink.Send(TestUtil.Score(key: 1, score: 11).CombineWith(TestUtil.Score(key: 2, score: 6)));

        await Assert.That(seen)
            .IsEmpty()
            .Because("an edit of a state cannot change an identity");

        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 3, name: "c", score: 1)));
        editsStreamSink.Send(TestUtil.Remove(1));

        await Assert.That(seen).IsEquivalentTo(expected: [3, 2], ordering: CollectionOrdering.Matching);

        listener.Dispose();
    }

    [Test]
    public async Task AFoldByIdentityFollowsAReplacedIdentity()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, initial: [TestUtil.Item(number: 1, name: "a", score: 10)]);

        ReactiveCollection<int, ItemIdentity, ItemState> high =
            Transaction.Run(() => collection.Filter(static (_, state) => state.Score >= 5));

        Cell<int> rootCell = Transaction.Run(() => WeightedByIdentity(collection));
        Cell<int> viewCell = Transaction.Run(() => WeightedByIdentity(high));

        await Assert.That(Transaction.Run(rootCell.Sample)).IsEqualTo(100);

        // The root names key 1 as an add, and the view names it as a removal and an add. Each
        // one must remove the previous identity one time and add the new one.
        editsStreamSink.Send(
            TestUtil.Remove(1)
                .CombineWith(
                    TestUtil.Add(
                        new Item<ItemIdentity, ItemState>(
                            identity: new ItemIdentity(Number: 1, Code: "R1"),
                            state: new ItemState(Name: "r", Score: 30)))));

        await Assert.That(Transaction.Run(rootCell.Sample)).IsEqualTo(1100);
        await Assert.That(Transaction.Run(viewCell.Sample)).IsEqualTo(1100);
    }

    [Test]
    public async Task AFoldByIdentityReadsAReplacementThatAResetOfItsViewHides()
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

        CellSink<int> limitCellSink = Cell.CreateSink(5);

        ReactiveCollection<int, ItemIdentity, ItemState> window =
            Transaction.Run(() => collection.SortByKey().Take(limitCellSink.AsCell()));

        Cell<int> totalCell = Transaction.Run(() => WeightedByIdentity(window));

        await Assert.That(Transaction.Run(totalCell.Sample)).IsEqualTo(600);

        // The change of the limit builds the window again, and the window keeps the same keys.
        // The reset puts no key in Added or Removed, thus it does not name the replacement of
        // key 2 there.
        Transaction.RunVoid(() =>
        {
            editsStreamSink.Send(
                TestUtil.Remove(2)
                    .CombineWith(
                        TestUtil.Add(
                            new Item<ItemIdentity, ItemState>(
                                identity: new ItemIdentity(Number: 2, Code: "R2"),
                                state: new ItemState(Name: "r", Score: 20)))));

            limitCellSink.Send(4);
        });

        await Assert.That(KeysOfWindow(window))
            .IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);

        await Assert.That(Transaction.Run(totalCell.Sample))
            .IsEqualTo(1600)
            .Because("the fold must read the new identity of key 2");
    }

    /// <summary>
    ///     A fold by identity that code outside the library writes over the item
    ///     changes of a view. A reset that hides a replacement names the key in
    ///     <c>NewStates</c> only. Thus, a fold that reads only <c>Added</c> and
    ///     <c>Removed</c> keeps the old identity. A fold that reads each key of a
    ///     reset follows the replacement.
    ///     A view can also name one key in <c>Added</c> and in <c>Removed</c>.
    ///     A replacement on a sorted view does that, and so does a key that moves
    ///     in a window. The fold must then not subtract that key two times. At each
    ///     step, the fold gives what <c>FoldByIdentity</c> gives.
    /// </summary>
    [Test]
    public async Task AHandWrittenFoldByIdentityReadsEachKeyOfAReset()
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

        CellSink<int> limitCellSink = Cell.CreateSink(5);

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = Transaction.Run(collection.SortByKey);

        ReactiveCollection<int, ItemIdentity, ItemState> window =
            Transaction.Run(() => sorted.Take(limitCellSink.AsCell()));

        Cell<int> addedAndRemovedOnlyCell =
            Transaction.Run(() => HandWrittenWeightByIdentity(view: window, readEachKeyOfAReset: false));

        Cell<int> eachKeyOfAResetCell =
            Transaction.Run(() => HandWrittenWeightByIdentity(view: window, readEachKeyOfAReset: true));

        Cell<int> windowByLibraryCell = Transaction.Run(() => WeightedByIdentity(window));

        Cell<int> sortedByHandCell =
            Transaction.Run(() => HandWrittenWeightByIdentity(view: sorted, readEachKeyOfAReset: true));

        Cell<int> sortedByLibraryCell = Transaction.Run(() => WeightedByIdentity(sorted));

        await Assert.That(Transaction.Run(addedAndRemovedOnlyCell.Sample)).IsEqualTo(600);
        await Assert.That(Transaction.Run(eachKeyOfAResetCell.Sample)).IsEqualTo(600);
        await Assert.That(Transaction.Run(windowByLibraryCell.Sample)).IsEqualTo(600);
        await Assert.That(Transaction.Run(sortedByHandCell.Sample)).IsEqualTo(600);
        await Assert.That(Transaction.Run(sortedByLibraryCell.Sample)).IsEqualTo(600);

        // The change of the limit builds the window again, and the window keeps the same keys. Key 2
        // gets a new identity in the same transaction. The sorted view names key 2 in Added and in
        // Removed.
        Transaction.RunVoid(() =>
        {
            editsStreamSink.Send(
                TestUtil.Remove(2)
                    .CombineWith(
                        TestUtil.Add(
                            new Item<ItemIdentity, ItemState>(
                                identity: new ItemIdentity(Number: 2, Code: "R2"),
                                state: new ItemState(Name: "r", Score: 20)))));

            limitCellSink.Send(4);
        });

        await Assert.That(Transaction.Run(addedAndRemovedOnlyCell.Sample))
            .IsEqualTo(600)
            .Because("the reset names the replacement of key 2 in NewStates only");

        await Assert.That(Transaction.Run(eachKeyOfAResetCell.Sample))
            .IsEqualTo(1600)
            .Because("the fold reads each key of the reset, and thus the new identity of key 2");

        await Assert.That(Transaction.Run(windowByLibraryCell.Sample)).IsEqualTo(1600);

        await Assert.That(Transaction.Run(sortedByHandCell.Sample))
            .IsEqualTo(1600)
            .Because("the fold does not subtract the old identity of key 2 two times");

        await Assert.That(Transaction.Run(sortedByLibraryCell.Sample)).IsEqualTo(1600);

        // A plain removal. The window names key 3 in Added and in Removed.
        editsStreamSink.Send(TestUtil.Remove(2));

        await Assert.That(Transaction.Run(eachKeyOfAResetCell.Sample))
            .IsEqualTo(400)
            .Because("the fold does not subtract key 3 for its move in the window");

        await Assert.That(Transaction.Run(windowByLibraryCell.Sample)).IsEqualTo(400);
        await Assert.That(Transaction.Run(sortedByHandCell.Sample)).IsEqualTo(400);
        await Assert.That(Transaction.Run(sortedByLibraryCell.Sample)).IsEqualTo(400);
    }

    [Test]
    public async Task AFoldByIdentityOfAWindowKeepsItsValueWhenAnEditOfAStateReordersTheWindow()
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
                    TestUtil.Item(number: 4, name: "d", score: 40)
                ]);

        ReactiveCollection<int, ItemIdentity, ItemState> lowest =
            Transaction.Run(() => collection.SortBy(static (_, state) => state.Score).Take(3));

        Cell<int> totalCell = Transaction.Run(() => WeightedByIdentity(lowest));

        await Assert.That(Transaction.Run(totalCell.Sample)).IsEqualTo(600);

        // Key 1 moves behind key 2 and stays in the window. The window removes and inserts keys
        // 1 and 2 again, thus the fold reads a change that holds the same identities.
        editsStreamSink.Send(TestUtil.Score(key: 1, score: 25));

        await Assert.That(KeysOfWindow(lowest))
            .IsEquivalentTo(expected: [2, 1, 3], ordering: CollectionOrdering.Matching);

        await Assert.That(Transaction.Run(totalCell.Sample)).IsEqualTo(600);
    }

    [Test]
    public async Task AFoldOfEachViewMatchesASumOfItsItemsAfterRandomEdits()
    {
        // The seed is fixed, thus a failure occurs again at each run.
        Random random = new(20260928);

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<int> limitCellSink = Cell.CreateSink(3);
        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStreamSink);

        // A sort that a cell reverses, and a filter below it that a cell changes. The two orders hold
        // one selector, thus a change of direction reverses the set of the sort. The key breaks a tie
        // in ascending order at each direction.
        Func<ItemIdentity, ItemState, int> byScore = static (_, state) => state.Score;

        KeyOrder<int, ItemIdentity, ItemState>[] directions =
        [
            KeyOrder<int, ItemIdentity, ItemState>.By(
                selector: byScore,
                sortComparer: Comparer<int>.Default,
                keyComparer: Comparer<int>.Default,
                isDescending: false),
            KeyOrder<int, ItemIdentity, ItemState>.By(
                selector: byScore,
                sortComparer: Comparer<int>.Default,
                keyComparer: Comparer<int>.Default,
                isDescending: true)
        ];

        int[] thresholds = [0, 30, 50, 70];
        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink = Cell.CreateSink(directions[0]);
        CellSink<int> thresholdCellSink = Cell.CreateSink(50);
        bool isDescending = false;
        int threshold = 50;

        // Each view gives its changes from a different stage. The stages are the root, a filter on
        // the state, a filter on the identity, and a sort. The others are windows that an edit
        // moves, a filter below a window, and a window that a change of its limit builds again.
        (string Name, ReactiveCollection<int, ItemIdentity, ItemState> View)[] views =
            Transaction.Run(() =>
                new[]
                {
                    ("root", collection),
                    ("filter", collection.Filter(static (_, state) => state.Score >= 50)),
                    ("filter by identity", collection.FilterByIdentity(static identity => identity.Number % 2 == 1)),
                    ("sort", collection.SortBy(static (_, state) => state.Score)),
                    ("sort and take", collection.SortBy(static (_, state) => state.Score).Take(3)),
                    ("sort and slice", collection.SortBy(static (_, state) => state.Score).Slice(offset: 2, limit: 3)),
                    (
                        "filter below a window",
                        collection.SortBy(static (_, state) => state.Score)
                            .Take(5)
                            .Filter(static (_, state) => state.Score >= 30)),
                    ("take a limit", collection.SortByKey().Take(limitCellSink.AsCell())),
                    ("reversed sort", collection.SortBy(orderCellSink.AsCell())),
                    (
                        "filter below a reversed sort",
                        collection.SortBy(orderCellSink.AsCell())
                            .Filter(
                                criteriaCell: thresholdCellSink.AsCell(),
                                predicate: static (least, _, state) => state.Score >= least))
                });

        // ReSharper disable UseIndexFromEndExpression - net472 has no System.Index.
        ReactiveCollection<int, ItemIdentity, ItemState> reversedSort = views[views.Length - 2].View;
        ReactiveCollection<int, ItemIdentity, ItemState> filterBelowReversedSort = views[views.Length - 1].View;
        // ReSharper restore UseIndexFromEndExpression

        Cell<int>[] totals = Transaction.Run(() => views.Select(static view => Total(view.View)).ToArray());
        Cell<int>[] weighted = Transaction.Run(() => views.Select(static view => Weighted(view.View)).ToArray());

        Cell<int>[] byIdentity =
            Transaction.Run(() => views.Select(static view => WeightedByIdentity(view.View)).ToArray());

        // A reader of the item changes of each view, beside its folds. It keeps the score of each
        // key from the item changes, as a fold by hand does. The folds and the reader of a view
        // share one item change for each edit.
        Dictionary<int, int>[] models = new Dictionary<int, int>[views.Length];
        IListener[] readerListeners = new IListener[views.Length];

        Transaction.RunVoid(() =>
        {
            for (int index = 0; index < views.Length; index++)
            {
                Dictionary<int, int> model =
                    views[index].View.SnapshotCell.Sample().States.Pairs.ToDictionary(
                        keySelector: static pair => pair.Key,
                        elementSelector: static pair => pair.Value.Score);

                models[index] = model;
                readerListeners[index] = views[index].View.ItemChangesStream.Listen(change => ApplyTo(model: model, change: change));
            }
        });

        HashSet<int> present = [];

        for (int step = 0; step < 400; step++)
        {
            List<CollectionEdit<int, ItemIdentity, ItemState>> parts = [];

            foreach (int key in Enumerable.Range(start: 1, count: 10).Where(_ => random.Next(4) == 0))
            {
                int score = random.Next(100);

                if (!present.Contains(key))
                {
                    parts.Add(TestUtil.Add(TestUtil.Item(number: key, name: "a", score: score)));
                    present.Add(key);

                    continue;
                }

                switch (random.Next(3))
                {
                    case 0:
                        parts.Add(TestUtil.Score(key: key, score: score));

                        break;

                    case 1:
                        parts.Add(TestUtil.Remove(key));
                        present.Remove(key);

                        break;

                    default:
                        parts.Add(
                            TestUtil.Remove(key)
                                .CombineWith(
                                    TestUtil.Add(
                                        new Item<ItemIdentity, ItemState>(
                                            identity: new ItemIdentity(Number: key, Code: $"R{step}"),
                                            state: new ItemState(Name: "r", Score: score)))));

                        break;
                }
            }

            int nextLimit = random.Next(6);

            Transaction.RunVoid(() =>
            {
                if (parts.Count > 0)
                {
                    editsStreamSink.Send(parts.Aggregate(static (left, right) => left.CombineWith(right)));
                }

                limitCellSink.Send(nextLimit);
            });

            // A reverse in a transaction of its own is a reorder alone. A new predicate after it
            // builds the filter again, or edits it, from the reversed set.
            if (random.Next(3) == 0)
            {
                isDescending = !isDescending;
                orderCellSink.Send(directions[isDescending ? 1 : 0]);
            }

            if (random.Next(4) == 0)
            {
                threshold = thresholds[random.Next(thresholds.Length)];
                thresholdCellSink.Send(threshold);
            }

            CollectionSnapshot<int, ItemIdentity, ItemState> rootSnapshot =
                Transaction.Run(() => collection.SnapshotCell.Sample());

            Dictionary<int, int> scores =
                rootSnapshot.States.Pairs.ToDictionary(
                    keySelector: static pair => pair.Key,
                    elementSelector: static pair => pair.Value.Score);

            int[] expectedSort =
                [
                    .. (isDescending
                            ? scores.OrderByDescending(static pair => pair.Value)
                            : scores.OrderBy(static pair => pair.Value))
                        .ThenBy(static pair => pair.Key)
                        .Select(static pair => pair.Key)
                ];

            int least = threshold;
            int[] expectedFilter = [.. expectedSort.Where(key => scores[key] >= least)];

            await Assert.That(Transaction.Run(() => reversedSort.KeysCell.Sample().ToList()))
                .IsEquivalentTo(expected: expectedSort, ordering: CollectionOrdering.Matching)
                .Because($"the keys of the reversed sort at step {step}");

            await Assert.That(Transaction.Run(() => filterBelowReversedSort.KeysCell.Sample().ToList()))
                .IsEquivalentTo(expected: expectedFilter, ordering: CollectionOrdering.Matching)
                .Because($"the keys of the filter below the reversed sort at step {step}");

            for (int index = 0; index < views.Length; index++)
            {
                ReactiveCollection<int, ItemIdentity, ItemState> view = views[index].View;

                CollectionSnapshot<int, ItemIdentity, ItemState> snapshot =
                    Transaction.Run(() => view.SnapshotCell.Sample());

                int expected = snapshot.States.Pairs.Sum(static pair => pair.Value.Score);

                int expectedWeighted =
                    snapshot.States.Pairs.Sum(pair =>
                        WeightOf(identity: snapshot.Identities[pair.Key], state: pair.Value));

                await Assert.That(Transaction.Run(totals[index].Sample))
                    .IsEqualTo(expected)
                    .Because($"the fold of the view \"{views[index].Name}\" at step {step}");

                int expectedByIdentity =
                    snapshot.Identities.Sum(static pair => IdentityWeightOf(pair.Value));

                await Assert.That(Transaction.Run(weighted[index].Sample))
                    .IsEqualTo(expectedWeighted)
                    .Because($"the fold of the identity and the state of \"{views[index].Name}\" at step {step}");

                await Assert.That(Transaction.Run(byIdentity[index].Sample))
                    .IsEqualTo(expectedByIdentity)
                    .Because($"the fold of the identity of \"{views[index].Name}\" at step {step}");

                Dictionary<int, int> expectedScores =
                    snapshot.States.Pairs.ToDictionary(
                        keySelector: static pair => pair.Key,
                        elementSelector: static pair => pair.Value.Score);

                await Assert.That(models[index])
                    .IsEquivalentTo(expectedScores)
                    .Because($"the reader of the item changes of \"{views[index].Name}\" at step {step}");
            }
        }

        foreach (IListener readerListener in readerListeners)
        {
            readerListener.Dispose();
        }
    }

    // Applies an item change to the scores of a view. A reset names each key of the view in
    // NewStates. A key in Removed and in NewStates stays.
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the class, which each caller gives.
    private static void ApplyTo(Dictionary<int, int> model, ItemChange<int, ItemIdentity, ItemState> change)
    {
        if (change.IsReset)
        {
            model.Clear();
        }

        foreach (int key in change.Removed.Where(key => !change.NewStates.ContainsKey(key)))
        {
            _ = model.Remove(key);
        }

        foreach (KeyValuePair<int, ItemState> pair in change.NewStates)
        {
            model[pair.Key] = pair.Value.Score;
        }
    }

    // A collection that a cell seeds starts from the committed value of that cell, as a hold of a
    // sample does. Thus, a send to the cell in the transaction that builds the collection does not
    // change its first content. A fold that the same transaction builds starts from that content.
    [Test]
    public async Task AFoldBuiltWithACollectionFromACellStartsFromTheCommittedValueOfTheCell()
    {
        CellSink<IEnumerable<Item<ItemIdentity, ItemState>>> seedCellSink = OneItemSeed();

        (ReactiveCollection<int, ItemIdentity, ItemState> collection, Cell<int> totalCell) =
            Transaction.Run(() =>
            {
                seedCellSink.Send(TwoItems());
                ReactiveCollection<int, ItemIdentity, ItemState> c = CreateFrom(seedCellSink);
                return (c, Total(c));
            });

        await Assert.That(KeysOf(collection)).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
        await Assert.That(Transaction.Run(totalCell.Sample)).IsEqualTo(10);
    }

    [Test]
    public async Task AFoldByIdentityBuiltWithACollectionFromACellStartsFromTheCommittedValueOfTheCell()
    {
        CellSink<IEnumerable<Item<ItemIdentity, ItemState>>> seedCellSink = OneItemSeed();

        (ReactiveCollection<int, ItemIdentity, ItemState> collection, Cell<int> countCell) =
            Transaction.Run(() =>
            {
                seedCellSink.Send(TwoItems());
                ReactiveCollection<int, ItemIdentity, ItemState> c = CreateFrom(seedCellSink);
                return (c, CountByIdentity(c));
            });

        await Assert.That(KeysOf(collection)).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
        await Assert.That(Transaction.Run(countCell.Sample)).IsEqualTo(1);
    }

    [Test]
    public async Task AFoldOfAViewBuiltWithACollectionFromACellStartsFromTheCommittedValueOfTheCell()
    {
        CellSink<IEnumerable<Item<ItemIdentity, ItemState>>> seedCellSink = OneItemSeed();

        (ReactiveCollection<int, ItemIdentity, ItemState> collection, Cell<int> totalCell) =
            Transaction.Run(() =>
            {
                seedCellSink.Send(TwoItems());
                ReactiveCollection<int, ItemIdentity, ItemState> c = CreateFrom(seedCellSink);
                return (c, Total(c.Filter(static (_, state) => state.Score >= 5)));
            });

        await Assert.That(KeysOf(collection)).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
        await Assert.That(Transaction.Run(totalCell.Sample)).IsEqualTo(10);
    }

    // Code that wants the value of the seed after a send in the building transaction derives edits
    // from the updates of the seed. Here, each update adds the items whose keys are new. Thus, the
    // collection holds the two items after the first transaction, with the send before the build or
    // after it. After that, the collection follows the seed.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task EditsFromTheUpdatesOfTheSeedAddTheItemsOfASendInTheBuildingTransaction(bool sendFirst)
    {
        CellSink<IEnumerable<Item<ItemIdentity, ItemState>>> seedCellSink = OneItemSeed();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Transaction.Run(() =>
            {
                if (sendFirst)
                {
                    seedCellSink.Send(TwoItems());
                }

                Stream<CollectionEdit<int, ItemIdentity, ItemState>> addsStream =
                    seedCellSink.Updates()
                        .Snapshot(
                            cell: seedCellSink,
                            f: static (items, previous) =>
                                CollectionEdit<int, ItemIdentity, ItemState>.Add(
                                [
                                    .. items.Where(item =>
                                        previous.All(old =>
                                            TestUtil.KeyOf(old.Identity) != TestUtil.KeyOf(item.Identity)))
                                ]));

                ReactiveCollection<int, ItemIdentity, ItemState> built =
                    ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                        keySelector: TestUtil.KeyOf,
                        initialItems: seedCellSink,
                        addsStream);

                if (!sendFirst)
                {
                    seedCellSink.Send(TwoItems());
                }

                return built;
            });

        await Assert.That(KeysOf(collection)).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);

        seedCellSink.Send(
        [
            TestUtil.Item(number: 1, name: "a", score: 10),
            TestUtil.Item(number: 2, name: "b", score: 20),
            TestUtil.Item(number: 3, name: "c", score: 30)
        ]);

        await Assert.That(KeysOf(collection))
            .IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
    }

    // A loop can seed a collection, as each other reader of the snapshot allows. The cell of the
    // loop has no value before the loop closes. Thus, a read of the store before the close throws.
    [Test]
    public async Task AFoldBuiltInTheLoopThatSeedsTheCollectionStartsFromTheItemsOfTheLoop()
    {
        (_, Cell<int> totalCell) =
            Cell.Loop<IEnumerable<Item<ItemIdentity, ItemState>>>()
                .WithCaptures(static l => (Cell: Cell.Constant(TwoItems()), Captures: Total(CreateFrom(l))));

        await Assert.That(Transaction.Run(totalCell.Sample)).IsEqualTo(30);
    }

    [Test]
    public async Task AFoldByIdentityBuiltInTheLoopThatSeedsTheCollectionStartsFromTheItemsOfTheLoop()
    {
        (_, Cell<int> countCell) =
            Cell.Loop<IEnumerable<Item<ItemIdentity, ItemState>>>()
                .WithCaptures(static l => (Cell: Cell.Constant(TwoItems()), Captures: CountByIdentity(CreateFrom(l))));

        await Assert.That(Transaction.Run(countCell.Sample)).IsEqualTo(2);
    }

    // The first value of the fold comes from the committed store, as a sample reads it. The fold
    // then reads a change of the same transaction from the changes. These tests hold that the fold
    // counts such a change one time, with the edit after the build and before it.
    [Test]
    public async Task AFoldBuiltBeforeAnEditInTheSameTransactionCountsTheEditOneTime()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, initial: [TestUtil.Item(number: 1, name: "a", score: 10)]);

        Cell<int> totalCell =
            Transaction.Run(() =>
            {
                Cell<int> cell = Total(collection);
                editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 2, name: "b", score: 20)));
                return cell;
            });

        await Assert.That(Transaction.Run(totalCell.Sample)).IsEqualTo(30);
    }

    [Test]
    public async Task AFoldBuiltAfterAnEditInTheSameTransactionCountsTheEditOneTime()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, initial: [TestUtil.Item(number: 1, name: "a", score: 10)]);

        Cell<int> totalCell =
            Transaction.Run(() =>
            {
                editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 2, name: "b", score: 20)));
                return Total(collection);
            });

        await Assert.That(Transaction.Run(totalCell.Sample)).IsEqualTo(30);
    }

    [Test]
    public async Task AFoldByIdentityBuiltBeforeAnAddInTheSameTransactionCountsTheAddOneTime()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, initial: [TestUtil.Item(number: 1, name: "a", score: 10)]);

        Cell<int> countCell =
            Transaction.Run(() =>
            {
                Cell<int> cell = CountByIdentity(collection);
                editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 2, name: "b", score: 20)));
                return cell;
            });

        await Assert.That(Transaction.Run(countCell.Sample)).IsEqualTo(2);
    }

    private static CellSink<IEnumerable<Item<ItemIdentity, ItemState>>> OneItemSeed() =>
        Cell.CreateSink<IEnumerable<Item<ItemIdentity, ItemState>>>([TestUtil.Item(number: 1, name: "a", score: 10)]);

    private static IEnumerable<Item<ItemIdentity, ItemState>> TwoItems() =>
        [TestUtil.Item(number: 1, name: "a", score: 10), TestUtil.Item(number: 2, name: "b", score: 20)];

    private static ReactiveCollection<int, ItemIdentity, ItemState> CreateFrom(
        Cell<IEnumerable<Item<ItemIdentity, ItemState>>> seedCell) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems: seedCell,
            Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>());

    private static Cell<int> CountByIdentity(ReactiveCollection<int, ItemIdentity, ItemState> collection) =>
        collection.UnorderedFoldByIdentity(
            select: static _ => 1,
            zero: 0,
            add: static (a, b) => a + b,
            subtract: static (a, b) => a - b);

    private static List<int> KeysOf(ReactiveCollection<int, ItemIdentity, ItemState> collection) =>
    [
        .. Transaction.Run(() => collection.KeysCell.Sample())
    ];

    private static ReactiveCollection<int, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream,
        params Item<ItemIdentity, ItemState>[] initial) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems: initial,
            editsStream);

    private static Cell<int> Total(ReactiveCollection<int, ItemIdentity, ItemState> collection) =>
        collection.UnorderedFold(
            select: static (_, state) => state.Score,
            zero: 0,
            add: static (a, b) => a + b,
            subtract: static (a, b) => a - b);

    /// <summary>
    ///     A fold that reads the two parts of each item. Thus, a change of the
    ///     identity moves it.
    /// </summary>
    private static Cell<int> Weighted(ReactiveCollection<int, ItemIdentity, ItemState> collection) =>
        collection.UnorderedFold(
            select: static (identity, state) => WeightOf(identity: identity, state: state),
            zero: 0,
            add: static (a, b) => a + b,
            subtract: static (a, b) => a - b);

    /// <summary>
    ///     The sum of the identity weights of a view, folded by hand over its item
    ///     changes. With <paramref name="readEachKeyOfAReset" />, the fold reads
    ///     each key of a reset, as the remarks of <c>ItemChange.IsReset</c> tell.
    ///     A removed key that <c>NewStates</c> names is also in the first sum. Thus,
    ///     the fold does not subtract it again, as the fold of the library does.
    /// </summary>
    private static Cell<int> HandWrittenWeightByIdentity(
        ReactiveCollection<int, ItemIdentity, ItemState> view,
        bool readEachKeyOfAReset) =>
        view.ItemChangesStream.Accum(
            initialState: view.SnapshotCell.Sample().Identities.Values.Sum(IdentityWeightOf),
            f: (change, total) =>
            {
                IEnumerable<int> named = readEachKeyOfAReset && change.IsReset ? change.NewStates.Keys : change.Added;

                return total
                    + named.Sum(key =>
                        IdentityWeightOf(change.After.Identities[key])
                        - (change.Before.Identities.TryGetValue(key: key, value: out ItemIdentity? was)
                            ? IdentityWeightOf(was)
                            : 0))
                    - change.Removed
                        .Where(key => !change.NewStates.ContainsKey(key))
                        .Sum(key => IdentityWeightOf(change.Before.Identities[key]));
            });

    /// <summary>
    ///     A fold that reads the identity alone, with the weight that
    ///     <see cref="Weighted" /> gives it.
    /// </summary>
    private static Cell<int> WeightedByIdentity(ReactiveCollection<int, ItemIdentity, ItemState> collection) =>
        collection.UnorderedFoldByIdentity(
            select: IdentityWeightOf,
            zero: 0,
            add: static (a, b) => a + b,
            subtract: static (a, b) => a - b);

    /// <summary>
    ///     The number of the key times 100, 1000 for an identity that a replacement
    ///     made, and the score.
    /// </summary>
    private static int WeightOf(ItemIdentity identity, ItemState state) => IdentityWeightOf(identity) + state.Score;

    /// <summary>
    ///     The number of the key times 100, and 1000 for an identity that a
    ///     replacement made.
    /// </summary>
    private static int IdentityWeightOf(ItemIdentity identity) =>
        identity.Number * 100 + (identity.Code[0] == 'R' ? 1000 : 0);

    private static List<int> KeysOfWindow(ReactiveCollection<int, ItemIdentity, ItemState> view) =>
    [
        .. Transaction.Run(() => view.KeysCell.Sample())
    ];
}
