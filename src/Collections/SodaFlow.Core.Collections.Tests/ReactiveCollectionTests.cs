using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

public sealed class ReactiveCollectionTests
{
    private static string NameOf(CollectionSnapshot<int, ItemIdentity, ItemState> snapshot, int key) =>
        snapshot.TryGetItem(key: key, item: out Item<ItemIdentity, ItemState>? item)
            ? item.State.Name
            : "?";

    private static string CodeOf(CollectionSnapshot<int, ItemIdentity, ItemState> snapshot, int key) =>
        snapshot.TryGetItem(key: key, item: out Item<ItemIdentity, ItemState>? item)
            ? item.Identity.Code
            : "?";

    private static int ScoreOf(CollectionSnapshot<int, ItemIdentity, ItemState> snapshot, int key) =>
        snapshot.TryGetItem(key: key, item: out Item<ItemIdentity, ItemState>? item)
            ? item.State.Score
            : -1;

    [Test]
    public async Task InitialEntriesAreInTheSnapshot()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems:
                [
                    TestUtil.Item(number: 1, name: "one", score: 10), TestUtil.Item(number: 2, name: "two", score: 20)
                ],
                editsStreamSink);

        CollectionSnapshot<int, ItemIdentity, ItemState> snapshot = collection.SnapshotCell.Sample();

        await Assert.That(snapshot.Count).IsEqualTo(2);
        await Assert.That(NameOf(snapshot: snapshot, key: 1)).IsEqualTo("one");
        await Assert.That(CodeOf(snapshot: snapshot, key: 1)).IsEqualTo("C1");
        await Assert.That(snapshot.ContainsKey(3)).IsFalse();
    }

    [Test]
    public async Task DuplicateKeyInTheInitialEntriesThrows()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        await Assert.That(() =>
                ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                    keySelector: TestUtil.KeyOf,
                    initialItems:
                    [
                        TestUtil.Item(number: 1, name: "one", score: 10),
                        TestUtil.Item(number: 1, name: "again", score: 20)
                    ],
                    editsStreamSink))
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task AddAndRemoveMoveTheShapeCellAndAnUpdateDoesNot()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 10)],
                editsStreamSink);

        List<int> shapes = [];
        List<int> snapshots = [];
        IListener shapeListener = collection.ShapeCell.Updates().Listen(s => shapes.Add(s.Count));
        IListener snapshotListener = collection.SnapshotCell.Updates().Listen(s => snapshots.Add(s.Count));

        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 2, name: "two", score: 20)));
        editsStreamSink.Send(TestUtil.Score(key: 1, score: 11));
        editsStreamSink.Send(TestUtil.Remove(2));

        shapeListener.Dispose();
        snapshotListener.Dispose();

        // The update is not structural, thus only the two structural edits come to the shape cell,
        // and the three edits come to the snapshot.
        await Assert.That(shapes).IsEquivalentTo(expected: [2, 1], ordering: CollectionOrdering.Matching);
        await Assert.That(snapshots).IsEquivalentTo(expected: [2, 2, 1], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnEditTouchingNothingFiresNothing()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 10)],
                editsStreamSink);

        List<int> fired = [];
        IListener listener = collection.SnapshotCell.Updates().Listen(s => fired.Add(s.Count));

        // A removal of a key that the collection does not have resolves to no change.
        editsStreamSink.Send(TestUtil.Remove(99));

        listener.Dispose();

        await Assert.That(fired).IsEmpty();
    }

    [Test]
    public async Task AddingAnExistingKeyThrows()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 10)],
                editsStreamSink);

        await Assert.That(() => editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 1, name: "again", score: 20))))
            .Throws<InvalidOperationException>();

        // Only this test holds the collection, and the collection holds the graph that refuses the send.
        GC.KeepAlive(collection);
    }

    [Test]
    public async Task UpdatingAnAbsentKeyThrows()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 10)],
                editsStreamSink);

        await Assert.That(() => editsStreamSink.Send(TestUtil.Score(key: 99, score: 1))).Throws<KeyNotFoundException>();

        // Only this test holds the collection, and the collection holds the graph that refuses the send.
        GC.KeepAlive(collection);
    }

    [Test]
    public async Task RemovingAndReAddingAKeyInOneTransactionIsARekey()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 10)],
                editsStreamSink);

        editsStreamSink.Send(
            TestUtil.Remove(1).CombineWith(TestUtil.Add(TestUtil.Item(number: 1, name: "replacement", score: 99))));

        CollectionSnapshot<int, ItemIdentity, ItemState> snapshot = collection.SnapshotCell.Sample();

        await Assert.That(snapshot.Count).IsEqualTo(1);
        await Assert.That(NameOf(snapshot: snapshot, key: 1)).IsEqualTo("replacement");
    }

    [Test]
    public async Task EditsFromSeparateStreamsInOneTransactionCombineIntoOneChange()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> addsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> updatesStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 10)],
                addsStreamSink,
                updatesStreamSink);

        List<ItemChange<int, ItemIdentity, ItemState>> changes = [];
        IListener listener = collection.ItemChangesStream.Listen(changes.Add);

        Transaction.RunVoid(() =>
        {
            addsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 2, name: "two", score: 20)));
            updatesStreamSink.Send(TestUtil.Score(key: 1, score: 11));
        });

        listener.Dispose();

        await Assert.That(changes.Count).IsEqualTo(1);
        await Assert.That(changes[0].After.Count).IsEqualTo(2);
        await Assert.That(changes[0].Added).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Any);
        await Assert.That(ScoreOf(snapshot: changes[0].After, key: 1)).IsEqualTo(11);
    }

    [Test]
    public async Task TwoTransformsForOneKeyInOneTransactionThrow()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> firstStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> secondStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 10)],
                firstStreamSink,
                secondStreamSink);

        // SodaFlow does not give the sequence of a merge, thus a composition of the two has no
        // result and this code refuses it and does not resolve it.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    firstStreamSink.Send(TestUtil.Score(key: 1, score: 11));
                    secondStreamSink.Send(TestUtil.Score(key: 1, score: 12));
                }))
            .Throws<InvalidOperationException>();

        // Only this test holds the collection, and the collection holds the graph that refuses the send.
        GC.KeepAlive(collection);
    }

    [Test]
    public async Task TwoAddsOfOneNewKeyInOneEditThrow()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 10)],
                editsStreamSink);

        await Assert.That(() =>
                editsStreamSink.Send(
                    TestUtil.Add(
                        TestUtil.Item(number: 2, name: "first", score: 20),
                        TestUtil.Item(number: 2, name: "second", score: 30))))
            .Throws<InvalidOperationException>();

        await Assert.That(collection.SnapshotCell.Sample().Count).IsEqualTo(1);
    }

    // Each add is on a different stream. Thus, the merge of the streams gives the sequence of the
    // two, and SodaFlow does not give that sequence.
    [Test]
    public async Task TwoAddsOfOneNewKeyFromTwoStreamsInOneTransactionThrow()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> firstStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> secondStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 10)],
                firstStreamSink,
                secondStreamSink);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    firstStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 2, name: "first", score: 20)));
                    secondStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 2, name: "second", score: 30)));
                }))
            .Throws<InvalidOperationException>();

        await Assert.That(collection.SnapshotCell.Sample().Count).IsEqualTo(1);
    }

    // A removal and then two adds of a key in the store. The first add takes the key out of the
    // removals. Before, the second add thus found the key in the store and gave "already exists",
    // which is not the cause.
    [Test]
    public async Task ARemovalAndTwoAddsOfOneKeyThrowForTheSecondAdd()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 10)],
                editsStreamSink);

        await Assert.That(() =>
                editsStreamSink.Send(
                    TestUtil.Remove(1)
                        .CombineWith(
                            TestUtil.Add(
                                TestUtil.Item(number: 1, name: "first", score: 20),
                                TestUtil.Item(number: 1, name: "second", score: 30)))))
            .Throws<InvalidOperationException>()
            .WithMessage(
                "Key '1' is added twice in one transaction. Merge order is arbitrary, so the result has no "
                + "defined value. Add each key once.");

        await Assert.That(collection.SnapshotCell.Sample().Count).IsEqualTo(1);
    }

    // A comparer that ignores case makes "c1" and "C1" one key. CombineWith compares the keys of
    // two updates with the default comparer, thus the collection must find the two itself.
    [Test]
    public async Task TwoUpdatesOfOneKeyInTwoSpellingsThrowUnderTheComparerOfTheCollection()
    {
        StreamSink<CollectionEdit<string, ItemIdentity, ItemState>> firstStreamSink =
            Stream.CreateSink<CollectionEdit<string, ItemIdentity, ItemState>>();

        StreamSink<CollectionEdit<string, ItemIdentity, ItemState>> secondStreamSink =
            Stream.CreateSink<CollectionEdit<string, ItemIdentity, ItemState>>();

        ReactiveCollection<string, ItemIdentity, ItemState> collection =
            ReactiveCollection<string, ItemIdentity, ItemState>.Create(
                keySelector: static identity => identity.Code,
                keyEqualityComparer: StringComparer.OrdinalIgnoreCase,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 1)],
                firstStreamSink,
                secondStreamSink);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    firstStreamSink.Send(
                        CollectionEdit<string, ItemIdentity, ItemState>.Update(
                            key: "c1",
                            transform: static state => state with { Score = state.Score + 10 }));

                    secondStreamSink.Send(
                        CollectionEdit<string, ItemIdentity, ItemState>.Update(
                            key: "C1",
                            transform: static state => state with { Score = state.Score * 100 }));
                }))
            .Throws<InvalidOperationException>();

        int score =
            collection.SnapshotCell.Sample().TryGetItem(key: "C1", item: out Item<ItemIdentity, ItemState>? item)
                ? item.State.Score
                : -1;

        await Assert.That(score).IsEqualTo(1);
    }

    // A key that the transaction adds can have one update. The collection finds a second update in
    // a spelling that its comparer makes equal, as it does for a key that it holds.
    [Test]
    public async Task TwoUpdatesOfAKeyThatTheTransactionAddsThrowUnderTheComparerOfTheCollection()
    {
        StreamSink<CollectionEdit<string, ItemIdentity, ItemState>> firstStreamSink =
            Stream.CreateSink<CollectionEdit<string, ItemIdentity, ItemState>>();

        StreamSink<CollectionEdit<string, ItemIdentity, ItemState>> secondStreamSink =
            Stream.CreateSink<CollectionEdit<string, ItemIdentity, ItemState>>();

        ReactiveCollection<string, ItemIdentity, ItemState> collection =
            ReactiveCollection<string, ItemIdentity, ItemState>.Create(
                keySelector: static identity => identity.Code,
                keyEqualityComparer: StringComparer.OrdinalIgnoreCase,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 1)],
                firstStreamSink,
                secondStreamSink);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    firstStreamSink.Send(
                        CollectionEdit<string, ItemIdentity, ItemState>
                            .Add(TestUtil.Item(number: 2, name: "two", score: 2))
                            .CombineWith(
                                CollectionEdit<string, ItemIdentity, ItemState>.Update(
                                    key: "c2",
                                    transform: static state => state with { Score = state.Score + 10 })));

                    secondStreamSink.Send(
                        CollectionEdit<string, ItemIdentity, ItemState>.Update(
                            key: "C2",
                            transform: static state => state with { Score = state.Score * 100 }));
                }))
            .Throws<InvalidOperationException>()
            .WithMessage(
                "Two updates for key 'C2' in one transaction. Merge order is arbitrary, so composing them has no "
                + "defined result. Combine them into a single transform before firing.");

        await Assert.That(collection.SnapshotCell.Sample().Count).IsEqualTo(1);

        // One update of a key that the same edit adds is not two updates.
        firstStreamSink.Send(
            CollectionEdit<string, ItemIdentity, ItemState>
                .Add(TestUtil.Item(number: 2, name: "two", score: 2))
                .CombineWith(
                    CollectionEdit<string, ItemIdentity, ItemState>.Update(
                        key: "c2",
                        transform: static state => state with { Score = state.Score + 10 })));

        int score =
            collection.SnapshotCell.Sample().TryGetItem(key: "C2", item: out Item<ItemIdentity, ItemState>? item)
                ? item.State.Score
                : -1;

        await Assert.That(score).IsEqualTo(12);
    }

    [Test]
    public async Task UpdatingAndRemovingOneKeyInOneTransactionThrows()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 10)],
                editsStreamSink);

        await Assert.That(() => editsStreamSink.Send(TestUtil.Score(key: 1, score: 11).CombineWith(TestUtil.Remove(1))))
            .Throws<InvalidOperationException>();

        // Only this test holds the collection, and the collection holds the graph that refuses the send.
        GC.KeepAlive(collection);
    }

    [Test]
    public async Task AChangeSeparatesMovedFromStillPresent()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems:
                [
                    TestUtil.Item(number: 1, name: "one", score: 10), TestUtil.Item(number: 2, name: "two", score: 20)
                ],
                editsStreamSink);

        List<ItemChange<int, ItemIdentity, ItemState>> changes = [];
        IListener listener = collection.ItemChangesStream.Listen(changes.Add);

        editsStreamSink.Send(TestUtil.Remove(1));

        listener.Dispose();

        ItemChange<int, ItemIdentity, ItemState> change = changes[0];

        // A removal: the change named the key, and the collection does not have it after the
        // change. The two questions are two members here, and the C# wrapper puts them in one
        // nested optional value.
        await Assert.That(change.WasChanged(1)).IsTrue();
        await Assert.That(change.TryGetNewState(key: 1, state: out _)).IsFalse();

        // No change: an observer of this key gets no event.
        await Assert.That(change.WasChanged(2)).IsFalse();
    }

    [Test]
    public async Task CreateTakesTheKeyFromASelfKeyedIdentity()
    {
        StreamSink<CollectionEdit<int, SelfKeyedItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, SelfKeyedItemIdentity, ItemState>>();

        // There is no key selector, because the identity is an IIdentity<int>. The compiler infers
        // TKey from the edit stream and not from the constraint, because type inference does not
        // read a constraint.
        ReactiveCollection<int, SelfKeyedItemIdentity, ItemState> collection =
            ReactiveCollection.Create(
                initialItems:
                [
                    TestUtil.SelfKeyedItem(number: 1, name: "one", score: 10),
                    TestUtil.SelfKeyedItem(number: 2, name: "two", score: 20)
                ],
                editsStreamSink);

        await Assert.That(TestUtil.Keys(collection.KeysCell.Sample()))
            .IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);

        // A subsequent add also uses the derived selector, and not only the initial contents.
        editsStreamSink.Send(
            CollectionEdit<int, SelfKeyedItemIdentity, ItemState>.Add(
                TestUtil.SelfKeyedItem(number: 3, name: "three", score: 30)));

        await Assert.That(TestUtil.Keys(collection.KeysCell.Sample()))
            .IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     The identity form also takes its initial contents from a cell. The
    ///     collection starts from the committed value of the cell, as a hold of a
    ///     sample does. Thus, a send to the cell in the building transaction is
    ///     not in the initial contents, and a send after it is not either.
    /// </summary>
    [Test]
    public async Task TheIdentityFormReadsItsInitialEntriesFromTheCommittedValueOfACell()
    {
        StreamSink<CollectionEdit<int, SelfKeyedItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, SelfKeyedItemIdentity, ItemState>>();

        CellSink<IEnumerable<Item<SelfKeyedItemIdentity, ItemState>>> initialItemsCellSink =
            Cell.CreateSink<IEnumerable<Item<SelfKeyedItemIdentity, ItemState>>>(
                [TestUtil.SelfKeyedItem(number: 1, name: "one", score: 10)]);

        ReactiveCollection<int, SelfKeyedItemIdentity, ItemState> collection =
            Transaction.Run(() =>
            {
                ReactiveCollection<int, SelfKeyedItemIdentity, ItemState> built =
                    ReactiveCollection.Create(initialItemsCell: initialItemsCellSink, editsStreamSink);

                initialItemsCellSink.Send(
                [
                    TestUtil.SelfKeyedItem(number: 1, name: "one", score: 10),
                    TestUtil.SelfKeyedItem(number: 2, name: "two", score: 20)
                ]);

                return built;
            });

        await Assert.That(TestUtil.Keys(collection.KeysCell.Sample()))
            .IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);

        initialItemsCellSink.Send([TestUtil.SelfKeyedItem(number: 9, name: "nine", score: 90)]);

        editsStreamSink.Send(
            CollectionEdit<int, SelfKeyedItemIdentity, ItemState>.Add(
                TestUtil.SelfKeyedItem(number: 3, name: "three", score: 30)));

        await Assert.That(TestUtil.Keys(collection.KeysCell.Sample()))
            .IsEquivalentTo(expected: [1, 3], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AChangeCarriesTheStoreOnBothSidesOfIt()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 10)],
                editsStreamSink);

        List<ItemChange<int, ItemIdentity, ItemState>> changes = [];
        IListener listener = collection.ItemChangesStream.Listen(changes.Add);

        editsStreamSink.Send(TestUtil.Score(key: 1, score: 99));

        listener.Dispose();

        ItemChange<int, ItemIdentity, ItemState> change = changes[0];

        // This is the purpose of the pair: a delta needs no copy of the previous value.
        await Assert.That(change.Before.States.TryGetState(key: 1, state: out ItemState? was)).IsTrue();
        await Assert.That(was).IsNotNull();
