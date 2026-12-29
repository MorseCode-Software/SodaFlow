using System;
using System.Collections.Generic;
using System.Linq;

namespace SodaFlow.Collections;

/// <summary>
///     The union of two collections: one item for each key that one side or the two
///     sides have. The C# wrapper and the F# wrapper use it through their own
///     surfaces.
/// </summary>
/// <remarks>
///     <para>
///         A key that one side has shows the item of that side. For a key that the two
///         sides have, a function gives the item from the two. It runs when a change of
///         either side names that key.
///     </para>
///     <para>
///         The function can give a different identity after an edit of a state. That is
///         a new item in this collection, thus the change names the key as an add, as
///         for a replacement. The key keeps its arrival number. Without that, a
///         function that makes an identity moves the key to the end at each edit.
///     </para>
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
internal sealed class UnionOperator<TKey, TIdentity, TState>(
    in IEqualityComparer<TKey> keyEqualityComparer,
    in Func<TIdentity, TKey> keySelector,
    in Func<TIdentity, TKey> otherKeySelector,
    in Func<Item<TIdentity, TState>, Item<TIdentity, TState>, Item<TIdentity, TState>> coalesce)
    where TKey : notnull
    where TIdentity : notnull
{
    private readonly Func<Item<TIdentity, TState>, Item<TIdentity, TState>, Item<TIdentity, TState>> coalesce = coalesce;
    private readonly IEqualityComparer<TKey> keyEqualityComparer = keyEqualityComparer;
    private readonly Func<TIdentity, TKey> keySelector = keySelector;
    private readonly Func<TIdentity, TKey> otherKeySelector = otherKeySelector;

    internal static ReactiveCollection<TKey, TIdentity, TState> UnionImpl(
        ReactiveCollection<TKey, TIdentity, TState> collection,
        ReactiveCollection<TKey, TIdentity, TState> other,
        Func<Item<TIdentity, TState>, Item<TIdentity, TState>, Item<TIdentity, TState>> coalesce)
    {
        IEqualityComparer<TKey> keyEqualityComparer = collection.Root.KeyEqualityComparer;

        // With two comparers, the sides do not agree on which keys are one key, and the union has no correct answer.
        if (!keyEqualityComparer.Equals(other.Root.KeyEqualityComparer))
        {
            throw new ArgumentException(
                message: "The two collections of a union must compare their keys with the same equality comparer.",
                paramName: nameof(other));
        }

        return TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Union.Create(transaction: transaction, collection: state.Collection, other: state.Other),
            state: (
                Collection: collection,
                Other: other,
                Union: new UnionOperator<TKey, TIdentity, TState>(
                    keyEqualityComparer: keyEqualityComparer,
                    keySelector: collection.Root.KeySelector,
                    otherKeySelector: other.Root.KeySelector,
                    coalesce: coalesce)));
    }

    private ReactiveCollection<TKey, TIdentity, TState> Create(
        TransactionInternal transaction,
        ReactiveCollection<TKey, TIdentity, TState> collection,
        ReactiveCollection<TKey, TIdentity, TState> other)
    {
        LazySample<CollectionSnapshot<TKey, TIdentity, TState>> initial =
            LazySampleInternal.LiftImpl(
                sample1: DerivedCollection.SampleContentLazy(collection),
                sample2: DerivedCollection.SampleContentLazy(other),
                f: this.UniteAll);

        (Cell<CollectionSnapshot<TKey, TIdentity, TState>> snapshotCell,
            Stream<ItemChange<TKey, TIdentity, TState>> itemChangesStream) =
            LoopedCell<CollectionSnapshot<TKey, TIdentity, TState>>.WithCapturesImpl(
                transaction: transaction,
                state: (Self: this, Collection: collection, Other: other, Initial: initial),
                f: static (snapshotLoopCell, state) =>
                {
                    (UnionOperator<TKey, TIdentity, TState> self,
                        ReactiveCollection<TKey, TIdentity, TState> collection,
                        ReactiveCollection<TKey, TIdentity, TState> other,
                        LazySample<CollectionSnapshot<TKey, TIdentity, TState>> initial) = state;

                    Stream<ItemChange<TKey, TIdentity, TState>> itemChangesStream =
                        collection.ItemEditsStream
                            .MergeMaybesImpl(
                                secondStream: other.ItemEditsStream,
                                f: static (change, otherChange) => (Change: change, OtherChange: otherChange))
                            .SnapshotImpl(
                                firstBehavior: snapshotLoopCell,
                                secondBehavior: collection.Root.SnapshotCell,
                                thirdBehavior: DerivedCollection.ScopeOf(collection),
                                fourthBehavior: other.Root.SnapshotCell,
                                fifthBehavior: DerivedCollection.ScopeOf(other),
                                f: (input, before, store, scope, otherStore, otherScope) =>
                                    self.UniteChange(
                                        before: before,
                                        side: new Side(change: input.Change, store: store, scope: scope),
                                        otherSide: new Side(change: input.OtherChange, store: otherStore, scope: otherScope)))
                            .FilterSomeInternal();

                    Cell<CollectionSnapshot<TKey, TIdentity, TState>> snapshotCell =
                        itemChangesStream
                            .MapImpl(static change => change.After)
                            .HoldLazyImpl(initial);

                    return (Cell: snapshotCell, Captures: itemChangesStream);
                });

        return DerivedCollection.CreateRoot(
            keySelector: this.keySelector,
            keyEqualityComparer: this.keyEqualityComparer,
            initial: initial,
            itemChangesStream: itemChangesStream,
            snapshotCell: snapshotCell);
    }

    private static IEnumerable<TKey> KeysByArrival(CollectionSnapshot<TKey, TIdentity, TState> snapshot) =>
        snapshot.Identities.Keys.OrderBy(key => snapshot.ArrivalsImpl[key]);

    private Item<TIdentity, TState> Coalesce(TKey key, Item<TIdentity, TState> item, Item<TIdentity, TState> otherItem)
    {
        Item<TIdentity, TState> coalesced =
            this.coalesce(arg1: item, arg2: otherItem)
            ?? throw new InvalidOperationException("The coalesce function of Union gave null. It must give the item to show.");

        // One of the two items has the key. The key of a new item comes from its identity. A different key puts the item in
        // the wrong place of each view that reads the identity.
        return ReferenceEquals(objA: coalesced, objB: item)
            || ReferenceEquals(objA: coalesced, objB: otherItem)
            || this.HasTheKey(identity: coalesced.Identity, key: key)
                ? coalesced
                : throw new InvalidOperationException(
                    $"The coalesce function of Union gave an identity with a different key for the key '{key}'. The identity that it "
                    + "gives must have that key.");
    }

    // The sides can have two key functions, and the function can give an identity of either side.
    private bool HasTheKey(TIdentity identity, TKey key) =>
        this.keyEqualityComparer.Equals(x: this.keySelector(identity), y: key)
        || this.keyEqualityComparer.Equals(x: this.otherKeySelector(identity), y: key);

    private CollectionSnapshot<TKey, TIdentity, TState> UniteAll(
        CollectionSnapshot<TKey, TIdentity, TState> snapshot,
        CollectionSnapshot<TKey, TIdentity, TState> otherSnapshot)
    {
        Dictionary<TKey, TState> states = new(this.keyEqualityComparer);
        List<KeyValuePair<TKey, TIdentity>> added = [];

        foreach (TKey key in KeysByArrival(snapshot))
        {
            (TIdentity identity, TState state) = DerivedCollection.PartsOf(snapshot: snapshot, key: key);

            if (otherSnapshot.TryGetItem(key: key, item: out Item<TIdentity, TState>? otherItem))
            {
                (identity, state) =
                    this.Coalesce(key: key, item: new Item<TIdentity, TState>(identity: identity, state: state), otherItem: otherItem);
            }

            states.Add(key: key, value: state);
            added.Add(new KeyValuePair<TKey, TIdentity>(key: key, value: identity));
        }

        foreach (TKey key in KeysByArrival(otherSnapshot).Where(key => !snapshot.ContainsKey(key)))
        {
            (TIdentity identity, TState state) = DerivedCollection.PartsOf(snapshot: otherSnapshot, key: key);
            states.Add(key: key, value: state);
            added.Add(new KeyValuePair<TKey, TIdentity>(key: key, value: identity));
        }

        return DerivedCollection.Next(
            before: DerivedCollection.EmptySnapshot<TKey, TIdentity, TState>(this.keyEqualityComparer),
            newStates: states,
            added: added,
            entered: added.Select(static item => item.Key),
            removed: []);
    }

    private MaybeInternal<ItemChange<TKey, TIdentity, TState>> UniteChange(
        CollectionSnapshot<TKey, TIdentity, TState> before,
        Side side,
        Side otherSide)
    {
        Dictionary<TKey, TState> newStates = new(this.keyEqualityComparer);
        Dictionary<TKey, TIdentity> added = new(this.keyEqualityComparer);
        List<TKey> entered = [];
        HashSet<TKey> removed = new(this.keyEqualityComparer);

        // The function runs one time for a key that the changes of the two sides name.
        foreach (TKey named in side.ChangedKeys.Concat(otherSide.ChangedKeys.Where(key => !side.HasChanged(key))))
        {
            // A key keeps its spelling while the union has it.
            bool had = before.IdentitiesImpl.TryGetKey(equalKey: named, actualKey: out TKey key);

            if (!this.Unite(key: key, side: side, otherSide: otherSide)
                    .TryGetValue(out (TIdentity Identity, TState State) item))
            {
                if (had)
                {
                    removed.Add(key);
                }

                continue;
            }

            if (!had)
            {
                entered.Add(key);
            }

            bool isSameItem = had && HasTheIdentity(before: before, key: key, identity: item.Identity, side: side, otherSide: otherSide);

            if (isSameItem
                && before.StatesImpl.TryGetState(key: key, state: out TState? stateBefore)
                && SameInstanceComparer<TState>.Instance.Equals(x: stateBefore, y: item.State))
            {
                continue;
            }

            newStates.Add(key: key, value: item.State);

            if (!isSameItem)
            {
                added.Add(key: key, value: item.Identity);
            }
        }

        return newStates.Count == 0 && removed.Count == 0
            ? MaybeInternal<ItemChange<TKey, TIdentity, TState>>.None
            : MaybeInternal.Some(
                new ItemChange<TKey, TIdentity, TState>(
                    before: before,
                    after: DerivedCollection.Next(
                        before: before,
                        newStates: newStates,
                        added: added,
                        entered: entered,
                        removed: removed),
                    newStates: newStates,
                    // ReSharper disable once UseCollectionExpression - The constructor makes the set with room for each key, and a spread makes it grow.
                    added: new HashSet<TKey>(collection: added.Keys, comparer: this.keyEqualityComparer),
                    removed: removed,
                    isReset: false));
    }

    /// <summary>True when the union showed this identity for a key before the change.</summary>
    /// <remarks>
    ///     A value type that holds a reference has no instance to compare. The changes
    ///     of the sides then answer: an update writes no identity. For a key that the
    ///     two sides have, the function gave the identity, and no change can answer.
    /// </remarks>
    private static bool HasTheIdentity(
        CollectionSnapshot<TKey, TIdentity, TState> before,
        TKey key,
        TIdentity identity,
        Side side,
        Side otherSide)
    {
        if (before.IdentitiesImpl.TryGet(key: key, value: out TIdentity? identityBefore)
            && SameInstanceComparer<TIdentity>.Instance.Equals(x: identityBefore, y: identity))
        {
            return true;
        }

        return (side.KeepsTheItem(key) && otherSide.HasNever(key))
            || (side.HasNever(key) && otherSide.KeepsTheItem(key));
    }

    // The parts of the item of a key after the transaction, or nothing when no side has the key.
    private MaybeInternal<(TIdentity Identity, TState State)> Unite(TKey key, Side side, Side otherSide)
    {
        if (!side.After.TryGetHalves(key: key, identity: out TIdentity? identity, state: out TState? state))
        {
            return otherSide.After.TryGetHalves(key: key, identity: out TIdentity? otherIdentity, state: out TState? otherState)
                ? MaybeInternal.Some((Identity: otherIdentity, State: otherState))
                : MaybeInternal<(TIdentity Identity, TState State)>.None;
        }

        if (!otherSide.After.TryGetItem(key: key, item: out Item<TIdentity, TState>? otherItem))
        {
            return MaybeInternal.Some((Identity: identity, State: state));
        }

        Item<TIdentity, TState> item =
            this.Coalesce(key: key, item: new Item<TIdentity, TState>(identity: identity, state: state), otherItem: otherItem);

        return MaybeInternal.Some((item.Identity, item.State));
    }

    /// <summary>One side of the union in one transaction: before it and after it.</summary>
    private sealed class Side
    {
        private readonly CollectionSnapshot<TKey, TIdentity, TState> before;
        private readonly ItemChange<TKey, TIdentity, TState>? change;

        /// <param name="change">The change of the side, when it has one.</param>
        /// <param name="store">The store of the side from before the transaction.</param>
        /// <param name="scope">
        ///     The keys of the side from before the transaction, or null for a root, which
        ///     has each key of its store.
        /// </param>
        internal Side(
            MaybeInternal<ItemChange<TKey, TIdentity, TState>> change,
            CollectionSnapshot<TKey, TIdentity, TState> store,
            OrderedKeys<TKey, TIdentity, TState>? scope)
        {
            if (change.TryGetValue(out ItemChange<TKey, TIdentity, TState> itemChange))
            {
                this.change = itemChange;
                this.before = itemChange.Before;
                this.After = itemChange.After;
            }
            else
            {
                this.before = scope is null ? store : store.ScopedTo(scope);
                this.After = this.before;
            }
        }

        internal CollectionSnapshot<TKey, TIdentity, TState> After { get; }

        /// <summary>The keys whose item the change wrote or removed, each one time.</summary>
        /// <remarks>
        ///     A reset names each key of the view, and a view can name a key as a removal
        ///     and an add.
        /// </remarks>
        internal IEnumerable<TKey> ChangedKeys =>
            this.change is null
                ? []
                : this.change.NewStates.Keys.Concat(this.change.RemovedSet.Where(key => !this.change.NewStates.ContainsKey(key)))
                    .Where(this.HasChanged);

        /// <summary>True when <see cref="ChangedKeys" /> has the key.</summary>
        internal bool HasChanged(TKey key)
        {
            if (this.change is null)
            {
                return false;
            }

            if (!this.change.NewStates.TryGet(key: key, value: out TState? state))
            {
                return this.change.RemovedSet.Contains(key);
            }

            return !this.change.IsReset
                || !DerivedCollection.HadTheSameItem(change: this.change, key: key)
                || !DerivedCollection.HadTheSameState(change: this.change, key: key, stateAfter: state);
        }

        /// <summary>True when the side does not have the key, before the transaction and after it.</summary>
        internal bool HasNever(TKey key) => !this.before.ContainsKey(key) && !this.After.ContainsKey(key);

        /// <summary>True when the side has the same item for the key, before the transaction and after it.</summary>
        internal bool KeepsTheItem(TKey key) =>
            this.After.ContainsKey(key)
            && (this.change is null || !this.change.WasAdded(key))
            && (this.change is not { IsReset: true } || DerivedCollection.HadTheSameItem(change: this.change, key: key));
    }
}
