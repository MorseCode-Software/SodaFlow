using System;
using System.Collections.Generic;
using JetBrains.Annotations;

namespace SodaFlow.Collections;

// This is a class and not an interface, for the cause that ReactiveCollection gives. The form of
// Group with a cell has an optional value in it, thus each language wrapper declares its own.
/// <summary>
///     The groups of a collection. Each item is in one group, which a function
///     gives from the identity and the state of the item.
/// </summary>
/// <remarks>
///     <para>
///         <c>GroupBy</c> makes one of these. It has no items of its own. Each member
///         gives an ordinary collection that follows the source.
///     </para>
///     <para>
///         The function must give the same group for the same item each time. The
///         group of an item can change only when an edit gives the item a different
///         state or replaces it.
///     </para>
/// </remarks>
/// <typeparam name="TGroup">The type of the groups.</typeparam>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
[PublicAPI]
public sealed class CollectionGroups<TGroup, TKey, TIdentity, TState>
    where TGroup : notnull
    where TKey : notnull
    where TIdentity : notnull
{
    private readonly ReactiveCollection<TKey, TIdentity, TState> collection;
    private readonly GroupSelector<TGroup, TIdentity, TState> groupSelector;

    internal CollectionGroups(
        ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TIdentity, TState, TGroup> groupSelector,
        IEqualityComparer<TGroup> groupEqualityComparer)
    {
        this.collection = collection;

        this.groupSelector =
            new GroupSelector<TGroup, TIdentity, TState>(select: groupSelector, equalityComparer: groupEqualityComparer);
    }

    /// <summary>
    ///     A collection with one item for each group that has a member. The key of the
    ///     item and its identity are the group, and its state is the folded value of
    ///     the members of the group.
    /// </summary>
    /// <typeparam name="TAccumulate">The type of the value that the fold gives.</typeparam>
    /// <param name="select">
    ///     The part of an item that this fold adds, from its identity and its state,
    ///     such as an amount.
    /// </param>
    /// <param name="zero">
    ///     The value for no items, which must be the identity of
    ///     <paramref name="add" />.
    /// </param>
    /// <param name="add">Adds the value of one item to the accumulated value.</param>
    /// <param name="subtract">
    ///     Removes the value of one item from the accumulated value. It must remove
    ///     each value that <paramref name="add" /> includes.
    /// </param>
    /// <returns>The collection of the groups.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="select" />, <paramref name="add" />, or
    ///     <paramref name="subtract" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         A group enters the result with its first member and leaves it with its last
    ///         one, also where its value is <paramref name="zero" /> before that. An edit
    ///         that moves an item to a different group changes the two groups in one
    ///         change.
    ///     </para>
    ///     <para>
    ///         The groups are in the sequence in which each one got its first member. A
    ///         group that left and comes back goes to the end. Put a sort after this
    ///         operator for a different order.
    ///     </para>
    ///     <para>
    ///         The rules of <paramref name="add" />, <paramref name="subtract" />, and
    ///         <paramref name="zero" /> are the rules of <c>UnorderedFold</c> of a
    ///         collection: they must make a commutative group. A sum and a count are
    ///         groups. A maximum is not one.
    ///     </para>
    /// </remarks>
    public ReactiveCollection<TGroup, TGroup, TAccumulate> UnorderedFold<TAccumulate>(
        Func<TIdentity, TState, TAccumulate> select,
        TAccumulate zero,
        Func<TAccumulate, TAccumulate, TAccumulate> add,
        Func<TAccumulate, TAccumulate, TAccumulate> subtract)
    {
        ThrowHelper.ThrowIfNull(argument: select, paramName: nameof(select));
        ThrowHelper.ThrowIfNull(argument: add, paramName: nameof(add));
        ThrowHelper.ThrowIfNull(argument: subtract, paramName: nameof(subtract));

        return new GroupFold<TGroup, TKey, TIdentity, TState, TAccumulate>(
                groupSelector: this.groupSelector,
                select: select,
                zero: zero,
                add: add,
                subtract: subtract)
            .Create(this.collection);
    }
}

/// <summary>The function that gives the group of an item, and the comparer of the groups.</summary>
/// <typeparam name="TGroup">The type of the groups.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
internal sealed class GroupSelector<TGroup, TIdentity, TState>(
    in Func<TIdentity, TState, TGroup> select,
    in IEqualityComparer<TGroup> equalityComparer)
    where TGroup : notnull
    where TIdentity : notnull
{
    private readonly Func<TIdentity, TState, TGroup> select = select;

    internal IEqualityComparer<TGroup> EqualityComparer { get; } = equalityComparer;

    /// <summary>
    ///     The error for a function that gave a group for an item, and then a different
    ///     group for the same item.
    /// </summary>
    internal static InvalidOperationException GaveADifferentGroup() =>
        new(
            "The groupSelector of GroupBy gave two different groups for one item. It must give the same group for the same "
            + "identity and state each time. A group can change only with an edit of the item.");

    internal TGroup GroupOf(TIdentity identity, TState state) =>
        this.select(arg1: identity, arg2: state)
        ?? throw new InvalidOperationException("The groupSelector of GroupBy gave null. Each item must have a group.");
}
