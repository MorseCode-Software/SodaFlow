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
///     The immutable part of an item whose key is a string with a comparer that is
///     not strict.
/// </summary>
internal sealed record NamedIdentity(string Name);

/// <summary>The mutable part of such an item.</summary>
internal sealed record NamedState(int Score);

/// <summary>The same immutable part, with its own key, for the form with no selector.</summary>
// ReSharper disable once InheritdocConsiderUsage - the summary says what this identity is for, and the
// interface's summary does not.
file sealed record SelfNamedIdentity(string Name) : IIdentity<string>
{
    public string Key => this.Name;
}

/// <summary>
///     A collection with its own key equality comparer. Each value with a key in a
///     change must agree with the store about the identity of a key. Without that
///     agreement, a consumer that names an item by the key from the collection
///     does not get the change.
/// </summary>
public sealed class KeyEqualityComparerTests
{
    private static ReactiveCollection<string, NamedIdentity, NamedState> Create(
        Stream<CollectionEdit<string, NamedIdentity, NamedState>> editsStream,
        params Item<NamedIdentity, NamedState>[] initial) =>
        ReactiveCollection<string, NamedIdentity, NamedState>.Create(
            keySelector: static identity => identity.Name,
            keyEqualityComparer: StringComparer.OrdinalIgnoreCase,
            initialItems: initial,
            editsStream);

    private static Item<NamedIdentity, NamedState> Item(string name, int score) =>
        new(identity: new NamedIdentity(name), state: new NamedState(score));

    private static CollectionEdit<string, NamedIdentity, NamedState> Score(string key, int score) =>
        CollectionEdit<string, NamedIdentity, NamedState>.Update(
            key: key,
            // ReSharper disable once WithExpressionModifiesAllMembers
            transform: state => state with { Score = score });

    /// <summary>
    ///     The form with no selector takes the comparer too, thus an identity that
    ///     holds its own key does not force a strict comparer.
    /// </summary>
    [Test]
    public async Task TheIdentityFormMatchesKeysWithTheGivenComparer()
    {
        StreamSink<CollectionEdit<string, SelfNamedIdentity, NamedState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, SelfNamedIdentity, NamedState>>();

        Item<SelfNamedIdentity, NamedState> initial =
            new(identity: new SelfNamedIdentity("ABC"), state: new NamedState(1));

        ReactiveCollection<string, SelfNamedIdentity, NamedState> collection =
            ReactiveCollection.Create(
                keyEqualityComparer: StringComparer.OrdinalIgnoreCase,
                initialItems: [initial],
                editsStreamSink);

        await Assert.That(collection.SnapshotCell.Sample().ContainsKey("abc")).IsTrue();

        editsStreamSink.Send(
            CollectionEdit<string, SelfNamedIdentity, NamedState>.Update(
                key: "abc",
                // ReSharper disable once WithExpressionModifiesAllMembers
                transform: static state => state with { Score = 2 }));

        await Assert.That(
                collection.SnapshotCell.Sample().States.TryGetState(key: "ABC", state: out NamedState? state)
                    ? state.Score
                    : -1)
            .IsEqualTo(2);
    }

