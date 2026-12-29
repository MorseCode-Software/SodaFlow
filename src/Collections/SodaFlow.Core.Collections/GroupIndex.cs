using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace SodaFlow.Collections;

/// <summary>
///     The members of each group of a collection, and the views of single groups.
///     The views of one <see cref="CollectionGroups{TGroup,TKey,TIdentity,TState}" />
///     share one index.
/// </summary>
/// <remarks>
///     <para>
///         A view of a group is a filter that gets only the operations that name its
///         group. The index sorts the operations of each change by group, and
///         <see cref="GroupRouter{TGroup,TKey,TIdentity,TState}" /> sends the change
///         only to the views of the groups that it names. Thus, a view of a different
///         group costs nothing at an edit.
///     </para>
///     <para>
///         The index also lets a view build from the members of its group, and not from
///         each item of the collection. A view does that at its construction, at a
///         reset from above, and when it gets a different group.
///     </para>
/// </remarks>
/// <typeparam name="TGroup">The type of the groups.</typeparam>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
internal sealed class GroupIndex<TGroup, TKey, TIdentity, TState>
    where TGroup : notnull
    where TKey : notnull
    where TIdentity : notnull
{
    private readonly Stream<GroupedChange<TGroup, TKey, TIdentity, TState>> changesStream;
    private readonly ReactiveCollection<TKey, TIdentity, TState> collection;
    private readonly GroupSelector<TGroup, TIdentity, TState> groupSelector;
    private readonly Cell<ImmutableDictionary<TGroup, ImmutableHashSet<TKey>>> membersCell;
    private readonly GroupRouter<TGroup, TKey, TIdentity, TState> router;

    internal GroupIndex(
        TransactionInternal transaction,
        ReactiveCollection<TKey, TIdentity, TState> collection,
        GroupSelector<TGroup, TIdentity, TState> groupSelector)
    {
        this.collection = collection;
        this.groupSelector = groupSelector;

        (this.membersCell, this.changesStream) =
            LoopedCell<ImmutableDictionary<TGroup, ImmutableHashSet<TKey>>>.WithCapturesImpl(
                transaction: transaction,
                state: (Collection: collection, GroupSelector: groupSelector),
                f: static (membersLoopCell, state) =>
                {
                    (ReactiveCollection<TKey, TIdentity, TState> collection,
                        GroupSelector<TGroup, TIdentity, TState> groupSelector) = state;

                    Stream<GroupedChange<TGroup, TKey, TIdentity, TState>> changesStream =
                        collection.KeyChangesStream.SnapshotImpl(
                            behavior: membersLoopCell,
                            f: (change, members) => SortByGroup(change: change, members: members, groupSelector: groupSelector));

                    Cell<ImmutableDictionary<TGroup, ImmutableHashSet<TKey>>> membersCell =
                        changesStream
                            .MapImpl(static change => change.Members)
                            .HoldLazyImpl(
                                DerivedCollection.SampleContentLazy(collection)
                                    .MapImpl(snapshot =>
                                        MembersOf(
                                            keys: snapshot.Identities.Keys,
                                            snapshot: snapshot,
                                            groupSelector: groupSelector)));

                    return (Cell: membersCell, Captures: changesStream);
                });

        this.router =
            new GroupRouter<TGroup, TKey, TIdentity, TState>(
                transaction: transaction,
                sourceStream: this.changesStream,
                comparer: groupSelector.EqualityComparer);
    }

    /// <summary>The number of groups that have a view of their own in the router. Tests read it.</summary>
    internal int RoutedGroupCount => this.router.KeyCount;

    /// <summary>A view of one group, for a group that does not change.</summary>
    internal ReactiveCollection<TKey, TIdentity, TState> View(TransactionInternal transaction, TGroup group) =>
        this.MakeView(
            transaction: transaction,
            inputStream: this.router.StreamFor(
                transaction: transaction,
                key: group,
                project: static change =>
                    MaybeInternal.Some(
                        new GroupInput<TGroup, TKey, TIdentity, TState>(
                            change: MaybeInternal.Some(change),
                            group: MaybeInternal<MaybeInternal<TGroup>>.None))),
            groupCell: CellInternal.ConstantImpl(MaybeInternal.Some(group)));

    /// <summary>
    ///     A view of the group that a cell gives. It gets each change, because an edit
    ///     and a new group can come in one transaction. The router sends a change to
    ///     the group from before that transaction.
    /// </summary>
    internal ReactiveCollection<TKey, TIdentity, TState> View(
        TransactionInternal transaction,
        Cell<MaybeInternal<TGroup>> groupCell) =>
        this.MakeView(
            transaction: transaction,
            inputStream: this.changesStream.MergeMaybesImpl(
                secondStream: groupCell.UpdatesImpl,
                f: static (change, group) => new GroupInput<TGroup, TKey, TIdentity, TState>(change: change, group: group)),
            groupCell: groupCell);

    private static ImmutableDictionary<TGroup, ImmutableHashSet<TKey>> MembersOf(
        IEnumerable<TKey> keys,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot,
        GroupSelector<TGroup, TIdentity, TState> groupSelector)
    {
        Dictionary<TGroup, ImmutableHashSet<TKey>.Builder> members = new(groupSelector.EqualityComparer);

        foreach (TKey key in keys)
        {
            TGroup group = GroupOf(snapshot: snapshot, key: key, groupSelector: groupSelector);

            if (!members.TryGetValue(key: group, value: out ImmutableHashSet<TKey>.Builder? membersOfTheGroup))
            {
                membersOfTheGroup = ImmutableHashSet.CreateBuilder(snapshot.IdentitiesImpl.KeyComparer);
                members.Add(key: group, value: membersOfTheGroup);
            }

            membersOfTheGroup.Add(key);
        }

        return ImmutableDictionary.CreateRange(
            keyComparer: groupSelector.EqualityComparer,
            items: members.Select(static pair =>
                new KeyValuePair<TGroup, ImmutableHashSet<TKey>>(key: pair.Key, value: pair.Value.ToImmutable())));
    }

    private static TGroup GroupOf(
        CollectionSnapshot<TKey, TIdentity, TState> snapshot,
        TKey key,
        GroupSelector<TGroup, TIdentity, TState> groupSelector)
    {
        (TIdentity identity, TState state) = DerivedCollection.PartsOf(snapshot: snapshot, key: key);

        return groupSelector.GroupOf(identity: identity, state: state);
    }

    private static GroupedChange<TGroup, TKey, TIdentity, TState> SortByGroup(
        CollectionViewChange<TKey, TIdentity, TState> change,
        ImmutableDictionary<TGroup, ImmutableHashSet<TKey>> members,
        GroupSelector<TGroup, TIdentity, TState> groupSelector)
    {
        Dictionary<TGroup, List<ViewOperation<TKey>>> operations = new(groupSelector.EqualityComparer);

        if (change.IsReset)
        {
            return new GroupedChange<TGroup, TKey, TIdentity, TState>(
                change: change,
                members: change.ReordersOnly
                    ? members
                    : MembersOf(keys: change.Keys, snapshot: change.After, groupSelector: groupSelector),
                operations: operations);
        }

        ImmutableDictionary<TGroup, ImmutableHashSet<TKey>> membersAfter = members;

        foreach (ViewOperation<TKey> operation in change.Operations)
        {
            switch (operation)
            {
                case ViewInsert<TKey>:
                    Enter(operation: operation, group: GroupOf(snapshot: change.After, key: operation.Key, groupSelector: groupSelector));

                    break;

                case ViewRemove<TKey>:
                    Leave(operation: operation, group: GroupOf(snapshot: change.Before, key: operation.Key, groupSelector: groupSelector));

                    break;

                // An update or a move of an item that goes to a different group is an operation of the two groups. The
                // filter of the one then finds that the item left, and the filter of the other finds that it entered.
                default:
                    TGroup from = GroupOf(snapshot: change.Before, key: operation.Key, groupSelector: groupSelector);
                    TGroup to = GroupOf(snapshot: change.After, key: operation.Key, groupSelector: groupSelector);

                    if (groupSelector.EqualityComparer.Equals(x: from, y: to))
                    {
                        AddOperation(operation: operation, group: to);
                    }
                    else
                    {
                        Leave(operation: operation, group: from);
                        Enter(operation: operation, group: to);
                    }

                    break;
            }
        }

        return new GroupedChange<TGroup, TKey, TIdentity, TState>(
            change: change,
            members: membersAfter,
            operations: operations);

        void AddOperation(ViewOperation<TKey> operation, TGroup group)
        {
            if (!operations.TryGetValue(key: group, value: out List<ViewOperation<TKey>>? operationsOfTheGroup))
            {
                operationsOfTheGroup = [];
                operations.Add(key: group, value: operationsOfTheGroup);
            }

            operationsOfTheGroup.Add(operation);
        }

        void Enter(ViewOperation<TKey> operation, TGroup group)
        {
            AddOperation(operation: operation, group: group);

            ImmutableHashSet<TKey> before =
                membersAfter.TryGet(key: group, value: out ImmutableHashSet<TKey>? membersOfTheGroup)
                    ? membersOfTheGroup
                    : ImmutableHashSet.Create(change.KeyEqualityComparer);

            membersAfter = membersAfter.SetItem(key: group, value: before.Add(operation.Key));
        }

        void Leave(ViewOperation<TKey> operation, TGroup group)
        {
            AddOperation(operation: operation, group: group);

            if (!membersAfter.TryGet(key: group, value: out ImmutableHashSet<TKey>? before) || !before.Contains(operation.Key))
            {
                throw GroupSelector<TGroup, TIdentity, TState>.GaveADifferentGroup();
            }

            ImmutableHashSet<TKey> after = before.Remove(operation.Key);

            membersAfter =
                after.IsEmpty ? membersAfter.Remove(group) : membersAfter.SetItem(key: group, value: after);
        }
    }

    private ReactiveCollection<TKey, TIdentity, TState> MakeView(
        TransactionInternal transaction,
        Stream<GroupInput<TGroup, TKey, TIdentity, TState>> inputStream,
        Cell<MaybeInternal<TGroup>> groupCell) =>
        CollectionViewUtility.CreateGroupView(
            transaction: transaction,
            upstream: this.collection,
            groupSelector: this.groupSelector,
            inputStream: inputStream,
            groupCell: groupCell,
            membersCell: this.membersCell);
}

