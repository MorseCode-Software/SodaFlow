using System;
using System.Collections.Generic;
using System.Linq;

namespace SodaFlow.Collections;

/// <summary>
///     The map of the states of a collection. The C# wrapper and the F# wrapper
///     use it through their own surfaces.
/// </summary>
internal static class MapStatesUtility
{
    /// <summary>
    ///     A collection with the items of <paramref name="collection" />, each with
    ///     the state that <paramref name="f" /> gives.
    /// </summary>
    /// <remarks>
    ///     This reads the edits of the source and not a change of its order, because
    ///     the result is in the order of arrival. The function runs one time for each
    ///     new state, and the result keeps the state that it gives.
    /// </remarks>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item of the source.</typeparam>
    /// <typeparam name="TResult">The type of the mutable part of an item of the result.</typeparam>
    /// <param name="collection">The source.</param>
    /// <param name="f">Makes the state of an item of the result from the item of the source.</param>
    internal static ReactiveCollection<TKey, TIdentity, TResult> MapStatesImpl<TKey, TIdentity, TState, TResult>(
        ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TIdentity, TState, TResult> f)
        where TKey : notnull
        where TIdentity : notnull =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                MapStates(transaction: transaction, collection: state.Collection, f: state.F),
            state: (Collection: collection, F: f));

    private static ReactiveCollection<TKey, TIdentity, TResult> MapStates<TKey, TIdentity, TState, TResult>(
        TransactionInternal transaction,
        ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TIdentity, TState, TResult> f)
        where TKey : notnull
        where TIdentity : notnull
    {
        LazySample<CollectionSnapshot<TKey, TIdentity, TResult>> initial =
            DerivedCollection.SampleContentLazy(collection).MapImpl(snapshot => MapAll(source: snapshot, f: f));

        (Cell<CollectionSnapshot<TKey, TIdentity, TResult>> snapshotCell,
            Stream<ItemChange<TKey, TIdentity, TResult>> itemChangesStream) =
            LoopedCell<CollectionSnapshot<TKey, TIdentity, TResult>>.WithCapturesImpl(
                transaction: transaction,
                state: (Collection: collection, F: f, Initial: initial),
                f: static (snapshotLoopCell, state) =>
                {
                    (ReactiveCollection<TKey, TIdentity, TState> collection,
                        Func<TIdentity, TState, TResult> f,
                        LazySample<CollectionSnapshot<TKey, TIdentity, TResult>> initial) = state;

                    Stream<ItemChange<TKey, TIdentity, TResult>> itemChangesStream =
                        collection.ItemEditsStream
                            .SnapshotImpl(
                                behavior: snapshotLoopCell,
                                f: (change, before) => MapChange(change: change, before: before, f: f))
                            .FilterSomeInternal();

                    Cell<CollectionSnapshot<TKey, TIdentity, TResult>> snapshotCell =
                        itemChangesStream
                            .MapImpl(static change => change.After)
                            .HoldLazyImpl(initial);

                    return (Cell: snapshotCell, Captures: itemChangesStream);
                });

        return DerivedCollection.CreateRoot(
            keySelector: collection.Root.KeySelector,
            keyEqualityComparer: collection.Root.KeyEqualityComparer,
            initial: initial,
            itemChangesStream: itemChangesStream,
            snapshotCell: snapshotCell);
    }

    private static CollectionSnapshot<TKey, TIdentity, TResult> MapAll<TKey, TIdentity, TState, TResult>(
        CollectionSnapshot<TKey, TIdentity, TState> source,
        Func<TIdentity, TState, TResult> f)
        where TKey : notnull
        where TIdentity : notnull
    {
        IEqualityComparer<TKey> keyEqualityComparer = source.IdentitiesImpl.KeyComparer;

        Dictionary<TKey, TResult> states =
            source.States.Pairs.ToDictionary(
                keySelector: static pair => pair.Key,
                elementSelector: pair =>
                    f(arg1: DerivedCollection.PartsOf(snapshot: source, key: pair.Key).Identity, arg2: pair.Value),
                comparer: keyEqualityComparer);

        return DerivedCollection.First(keyEqualityComparer: keyEqualityComparer, source: source, states: states);
    }

    private static MaybeInternal<ItemChange<TKey, TIdentity, TResult>> MapChange<TKey, TIdentity, TState, TResult>(
        ItemChange<TKey, TIdentity, TState> change,
        CollectionSnapshot<TKey, TIdentity, TResult> before,
        Func<TIdentity, TState, TResult> f)
        where TKey : notnull
        where TIdentity : notnull
    {
        IEqualityComparer<TKey> keyEqualityComparer = change.After.IdentitiesImpl.KeyComparer;
        Dictionary<TKey, TResult> newStates = new(comparer: keyEqualityComparer);
        (HashSet<TKey> added, HashSet<TKey> removed) = DerivedCollection.MembersOf(change);

        // ReSharper disable once LoopCanBeConvertedToQuery - A query allocates an iterator and a closure at each change.
        foreach (KeyValuePair<TKey, TState> pair in change.NewStates)
        {
            // A reset names each key of the view. The function then runs only for the items that changed.
            if (change.IsReset
                && !added.Contains(pair.Key)
                && DerivedCollection.HadTheSameState(change: change, key: pair.Key, stateAfter: pair.Value))
            {
                continue;
            }

            newStates.Add(
                key: pair.Key,
                value: f(
                    arg1: DerivedCollection.PartsOf(snapshot: change.After, key: pair.Key).Identity,
                    arg2: pair.Value));
        }

        return newStates.Count == 0 && removed.Count == 0
            ? MaybeInternal<ItemChange<TKey, TIdentity, TResult>>.None
            : MaybeInternal.Some(
                new ItemChange<TKey, TIdentity, TResult>(
                    before: before,
                    after: DerivedCollection.Next(
                        before: before,
                        source: change.After,
                        newStates: newStates,
                        added: added,
                        removed: removed),
                    newStates: newStates,
                    added: added,
                    removed: removed,
                    isReset: false));
    }
}
