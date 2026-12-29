using System;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow.Collections;

/// <summary>
///     The C# surface of the operators that make a collection from the items of a
///     different collection. Each result is a collection of its own, and it follows
///     its source.
/// </summary>
/// <remarks>
///     A result holds its items in the sequence of their arrival, also when its
///     source is a sorted view. Put a sort after the operator.
/// </remarks>
[PublicAPI]
public static class DerivedCollectionExtensionMethods
{
    /// <summary>
    ///     The items of a collection, each with a state that also reads the item of a
    ///     second collection that it names.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TOtherKey">The type of the keys of the second collection.</typeparam>
    /// <typeparam name="TOtherIdentity">
    ///     The type of the immutable part of an item of the second collection.
    /// </typeparam>
    /// <typeparam name="TOtherState">
    ///     The type of the mutable part of an item of the second collection.
    /// </typeparam>
    /// <typeparam name="TResult">The type of the state that the function gives.</typeparam>
    /// <param name="collection">The collection or view whose items the result has.</param>
    /// <param name="other">The collection or view that the items name.</param>
    /// <param name="otherKeySelector">
    ///     Gives the key that an item names in <paramref name="other" />. It must give
    ///     the same key for the same item each time.
    /// </param>
    /// <param name="f">
    ///     Makes the new state from the identity and the state of an item, and the item
    ///     that it names. The last one is nothing while <paramref name="other" /> does
    ///     not have that key.
    /// </param>
    /// <returns>
    ///     A collection with the keys and the identities of
    ///     <paramref name="collection" />, and the states that <paramref name="f" />
    ///     gives.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" />, <paramref name="other" />,
    ///     <paramref name="otherKeySelector" />, or <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         A change of an item of <paramref name="other" /> changes each item that
    ///         names it. An item stays in the result when the item that it names leaves
    ///         <paramref name="other" />. A transaction that changes the two collections
    ///         gives one change of the result, with the two as that transaction leaves
    ///         them.
    ///     </para>
    ///     <para>
    ///         The result lists its items in the sequence of their arrival in
    ///         <paramref name="collection" />, also when that is a sorted view. Put a
    ///         sort after this operator.
    ///     </para>
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TResult>
        LeftJoin<TKey, TIdentity, TState, TOtherKey, TOtherIdentity, TOtherState, TResult>(
            this ReactiveCollection<TKey, TIdentity, TState> collection,
            ReactiveCollection<TOtherKey, TOtherIdentity, TOtherState> other,
            Func<TIdentity, TState, TOtherKey> otherKeySelector,
            Func<TIdentity, TState, Maybe<Item<TOtherIdentity, TOtherState>>, TResult> f)
        where TKey : notnull
        where TIdentity : notnull
        where TOtherKey : notnull
        where TOtherIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: other, paramName: nameof(other));
        ThrowHelper.ThrowIfNull(argument: otherKeySelector, paramName: nameof(otherKeySelector));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return LeftJoinOperator<TKey, TIdentity, TState, TOtherKey, TOtherIdentity, TOtherState, TResult>.LeftJoinImpl(
            collection: collection,
            other: other,
            otherKeySelector: (identity, state) =>
                MaybeInternal.Some(otherKeySelector(arg1: identity, arg2: state)),
            f: (identity, state, item) =>
                f(
                    arg1: identity,
                    arg2: state,
                    arg3: item is null ? Maybe<Item<TOtherIdentity, TOtherState>>.None : Maybe.Some(item)));
    }

    /// <summary>
    ///     The items of a collection, each with a state that also reads the item of a
    ///     second collection, when it names one.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TOtherKey">The type of the keys of the second collection.</typeparam>
    /// <typeparam name="TOtherIdentity">
    ///     The type of the immutable part of an item of the second collection.
    /// </typeparam>
    /// <typeparam name="TOtherState">
    ///     The type of the mutable part of an item of the second collection.
    /// </typeparam>
    /// <typeparam name="TResult">The type of the state that the function gives.</typeparam>
    /// <param name="collection">The collection or view whose items the result has.</param>
    /// <param name="other">The collection or view that the items name.</param>
    /// <param name="otherKeySelector">
    ///     Gives the key that an item names in <paramref name="other" />, or nothing
    ///     for an item that names no key. It must give the same answer for the same
    ///     item each time.
    /// </param>
    /// <param name="f">
    ///     Makes the new state from the identity and the state of an item, and the item
    ///     that it names. The last one is nothing while <paramref name="other" /> does
    ///     not have that key, and for an item that names no key.
    /// </param>
    /// <returns>
    ///     A collection with the keys and the identities of
    ///     <paramref name="collection" />, and the states that <paramref name="f" />
    ///     gives.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" />, <paramref name="other" />,
    ///     <paramref name="otherKeySelector" />, or <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         A change of an item of <paramref name="other" /> changes each item that
    ///         names it. An item stays in the result when the item that it names leaves
    ///         <paramref name="other" />. A transaction that changes the two collections
    ///         gives one change of the result, with the two as that transaction leaves
    ///         them.
    ///     </para>
    ///     <para>
    ///         The result lists its items in the sequence of their arrival in
    ///         <paramref name="collection" />, also when that is a sorted view. Put a
    ///         sort after this operator.
    ///     </para>
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TResult>
        LeftJoin<TKey, TIdentity, TState, TOtherKey, TOtherIdentity, TOtherState, TResult>(
            this ReactiveCollection<TKey, TIdentity, TState> collection,
            ReactiveCollection<TOtherKey, TOtherIdentity, TOtherState> other,
            Func<TIdentity, TState, Maybe<TOtherKey>> otherKeySelector,
            Func<TIdentity, TState, Maybe<Item<TOtherIdentity, TOtherState>>, TResult> f)
        where TKey : notnull
        where TIdentity : notnull
        where TOtherKey : notnull
        where TOtherIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: other, paramName: nameof(other));
        ThrowHelper.ThrowIfNull(argument: otherKeySelector, paramName: nameof(otherKeySelector));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return LeftJoinOperator<TKey, TIdentity, TState, TOtherKey, TOtherIdentity, TOtherState, TResult>.LeftJoinImpl(
            collection: collection,
            other: other,
            otherKeySelector: (identity, state) =>
                otherKeySelector(arg1: identity, arg2: state)
                    .Match(onSome: static key => MaybeInternal.Some(key), onNone: static () => MaybeInternal<TOtherKey>.None),
            f: (identity, state, item) =>
                f(
                    arg1: identity,
                    arg2: state,
                    arg3: item is null ? Maybe<Item<TOtherIdentity, TOtherState>>.None : Maybe.Some(item)));
    }

    /// <summary>
    ///     The same items, each with the state that a function gives. The type of the
    ///     state can be different.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TResult">The type of the state that the function gives.</typeparam>
    /// <param name="collection">The collection or view to map.</param>
    /// <param name="f">Makes the new state from the identity and the state of an item.</param>
    /// <returns>
    ///     A collection with the keys and the identities of
    ///     <paramref name="collection" />, and the states that <paramref name="f" />
    ///     gives.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" /> or <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     An item enters the result, leaves it, and changes in it in the transaction
    ///     in which it does so in <paramref name="collection" />. The result lists its
    ///     items in the sequence of their arrival, also when
    ///     <paramref name="collection" /> is a sorted view. Put a sort after this
    ///     operator.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TResult> MapStates<TKey, TIdentity, TState, TResult>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TIdentity, TState, TResult> f)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return MapStatesUtility.MapStatesImpl(collection: collection, f: f);
    }

    /// <summary>
    ///     The items of two collections. For a key that the two have, a function gives
    ///     the item from the two items.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="collection">The first collection or view.</param>
    /// <param name="other">
    ///     The second collection or view. It must compare its keys with the same
    ///     equality comparer as <paramref name="collection" />.
    /// </param>
    /// <param name="coalesce">
    ///     Gives the item for a key that the two collections have, from the item of
    ///     <paramref name="collection" /> and the item of <paramref name="other" />. It
    ///     can give one of the two or a new item, or throw to refuse such a key. The
    ///     identity that it gives must have the same key.
    /// </param>
    /// <returns>
    ///     A collection with one item for each key that one or the two collections
    ///     have.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" />, <paramref name="other" />, or
    ///     <paramref name="coalesce" /> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    ///     The two collections compare their keys with different equality comparers.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         For a key that only one collection has, the result has the item of that
    ///         one, and <paramref name="coalesce" /> does not run. For a key that the two
    ///         have, it runs again when an edit of either one names that key. A throw from
    ///         it fails the transaction of the edit. An identity with a different key
    ///         throws <see cref="InvalidOperationException" /> in the same way.
    ///     </para>
    ///     <para>
    ///         Where <paramref name="coalesce" /> gives the identity of one of the two items,
    ///         an edit of a state changes only the state in the result. Where it makes a new
    ///         identity, each run replaces the item in the result, and a cell of the identity
    ///         sends a value.
    ///     </para>
    ///     <para>
    ///         The result lists the first items of <paramref name="collection" /> and then
    ///         those of <paramref name="other" />, each in the sequence of their arrival. A
    ///         key that comes later goes to the end, and a key keeps its position while one of
    ///         the collections has it. Put a sort after this operator for a different order.
    ///     </para>
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> Union<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        ReactiveCollection<TKey, TIdentity, TState> other,
        Func<Item<TIdentity, TState>, Item<TIdentity, TState>, Item<TIdentity, TState>> coalesce)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: other, paramName: nameof(other));
        ThrowHelper.ThrowIfNull(argument: coalesce, paramName: nameof(coalesce));

        return UnionOperator<TKey, TIdentity, TState>.UnionImpl(collection: collection, other: other, coalesce: coalesce);
    }
}
