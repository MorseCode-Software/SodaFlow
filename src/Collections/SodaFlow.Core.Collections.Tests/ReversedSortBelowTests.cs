using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     A sort that reverses its order reads its set from the end, and it reads no sort
///     value. These tests hold that a filter and a fold below that sort also do no
///     work for each key.
/// </summary>
/// <remarks>
///     A reverse sends values equal to the ones before. Thus, a test of values cannot
///     find the work. These tests count the calls of the selector of the sort, or of
///     the select of the fold, and also check the values.
/// </remarks>
public sealed class ReversedSortBelowTests
{
    private const int ItemCount = 10;

    // A predicate change of more keys than this limit builds the filter again. See
    // CollectionViewUtility.GetMaxNumberOfOperations.
    private const int ItemCountForARebuild = 2100;

    /// <summary>
    ///     A filter below a sort that reverses puts its members in the new order, and
    ///     reads no sort value.
    /// </summary>
    [Test]
    public async Task AFilterBelowASortThatReversesReadsNoSortValue()
    {
        using Graph graph = Graph.Build(itemCount: ItemCount, predicate: static (_, state) => state.Score % 2 == 0);

        int calls = graph.CountSelectorCalls(graph.Reverse);

        await Assert.That(graph.LastChange.ReordersOnly)
            .IsTrue()
            .Because("the change must be a reorder alone, or this test proves nothing");

        await Assert.That(calls).IsEqualTo(0);
        await Assert.That(graph.FilteredKeys()).IsEquivalentTo(expected: [8, 6, 4, 2, 0], ordering: CollectionOrdering.Matching);

        calls = graph.CountSelectorCalls(graph.Reverse);

        await Assert.That(calls).IsEqualTo(0);
        await Assert.That(graph.FilteredKeys()).IsEquivalentTo(expected: [0, 2, 4, 6, 8], ordering: CollectionOrdering.Matching);

        // An edit after a reverse goes into the reversed set at its place.
        graph.Reverse();
        graph.Edit(TestUtil.Score(key: 3, score: 12));

        await Assert.That(graph.FilteredKeys()).IsEquivalentTo(expected: [3, 8, 6, 4, 2, 0], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A new predicate after a reverse builds the filter again from the set of the
    ///     sort, which reads its set from the end. The build reads no sort value.
    /// </summary>
    [Test]
    public async Task ARebuildOfAFilterBelowAReversedSortReadsNoSortValue()
    {
        using Graph graph = Graph.Build(itemCount: ItemCountForARebuild, predicate: static (_, state) => state.Score % 2 == 0);

        graph.Reverse();

        CellSink<Func<ItemIdentity, ItemState, bool>> predicateCellSink = graph.PredicateCellSink;
        int calls = graph.CountSelectorCalls(() => predicateCellSink.Send(static (_, state) => state.Score % 2 == 1));

        await Assert.That(calls).IsEqualTo(0);

        await Assert.That(graph.FilteredKeys())
            .IsEquivalentTo(
                expected: Enumerable.Range(start: 0, count: ItemCountForARebuild).Where(static n => n % 2 == 1).Reverse(),
                ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A fold below a sort that reverses reads no item, because the reverse changes
    ///     no member and no state. The item stream of the sort still reports the reverse.
    /// </summary>
    [Test]
    public async Task AFoldBelowASortThatReversesReadsNoItem()
    {
        using Graph graph = Graph.Build(itemCount: ItemCount, predicate: static (_, _) => true);

        // One element, thus the selects can count in it without a capture of a local that changes.
        int[] selects = [0];
        List<ItemChange<int, ItemIdentity, ItemState>> itemChanges = [];

        Cell<int> totalCell =
            CollectionFoldUtility.FoldImpl(
                collection: graph.Sorted,
                select: (_, state) =>
                {
                    Interlocked.Increment(ref selects[0]);

                    return state.Score;
                },
                zero: 0,
                add: static (a, b) => a + b,
                subtract: static (a, b) => a - b);

        Cell<int> filteredTotalCell =
            CollectionFoldUtility.FoldImpl(
                collection: graph.Filtered,
                select: (_, state) =>
                {
                    Interlocked.Increment(ref selects[0]);

                    return state.Score;
                },
                zero: 0,
                add: static (a, b) => a + b,
                subtract: static (a, b) => a - b);

        using IListener totalListener = totalCell.Listen(static _ => { });
        using IListener filteredTotalListener = filteredTotalCell.Listen(static _ => { });
        using IListener itemChangesListener = graph.Sorted.ItemChangesStream.Listen(itemChanges.Add);

        await Assert.That(totalCell.Sample()).IsEqualTo(45);

        Volatile.Write(location: ref selects[0], value: 0);
        graph.Reverse();

        await Assert.That(Volatile.Read(ref selects[0])).IsEqualTo(0);
        await Assert.That(totalCell.Sample()).IsEqualTo(45);
        await Assert.That(filteredTotalCell.Sample()).IsEqualTo(45);

        await Assert.That(itemChanges.Count).IsEqualTo(1);
        await Assert.That(itemChanges[0].IsReset).IsTrue();

        // An edit still reaches the two folds.
        graph.Edit(TestUtil.Score(key: 3, score: 13));

        await Assert.That(totalCell.Sample()).IsEqualTo(55);
        await Assert.That(filteredTotalCell.Sample()).IsEqualTo(55);
    }

    /// <summary>
    ///     The same for the fold of identities, which reads only a change that adds or
    ///     removes a key, or a reset.
    /// </summary>
    [Test]
    public async Task AFoldOfIdentitiesBelowASortThatReversesReadsNoItem()
    {
        using Graph graph = Graph.Build(itemCount: ItemCount, predicate: static (_, _) => true);

        // One element, thus the selects can count in it without a capture of a local that changes.
        int[] selects = [0];

        Cell<int> countCell =
            CollectionFoldUtility.FoldByIdentityImpl(
                collection: graph.Sorted,
                select: _ =>
                {
                    Interlocked.Increment(ref selects[0]);

                    return 1;
                },
                zero: 0,
                add: static (a, b) => a + b,
                subtract: static (a, b) => a - b);

        using IListener countListener = countCell.Listen(static _ => { });

        await Assert.That(countCell.Sample()).IsEqualTo(ItemCount);

        Volatile.Write(location: ref selects[0], value: 0);
        graph.Reverse();

        await Assert.That(Volatile.Read(ref selects[0])).IsEqualTo(0);
        await Assert.That(countCell.Sample()).IsEqualTo(ItemCount);
    }

    /// <summary>A root, a sort by score, and a filter below the sort.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what the graph holds, which IDisposable does not.
    private sealed class Graph : IDisposable
    {
        private readonly KeyOrder<int, ItemIdentity, ItemState> ascending;
        private readonly KeyOrder<int, ItemIdentity, ItemState> descending;
        private readonly List<CollectionViewChange<int, ItemIdentity, ItemState>> changes;
        private readonly StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editStreamSink;
        private readonly IListener listener;
        private readonly CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink;
        private int selectorCalls;
        private bool isDescending;

        private Graph(int itemCount, Func<ItemIdentity, ItemState, bool> predicate)
        {
            // One selector for the two directions, because the stage reverses only when the two
            // orders hold the same selector instance.
            Func<ItemIdentity, ItemState, int> byScore =
                (_, state) =>
                {
                    Interlocked.Increment(ref this.selectorCalls);

                    return state.Score;
                };

            this.ascending =
                KeyOrder<int, ItemIdentity, ItemState>.By(selector: byScore, sortComparer: Comparer<int>.Default, isDescending: false);

            this.descending =
                KeyOrder<int, ItemIdentity, ItemState>.By(selector: byScore, sortComparer: Comparer<int>.Default, isDescending: true);

            this.orderCellSink = Cell.CreateSink(this.ascending);
            this.PredicateCellSink = Cell.CreateSink(predicate);
            this.editStreamSink = Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

            ReactiveCollection<int, ItemIdentity, ItemState> root =
                ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                    keySelector: TestUtil.KeyOf,
                    keyEqualityComparer: EqualityComparer<int>.Default,
                    initialItems:
                    [
                        .. Enumerable.Range(start: 0, count: itemCount)
                            .Select(static number => TestUtil.Item(number: number, name: "n" + number, score: number))
                    ],
                    this.editStreamSink);

            this.Sorted = CollectionViewUtility.SortByImpl(upstream: root, orderCell: this.orderCellSink);
            this.Filtered = CollectionViewUtility.FilterImpl(upstream: this.Sorted, predicateCell: this.PredicateCellSink);
            this.changes = [];
            this.listener = this.Sorted.KeyChangesStream.Listen(this.changes.Add);
            _ = this.FilteredKeys();
        }

        internal ReactiveCollection<int, ItemIdentity, ItemState> Sorted { get; }

        internal ReactiveCollection<int, ItemIdentity, ItemState> Filtered { get; }

        internal CellSink<Func<ItemIdentity, ItemState, bool>> PredicateCellSink { get; }

        // ReSharper disable once UseIndexFromEndExpression - net472 has no System.Index.
        internal CollectionViewChange<int, ItemIdentity, ItemState> LastChange => this.changes[this.changes.Count - 1];

        public void Dispose() => this.listener.Dispose();

        internal static Graph Build(int itemCount, Func<ItemIdentity, ItemState, bool> predicate) =>
            new(itemCount: itemCount, predicate: predicate);

        /// <summary>Sends the order of the sort in the other direction.</summary>
        internal void Reverse()
        {
            this.isDescending = !this.isDescending;
            this.orderCellSink.Send(this.isDescending ? this.descending : this.ascending);
        }

        internal void Edit(CollectionEdit<int, ItemIdentity, ItemState> edit) => this.editStreamSink.Send(edit);

        /// <summary>The keys of the filter, in its order.</summary>
        internal List<int> FilteredKeys() => [.. Transaction.Run(this.Filtered.KeysCell.Sample)];

        /// <summary>The number of calls of the selector of the sort while <paramref name="change" /> runs.</summary>
        internal int CountSelectorCalls(Action change)
        {
            Volatile.Write(location: ref this.selectorCalls, value: 0);
            change();
            _ = this.FilteredKeys();

            return Volatile.Read(ref this.selectorCalls);
        }
    }
}
