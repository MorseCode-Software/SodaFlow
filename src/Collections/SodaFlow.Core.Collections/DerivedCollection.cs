using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace SodaFlow.Collections;

/// <summary>
///     Makes a collection whose changes come from the changes of other
///     collections, and not from edits.
/// </summary>
/// <remarks>
///     The result is a root. It holds its own store. Its views, its cells for one
///     item, and its order come from
///     <see cref="RootCollection{TKey,TIdentity,TState}" />, as they do for a
///     collection from edits. An operator gives each
///     <see cref="ItemChange{TKey,TIdentity,TState}" /> itself. An edit holds a
///     transform for each key, and the root then resolves it against the store. An
///     operator has the new states, thus that work gives nothing.
/// </remarks>
internal static class DerivedCollection
{
    /// <summary>
    ///     Makes the collection from the changes of its operator.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="keySelector">Makes the key of an item from its immutable part.</param>
    /// <param name="keyEqualityComparer">The equality comparer for keys.</param>
    /// <param name="initial">The first content.</param>
    /// <param name="itemChangesStream">
    ///     The changes. The <c>Before</c> of each one is the content before it.
    /// </param>
    /// <param name="snapshotCell">The content, which is the <c>After</c> of the last change.</param>
    internal static ReactiveCollection<TKey, TIdentity, TState> CreateRoot<TKey, TIdentity, TState>(
        Func<TIdentity, TKey> keySelector,
        IEqualityComparer<TKey> keyEqualityComparer,
        LazySample<CollectionSnapshot<TKey, TIdentity, TState>> initial,
        Stream<ItemChange<TKey, TIdentity, TState>> itemChangesStream,
        Cell<CollectionSnapshot<TKey, TIdentity, TState>> snapshotCell)
        where TKey : notnull
        where TIdentity : notnull
    {
        // The same cell of the shape that a root from edits has.
        Cell<IReadOnlyDictionary<TKey, TIdentity>> shapeCell =
            itemChangesStream
                .ChooseInternal(static change =>
                    change.IsStructural
                        ? MaybeInternal.Some(change.After.Identities)
                        : MaybeInternal<IReadOnlyDictionary<TKey, TIdentity>>.None)
                .HoldLazyImpl(initial.MapImpl(static snapshot => snapshot.Identities));

        return new RootCollection<TKey, TIdentity, TState>(
            keySelector: keySelector,
            keyEqualityComparer: keyEqualityComparer,
            itemChangesStream: itemChangesStream,
            snapshotCell: snapshotCell,
            shapeCell: shapeCell);
    }

    /// <summary>
    ///     Makes the collection of an operator that keeps a value beside its items.
    ///     See <see cref="DerivedContent{TKey,TIdentity,TState,TKept}" />.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TKept">The type of the value that the operator keeps.</typeparam>
    /// <param name="keySelector">Makes the key of an item from its immutable part.</param>
    /// <param name="keyEqualityComparer">The equality comparer for keys.</param>
    /// <param name="initial">The first content.</param>
    /// <param name="stepsStream">The changes, each with the content after it.</param>
    internal static ReactiveCollection<TKey, TIdentity, TState> CreateRoot<TKey, TIdentity, TState, TKept>(
        Func<TIdentity, TKey> keySelector,
        IEqualityComparer<TKey> keyEqualityComparer,
        LazySample<DerivedContent<TKey, TIdentity, TState, TKept>> initial,
        Stream<DerivedStep<TKey, TIdentity, TState, TKept>> stepsStream)
        where TKey : notnull
        where TIdentity : notnull
    {
        Stream<ItemChange<TKey, TIdentity, TState>> itemChangesStream = stepsStream.MapImpl(static step => step.Change);

        LazySample<CollectionSnapshot<TKey, TIdentity, TState>> initialSnapshot =
            initial.MapImpl(static content => content.Snapshot);

        return CreateRoot(
            keySelector: keySelector,
            keyEqualityComparer: keyEqualityComparer,
            initial: initialSnapshot,
            itemChangesStream: itemChangesStream,
            snapshotCell: itemChangesStream.MapImpl(static change => change.After).HoldLazyImpl(initialSnapshot));
    }

