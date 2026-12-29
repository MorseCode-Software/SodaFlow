using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace SodaFlow.Collections;

/// <summary>
///     The fold of each group of a collection: a collection with one item for each
///     group that has a member.
/// </summary>
/// <remarks>
///     <para>
///         This reads each change and not the store, as
///         <see cref="CollectionFoldUtility" /> does. A change moves the total of only
///         the groups of the items that it names. Thus, the number of groups does not
///         change the cost of an edit.
///     </para>
///     <para>
///         The fold also counts the members of each group, because a total can be zero
///         while the group has a member. An edit that keeps its item in its group
///         does not write the counts.
///     </para>
/// </remarks>
/// <typeparam name="TGroup">The type of the groups.</typeparam>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
/// <typeparam name="TAccumulate">The type of a total.</typeparam>
internal sealed class GroupFold<TGroup, TKey, TIdentity, TState, TAccumulate>(
    in GroupSelector<TGroup, TIdentity, TState> groupSelector,
    in Func<TIdentity, TState, TAccumulate> select,
    in TAccumulate zero,
    in Func<TAccumulate, TAccumulate, TAccumulate> add,
    in Func<TAccumulate, TAccumulate, TAccumulate> subtract)
    where TGroup : notnull
    where TKey : notnull
    where TIdentity : notnull
{
    private readonly Func<TAccumulate, TAccumulate, TAccumulate> add = add;
    private readonly GroupSelector<TGroup, TIdentity, TState> groupSelector = groupSelector;
    private readonly Func<TIdentity, TState, TAccumulate> select = select;
    private readonly Func<TAccumulate, TAccumulate, TAccumulate> subtract = subtract;
    private readonly TAccumulate zero = zero;

    internal ReactiveCollection<TGroup, TGroup, TAccumulate> Create(
        ReactiveCollection<TKey, TIdentity, TState> collection) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) => state.Self.Create(transaction: transaction, collection: state.Collection),
            state: (Self: this, Collection: collection));

    private ReactiveCollection<TGroup, TGroup, TAccumulate> Create(
        TransactionInternal transaction,
        ReactiveCollection<TKey, TIdentity, TState> collection)
    {
        LazySample<DerivedContent<TGroup, TGroup, TAccumulate, ImmutableDictionary<TGroup, int>>> initial =
            DerivedCollection.SampleContentLazy(collection).MapImpl(this.FoldAll);

        (_, Stream<DerivedStep<TGroup, TGroup, TAccumulate, ImmutableDictionary<TGroup, int>>> stepsStream) =
            LoopedCell<DerivedContent<TGroup, TGroup, TAccumulate, ImmutableDictionary<TGroup, int>>>.WithCapturesImpl(
                transaction: transaction,
                state: (Self: this, Collection: collection, Initial: initial),
                f: static (contentLoopCell, state) =>
                {
                    (GroupFold<TGroup, TKey, TIdentity, TState, TAccumulate> self,
                        ReactiveCollection<TKey, TIdentity, TState> collection,
                        LazySample<DerivedContent<TGroup, TGroup, TAccumulate, ImmutableDictionary<TGroup, int>>> initial) = state;

                    Stream<DerivedStep<TGroup, TGroup, TAccumulate, ImmutableDictionary<TGroup, int>>> stepsStream =
                        collection.ItemEditsStream
                            .SnapshotImpl(behavior: contentLoopCell, f: self.FoldChange)
                            .FilterSomeInternal();

                    Cell<DerivedContent<TGroup, TGroup, TAccumulate, ImmutableDictionary<TGroup, int>>> contentCell =
                        stepsStream
                            .MapImpl(static step => step.Content)
                            .HoldLazyImpl(initial);

                    return (Cell: contentCell, Captures: stepsStream);
                });

        return DerivedCollection.CreateRoot(
            // A group is its own identity.
            keySelector: static group => group,
            keyEqualityComparer: this.groupSelector.EqualityComparer,
            initial: initial,
            stepsStream: stepsStream);
    }

    private DerivedContent<TGroup, TGroup, TAccumulate, ImmutableDictionary<TGroup, int>> FoldAll(
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
    {
        IEqualityComparer<TGroup> equalityComparer = this.groupSelector.EqualityComparer;
        Dictionary<TGroup, TAccumulate> totals = new(equalityComparer);
        Dictionary<TGroup, (int Count, long FirstArrival)> members = new(equalityComparer);

        foreach (KeyValuePair<TKey, TState> pair in snapshot.States.Pairs)
        {
            TIdentity identity = DerivedCollection.PartsOf(snapshot: snapshot, key: pair.Key).Identity;
            TGroup group = this.groupSelector.GroupOf(identity: identity, state: pair.Value);
            long arrival = snapshot.ArrivalsImpl[pair.Key];

            totals[group] =
                this.add(
                    arg1: totals.TryGet(key: group, value: out TAccumulate? total) ? total : this.zero,
                    arg2: this.select(arg1: identity, arg2: pair.Value));

            members[group] =
                members.TryGetValue(key: group, value: out (int Count, long FirstArrival) found)
                    ? (Count: found.Count + 1, FirstArrival: Math.Min(val1: found.FirstArrival, val2: arrival))
                    : (Count: 1, FirstArrival: arrival);
        }

        // The store gives its items in no sequence. The groups come in the sequence of their first members.
        List<TGroup> groups = [.. members.OrderBy(static pair => pair.Value.FirstArrival).Select(static pair => pair.Key)];

        return new DerivedContent<TGroup, TGroup, TAccumulate, ImmutableDictionary<TGroup, int>>(
            snapshot: DerivedCollection.Next(
                before: DerivedCollection.EmptySnapshot<TGroup, TGroup, TAccumulate>(equalityComparer),
                newStates: totals,
                added: [.. groups.Select(ItemOf)],
                entered: groups,
                removed: []),
            kept: ImmutableDictionary.CreateRange(
                keyComparer: equalityComparer,
                items: members.Select(static pair => new KeyValuePair<TGroup, int>(key: pair.Key, value: pair.Value.Count))));
    }

    private MaybeInternal<DerivedStep<TGroup, TGroup, TAccumulate, ImmutableDictionary<TGroup, int>>> FoldChange(
        ItemChange<TKey, TIdentity, TState> change,
        DerivedContent<TGroup, TGroup, TAccumulate, ImmutableDictionary<TGroup, int>> before)
    {
        Totals totals = new(fold: this, before: before);

        foreach (KeyValuePair<TKey, TState> pair in change.NewStates)
        {
            TIdentity identity = DerivedCollection.PartsOf(snapshot: change.After, key: pair.Key).Identity;

            if (!change.Before.TryGetHalves(key: pair.Key, identity: out TIdentity? wasIdentity, state: out TState? was))
            {
                totals.Add(identity: identity, state: pair.Value);

                continue;
            }

            // A reset names each key of the view. An item that did not change adds what it removes.
            if (change.IsReset
                && DerivedCollection.HadTheSameItem(change: change, key: pair.Key)
                && DerivedCollection.HadTheSameState(change: change, key: pair.Key, stateAfter: pair.Value))
            {
                continue;
            }

            totals.Replace(wasIdentity: wasIdentity, was: was, identity: identity, state: pair.Value);
        }

        foreach (TKey key in change.RemovedSet)
        {
            // A view can name a key as a removal and an add. The loop above read that key.
            if (!change.NewStates.ContainsKey(key)
                && change.Before.TryGetHalves(key: key, identity: out TIdentity? wasIdentity, state: out TState? was))
            {
                totals.Remove(identity: wasIdentity, state: was);
            }
        }

        return totals.ToStep();
    }

    // A group is its own identity.
    private static KeyValuePair<TGroup, TGroup> ItemOf(TGroup group) => new(key: group, value: group);

    /// <summary>The totals that one change moves.</summary>
    private sealed class Totals(
        in GroupFold<TGroup, TKey, TIdentity, TState, TAccumulate> fold,
        in DerivedContent<TGroup, TGroup, TAccumulate, ImmutableDictionary<TGroup, int>> before)
    {
        private readonly DerivedContent<TGroup, TGroup, TAccumulate, ImmutableDictionary<TGroup, int>> before = before;
        private readonly GroupFold<TGroup, TKey, TIdentity, TState, TAccumulate> fold = fold;

        private readonly Dictionary<TGroup, TAccumulate> newStates = new(fold.groupSelector.EqualityComparer);

        /// <summary>
        ///     The members that each group gets, less the members that it loses, or null
        ///     while each item stays in its group. Most edits keep the item in its group.
        /// </summary>
        private Dictionary<TGroup, int>? gained;

        internal void Add(TIdentity identity, TState state) =>
            this.Count(group: this.AddTotal(identity: identity, state: state), members: 1);

        internal void Remove(TIdentity identity, TState state) =>
            this.Count(group: this.SubtractTotal(identity: identity, state: state), members: -1);

        internal void Replace(TIdentity wasIdentity, TState was, TIdentity identity, TState state)
        {
            TGroup from = this.SubtractTotal(identity: wasIdentity, state: was);
            TGroup to = this.AddTotal(identity: identity, state: state);

            if (!this.fold.groupSelector.EqualityComparer.Equals(x: from, y: to))
            {
                this.Count(group: from, members: -1);
                this.Count(group: to, members: 1);
            }
        }

        internal MaybeInternal<DerivedStep<TGroup, TGroup, TAccumulate, ImmutableDictionary<TGroup, int>>> ToStep()
        {
            if (this.newStates.Count == 0)
            {
                return MaybeInternal<DerivedStep<TGroup, TGroup, TAccumulate, ImmutableDictionary<TGroup, int>>>.None;
            }

            IEqualityComparer<TGroup> equalityComparer = this.fold.groupSelector.EqualityComparer;
            HashSet<TGroup> added = new(equalityComparer);
            HashSet<TGroup> removed = new(equalityComparer);
            ImmutableDictionary<TGroup, int> counts = this.CountsAfter(added: added, removed: removed);
            CollectionSnapshot<TGroup, TGroup, TAccumulate> snapshot = this.before.Snapshot;

            return MaybeInternal.Some(
                new DerivedStep<TGroup, TGroup, TAccumulate, ImmutableDictionary<TGroup, int>>(
                    change: new ItemChange<TGroup, TGroup, TAccumulate>(
                        before: snapshot,
                        after: DerivedCollection.Next(
                            before: snapshot,
                            newStates: this.newStates,
                            added: [.. added.Select(ItemOf)],
                            entered: added,
                            removed: removed),
                        newStates: this.newStates,
                        added: added,
                        removed: removed,
                        isReset: false),
                    kept: counts));
        }

        // This gives the group in the spelling that the store has, or that this change has for a new group.
        private TGroup AddTotal(TIdentity identity, TState state)
        {
            TGroup group = this.fold.groupSelector.GroupOf(identity: identity, state: state);

            if (!this.TryGetTotal(group: ref group, total: out TAccumulate? total))
            {
                total = this.fold.zero;
            }

            this.newStates[group] = this.fold.add(arg1: total, arg2: this.fold.select(arg1: identity, arg2: state));

            return group;
        }

        private void Count(TGroup group, int members)
        {
            this.gained ??= new Dictionary<TGroup, int>(this.fold.groupSelector.EqualityComparer);
            this.gained.TryGetValue(key: group, value: out int gainedBefore);
            this.gained[group] = gainedBefore + members;
        }

        /// <summary>
        ///     The members of each group after the change. This also gives the groups
        ///     that enter and leave, and takes the total of a group that leaves out of
        ///     the new states.
        /// </summary>
        private ImmutableDictionary<TGroup, int> CountsAfter(
            // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the class, which the one caller gives.
            HashSet<TGroup> added,
            // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the class, which the one caller gives.
            HashSet<TGroup> removed)
        {
            if (this.gained is null)
            {
                return this.before.Kept;
            }

            ImmutableDictionary<TGroup, int>.Builder counts = this.before.Kept.ToBuilder();

            foreach (KeyValuePair<TGroup, int> pair in this.gained)
            {
                counts.TryGetValue(key: pair.Key, value: out int countBefore);
                int count = countBefore + pair.Value;

                switch (count)
                {
                    // A group with no member lost one. Only a different answer for the same item can do that.
                    case < 0:
                    case 0 when countBefore == 0:
                        throw GroupSelector<TGroup, TIdentity, TState>.GaveADifferentGroup();

                    case 0:
                        counts.Remove(pair.Key);
                        this.newStates.Remove(pair.Key);
                        removed.Add(pair.Key);

                        break;

                    default:
                        counts[pair.Key] = count;

                        if (countBefore == 0)
                        {
                            added.Add(pair.Key);
                        }

                        break;
                }
            }

            return counts.ToImmutable();
        }

        private TGroup SubtractTotal(TIdentity identity, TState state)
        {
            TGroup group = this.fold.groupSelector.GroupOf(identity: identity, state: state);

            if (!this.TryGetTotal(group: ref group, total: out TAccumulate? total))
            {
                throw GroupSelector<TGroup, TIdentity, TState>.GaveADifferentGroup();
            }

            this.newStates[group] = this.fold.subtract(arg1: total, arg2: this.fold.select(arg1: identity, arg2: state));

            return group;
        }

        /// <summary>
        ///     The total of a group now. This gives <paramref name="group" /> the
        ///     spelling that the group has in the store.
        /// </summary>
        private bool TryGetTotal(ref TGroup group, [NotNullWhen(true)] out TAccumulate? total)
        {
            if (this.newStates.TryGet(key: group, value: out total))
            {
                return true;
            }

            CollectionSnapshot<TGroup, TGroup, TAccumulate> snapshot = this.before.Snapshot;

            if (!snapshot.IdentitiesImpl.TryGetKey(equalKey: group, actualKey: out TGroup spelling))
            {
                return false;
            }

            group = spelling;

            return snapshot.StatesImpl.TryGetState(key: group, state: out total);
        }
    }
}