    /// <summary>
    ///     The identity form with a comparer also takes its initial contents from a
    ///     cell. The collection starts from the committed value of the cell, and
    ///     matches its keys with the comparer.
    /// </summary>
    [Test]
    public async Task TheIdentityFormWithAComparerReadsItsInitialEntriesFromACell()
    {
        StreamSink<CollectionEdit<string, SelfNamedIdentity, NamedState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, SelfNamedIdentity, NamedState>>();

        CellSink<IEnumerable<Item<SelfNamedIdentity, NamedState>>> initialItemsCellSink =
            Cell.CreateSink<IEnumerable<Item<SelfNamedIdentity, NamedState>>>(
            [
                new Item<SelfNamedIdentity, NamedState>(
                    identity: new SelfNamedIdentity("ABC"),
                    state: new NamedState(1))
            ]);

        ReactiveCollection<string, SelfNamedIdentity, NamedState> collection =
            ReactiveCollection.Create(
                keyEqualityComparer: StringComparer.OrdinalIgnoreCase,
                initialItems: initialItemsCellSink,
                editsStreamSink);

        await Assert.That(collection.SnapshotCell.Sample().ContainsKey("abc")).IsTrue();

        editsStreamSink.Send(
            CollectionEdit<string, SelfNamedIdentity, NamedState>.Update(
                key: "abc",
                // ReSharper disable once WithExpressionModifiesAllMembers
                transform: static state => state with { Score = 2 }));

        await Assert.That(
                collection.SnapshotCell.Sample().States.TryGetState(key: "ABC", state: out NamedState? state)
                    ? state.Score
                    : -1)
            .IsEqualTo(2);
    }

    /// <summary>
    ///     The cache of per-key cells compares keys as the collection does. Thus, one
    ///     key in two spellings gives one cell on the collection, and one on a view.
    /// </summary>
    [Test]
    public async Task PerKeyCellsAreSharedAcrossSpellingsOfOneKey()
    {
        StreamSink<CollectionEdit<string, NamedIdentity, NamedState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, NamedIdentity, NamedState>>();

        ReactiveCollection<string, NamedIdentity, NamedState> collection =
            Create(editsStream: editsStreamSink, Item(name: "ABC", score: 1));

        ReactiveCollection<string, NamedIdentity, NamedState> view =
            collection.SortBy(static (_, state) => state.Score);

        await Assert.That(collection.StateCell("abc")).IsSameReferenceAs(collection.StateCell("ABC"));
        await Assert.That(collection.IdentityCell("abc")).IsSameReferenceAs(collection.IdentityCell("ABC"));
        await Assert.That(collection.ItemCell("abc")).IsSameReferenceAs(collection.ItemCell("ABC"));
        await Assert.That(view.StateCell("abc")).IsSameReferenceAs(view.StateCell("ABC"));
    }

    /// <summary>The store, which is the base that each other value must agree with.</summary>
    [Test]
    public async Task TheStoreMatchesKeysWithTheGivenComparer()
    {
        StreamSink<CollectionEdit<string, NamedIdentity, NamedState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, NamedIdentity, NamedState>>();

        ReactiveCollection<string, NamedIdentity, NamedState> collection =
            Create(editsStream: editsStreamSink, Item(name: "ABC", score: 1));

        await Assert.That(collection.SnapshotCell.Sample().ContainsKey("abc")).IsTrue();

        editsStreamSink.Send(Score(key: "abc", score: 2));

        await Assert.That(
                collection.SnapshotCell.Sample().States.TryGetState(key: "ABC", state: out NamedState? state)
                    ? state.Score
                    : -1)
            .IsEqualTo(2);
    }

