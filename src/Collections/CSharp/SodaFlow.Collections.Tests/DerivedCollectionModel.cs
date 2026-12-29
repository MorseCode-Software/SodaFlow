using System;
using System.Collections.Generic;
using System.Linq;
using SodaFlow.Functional;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     A random run of edits, new predicates, new orders, and new windows over a
///     collection and the views of it. After each transaction, it compares each
///     collection under test with the items that a function of the test gives.
/// </summary>
/// <remarks>
///     It also applies the operations of each change to a list by position, holds
///     the three cells of each key, and counts the changes of each transaction.
///     <see cref="CheckItem" /> makes some of the transactions fail.
/// </remarks>
// ReSharper disable once InheritdocConsiderUsage - The summary says what the model does, which IDisposable does not.
internal sealed class DerivedCollectionModel : IDisposable
{
    /// <summary>The names of the states.</summary>
    internal static readonly IReadOnlyList<string> Names = ["a", "b", "c", "d"];

    private const int FailingScore = 77;

    private readonly StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
        Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

    private readonly CellSink<int> limitCellSink = Cell.CreateSink(5);
    private readonly List<IDisposable> listeners = [];
    private readonly CellSink<int> minimumCellSink = Cell.CreateSink(0);

    private readonly CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink =
        Cell.CreateSink(KeyOrder<int, ItemIdentity, ItemState>.By(static (_, state) => state.Score));

    private readonly Random random;

    // A listener of a transaction that fails can run before the failure. Each of these then drops what it heard.
    private readonly List<Action> recoveries = [];

    private readonly ReactiveCollection<int, ItemIdentity, ItemState> root;
    private readonly List<Action> verifications = [];

    private DerivedCollectionModel(int seed)
    {
        this.random = new Random(seed);

        this.root =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: this.NewItems(count: 12),
                editStreams: this.editsStreamSink);

        ReactiveCollection<int, ItemIdentity, ItemState> filtered =
            this.root.Filter(
                criteriaCell: this.minimumCellSink,
                predicate: static (minimum, _, state) => state.Score >= minimum);

