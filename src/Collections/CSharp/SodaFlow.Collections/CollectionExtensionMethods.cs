using System;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow.Collections;

// These members are here and not in SodaFlow.Collections.Core, because Maybe
// is in SodaFlow.Functional and F# does not use that assembly. F# has option.
// Thus, the core answers with a TryGet and with an integer, and each language
// surface adds its own optional type above the core.
/// <summary>
///     The part of the C# surface with optional values: the cells for one item,
///     and the lookups that answer with a <see cref="Maybe{T}" /> and not with a
///     <c>TryGet</c>.
/// </summary>
[PublicAPI]
public static class CollectionExtensionMethods
{
    /// <summary>
    ///     The one projection of a value to its <see cref="Maybe{T}" />. The core keys
    ///     its per-key cell caches on the projection instance, thus each call gives
    ///     the same instance. The state, the identity, and the item of an item all use
    ///     this one, each with its own type. Thus, the holder has one type parameter.
    ///     The three caches of a collection are different dictionaries, thus one
    ///     instance for the state and the identity of one type is safe.
    /// </summary>
    private static class Projection<T>
    {
        internal static readonly CellProjection<T, Maybe<T>> Some =
            new(onPresent: static value => Maybe.Some(value), onAbsent: static () => Maybe<T>.None);
    }

