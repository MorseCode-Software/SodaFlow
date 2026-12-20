using System;
using System.Collections.Generic;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using JetBrains.Annotations;
using SodaFlow.Collections;

namespace SodaFlow.Benchmarks;

/// <summary>
///     What an edit and a page turn cost through a sort whose direction changed,
///     against the same sort in the direction of its build.
/// </summary>
/// <remarks>
///     <para>
///         A sort stage that gets its order in the opposite direction reads the set
///         that it holds from its end. Each read of a position finds the run of
///         equal sort values that holds the position. A <c>Slice</c> after the
///         sort reads each position of its page at each edit that moves a key, and
///         at each page turn. <see cref="SortReverseBenchmarks" /> measures the
///         change of direction. This class measures the operations after it.
///     </para>
///     <para>
///         The first two arms have a page of fifty after the sort. A listener reads
///         each key of the page, as a bound list does. The third arm has
///         the sort alone. Each arm runs on a sort in the direction of its build
///         and on the same sort after a change of direction.
///     </para>
///     <para>
///         The scores are random. With a range of a million, most runs of equal
///         scores hold one item, and some hold two or three. With a range of ten,
///         each run holds a tenth of the items. The cost of the search for a run
///         follows the length of the run.
///     </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net472)]
[SimpleJob(RuntimeMoniker.Net10_0)]
// Not sealed, and not private to this file: BenchmarkDotNet derives from this and finds it by
// reflection. See BindableValueBenchmarks.
// ReSharper disable once ClassCanBeSealed.Global
// ReSharper disable once MemberCanBeFileLocal
public class SortReversedWindowBenchmarks
{
    /// <summary>The direction of the sort when the arm runs.</summary>
    public enum SortDirection
    {
        /// <summary>The direction of the build of the sort.</summary>
        AsBuilt,

        /// <summary>The opposite direction, after a change of the order.</summary>
        Reversed
    }

    /// <summary>How many keys the page after the sort holds.</summary>
    private const int PageSize = 50;

    // Populated fully in the setup. Built small here so the fields never have to be nullable.
    private ReversedWindowShape paged =
        ReversedWindowShape.Build(itemCount: 1, scoreRange: 1, pageSize: 0, isReversed: false);

    private ReversedWindowShape alone =
        ReversedWindowShape.Build(itemCount: 1, scoreRange: 1, pageSize: 0, isReversed: false);

    private Random random = new(Seed: 2);

    /// <summary>How many items the collection holds.</summary>
    [Params(10_000, 160_000)]
    public int ItemCount { get; [UsedImplicitly] set; }

    /// <summary>The count of the different scores, which sets the length of the runs.</summary>
    [Params(1_000_000, 10)]
    public int ScoreRange { get; [UsedImplicitly] set; }

    /// <summary>The direction of the sort when the arm runs.</summary>
    [Params(SortDirection.AsBuilt, SortDirection.Reversed)]
    public SortDirection Direction { get; [UsedImplicitly] set; }

    /// <summary>
    ///     Builds the two shapes, and refuses to run if the sort does not read its
    ///     set in the direction that the arm names.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        bool isReversed = this.Direction == SortDirection.Reversed;

        this.paged =
            ReversedWindowShape.Build(
                itemCount: this.ItemCount,
                scoreRange: this.ScoreRange,
                pageSize: PageSize,
                isReversed: isReversed);

        this.alone =
            ReversedWindowShape.Build(
                itemCount: this.ItemCount,
                scoreRange: this.ScoreRange,
                pageSize: 0,
                isReversed: isReversed);

        this.random = new Random(Seed: 2);
    }

    /// <summary>An edit of the score of a random item, with a page after the sort.</summary>
    [Benchmark(Description = "edit a score, with a page after the sort")]
    public void EditWithPage() => this.paged.EditScore(random: this.random);

    /// <summary>A turn of the page to a random offset.</summary>
    [Benchmark(Description = "turn the page")]
    public void TurnPage() => this.paged.TurnPage(random: this.random);

    /// <summary>An edit of the score of a random item, with the sort alone.</summary>
    [Benchmark(Description = "edit a score, sort alone")]
    public void EditSortAlone() => this.alone.EditScore(random: this.random);
}

/// <summary>
///     A collection with random scores, sorted by an order cell, with an optional
///     page after the sort, and a listener.
/// </summary>
internal sealed class ReversedWindowShape
{
    private static readonly Func<ItemIdentity, ItemState, int> ByScore = static (_, state) => state.Score;

