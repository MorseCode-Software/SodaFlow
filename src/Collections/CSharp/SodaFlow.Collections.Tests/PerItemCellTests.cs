using System.Collections.Generic;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     The surface with optional values, which is in the C# wrapper and not in the
///     core. The core answers with a <c>TryGet</c>, thus F# can add <c>option</c>
///     above it.
/// </summary>
public sealed class PerItemCellTests
{
    private static ReactiveCollection<int, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream,
        params Item<ItemIdentity, ItemState>[] initial) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems: initial,
            editsStream);

    [Test]
    public async Task StateCellTracksOneKeyAcrossAddAndRemove()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStreamSink);

        // This code builds the cell before the key is in the collection, and that is the purpose.
        // A bound view can continue after its item, and code can make one before the item.
        Cell<Maybe<ItemState>> stateCell = collection.StateCell(7);

        List<string> seen = [];

        IListener listener =
            stateCell.Updates()
                .Listen(state => seen.Add(state.Match(onSome: static s => s.Name, onNone: static () => "gone")));

        await Assert.That(stateCell.Sample().Match(onSome: static _ => "some", onNone: static () => "none"))
            .IsEqualTo("none");

        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 7, name: "seven", score: 70)));
        editsStreamSink.Send(TestUtil.Remove(7));
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 7, name: "seven again", score: 71)));

        listener.Dispose();

        await Assert.That(seen)
            .IsEquivalentTo(expected: ["seven", "gone", "seven again"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task StateCellBuiltInTheTransactionThatAddsItsKeySeesTheNewValue()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStreamSink);

        Cell<Maybe<ItemState>>? builtCell = null;

        // This is a row from the structural change that made its item. The change stream sent its
        // value before this code runs, thus the lazy seed is the only source for the cell. A sample
        // before the lazy step reads the snapshot from before the transaction, and the cell then
        // has no value.
        IListener listener = collection.ShapeCell.Updates().Listen(_ => builtCell ??= collection.StateCell(5));

        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 5, name: "five", score: 50)));

        listener.Dispose();

        await Assert.That(builtCell).IsNotNull();

        // ReSharper disable once NullableWarningSuppressionIsUsed - the assertion above is what
        // rules out null, and the compiler cannot see through it.
        await Assert.That(builtCell!.Sample().Match(onSome: static s => s.Name, onNone: static () => "none"))
            .IsEqualTo("five");
    }

    [Test]
    public async Task StateCellIsSharedPerKeyWhileSomethingHoldsIt()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, TestUtil.Item(number: 1, name: "one", score: 10));

        Cell<Maybe<ItemState>> firstCell = collection.StateCell(1);
        Cell<Maybe<ItemState>> secondCell = collection.StateCell(1);

        await Assert.That(secondCell).IsSameReferenceAs(firstCell);
    }

    [Test]
    public async Task ItemCellTracksOneKeyAcrossAddAndRemove()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStreamSink);

        Cell<Maybe<Item<ItemIdentity, ItemState>>> itemCell = collection.ItemCell(7);

        List<string> seen = [];

        IListener listener =
            itemCell.Updates()
                .Listen(item =>
                    seen.Add(
                        item.Match(
                            onSome: static value => value.Identity.Code + ":" + value.State.Name,
                            onNone: static () => "gone")));

        await Assert.That(itemCell.Sample().Match(onSome: static _ => "some", onNone: static () => "none"))
            .IsEqualTo("none");

        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 7, name: "seven", score: 70)));
        editsStreamSink.Send(TestUtil.Remove(7));
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 7, name: "seven again", score: 71)));

        listener.Dispose();

        await Assert.That(seen)
            .IsEquivalentTo(
                expected: ["C7:seven", "gone", "C7:seven again"],
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ItemCellMovesOnAStateEditAndTheIdentityCellDoesNot()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, TestUtil.Item(number: 1, name: "one", score: 10));

        List<string> fromItem = [];
        List<string> fromIdentity = [];

        IListener firstListener =
            collection.ItemCell(1)
                .Updates()
                .Listen(item =>
                    fromItem.Add(
                        item.Match(
                            onSome: static value => value.State.Name,
                            onNone: static () => "gone")));

        IListener secondListener =
            collection.IdentityCell(1)
                .Updates()
                .Listen(identity =>
                    fromIdentity.Add(identity.Match(onSome: static i => i.Code, onNone: static () => "gone")));

        editsStreamSink.Send(TestUtil.Rename(key: 1, name: "renamed"));

        firstListener.Dispose();
        secondListener.Dispose();

        // This is the cost of the item cell, and the cause to keep the two cells where one binding
        // reads the identity and a different binding reads the state.
        await Assert.That(fromItem)
            .IsEquivalentTo(expected: ["renamed"], ordering: CollectionOrdering.Matching)
            .Because("an item holds the state, thus a state edit gives a new item");

        await Assert.That(fromIdentity)
            .IsEmpty()
            .Because("an identity cannot change while its key is here");
    }

    [Test]
    public async Task ItemCellAgreesWithTheTwoCellsItReplaces()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStreamSink);

        Cell<Maybe<Item<ItemIdentity, ItemState>>> itemCell = collection.ItemCell(3);
        Cell<Maybe<ItemIdentity>> identityCell = collection.IdentityCell(3);
        Cell<Maybe<ItemState>> stateCell = collection.StateCell(3);

        List<string> fromItem = [];
        List<string> fromPair = [];

        IListener itemListener =
            itemCell.Values()
                .Listen(item =>
                    fromItem.Add(
                        item.Match(
                            onSome: static value => value.Identity.Code + ":" + value.State.Name,
                            onNone: static () => "gone")));

        // The shape a caller writes today: two optional values, and two of their four
        // combinations that the store cannot give.
        IListener identityListener =
            identityCell
                .Lift(
                    cell2: stateCell,
                    f: static (identity, state) =>
                        identity.Match(
                            onSome: i =>
                                state.Match(
                                    onSome: s => i.Code + ":" + s.Name,
                                    onNone: static () => "identity with no state"),
                            onNone: () =>
                                state.Match(
                                    onSome: static _ => "state with no identity",
                                    onNone: static () => "gone")))
                .Values()
                .Listen(fromPair.Add);

        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 3, name: "three", score: 30)));
        editsStreamSink.Send(TestUtil.Score(key: 3, score: 31));
        editsStreamSink.Send(TestUtil.Rename(key: 3, name: "renamed"));
        editsStreamSink.Send(TestUtil.Remove(3));
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 3, name: "again", score: 32)));

        itemListener.Dispose();
        identityListener.Dispose();

        await Assert.That(fromItem)
            .IsEquivalentTo(expected: fromPair, ordering: CollectionOrdering.Matching)
            .Because("one cell should answer as the two cells do");

        await Assert.That(fromItem).DoesNotContain("identity with no state");
        await Assert.That(fromItem).DoesNotContain("state with no identity");
    }

    [Test]
    public async Task ItemCellBuiltInTheTransactionThatAddsItsKeySeesTheNewValue()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStreamSink);

        Cell<Maybe<Item<ItemIdentity, ItemState>>>? builtCell = null;

        IListener listener = collection.ShapeCell.Updates().Listen(_ => builtCell ??= collection.ItemCell(5));

        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 5, name: "five", score: 50)));

        listener.Dispose();

        await Assert.That(builtCell).IsNotNull();

        // ReSharper disable once NullableWarningSuppressionIsUsed - the assertion above is what
        // rules out null, and the compiler cannot see through it.
        await Assert.That(builtCell!.Sample().Match(onSome: static i => i.State.Name, onNone: static () => "none"))
            .IsEqualTo("five");
    }

    [Test]
    public async Task ItemCellIsSharedPerKeyWhileSomethingHoldsIt()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, TestUtil.Item(number: 1, name: "one", score: 10));

        Cell<Maybe<Item<ItemIdentity, ItemState>>> firstCell = collection.ItemCell(1);
        Cell<Maybe<Item<ItemIdentity, ItemState>>> secondCell = collection.ItemCell(1);

        await Assert.That(secondCell).IsSameReferenceAs(firstCell);

        // The three caches are separate, thus no cast can take one cell for a different one.
        await Assert.That((object)firstCell).IsNotSameReferenceAs(collection.StateCell(1));
    }

    [Test]
    public async Task IdentityCellMovesOnlyOnStructuralChange()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, TestUtil.Item(number: 1, name: "one", score: 10));

        List<string> seen = [];

        IListener listener =
            collection.IdentityCell(1)
                .Updates()
                .Listen(identity =>
                    seen.Add(identity.Match(onSome: static i => i.Code, onNone: static () => "gone")));

        editsStreamSink.Send(TestUtil.Score(key: 1, score: 11));
        editsStreamSink.Send(TestUtil.Remove(1));

        listener.Dispose();

        await Assert.That(seen).IsEquivalentTo(expected: ["gone"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ChangeForNestsMovedInsideStillPresent()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                TestUtil.Item(number: 1, name: "one", score: 10),
                TestUtil.Item(number: 2, name: "two", score: 20));

        List<ItemChange<int, ItemIdentity, ItemState>> changes = [];
        IListener listener = collection.ItemChangesStream.Listen(changes.Add);

        editsStreamSink.Send(TestUtil.Remove(1));

        listener.Dispose();

        ItemChange<int, ItemIdentity, ItemState> change = changes[0];

        // A removal: the change named the key, and the collection does not have it after the
        // change.
        await Assert.That(
                change.ChangeFor(1)
                    .Match(
                        onSome: static inner => inner.Match(onSome: static _ => "some", onNone: static () => "none"),
                        onNone: static () => "no event"))
            .IsEqualTo("none");

        // No change: an observer of this key gets no event.
        await Assert.That(change.ChangeFor(2).Match(onSome: static _ => "event", onNone: static () => "no event"))
            .IsEqualTo("no event");
    }

    [Test]
    public async Task LookupAndIndexOfAnswerWithMaybe()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                TestUtil.Item(number: 1, name: "one", score: 10),
                TestUtil.Item(number: 2, name: "two", score: 20));

        CollectionSnapshot<int, ItemIdentity, ItemState> snapshot = collection.SnapshotCell.Sample();

        await Assert.That(snapshot.Lookup(1).Match(onSome: static e => e.State.Name, onNone: static () => "?"))
            .IsEqualTo("one");

        await Assert.That(snapshot.Lookup(9).Match(onSome: static _ => "some", onNone: static () => "none"))
            .IsEqualTo("none");

        await Assert.That(snapshot.States.Lookup(2).Match(onSome: static s => s.Score, onNone: static () => -1))
            .IsEqualTo(20);

        OrderedKeys<int, ItemIdentity, ItemState> keys = collection.KeysCell.Sample();

        await Assert.That(keys.IndexOf(2).Match(onSome: static i => i, onNone: static () => -1)).IsEqualTo(1);

        await Assert.That(keys.IndexOf(9).Match(onSome: static _ => "some", onNone: static () => "none"))
            .IsEqualTo("none");
    }

    /// <summary>
    ///     A state edit that also sorts the row again. The stage reports that sort as
    ///     a move alone.
    ///     Thus, a cell for one item that omits a move never gets the new value, and
    ///     the row moves to its new position and shows the previous value.
    /// </summary>
    [Test]
    public async Task StateCellOnASortedViewSeesAnUpdateThatMovesItsRow()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                TestUtil.Item(number: 1, name: "one", score: 10),
                TestUtil.Item(number: 2, name: "two", score: 20),
                TestUtil.Item(number: 3, name: "three", score: 30));

        ReactiveCollection<int, ItemIdentity, ItemState> byScore =
            collection.SortBy(static (_, state) => state.Score);

        List<int> scores = [];

        IListener listener =
            byScore.StateCell(1)
                .Listen(state => scores.Add(state.Match(onSome: static s => s.Score, onNone: static () => -1)));

        // A change from 10 to 99 moves key 1 from the front of the view to the end.
        editsStreamSink.Send(TestUtil.Score(key: 1, score: 99));

        listener.Dispose();

        await Assert.That(TestUtil.Keys(byScore.KeysCell.Sample()))
            .IsEquivalentTo(expected: [2, 3, 1], ordering: CollectionOrdering.Matching);

        await Assert.That(scores).IsEquivalentTo(expected: [10, 99], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     The same test, one stage below. The filter gets the move from the sort
    ///     above it and sorts in the same order, thus its own change is also a move
    ///     alone.
    /// </summary>
    [Test]
    public async Task StateCellOnAFilterOverASortedViewSeesAnUpdateThatMovesItsRow()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                TestUtil.Item(number: 1, name: "one", score: 10),
                TestUtil.Item(number: 2, name: "two", score: 20),
                TestUtil.Item(number: 3, name: "three", score: 30));

        // Each item agrees with the predicate, thus the filter holds the full list of the sort and
        // has the same moves.
        ReactiveCollection<int, ItemIdentity, ItemState> passing =
            collection
                .SortBy(static (_, state) => state.Score)
                .Filter(static (_, state) => state.Score > 0);

        List<int> scores = [];

        IListener listener =
            passing.StateCell(1)
                .Listen(state => scores.Add(state.Match(onSome: static s => s.Score, onNone: static () => -1)));

        editsStreamSink.Send(TestUtil.Score(key: 1, score: 99));

        listener.Dispose();

        await Assert.That(TestUtil.Keys(passing.KeysCell.Sample()))
            .IsEquivalentTo(expected: [2, 3, 1], ordering: CollectionOrdering.Matching);

        await Assert.That(scores).IsEquivalentTo(expected: [10, 99], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     An item has value equality. Thus, a calm item cell sends nothing for an
    ///     update that gives an equal state, as a calm state cell does.
    /// </summary>
    [Test]
    public async Task ACalmItemCellSendsNothingForAnUpdateThatGivesAnEqualItem()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, TestUtil.Item(number: 1, name: "one", score: 10));

        List<int> itemScores = [];
        List<int> stateScores = [];

        IListener itemListener =
            collection.ItemCell(1)
                .Calm()
                .Updates()
                .Listen(item => itemScores.Add(item.Match(onSome: static i => i.State.Score, onNone: static () => -1)));

        IListener stateListener =
            collection.StateCell(1)
                .Calm()
                .Updates()
                .Listen(state => stateScores.Add(state.Match(onSome: static s => s.Score, onNone: static () => -1)));

        editsStreamSink.Send(TestUtil.Score(key: 1, score: 10));
        editsStreamSink.Send(TestUtil.Rename(key: 1, name: "one"));
        editsStreamSink.Send(TestUtil.Score(key: 1, score: 11));

        itemListener.Dispose();
        stateListener.Dispose();

        await Assert.That(stateScores).IsEquivalentTo(expected: [11], ordering: CollectionOrdering.Matching);
        await Assert.That(itemScores).IsEquivalentTo(expected: [11], ordering: CollectionOrdering.Matching);
    }
}
