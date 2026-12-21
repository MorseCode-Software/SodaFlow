using System;
using System.Collections.Generic;
using System.Linq;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using JetBrains.Annotations;
using SodaFlow.Collections;

namespace SodaFlow.Benchmarks;

/// <summary>
///     What a window that moves after an edit costs, with a cell on each key in the
///     window. Also what an update of each key in the window costs.
/// </summary>
/// <remarks>
///     <para>
///         The window holds the first keys of a sorted collection. An add of an
///         item before the window moves each key one position. The window reports
///         a removal and then an insert for each key that stays. Thus, each cell
///         asks the change about a key that the two operations name. The change
///         then compares the two sides of that key. No part changed, thus no cell
///         sends a value. A removal of the item then moves the keys back.
///     </para>
///     <para>
///         The update gives each item in the window a new state with the same
///         score. Thus, the window reports an update for each key, and no key
///         moves. The cell of an identity sends no value for an update, and the
///         cells of a state and of an item send one.
///     </para>
///     <para>
///         The smallest <see cref="WindowSize" /> gives a change that only the scans
///         answer. In the middle size, the scans answer first and the index answers
///         after that. In the largest size, the index answers almost all lookups.
///     </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net472)]
[SimpleJob(RuntimeMoniker.Net10_0)]
// Not sealed, and not private to this file: BenchmarkDotNet derives from this and finds it by
// reflection. See BindableValueBenchmarks.
// ReSharper disable once ClassCanBeSealed.Global
// ReSharper disable once MemberCanBeFileLocal
public class WindowShiftBenchmarks
{
    private const int ItemCount = 10_000;

    // Populated fully in the setup. Built small here, thus the field never has to be nullable.
    private WindowShape window = WindowShape.Build(windowSize: 1, projection: CellProjection.State);

    /// <summary>The part of each item that the cells read.</summary>
    public enum CellProjection
    {
        /// <summary>A state cell on each key.</summary>
        State,

        /// <summary>An identity cell on each key.</summary>
        Identity,

        /// <summary>An item cell on each key.</summary>
        Item
    }

    /// <summary>How many keys the window holds. Each of them has a cell with a listener.</summary>
    [Params(4, 20, 200)]
    public int WindowSize { get; [UsedImplicitly] set; }

    /// <summary>The part of each item that the cells read.</summary>
    [Params(CellProjection.State, CellProjection.Identity, CellProjection.Item)]
    public CellProjection Projection { get; [UsedImplicitly] set; }

    /// <summary>Builds the window and its cells.</summary>
    [GlobalSetup]
    public void Setup() => this.window = WindowShape.Build(windowSize: this.WindowSize, projection: this.Projection);

    /// <summary>Releases the listeners that hold the graph up.</summary>
    [GlobalCleanup]
    public void Cleanup() => this.window.Release();

    /// <summary>Adds an item before the window, then removes it, in two transactions.</summary>
    [Benchmark(Description = "move the window and back")]
    public void MoveWindow() => this.window.MoveAndBack();

    /// <summary>Updates each item in the window, in one transaction.</summary>
    [Benchmark(Description = "update each item in the window")]
    public void UpdateWindow() => this.window.Update();

    /// <summary>A sorted collection, a window over it, and a cell with a listener on each key in the window.</summary>
    private sealed class WindowShape
    {
        private readonly CollectionEdit<int, ItemIdentity, ItemState> addBefore;
        private readonly StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> edits;
        private readonly IReadOnlyList<IListener> listeners;
        private readonly CollectionEdit<int, ItemIdentity, ItemState> removeBefore;
        private readonly CollectionEdit<int, ItemIdentity, ItemState> update;

        private WindowShape(
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> edits,
            CollectionEdit<int, ItemIdentity, ItemState> addBefore,
            CollectionEdit<int, ItemIdentity, ItemState> removeBefore,
            CollectionEdit<int, ItemIdentity, ItemState> update,
            IReadOnlyList<IListener> listeners)
        {
            this.edits = edits;
            this.addBefore = addBefore;
            this.removeBefore = removeBefore;
            this.update = update;
            this.listeners = listeners;
        }

        internal void MoveAndBack()
        {
            this.edits.Send(this.addBefore);
            this.edits.Send(this.removeBefore);
        }

        internal void Update() => this.edits.Send(this.update);

        internal void Release()
        {
            foreach (IListener listener in this.listeners)
            {
                listener.Dispose();
            }
        }

        internal static WindowShape Build(int windowSize, CellProjection projection)
        {
            List<Item<ItemIdentity, ItemState>> items = new(ItemCount);

            for (int number = 0; number < ItemCount; number++)
            {
                items.Add(
                    new Item<ItemIdentity, ItemState>(
                        identity: ItemSeed.Identity(number),
                        state: ItemSeed.State(number)));
            }

            // The seed scores each item with its own number, and the added item has a lower score. Thus,
            // the window holds the keys from 0 to windowSize - 1, and the added item enters before them.
            CollectionEdit<int, ItemIdentity, ItemState> addBefore = new(
                updates: new Dictionary<int, Func<ItemState, ItemState>>(),
                adds:
                [
                    new Item<ItemIdentity, ItemState>(
                        identity: ItemSeed.Identity(ItemCount),
                        state: new ItemState(name: "before", score: -1, isFrozen: false))
                ],
                removes: []);

            CollectionEdit<int, ItemIdentity, ItemState> removeBefore = new(
                updates: new Dictionary<int, Func<ItemState, ItemState>>(),
                adds: [],
                removes: [ItemCount]);

            Dictionary<int, Func<ItemState, ItemState>> updates = new(windowSize);

            for (int key = 0; key < windowSize; key++)
            {
                // A new instance, thus the state is not equal to the one before, by reference.
                updates.Add(
                    key: key,
                    value: static state => new ItemState(name: state.Name, score: state.Score, isFrozen: state.IsFrozen));
            }

            CollectionEdit<int, ItemIdentity, ItemState> update = new(updates: updates, adds: [], removes: []);

            return Transaction.Run(() =>
            {
                StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> edits =
                    Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

                ReactiveCollection<int, ItemIdentity, ItemState> collection =
                    ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                        keySelector: static identity => identity.Number,
                        initialItems: items,
                        edits);

                ReactiveCollection<int, ItemIdentity, ItemState> window =
                    collection
                        .SortBy(static (_, state) => state.Score)
                        .Slice(offsetCell: Cell.Constant(0), limitCell: Cell.Constant(windowSize));

                List<IListener> listeners =
                [
                    .. Enumerable.Range(start: 0, count: windowSize)
                        .Select(key => Listen(window: window, key: key, projection: projection)),
                    window.KeyChangesStream.Listen(static _ =>
                    {
                    })
                ];

                return new WindowShape(
                    edits: edits,
                    addBefore: addBefore,
                    removeBefore: removeBefore,
                    update: update,
                    listeners: listeners);
            });
        }

        private static IListener Listen(
            ReactiveCollection<int, ItemIdentity, ItemState> window,
            int key,
            CellProjection projection) =>
            projection switch
            {
                CellProjection.State => window.StateCell(key)
                    .Updates()
                    .Listen(static _ =>
                    {
                    }),
                CellProjection.Identity => window.IdentityCell(key)
                    .Updates()
                    .Listen(static _ =>
                    {
                    }),
                CellProjection.Item => window.ItemCell(key)
                    .Updates()
                    .Listen(static _ =>
                    {
                    }),
                _ => throw new ArgumentOutOfRangeException(paramName: nameof(projection), actualValue: projection, message: null)
            };
    }
}