    /// <summary>
    ///     The delta with keys from a root edit. An edit that names a different
    ///     spelling of a key changes that key in the delta. This test finds the key
    ///     with the comparer of the collection, thus it cannot see a spelling.
    ///     <see cref="AnUpdateInAnotherSpellingKeepsTheSpellingOfTheStore" /> and
    ///     <see cref="ARemovalInAnotherSpellingReportsTheSpellingOfTheStore" /> make
    ///     sure that the delta has the spelling in the store.
    /// </summary>
    [Test]
    public async Task ItemChangesMatchKeysWithTheGivenComparer()
    {
        StreamSink<CollectionEdit<string, NamedIdentity, NamedState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, NamedIdentity, NamedState>>();

        ReactiveCollection<string, NamedIdentity, NamedState> collection =
            Create(editsStream: editsStreamSink, Item(name: "ABC", score: 1));

        List<bool> newStatesHasCanonicalKey = [];
        List<bool> removedHasCanonicalKey = [];

        IListener listener =
            collection.ItemChangesStream.Listen(change =>
            {
                newStatesHasCanonicalKey.Add(change.NewStates.ContainsKey("ABC"));
                removedHasCanonicalKey.Add(change.Removed.Contains("ABC"));
            });

        editsStreamSink.Send(Score(key: "abc", score: 2));
        editsStreamSink.Send(CollectionEdit<string, NamedIdentity, NamedState>.Remove("aBc"));

        listener.Dispose();

        await Assert.That(newStatesHasCanonicalKey)
            .IsEquivalentTo(expected: [true, false], ordering: CollectionOrdering.Matching);

        await Assert.That(removedHasCanonicalKey)
            .IsEquivalentTo(expected: [false, true], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     An update that names a key in a different spelling writes the state at the
    ///     spelling in the store. The comparer of the collection cannot see a
    ///     spelling, thus this test compares each key with an ordinal comparer.
    /// </summary>
    /// <remarks>
    ///     Before, the state map, the item change, and the sort view had the spelling
    ///     of the edit. The identity map had the spelling of the arrival, and a new
    ///     build of the same sort also had it.
    /// </remarks>
    [Test]
    public async Task AnUpdateInAnotherSpellingKeepsTheSpellingOfTheStore()
    {
        StreamSink<CollectionEdit<string, NamedIdentity, NamedState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, NamedIdentity, NamedState>>();

        ReactiveCollection<string, NamedIdentity, NamedState> collection =
            Create(editsStream: editsStreamSink, Item(name: "ABC", score: 1), Item(name: "DEF", score: 2));

        ReactiveCollection<string, NamedIdentity, NamedState> view =
            collection.SortBy(static (_, state) => state.Score);

        List<string> changedKeys = [];
        List<string> operationKeys = [];

        IListener changesListener =
            collection.ItemChangesStream.Listen(change => changedKeys.AddRange(change.ChangedKeys));

        IListener operationsListener =
            view.KeyChangesStream.Listen(change =>
                operationKeys.AddRange(change.Operations.Select(static operation => operation.Key)));

        // The new score moves the item to the end of the view.
        editsStreamSink.Send(Score(key: "abc", score: 3));

        changesListener.Dispose();
        operationsListener.Dispose();

        CollectionSnapshot<string, NamedIdentity, NamedState> snapshot = collection.SnapshotCell.Sample();

        await Assert.That(snapshot.States.Keys.OrderBy(keySelector: static key => key, comparer: StringComparer.Ordinal))
            .IsEquivalentTo(expected: ["ABC", "DEF"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);

        await Assert.That(changedKeys)
            .IsEquivalentTo(expected: ["ABC"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);

        await Assert.That(operationKeys)
            .IsEquivalentTo(expected: ["ABC"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);

        await Assert.That(view.KeysCell.Sample())
            .IsEquivalentTo(expected: ["DEF", "ABC"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A removal that names a key in a different spelling reports the spelling in
    ///     the store. The item change and the operations of the collection both have
    ///     that spelling.
    /// </summary>
    [Test]
    public async Task ARemovalInAnotherSpellingReportsTheSpellingOfTheStore()
    {
        StreamSink<CollectionEdit<string, NamedIdentity, NamedState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, NamedIdentity, NamedState>>();

        ReactiveCollection<string, NamedIdentity, NamedState> collection =
            Create(editsStream: editsStreamSink, Item(name: "ABC", score: 1), Item(name: "DEF", score: 2));

        List<string> removedKeys = [];
        List<string> operationKeys = [];

        IListener changesListener = collection.ItemChangesStream.Listen(change => removedKeys.AddRange(change.Removed));

        IListener operationsListener =
            collection.KeyChangesStream.Listen(change =>
                operationKeys.AddRange(change.Operations.Select(static operation => operation.Key)));

        editsStreamSink.Send(CollectionEdit<string, NamedIdentity, NamedState>.Remove("aBc"));

        changesListener.Dispose();
        operationsListener.Dispose();

        await Assert.That(removedKeys)
            .IsEquivalentTo(expected: ["ABC"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);

        await Assert.That(operationKeys)
            .IsEquivalentTo(expected: ["ABC"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     An update of a key that the same edit adds keeps the spelling of the add,
    ///     because that add is the arrival. A removal of the earlier item in a
    ///     different spelling does not change that.
    /// </summary>
    [Test]
    public async Task AnUpdateOfAKeyThatTheEditAddsKeepsTheSpellingOfTheAdd()
    {
        StreamSink<CollectionEdit<string, NamedIdentity, NamedState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, NamedIdentity, NamedState>>();

        ReactiveCollection<string, NamedIdentity, NamedState> collection =
            Create(editsStream: editsStreamSink, Item(name: "ABC", score: 1));

        List<string> changedKeys = [];

        IListener changesListener =
            collection.ItemChangesStream.Listen(change => changedKeys.AddRange(change.ChangedKeys));

        editsStreamSink.Send(
            CollectionEdit<string, NamedIdentity, NamedState>.Add(Item(name: "GHI", score: 4))
                .CombineWith(Score(key: "ghi", score: 5)));

        editsStreamSink.Send(
            CollectionEdit<string, NamedIdentity, NamedState>.Remove("ABC")
                .CombineWith(CollectionEdit<string, NamedIdentity, NamedState>.Add(Item(name: "abc", score: 6)))
                .CombineWith(Score(key: "Abc", score: 7)));

        changesListener.Dispose();

        CollectionSnapshot<string, NamedIdentity, NamedState> snapshot = collection.SnapshotCell.Sample();

        await Assert.That(changedKeys)
            .IsEquivalentTo(expected: ["GHI", "abc"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);

        await Assert.That(snapshot.States.Keys.OrderBy(keySelector: static key => key, comparer: StringComparer.Ordinal))
            .IsEquivalentTo(expected: ["GHI", "abc"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);

        await Assert.That(snapshot.Identities.Keys.OrderBy(keySelector: static key => key, comparer: StringComparer.Ordinal))
            .IsEquivalentTo(expected: ["GHI", "abc"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A removal and an add of one key in different spellings replaces the item.
    ///     The new item keeps the spelling of the add. The removal names the spelling
    ///     of the previous item, which is the spelling that a consumer got with its
    ///     insert. The same score keeps the key at its position in the sort. Thus, the
    ///     slice reports the replacement itself and does not get it from the sort.
    /// </summary>
    /// <remarks>
    ///     Before, the root, each view, and the item change of each view reported the
    ///     removal in the spelling of the add.
    /// </remarks>
    [Test]
    public async Task AReplacementInAnotherSpellingRemovesTheSpellingOfThePreviousItem()
    {
        StreamSink<CollectionEdit<string, NamedIdentity, NamedState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, NamedIdentity, NamedState>>();

        ReactiveCollection<string, NamedIdentity, NamedState> collection =
            Create(
                editsStream: editsStreamSink,
                Item(name: "ABC", score: 1),
                Item(name: "DEF", score: 2),
                Item(name: "GHI", score: 3));

        ReactiveCollection<string, NamedIdentity, NamedState> sorted =
            collection.SortBy(static (_, state) => state.Score);

        ReactiveCollection<string, NamedIdentity, NamedState> slice = sorted.Slice(offset: 0, limit: 2);

        ReactiveCollection<string, NamedIdentity, NamedState>[] collections = [collection, sorted, slice];
        List<string>[] removals = [[], [], []];
        List<string>[] inserts = [[], [], []];
        List<string>[] removedKeys = [[], [], []];
        List<IListener> listeners = [];

        for (int index = 0; index < collections.Length; index++)
        {
            List<string> removed = removals[index];
            List<string> inserted = inserts[index];
            List<string> keys = removedKeys[index];

            listeners.Add(
                collections[index].KeyChangesStream.Listen(change =>
                {
                    removed.AddRange(
                        change.Operations.OfType<ViewRemove<string>>().Select(static operation => operation.Key));

                    inserted.AddRange(
                        change.Operations.OfType<ViewInsert<string>>().Select(static operation => operation.Key));
                }));

            listeners.Add(collections[index].ItemChangesStream.Listen(change => keys.AddRange(change.Removed)));
        }

        editsStreamSink.Send(
            CollectionEdit<string, NamedIdentity, NamedState>.Remove("ABC")
                .CombineWith(CollectionEdit<string, NamedIdentity, NamedState>.Add(Item(name: "abc", score: 1))));

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }

        for (int index = 0; index < collections.Length; index++)
        {
            await Assert.That(removals[index])
                .IsEquivalentTo(expected: ["ABC"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);

            await Assert.That(inserts[index])
                .IsEquivalentTo(expected: ["abc"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);
        }

        // The root reports a replacement as an add alone. A view reports the removal and the
        // insert that it got.
        await Assert.That(removedKeys[0]).IsEmpty();

        await Assert.That(removedKeys[1])
            .IsEquivalentTo(expected: ["ABC"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);

        await Assert.That(removedKeys[2])
            .IsEquivalentTo(expected: ["ABC"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);

        await Assert.That(slice.KeysCell.Sample())
            .IsEquivalentTo(expected: ["abc", "DEF"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A replacement in another spelling that keeps the state instance gives the
    ///     state map the spelling of the add, as each other part of the snapshot.
    /// </summary>
    /// <remarks>
    ///     Before, the write of the same instance changed nothing in the state map,
    ///     and the state map kept the spelling of the previous item. A new state
    ///     instance replaced the key there.
    /// </remarks>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AReplacementInAnotherSpellingGivesTheStateMapTheSpellingOfTheAdd(bool sameState)
    {
        StreamSink<CollectionEdit<string, NamedIdentity, NamedState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, NamedIdentity, NamedState>>();

        NamedState state = new(Score: 1);

        ReactiveCollection<string, NamedIdentity, NamedState> collection =
            Create(
                editsStream: editsStreamSink,
                new Item<NamedIdentity, NamedState>(identity: new NamedIdentity("abc"), state: state),
                Item(name: "DEF", score: 2));

        editsStreamSink.Send(
            CollectionEdit<string, NamedIdentity, NamedState>.Remove("abc")
                .CombineWith(
                    CollectionEdit<string, NamedIdentity, NamedState>.Add(
                        new Item<NamedIdentity, NamedState>(
                            identity: new NamedIdentity("ABC"),
                            state: sameState ? state : new NamedState(Score: 1)))));

        CollectionSnapshot<string, NamedIdentity, NamedState> snapshot = collection.SnapshotCell.Sample();

        using (Assert.Multiple())
        {
            await Assert.That(snapshot.Identities.Keys.OrderBy(keySelector: static key => key, comparer: StringComparer.Ordinal))
                .IsEquivalentTo(expected: ["ABC", "DEF"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);

            await Assert.That(snapshot.States.Pairs.Select(static pair => pair.Key).OrderBy(keySelector: static key => key, comparer: StringComparer.Ordinal))
                .IsEquivalentTo(expected: ["ABC", "DEF"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);

            // The replacement is a new arrival, so its key goes after the keys that stay.
            await Assert.That(collection.KeysCell.Sample())
                .IsEquivalentTo(expected: ["DEF", "ABC"], comparer: StringComparer.Ordinal, ordering: CollectionOrdering.Matching);
        }
    }

    /// <summary>
    ///     The same delta, from a view and not from the collection.
    /// </summary>
    /// <remarks>
    ///     This test reported nothing, and did not report an incorrect key. The
    ///     construction of the root order did not use the comparer of the collection.
    ///     Thus, it did not find a key that an edit named in a different spelling, it
    ///     sent no operation for that key, and a filter removed the empty change
    ///     before a view read it. The store changed, and each view above it became
    ///     incorrect.
    /// </remarks>
    [Test]
    public async Task AViewsItemChangesMatchKeysWithTheGivenComparer()
    {
        StreamSink<CollectionEdit<string, NamedIdentity, NamedState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, NamedIdentity, NamedState>>();

        ReactiveCollection<string, NamedIdentity, NamedState> collection =
            Create(editsStream: editsStreamSink, Item(name: "ABC", score: 1));

        ReactiveCollection<string, NamedIdentity, NamedState> view =
            collection.SortBy(static (_, state) => state.Score);

        List<bool> newStatesHasCanonicalKey = [];

        IListener listener =
            view.ItemChangesStream.Listen(change =>
                newStatesHasCanonicalKey.Add(change.NewStates.ContainsKey("ABC")));

        editsStreamSink.Send(Score(key: "abc", score: 2));

        listener.Dispose();

        await Assert.That(newStatesHasCanonicalKey)
            .IsEquivalentTo(expected: [true], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     The removed keys of an item change from a view, and its
    ///     <see cref="ItemChange{TKey,TIdentity,TState}.WasChanged" />, compare keys
    ///     with the comparer of the collection, as its new states do. Thus, a
    ///     different spelling of a key finds the key.
    /// </summary>
    [Test]
    public async Task AViewsRemovedKeysMatchKeysWithTheGivenComparer()
    {
        StreamSink<CollectionEdit<string, NamedIdentity, NamedState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, NamedIdentity, NamedState>>();

        ReactiveCollection<string, NamedIdentity, NamedState> collection =
            Create(editsStream: editsStreamSink, Item(name: "ABC", score: 1), Item(name: "DEF", score: 2));

        ReactiveCollection<string, NamedIdentity, NamedState> view =
            collection.SortBy(static (_, state) => state.Score);

        List<bool> removedHasOtherSpelling = [];
        List<bool> wasChangedInOtherSpelling = [];

        IListener listener =
            view.ItemChangesStream.Listen(change =>
            {
                removedHasOtherSpelling.Add(change.Removed.Contains("abc"));
                wasChangedInOtherSpelling.Add(change.WasChanged("abc"));
            });

        editsStreamSink.Send(Score(key: "ABC", score: 3));
        editsStreamSink.Send(CollectionEdit<string, NamedIdentity, NamedState>.Remove("ABC"));

        listener.Dispose();

        await Assert.That(removedHasOtherSpelling)
            .IsEquivalentTo(expected: [false, true], ordering: CollectionOrdering.Matching);

        await Assert.That(wasChangedInOtherSpelling)
            .IsEquivalentTo(expected: [true, true], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A projection keeps one object for each key, and it does the same with a
    ///     comparer of the collection. The key of each cache is a key from the view.
    ///     The collection gives the spelling in the store to each key that an edit
    ///     names. Thus, a key from the view always has that spelling. A comparer that
    ///     is more strict than the comparer of the store cannot give an incorrect
    ///     result now. This test holds that rule and does not reproduce a defect.
    /// </summary>
    [Test]
    public async Task AProjectionKeepsOneObjectPerKeyUnderTheGivenComparer()
    {
        StreamSink<CollectionEdit<string, NamedIdentity, NamedState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, NamedIdentity, NamedState>>();

        ReactiveCollection<string, NamedIdentity, NamedState> collection =
            Create(editsStream: editsStreamSink, Item(name: "ABC", score: 1));

        List<string> projected = [];

        MappedItems<string> rows =
            collection.Map(key =>
            {
                projected.Add(key);

                return key;
            });

        await Assert.That(rows.ItemsCell.Sample().Count).IsEqualTo(1);

        // This is a structural edit, thus the view changes and the projection runs again for each
        // key.
        editsStreamSink.Send(CollectionEdit<string, NamedIdentity, NamedState>.Add(Item(name: "DEF", score: 3)));

        await Assert.That(rows.ItemsCell.Sample().Count).IsEqualTo(2);

        // The projection made "ABC" one time and kept it, and only "DEF" is new.
        await Assert.That(projected).IsEquivalentTo(expected: ["ABC", "DEF"], ordering: CollectionOrdering.Matching);

        rows.Dispose();
    }

    /// <summary>
    ///     A cache holds one cell for each key, thus each spelling of a key reads the
    ///     same cell, and that cell gets an edit that names each spelling.
    /// </summary>
    [Test]
    public async Task APerItemCellIsSharedAcrossSpellingsOfOneKey()
    {
        StreamSink<CollectionEdit<string, NamedIdentity, NamedState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, NamedIdentity, NamedState>>();

        ReactiveCollection<string, NamedIdentity, NamedState> collection =
            Create(editsStream: editsStreamSink, Item(name: "ABC", score: 1));

        List<int> scores = [];

        IListener listener =
            collection.StateCell("abc")
                .Listen(state => scores.Add(state.Match(onSome: static s => s.Score, onNone: static () => -1)));

        editsStreamSink.Send(Score(key: "AbC", score: 2));

        listener.Dispose();

        await Assert.That(scores).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A by-identity collection compares its keys with no case. An identity whose
    ///     key changes only in case is a different identity, thus a reset fires its
    ///     identity and its item. The state stays the same instance, thus its cell
    ///     does not fire.
    /// </summary>
    [Test]
    public async Task AResetFiresTheIdentityOfAKeyWhoseIdentityChangesOnlyInCase()
    {
        StreamSink<CollectionEdit<string, SelfNamedIdentity, NamedState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, SelfNamedIdentity, NamedState>>();

        ReactiveCollection<string, SelfNamedIdentity, NamedState> collection =
            ReactiveCollection.Create(
                keyEqualityComparer: StringComparer.OrdinalIgnoreCase,
                initialItems:
                [
                    new Item<SelfNamedIdentity, NamedState>(
                        identity: new SelfNamedIdentity("ABC"),
                        state: new NamedState(1)),
                    new Item<SelfNamedIdentity, NamedState>(
                        identity: new SelfNamedIdentity("DEF"),
                        state: new NamedState(2))
                ],
                editsStreamSink);

        CellSink<KeyOrder<string, SelfNamedIdentity, NamedState>> orderCellSink =
            Cell.CreateSink(KeyOrder<string, SelfNamedIdentity, NamedState>.By(static (_, state) => state.Score));

        ReactiveCollection<string, SelfNamedIdentity, NamedState> page =
            collection.SortBy(orderCellSink).Slice(offsetCell: Cell.Constant(0), limitCell: Cell.Constant(2));

        NamedState sameState =
            collection.SnapshotCell.Sample().States.TryGetState(key: "ABC", state: out NamedState? state)
                ? state
                : throw new InvalidOperationException("The snapshot does not hold the key ABC.");

        List<string> fired = [];

        using IListener identityListener = page.IdentityCell("abc").Updates().Listen(_ => fired.Add("identity"));
        using IListener stateListener = page.StateCell("abc").Updates().Listen(_ => fired.Add("state"));
        using IListener itemListener = page.ItemCell("abc").Updates().Listen(_ => fired.Add("item"));

        Transaction.RunVoid(() =>
        {
            orderCellSink.Send(KeyOrder<string, SelfNamedIdentity, NamedState>.ByDescending(static (_, s) => s.Score));

            editsStreamSink.Send(
                CollectionEdit<string, SelfNamedIdentity, NamedState>.Remove("ABC")
                    .CombineWith(
                        CollectionEdit<string, SelfNamedIdentity, NamedState>.Add(
                            new Item<SelfNamedIdentity, NamedState>(
                                identity: new SelfNamedIdentity("abc"),
                                state: sameState))));
        });

        await Assert.That(fired)
            .IsEquivalentTo(expected: ["identity", "item"], ordering: CollectionOrdering.Any)
            .Because("the key of the identity changes in case, and the state stays the same instance");
    }
}