    /// <summary>A lazy sample of the content of a source, for the first content of a result.</summary>
    /// <remarks>
    ///     The first content is lazy, as that of each root is. Thus, a loop can close
    ///     first, and an edit in the transaction of the construction is in it.
    ///     This does not read the <c>SnapshotCell</c> of a view. The first read of that
    ///     cell makes it, and it then costs each edit of the view a node. The keys of
    ///     the view and the store of its root give the same content.
    /// </remarks>
    /// <param name="collection">The source.</param>
    internal static LazySample<CollectionSnapshot<TKey, TIdentity, TState>> SampleContentLazy<TKey, TIdentity, TState>(
        ReactiveCollection<TKey, TIdentity, TState> collection)
        where TKey : notnull
        where TIdentity : notnull =>
        collection is RootCollection<TKey, TIdentity, TState>
            ? collection.SnapshotCell.SampleLazyImpl()
            : LazySampleInternal.LiftImpl(
                sample1: collection.Root.SnapshotCell.SampleLazyImpl(),
                sample2: collection.CurrentKeysCell.SampleLazyImpl(),
                f: static (store, keys) => store.ScopedTo(keys));

    /// <summary>
    ///     The keys of a source, for a transaction in which the source does not change.
    ///     An operator then reads the content from these keys and the store. The value
    ///     is null for a root, which has each key of its store.
    /// </summary>
    /// <remarks>
    ///     A read of the keys of a root makes its order by arrival, and an operator
    ///     does not need that order. <see cref="SampleContentLazy" /> tells why an
    ///     operator does not read the <c>SnapshotCell</c> of a view.
    /// </remarks>
    /// <param name="collection">The source.</param>
    internal static Behavior<OrderedKeys<TKey, TIdentity, TState>?> ScopeOf<TKey, TIdentity, TState>(
        ReactiveCollection<TKey, TIdentity, TState> collection)
        where TKey : notnull
        where TIdentity : notnull =>
        collection is RootCollection<TKey, TIdentity, TState>
            ? CellInternal.ConstantImpl<OrderedKeys<TKey, TIdentity, TState>?>(null)
            : collection.CurrentKeysCell.MapImpl(static OrderedKeys<TKey, TIdentity, TState>? (keys) => keys);

    /// <summary>
    ///     The next content of a collection after a change that writes only states.
    /// </summary>
    /// <param name="before">The content before the change.</param>
    /// <param name="newStates">The states to write.</param>
    internal static CollectionSnapshot<TKey, TIdentity, TState> NextStates<TKey, TIdentity, TState>(
        CollectionSnapshot<TKey, TIdentity, TState> before,
        Dictionary<TKey, TState> newStates)
        where TKey : notnull
        where TIdentity : notnull =>
        new(
            identities: before.IdentitiesImpl,
            states: before.StatesImpl.With(updated: newStates, removed: []),
            arrivals: before.ArrivalsImpl,
            nextArrival: before.NextArrival);

    /// <summary>
    ///     The keys that a change of a source adds to a result with the same keys, or
    ///     replaces there, and the keys that it removes from it.
    /// </summary>
    /// <remarks>
    ///     A root names a replaced key only as an add, and a result does the same. The
    ///     change of a view can name a key that stays with the same item as a removal
    ///     and an add, and a reset names each key of the view.
    /// </remarks>
    /// <param name="change">The change of the source.</param>
    internal static (HashSet<TKey> Added, HashSet<TKey> Removed) MembersOf<TKey, TIdentity, TState>(
        ItemChange<TKey, TIdentity, TState> change)
        where TKey : notnull
        where TIdentity : notnull
    {
        if (change.After.Visible is null || !(change.IsReset || change.IsStructural))
        {
            return (change.AddedSet, change.RemovedSet);
        }

        IEqualityComparer<TKey> keyEqualityComparer = change.After.IdentitiesImpl.KeyComparer;
        HashSet<TKey> added = new(keyEqualityComparer);
        HashSet<TKey> removed = new(keyEqualityComparer);

        // ReSharper disable once LoopCanBePartlyConvertedToQuery - A query allocates an iterator and a closure at each change.
        foreach (TKey key in change.IsReset ? change.NewStates.Keys : change.AddedSet)
        {
            if (!HadTheSameItem(change: change, key: key))
            {
                added.Add(key);
            }
        }

        // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator - The same cause.
        foreach (TKey key in change.RemovedSet)
        {
            if (!change.NewStates.ContainsKey(key))
            {
                removed.Add(key);
            }
        }

        return (added, removed);
    }

