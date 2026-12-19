using System;
using System.Collections.Generic;
using System.Linq;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using JetBrains.Annotations;
using SodaFlow.Collections;

namespace SodaFlow.Benchmarks;

/// <summary>
///     What a reset of a view costs with a cell on many keys, for a change of page
///     and a change of predicate.
/// </summary>
/// <remarks>
///     <para>
///         A reset names no key. Thus, the router of the per-key cells of the view
///         visits each key with a cell. When the keys of the two sides of the reset
///         are fewer, it walks those keys. Only a key on one of the two sides can
///         change.
///     </para>
///     <para>
///         The cells are on keys in the view and out of it. Their number is
///         <see cref="CellsPerViewKey" /> times the keys of one side. With
///         one, the cells are on one side only, which is the usual case: a cell for
///         each row in view. With two, the cells are on the keys of the two sides.
///         With more, some cells are on keys that the reset cannot change, as the
///         cells of rows that left a page before a collection.
///     </para>
///     <para>
///         The page holds fifty keys of a sorted collection, and it alternates between
///         the first page and the second. The filter holds a tenth of the collection,
///         and it alternates between two tenths that share no key. That is two
///         thousand changes, more than the stage lists, thus each change is a reset.
///     </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net472)]
[SimpleJob(RuntimeMoniker.Net10_0)]
// Not sealed, and not private to this file: BenchmarkDotNet derives from this and finds it by
// reflection. See BindableValueBenchmarks.
// ReSharper disable once ClassCanBeSealed.Global
// ReSharper disable once MemberCanBeFileLocal
public class ViewResetRoutingBenchmarks
{
    private const int ItemCount = 10_000;

    private const int PageSize = 50;

    /// <summary>The number of different remainders of the filter, thus a side holds this fraction of the collection.</summary>
    private const int FilterSteps = 10;

    private int filterCount;

    private int pageCount;

    // Populated fully in the setup. Built small here, thus the fields never have to be nullable.
    private ResetShape filter = ResetShape.Empty;

    private ResetShape page = ResetShape.Empty;

    /// <summary>How many cells there are, as a multiple of the keys of one side.</summary>
    [Params(1, 2, 4, 10)]
    public int CellsPerViewKey { get; [UsedImplicitly] set; }

    /// <summary>Builds the two shapes.</summary>
    [GlobalSetup]
    public void Setup()
    {
        // The pages are in the order of the score, and the seed scores each item with its own number.
        // Thus, page p holds the keys from 50 p to 50 p + 49.
        this.page = ResetShape.BuildPage(cellKeys: Enumerable.Range(start: 0, count: this.CellsPerViewKey * PageSize));

        // The filter holds the keys whose remainder by ten is the criteria.
        this.filter = ResetShape.BuildFilter(
            cellKeys: Enumerable.Range(start: 0, count: ItemCount)
                .Where(key => key % FilterSteps < this.CellsPerViewKey));
    }

    /// <summary>Releases the listeners that hold the two graphs up.</summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        this.page.Release();
        this.filter.Release();
    }

    /// <summary>A change of page, from the first page to the second or back.</summary>
    [Benchmark(Description = "turn the page")]
    public void TurnPage() => this.page.Send(PageSize * (++this.pageCount % 2));

    /// <summary>A change of predicate that replaces each key of the filter.</summary>
    [Benchmark(Description = "switch the filter")]
    public void SwitchFilter() => this.filter.Send(++this.filterCount % 2);

    /// <summary>A view with a criteria cell and a cell with a listener on each of some keys.</summary>
    private sealed class ResetShape
    {
        private readonly CellSink<int> criteria;
        private readonly IReadOnlyList<IListener> listeners;

        private ResetShape(CellSink<int> criteria, IReadOnlyList<IListener> listeners)
        {
            this.criteria = criteria;
            this.listeners = listeners;
        }

        internal static ResetShape Empty { get; } = new(criteria: Cell.CreateSink(0), listeners: []);

        internal void Send(int value) => this.criteria.Send(value);

        internal void Release()
        {
            foreach (IListener listener in this.listeners)
            {
                listener.Dispose();
            }
        }

        internal static ResetShape BuildPage(IEnumerable<int> cellKeys) =>
            Build(
                view: static (collection, criteria) =>
                    collection
                        .SortBy(static (_, state) => state.Score)
                        .Slice(offsetCell: criteria, limitCell: Cell.Constant(PageSize)),
                cellKeys: cellKeys);

        internal static ResetShape BuildFilter(IEnumerable<int> cellKeys) =>
            Build(
                view: static (collection, criteria) =>
                    collection.Filter(
                        criteriaCell: criteria,
                        predicate: static (remainder, _, state) => state.Score % FilterSteps == remainder),
                cellKeys: cellKeys);

        private static ResetShape Build(
            Func<ReactiveCollection<int, ItemIdentity, ItemState>, Cell<int>, ReactiveCollection<int, ItemIdentity, ItemState>> view,
            IEnumerable<int> cellKeys)
        {
            List<Item<ItemIdentity, ItemState>> items = new(ItemCount);

            for (int number = 0; number < ItemCount; number++)
            {
                items.Add(
                    new Item<ItemIdentity, ItemState>(
                        identity: ItemSeed.Identity(number),
                        state: ItemSeed.State(number)));
            }

            return Transaction.Run(() =>
            {
                ReactiveCollection<int, ItemIdentity, ItemState> collection =
                    ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                        keySelector: static identity => identity.Number,
                        initialItems: items,
                        Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>());

                CellSink<int> criteria = Cell.CreateSink(0);
                ReactiveCollection<int, ItemIdentity, ItemState> built = view(arg1: collection, arg2: criteria);

                List<IListener> listeners =
                [
                    .. cellKeys.Select(key =>
                        built.StateCell(key)
                            .Updates()
                            .Listen(static _ =>
                            {
                            })),
                    built.KeyChangesStream.Listen(static _ =>
                    {
                    })
                ];

                return new ResetShape(criteria: criteria, listeners: listeners);
            });
        }
    }
}