#pragma warning disable CS8602 // Dereference of a possibly null reference.
        await Assert.That(was.Score).IsEqualTo(10);
#pragma warning restore CS8602 // Dereference of a possibly null reference.

        await Assert.That(change.After.States.TryGetState(key: 1, state: out ItemState? now)).IsTrue();
        await Assert.That(now).IsNotNull();
#pragma warning disable CS8602 // Dereference of a possibly null reference.
        await Assert.That(now.Score).IsEqualTo(99);
#pragma warning restore CS8602 // Dereference of a possibly null reference.
    }

    [Test]
    public async Task OneChangeStartsWhereTheLastOneEnded()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 10)],
                editsStreamSink);

        List<ItemChange<int, ItemIdentity, ItemState>> changes = [];
        IListener listener = collection.ItemChangesStream.Listen(changes.Add);

        editsStreamSink.Send(TestUtil.Score(key: 1, score: 20));
        editsStreamSink.Send(TestUtil.Score(key: 1, score: 30));

        listener.Dispose();

        await Assert.That(changes.Count).IsEqualTo(2);

        // These are the same reference, and not two objects with equal contents. Thus, a hold on a
        // sequence of changes costs no more than a hold on their After alone.
        await Assert.That(ReferenceEquals(objA: changes[1].Before, objB: changes[0].After)).IsTrue();
    }

    /// <summary>
    ///     A caller can name the argument for the initial contents. Thus, each public
    ///     <c>Create</c> factory of the two classes uses the same name for that
    ///     parameter: <c>initialItems</c> for a sequence, and
    ///     <c>initialItemsCell</c> for a cell.
    /// </summary>
    [Test]
    public async Task EachCreateFactoryNamesItsInitialContentsInitialItemsOrInitialItemsCell()
    {
        MethodInfo[] factories =
        [
            .. typeof(ReactiveCollection<int, ItemIdentity, ItemState>)
                .GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(static method => method.Name == nameof(ReactiveCollection<,,>.Create)),
            .. typeof(ReactiveCollection)
                .GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(static method => method.Name == nameof(ReactiveCollection.Create))
        ];

        ParameterInfo[] parameters =
        [
            .. factories.SelectMany(static method => method.GetParameters())
                .Where(static parameter => IsTypeOfInitialContents(parameter.ParameterType))
        ];

        await Assert.That(factories).IsNotEmpty();
        await Assert.That(parameters.Length).IsEqualTo(factories.Length);
        await Assert.That(parameters.Where(static parameter => parameter.Name != ExpectedName(parameter))).IsEmpty();
        await Assert.That(parameters.Count(static parameter => parameter.Name == "initialItemsCell")).IsEqualTo(4);

        return;

        static string ExpectedName(ParameterInfo parameter) =>
            parameter.ParameterType.GetGenericTypeDefinition() == typeof(Cell<>) ? "initialItemsCell" : "initialItems";
    }

    private static bool IsTypeOfInitialContents(Type type) =>
        type.IsGenericType
        && (type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            || (type.GetGenericTypeDefinition() == typeof(Cell<>)
                && IsTypeOfInitialContents(type.GetGenericArguments()[0])));
}