    /// <summary>
    ///     True when the source had the same item for a key before the change. The
    ///     state of the item can be different.
    /// </summary>
    /// <remarks>
    ///     A change of a view names a key in <c>Added</c> for a replacement, and a
    ///     reset names each key of the view and does not tell the replacements. A
    ///     replacement writes a new identity, a new arrival number, or the two. Each
    ///     write that changes a value makes a new map. Thus, the same two maps on the
    ///     two sides mean the same items, with no comparison of an identity.
    /// </remarks>
    /// <param name="change">The change of the source.</param>
    /// <param name="key">A key that the source holds after the change.</param>
    internal static bool HadTheSameItem<TKey, TIdentity, TState>(
        ItemChange<TKey, TIdentity, TState> change,
        TKey key)
        where TKey : notnull
        where TIdentity : notnull =>
        change.Before.TryGetArrival(key: key, arrival: out long arrivalBefore)
        && ((ReferenceEquals(objA: change.Before.IdentitiesImpl, objB: change.After.IdentitiesImpl)
                && ReferenceEquals(objA: change.Before.ArrivalsImpl, objB: change.After.ArrivalsImpl))
            || (change.After.TryGetArrival(key: key, arrival: out long arrivalAfter)
                && arrivalBefore == arrivalAfter
                && change.Before.IdentitiesImpl.TryGet(key: key, value: out TIdentity? identityBefore)
                && change.After.IdentitiesImpl.TryGet(key: key, value: out TIdentity? identityAfter)
                && SameInstanceComparer<TIdentity>.Instance.Equals(x: identityBefore, y: identityAfter)));

    /// <summary>
    ///     True when the store has the same state for a key on the two sides of a
    ///     change. The key must be on the two sides.
    /// </summary>
    /// <param name="change">The change of the source.</param>
    /// <param name="key">The key.</param>
    /// <param name="stateAfter">The state of the key after the change.</param>
    internal static bool HadTheSameState<TKey, TIdentity, TState>(
        ItemChange<TKey, TIdentity, TState> change,
        TKey key,
        TState stateAfter)
        where TKey : notnull
        where TIdentity : notnull =>
        ReferenceEquals(objA: change.Before.StatesImpl, objB: change.After.StatesImpl)
        || (change.Before.StatesImpl.TryGetState(key: key, state: out TState? stateBefore)
            && SameInstanceComparer<TState>.Instance.Equals(x: stateBefore, y: stateAfter));

    /// <summary>The two parts of the item of a key that the snapshot must have.</summary>
    /// <remarks>
    ///     The change that gives the key gives the snapshot also. Thus, a missing key
    ///     is a defect of this assembly, and this code does not skip it.
    /// </remarks>
    internal static (TIdentity Identity, TState State) PartsOf<TKey, TIdentity, TState>(
        CollectionSnapshot<TKey, TIdentity, TState> snapshot,
        TKey key)
        where TKey : notnull
        where TIdentity : notnull =>
        snapshot.TryGetHalves(key: key, identity: out TIdentity? identity, state: out TState? state)
            ? (identity, state)
            : throw new InvalidOperationException($"Key '{key}' has no item in the snapshot.");