    // Load-bearing, as in the other shapes.
    // ReSharper disable once NotAccessedField.Local
    private readonly IListener listener;
    private readonly StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> edits;
    private readonly CellSink<int> offset;
    private readonly int itemCount;
    private readonly int scoreRange;
    private readonly int pageSize;

    private ReversedWindowShape(
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> edits,
        CellSink<int> offset,
        IListener listener,
        int itemCount,
        int scoreRange,
        int pageSize)
    {
        this.edits = edits;
        this.offset = offset;
        this.listener = listener;
        this.itemCount = itemCount;
        this.scoreRange = scoreRange;
        this.pageSize = pageSize;
    }

    /// <summary>
    ///     Gives a random item a random score. The new score moves the item in the
    ///     sort when it is not equal to the current score.
    /// </summary>
    internal void EditScore(Random random)
    {
        int key = random.Next(this.itemCount);
        int score = random.Next(this.scoreRange);

        this.edits.Send(
            CollectionEdit<int, ItemIdentity, ItemState>.Update(
                key: key,
                transform: state => new ItemState(name: state.Name, score: score, isFrozen: state.IsFrozen)));
    }

    /// <summary>Moves the page to a random offset.</summary>
    internal void TurnPage(Random random) => this.offset.Send(random.Next(this.itemCount - this.pageSize));

    /// <summary>
    ///     Builds the shape in ascending order, and then changes the order to the
    ///     descending order with the same selector if <paramref name="isReversed" />
    ///     is true. A <paramref name="pageSize" /> of zero means no page after the
    ///     sort.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    ///     The sort does not read its set from its end after a change of direction,
    ///     or reads it from its end with no change.
    /// </exception>
    internal static ReversedWindowShape Build(int itemCount, int scoreRange, int pageSize, bool isReversed)
    {
        // The same seed at each direction, thus the two directions sort the same scores.
        Random random = new(Seed: 1);
        List<Item<ItemIdentity, ItemState>> items = new(itemCount);

        for (int number = 0; number < itemCount; number++)
        {
            items.Add(
                new Item<ItemIdentity, ItemState>(
                    identity: ItemSeed.Identity(number),
                    state: new ItemState(name: "item", score: random.Next(scoreRange), isFrozen: false)));
        }

        KeyOrder<int, ItemIdentity, ItemState> ascending =
            KeyOrder<int, ItemIdentity, ItemState>.By(
                selector: ByScore,
                sortComparer: Comparer<int>.Default,
                keyComparer: Comparer<int>.Default,
                isDescending: false);

        KeyOrder<int, ItemIdentity, ItemState> descending =
            KeyOrder<int, ItemIdentity, ItemState>.By(
                selector: ByScore,
                sortComparer: Comparer<int>.Default,
                keyComparer: Comparer<int>.Default,
                isDescending: true);

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> edits =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> order = Cell.CreateSink(ascending);
        CellSink<int> offset = Cell.CreateSink(0);
        long[] total = [0];

        (ReactiveCollection<int, ItemIdentity, ItemState> sorted, IListener listener) = Transaction.Run(() =>
        {
            ReactiveCollection<int, ItemIdentity, ItemState> collection =
                ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                    keySelector: static identity => identity.Number,
                    initialItems: items,
                    edits);

            ReactiveCollection<int, ItemIdentity, ItemState> sortedCollection = collection.SortBy(order);

            if (pageSize == 0)
            {
                return (sortedCollection, sortedCollection.KeyChangesStream.Listen(static _ =>
                {
                }));
            }

            ReactiveCollection<int, ItemIdentity, ItemState> page =
                sortedCollection.Slice(offsetCell: offset, limitCell: Cell.Constant(pageSize));

            // The listener reads each key of the page, as a bound list does. It adds the keys, thus
            // the runtime keeps the reads.
            return (sortedCollection, page.KeysCell.Listen(keys =>
            {
                foreach (int key in keys)
                {
                    total[0] += key;
                }
            }));
        });

        if (isReversed)
        {
            order.Send(descending);
        }

        // The type is private to the library, thus the check reads its name.
        bool readsFromEnd = sorted.KeysCell.Sample().GetType().Name.Contains("ReversedKeys");

        if (readsFromEnd != isReversed)
        {
            throw new InvalidOperationException(
                isReversed
                    ? "The change of direction built the sort again, so the arm would not measure the reversed sort."
                    : "The sort reads its set from its end with no change of direction.");
        }

        return new ReversedWindowShape(
            edits: edits,
            offset: offset,
            listener: listener,
            itemCount: itemCount,
            scoreRange: scoreRange,
            pageSize: pageSize);
    }
}