/// <summary>One change of a collection, with its operations sorted by group.</summary>
internal sealed class GroupedChange<TGroup, TKey, TIdentity, TState>(
    in CollectionViewChange<TKey, TIdentity, TState> change,
    in ImmutableDictionary<TGroup, ImmutableHashSet<TKey>> members,
    in Dictionary<TGroup, List<ViewOperation<TKey>>> operations)
    where TGroup : notnull
    where TKey : notnull
    where TIdentity : notnull
{
    internal CollectionViewChange<TKey, TIdentity, TState> Change { get; } = change;

    /// <summary>The members of each group after the change.</summary>
    internal ImmutableDictionary<TGroup, ImmutableHashSet<TKey>> Members { get; } = members;

    /// <summary>The operations of each group that the change names. A reset has none.</summary>
    internal Dictionary<TGroup, List<ViewOperation<TKey>>> Operations { get; } = operations;
}

/// <summary>
///     The values that came to a view of a group in one transaction: a change of
///     the collection, a different group, or the two together.
/// </summary>
internal sealed class GroupInput<TGroup, TKey, TIdentity, TState>(
    in MaybeInternal<GroupedChange<TGroup, TKey, TIdentity, TState>> change,
    in MaybeInternal<MaybeInternal<TGroup>> group)
    where TGroup : notnull
    where TKey : notnull
    where TIdentity : notnull
{
    internal MaybeInternal<GroupedChange<TGroup, TKey, TIdentity, TState>> Change { get; } = change;

    /// <summary>The new value of the cell of the group, when it changed.</summary>
    internal MaybeInternal<MaybeInternal<TGroup>> Group { get; } = group;
}

