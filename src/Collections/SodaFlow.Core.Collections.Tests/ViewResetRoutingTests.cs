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
///     a different key adds no work to the reset.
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

    private const int PageSize = 2;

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
        CellSink<KeyOrder<int, ItemIdentity, ItemState>> fewOrderCellSink = Cell.CreateSink(Ascending);
        CellSink<KeyOrder<int, ItemIdentity, ItemState>> allOrderCellSink = Cell.CreateSink(Ascending);

        using Shape few = Shape.Build(
            view: root => CollectionViewUtility.SortByImpl(upstream: root, orderCell: fewOrderCellSink),
            cellKeys: [0]);

        using Shape all = Shape.Build(
            view: root => CollectionViewUtility.SortByImpl(upstream: root, orderCell: allOrderCellSink),
            cellKeys: Enumerable.Range(start: 0, count: ItemCount));

        int fewCalls = few.CountCalls(() => fewOrderCellSink.Send(Descending));
        int allCalls = all.CountCalls(() => allOrderCellSink.Send(Descending));

        // The change must be a reset that only changes the order, or this test proves nothing.
        await Assert.That(all.LastChange.IsReset).IsTrue();
        await Assert.That(all.LastChange.ReordersOnly).IsTrue();
        await Assert.That(all.LastChange.Keys[0]).IsEqualTo(ItemCount - 1);

        await Assert.That(allCalls).IsEqualTo(fewCalls);

        foreach (KeyValuePair<int, Cell<int>> pair in all.Cells)
        {
            await Assert.That(pair.Value.Sample()).IsEqualTo(pair.Key);
        }
    }

    /// <summary>
    ///     A change of page visits only the keys of the two pages, when the router has
    ///     more keys than that. A cell on a key out of the two pages costs nothing.
    /// </summary>
    [Test]
    public async Task APageChangeVisitsNoKeyOutOfTheTwoPages()
    {
        CellSink<int> fewerOffsetCellSink = Cell.CreateSink(0);
        CellSink<int> allOffsetCellSink = Cell.CreateSink(0);

        // The first page holds keys 0 and 1, and the second page holds keys 2 and 3. The router walks
        // the two sides only when they hold at most half the keys with a cell. Thus, eight cells is
        // the smallest number for which it walks the four keys of the two sides.
        using Shape fewer = Shape.Build(
            view: root => Page(root: root, offsetCell: fewerOffsetCellSink),
            cellKeys: Enumerable.Range(start: 0, count: 4 * PageSize));

        using Shape all = Shape.Build(
            view: root => Page(root: root, offsetCell: allOffsetCellSink),
            cellKeys: Enumerable.Range(start: 0, count: ItemCount));

        int fewerCalls = fewer.CountCalls(() => fewerOffsetCellSink.Send(PageSize));
        int allCalls = all.CountCalls(() => allOffsetCellSink.Send(PageSize));

        // The change must be a reset that changes the members, or this test proves nothing.
        await Assert.That(all.LastChange.IsReset).IsTrue();
        await Assert.That(all.LastChange.ReordersOnly).IsFalse();
        await Assert.That(all.LastChange.Keys.ToList()).IsEquivalentTo([2, 3]);

        await Assert.That(allCalls).IsEqualTo(fewerCalls);

        foreach (KeyValuePair<int, Cell<int>> pair in all.Cells)
        {
            await Assert.That(pair.Value.Sample()).IsEqualTo(pair.Key is 2 or 3 ? pair.Key : -1);
        }
    }

    private static ReactiveCollection<int, ItemIdentity, ItemState> Page(
        ReactiveCollection<int, ItemIdentity, ItemState> root,
        Cell<int> offsetCell) =>
        CollectionViewUtility.SliceImpl(
            upstream: CollectionViewUtility.SortByImpl(upstream: root, orderCell: Cell.Constant(Ascending)),
            offsetCell: offsetCell,
            limitCell: Cell.Constant(PageSize));

    /// <summary>
    ///     A view with a cell on each of some keys, and a count of the calls of its key
    ///     comparer.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what the shape holds, which IDisposable does not.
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

        // ReSharper disable once UseIndexFromEndExpression - net472 has no System.Index.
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
