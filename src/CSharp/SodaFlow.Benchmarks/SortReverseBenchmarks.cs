using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using JetBrains.Annotations;
using SodaFlow.Collections;

namespace SodaFlow.Benchmarks;

/// <summary>
///     What a change of direction on a sort costs, against a change of sort
///     value, and against the reverse of the sorted set by itself.
/// </summary>
/// <remarks>
///     <para>
///         A sort stage that gets an order over the same value in the opposite
///         direction does not sort each key again. It reads the set that it holds
///         from its end, through a view that costs nothing to make, and then it
///         reports a reset. The first arm measures that toggle through the stage.
///         The second arm puts a <c>Take</c> after the sort, which is the shape
///         of a paged screen. The third arm changes the sort value, which rebuilds
///         the stage, and it is the cost that the reverse prevents.
///     </para>
///     <para>
///         Before the view, the stage copied the set into a new sorted set. The
///         fourth arm is that copy, on a set of the same size with the same
///         recipe, and no stage around it. It was 85 percent of the first arm, and
///         it stays here as the figure that the view removed.
///     </para>
///     <para>
///         The listener in the first three arms reads nothing, thus those arms
///         measure the stage and not a consumer. A consumer that reads the full
///         list after the toggle pays a walk of the keys. The view walks them in
///         runs of equal sort values, where the copy walked a plain set. The fifth
///         arm toggles and then reads each key, which is what a bound list does at
///         a reset.
///     </para>
///     <para>
///         An order with more than one level reverses when each level changes
///         direction. The sixth arm toggles each of two levels. Before an order kept
///         its levels, that toggle rebuilt the stage at the cost of the third arm.
///     </para>
///     <para>
///         A filter below the sort holds its members in the order of the sort. At
///         the toggle, it reads those members from their end, as the sort does. The
///         seventh arm toggles a sort with a filter below it that keeps half of the
///         keys.
///     </para>
///     <para>
///         A fold below the sort reads no item at a change that only reorders the
///         sort. The eighth arm toggles a sort with a fold below it. The ninth arm
///         adds a reader of the item changes of the sort, which still reads each key
///         at the toggle. The tenth arm edits one item of a sort with a fold below
///         it, which is the cost that each edit pays for the fold. The eleventh arm
///         edits one item of a sort with a fold and a reader of the item changes
///         below it. The fold and the reader each make an item change from the edit.
///     </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net472)]
[SimpleJob(RuntimeMoniker.Net10_0)]
// Not sealed, and not private to this file: BenchmarkDotNet derives from this and finds it by
// reflection. See BindableValueBenchmarks.
// ReSharper disable once ClassCanBeSealed.Global
// ReSharper disable once MemberCanBeFileLocal
public class SortReverseBenchmarks
{
    /// <summary>
    ///     One delegate for the two directions, because the stage reverses only when
    ///     the two orders hold the same selector instance.
    /// </summary>
    private static readonly Func<ItemIdentity, ItemState, int> ByScore = static (_, state) => state.Score;

    private static readonly Func<ItemIdentity, int> ByNumber = static identity => identity.Number;

    private static readonly KeyOrder<int, ItemIdentity, ItemState> ScoreAscending =
        KeyOrder<int, ItemIdentity, ItemState>.By(
            selector: ByScore,
            sortComparer: Comparer<int>.Default,
            keyComparer: Comparer<int>.Default,
            isDescending: false);

    private static readonly KeyOrder<int, ItemIdentity, ItemState> ScoreDescending =
        KeyOrder<int, ItemIdentity, ItemState>.By(
            selector: ByScore,
            sortComparer: Comparer<int>.Default,
            keyComparer: Comparer<int>.Default,
            isDescending: true);

    private static readonly KeyOrder<int, ItemIdentity, ItemState> NumberAscending =
        KeyOrder<int, ItemIdentity, ItemState>.ByIdentity(
            selector: ByNumber,
            sortComparer: Comparer<int>.Default,
            keyComparer: Comparer<int>.Default,
            isDescending: false);

    /// <summary>
    ///     The two-level orders. Each score is unique, thus the second level never
    ///     decides. The arm measures the identification of the order and the read
    ///     of the set, and not the second level.
    /// </summary>
    private static readonly KeyOrder<int, ItemIdentity, ItemState> ScoreThenNumberAscending =
        ScoreAscending.ThenByIdentity(selector: ByNumber, sortComparer: Comparer<int>.Default, isDescending: false);

