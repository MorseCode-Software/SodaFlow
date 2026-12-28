using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow.Collections;

/// <summary>
///     The C# surface of the groups of a collection. See
///     <see cref="CollectionGroups{TGroup,TKey,TIdentity,TState}" />.
/// </summary>
[PublicAPI]
public static class CollectionGroupExtensionMethods
{
    /// <summary>
    ///     Puts each item into the group that a function gives. The groups compare
    ///     with their default equality comparer.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TGroup">The type of the groups.</typeparam>
    /// <param name="collection">The collection or view to group.</param>
    /// <param name="groupSelector">
    ///     Gives the group of an item. It must give the same group for the same item
    ///     each time.
    /// </param>
    /// <returns>The groups.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" /> or <paramref name="groupSelector" /> is null.
    /// </exception>
    public static CollectionGroups<TGroup, TKey, TIdentity, TState> GroupBy<TKey, TIdentity, TState, TGroup>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TIdentity, TState, TGroup> groupSelector)
        where TKey : notnull
        where TIdentity : notnull
        where TGroup : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: groupSelector, paramName: nameof(groupSelector));

        return new CollectionGroups<TGroup, TKey, TIdentity, TState>(
            collection: collection,
            groupSelector: groupSelector,
            groupEqualityComparer: EqualityComparer<TGroup>.Default);
    }

    /// <summary>
    ///     Puts each item into the group that a function gives, with an equality
    ///     comparer for the groups.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TGroup">The type of the groups.</typeparam>
    /// <param name="collection">The collection or view to group.</param>
    /// <param name="groupSelector">
    ///     Gives the group of an item. It must give the same group for the same item
    ///     each time.
    /// </param>
    /// <param name="groupEqualityComparer">The equality comparer for the groups.</param>
    /// <returns>The groups.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" />, <paramref name="groupSelector" />, or
    ///     <paramref name="groupEqualityComparer" /> is null.
    /// </exception>
    /// <remarks>
    ///     With a comparer that ignores case, two spellings are one group. The group
    ///     keeps the spelling of its first member until it has no member.
    /// </remarks>
    public static CollectionGroups<TGroup, TKey, TIdentity, TState> GroupBy<TKey, TIdentity, TState, TGroup>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TIdentity, TState, TGroup> groupSelector,
        IEqualityComparer<TGroup> groupEqualityComparer)
        where TKey : notnull
        where TIdentity : notnull
        where TGroup : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: groupSelector, paramName: nameof(groupSelector));
        ThrowHelper.ThrowIfNull(argument: groupEqualityComparer, paramName: nameof(groupEqualityComparer));

        return new CollectionGroups<TGroup, TKey, TIdentity, TState>(
            collection: collection,
            groupSelector: groupSelector,
            groupEqualityComparer: groupEqualityComparer);
    }

    /// <summary>
    ///     The members of the group that a cell gives, as a view in the order of the
    ///     collection.
    /// </summary>
    /// <typeparam name="TGroup">The type of the groups.</typeparam>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="groups">The groups.</param>
    /// <param name="groupCell">The group of the view, such as the group that a user selects.</param>
    /// <returns>The view. It is empty while the cell gives nothing.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="groups" /> or <paramref name="groupCell" /> is null.
    /// </exception>
    /// <remarks>
    ///     A different group resets the view. A value of the cell with the group that
    ///     the view has does nothing.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> Group<TGroup, TKey, TIdentity, TState>(
        this CollectionGroups<TGroup, TKey, TIdentity, TState> groups,
        Cell<Maybe<TGroup>> groupCell)
        where TGroup : notnull
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: groups, paramName: nameof(groups));
        ThrowHelper.ThrowIfNull(argument: groupCell, paramName: nameof(groupCell));

        return groups.GroupImpl(
            groupCell.Map(static group =>
                group.Match(
                    onSome: static value => MaybeInternal.Some(value),
                    onNone: static () => MaybeInternal<TGroup>.None)));
    }
}
