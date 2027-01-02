using System;
using JetBrains.Annotations;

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