    private static readonly KeyOrder<int, ItemIdentity, ItemState> ScoreThenNumberDescending =
        ScoreDescending.ThenByIdentity(selector: ByNumber, sortComparer: Comparer<int>.Default, isDescending: true);

    private int directionCount;

    private int pagedDirectionCount;

    private int readDirectionCount;

    private int twoLevelDirectionCount;

    private int filteredDirectionCount;

    private int foldedDirectionCount;

    private int foldedAndReadDirectionCount;

    private int editCount;

    private int readEditCount;

    private int foldedEditCount;

    private int foldedAndReadEditCount;

    private int setDirectionCount;

    private int valueCount;

    // Populated fully in the setup. Built small here so the fields never have to be nullable.
    private SortedViewShape sorted = SortedViewShape.Build(itemCount: 1, limit: 0, order: ScoreAscending);

    private SortedViewShape paged = SortedViewShape.Build(itemCount: 1, limit: 1, order: ScoreAscending);

    private SortedViewShape resorted = SortedViewShape.Build(itemCount: 1, limit: 0, order: ScoreAscending);

    private SortedViewShape read = SortedViewShape.Build(itemCount: 1, limit: 0, order: ScoreAscending);

    private SortedViewShape twoLevel = SortedViewShape.Build(itemCount: 1, limit: 0, order: ScoreThenNumberAscending);

    private SortedViewShape filtered = SortedViewShape.Build(itemCount: 1, limit: 0, order: ScoreAscending);

    private SortedViewShape folded = SortedViewShape.Build(itemCount: 1, limit: 0, order: ScoreAscending);

    private SortedViewShape foldedAndRead = SortedViewShape.Build(itemCount: 1, limit: 0, order: ScoreAscending);

    private SortedViewShape edit = SortedViewShape.Build(itemCount: 1, limit: 0, order: ScoreAscending);

    private SortedViewShape readEdit = SortedViewShape.Build(itemCount: 1, limit: 0, order: ScoreAscending);

    private SortedViewShape foldedEdit = SortedViewShape.Build(itemCount: 1, limit: 0, order: ScoreAscending);

    private SortedViewShape foldedAndReadEdit = SortedViewShape.Build(itemCount: 1, limit: 0, order: ScoreAscending);

    private ImmutableSortedSet<Entry> set = ImmutableSortedSet<Entry>.Empty;

    /// <summary>How many items the collection holds.</summary>
    [Params(10_000, 100_000)]
    public int ItemCount { get; [UsedImplicitly] set; }

    /// <summary>
    ///     Builds the shapes, and refuses to run if a toggle does not reverse the
    ///     view.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        this.sorted = SortedViewShape.Build(itemCount: this.ItemCount, limit: 0, order: ScoreAscending);
        this.paged = SortedViewShape.Build(itemCount: this.ItemCount, limit: ViewSeed.Limit, order: ScoreAscending);
        this.resorted = SortedViewShape.Build(itemCount: this.ItemCount, limit: 0, order: ScoreAscending);
        this.read = SortedViewShape.Build(itemCount: this.ItemCount, limit: 0, order: ScoreAscending);
        this.twoLevel = SortedViewShape.Build(itemCount: this.ItemCount, limit: 0, order: ScoreThenNumberAscending);

        this.filtered =
            SortedViewShape.Build(itemCount: this.ItemCount, limit: 0, order: ScoreAscending, filterBelow: true);

        this.folded =
            SortedViewShape.Build(itemCount: this.ItemCount, limit: 0, order: ScoreAscending, foldBelow: true);

        this.foldedAndRead =
            SortedViewShape.Build(
                itemCount: this.ItemCount,
                limit: 0,
                order: ScoreAscending,
                foldBelow: true,
                readItemChanges: true);

        this.edit = SortedViewShape.Build(itemCount: this.ItemCount, limit: 0, order: ScoreAscending);

        this.readEdit =
            SortedViewShape.Build(itemCount: this.ItemCount, limit: 0, order: ScoreAscending, readItemChanges: true);

        this.foldedEdit =
            SortedViewShape.Build(itemCount: this.ItemCount, limit: 0, order: ScoreAscending, foldBelow: true);

