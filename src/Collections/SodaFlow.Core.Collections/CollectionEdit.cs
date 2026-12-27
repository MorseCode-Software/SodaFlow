using System;
using System.Collections.Generic;
using JetBrains.Annotations;

namespace SodaFlow.Collections;

/// <summary>
///     An edit from a caller. An update holds a transform and not a value, thus it
///     composes against the state at the time of the transaction.
/// </summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
[PublicAPI]
public sealed class CollectionEdit<TKey, TIdentity, TState>
    where TKey : notnull
    where TIdentity : notnull
{
    /// <summary>Creates an edit from its three parts.</summary>
    /// <param name="updates">Transforms to apply, by key.</param>
    /// <param name="adds">Items to add.</param>
    /// <param name="removes">Keys to remove.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="updates" />, <paramref name="adds" />, or
    ///     <paramref name="removes" /> is null.
    /// </exception>
    public CollectionEdit(
        IReadOnlyDictionary<TKey, Func<TState, TState>> updates,
        IReadOnlyCollection<Item<TIdentity, TState>> adds,
        IReadOnlyCollection<TKey> removes)
    {
        ThrowHelper.ThrowIfNull(argument: updates, paramName: nameof(updates));
        ThrowHelper.ThrowIfNull(argument: adds, paramName: nameof(adds));
        ThrowHelper.ThrowIfNull(argument: removes, paramName: nameof(removes));

        this.Updates = updates;
        this.Adds = adds;
        this.Removes = removes;
    }

    /// <summary>The edit that changes nothing.</summary>
    public static CollectionEdit<TKey, TIdentity, TState> Empty { get; } =
        new(
            updates: new Dictionary<TKey, Func<TState, TState>>(),
            adds: [],
            removes: []);

    /// <summary>The transforms to apply, by key.</summary>
    public IReadOnlyDictionary<TKey, Func<TState, TState>> Updates { get; }

    /// <summary>The items to add.</summary>
    public IReadOnlyCollection<Item<TIdentity, TState>> Adds { get; }

    /// <summary>
    ///     The keys to remove. A key that is not in the collection changes nothing.
    /// </summary>
    public IReadOnlyCollection<TKey> Removes { get; }

    /// <summary>An edit applying one transform to one key.</summary>
    /// <param name="key">The key to transform.</param>
    /// <param name="transform">The transform to apply to that key's state.</param>
    /// <returns>The edit.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="transform" /> is null.
    /// </exception>
    public static CollectionEdit<TKey, TIdentity, TState> Update(TKey key, Func<TState, TState> transform)
    {
        ThrowHelper.ThrowIfNull(argument: transform, paramName: nameof(transform));

        return new CollectionEdit<TKey, TIdentity, TState>(
            updates: new Dictionary<TKey, Func<TState, TState>> { [key] = transform },
            adds: [],
            removes: []);
    }

    /// <summary>An edit adding one or more items.</summary>
    /// <param name="items">The items to add.</param>
    /// <returns>The edit.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="items" /> is null.
    /// </exception>
    public static CollectionEdit<TKey, TIdentity, TState> Add(params Item<TIdentity, TState>[] items)
    {
        ThrowHelper.ThrowIfNull(argument: items, paramName: nameof(items));

        return new CollectionEdit<TKey, TIdentity, TState>(
            updates: new Dictionary<TKey, Func<TState, TState>>(),
            adds: items,
            removes: []);
    }

    /// <summary>An edit removing one or more keys.</summary>
    /// <param name="keys">
    ///     The keys to remove. A key that is not in the collection changes nothing.
    /// </param>
    /// <returns>The edit.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="keys" /> is null.
    /// </exception>
    public static CollectionEdit<TKey, TIdentity, TState> Remove(params TKey[] keys)
    {
        ThrowHelper.ThrowIfNull(argument: keys, paramName: nameof(keys));

        return new CollectionEdit<TKey, TIdentity, TState>(
            updates: new Dictionary<TKey, Func<TState, TState>>(),
            adds: [],
            removes: keys);
    }

    /// <summary>
    ///     Lifts a stream of keyed transforms into edits, for wiring at collection
    ///     construction.
    /// </summary>
    /// <param name="updatesStream">The stream of keyed transforms.</param>
    /// <returns>The stream of edits.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="updatesStream" /> is null.
    /// </exception>
    public static Stream<CollectionEdit<TKey, TIdentity, TState>> FromUpdates(
        Stream<(TKey Key, Func<TState, TState> Transform)> updatesStream)
    {
        ThrowHelper.ThrowIfNull(argument: updatesStream, paramName: nameof(updatesStream));

        return updatesStream.MapImpl(static update => Update(key: update.Key, transform: update.Transform));
    }

    /// <summary>
    ///     Lifts a stream of transforms for one fixed key into edits — the usual shape
    ///     when a view drives a single item.
    /// </summary>
    /// <param name="key">The key the transforms apply to.</param>
    /// <param name="transformsStream">The stream of transforms.</param>
    /// <returns>The stream of edits.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="transformsStream" /> is null.
    /// </exception>
    public static Stream<CollectionEdit<TKey, TIdentity, TState>> FromUpdates(
        TKey key,
        Stream<Func<TState, TState>> transformsStream)
    {
        ThrowHelper.ThrowIfNull(argument: transformsStream, paramName: nameof(transformsStream));

        return transformsStream.MapImpl(transform => Update(key: key, transform: transform));
    }

    /// <summary>Lifts a stream of new states for one fixed key into edits.</summary>
    /// <param name="key">The key the states apply to.</param>
    /// <param name="statesStream">The stream of new states.</param>
    /// <returns>The stream of edits.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="statesStream" /> is null.
    /// </exception>
    public static Stream<CollectionEdit<TKey, TIdentity, TState>> FromStates(
        TKey key,
        Stream<TState> statesStream)
    {
        ThrowHelper.ThrowIfNull(argument: statesStream, paramName: nameof(statesStream));

        return statesStream.MapImpl(state => Update(key: key, transform: _ => state));
    }

    /// <summary>Lifts a stream of items into edits which add them.</summary>
    /// <param name="addsStream">The stream of items to add.</param>
    /// <returns>The stream of edits.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="addsStream" /> is null.
    /// </exception>
    public static Stream<CollectionEdit<TKey, TIdentity, TState>> FromAdds(
        Stream<Item<TIdentity, TState>> addsStream)
    {
        ThrowHelper.ThrowIfNull(argument: addsStream, paramName: nameof(addsStream));

        return addsStream.MapImpl(static item => Add(item));
    }

    /// <summary>Lifts a stream of keys into edits which remove them.</summary>
    /// <param name="removesStream">
    ///     The stream of keys to remove. A key that is not in the collection changes
    ///     nothing.
    /// </param>
    /// <returns>The stream of edits.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="removesStream" /> is null.
    /// </exception>
    public static Stream<CollectionEdit<TKey, TIdentity, TState>> FromRemoves(Stream<TKey> removesStream)
    {
        ThrowHelper.ThrowIfNull(argument: removesStream, paramName: nameof(removesStream));

        return removesStream.MapImpl(static key => Remove(key));
    }

    /// <summary>
    ///     Puts two edits from one transaction together. SodaFlow gives no sequence
    ///     between them, thus this method refuses an operation that uses a sequence
    ///     and does not resolve it with no message. Two transforms for one key in one
    ///     transaction compose in a sequence that SodaFlow does not give.
    /// </summary>
    /// <param name="other">The edit to put with this edit.</param>
    /// <returns>The edit with the two edits in it.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="other" /> is null.
    /// </exception>
    public CollectionEdit<TKey, TIdentity, TState> CombineWith(CollectionEdit<TKey, TIdentity, TState> other)
    {
        ThrowHelper.ThrowIfNull(argument: other, paramName: nameof(other));

        Dictionary<TKey, Func<TState, TState>> updates = new(this.Updates.Count + other.Updates.Count);

        foreach (KeyValuePair<TKey, Func<TState, TState>> pair in this.Updates)
        {
            updates.Add(key: pair.Key, value: pair.Value);
        }

        foreach (KeyValuePair<TKey, Func<TState, TState>> pair in other.Updates)
        {
            // ContainsKey rather than Dictionary.TryAdd, which netstandard2.0 and net472 do not
            // have.
            if (updates.ContainsKey(pair.Key))
            {
                throw new InvalidOperationException(
                    $"Two updates for key '{pair.Key}' in one transaction. Merge order is "
                    + "arbitrary, so composing them has no defined result. Combine them into a "
                    + "single transform before firing.");
            }

            updates.Add(key: pair.Key, value: pair.Value);
        }

        List<Item<TIdentity, TState>> adds = new(this.Adds.Count + other.Adds.Count);
        adds.AddRange(this.Adds);
        adds.AddRange(other.Adds);

        List<TKey> removes = new(this.Removes.Count + other.Removes.Count);
        removes.AddRange(this.Removes);
        removes.AddRange(other.Removes);

        return new CollectionEdit<TKey, TIdentity, TState>(updates: updates, adds: adds, removes: removes);
    }
}
