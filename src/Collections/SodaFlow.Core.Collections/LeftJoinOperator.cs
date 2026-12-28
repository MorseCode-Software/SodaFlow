using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace SodaFlow.Collections;

/// <summary>
///     The left join of two collections: the items of the left side, each with a
///     state that also reads the item of the right side that it names. The C#
///     wrapper and the F# wrapper use it through their own surfaces.
/// </summary>
/// <remarks>
///     <para>
///         An edit of the left side makes new states only for the items that it names.
///         An edit of the right side makes them for the items that name its keys. The
///         join keeps an index from each right key to the left keys that name it. Thus,
///         it does not read the other items of the left side.
///     </para>
///     <para>
///         The two changes of a transaction come to one step. Thus, the function runs
///         one time for an item, and reads the two sides after the transaction.
///     </para>
/// </remarks>
/// <typeparam name="TKey">The type of the keys of the left side.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item of the left side.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item of the left side.</typeparam>
/// <typeparam name="TOtherKey">The type of the keys of the right side.</typeparam>
/// <typeparam name="TOtherIdentity">The type of the immutable part of an item of the right side.</typeparam>
/// <typeparam name="TOtherState">The type of the mutable part of an item of the right side.</typeparam>
/// <typeparam name="TResult">The type of the mutable part of an item of the result.</typeparam>
internal sealed class LeftJoinOperator<TKey, TIdentity, TState, TOtherKey, TOtherIdentity, TOtherState, TResult>(
    in Func<TIdentity, TState, MaybeInternal<TOtherKey>> otherKeySelector,
    in Func<TIdentity, TState, Item<TOtherIdentity, TOtherState>?, TResult> f,
    in IEqualityComparer<TKey> keyEqualityComparer,
    in IEqualityComparer<TOtherKey> otherKeyEqualityComparer)
    where TKey : notnull
    where TIdentity : notnull
    where TOtherKey : notnull
    where TOtherIdentity : notnull
{
    private readonly Func<TIdentity, TState, Item<TOtherIdentity, TOtherState>?, TResult> f = f;
    private readonly IEqualityComparer<TKey> keyEqualityComparer = keyEqualityComparer;
    private readonly IEqualityComparer<TOtherKey> otherKeyEqualityComparer = otherKeyEqualityComparer;
    private readonly Func<TIdentity, TState, MaybeInternal<TOtherKey>> otherKeySelector = otherKeySelector;

    internal static ReactiveCollection<TKey, TIdentity, TResult> LeftJoinImpl(
        ReactiveCollection<TKey, TIdentity, TState> collection,
        ReactiveCollection<TOtherKey, TOtherIdentity, TOtherState> other,
        Func<TIdentity, TState, MaybeInternal<TOtherKey>> otherKeySelector,
        Func<TIdentity, TState, Item<TOtherIdentity, TOtherState>?, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Join.Create(transaction: transaction, collection: state.Collection, other: state.Other),
            state: (
                Collection: collection,
                Other: other,
                Join: new LeftJoinOperator<TKey, TIdentity, TState, TOtherKey, TOtherIdentity, TOtherState, TResult>(
                    otherKeySelector: otherKeySelector,
                    f: f,
                    keyEqualityComparer: collection.Root.KeyEqualityComparer,
                    otherKeyEqualityComparer: other.Root.KeyEqualityComparer)));

    private ReactiveCollection<TKey, TIdentity, TResult> Create(
        TransactionInternal transaction,
        ReactiveCollection<TKey, TIdentity, TState> collection,
        ReactiveCollection<TOtherKey, TOtherIdentity, TOtherState> other)
    {
        LazySample<DerivedContent<TKey, TIdentity, TResult, ImmutableDictionary<TOtherKey, KeySet<TKey>>>> initial =
            LazySampleInternal.LiftImpl(
                sample1: DerivedCollection.SampleContentLazy(collection),
                sample2: DerivedCollection.SampleContentLazy(other),
                f: this.JoinAll);

        (_, Stream<DerivedStep<TKey, TIdentity, TResult, ImmutableDictionary<TOtherKey, KeySet<TKey>>>> stepsStream) =
            LoopedCell<DerivedContent<TKey, TIdentity, TResult, ImmutableDictionary<TOtherKey, KeySet<TKey>>>>.WithCapturesImpl(
                transaction: transaction,
                state: (Self: this, Collection: collection, Other: other, Initial: initial),
                f: static (contentLoopCell, state) =>
                {
                    (LeftJoinOperator<TKey, TIdentity, TState, TOtherKey, TOtherIdentity, TOtherState, TResult> self,
                        ReactiveCollection<TKey, TIdentity, TState> collection,
                        ReactiveCollection<TOtherKey, TOtherIdentity, TOtherState> other,
                        LazySample<DerivedContent<TKey, TIdentity, TResult, ImmutableDictionary<TOtherKey, KeySet<TKey>>>> initial) = state;

                    Stream<DerivedStep<TKey, TIdentity, TResult, ImmutableDictionary<TOtherKey, KeySet<TKey>>>> stepsStream =
                        collection.ItemEditsStream
                            .MergeMaybesImpl(
                                secondStream: other.ItemEditsStream,
                                f: static (change, otherChange) => (Change: change, OtherChange: otherChange))
                            .SnapshotImpl(
                                firstBehavior: contentLoopCell,
                                secondBehavior: collection.Root.SnapshotCell,
                                thirdBehavior: other.Root.SnapshotCell,
                                fourthBehavior: DerivedCollection.ScopeOf(other),
                                f: (input, before, storeBefore, otherStoreBefore, otherScopeBefore) =>
                                    self.JoinChange(
                                        change: input.Change,
                                        otherChange: input.OtherChange,
                                        before: before,
                                        storeBefore: storeBefore,
                                        otherStoreBefore: otherStoreBefore,
                                        otherScopeBefore: otherScopeBefore))
                            .FilterSomeInternal();

                    Cell<DerivedContent<TKey, TIdentity, TResult, ImmutableDictionary<TOtherKey, KeySet<TKey>>>> contentCell =
                        stepsStream
                            .MapImpl(static step => step.Content)
                            .HoldLazyImpl(initial);

                    return (Cell: contentCell, Captures: stepsStream);
                });

        return DerivedCollection.CreateRoot(
            keySelector: collection.Root.KeySelector,
            keyEqualityComparer: this.keyEqualityComparer,
            initial: initial,
            stepsStream: stepsStream);
    }

    private static Item<TOtherIdentity, TOtherState>? ItemOf(
        CollectionSnapshot<TOtherKey, TOtherIdentity, TOtherState> other,
        MaybeInternal<TOtherKey> otherKey) =>
        otherKey.TryGetValue(out TOtherKey key)
        && other.TryGetItem(key: key, item: out Item<TOtherIdentity, TOtherState>? item)
            ? item
            : null;

    private DerivedContent<TKey, TIdentity, TResult, ImmutableDictionary<TOtherKey, KeySet<TKey>>> JoinAll(
        CollectionSnapshot<TKey, TIdentity, TState> collection,
        CollectionSnapshot<TOtherKey, TOtherIdentity, TOtherState> other)
    {
        Dictionary<TKey, TResult> states = new(this.keyEqualityComparer);
        Dictionary<TOtherKey, List<TKey>> index = new(this.otherKeyEqualityComparer);

        foreach (KeyValuePair<TKey, TState> pair in collection.States.Pairs)
        {
            TIdentity identity = DerivedCollection.PartsOf(snapshot: collection, key: pair.Key).Identity;
            MaybeInternal<TOtherKey> otherKey = this.OtherKeyOf(identity: identity, state: pair.Value);

            states.Add(
                key: pair.Key,
                value: this.f(arg1: identity, arg2: pair.Value, arg3: ItemOf(other: other, otherKey: otherKey)));

            if (otherKey.TryGetValue(out TOtherKey named))
            {
                if (!index.TryGetValue(key: named, value: out List<TKey>? keys))
                {
                    keys = [];
                    index.Add(key: named, value: keys);
                }

                keys.Add(pair.Key);
            }
        }

        return new DerivedContent<TKey, TIdentity, TResult, ImmutableDictionary<TOtherKey, KeySet<TKey>>>(
            snapshot: DerivedCollection.First(
                keyEqualityComparer: this.keyEqualityComparer,
                source: collection,
                states: states),
            kept: ImmutableDictionary.CreateRange(
                keyComparer: this.otherKeyEqualityComparer,
                // The dictionary compares an old value with a new one, and the default comparer of a struct boxes the two.
                valueComparer: SameInstanceComparer<KeySet<TKey>>.Instance,
                items: index.Select(pair =>
                    new KeyValuePair<TOtherKey, KeySet<TKey>>(
                        key: pair.Key,
                        value: KeySet<TKey>.Create(keys: pair.Value, keyEqualityComparer: this.keyEqualityComparer)))));
    }

    private MaybeInternal<DerivedStep<TKey, TIdentity, TResult, ImmutableDictionary<TOtherKey, KeySet<TKey>>>> JoinChange(
        MaybeInternal<ItemChange<TKey, TIdentity, TState>> change,
        MaybeInternal<ItemChange<TOtherKey, TOtherIdentity, TOtherState>> otherChange,
        DerivedContent<TKey, TIdentity, TResult, ImmutableDictionary<TOtherKey, KeySet<TKey>>> before,
        CollectionSnapshot<TKey, TIdentity, TState> storeBefore,
        CollectionSnapshot<TOtherKey, TOtherIdentity, TOtherState> otherStoreBefore,
        OrderedKeys<TOtherKey, TOtherIdentity, TOtherState>? otherScopeBefore)
    {
        bool hasChange = change.TryGetValue(out ItemChange<TKey, TIdentity, TState> itemChange);
        bool hasOtherChange = otherChange.TryGetValue(out ItemChange<TOtherKey, TOtherIdentity, TOtherState> otherItemChange);
        Dictionary<TKey, TResult> newStates = new(this.keyEqualityComparer);

        CollectionSnapshot<TOtherKey, TOtherIdentity, TOtherState> other =
            hasOtherChange ? otherItemChange.After
            : otherScopeBefore is null ? otherStoreBefore
            : otherStoreBefore.ScopedTo(otherScopeBefore);

        (HashSet<TKey> added, HashSet<TKey> removed) =
            hasChange ? DerivedCollection.MembersOf(itemChange) : (Added: [], Removed: []);

        ImmutableDictionary<TOtherKey, KeySet<TKey>> index =
            hasChange
                ? this.JoinEdits(change: itemChange, other: other, added: added, newStates: newStates, index: before.Kept)
                : before.Kept;

        if (hasOtherChange)
        {
            this.JoinOtherEdits(
                otherChange: otherItemChange,
                storeBefore: storeBefore,
                newStates: newStates,
                index: index);
        }

        if (newStates.Count == 0 && removed.Count == 0)
        {
            return MaybeInternal<DerivedStep<TKey, TIdentity, TResult, ImmutableDictionary<TOtherKey, KeySet<TKey>>>>.None;
        }

        return MaybeInternal.Some(
            new DerivedStep<TKey, TIdentity, TResult, ImmutableDictionary<TOtherKey, KeySet<TKey>>>(
                change: new ItemChange<TKey, TIdentity, TResult>(
                    before: before.Snapshot,
                    after: hasChange
                        ? DerivedCollection.Next(
                            before: before.Snapshot,
                            source: itemChange.After,
                            newStates: newStates,
                            added: added,
                            removed: removed)
                        : DerivedCollection.NextStates(before: before.Snapshot, newStates: newStates),
                    newStates: newStates,
                    added: added,
                    removed: removed,
                    isReset: false),
                kept: index));
    }

    /// <summary>
    ///     Writes the new states of the items that an edit of the left side names, and
    ///     gives the next index.
    /// </summary>
    private ImmutableDictionary<TOtherKey, KeySet<TKey>> JoinEdits(
        ItemChange<TKey, TIdentity, TState> change,
        CollectionSnapshot<TOtherKey, TOtherIdentity, TOtherState> other,
        // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the class, which the one caller gives.
        HashSet<TKey> added,
        // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the class, which the one caller gives.
        Dictionary<TKey, TResult> newStates,
        ImmutableDictionary<TOtherKey, KeySet<TKey>> index)
    {
        ImmutableDictionary<TOtherKey, KeySet<TKey>> indexAfter = index;

        foreach (KeyValuePair<TKey, TState> pair in change.NewStates)
        {
            // A reset names each key of the view.
            if (change.IsReset
                && !added.Contains(pair.Key)
                && DerivedCollection.HadTheSameState(change: change, key: pair.Key, stateAfter: pair.Value))
            {
                continue;
            }

            TIdentity identity = DerivedCollection.PartsOf(snapshot: change.After, key: pair.Key).Identity;
            MaybeInternal<TOtherKey> otherKey = this.OtherKeyOf(identity: identity, state: pair.Value);

            MaybeInternal<TOtherKey> otherKeyBefore =
                change.Before.TryGetHalves(key: pair.Key, identity: out TIdentity? identityBefore, state: out TState? stateBefore)
                    ? this.OtherKeyOf(identity: identityBefore, state: stateBefore)
                    : MaybeInternal<TOtherKey>.None;

            indexAfter = this.Reindex(index: indexAfter, key: pair.Key, from: otherKeyBefore, to: otherKey);

            newStates.Add(
                key: pair.Key,
                value: this.f(arg1: identity, arg2: pair.Value, arg3: ItemOf(other: other, otherKey: otherKey)));
        }

        foreach (TKey key in change.RemovedSet)
        {
            // A view can name a key as a removal and an add. The loop above read that key.
            if (!change.NewStates.ContainsKey(key)
                && change.Before.TryGetHalves(key: key, identity: out TIdentity? identityBefore, state: out TState? stateBefore))
            {
                indexAfter =
                    this.Reindex(
                        index: indexAfter,
                        key: key,
                        from: this.OtherKeyOf(identity: identityBefore, state: stateBefore),
                        to: MaybeInternal<TOtherKey>.None);
            }
        }

        return indexAfter;
    }

    /// <summary>
    ///     Writes the new states of the items that name a key of an edit of the right
    ///     side. An item that the edit of the left side names has its new state. Each
    ///     other item did not change, thus the store from before the transaction has it.
    /// </summary>
    private void JoinOtherEdits(
        ItemChange<TOtherKey, TOtherIdentity, TOtherState> otherChange,
        CollectionSnapshot<TKey, TIdentity, TState> storeBefore,
        // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the class, which the one caller gives.
        Dictionary<TKey, TResult> newStates,
        ImmutableDictionary<TOtherKey, KeySet<TKey>> index)
    {
        (HashSet<TOtherKey> otherAdded, _) = DerivedCollection.MembersOf(otherChange);

        foreach (TOtherKey otherKey in otherChange.ChangedKeys)
        {
            if (!index.TryGetValue(key: otherKey, value: out KeySet<TKey> keys)
                || (otherChange.IsReset
                    && !otherAdded.Contains(otherKey)
                    && otherChange.NewStates.TryGet(key: otherKey, value: out TOtherState? otherState)
                    && DerivedCollection.HadTheSameState(change: otherChange, key: otherKey, stateAfter: otherState)))
            {
                continue;
            }

            // The items of one right key share one object.
            Item<TOtherIdentity, TOtherState>? item =
                ItemOf(other: otherChange.After, otherKey: MaybeInternal.Some(otherKey));

            // ReSharper disable once LoopCanBePartlyConvertedToQuery - A query allocates an iterator and a closure for each key.
            foreach (TKey key in keys.Keys)
            {
                if (!newStates.ContainsKey(key))
                {
                    (TIdentity identity, TState state) = DerivedCollection.PartsOf(snapshot: storeBefore, key: key);
                    newStates.Add(key: key, value: this.f(arg1: identity, arg2: state, arg3: item));
                }
            }
        }
    }

    private MaybeInternal<TOtherKey> OtherKeyOf(TIdentity identity, TState state)
    {
        MaybeInternal<TOtherKey> otherKey = this.otherKeySelector(arg1: identity, arg2: state);

        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract - The function of a user can give null.
        return otherKey.TryGetValue(out TOtherKey key) && key is null
            ? throw new InvalidOperationException(
                "The otherKeySelector of LeftJoin gave null. For an item that names no key, use the form whose function gives an "
                + "optional key.")
            : otherKey;
    }

    private ImmutableDictionary<TOtherKey, KeySet<TKey>> Reindex(
        ImmutableDictionary<TOtherKey, KeySet<TKey>> index,
        TKey key,
        MaybeInternal<TOtherKey> from,
        MaybeInternal<TOtherKey> to)
    {
        bool hasFrom = from.TryGetValue(out TOtherKey fromKey);
        bool hasTo = to.TryGetValue(out TOtherKey toKey);

        if (hasFrom && hasTo && this.otherKeyEqualityComparer.Equals(x: fromKey, y: toKey))
        {
            return index;
        }

        ImmutableDictionary<TOtherKey, KeySet<TKey>> indexAfter = index;

        if (hasFrom)
        {
            if (!indexAfter.TryGetValue(key: fromKey, value: out KeySet<TKey> keys)
                || !keys.Contains(key: key, keyEqualityComparer: this.keyEqualityComparer))
            {
                throw new InvalidOperationException(
                    "The otherKeySelector of LeftJoin gave two different keys for one item. It must give the same key for the "
                    + "same identity and state each time. A key can change only with an edit of the item.");
            }

            indexAfter =
                keys.Remove(key).TryGetValue(out KeySet<TKey> rest)
                    ? indexAfter.SetItem(key: fromKey, value: rest)
                    : indexAfter.Remove(fromKey);
        }

        if (hasTo)
        {
            indexAfter =
                indexAfter.SetItem(
                    key: toKey,
                    value: indexAfter.TryGetValue(key: toKey, value: out KeySet<TKey> keysBefore)
                        ? keysBefore.Add(key: key, keyEqualityComparer: this.keyEqualityComparer)
                        : KeySet<TKey>.Of(key));
        }

        return indexAfter;
    }
}