        this.foldedAndReadEdit =
            SortedViewShape.Build(
                itemCount: this.ItemCount,
                limit: 0,
                order: ScoreAscending,
                foldBelow: true,
                readItemChanges: true);

        this.set =
            Enumerable
                .Range(start: 0, count: this.ItemCount)
                .Select(static number => new Entry(key: number, score: number))
                .ToImmutableSortedSet(new EntryComparer(isDescending: false));

        CheckToggleReverses(shape: this.sorted, descending: ScoreDescending, ascending: ScoreAscending);

        CheckToggleReverses(
            shape: this.twoLevel,
            descending: ScoreThenNumberDescending,
            ascending: ScoreThenNumberAscending);

        CheckToggleReverses(shape: this.filtered, descending: ScoreDescending, ascending: ScoreAscending);
        CheckToggleReverses(shape: this.folded, descending: ScoreDescending, ascending: ScoreAscending);
        CheckToggleReverses(shape: this.foldedAndRead, descending: ScoreDescending, ascending: ScoreAscending);
        CheckFold(this.folded);
        CheckFold(this.foldedAndRead);
        CheckFold(this.foldedEdit);
        CheckFold(this.foldedAndReadEdit);
    }

    /// <summary>
    ///     Throws an exception if the fold of a shape does not hold the sum of the
    ///     scores, which are the numbers from zero to one less than the count.
    /// </summary>
    private static void CheckFold(SortedViewShape shape)
    {
        long expected = (long)shape.Count * (shape.Count - 1) / 2;

        if (shape.Total != expected)
        {
            throw new InvalidOperationException($"The fold holds {shape.Total} and not {expected}.");
        }
    }

    /// <summary>
    ///     Toggles a shape to <paramref name="descending" /> and back, and throws an
    ///     exception if the view does not start at the last key between the two.
    /// </summary>
    private static void CheckToggleReverses(
        SortedViewShape shape,
        KeyOrder<int, ItemIdentity, ItemState> descending,
        KeyOrder<int, ItemIdentity, ItemState> ascending)
    {
        if (shape.FirstKey != 0)
        {
            throw new InvalidOperationException(
                $"The ascending sort starts at key {shape.FirstKey}, and the seed scores each item with "
                + "its own number, so it should start at 0.");
        }

        shape.Order(descending);

        if (shape.FirstKey != shape.LastKeyOfTheSort)
        {
            throw new InvalidOperationException(
                $"The descending sort starts at key {shape.FirstKey} and not {shape.LastKeyOfTheSort}, so "
                + "the toggle did not reverse the view.");
        }

        shape.Order(ascending);
    }

    /// <summary>A change of direction on the same sort value, which reverses the set.</summary>
    [Benchmark(Description = "toggle the direction", Baseline = true)]
    public void ToggleDirection() => this.sorted.Order(NextDirection(ref this.directionCount));

    /// <summary>The same toggle, with a window of twenty keys after the sort.</summary>
    [Benchmark(Description = "toggle the direction, then take a page")]
    public void ToggleDirectionPaged() => this.paged.Order(NextDirection(ref this.pagedDirectionCount));

    /// <summary>A change of sort value, which files each key again.</summary>
    [Benchmark(Description = "change the sort value")]
    public void ChangeSortValue()
    {
        this.valueCount++;
        this.resorted.Order(this.valueCount % 2 == 0 ? ScoreAscending : NumberAscending);
    }

    /// <summary>The toggle, and then a read of each key, as a bound list does at a reset.</summary>
    [Benchmark(Description = "toggle the direction, then read every key")]
    public int ToggleDirectionAndRead()
    {
        this.read.Order(NextDirection(ref this.readDirectionCount));

        return this.read.Sum();
    }

    /// <summary>A change of direction at each of two levels, which also reverses the set.</summary>
    [Benchmark(Description = "toggle the direction of two levels")]
    public void ToggleTwoLevels() =>
        this.twoLevel.Order(
            ++this.twoLevelDirectionCount % 2 == 1 ? ScoreThenNumberDescending : ScoreThenNumberAscending);

    /// <summary>The toggle, with a filter below the sort that keeps half of the keys.</summary>
    [Benchmark(Description = "toggle the direction, with a filter below")]
    public void ToggleDirectionFiltered() => this.filtered.Order(NextDirection(ref this.filteredDirectionCount));

    /// <summary>The toggle, with a fold below the sort.</summary>
    [Benchmark(Description = "toggle the direction, with a fold below")]
    public void ToggleDirectionFolded() => this.folded.Order(NextDirection(ref this.foldedDirectionCount));

    /// <summary>The toggle, with a fold and a reader of the item changes below the sort.</summary>
    [Benchmark(Description = "toggle the direction, with a fold and an item reader below")]
    public void ToggleDirectionFoldedAndRead() =>
        this.foldedAndRead.Order(NextDirection(ref this.foldedAndReadDirectionCount));

    /// <summary>An edit of one item that keeps its sort value, with nothing below the sort.</summary>
    [Benchmark(Description = "edit one item")]
    public void Edit() => this.edit.Edit(++this.editCount % this.ItemCount);

    /// <summary>The same edit, with a reader of the item changes below the sort.</summary>
    [Benchmark(Description = "edit one item, with an item reader below")]
    public void EditRead() => this.readEdit.Edit(++this.readEditCount % this.ItemCount);

    /// <summary>The same edit, with a fold below the sort.</summary>
    [Benchmark(Description = "edit one item, with a fold below")]
    public void EditFolded() => this.foldedEdit.Edit(++this.foldedEditCount % this.ItemCount);

    /// <summary>The same edit, with a fold and a reader of the item changes below the sort.</summary>
    [Benchmark(Description = "edit one item, with a fold and an item reader below")]
    public void EditFoldedAndRead() => this.foldedAndReadEdit.Edit(++this.foldedAndReadEditCount % this.ItemCount);

    /// <summary>The copy that the stage made before the view, with no stage around it.</summary>
    [Benchmark(Description = "copy the set reversed, the former recipe")]
    public ImmutableSortedSet<Entry> ReverseSetAlone()
    {
        this.setDirectionCount++;

        this.set =
            this.set
                .ToBuilder()
                .Reverse()
                .ToImmutableSortedSet(new EntryComparer(isDescending: this.setDirectionCount % 2 == 1));

        return this.set;
    }

    /// <summary>
    ///     Descending and ascending, alternating. A toggle that does not alternate
    ///     gives the stage an order equivalent to the one it holds, and the stage
    ///     then does nothing.
    /// </summary>
    private static KeyOrder<int, ItemIdentity, ItemState> NextDirection(ref int count)
    {
        count++;

        return count % 2 == 1 ? ScoreDescending : ScoreAscending;
    }

    /// <summary>
    ///     An entry of the set in the fourth arm. It has the two parts of the entry
    ///     that a sort stage holds: a key and a sort value.
    /// </summary>
    // Public, because the arm returns the set so that the runtime does not remove the work.
    // ReSharper disable once MemberCanBeInternal
    public sealed class Entry
    {
        internal Entry(int key, int score)
        {
            this.Key = key;
            this.Score = score;
        }

        internal int Key { get; }

        internal int Score { get; }
    }

    private sealed class EntryComparer : IComparer<Entry>
    {
        private readonly bool isDescending;

        internal EntryComparer(bool isDescending) => this.isDescending = isDescending;

        public int Compare(Entry? x, Entry? y)
        {
            if (x is null || y is null)
            {
                throw new ArgumentNullException(x is null ? nameof(x) : nameof(y));
            }

            int result = x.Score.CompareTo(y.Score);

            if (this.isDescending)
            {
                result = -result;
            }

            return result != 0 ? result : x.Key.CompareTo(y.Key);
        }
    }
}

