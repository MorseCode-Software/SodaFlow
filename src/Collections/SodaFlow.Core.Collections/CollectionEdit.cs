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

    /// <summary>The keys to remove.</summary>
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
    /// <param name="keys">The keys to remove.</param>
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
    ///     An edit that sets one or more items, whether or not their keys are in
    ///     the collection.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The collection resolves each item against its content in the
    ///         transaction, as it resolves an update. An item with a new key is an
    ///         add. An item with the identity that the collection has sets the
    ///         state. An item with a different identity replaces the item, and the
    ///         replacement is a new arrival.
    ///     </para>
    ///     <para>
    ///         The collection compares as its store does. Two values of a class are
    ///         the same only when they are one instance. Two values of a value type
    ///         with no references are the same only when their bytes are the same.
    ///         Thus, a state that is the same changes nothing, and a new instance is
    ///         always written. The collection does not call Equals, and a state
    ///         whose Equals compares only an id does not lose its update.
    ///     </para>
    ///     <para>
    ///         A key that this edit sets and that a different edit of the same
    ///         transaction names causes an <see cref="InvalidOperationException" />
    ///         in that transaction. <see cref="Updates" />, <see cref="Adds" />, and
    ///         <see cref="Removes" /> of this edit do not show the items.
    ///     </para>
    /// </remarks>
    /// <param name="items">The items to set.</param>
    /// <returns>The edit.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="items" /> is null.
    /// </exception>
    public static CollectionEdit<TKey, TIdentity, TState> Set(params Item<TIdentity, TState>[] items)
    {
        ThrowHelper.ThrowIfNull(argument: items, paramName: nameof(items));

        return new CollectionEdit<TKey, TIdentity, TState>(
            updates: new Dictionary<TKey, Func<TState, TState>>(),
            adds: SetItems<TIdentity, TState>.Of(items: items, kind: SetKind.Set, identityComparer: null),
            removes: []);
    }

    /// <summary>
    ///     An edit that sets the items of a collection, as
    ///     <see cref="Set(Item{TIdentity,TState}[])" /> does, for a source that
    ///     sends a batch of items.
    /// </summary>
    /// <remarks>
    ///     An empty collection gives an edit that changes nothing. The edit keeps
    ///     the collection that it gets, and does not copy it. Thus, do not change
    ///     the collection after the call.
    /// </remarks>
    /// <param name="items">The items to set.</param>
    /// <returns>The edit.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="items" /> is null.
    /// </exception>
    public static CollectionEdit<TKey, TIdentity, TState> Set(IReadOnlyCollection<Item<TIdentity, TState>> items)
    {
        ThrowHelper.ThrowIfNull(argument: items, paramName: nameof(items));

        return new CollectionEdit<TKey, TIdentity, TState>(
            updates: new Dictionary<TKey, Func<TState, TState>>(),
            adds: SetItems<TIdentity, TState>.Of(items: items, kind: SetKind.Set, identityComparer: null),
            removes: []);
    }

    /// <summary>
    ///     An edit that sets one or more items, as
    ///     <see cref="Set(Item{TIdentity,TState}[])" /> does, with a comparer that
    ///     finds the same identity.
    /// </summary>
    /// <remarks>
    ///     An identity that the comparer finds equal to the identity in the
    ///     collection is the same item. The collection then keeps the identity
    ///     that it has, with its arrival, and sets the state by the rule of the
    ///     store. Thus, a source that makes a new identity for each item, such as a
    ///     deserializer, does not replace each item. An identity that the comparer
    ///     finds different replaces the item. The comparer is not used for the
    ///     state.
    /// </remarks>
    /// <param name="identityComparer">The comparer that finds the same identity.</param>
    /// <param name="items">The items to set.</param>
    /// <returns>The edit.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="identityComparer" /> or <paramref name="items" /> is
    ///     null.
    /// </exception>
    public static CollectionEdit<TKey, TIdentity, TState> Set(
        IEqualityComparer<TIdentity> identityComparer,
        params Item<TIdentity, TState>[] items)
    {
        ThrowHelper.ThrowIfNull(argument: identityComparer, paramName: nameof(identityComparer));
        ThrowHelper.ThrowIfNull(argument: items, paramName: nameof(items));

        return new CollectionEdit<TKey, TIdentity, TState>(
            updates: new Dictionary<TKey, Func<TState, TState>>(),
            adds: SetItems<TIdentity, TState>.Of(items: items, kind: SetKind.Set, identityComparer: identityComparer),
            removes: []);
    }

    /// <summary>
    ///     An edit that sets the items of a collection, as
    ///     <see cref="Set(IEqualityComparer{TIdentity},Item{TIdentity,TState}[])" />
    ///     does, for a source that sends a batch of items.
    /// </summary>
    /// <remarks>
    ///     An empty collection gives an edit that changes nothing. The edit keeps
    ///     the collection that it gets, and does not copy it. Thus, do not change
    ///     the collection after the call.
    /// </remarks>
    /// <param name="identityComparer">The comparer that finds the same identity.</param>
    /// <param name="items">The items to set.</param>
    /// <returns>The edit.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="identityComparer" /> or <paramref name="items" /> is
    ///     null.
    /// </exception>
    public static CollectionEdit<TKey, TIdentity, TState> Set(
        IEqualityComparer<TIdentity> identityComparer,
        IReadOnlyCollection<Item<TIdentity, TState>> items)
    {
        ThrowHelper.ThrowIfNull(argument: identityComparer, paramName: nameof(identityComparer));
        ThrowHelper.ThrowIfNull(argument: items, paramName: nameof(items));

        return new CollectionEdit<TKey, TIdentity, TState>(
            updates: new Dictionary<TKey, Func<TState, TState>>(),
            adds: SetItems<TIdentity, TState>.Of(items: items, kind: SetKind.Set, identityComparer: identityComparer),
            removes: []);
    }

    /// <summary>
    ///     An edit that replaces the content of the collection with the items.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Each item has the result that it has in
    ///         <see cref="Set(Item{TIdentity,TState}[])" />. Each key in the
    ///         collection that no item names goes out of the collection. Thus, a
    ///         set of the items that the collection has changes nothing.
    ///     </para>
    ///     <para>
    ///         A different edit of the same transaction can remove a key that this
    ///         edit does not name, and it can add a new key. A different edit that
    ///         names a key in a different way causes an
    ///         <see cref="InvalidOperationException" /> in that transaction. Two
    ///         such edits in one transaction also cause it.
    ///     </para>
    /// </remarks>
    /// <param name="items">The full content of the collection.</param>
    /// <returns>The edit.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="items" /> is null.
    /// </exception>
    public static CollectionEdit<TKey, TIdentity, TState> SetContents(
        IReadOnlyCollection<Item<TIdentity, TState>> items)
    {
        ThrowHelper.ThrowIfNull(argument: items, paramName: nameof(items));

        return new CollectionEdit<TKey, TIdentity, TState>(
            updates: new Dictionary<TKey, Func<TState, TState>>(),
            adds: SetItems<TIdentity, TState>.Of(items: items, kind: SetKind.SetContents, identityComparer: null),
            removes: []);
    }

    /// <summary>
    ///     An edit that replaces the content of the collection with the items, as
    ///     <see cref="SetContents(IReadOnlyCollection{Item{TIdentity,TState}})" /> does,
    ///     with a comparer that finds the same identity.
    /// </summary>
    /// <remarks>
    ///     The comparer has the effect that it has in
    ///     <see cref="Set(IEqualityComparer{TIdentity},Item{TIdentity,TState}[])" />.
    ///     Thus, a refresh that makes a new identity for each item does not replace
    ///     each item.
    /// </remarks>
    /// <param name="identityComparer">The comparer that finds the same identity.</param>
    /// <param name="items">The full content of the collection.</param>
    /// <returns>The edit.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="identityComparer" /> or <paramref name="items" /> is
    ///     null.
    /// </exception>
    public static CollectionEdit<TKey, TIdentity, TState> SetContents(
        IEqualityComparer<TIdentity> identityComparer,
        IReadOnlyCollection<Item<TIdentity, TState>> items)
    {
        ThrowHelper.ThrowIfNull(argument: identityComparer, paramName: nameof(identityComparer));
        ThrowHelper.ThrowIfNull(argument: items, paramName: nameof(items));

        return new CollectionEdit<TKey, TIdentity, TState>(
            updates: new Dictionary<TKey, Func<TState, TState>>(),
            adds: SetItems<TIdentity, TState>.Of(items: items, kind: SetKind.SetContents, identityComparer: identityComparer),
            removes: []);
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
    /// <param name="removesStream">The stream of keys to remove.</param>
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
    ///     Lifts a stream of items into edits which set them, for a source that
    ///     sends whole items.
    /// </summary>
    /// <param name="itemsStream">The stream of items to set.</param>
    /// <returns>The stream of edits.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="itemsStream" /> is null.
    /// </exception>
    /// <seealso cref="Set(Item{TIdentity,TState}[])" />
    public static Stream<CollectionEdit<TKey, TIdentity, TState>> FromSets(Stream<Item<TIdentity, TState>> itemsStream)
    {
        ThrowHelper.ThrowIfNull(argument: itemsStream, paramName: nameof(itemsStream));

        return itemsStream.MapImpl(static item => Set(item));
    }

    /// <summary>
    ///     Lifts a stream of items into edits which set them, with a comparer that
    ///     finds the same identity.
    /// </summary>
    /// <param name="identityComparer">The comparer that finds the same identity.</param>
    /// <param name="itemsStream">The stream of items to set.</param>
    /// <returns>The stream of edits.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="identityComparer" /> or <paramref name="itemsStream" />
    ///     is null.
    /// </exception>
    /// <seealso cref="Set(IEqualityComparer{TIdentity},Item{TIdentity,TState}[])" />
    public static Stream<CollectionEdit<TKey, TIdentity, TState>> FromSets(
        IEqualityComparer<TIdentity> identityComparer,
        Stream<Item<TIdentity, TState>> itemsStream)
    {
        ThrowHelper.ThrowIfNull(argument: identityComparer, paramName: nameof(identityComparer));
        ThrowHelper.ThrowIfNull(argument: itemsStream, paramName: nameof(itemsStream));

        return itemsStream.MapImpl(item => Set(identityComparer: identityComparer, items: [item]));
    }

    /// <summary>
    ///     Lifts a stream of full contents into edits which replace the content of
    ///     the collection, for a source that sends the full list at each refresh.
    /// </summary>
    /// <param name="contentsStream">The stream of full contents.</param>
    /// <returns>The stream of edits.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="contentsStream" /> is null.
    /// </exception>
    /// <seealso cref="SetContents(IReadOnlyCollection{Item{TIdentity,TState}})" />
    public static Stream<CollectionEdit<TKey, TIdentity, TState>> FromContents(
        Stream<IReadOnlyCollection<Item<TIdentity, TState>>> contentsStream)
    {
        ThrowHelper.ThrowIfNull(argument: contentsStream, paramName: nameof(contentsStream));

        return contentsStream.MapImpl(static items => SetContents(items));
    }

    /// <summary>
    ///     Lifts a stream of full contents into edits which replace the content of
    ///     the collection, with a comparer that finds the same identity.
    /// </summary>
    /// <param name="identityComparer">The comparer that finds the same identity.</param>
    /// <param name="contentsStream">The stream of full contents.</param>
    /// <returns>The stream of edits.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="identityComparer" /> or <paramref name="contentsStream" />
    ///     is null.
    /// </exception>
    /// <seealso cref="SetContents(IEqualityComparer{TIdentity},IReadOnlyCollection{Item{TIdentity,TState}})" />
    public static Stream<CollectionEdit<TKey, TIdentity, TState>> FromContents(
        IEqualityComparer<TIdentity> identityComparer,
        Stream<IReadOnlyCollection<Item<TIdentity, TState>>> contentsStream)
    {
        ThrowHelper.ThrowIfNull(argument: identityComparer, paramName: nameof(identityComparer));
        ThrowHelper.ThrowIfNull(argument: contentsStream, paramName: nameof(contentsStream));

        return contentsStream.MapImpl(items => SetContents(identityComparer: identityComparer, items: items));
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
    /// <exception cref="InvalidOperationException">
    ///     The two edits update one key, or each edit is a
    ///     <see cref="SetContents(IReadOnlyCollection{Item{TIdentity,TState}})" />.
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

        // Only an edit with sets has adds of this type. The sets of the two edits then go with their
        // adds, in the sequence of the two edits.
        return new CollectionEdit<TKey, TIdentity, TState>(
            updates: updates,
            adds: this.Adds is SetItems<TIdentity, TState> || other.Adds is SetItems<TIdentity, TState>
                ? SetItems<TIdentity, TState>.Combine(first: this.Adds, second: other.Adds)
                : adds,
            removes: removes);
    }
}