/// <summary>What a reset that only changes the order costs with a cell on many keys.</summary>
/// <remarks>
///     The order of a sort alternates between two directions of one sort value.
///     Thus, the stage reads its set from the other end and reports a reset. The
///     reset holds the same keys with the same values, thus no cell gets a value.
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net472)]
[SimpleJob(RuntimeMoniker.Net10_0)]
// Not sealed, and not private to this file: BenchmarkDotNet derives from this and finds it by
// reflection. See BindableValueBenchmarks.
// ReSharper disable once ClassCanBeSealed.Global
// ReSharper disable once MemberCanBeFileLocal
public class ViewReorderRoutingBenchmarks
{
    private const int ItemCount = 10_000;

    /// <summary>
    ///     One delegate for the two directions, because the stage reverses only when the
    ///     two orders hold the same selector instance.
    /// </summary>
    private static readonly Func<ItemIdentity, ItemState, int> ByScore = static (_, state) => state.Score;

    private static readonly KeyOrder<int, ItemIdentity, ItemState> Ascending =
        KeyOrder<int, ItemIdentity, ItemState>.By(selector: ByScore, sortComparer: Comparer<int>.Default, isDescending: false);

    private static readonly KeyOrder<int, ItemIdentity, ItemState> Descending =
        KeyOrder<int, ItemIdentity, ItemState>.By(selector: ByScore, sortComparer: Comparer<int>.Default, isDescending: true);

    private int directionCount;

    private List<IListener> listeners = [];

    private CellSink<KeyOrder<int, ItemIdentity, ItemState>> order = Cell.CreateSink(Ascending);

    /// <summary>How many keys have a cell with a listener.</summary>
    [Params(0, 100, 1_000, 10_000)]
    public int CellCount { get; [UsedImplicitly] set; }

    /// <summary>Builds the sorted view and the cells.</summary>
    [GlobalSetup]
    public void Setup()
    {
        List<Item<ItemIdentity, ItemState>> items = new(ItemCount);

        for (int number = 0; number < ItemCount; number++)
        {
            items.Add(new Item<ItemIdentity, ItemState>(identity: ItemSeed.Identity(number), state: ItemSeed.State(number)));
        }

        (this.order, this.listeners) = Transaction.Run(() =>
        {
            ReactiveCollection<int, ItemIdentity, ItemState> collection =
                ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                    keySelector: static identity => identity.Number,
                    initialItems: items,
                    Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>());

            CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCell = Cell.CreateSink(Ascending);
            ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(orderCell);

            List<IListener> cellListeners =
            [
                .. ItemSeed.ObservedKeys(itemCount: ItemCount, observerCount: this.CellCount)
                    .Select(key =>
                        sorted.StateCell(key)
                            .Updates()
                            .Listen(static _ =>
                            {
                            })),
                sorted.KeyChangesStream.Listen(static _ =>
                {
                })
            ];

            return (orderCell, cellListeners);
        });
    }

    /// <summary>Releases the listeners that hold the graph up.</summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        foreach (IListener listener in this.listeners)
        {
            listener.Dispose();
        }
    }

    /// <summary>A change of direction on the same sort value.</summary>
    [Benchmark(Description = "toggle the direction")]
    public void ToggleDirection() => this.order.Send(++this.directionCount % 2 == 0 ? Ascending : Descending);
}