/// <summary>
///     A collection sorted by an order cell, with an optional <c>Take</c> or filter
///     after the sort, and a listener on the view.
/// </summary>
internal sealed class SortedViewShape
{
    /// <summary>The filter below the sort keeps the keys with an even score.</summary>
    private static readonly Func<ItemIdentity, ItemState, bool> EvenScore = static (_, state) => state.Score % 2 == 0;

    // Load-bearing, as in the other shapes.
    // ReSharper disable once NotAccessedField.Local
    private readonly IListener[] listeners;
    private readonly StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink;
    private readonly CellSink<KeyOrder<int, ItemIdentity, ItemState>> order;
    private readonly ReactiveCollection<int, ItemIdentity, ItemState> view;
    private readonly Cell<long>? totalCell;

    private SortedViewShape(
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink,
        CellSink<KeyOrder<int, ItemIdentity, ItemState>> order,
        ReactiveCollection<int, ItemIdentity, ItemState> view,
        Cell<long>? totalCell,
        IListener[] listeners,
        int count,
        int lastKeyOfTheSort)
    {
        this.editsStreamSink = editsStreamSink;
        this.order = order;
        this.view = view;
        this.totalCell = totalCell;
        this.listeners = listeners;
        this.Count = count;
        this.LastKeyOfTheSort = lastKeyOfTheSort;
    }

