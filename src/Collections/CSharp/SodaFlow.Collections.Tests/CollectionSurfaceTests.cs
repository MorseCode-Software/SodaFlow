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
///     Small parts of the surface: a Create that infers its types from three typed
///     streams, the items of a snapshot, the state map as a read-only dictionary,
///     and the count of a collection or a view.
/// </summary>
public sealed class CollectionSurfaceTests
{
    /// <summary>
    ///     The compiler infers the three types of the collection from the selector and
    ///     the three streams. Each stream edits the collection.
    /// </summary>
    [Test]
    public async Task CreateWithTypedStreamsInfersItsTypesAndTakesEachKindOfEdit()
    {
        StreamSink<Item<ItemIdentity, ItemState>> addsStreamSink = Stream.CreateSink<Item<ItemIdentity, ItemState>>();
        StreamSink<int> removesStreamSink = Stream.CreateSink<int>();

        StreamSink<(int Key, Func<ItemState, ItemState> Transform)> updatesStreamSink =
            Stream.CreateSink<(int Key, Func<ItemState, ItemState> Transform)>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection.Create(
                keySelector: static identity => identity.Number,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 10)],
                addsStream: addsStreamSink,
                removesStream: removesStreamSink,
                updatesStream: updatesStreamSink);

        addsStreamSink.Send(TestUtil.Item(number: 2, name: "two", score: 20));
        updatesStreamSink.Send((Key: 1, Transform: static state => state with { Score = 11 }));
        removesStreamSink.Send(2);

        CollectionSnapshot<int, ItemIdentity, ItemState> snapshot = collection.SnapshotCell.Sample();

        await Assert.That(snapshot.Count).IsEqualTo(1);
        await Assert.That(snapshot.States[1].Score).IsEqualTo(11);
    }

    /// <summary>
    ///     The state map is a read-only dictionary: an indexer, TryGetValue, Values,
    ///     and an enumeration. A view answers only for its own keys.
    /// </summary>
    [Test]
    public async Task TheStateMapIsAReadOnlyDictionaryOfItsOwnKeys()
    {
        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create();
        ReactiveCollection<int, ItemIdentity, ItemState> high = collection.Filter(static (_, state) => state.Score >= 20);

        StateMap<int, ItemState> states = collection.SnapshotCell.Sample().States;
        StateMap<int, ItemState> highStates = high.SnapshotCell.Sample().States;

        using (Assert.Multiple())
        {
            await Assert.That(states).IsAssignableTo<IReadOnlyDictionary<int, ItemState>>();
            await Assert.That(states[2].Score).IsEqualTo(20);
            // ReSharper disable once VariableCanBeNotNullable - On .NET, TryGetValue says that its value can be null.
            await Assert.That(states.TryGetValue(key: 3, value: out ItemState? third) ? third.Score : -1).IsEqualTo(30);
            await Assert.That(states.TryGetValue(key: 9, value: out _)).IsFalse();

            await Assert.That(states.Values.Select(static state => state.Score).OrderBy(static value => value))
                .IsEquivalentTo(expected: [10, 20, 30], ordering: CollectionOrdering.Matching);

            await Assert.That(states.Select(static pair => pair.Key).OrderBy(static value => value))
                .IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);

            await Assert.That(highStates.Select(static pair => pair.Key).OrderBy(static value => value))
                .IsEquivalentTo(expected: [2, 3], ordering: CollectionOrdering.Matching);

            await Assert.That(() => highStates[1]).ThrowsExactly<KeyNotFoundException>();
        }
    }

    /// <summary>
    ///     The items of a snapshot give the identity and the state of each key
    ///     together. A view gives only its own keys.
    /// </summary>
    [Test]
    public async Task TheItemsOfASnapshotGiveEachIdentityWithItsState()
    {
        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create();
        ReactiveCollection<int, ItemIdentity, ItemState> high = collection.Filter(static (_, state) => state.Score >= 20);

        List<string> items =
        [
            .. collection.SnapshotCell.Sample()
                .Items.OrderBy(static pair => pair.Key)
                .Select(static pair => $"{pair.Key}:{pair.Value.Identity.Number}:{pair.Value.State.Name}:{pair.Value.State.Score}")
        ];

        List<int> highKeys = [.. high.SnapshotCell.Sample().Items.Select(static pair => pair.Key).OrderBy(static value => value)];

        await Assert.That(items).IsEquivalentTo(expected: ["1:1:one:10", "2:2:two:20", "3:3:three:30"], ordering: CollectionOrdering.Matching);
        await Assert.That(highKeys).IsEquivalentTo(expected: [2, 3], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     The count of a root and of a view. It sends a value only when the number
    ///     changes: a state edit and a new order send nothing.
    /// </summary>
    [Test]
    public async Task TheCountSendsOnlyWhenTheNumberChanges()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStreamSink);

        ReactiveCollection<int, ItemIdentity, ItemState> high =
            collection.Filter(static (_, state) => state.Score >= 20).SortBy(static (_, state) => state.Score);

        Cell<int> countCell = collection.CountCell();
        Cell<int> highCountCell = high.CountCell();
        List<int> counts = [];
        List<int> highCounts = [];
        using IListener countListener = countCell.Updates().Listen(counts.Add);
        using IListener highCountListener = highCountCell.Updates().Listen(highCounts.Add);

        await Assert.That(countCell.Sample()).IsEqualTo(3);
        await Assert.That(highCountCell.Sample()).IsEqualTo(2);

        // A state edit that moves a key in the sort and changes no count.
        editsStreamSink.Send(TestUtil.Score(key: 2, score: 40));
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 4, name: "four", score: 5)));
        editsStreamSink.Send(TestUtil.Score(key: 4, score: 25));
        editsStreamSink.Send(TestUtil.Remove(1));

        await Assert.That(counts).IsEquivalentTo(expected: [4, 3], ordering: CollectionOrdering.Matching);
        await Assert.That(highCounts).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
    }

    private static ReactiveCollection<int, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>>? editsStream = null) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems:
            [
                TestUtil.Item(number: 1, name: "one", score: 10),
                TestUtil.Item(number: 2, name: "two", score: 20),
                TestUtil.Item(number: 3, name: "three", score: 30)
            ],
            editsStream ?? Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>());
}