    /// <summary>
    ///     A cell that follows the mutable part of one item. It has no value while the
    ///     store does not have the key.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="collection">The collection or view to monitor.</param>
    /// <param name="key">The key to monitor.</param>
    /// <returns>A cell tracking that key's state.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         Code can make one for each bound view.
    ///     </para>
    ///     <para>
    ///         The key can be missing now. A removal sends no value, and a subsequent
    ///         add with the same key sends a value again. Thus, a view that binds to a
    ///         key can continue after the item.
    ///     </para>
    ///     <para>
    ///         This answers for the members of the collection that it reads. A read
    ///         of a filtered view for a key that its filter removed gives no value.
    ///         The cell gets a value again when the key comes into the view.
    ///         <see cref="ReactiveCollection{TKey,TIdentity,TState}.KeysCell" />
    ///         gives the members in their order.
    ///     </para>
    /// </remarks>
    public static Cell<Maybe<TState>> StateCell<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        TKey key)
        where TKey : notnull
        where TIdentity : notnull
    {
        // The cost is low. The cell gets only the changes that name its key,
        // and it does not read the other items. Each collection and each view
        // keeps a weak cache of these cells, one for each key. Thus, N observers
        // of one key through one view share a cell. Two views give two cells,
        // because each view answers for its own members.
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));

        return collection.StateCellImpl(key: key, projection: Projection<TState>.Some);
    }

    /// <summary>A cell with the number of items of a collection or a view.</summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="collection">The collection or view to count.</param>
    /// <returns>A cell with the number of items. It sends a value only when that number changes.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" /> is null.
    /// </exception>
    /// <remarks>On a view, this is the number of items of the view.</remarks>
    public static Cell<int> CountCell<TKey, TIdentity, TState>(this ReactiveCollection<TKey, TIdentity, TState> collection)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));

        return collection.CountCellImpl();
    }

    /// <summary>
    ///     A cell that follows the immutable part of one item. It has no value while
    ///     the key is missing.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="collection">The collection or view to monitor.</param>
    /// <param name="key">The key to monitor.</param>
    /// <returns>A cell tracking that key's identity.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" /> is null.
    /// </exception>
    /// <remarks>It fires only on a structural change.</remarks>
    public static Cell<Maybe<TIdentity>> IdentityCell<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        TKey key)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));

        return collection.IdentityCellImpl(key: key, projection: Projection<TIdentity>.Some);
    }

    /// <summary>
    ///     A cell that follows the two parts of one item together. It has no value
    ///     while the store does not have the key.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="collection">The collection or view to monitor.</param>
    /// <param name="key">The key to monitor.</param>
    /// <returns>A cell tracking that key's item.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         Use this for a value that reads the identity and the state together. It
    ///         gives one optional value, and not two. Thus, no code must answer for an
    ///         identity with no state, or for a state with no identity.
    ///     </para>
    ///     <para>
    ///         This sends a value at each edit to the state of its key, as
    ///         <see cref="StateCell{TKey,TIdentity,TState}" /> does. Where one binding
    ///         reads the identity and a different binding reads the state, use the two
    ///         cells and not this one.
    ///         <see cref="IdentityCell{TKey,TIdentity,TState}" /> sleeps through an
    ///         edit to the state, and a value from this one does not.
    ///     </para>
    ///     <para>
    ///         The answer for a view and the behavior at a missing key are those of
    ///         <see cref="StateCell{TKey,TIdentity,TState}" />.
    ///     </para>
    /// </remarks>
    public static Cell<Maybe<Item<TIdentity, TState>>> ItemCell<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        TKey key)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));

        return collection.ItemCellImpl(key: key, projection: Projection<Item<TIdentity, TState>>.Some);
    }

    /// <summary>Returns the two parts of the item for a key, when there is one.</summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="snapshot">The snapshot to look in.</param>
    /// <param name="key">The key to look up.</param>
    /// <returns>The item, or no value when the key is missing.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="snapshot" /> is null.
    /// </exception>
    [Pure]
    public static Maybe<Item<TIdentity, TState>> Lookup<TKey, TIdentity, TState>(
        this CollectionSnapshot<TKey, TIdentity, TState> snapshot,
        TKey key)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: snapshot, paramName: nameof(snapshot));

        return snapshot.TryGetItem(key: key, item: out Item<TIdentity, TState>? item)
            ? Maybe.Some(item)
            : Maybe<Item<TIdentity, TState>>.None;
    }

    /// <summary>Returns the state for a key, when there is one.</summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="states">The state map to look in.</param>
    /// <param name="key">The key to look up.</param>
    /// <returns>The state, or no value when the key is missing.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="states" /> is null.
    /// </exception>
    [Pure]
    public static Maybe<TState> Lookup<TKey, TState>(
        this StateMap<TKey, TState> states,
        TKey key)
        where TKey : notnull
    {
        ThrowHelper.ThrowIfNull(argument: states, paramName: nameof(states));

        return states.TryGetState(key: key, state: out TState? state) ? Maybe.Some(state) : Maybe<TState>.None;
    }

    /// <summary>
    ///     The result of a change on one key. The two levels give different data.
    ///     The outer <see cref="Maybe{T}" /> gives if the change
    ///     named the key, and no value means no event for this observer. The inner
    ///     <see cref="Maybe{T}" /> gives if the collection has the key after the
    ///     change, thus a removal comes as a value that holds no value.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="change">The change to read.</param>
    /// <param name="key">The key to read.</param>
    /// <returns>The change to that key, when there is one.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="change" /> is null.
    /// </exception>
    [Pure]
    public static Maybe<Maybe<TState>> ChangeFor<TKey, TIdentity, TState>(
        this ItemChange<TKey, TIdentity, TState> change,
        TKey key)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: change, paramName: nameof(change));

        if (change.TryGetNewState(key: key, state: out TState? state))
        {
            return Maybe.Some(Maybe.Some(state));
        }

        return change.WasChanged(key)
            ? Maybe.Some(Maybe<TState>.None)
            : Maybe<Maybe<TState>>.None;
    }

    /// <summary>The position of a key in an ordered set, when the set has that key.</summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="keys">The ordered set to look in.</param>
    /// <param name="key">The key to look for.</param>
    /// <returns>Its position, or no value when the key is missing.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="keys" /> is null.
    /// </exception>
    [Pure]
    public static Maybe<int> IndexOf<TKey, TIdentity, TState>(
        this OrderedKeys<TKey, TIdentity, TState> keys,
        TKey key)
        where TKey : notnull
        where TIdentity : notnull
    {
        // The core answers -1 for a missing key, which is the convention of each
        // other IndexOf in the framework, and it keeps that answer private. This
        // is the only IndexOf in the public C# API, and it answers as the other
        // parts of the C# API do.
        ThrowHelper.ThrowIfNull(argument: keys, paramName: nameof(keys));

        int index = keys.IndexOfInternal(key);

        return index >= 0 ? Maybe.Some(index) : Maybe<int>.None;
    }
}
