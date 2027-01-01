using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>A state whose Equals compares only its id, as an entity from a server does.</summary>
// ReSharper disable once InheritdocConsiderUsage - the summary says what this state is for.
file sealed class Account(in int id, in int credit) : IEquatable<Account>
{
    public int Credit { get; } = credit;

    private int Id { get; } = id;

    public bool Equals(Account? other) => other != null && other.Id == this.Id;

    public override bool Equals(object? obj) => obj is Account other && this.Equals(other);

    public override int GetHashCode() => this.Id;
}

/// <summary>
///     The edits that set items whether or not their keys are there, and the edit
///     that replaces the content. The collection resolves each one against its
///     store, as it resolves an update.
/// </summary>
public sealed class SetEditTests
{
    // The keys of the collection, in a sequence that is not the sequence of their arrival.
    private static readonly int[] ShuffledKeys = [3, 1, 2];

    private static (ReactiveCollection<int, ItemIdentity, ItemState> Collection,
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> FirstStreamSink,
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> SecondStreamSink) Create(
            params Item<ItemIdentity, ItemState>[] initialItems)
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> firstStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> secondStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: initialItems,
                firstStreamSink,
                secondStreamSink);

        return (collection, firstStreamSink, secondStreamSink);
    }

    private static (ReactiveCollection<int, ItemIdentity, ItemState> Collection,
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> FirstStreamSink,
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> SecondStreamSink) CreateOneTwoThree() =>
        Create(
            TestUtil.Item(number: 1, name: "one", score: 10),
            TestUtil.Item(number: 2, name: "two", score: 20),
            TestUtil.Item(number: 3, name: "three", score: 30));

    private static CollectionEdit<int, ItemIdentity, ItemState> Set(params Item<ItemIdentity, ItemState>[] items) =>
        CollectionEdit<int, ItemIdentity, ItemState>.Set(items);

    private static CollectionEdit<int, ItemIdentity, ItemState> SetContents(
        params Item<ItemIdentity, ItemState>[] items) =>
        CollectionEdit<int, ItemIdentity, ItemState>.SetContents(items);

    private static Item<ItemIdentity, ItemState> ItemOf(CollectionSnapshot<int, ItemIdentity, ItemState> snapshot, int key) =>
        snapshot.TryGetItem(key: key, item: out Item<ItemIdentity, ItemState>? item)
            ? item
            : throw new KeyNotFoundException($"No key {key}.");

    private static List<int> KeysOf(ReactiveCollection<int, ItemIdentity, ItemState> collection) =>
        TestUtil.Keys(collection.KeysCell.Sample());

    [Test]
    public async Task ASetOfANewKeyAddsIt()
    {
        (ReactiveCollection<int, ItemIdentity, ItemState> collection,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink, _) = CreateOneTwoThree();

        Item<ItemIdentity, ItemState> four = TestUtil.Item(number: 4, name: "four", score: 40);
        List<ItemChange<int, ItemIdentity, ItemState>> changes = [];
        IListener listener = collection.ItemChangesStream.Listen(changes.Add);

        editsStreamSink.Send(Set(four));
        listener.Dispose();

        CollectionSnapshot<int, ItemIdentity, ItemState> snapshot = collection.SnapshotCell.Sample();

        using (Assert.Multiple())
        {
            await Assert.That(KeysOf(collection)).IsEquivalentTo(expected: [1, 2, 3, 4], ordering: CollectionOrdering.Matching);
            await Assert.That(ItemOf(snapshot: snapshot, key: 4).Identity).IsSameReferenceAs(four.Identity);
            await Assert.That(ItemOf(snapshot: snapshot, key: 4).State).IsSameReferenceAs(four.State);
            await Assert.That(changes).Count().IsEqualTo(1);
            await Assert.That(changes[0].Added).IsEquivalentTo(expected: [4], ordering: CollectionOrdering.Any);
        }
    }

    /// <summary>
    ///     An item with the identity instance that the store has sets the state. It
    ///     is not structural, and the key keeps its position.
    /// </summary>
    [Test]
    public async Task ASetWithTheSameIdentityInstanceSetsTheState()
    {
        (ReactiveCollection<int, ItemIdentity, ItemState> collection,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink, _) = CreateOneTwoThree();

        ItemIdentity identity = ItemOf(snapshot: collection.SnapshotCell.Sample(), key: 1).Identity;
        ItemState state = new(Name: "uno", Score: 11);
        List<ItemChange<int, ItemIdentity, ItemState>> changes = [];
        int shapes = 0;
        IListener changesListener = collection.ItemChangesStream.Listen(changes.Add);
        IListener shapeListener = collection.ShapeCell.Updates().Listen(_ => shapes++);

        editsStreamSink.Send(Set(new Item<ItemIdentity, ItemState>(identity: identity, state: state)));
        changesListener.Dispose();
        shapeListener.Dispose();

        CollectionSnapshot<int, ItemIdentity, ItemState> snapshot = collection.SnapshotCell.Sample();

        using (Assert.Multiple())
        {
            await Assert.That(ItemOf(snapshot: snapshot, key: 1).Identity).IsSameReferenceAs(identity);
            await Assert.That(ItemOf(snapshot: snapshot, key: 1).State).IsSameReferenceAs(state);
            await Assert.That(KeysOf(collection)).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
            await Assert.That(changes).Count().IsEqualTo(1);
            await Assert.That(changes[0].IsStructural).IsFalse();
            await Assert.That(changes[0].NewStates.Keys).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Any);
            await Assert.That(shapes).IsEqualTo(0);
        }
    }

    /// <summary>
    ///     An identity that is equal by Equals but is a new instance replaces the
    ///     item. The identity map and the state map agree, and the replacement is a
    ///     new arrival.
    /// </summary>
    [Test]
    public async Task ASetWithAnEqualIdentityThatIsANewInstanceReplacesTheItem()
    {
        (ReactiveCollection<int, ItemIdentity, ItemState> collection,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink, _) = CreateOneTwoThree();

        ItemIdentity old = ItemOf(snapshot: collection.SnapshotCell.Sample(), key: 1).Identity;
        Item<ItemIdentity, ItemState> replacement = TestUtil.Item(number: 1, name: "uno", score: 11);
        List<ItemChange<int, ItemIdentity, ItemState>> changes = [];
        IListener listener = collection.ItemChangesStream.Listen(changes.Add);

        editsStreamSink.Send(Set(replacement));
        listener.Dispose();

        CollectionSnapshot<int, ItemIdentity, ItemState> snapshot = collection.SnapshotCell.Sample();

        using (Assert.Multiple())
        {
            await Assert.That(replacement.Identity).IsEqualTo(old);
            await Assert.That(ReferenceEquals(objA: replacement.Identity, objB: old)).IsFalse();
            await Assert.That(snapshot.Identities[1]).IsSameReferenceAs(replacement.Identity);
            await Assert.That(collection.ShapeCell.Sample()[1]).IsSameReferenceAs(replacement.Identity);
            await Assert.That(ItemOf(snapshot: snapshot, key: 1).State).IsSameReferenceAs(replacement.State);
            await Assert.That(snapshot.States.Keys).IsEquivalentTo(expected: snapshot.Identities.Keys, ordering: CollectionOrdering.Any);
            await Assert.That(KeysOf(collection)).IsEquivalentTo(expected: [2, 3, 1], ordering: CollectionOrdering.Matching);
            await Assert.That(changes).Count().IsEqualTo(1);
            await Assert.That(changes[0].Added).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Any);
        }
    }

    /// <summary>
    ///     A state that is equal by Equals but is a new instance is written. A
    ///     state whose Equals compares only an id thus keeps each new credit.
    /// </summary>
    [Test]
    public async Task ASetWritesAStateThatIsEqualButANewInstance()
    {
        (ReactiveCollection<int, ItemIdentity, ItemState> collection,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink, _) = CreateOneTwoThree();

        Item<ItemIdentity, ItemState> before = ItemOf(snapshot: collection.SnapshotCell.Sample(), key: 2);
        ItemState equal = before.State with { };
        Cell<Maybe<ItemState>> stateCell = collection.StateCell(2);
        List<ItemState> states = [];
        IListener listener = stateCell.Updates().Listen(state => states.Add(state.Match(onSome: static s => s, onNone: static () => throw new InvalidOperationException())));

        editsStreamSink.Send(Set(new Item<ItemIdentity, ItemState>(identity: before.Identity, state: equal)));
        listener.Dispose();

        StreamSink<CollectionEdit<int, ItemIdentity, Account>> accountsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, Account>>();

        ItemIdentity accountIdentity = new(Number: 7, Code: "C7");

        ReactiveCollection<int, ItemIdentity, Account> accounts =
            ReactiveCollection<int, ItemIdentity, Account>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: [new Item<ItemIdentity, Account>(identity: accountIdentity, state: new Account(id: 7, credit: 10))],
                accountsStreamSink);

        Cell<int> creditCell = accounts.Fold(select: static (_, account) => account.Credit, zero: 0, add: static (a, b) => a + b, subtract: static (a, b) => a - b);
        IListener creditListener = creditCell.Listen(static _ => { });

        accountsStreamSink.Send(
            CollectionEdit<int, ItemIdentity, Account>.Set(
                new Item<ItemIdentity, Account>(identity: accountIdentity, state: new Account(id: 7, credit: 25))));

        creditListener.Dispose();

        using (Assert.Multiple())
        {
            await Assert.That(equal).IsEqualTo(before.State);
            await Assert.That(ItemOf(snapshot: collection.SnapshotCell.Sample(), key: 2).State).IsSameReferenceAs(equal);
            await Assert.That(states).Count().IsEqualTo(1);
            await Assert.That(states[0]).IsSameReferenceAs(equal);
            await Assert.That(accounts.SnapshotCell.Sample().States.TryGetState(key: 7, state: out Account? account) ? account.Credit : -1).IsEqualTo(25);
            await Assert.That(creditCell.Sample()).IsEqualTo(25);
        }
    }

    /// <summary>The same identity and the same state instance change nothing.</summary>
    [Test]
    public async Task ASetOfTheSameStateInstanceChangesNothing()
    {
        (ReactiveCollection<int, ItemIdentity, ItemState> collection,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink, _) = CreateOneTwoThree();

        CollectionSnapshot<int, ItemIdentity, ItemState> before = collection.SnapshotCell.Sample();
        int changes = 0;
        IListener listener = collection.ItemChangesStream.Listen(_ => changes++);

        editsStreamSink.Send(Set(ItemOf(snapshot: before, key: 1), ItemOf(snapshot: before, key: 3)));
        listener.Dispose();

        using (Assert.Multiple())
        {
            await Assert.That(changes).IsEqualTo(0);
            await Assert.That(collection.SnapshotCell.Sample()).IsSameReferenceAs(before);
        }
    }

    /// <summary>
    ///     A SetContents adds the new keys, sets the states of the keys that it has, and
    ///     removes each key that it does not name.
    /// </summary>
    [Test]
    public async Task ASetContentsAddsSetsAndRemoves()
    {
        (ReactiveCollection<int, ItemIdentity, ItemState> collection,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink, _) = CreateOneTwoThree();

        CollectionSnapshot<int, ItemIdentity, ItemState> before = collection.SnapshotCell.Sample();
        Item<ItemIdentity, ItemState> one = new(identity: ItemOf(snapshot: before, key: 1).Identity, state: new ItemState(Name: "uno", Score: 11));
        Item<ItemIdentity, ItemState> four = TestUtil.Item(number: 4, name: "four", score: 40);
        List<ItemChange<int, ItemIdentity, ItemState>> changes = [];
        IListener listener = collection.ItemChangesStream.Listen(changes.Add);

        editsStreamSink.Send(SetContents(four, ItemOf(snapshot: before, key: 3), one));
        listener.Dispose();

        CollectionSnapshot<int, ItemIdentity, ItemState> after = collection.SnapshotCell.Sample();

        using (Assert.Multiple())
        {
            await Assert.That(KeysOf(collection)).IsEquivalentTo(expected: [1, 3, 4], ordering: CollectionOrdering.Matching);
            await Assert.That(ItemOf(snapshot: after, key: 1).State).IsSameReferenceAs(one.State);
            await Assert.That(ItemOf(snapshot: after, key: 3)).IsEqualTo(ItemOf(snapshot: before, key: 3));
            await Assert.That(ItemOf(snapshot: after, key: 4).Identity).IsSameReferenceAs(four.Identity);
            await Assert.That(after.States.Keys).IsEquivalentTo(expected: [1, 3, 4], ordering: CollectionOrdering.Any);
            await Assert.That(changes).Count().IsEqualTo(1);
            await Assert.That(changes[0].Added).IsEquivalentTo(expected: [4], ordering: CollectionOrdering.Any);
            await Assert.That(changes[0].Removed).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Any);
            await Assert.That(changes[0].NewStates.Keys).IsEquivalentTo(expected: [1, 4], ordering: CollectionOrdering.Any);
        }
    }

    /// <summary>A SetContents of the items that the store has changes nothing.</summary>
    [Test]
    public async Task ASetContentsOfTheItemsThatAreThereChangesNothing()
    {
        (ReactiveCollection<int, ItemIdentity, ItemState> collection,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink, _) = CreateOneTwoThree();

        CollectionSnapshot<int, ItemIdentity, ItemState> before = collection.SnapshotCell.Sample();
        int changes = 0;
        IListener listener = collection.ItemChangesStream.Listen(_ => changes++);

        // New items with the same two parts, in a different sequence.
        editsStreamSink.Send(
            SetContents(
                [
                    .. ShuffledKeys.Select(key =>
                        new Item<ItemIdentity, ItemState>(
                            identity: before.Identities[key],
                            state: ItemOf(snapshot: before, key: key).State))
                ]));

        listener.Dispose();

        using (Assert.Multiple())
        {
            await Assert.That(changes).IsEqualTo(0);
            await Assert.That(collection.SnapshotCell.Sample()).IsSameReferenceAs(before);
            await Assert.That(KeysOf(collection)).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
        }
    }

    /// <summary>An empty SetContents removes each key.</summary>
    [Test]
    public async Task AnEmptySetContentsRemovesEachKey()
    {
        (ReactiveCollection<int, ItemIdentity, ItemState> collection,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink, _) = CreateOneTwoThree();

        editsStreamSink.Send(SetContents());

        await Assert.That(collection.SnapshotCell.Sample().Count).IsEqualTo(0);
    }

    /// <summary>
    ///     A pair of edits that name one key in one transaction. The first edit goes
    ///     to the first stream, and the second edit to the second stream.
    /// </summary>
    private static (CollectionEdit<int, ItemIdentity, ItemState> First, CollectionEdit<int, ItemIdentity, ItemState> Second)
        ConflictOf(string name, CollectionSnapshot<int, ItemIdentity, ItemState> before)
    {
        Item<ItemIdentity, ItemState> one = ItemOf(snapshot: before, key: 1);
        Item<ItemIdentity, ItemState> two = ItemOf(snapshot: before, key: 2);
        Item<ItemIdentity, ItemState> newOne = new(identity: one.Identity, state: new ItemState(Name: "uno", Score: 11));
        Item<ItemIdentity, ItemState> four = TestUtil.Item(number: 4, name: "four", score: 40);

        return name switch
        {
            "Set and Set" => (Set(newOne), Set(one)),
            "Set and Add" => (Set(four), TestUtil.Add(four)),
            "Set and Update" => (Set(one), TestUtil.Score(key: 1, score: 12)),
            "Set and Remove" => (Set(newOne), TestUtil.Remove(1)),
            "SetContents and Set of a named key" => (SetContents(one, two), Set(newOne)),
            "SetContents and Set of a key that it removes" => (SetContents(two), Set(one)),
            "SetContents and Update of a named key" => (SetContents(one, two), TestUtil.Score(key: 1, score: 12)),
            "SetContents and Update of a key that it removes" => (SetContents(two), TestUtil.Score(key: 1, score: 12)),
            "SetContents and a replacement of a key that it removes" =>
                (SetContents(two), TestUtil.Remove(1).CombineWith(TestUtil.Add(TestUtil.Item(number: 1, name: "uno", score: 11)))),
            "SetContents and SetContents" => (SetContents(one), SetContents(two)),
            "Set and Set in one edit" => (Set(newOne, one), CollectionEdit<int, ItemIdentity, ItemState>.Empty),
            _ => throw new ArgumentOutOfRangeException(paramName: nameof(name), actualValue: name, message: null)
        };
    }

    /// <summary>
    ///     Two edits that name one key in one transaction throw, from one stream or
    ///     from two. The transaction then changes nothing.
    /// </summary>
    [Test]
    [Arguments("Set and Set")]
    [Arguments("Set and Add")]
    [Arguments("Set and Update")]
    [Arguments("Set and Remove")]
    [Arguments("SetContents and Set of a named key")]
    [Arguments("SetContents and Set of a key that it removes")]
    [Arguments("SetContents and Update of a named key")]
    [Arguments("SetContents and Update of a key that it removes")]
    [Arguments("SetContents and a replacement of a key that it removes")]
    [Arguments("SetContents and SetContents")]
    [Arguments("Set and Set in one edit")]
    public async Task TwoEditsThatNameOneKeyInOneTransactionThrow(string name)
    {
        (ReactiveCollection<int, ItemIdentity, ItemState> collection,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> firstStreamSink,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> secondStreamSink) = CreateOneTwoThree();

        CollectionSnapshot<int, ItemIdentity, ItemState> before = collection.SnapshotCell.Sample();

        (CollectionEdit<int, ItemIdentity, ItemState> first, CollectionEdit<int, ItemIdentity, ItemState> second) =
            ConflictOf(name: name, before: before);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    firstStreamSink.Send(first);
                    secondStreamSink.Send(second);
                }))
            .Throws<InvalidOperationException>();

        await Assert.That(() => firstStreamSink.Send(first.CombineWith(second))).Throws<InvalidOperationException>();

        await Assert.That(collection.SnapshotCell.Sample()).IsSameReferenceAs(before);
    }

    /// <summary>
    ///     A removal of a key that a SetContents does not name agrees with the SetContents, and
    ///     an add of a new key does not name a key of the store. Each new key arrives
    ///     in the sequence of the streams.
    /// </summary>
    [Test]
    public async Task ASetContentsWithARemovalAndAnAddInOneTransactionKeepsEach()
    {
        (ReactiveCollection<int, ItemIdentity, ItemState> collection,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> firstStreamSink,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> secondStreamSink) = CreateOneTwoThree();

        CollectionSnapshot<int, ItemIdentity, ItemState> before = collection.SnapshotCell.Sample();

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(SetContents(TestUtil.Item(number: 5, name: "five", score: 50), ItemOf(snapshot: before, key: 3)));
            secondStreamSink.Send(TestUtil.Remove(2).CombineWith(TestUtil.Add(TestUtil.Item(number: 4, name: "four", score: 40))));
        });

        await Assert.That(KeysOf(collection)).IsEquivalentTo(expected: [3, 5, 4], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A Set and an add in one transaction arrive in the sequence of the streams,
    ///     as two adds do.
    /// </summary>
    [Test]
    public async Task ASetAndAnAddInOneTransactionArriveInTheSequenceOfTheStreams()
    {
        (ReactiveCollection<int, ItemIdentity, ItemState> collection,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> firstStreamSink,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> secondStreamSink) = CreateOneTwoThree();

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(Set(TestUtil.Item(number: 5, name: "five", score: 50), TestUtil.Item(number: 1, name: "uno", score: 11)));
            secondStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 4, name: "four", score: 40)));
        });

        await Assert.That(KeysOf(collection)).IsEquivalentTo(expected: [2, 3, 5, 1, 4], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A transaction that fails after a Set and a SetContents keeps the committed
    ///     collection, and a later Set works.
    /// </summary>
    [Test]
    public async Task AFailedTransactionKeepsTheCommittedCollection()
    {
        (ReactiveCollection<int, ItemIdentity, ItemState> collection,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> firstStreamSink,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> secondStreamSink) = CreateOneTwoThree();

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(static (_, state) => -state.Score);
        IListener listener = sorted.KeysCell.Listen(static _ => { });
        CollectionSnapshot<int, ItemIdentity, ItemState> before = collection.SnapshotCell.Sample();

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    firstStreamSink.Send(Set(TestUtil.Item(number: 4, name: "four", score: 40)));
                    secondStreamSink.Send(SetContents(TestUtil.Item(number: 1, name: "uno", score: 11)));
                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        List<int> keysAfterTheFailure = KeysOf(collection);
        List<int> sortedAfterTheFailure = KeysOf(sorted);
        firstStreamSink.Send(Set(TestUtil.Item(number: 4, name: "four", score: 40)));
        listener.Dispose();

        using (Assert.Multiple())
        {
            await Assert.That(keysAfterTheFailure).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
            await Assert.That(sortedAfterTheFailure).IsEquivalentTo(expected: [3, 2, 1], ordering: CollectionOrdering.Matching);
            await Assert.That(ItemOf(snapshot: collection.SnapshotCell.Sample(), key: 1).State).IsSameReferenceAs(ItemOf(snapshot: before, key: 1).State);
            await Assert.That(KeysOf(collection)).IsEquivalentTo(expected: [1, 2, 3, 4], ordering: CollectionOrdering.Matching);
            await Assert.That(KeysOf(sorted)).IsEquivalentTo(expected: [4, 3, 2, 1], ordering: CollectionOrdering.Matching);
        }
    }

    /// <summary>A stream of items and a stream of full contents, through their lifts.</summary>
    [Test]
    public async Task FromSetsAndFromContentsLiftTheirStreams()
    {
        StreamSink<Item<ItemIdentity, ItemState>> itemsStreamSink = Stream.CreateSink<Item<ItemIdentity, ItemState>>();

        StreamSink<IReadOnlyCollection<Item<ItemIdentity, ItemState>>> contentsStreamSink =
            Stream.CreateSink<IReadOnlyCollection<Item<ItemIdentity, ItemState>>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 10)],
                CollectionEdit<int, ItemIdentity, ItemState>.FromSets(itemsStreamSink),
                CollectionEdit<int, ItemIdentity, ItemState>.FromContents(contentsStreamSink));

        Item<ItemIdentity, ItemState> one = ItemOf(snapshot: collection.SnapshotCell.Sample(), key: 1);
        Item<ItemIdentity, ItemState> newOne = new(identity: one.Identity, state: new ItemState(Name: "uno", Score: 11));

        itemsStreamSink.Send(TestUtil.Item(number: 2, name: "two", score: 20));
        itemsStreamSink.Send(newOne);
        List<int> keysAfterTheSets = KeysOf(collection);
        ItemState stateAfterTheSets = ItemOf(snapshot: collection.SnapshotCell.Sample(), key: 1).State;

        contentsStreamSink.Send([TestUtil.Item(number: 3, name: "three", score: 30), newOne]);

        using (Assert.Multiple())
        {
            await Assert.That(keysAfterTheSets).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
            await Assert.That(stateAfterTheSets).IsSameReferenceAs(newOne.State);
            await Assert.That(KeysOf(collection)).IsEquivalentTo(expected: [1, 3], ordering: CollectionOrdering.Matching);
        }
    }

    /// <summary>
    ///     A filter and a sort below the root follow each Set and SetContents, those that
    ///     exist before the edits and those that come after them.
    /// </summary>
    [Test]
    public async Task AFilterAndASortBelowFollow()
    {
        (ReactiveCollection<int, ItemIdentity, ItemState> collection,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink, _) = CreateOneTwoThree();

        ReactiveCollection<int, ItemIdentity, ItemState> filtered = collection.Filter(static (_, state) => state.Score >= 20);
        ReactiveCollection<int, ItemIdentity, ItemState> sorted = filtered.SortBy(static (_, state) => -state.Score);
        Cell<Maybe<ItemState>> sortedStateCell = sorted.StateCell(1);
        IListener listener = sorted.KeysCell.Listen(static _ => { });
        IListener stateListener = sortedStateCell.Listen(static _ => { });
        CollectionSnapshot<int, ItemIdentity, ItemState> before = collection.SnapshotCell.Sample();

        // Key 1 enters the filter, and key 4 arrives.
        editsStreamSink.Send(
            Set(
                new Item<ItemIdentity, ItemState>(identity: before.Identities[1], state: new ItemState(Name: "uno", Score: 35)),
                TestUtil.Item(number: 4, name: "four", score: 25)));

        List<int> sortedAfterTheSet = KeysOf(sorted);
        int scoreAfterTheSet = sortedStateCell.Sample().Match(onSome: static s => s.Score, onNone: static () => -1);

        // Key 3 leaves, key 2 gets a new identity, and key 1 leaves the filter.
        editsStreamSink.Send(
            SetContents(
                TestUtil.Item(number: 2, name: "dos", score: 20),
                new Item<ItemIdentity, ItemState>(identity: before.Identities[1], state: new ItemState(Name: "uno", Score: 5)),
                ItemOf(snapshot: collection.SnapshotCell.Sample(), key: 4)));

        listener.Dispose();
        stateListener.Dispose();

        ReactiveCollection<int, ItemIdentity, ItemState> newSorted =
            collection.Filter(static (_, state) => state.Score >= 20).SortBy(static (_, state) => -state.Score);

        using (Assert.Multiple())
        {
            await Assert.That(sortedAfterTheSet).IsEquivalentTo(expected: [1, 3, 4, 2], ordering: CollectionOrdering.Matching);
            await Assert.That(scoreAfterTheSet).IsEqualTo(35);
            await Assert.That(KeysOf(sorted)).IsEquivalentTo(expected: [4, 2], ordering: CollectionOrdering.Matching);
            await Assert.That(KeysOf(newSorted)).IsEquivalentTo(expected: [4, 2], ordering: CollectionOrdering.Matching);
            await Assert.That(sortedStateCell.Sample().Match(onSome: static _ => true, onNone: static () => false)).IsFalse();
            await Assert.That(sorted.SnapshotCell.Sample().Identities[2].Code).IsEqualTo("C2");
            await Assert.That(ItemOf(snapshot: sorted.SnapshotCell.Sample(), key: 2).State.Name).IsEqualTo("dos");
        }
    }

    /// <summary>
    ///     Under a key comparer that ignores case, a set of a state in a different
    ///     spelling keeps the spelling of the store, as an update does. A new
    ///     identity in a different spelling replaces the item, as a removal and an
    ///     add do, and the new item keeps its own spelling.
    /// </summary>
    [Test]
    public async Task ASetInAnotherSpellingKeepsTheSpellingRulesOfTheStore()
    {
        StreamSink<CollectionEdit<string, NamedIdentity, NamedState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, NamedIdentity, NamedState>>();

        NamedIdentity abc = new("ABC");

        ReactiveCollection<string, NamedIdentity, NamedState> collection =
            ReactiveCollection<string, NamedIdentity, NamedState>.Create(
                keySelector: static identity => identity.Name,
                keyEqualityComparer: StringComparer.OrdinalIgnoreCase,
                initialItems:
                [
                    new Item<NamedIdentity, NamedState>(identity: abc, state: new NamedState(1)),
                    new Item<NamedIdentity, NamedState>(identity: new NamedIdentity("DEF"), state: new NamedState(2))
                ],
                editsStreamSink);

        List<string> changedKeys = [];
        IListener listener = collection.ItemChangesStream.Listen(change => changedKeys.AddRange(change.ChangedKeys));

        // The same identity instance: a state.
        editsStreamSink.Send(
            CollectionEdit<string, NamedIdentity, NamedState>.Set(
                new Item<NamedIdentity, NamedState>(identity: abc, state: new NamedState(3))));

        // A new identity in another spelling: a replacement.
        editsStreamSink.Send(
            CollectionEdit<string, NamedIdentity, NamedState>.Set(
                new Item<NamedIdentity, NamedState>(identity: new NamedIdentity("def"), state: new NamedState(4))));

        listener.Dispose();

        CollectionSnapshot<string, NamedIdentity, NamedState> snapshot = collection.SnapshotCell.Sample();

        using (Assert.Multiple())
        {
            await Assert.That(changedKeys)
                .IsEquivalentTo(expected: ["ABC", "def"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);

            await Assert.That(snapshot.States.Keys.OrderBy(keySelector: static key => key, comparer: StringComparer.Ordinal))
                .IsEquivalentTo(expected: ["ABC", "def"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);

            await Assert.That(snapshot.Identities.Keys.OrderBy(keySelector: static key => key, comparer: StringComparer.Ordinal))
                .IsEquivalentTo(expected: ["ABC", "def"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);

            await Assert.That(collection.KeysCell.Sample())
                .IsEquivalentTo(expected: ["ABC", "def"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);
        }
    }

    /// <summary>
    ///     The parts of an edit with sets. A reader of the adds of the edit sees only
    ///     its adds.
    /// </summary>
    [Test]
    public async Task TheAddsOfAnEditWithSetsAreItsAddsAlone()
    {
        Item<ItemIdentity, ItemState> four = TestUtil.Item(number: 4, name: "four", score: 40);

        CollectionEdit<int, ItemIdentity, ItemState> edit =
            Set(TestUtil.Item(number: 1, name: "one", score: 10)).CombineWith(TestUtil.Add(four));

        using (Assert.Multiple())
        {
            await Assert.That(Set(four).Adds).IsEmpty();
            await Assert.That(SetContents(four).Adds).IsEmpty();
            await Assert.That(edit.Adds).IsEquivalentTo(expected: [four], ordering: CollectionOrdering.Matching);
            await Assert.That(edit.Adds.Count).IsEqualTo(1);
        }
    }

    /// <summary>
    ///     The operations that a sort below the root gives, and the identities that
    ///     an identity cell of key 1 gives, for one edit.
    /// </summary>
    private static (List<string> Operations, int IdentityFirings, List<int> Keys, ItemIdentity Identity) Observe(
        CollectionEdit<int, ItemIdentity, ItemState> edit,
        ItemIdentity identity)
    {
        (ReactiveCollection<int, ItemIdentity, ItemState> collection,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink, _) =
            Create(
                new Item<ItemIdentity, ItemState>(identity: identity, state: new ItemState(Name: "one", Score: 10)),
                TestUtil.Item(number: 2, name: "two", score: 20),
                TestUtil.Item(number: 3, name: "three", score: 30));

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(static (_, state) => state.Score);
        Cell<Maybe<ItemIdentity>> identityCell = collection.IdentityCell(1);
        List<string> operations = [];
        int identityFirings = 0;

        IListener operationsListener =
            sorted.KeyChangesStream.Listen(change =>
                operations.AddRange(change.Operations.Select(static operation => operation.GetType().Name.Split('`')[0])));

        IListener identityListener = identityCell.Updates().Listen(_ => identityFirings++);

        editsStreamSink.Send(edit);
        operationsListener.Dispose();
        identityListener.Dispose();

        return (operations, identityFirings, KeysOf(collection), collection.SnapshotCell.Sample().Identities[1]);
    }

    /// <summary>
    ///     With a comparer of the identities, a new identity instance that the
    ///     comparer finds equal is the same item. The collection keeps the identity
    ///     that it has, with its arrival, and sets the state. A sort below gives an
    ///     update and no removal or insert.
    /// </summary>
    [Test]
    public async Task ASetWithAnIdentityComparerKeepsTheIdentityAndTheArrival()
    {
        ItemIdentity stored = new(Number: 1, Code: "C1");
        ItemState state = new(Name: "uno", Score: 10);

        (List<string> operations, int identityFirings, List<int> keys, ItemIdentity identity) =
            Observe(
                edit: CollectionEdit<int, ItemIdentity, ItemState>.Set(
                    identityComparer: EqualityComparer<ItemIdentity>.Default,
                    items: [new Item<ItemIdentity, ItemState>(identity: new ItemIdentity(Number: 1, Code: "C1"), state: state)]),
                identity: stored);

        using (Assert.Multiple())
        {
            await Assert.That(identity).IsSameReferenceAs(stored);
            await Assert.That(keys).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
            await Assert.That(operations).IsEquivalentTo(expected: ["ViewUpdate"], ordering: CollectionOrdering.Matching);
            await Assert.That(identityFirings).IsEqualTo(0);
        }
    }

    /// <summary>
    ///     With no comparer, the same new identity instance replaces the item. With
    ///     a comparer that finds the new identity different, it also replaces the
    ///     item. A sort below gives a removal and an insert.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASetWithANewIdentityThatIsNotTheSameReplacesTheItem(bool withComparer)
    {
        ItemIdentity stored = new(Number: 1, Code: "C1");

        // Without the comparer, the identity is equal by Equals. With the comparer, it is not.
        ItemIdentity fresh = new(Number: 1, Code: withComparer ? "X1" : "C1");
        Item<ItemIdentity, ItemState> item = new(identity: fresh, state: new ItemState(Name: "uno", Score: 10));

        (List<string> operations, int identityFirings, List<int> keys, ItemIdentity identity) =
            Observe(
                edit: withComparer
                    ? CollectionEdit<int, ItemIdentity, ItemState>.Set(identityComparer: EqualityComparer<ItemIdentity>.Default, items: [item])
                    : CollectionEdit<int, ItemIdentity, ItemState>.Set(item),
                identity: stored);

        using (Assert.Multiple())
        {
            await Assert.That(identity).IsSameReferenceAs(fresh);
            await Assert.That(keys).IsEquivalentTo(expected: [2, 3, 1], ordering: CollectionOrdering.Matching);
            await Assert.That(operations).IsEquivalentTo(expected: ["ViewRemove", "ViewInsert"], ordering: CollectionOrdering.Any);
            await Assert.That(identityFirings).IsEqualTo(1);
        }
    }

    /// <summary>
    ///     A refresh through FromContents with a comparer, where each identity and
    ///     each state is a new instance with the same values, keeps each identity
    ///     and each arrival, and writes each state. FromSets with a comparer does the
    ///     same for one item.
    /// </summary>
    [Test]
    public async Task FromSetsAndFromContentsWithAComparerKeepEachIdentity()
    {
        StreamSink<Item<ItemIdentity, ItemState>> itemsStreamSink = Stream.CreateSink<Item<ItemIdentity, ItemState>>();

        StreamSink<IReadOnlyCollection<Item<ItemIdentity, ItemState>>> contentsStreamSink =
            Stream.CreateSink<IReadOnlyCollection<Item<ItemIdentity, ItemState>>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems:
                [
                    TestUtil.Item(number: 1, name: "one", score: 10),
                    TestUtil.Item(number: 2, name: "two", score: 20),
                    TestUtil.Item(number: 3, name: "three", score: 30)
                ],
                CollectionEdit<int, ItemIdentity, ItemState>.FromSets(identityComparer: EqualityComparer<ItemIdentity>.Default, itemsStream: itemsStreamSink),
                CollectionEdit<int, ItemIdentity, ItemState>.FromContents(identityComparer: EqualityComparer<ItemIdentity>.Default, contentsStream: contentsStreamSink));

        CollectionSnapshot<int, ItemIdentity, ItemState> before = collection.SnapshotCell.Sample();
        int structuralChanges = 0;
        IListener listener = collection.ItemChangesStream.Listen(change => structuralChanges += change.IsStructural ? 1 : 0);

        contentsStreamSink.Send([TestUtil.Item(number: 3, name: "three", score: 30), TestUtil.Item(number: 1, name: "one", score: 10), TestUtil.Item(number: 2, name: "two", score: 20)]);
        Item<ItemIdentity, ItemState> two = TestUtil.Item(number: 2, name: "dos", score: 20);
        itemsStreamSink.Send(two);
        listener.Dispose();

        CollectionSnapshot<int, ItemIdentity, ItemState> after = collection.SnapshotCell.Sample();

        using (Assert.Multiple())
        {
            await Assert.That(structuralChanges).IsEqualTo(0);
            await Assert.That(KeysOf(collection)).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);

            foreach (int key in new[] { 1, 2, 3 })
            {
                await Assert.That(after.Identities[key]).IsSameReferenceAs(before.Identities[key]);
            }

            await Assert.That(ItemOf(snapshot: after, key: 2).State).IsSameReferenceAs(two.State);
            await Assert.That(ReferenceEquals(objA: ItemOf(snapshot: after, key: 1).State, objB: ItemOf(snapshot: before, key: 1).State)).IsFalse();
        }
    }

    /// <summary>
    ///     Sends one edit with an item of each kind to a new collection of keys 1,
    ///     2, and 3: a new state for the identity instance that the store has, a new
    ///     instance of an identity that the store has, and a new key. The edit does
    ///     not name key 3.
    /// </summary>
    /// <returns>The item changes and then each item of the collection, as text.</returns>
    private static List<string> ResultOf(
        Func<IReadOnlyList<Item<ItemIdentity, ItemState>>, CollectionEdit<int, ItemIdentity, ItemState>> makeEdit)
    {
        (ReactiveCollection<int, ItemIdentity, ItemState> collection,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink, _) = CreateOneTwoThree();

        CollectionSnapshot<int, ItemIdentity, ItemState> before = collection.SnapshotCell.Sample();
        List<string> result = [];

        IListener listener =
            collection.ItemChangesStream.Listen(change =>
                result.Add(
                    $"added {string.Join(separator: ",", values: change.Added.OrderBy(static key => key))}, "
                    + $"removed {string.Join(separator: ",", values: change.Removed.OrderBy(static key => key))}, "
                    + $"states {string.Join(separator: ",", values: change.NewStates.Keys.OrderBy(static key => key))}"));

        editsStreamSink.Send(
            makeEdit(
                [
                    new Item<ItemIdentity, ItemState>(identity: before.Identities[1], state: new ItemState(Name: "uno", Score: 11)),
                    TestUtil.Item(number: 2, name: "dos", score: 20),
                    TestUtil.Item(number: 4, name: "four", score: 40)
                ]));

        listener.Dispose();

        CollectionSnapshot<int, ItemIdentity, ItemState> after = collection.SnapshotCell.Sample();

        result.AddRange(
            KeysOf(collection)
                .Select(key =>
                {
                    Item<ItemIdentity, ItemState> item = ItemOf(snapshot: after, key: key);
                    bool kept = key <= 3 && ReferenceEquals(objA: before.Identities[key], objB: item.Identity);

                    return $"{key}: {item.Identity}, {item.State}, identity kept {kept}";
                }));

        return result;
    }

    /// <summary>
    ///     A list given to Set has the result that the same items have in the params
    ///     form, with and without a comparer. It sets the items, and it keeps key 3,
    ///     which it does not name.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASetOfAListHasTheResultOfTheParamsForm(bool withComparer)
    {
        List<string> ofTheList =
            ResultOf(items =>
            {
                List<Item<ItemIdentity, ItemState>> list = [.. items];

                return withComparer
                    ? CollectionEdit<int, ItemIdentity, ItemState>.Set(identityComparer: EqualityComparer<ItemIdentity>.Default, items: list)
                    : CollectionEdit<int, ItemIdentity, ItemState>.Set(list);
            });

        List<string> ofTheArray =
            ResultOf(items =>
            {
                Item<ItemIdentity, ItemState>[] array = [.. items];

                return withComparer
                    ? CollectionEdit<int, ItemIdentity, ItemState>.Set(identityComparer: EqualityComparer<ItemIdentity>.Default, items: array)
                    : CollectionEdit<int, ItemIdentity, ItemState>.Set(array);
            });

        using (Assert.Multiple())
        {
            await Assert.That(ofTheList).IsEquivalentTo(expected: ofTheArray, ordering: CollectionOrdering.Matching);
            await Assert.That(ofTheList.Count).IsEqualTo(5);
            await Assert.That(ofTheList.Exists(static line => line.StartsWith(value: "3: ", comparisonType: StringComparison.Ordinal))).IsTrue();

            // The comparer finds the new instance of identity 2 equal, and the collection keeps its identity.
            await Assert.That(ofTheList.Exists(line => line.StartsWith(value: "2: ", comparisonType: StringComparison.Ordinal) && line.EndsWith(value: $"identity kept {withComparer}", comparisonType: StringComparison.Ordinal))).IsTrue();
        }
    }

    /// <summary>An empty list given to Set changes nothing, with and without a comparer.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASetOfAnEmptyListChangesNothing(bool withComparer)
    {
        (ReactiveCollection<int, ItemIdentity, ItemState> collection,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink, _) = CreateOneTwoThree();

        CollectionSnapshot<int, ItemIdentity, ItemState> before = collection.SnapshotCell.Sample();
        // Not an array, so the call takes an overload with a collection.
        IReadOnlyCollection<Item<ItemIdentity, ItemState>> empty = [];
        int changes = 0;
        IListener listener = collection.ItemChangesStream.Listen(_ => changes++);

        editsStreamSink.Send(
            withComparer
                ? CollectionEdit<int, ItemIdentity, ItemState>.Set(identityComparer: EqualityComparer<ItemIdentity>.Default, items: empty)
                : CollectionEdit<int, ItemIdentity, ItemState>.Set(empty));

        listener.Dispose();

        using (Assert.Multiple())
        {
            await Assert.That(changes).IsEqualTo(0);
            await Assert.That(collection.SnapshotCell.Sample()).IsSameReferenceAs(before);
        }
    }

    /// <summary>The forms of Set that take a collection throw for each null argument.</summary>
    [Test]
    public async Task ASetOfACollectionThrowsForANullArgument()
    {
        // Not an array, so the call takes an overload with a collection.
        IReadOnlyCollection<Item<ItemIdentity, ItemState>> items = [];

        ArgumentNullException? noItems =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(static () => CollectionEdit<int, ItemIdentity, ItemState>.Set(items: (IReadOnlyCollection<Item<ItemIdentity, ItemState>>)null!))
                .ThrowsExactly<ArgumentNullException>();

        ArgumentNullException? noItemsWithAComparer =
            await Assert.That(
                    static () => CollectionEdit<int, ItemIdentity, ItemState>.Set(
                        identityComparer: EqualityComparer<ItemIdentity>.Default,
                        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                        items: (IReadOnlyCollection<Item<ItemIdentity, ItemState>>)null!))
                .ThrowsExactly<ArgumentNullException>();

        ArgumentNullException? noComparer =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(() => CollectionEdit<int, ItemIdentity, ItemState>.Set(identityComparer: null!, items: items))
                .ThrowsExactly<ArgumentNullException>();

        using (Assert.Multiple())
        {
            await Assert.That(noItems?.ParamName).IsEqualTo("items");
            await Assert.That(noItemsWithAComparer?.ParamName).IsEqualTo("items");
            await Assert.That(noComparer?.ParamName).IsEqualTo("identityComparer");
        }
    }
}
