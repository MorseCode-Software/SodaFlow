using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     The router of a view visits only the keys that a reset can change. A cell on
///     another key adds no work to the reset.
/// </summary>
/// <remarks>
///     A visit of a key that has no change sends no value. Thus, a test of values
///     cannot find a visit. These tests count the calls of the key comparer. Each
///     visit tests the scopes of the two sides for its key, and that test reads the
///     key comparer. Two graphs that are different only in their number of cells
///     must thus give the same count.
/// </remarks>
public sealed class ViewResetRoutingTests
{
    private const int ItemCount = 10;

    /// <summary>
    ///     One selector for the two directions, because the stage reverses only when
    ///     the two orders hold the same selector instance.
    /// </summary>
    private static readonly Func<ItemIdentity, ItemState, int> ByScore = static (_, state) => state.Score;

    private static readonly KeyOrder<int, ItemIdentity, ItemState> Ascending =
        KeyOrder<int, ItemIdentity, ItemState>.By(selector: ByScore, sortComparer: Comparer<int>.Default, isDescending: false);

    private static readonly KeyOrder<int, ItemIdentity, ItemState> Descending =
        KeyOrder<int, ItemIdentity, ItemState>.By(selector: ByScore, sortComparer: Comparer<int>.Default, isDescending: true);

    private static readonly CellProjection<ItemState, int> Score =
        new(onPresent: static state => state.Score, onAbsent: static () => -1);

    /// <summary>A reset that only changes the order visits no key, thus a cell on each key costs nothing.</summary>
    [Test]
    public async Task AReorderVisitsNoKey()
    {
        CellSink<KeyOrder<int, ItemIdentity, ItemState>> fewOrder = Cell.CreateSink(Ascending);
        CellSink<KeyOrder<int, ItemIdentity, ItemState>> allOrder = Cell.CreateSink(Ascending);

        using Shape few = Shape.Build(
            view: root => CollectionViewUtility.SortByImpl(upstream: root, orderCell: fewOrder),
            cellKeys: [0]);

        using Shape all = Shape.Build(
            view: root => CollectionViewUtility.SortByImpl(upstream: root, orderCell: allOrder),
            cellKeys: Enumerable.Range(start: 0, count: ItemCount));

        int fewCalls = few.CountCalls(() => fewOrder.Send(Descending));
        int allCalls = all.CountCalls(() => allOrder.Send(Descending));

        // The change must be a reset that only changes the order, or this test proves nothing.
        await Assert.That(all.LastChange.IsReset).IsTrue();
        await Assert.That(all.LastChange.ReordersOnly).IsTrue();
        await Assert.That(all.LastChange.Keys.First()).IsEqualTo(ItemCount - 1);

        await Assert.That(allCalls).IsEqualTo(fewCalls);

        foreach (KeyValuePair<int, Cell<int>> pair in all.Cells)
        {
            await Assert.That(pair.Value.Sample()).IsEqualTo(pair.Key);
        }
    }

    /// <summary>
    ///     A view with a cell on each of some keys, and a count of the calls of its key
    ///     comparer.
    /// </summary>
    private sealed class Shape : IDisposable
    {
        private readonly List<CollectionViewChange<int, ItemIdentity, ItemState>> changes;
        private readonly CountingKeyComparer comparer;
        private readonly IListener listener;

        private Shape(
            CountingKeyComparer comparer,
            List<CollectionViewChange<int, ItemIdentity, ItemState>> changes,
            IListener listener,
            IReadOnlyDictionary<int, Cell<int>> cells)
        {
            this.comparer = comparer;
            this.changes = changes;
            this.listener = listener;
            this.Cells = cells;
        }

        internal IReadOnlyDictionary<int, Cell<int>> Cells { get; }

        internal CollectionViewChange<int, ItemIdentity, ItemState> LastChange => this.changes[this.changes.Count - 1];

        public void Dispose() => this.listener.Dispose();

        /// <summary>
        ///     Builds the view and samples each cell, thus the lazy seed of each cell
        ///     runs before a count.
        /// </summary>
        internal static Shape Build(
            Func<ReactiveCollection<int, ItemIdentity, ItemState>, ReactiveCollection<int, ItemIdentity, ItemState>> view,
            IEnumerable<int> cellKeys)
        {
            CountingKeyComparer comparer = new();

            ReactiveCollection<int, ItemIdentity, ItemState> built = view(
                ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                    keySelector: TestUtil.KeyOf,
                    keyEqualityComparer: comparer,
                    initialItems:
                    [
                        .. Enumerable.Range(start: 0, count: ItemCount)
                            .Select(static number => TestUtil.Item(number: number, name: "n" + number, score: number))
                    ],
                    Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>()));

            List<CollectionViewChange<int, ItemIdentity, ItemState>> changes = [];
            IListener listener = built.KeyChangesStream.Listen(changes.Add);

            Dictionary<int, Cell<int>> cells = cellKeys.ToDictionary(
                keySelector: static key => key,
                elementSelector: key =>
                {
                    Cell<int> cell = built.StateCellImpl(key: key, projection: Score);
                    _ = cell.Sample();
                    return cell;
                });

            return new Shape(comparer: comparer, changes: changes, listener: listener, cells: cells);
        }

        /// <summary>The number of calls of the key comparer while <paramref name="change" /> runs.</summary>
        internal int CountCalls(Action change)
        {
            this.comparer.Calls = 0;
            change();

            return this.comparer.Calls;
        }
    }

    private sealed class CountingKeyComparer : IEqualityComparer<int>
    {
        internal int Calls;

        public bool Equals(int x, int y)
        {
            this.Calls++;

            return x == y;
        }

        public int GetHashCode(int obj)
        {
            this.Calls++;

            return obj;
        }
    }
}