    /// <summary>The number of items in the root.</summary>
    internal int Count { get; }

    /// <summary>The value of the fold below the sort, or zero for a shape with no fold.</summary>
    internal long Total => this.totalCell?.Sample() ?? 0;

    internal int FirstKey => this.view.KeysCell.Sample()[0];

    /// <summary>
    ///     The key at the end of the ascending order of the sort, in the view. The
    ///     filter keeps the even scores, thus its last key is the largest even
    ///     number.
    /// </summary>
    internal int LastKeyOfTheSort { get; }

    /// <summary>Reads each key one time, and answers with their sum, thus the runtime keeps the work.</summary>
    internal int Sum() => this.view.KeysCell.Sample().Sum();

    internal void Order(KeyOrder<int, ItemIdentity, ItemState> order) => this.order.Send(order);

    /// <summary>Changes whether the item at <paramref name="key" /> is frozen, which keeps its sort value.</summary>
    internal void Edit(int key) =>
        this.editsStreamSink.Send(
            CollectionEdit<int, ItemIdentity, ItemState>.Update(
                key: key,
                transform: static state => new ItemState(
                    name: state.Name,
                    score: state.Score,
                    isFrozen: !state.IsFrozen)));

    /// <summary>
    ///     Builds the shape, sorted by <paramref name="order" />. A
    ///     <paramref name="limit" /> of zero means no <c>Take</c> after the sort.
    ///     With <paramref name="filterBelow" />, a filter after the sort keeps the
    ///     keys with an even score. With <paramref name="foldBelow" />, a fold of the
    ///     sort totals the scores. With <paramref name="readItemChanges" />, a
    ///     listener reads the item changes of the sort.
    /// </summary>
    internal static SortedViewShape Build(
        int itemCount,
        int limit,
        KeyOrder<int, ItemIdentity, ItemState> order,
        bool filterBelow = false,
        bool foldBelow = false,
        bool readItemChanges = false)
    {
        List<Item<ItemIdentity, ItemState>> items = new(itemCount);

        for (int number = 0; number < itemCount; number++)
        {
            items.Add(
                new Item<ItemIdentity, ItemState>(
                    identity: ItemSeed.Identity(number),
                    state: ItemSeed.State(number)));
        }

        return Transaction.Run(() =>
        {
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
                Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

            ReactiveCollection<int, ItemIdentity, ItemState> collection =
                ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                    keySelector: static identity => identity.Number,
                    initialItems: items,
                    editsStreamSink);

            CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCell = Cell.CreateSink(order);

            ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(orderCell);

            ReactiveCollection<int, ItemIdentity, ItemState> view =
                limit > 0 ? sorted.Take(limit)
                : filterBelow ? sorted.Filter(EvenScore)
                : sorted;

            Cell<long>? totalCell =
                foldBelow
                    ? sorted.UnorderedFold(
                        select: static (_, state) => state.Score,
                        zero: 0L,
                        add: static (a, b) => a + b,
                        subtract: static (a, b) => a - b)
                    : null;

            List<IListener> listeners =
            [
                view.KeyChangesStream.Listen(static _ =>
                {
                })
            ];

            if (totalCell is not null)
            {
                listeners.Add(totalCell.Listen(static _ =>
                {
                }));
            }

            if (readItemChanges)
            {
                listeners.Add(sorted.ItemChangesStream.Listen(static _ =>
                {
                }));
            }

            return new SortedViewShape(
                editsStreamSink: editsStreamSink,
                order: orderCell,
                view: view,
                totalCell: totalCell,
                listeners: [.. listeners],
                count: itemCount,
                lastKeyOfTheSort: filterBelow ? (itemCount - 1) / 2 * 2 : itemCount - 1);
        });
    }
}
