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
}