        this.Sources =
        [
            this.root,
            filtered,
            this.root.SortBy(this.orderCellSink),
            this.root.SortBy(this.orderCellSink).Take(this.limitCellSink),
            filtered.SortBy(this.orderCellSink).Slice(offsetCell: Cell.Constant(1), limitCell: this.limitCellSink)
        ];
    }

    /// <summary>More sends for each transaction, such as an edit of a second collection.</summary>
    internal List<Action<Random>> MoreSends { get; } = [];

    /// <summary>The root, a filter, a sort, a window of a sort, and a page of a filter.</summary>
    internal IReadOnlyList<ReactiveCollection<int, ItemIdentity, ItemState>> Sources { get; }

    public void Dispose()
    {
        foreach (IDisposable listener in this.listeners)
        {
            listener.Dispose();
        }
    }

    /// <summary>Throws for the item that a failing transaction adds.</summary>
    internal static void CheckItem(ItemState state)
    {
        if (state.Score == FailingScore)
        {
            throw new PlannedFailureException();
        }
    }

    /// <summary>
    ///     Runs a model for each seed, and gives the number of transactions that
    ///     failed.
    /// </summary>
    /// <param name="seeds">The number of seeds.</param>
    /// <param name="build">
    ///     Makes the collections under test, and gives an action that watches them. It
    ///     runs before the first transaction, and again in the transaction in the
    ///     middle, after an edit in that transaction. The action runs after that
    ///     transaction.
    /// </param>
    internal static int Run(int seeds, Func<DerivedCollectionModel, Action> build) =>
        Run(
            seeds: seeds,
            prepare: static _ => 0,
            build: (model, _) => build(model));

    /// <summary>The same, with values that a test makes one time for each seed.</summary>
    /// <param name="seeds">The number of seeds.</param>
    /// <param name="prepare">
    ///     Makes those values, such as a second collection. It can add to
    ///     <see cref="MoreSends" />.
    /// </param>
    /// <param name="build">Makes the collections under test, as above.</param>
    internal static int Run<TPrepared>(
        int seeds,
        Func<DerivedCollectionModel, TPrepared> prepare,
        Func<DerivedCollectionModel, TPrepared, Action> build)
    {
        int failures = 0;

        for (int seed = 0; seed < seeds; seed++)
        {
            using DerivedCollectionModel model = new(seed);
            TPrepared prepared = prepare(model);
            failures += model.Run(m => build(arg1: m, arg2: prepared));
        }

        return failures;
    }

    /// <summary>The items of a collection, in its order.</summary>
    internal static IReadOnlyList<(TKey Key, TIdentity Identity, TState State)> ItemsOf<TKey, TIdentity, TState>(
        ReactiveCollection<TKey, TIdentity, TState> collection)
        where TKey : notnull
        where TIdentity : notnull =>
        ItemsOf(snapshot: collection.SnapshotCell.Sample(), keys: collection.KeysCell.Sample());

    /// <summary>The items of a view of the root, in the order of their arrival.</summary>
    internal IReadOnlyList<(int Key, ItemIdentity Identity, ItemState State)> ItemsByArrival(
        ReactiveCollection<int, ItemIdentity, ItemState> view)
    {
        CollectionSnapshot<int, ItemIdentity, ItemState> snapshot = view.SnapshotCell.Sample();

        return ItemsOf(snapshot: snapshot, keys: this.root.KeysCell.Sample().Where(snapshot.ContainsKey));
    }

    /// <summary>Runs a check of a test after each transaction, for a test with a state of its own.</summary>
    /// <param name="verify">Runs after each transaction, also after one that failed.</param>
    /// <param name="recover">Runs before <paramref name="verify" /> after a transaction that failed.</param>
    internal void Check(Action verify, Action recover)
    {
        this.verifications.Add(verify);
        this.recoveries.Add(recover);
    }

    /// <summary>Compares a collection with the items that a function gives, after each transaction.</summary>
    internal void Watch<TKey, TIdentity, TState>(
        string name,
        ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<IEnumerable<(TKey Key, TIdentity Identity, TState State)>> expected)
        where TKey : notnull
        where TIdentity : notnull
    {
        int itemChanges = 0;
        int keyChanges = 0;
        List<TKey> applied = [.. collection.KeysCell.Sample()];
        Dictionary<TKey, CellsOfAKey<TIdentity, TState>> cells = [];

        this.listeners.Add(collection.ItemChangesStream.Listen(_ => itemChanges++));

        this.listeners.Add(
            collection.KeyChangesStream.Listen(change =>
            {
                keyChanges++;
                Apply(change: change, keys: applied);
            }));

        this.recoveries.Add(() =>
        {
            itemChanges = 0;
            keyChanges = 0;
            applied.Clear();
            applied.AddRange(collection.KeysCell.Sample());

            foreach (CellsOfAKey<TIdentity, TState> cellsOfAKey in cells.Values)
            {
                cellsOfAKey.Hear();
            }
        });

        this.verifications.Add(() =>
        {
            Require(name: name, what: "the count of the changes", expected: true, actual: itemChanges <= 1 && keyChanges <= 1);
            itemChanges = 0;
            keyChanges = 0;

            List<(TKey Key, TIdentity Identity, TState State)> items = [.. expected()];
            CollectionSnapshot<TKey, TIdentity, TState> snapshot = collection.SnapshotCell.Sample();

            Require(name: name, what: "the items", expected: Text(items), actual: Text(ItemsOf(collection)));
            Require(name: name, what: "the operations", expected: Text(items.Select(static item => item.Key)), actual: Text(applied));
            Require(name: name, what: "the count", expected: items.Count, actual: snapshot.Count);
            Require(name: name, what: "the shape", expected: items.Count, actual: collection.ShapeCell.Sample().Count);

            foreach ((TKey key, TIdentity identity, _) in items)
            {
                Require(name: name, what: "the shape", expected: identity, actual: collection.ShapeCell.Sample()[key]);

                if (!cells.ContainsKey(key))
                {
                    CellsOfAKey<TIdentity, TState> cellsOfAKey =
                        new(
                            itemCell: collection.ItemCell(key),
                            identityCell: collection.IdentityCell(key),
                            stateCell: collection.StateCell(key));

                    this.listeners.Add(cellsOfAKey);
                    cells.Add(key: key, value: cellsOfAKey);
                }
            }

            foreach (KeyValuePair<TKey, CellsOfAKey<TIdentity, TState>> pair in cells)
            {
                Maybe<Item<TIdentity, TState>> item =
                    items.Where(item => EqualityComparer<TKey>.Default.Equals(x: item.Key, y: pair.Key))
                        .Select(static item =>
                            Maybe.Some(new Item<TIdentity, TState>(identity: item.Identity, state: item.State)))
                        .DefaultIfEmpty(Maybe<Item<TIdentity, TState>>.None)
                        .First();

                pair.Value.Check(name: name, expected: item);
            }
        });
    }

    private int Run(Func<DerivedCollectionModel, Action> build)
    {
        const int steps = 60;
        int failures = 0;
        Transaction.Run(() => build(this))();
        this.Verify();

        for (int step = 0; step < steps; step++)
        {
            bool builds = step == steps / 2;
            bool fails = !builds && this.random.Next(12) == 0;
            Action? watch = null;

            try
            {
                Transaction.RunVoid(() =>
                {
                    this.SendSome(fails);
                    watch = builds ? build(this) : null;
                });

                Require(name: "the model", what: "a failing transaction", expected: false, actual: fails);
            }
            catch (Exception e) when (fails && e.GetBaseException() is PlannedFailureException)
            {
                failures++;

                foreach (Action recovery in this.recoveries)
                {
                    recovery();
                }
            }

            watch?.Invoke();
            this.Verify();
        }

        return failures;
    }

    private static void Apply<TKey, TIdentity, TState>(
        CollectionViewChange<TKey, TIdentity, TState> change,
        List<TKey> keys)
        where TKey : notnull
        where TIdentity : notnull
    {
        if (change.IsReset)
        {
            keys.Clear();
            keys.AddRange(change.Keys);
        }

        foreach (ViewOperation<TKey> operation in change.Operations)
        {
            switch (operation)
            {
                case ViewInsert<TKey> insert:
                    keys.Insert(index: insert.Index, item: insert.Key);

                    break;

                case ViewRemove<TKey> remove:
                    Require(name: "a removal", what: "the key", expected: remove.Key, actual: keys[remove.Index]);
                    keys.RemoveAt(remove.Index);

                    break;

                case ViewMove<TKey> move:
                    Require(name: "a move", what: "the key", expected: move.Key, actual: keys[move.FromIndex]);
                    keys.RemoveAt(move.FromIndex);
                    keys.Insert(index: move.ToIndex, item: move.Key);

                    break;

                case ViewUpdate<TKey> update:
                    Require(name: "an update", what: "the key", expected: update.Key, actual: keys[update.Index]);

                    break;
            }
        }
    }

    private static IReadOnlyList<(TKey Key, TIdentity Identity, TState State)> ItemsOf<TKey, TIdentity, TState>(
        CollectionSnapshot<TKey, TIdentity, TState> snapshot,
        IEnumerable<TKey> keys)
        where TKey : notnull
        where TIdentity : notnull =>
    [
        .. keys.Select(key =>
            snapshot.TryGetItem(key: key, item: out Item<TIdentity, TState>? item)
                ? (key, item.Identity, item.State)
                : throw new InvalidOperationException($"The snapshot does not have the key {key}."))
    ];

    internal static void Require<T>(string name, string what, T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(x: expected, y: actual))
        {
            throw new InvalidOperationException($"{name}, {what}:\nexpected {expected}\nactual   {actual}");
        }
    }

    private static string Text<T>(IEnumerable<T> values) => string.Join(separator: "; ", values: values);

    private CollectionEdit<int, ItemIdentity, ItemState> NewEdit(bool fails)
    {
        List<int> keys = [.. this.root.KeysCell.Sample()];
        Dictionary<int, Func<ItemState, ItemState>> updates = [];
        List<Item<ItemIdentity, ItemState>> adds = [];
        List<int> removes = [];

        for (int count = this.random.Next(4); count > 0 && keys.Count > 0; count--)
        {
            int key = keys[this.random.Next(keys.Count)];
            keys.Remove(key);
            ItemState state = this.NewState();

            switch (this.random.Next(6))
            {
                case 0:
                    removes.Add(key);

                    break;

                case 1:
                    removes.Add(key);

                    // A replacement can also use the identity of the old item. The item is then a new arrival.
                    adds.Add(
                        new Item<ItemIdentity, ItemState>(
                            identity: this.random.Next(2) == 0
                                ? this.NewIdentity(key)
                                : this.root.SnapshotCell.Sample().Identities[key],
                            state: state));

                    break;

                case 2:
                    updates.Add(key: key, value: static current => current);

                    break;

                case 3:
                    updates.Add(key: key, value: current => current with { Score = state.Score });

                    break;

                case 4:
                    updates.Add(key: key, value: current => current with { Name = state.Name });

                    break;

                default:
                    updates.Add(key: key, value: _ => state);

                    break;
            }
        }

        HashSet<int> present = [.. this.root.KeysCell.Sample(), .. adds.Select(static item => item.Identity.Number)];

        adds.AddRange(
            Enumerable.Range(start: 0, count: this.random.Next(3))
                .Select(_ => this.random.Next(24))
                .Where(present.Add)
                .Select(key => new Item<ItemIdentity, ItemState>(identity: this.NewIdentity(key), state: this.NewState())));

        if (fails)
        {
            adds.Add(
                new Item<ItemIdentity, ItemState>(
                    identity: this.NewIdentity(100),
                    state: new ItemState(Name: Names[0], Score: FailingScore)));
        }

        return new CollectionEdit<int, ItemIdentity, ItemState>(updates: updates, adds: adds, removes: removes);
    }

    private ItemIdentity NewIdentity(int key) => new(Number: key, Code: $"C{this.random.Next(1000)}");

    private List<Item<ItemIdentity, ItemState>> NewItems(int count) =>
    [
        .. Enumerable.Range(start: 0, count: count)
            .Select(key => new Item<ItemIdentity, ItemState>(identity: this.NewIdentity(key), state: this.NewState()))
    ];

    private ItemState NewState() =>
        new(Name: Names[this.random.Next(Names.Count)], Score: this.random.Next(FailingScore));

    private void SendSome(bool fails)
    {
        if (fails || this.random.Next(10) < 7)
        {
            this.editsStreamSink.Send(this.NewEdit(fails));
        }

        this.MoreSends.ForEach(send => send(this.random));

        if (this.random.Next(10) == 0)
        {
            this.minimumCellSink.Send(this.random.Next(50));
        }

        if (this.random.Next(10) == 0)
        {
            this.limitCellSink.Send(this.random.Next(9));
        }

        if (this.random.Next(10) == 0)
        {
            this.orderCellSink.Send(
                this.random.Next(3) switch
                {
                    0 => KeyOrder<int, ItemIdentity, ItemState>.By(static (_, state) => state.Score),
                    1 => KeyOrder<int, ItemIdentity, ItemState>.ByDescending(static (_, state) => state.Score),
                    _ => KeyOrder<int, ItemIdentity, ItemState>.ByKeyDescending()
                });
        }
    }

    private void Verify()
    {
        foreach (Action verification in this.verifications)
        {
            verification();
        }
    }

    /// <summary>The three cells of one key, and the last value that a listener of each one got.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what the object holds, which IDisposable does not.
    private sealed class CellsOfAKey<TIdentity, TState> : IDisposable
        where TIdentity : notnull
    {
        private readonly Cell<Maybe<TIdentity>> identityCell;
        private readonly Cell<Maybe<Item<TIdentity, TState>>> itemCell;
        private readonly IReadOnlyList<IListener> listeners;
        private readonly Cell<Maybe<TState>> stateCell;
        private Maybe<TIdentity> lastIdentity;
        private Maybe<Item<TIdentity, TState>> lastItem;
        private Maybe<TState> lastState;

        internal CellsOfAKey(
            Cell<Maybe<Item<TIdentity, TState>>> itemCell,
            Cell<Maybe<TIdentity>> identityCell,
            Cell<Maybe<TState>> stateCell)
        {
            this.itemCell = itemCell;
            this.identityCell = identityCell;
            this.stateCell = stateCell;

            this.listeners =
            [
                itemCell.Listen(item => this.lastItem = item),
                identityCell.Listen(identity => this.lastIdentity = identity),
                stateCell.Listen(state => this.lastState = state)
            ];
        }

        public void Dispose()
        {
            foreach (IListener listener in this.listeners)
            {
                listener.Dispose();
            }
        }

        internal void Check(string name, Maybe<Item<TIdentity, TState>> expected)
        {
            Maybe<TIdentity> identity = expected.Map(static item => item.Identity);
            Maybe<TState> state = expected.Map(static item => item.State);

            Require(name: name, what: "an item cell", expected: expected, actual: this.itemCell.Sample());
            Require(name: name, what: "the last value of an item cell", expected: expected, actual: this.lastItem);
            Require(name: name, what: "an identity cell", expected: identity, actual: this.identityCell.Sample());
            Require(name: name, what: "the last value of an identity cell", expected: identity, actual: this.lastIdentity);
            Require(name: name, what: "a state cell", expected: state, actual: this.stateCell.Sample());
            Require(name: name, what: "the last value of a state cell", expected: state, actual: this.lastState);
        }

        internal void Hear()
        {
            this.lastItem = this.itemCell.Sample();
            this.lastIdentity = this.identityCell.Sample();
            this.lastState = this.stateCell.Sample();
        }
    }

    private sealed class PlannedFailureException : Exception;
}