    /// <summary>
    ///     The next content of a collection that has the items of a source with states
    ///     of its own.
    /// </summary>
    /// <remarks>
    ///     A source that is a root holds the same keys as the result. The two then
    ///     share the identity map and the map of the arrivals. The store of a view
    ///     holds more keys than the view. The result then has two maps of its own, and
    ///     this writes them only at an add or a removal. Each item keeps the arrival
    ///     number that the source gives it. Thus, an item that leaves a filter and
    ///     comes back has its position again, as it does in an order by arrival of
    ///     that filter.
    /// </remarks>
    /// <param name="before">The content of the result before the change.</param>
    /// <param name="source">The content of the source after the change.</param>
    /// <param name="newStates">The states to write.</param>
    /// <param name="added">The keys that enter, and the keys of the replaced items.</param>
    /// <param name="removed">The keys that leave.</param>
    internal static CollectionSnapshot<TKey, TIdentity, TResult> Next<TKey, TIdentity, TState, TResult>(
        CollectionSnapshot<TKey, TIdentity, TResult> before,
        CollectionSnapshot<TKey, TIdentity, TState> source,
        Dictionary<TKey, TResult> newStates,
        HashSet<TKey> added,
        HashSet<TKey> removed)
        where TKey : notnull
        where TIdentity : notnull
    {
        ImmutableStateMap<TKey, TResult> states = before.StatesImpl.With(updated: newStates, removed: removed);

        if (source.Visible is null)
        {
            return new CollectionSnapshot<TKey, TIdentity, TResult>(
                identities: source.IdentitiesImpl,
                states: states,
                arrivals: source.ArrivalsImpl,
                nextArrival: source.NextArrival);
        }

        ImmutableDictionary<TKey, TIdentity> identities = before.IdentitiesImpl;
        ImmutableDictionary<TKey, long> arrivals = before.ArrivalsImpl;

        if (added.Count > 0 || removed.Count > 0)
        {
            ImmutableDictionary<TKey, TIdentity>.Builder identitiesBuilder = identities.ToBuilder();
            ImmutableDictionary<TKey, long>.Builder arrivalsBuilder = arrivals.ToBuilder();

            foreach (TKey key in removed)
            {
                identitiesBuilder.Remove(key);
                arrivalsBuilder.Remove(key);
            }

            foreach (TKey key in added)
            {
                identitiesBuilder[key] = PartsOf(snapshot: source, key: key).Identity;
                arrivalsBuilder[key] = ArrivalOf(snapshot: source, key: key);
            }

            identities = identitiesBuilder.ToImmutable();
            arrivals = arrivalsBuilder.ToImmutable();
        }

        return new CollectionSnapshot<TKey, TIdentity, TResult>(
            identities: identities,
            states: states,
            arrivals: arrivals,
            nextArrival: source.NextArrival);
    }

    /// <summary>
    ///     The first content of a collection that has the items of a source with states
    ///     of its own. See
    ///     <see cref="Next{TKey,TIdentity,TState,TResult}" />.
    /// </summary>
    /// <param name="keyEqualityComparer">The equality comparer for keys.</param>
    /// <param name="source">The content of the source.</param>
    /// <param name="states">The state of each key of the source.</param>
    internal static CollectionSnapshot<TKey, TIdentity, TResult> First<TKey, TIdentity, TState, TResult>(
        IEqualityComparer<TKey> keyEqualityComparer,
        CollectionSnapshot<TKey, TIdentity, TState> source,
        Dictionary<TKey, TResult> states)
        where TKey : notnull
        where TIdentity : notnull =>
        Next(
            before: EmptySnapshot<TKey, TIdentity, TResult>(keyEqualityComparer),
            source: source,
            newStates: states,
            // ReSharper disable once UseCollectionExpression - The constructor makes the set with room for each key, and a spread makes it grow.
            added: source.Visible is null ? [] : new HashSet<TKey>(collection: states.Keys, comparer: keyEqualityComparer),
            removed: []);