/// <summary>Sends each change only to the views of the groups that it names.</summary>
// ReSharper disable once InheritdocConsiderUsage - The summary says what the router does, which the base action does not.
internal sealed class GroupRouter<TGroup, TKey, TIdentity, TState>(
    in TransactionInternal transaction,
    in Stream<GroupedChange<TGroup, TKey, TIdentity, TState>> sourceStream,
    in IEqualityComparer<TGroup> comparer)
    : KeyedRouter<TGroup, GroupedChange<TGroup, TKey, TIdentity, TState>>(
        transaction: transaction,
        sourceStream: sourceStream,
        comparer: comparer)
    where TGroup : notnull
    where TKey : notnull
    where TIdentity : notnull
{
    // A reset names no operation, and each view must hear it.
    private protected override int NamedKeyCost(GroupedChange<TGroup, TKey, TIdentity, TState> change) =>
        change.Change.IsReset ? int.MaxValue : change.Operations.Count;

    private protected override void RouteNamedKeys(
        TransactionInternal transaction,
        GroupedChange<TGroup, TKey, TIdentity, TState> change)
    {
        foreach (KeyValuePair<TGroup, List<ViewOperation<TKey>>> pair in change.Operations)
        {
            this.RouteKey(transaction: transaction, change: change, key: pair.Key);
        }
    }
}