    /// <summary>The content of a collection with no items.</summary>
    /// <param name="keyEqualityComparer">The equality comparer for keys.</param>
    internal static CollectionSnapshot<TKey, TIdentity, TState> EmptySnapshot<TKey, TIdentity, TState>(
        IEqualityComparer<TKey> keyEqualityComparer)
        where TKey : notnull
        where TIdentity : notnull =>
        new(
            // SameInstanceComparer tells why the map of the identities has a value comparer.
            identities: ImmutableDictionary<TKey, TIdentity>.Empty.WithComparers(
                keyComparer: keyEqualityComparer,
                valueComparer: SameInstanceComparer<TIdentity>.Instance),
            states: ImmutableStateMap<TState>.Create(keyEqualityComparer),
            arrivals: ImmutableDictionary<TKey, long>.Empty.WithComparers(keyEqualityComparer),
            nextArrival: 0);

    /// <summary>
    ///     The next content of a collection that gives its keys their arrival numbers.
    /// </summary>
    /// <param name="before">The content before the change.</param>
    /// <param name="newStates">The states to write.</param>
    /// <param name="added">The items that enter, and the new items of keys that stay.</param>
    /// <param name="entered">
    ///     The keys that enter. Each one is a new arrival, in this sequence.
    /// </param>
    /// <param name="removed">The keys that leave.</param>
    internal static CollectionSnapshot<TKey, TIdentity, TState> Next<TKey, TIdentity, TState>(
        CollectionSnapshot<TKey, TIdentity, TState> before,
        Dictionary<TKey, TState> newStates,
        IReadOnlyCollection<KeyValuePair<TKey, TIdentity>> added,
        IEnumerable<TKey> entered,
        HashSet<TKey> removed)
        where TKey : notnull
        where TIdentity : notnull
    {
        (ImmutableDictionary<TKey, TIdentity> identities, ImmutableDictionary<TKey, long> arrivals, long nextArrival) =
            (before.IdentitiesImpl, before.ArrivalsImpl, before.NextArrival);

        if (added.Count > 0 || removed.Count > 0)
        {
            identities = before.WithIdentities(added: added, removed: removed);
            (arrivals, nextArrival) = before.WithArrivals(added: entered, removed: removed);
        }

        return new CollectionSnapshot<TKey, TIdentity, TState>(
            identities: identities,
            states: before.StatesImpl.With(updated: newStates, removed: removed),
            arrivals: arrivals,
            nextArrival: nextArrival);
    }

    private static long ArrivalOf<TKey, TIdentity, TState>(CollectionSnapshot<TKey, TIdentity, TState> snapshot, TKey key)
        where TKey : notnull
        where TIdentity : notnull =>
        snapshot.TryGetArrival(key: key, arrival: out long arrival)
            ? arrival
            : throw new InvalidOperationException($"Key '{key}' has no arrival in the snapshot.");
}

/// <summary>
///     The items of a collection that an operator makes, and the value that the
///     operator keeps beside them, such as a count of the members of each group.
/// </summary>
/// <remarks>
///     One looped cell holds the two. Thus, a transaction that fails drops the two,
///     and the two always agree.
/// </remarks>
internal sealed class DerivedContent<TKey, TIdentity, TState, TKept>(
    in CollectionSnapshot<TKey, TIdentity, TState> snapshot,
    in TKept kept)
    where TKey : notnull
    where TIdentity : notnull
{
    internal TKept Kept { get; } = kept;

    internal CollectionSnapshot<TKey, TIdentity, TState> Snapshot { get; } = snapshot;
}

/// <summary>One change of such a collection, and its content after the change.</summary>
/// <remarks>
///     The looped cell holds the content and not the step, because the change of the
///     step also holds the content from before it.
/// </remarks>
internal sealed class DerivedStep<TKey, TIdentity, TState, TKept>(
    in ItemChange<TKey, TIdentity, TState> change,
    in TKept kept)
    where TKey : notnull
    where TIdentity : notnull
{
    internal ItemChange<TKey, TIdentity, TState> Change { get; } = change;

    internal DerivedContent<TKey, TIdentity, TState, TKept> Content { get; } = new(snapshot: change.After, kept: kept);
}
