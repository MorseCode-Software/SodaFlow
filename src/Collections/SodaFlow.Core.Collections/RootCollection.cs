using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;

namespace SodaFlow.Collections;

/// <summary>
///     A large collection with keys, as a flat graph in SodaFlow: one cell that
///     holds the full snapshot, one stream of resolved changes, and a cell from
///     those changes that sends a value only at a change of the shape.
/// </summary>
/// <remarks>
///     <para>
///         A change goes only to the observers of the keys that it names. Thus, an
///         observer of one item costs nothing in a change of a different key. The
///         size of the collection does not change that cost. This code makes an
///         observer at the first read and keeps it in a weak cache. Thus, only the
///         items with an observer have graph nodes.
///     </para>
///     <para>
///         No cell is in the value of a second cell. A
///         <c>Cell&lt;Collection&gt;</c> whose value holds its own cell builds
///         graph nodes in the fold that makes each new value. Those are new nodes
///         for each structural change and for each observer, and only a switch
///         removes them. One change stream gives the two views here.
///     </para>
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class RootCollection<TKey, TIdentity, TState>
    : ReactiveCollection<TKey, TIdentity, TState>
    where TKey : notnull
    where TIdentity : notnull
{
    // The view of the collection in the sequence of the arrival of its items. The first read of
    // the keys builds it, thus a collection that no code lists has no cost for an ordered key set.
    // This code never compares two keys for that sequence, and TKey needs no compare operation.
    // Use SortByKey for an order of the keys. See MakeAtFirstRead for the locks.
    private ReactiveCollection<TKey, TIdentity, TState>? orderedByArrival;

    // The router of the per-key cells. The transaction of the first per-key cell makes it. See KeyedRouter.
    private ItemChangeRouter<TKey, TIdentity, TState>? router;

    private RootCollection(
        IEqualityComparer<TKey> keyEqualityComparer,
        Stream<ItemChange<TKey, TIdentity, TState>> itemChangesStream,
        Cell<CollectionSnapshot<TKey, TIdentity, TState>> snapshotCell,
        Cell<IReadOnlyDictionary<TKey, TIdentity>> shapeCell)
    {
        this.KeyEqualityComparer = keyEqualityComparer;
        this.ItemChangesStream = itemChangesStream;
        this.SnapshotCell = snapshotCell;
        this.ShapeCell = shapeCell;
    }

    private ReactiveCollection<TKey, TIdentity, TState> OrderedByArrival =>
        Volatile.Read(ref this.orderedByArrival) ??
        TransactionInternal.Apply(
            code: static (_, _, root) =>
                MakeAtFirstRead(
                    field: ref root.orderedByArrival,
                    arg: root,
                    create: static r => CollectionViewUtility.CreateRootImpl(r)),
            state: this);

    internal IEqualityComparer<TKey> KeyEqualityComparer { get; }

    internal override int RoutedKeyCount => this.router?.KeyCount ?? 0;

    private ItemChangeRouter<TKey, TIdentity, TState> Router(TransactionInternal transaction) =>
        this.router ??= new ItemChangeRouter<TKey, TIdentity, TState>(
            transaction: transaction,
            sourceStream: this.ItemChangesStream,
            comparer: this.KeyEqualityComparer);

    /// <inheritdoc />
    public override Stream<ItemChange<TKey, TIdentity, TState>> ItemChangesStream { get; }

    /// <inheritdoc />
    public override Cell<OrderedKeys<TKey, TIdentity, TState>> KeysCell => this.OrderedByArrival.KeysCell;

    /// <inheritdoc />
    internal override Cell<OrderedKeys<TKey, TIdentity, TState>> CurrentKeysCell =>
        this.OrderedByArrival.CurrentKeysCell;

    /// <inheritdoc />
    public override Stream<CollectionViewChange<TKey, TIdentity, TState>> KeyChangesStream =>
        this.OrderedByArrival.KeyChangesStream;

    /// <inheritdoc />
    /// <remarks>
    ///     On the collection this is the full store, and it sends a value at each
    ///     change.
    /// </remarks>
    public override Cell<CollectionSnapshot<TKey, TIdentity, TState>> SnapshotCell { get; }

    /// <inheritdoc />
    public override Cell<IReadOnlyDictionary<TKey, TIdentity>> ShapeCell { get; }

    /// <inheritdoc />
    /// <remarks>A root owns the store, so this is itself.</remarks>
    internal override RootCollection<TKey, TIdentity, TState> Root => this;

    /// <summary>
    ///     Builds the collection that each public <c>Create</c> factory returns. Those
    ///     factories are on <see cref="ReactiveCollection{TKey,TIdentity,TState}" />
    ///     and on the class beside it that is not generic.
    /// </summary>
    /// <param name="keySelector">Makes the key of an item from its immutable part.</param>
    /// <param name="keyEqualityComparer">The equality comparer for keys.</param>
    /// <param name="initialItemsCell">
    ///     The initial contents of the collection, read at
    ///     their first use.
    /// </param>
    /// <param name="editStreams">Each stream that edits the collection.</param>
    /// <returns>The collection.</returns>
    internal static ReactiveCollection<TKey, TIdentity, TState> CreateImpl(
        Func<TIdentity, TKey> keySelector,
        IEqualityComparer<TKey> keyEqualityComparer,
        Cell<IEnumerable<Item<TIdentity, TState>>> initialItemsCell,
        params Stream<CollectionEdit<TKey, TIdentity, TState>>[] editStreams) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                Create(
                    transaction: transaction,
                    keySelector: state.KeySelector,
                    keyEqualityComparer: state.KeyEqualityComparer,
                    initialItemsBehavior: state.InitialItems,
                    editStreams: state.EditStreams),
            state: (
                KeySelector: keySelector,
                KeyEqualityComparer: keyEqualityComparer,
                InitialItems: initialItemsCell,
                EditStreams: editStreams));

    private static ReactiveCollection<TKey, TIdentity, TState> Create(
        TransactionInternal transaction,
        Func<TIdentity, TKey> keySelector,
        IEqualityComparer<TKey> keyEqualityComparer,
        Behavior<IEnumerable<Item<TIdentity, TState>>> initialItemsBehavior,
        params Stream<CollectionEdit<TKey, TIdentity, TState>>[] editStreams)
    {
        // The builders live inside the function, because the function can run more than one
        // time. A function that throws runs again at the next read. Builders made outside then
        // hold the keys of the run that threw.
        LazySample<CollectionSnapshot<TKey, TIdentity, TState>> initial =
            initialItemsBehavior.SampleLazyImpl()
                .MapImpl(initialItems =>
                {
                    // The value comparer replaces the identity of an item that an add of its key
                    // replaces, also an identity that is equal to the old one. See
                    // SameInstanceComparer.
                    ImmutableDictionary<TKey, TIdentity>.Builder identities =
                        ImmutableDictionary.CreateBuilder(
                            keyComparer: keyEqualityComparer,
                            valueComparer: SameInstanceComparer<TIdentity>.Instance);

                    Dictionary<TKey, TState> states = new(keyEqualityComparer);

                    // This code gives a number to each item in the sequence of the enumeration,
                    // and the collection lists the items in that sequence.
                    ImmutableDictionary<TKey, long>.Builder arrivals =
                        ImmutableDictionary.CreateBuilder<TKey, long>(keyEqualityComparer);

                    foreach (Item<TIdentity, TState> item in initialItems)
                    {
                        TKey key = keySelector(item.Identity);

                        // This uses ContainsKey and not TryAdd. A dictionary in
                        // netstandard2.0 and in net472 has no TryAdd, and a builder has
                        // none.
                        if (identities.ContainsKey(key))
                        {
                            throw new ArgumentException($"Duplicate key '{key}' in the initial items.");
                        }

                        identities.Add(key: key, value: item.Identity);
                        states.Add(key: key, value: item.State);
                        arrivals.Add(key: key, value: arrivals.Count);
                    }

                    return new CollectionSnapshot<TKey, TIdentity, TState>(
                        identities: identities.ToImmutable(),
                        states: ImmutableStateMap<TState>.Create(keyEqualityComparer)
                            .With(updated: states, removed: []),
                        arrivals: arrivals.ToImmutable(),
                        nextArrival: arrivals.Count);
                });

        Stream<CollectionEdit<TKey, TIdentity, TState>> editsStream = MergeEdits(editStreams);

        // The resolution of an edit uses the state that it resolves against, and the
        // resolution of the edits makes that state. Thus, this code has a loop.
        (Cell<CollectionSnapshot<TKey, TIdentity, TState>> snapshotCell,
            Stream<ItemChange<TKey, TIdentity, TState>> itemChangesStream) =
            LoopedCell<CollectionSnapshot<TKey, TIdentity, TState>>.WithCapturesImpl(
                transaction: transaction,
                state: (
                    KeyEqualityComparer: keyEqualityComparer,
                    KeySelector: keySelector,
                    EditsStream: editsStream,
                    Initial: initial),
                f: static (snapshotLoopCell, state) =>
                {
                    (IEqualityComparer<TKey> keyEqualityComparer,
                        Func<TIdentity, TKey> keySelector,
                        Stream<CollectionEdit<TKey, TIdentity, TState>> editsStream,
                        LazySample<CollectionSnapshot<TKey, TIdentity, TState>> initial) = state;

                    Stream<ItemChange<TKey, TIdentity, TState>> itemChangesStream =
                        editsStream
                            .SnapshotImpl(
                                behavior: snapshotLoopCell,
                                f: (edit, before) =>
                                    Resolve(
                                        keyEqualityComparer: keyEqualityComparer,
                                        keySelector: keySelector,
                                        edit: edit,
                                        before: before))
                            .FilterSomeInternal();

                    Cell<CollectionSnapshot<TKey, TIdentity, TState>> snapshotCell =
                        itemChangesStream
                            .MapImpl(static change => change.After)
                            .HoldLazyImpl(initial);

                    return (Cell: snapshotCell, Captures: itemChangesStream);
                });

        // This comes from its own hold on the same stream, and not from a Calm on a map of
        // the snapshot cell. The two holds read the same transaction, thus the two views always
        // agree. This cell also sends a value only at the condition above: a change of the item
        // count, or a change of a key.
        Cell<IReadOnlyDictionary<TKey, TIdentity>> shapeCell =
            itemChangesStream
                .ChooseInternal(static change =>
                    change.IsStructural
                        ? MaybeInternal.Some(change.After.Identities)
                        : MaybeInternal<IReadOnlyDictionary<TKey, TIdentity>>.None)
                .HoldLazyImpl(initial.MapImpl(static initial => initial.Identities));

        return new RootCollection<TKey, TIdentity, TState>(
            keyEqualityComparer: keyEqualityComparer,
            itemChangesStream: itemChangesStream,
            snapshotCell: snapshotCell,
            shapeCell: shapeCell);
    }

    /// <inheritdoc />
    /// <remarks>
    ///     The cost is low, thus code can make one for each bound view. The router of
    ///     this collection gives it only the changes that name its key, and it does
    ///     not read the other items.
    ///     The key can be missing now. A removal sends <paramref name="onAbsent" />,
    ///     and a subsequent add with the same key sends <paramref name="onPresent" />
    ///     again. Thus, a view that binds to a key can continue after the item.
    ///     A weak cache holds one for each key, thus N observers of one key share a
    ///     node, and the node goes out of memory with the last observer. Two
    ///     projections of the same key are two cells, thus the C# surface and the F#
    ///     surface never give each other an incorrect cell.
    /// </remarks>
    internal override Cell<TProjected> CreateIdentityCell<TProjected>(
        TransactionInternal transaction,
        TKey key,
        Func<TIdentity, TProjected> onPresent,
        Func<TProjected> onAbsent) =>
        this.Router(transaction)
            .StreamFor(transaction: transaction, key: key, project: change =>
                change.ProjectIdentityChangeFor(key: key, onPresent: onPresent, onAbsent: onAbsent))
            .HoldLazyImpl(
                this.SnapshotCell.SampleLazyMapped(
                    transaction: transaction,
                    f: snapshot =>
                        snapshot.TryGetIdentity(key: key, identity: out TIdentity? identity)
                            ? onPresent(identity)
                            : onAbsent()));

    /// <summary>
    ///     Merges the input streams into one stream. Edits from different streams in
    ///     the same transaction become one change event and one cell update.
    ///     <see cref="CollectionEdit{TKey,TIdentity,TState}.CombineWith" /> refuses an
    ///     ambiguous condition, and no code resolves it with the sequence of the
    ///     merge, because SodaFlow does not give that sequence.
    /// </summary>
    // The merge of a list in the core: one node that all the edit streams send into. It folds the
    // edits of a transaction in the sequence of the streams. One stream comes back as it is.
    // Before, this was a fold of pairwise merges from a never-firing stream. Thus, an edit crossed
    // one node for each stream before it, and one node too many with one stream.
    private static Stream<CollectionEdit<TKey, TIdentity, TState>> MergeEdits(
        IEnumerable<Stream<CollectionEdit<TKey, TIdentity, TState>>> editStreams) =>
        editStreams.MergeImpl<CollectionEdit<TKey, TIdentity, TState>, Stream<CollectionEdit<TKey, TIdentity, TState>>>(
            static (left, right) => left.CombineWith(right));

    private static MaybeInternal<ItemChange<TKey, TIdentity, TState>> Resolve(
        IEqualityComparer<TKey> keyEqualityComparer,
        Func<TIdentity, TKey> keySelector,
        CollectionEdit<TKey, TIdentity, TState> edit,
        CollectionSnapshot<TKey, TIdentity, TState> before)
    {
        Dictionary<TKey, TState> newStates = new(keyEqualityComparer);
        HashSet<TKey> added = new(keyEqualityComparer);
        HashSet<TKey> removed = new(keyEqualityComparer);

        // The keys that this edit adds and then updates. Most edits have none, thus the set comes at
        // the first such update.
        HashSet<TKey>? updatedAdds = null;

        // A comparer that ignores case makes two spellings one key. An edit can then name a key in a
        // spelling that is not the spelling in the store. Each key that this edit removes or updates
        // takes the spelling in the store. Thus, the two maps of the snapshot, the item change, and
        // each view have one spelling for each key. TryGetKey replaces the lookup that ContainsKey
        // did, thus a removal has no more cost.
        foreach (TKey named in edit.Removes)
        {
            if (before.IdentitiesImpl.TryGetKey(equalKey: named, actualKey: out TKey key))
            {
                removed.Add(key);
            }
        }

        foreach (Item<TIdentity, TState> item in edit.Adds)
        {
            TKey key = keySelector(item.Identity);

            // Two adds of one key in one transaction, in one edit or in the edits of two streams.
            // The removes of an edit come before its adds, thus no remove can come between the two.
            // The result then is the add that the merge puts last, and SodaFlow gives no sequence
            // to that merge. Thus, this refuses it, as CombineWith refuses two updates. This check
            // comes first. The first add takes its key out of the removals. The check below then
            // gives an incorrect cause for a removal and two adds of one key in the store.
            if (!added.Add(key))
            {
                throw new InvalidOperationException(
                    $"Key '{key}' is added twice in one transaction. Merge order is arbitrary, so the "
                    + "result has no defined value. Add each key once.");
            }

            if (before.ContainsKey(key) && !removed.Contains(key))
            {
                throw new InvalidOperationException(
                    $"Key '{key}' already exists. Re-keying is a remove followed by an add.");
            }

            removed.Remove(key);
            newStates[key] = item.State;
        }

        foreach (KeyValuePair<TKey, Func<TState, TState>> update in edit.Updates)
        {
            // A key that this edit adds is in newStates at the spelling of the add, which is the
            // spelling of the new arrival. An update writes its key into newStates also. The indexer
            // of a Dictionary keeps the key that it has, thus the write below keeps the spelling of a
            // key in newStates. A different key takes the spelling in the store. That costs one more
            // lookup.
            TKey key = update.Key;

            if (newStates.TryGet(key: key, value: out TState? current))
            {
                // CombineWith finds two updates of one key with the default comparer of the key. It
                // does not have the comparer of the collection. A comparer that ignores case makes two
                // spellings one key, and the two updates then compose in the sequence of the merge.
                // newStates uses the comparer of the collection. A key in newStates that this edit did
                // not add has an update before this one. A key that this edit added has an update
                // before this one if updatedAdds holds it. A set of each updated key did this check
                // before, and a drain of 25,000 keys allocated 1.1 MB for that set.
                if (!(added.Contains(key) && (updatedAdds ??= new HashSet<TKey>(keyEqualityComparer)).Add(key)))
                {
                    throw new InvalidOperationException(
                        $"Two updates for key '{update.Key}' in one transaction. Merge order is "
                        + "arbitrary, so composing them has no defined result. Combine them into a "
                        + "single transform before firing.");
                }
            }
            else
            {
                // A key in newStates is not in the removals: an add takes its key out of them.
                if (removed.Contains(update.Key))
                {
                    throw new InvalidOperationException(
                        $"Key '{update.Key}' is updated and removed in the same transaction.");
                }

                if (!(before.IdentitiesImpl.TryGetKey(equalKey: update.Key, actualKey: out key)
                    && before.States.TryGetState(key: key, state: out current)))
                {
                    throw new KeyNotFoundException(
                        $"Cannot update key '{update.Key}': no such item in the collection.");
                }
            }

            newStates[key] = update.Value(current);
        }

        // The items that arrive at the end of the collection, in their sequence. An edit with no
        // sets has only its adds.
        IReadOnlyCollection<Item<TIdentity, TState>> arrivingItems = edit.Adds;

        // Only an edit with sets has adds of this type. Thus, an edit with no sets costs one test of
        // a type here.
        if (edit.Adds is SetItems<TIdentity, TState> setItems)
        {
            arrivingItems = ResolveSets(
                keyEqualityComparer: keyEqualityComparer,
                keySelector: keySelector,
                setItems: setItems,
                before: before,
                newStates: newStates,
                added: added,
                removed: removed);
        }

        if (newStates.Count == 0 && removed.Count == 0)
        {
            return MaybeInternal<ItemChange<TKey, TIdentity, TState>>.None;
        }

        // Only a structural edit changes the identity map, and it builds the next version from
        // this version and does not copy it. Thus, an add costs one write and not one read of the
        // full collection.
        ImmutableDictionary<TKey, TIdentity> identities =
            added.Count > 0 || removed.Count > 0
                ? before.WithIdentities(
                    added: arrivingItems.Select(item =>
                        new KeyValuePair<TKey, TIdentity>(key: keySelector(item.Identity), value: item.Identity)),
                    removed: removed)
                : before.IdentitiesImpl;

        // This code gives a number at each structural edit that changes the identity map, in the
        // sequence of the adds in that edit, which is the sequence of their arrival at the end of
        // the collection. Edits from more than one stream in one transaction come together in the
        // sequence of the streams, and their adds come together in that sequence also.
        (ImmutableDictionary<TKey, long> arrivals, long nextArrival) =
            added.Count > 0 || removed.Count > 0
                ? before.WithArrivals(added: arrivingItems.Select(item => keySelector(item.Identity)), removed: removed)
                : (before.ArrivalsImpl, before.NextArrival);

        CollectionSnapshot<TKey, TIdentity, TState> after =
            new(
                identities: identities,
                states: before.StatesImpl.With(
                    updated: newStates,
                    removed: removed),
                arrivals: arrivals,
                nextArrival: nextArrival);

        return MaybeInternal.Some(
            new ItemChange<TKey, TIdentity, TState>(
                before: before,
                after: after,
                newStates: newStates,
                added: added,
                removed: removed,
                isReset: false));
    }

    /// <summary>
    ///     Resolves the sets of an edit against the store, after its removes, its
    ///     adds, and its updates.
    /// </summary>
    /// <remarks>
    ///     A set names its key, as an add or an update does. Thus, a key that a set
    ///     names and that a different part of the transaction names throws. The
    ///     result then depends on the sequence of the merge, and SodaFlow gives no
    ///     sequence to that merge. A SetContents names each key in the store.
    /// </remarks>
    /// <returns>
    ///     The adds of the edit and each item that a set adds or replaces, in the
    ///     sequence of the edits.
    /// </returns>
    private static List<Item<TIdentity, TState>> ResolveSets(
        IEqualityComparer<TKey> keyEqualityComparer,
        Func<TIdentity, TKey> keySelector,
        SetItems<TIdentity, TState> setItems,
        CollectionSnapshot<TKey, TIdentity, TState> before,
        Dictionary<TKey, TState> newStates,
        HashSet<TKey> added,
        HashSet<TKey> removed)
    {
        HashSet<TKey> named = new(keyEqualityComparer);

        if (setItems.Contents != null)
        {
            foreach (Item<TIdentity, TState> item in setItems.Contents)
            {
                ResolveSet(
                    keySelector: keySelector,
                    identityComparer: setItems.ContentsIdentityComparer,
                    item: item,
                    before: before,
                    named: named,
                    newStates: newStates,
                    added: added,
                    removed: removed);
            }

            // A SetContents removes each key in the store that it does not name. A removal of such a key
            // in a different edit agrees with it. An add or an update of such a key does not. This
            // comes before the other sets, thus a set of such a key finds the removal.
            // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator - A query boxes the struct enumerator of the map, and makes a delegate.
            foreach (KeyValuePair<TKey, TIdentity> pair in before.IdentitiesImpl)
            {
                if (named.Contains(pair.Key))
                {
                    continue;
                }

                if (newStates.ContainsKey(pair.Key))
                {
                    throw new InvalidOperationException(
                        $"Key '{pair.Key}' is added or updated in the transaction of a SetContents that does not "
                        + "name it, and the SetContents removes it. Merge order is arbitrary, so the result has no "
                        + "defined value. Put the item in the SetContents.");
                }

                removed.Add(pair.Key);
            }
        }

        foreach (SetPart<TIdentity, TState> part in setItems.Parts)
        {
            if (part.Kind != SetKind.Set)
            {
                continue;
            }

            foreach (Item<TIdentity, TState> item in part.Items)
            {
                ResolveSet(
                    keySelector: keySelector,
                    identityComparer: part.IdentityComparer,
                    item: item,
                    before: before,
                    named: named,
                    newStates: newStates,
                    added: added,
                    removed: removed);
            }
        }

        // The items that arrive, in the sequence of the parts. An add always arrives. A set arrives
        // when it put its key in the added keys. No add has the key of a set, because that throws.
        List<Item<TIdentity, TState>> arrivingItems = new(added.Count);

        // ReSharper disable once LoopCanBeConvertedToQuery - A query makes an enumerator and a delegate for each part.
        foreach (SetPart<TIdentity, TState> part in setItems.Parts)
        {
            // ReSharper disable once LoopCanBeConvertedToQuery - A query makes an enumerator and a delegate for each part.
            foreach (Item<TIdentity, TState> item in part.Items)
            {
                if (part.Kind == SetKind.Add || added.Contains(keySelector(item.Identity)))
                {
                    arrivingItems.Add(item);
                }
            }
        }

        return arrivingItems;
    }

    /// <summary>Resolves one set against the store.</summary>
    /// <remarks>
    ///     <para>
    ///         The comparer of the store finds the same identity and the same state.
    ///         Two values of a class are the same only when they are one instance.
    ///         Thus, a state whose Equals compares only an id does not lose its
    ///         update. See SameInstanceComparer. A set with its own comparer of the
    ///         identities uses that comparer for the identity only.
    ///     </para>
    ///     <para>
    ///         A state that this code sets takes the spelling of the key in the
    ///         store, as an update does. A new identity replaces the item, as a
    ///         removal and an add of its key in one edit do. The replacement is a
    ///         new arrival, and it keeps the spelling of its own key.
    ///     </para>
    /// </remarks>
    private static void ResolveSet(
        Func<TIdentity, TKey> keySelector,
        IEqualityComparer<TIdentity>? identityComparer,
        Item<TIdentity, TState> item,
        CollectionSnapshot<TKey, TIdentity, TState> before,
        // ReSharper disable once SuggestBaseTypeForParameter - The caller gives a HashSet, and its calls cost less than calls through an interface.
        HashSet<TKey> named,
        // ReSharper disable once SuggestBaseTypeForParameter - The caller gives a Dictionary, and its calls cost less than calls through an interface.
        Dictionary<TKey, TState> newStates,
        // ReSharper disable once SuggestBaseTypeForParameter - The caller gives a HashSet, and its calls cost less than calls through an interface.
        HashSet<TKey> added,
        // ReSharper disable once SuggestBaseTypeForParameter - The caller gives a HashSet, and its calls cost less than calls through an interface.
        HashSet<TKey> removed)
    {
        TKey key = keySelector(item.Identity);

        if (!named.Add(key))
        {
            throw new InvalidOperationException(
                $"Key '{key}' is set twice in one transaction. Merge order is arbitrary, so the result has "
                + "no defined value. Set each key once.");
        }

        // A key in newStates has an add or an update in this transaction. A key in the removals has a
        // removal, from a Remove or from a SetContents that does not name it.
        if (newStates.ContainsKey(key) || removed.Contains(key))
        {
            throw new InvalidOperationException(
                $"Key '{key}' is set and also added, updated, or removed in one transaction. Merge order is "
                + "arbitrary, so the result has no defined value. Name each key in one edit.");
        }

        if (before.IdentitiesImpl.TryGetKey(equalKey: key, actualKey: out TKey storeKey)
            && before.TryGetHalves(key: storeKey, identity: out TIdentity? identity, state: out TState? state)
            && (identityComparer ?? SameInstanceComparer<TIdentity>.Instance).Equals(x: identity, y: item.Identity))
        {
            // The identity in the store stays, with its arrival, also when the comparer of the set
            // finds a new instance equal to it.
            if (!SameInstanceComparer<TState>.Instance.Equals(x: state, y: item.State))
            {
                newStates[storeKey] = item.State;
            }

            return;
        }

        // A new key, or a new identity of a key in the store. Each is an arrival.
        added.Add(key);
        newStates[key] = item.State;
    }

    /// <inheritdoc />
    /// <remarks>
    ///     The seed and the stream are those of the state cell, because an item holds
    ///     the state and moves with it. See the comment in that method for the cause
    ///     of the lazy seed.
    /// </remarks>
    internal override Cell<TProjected> CreateItemCell<TProjected>(
        TransactionInternal transaction,
        TKey key,
        Func<Item<TIdentity, TState>, TProjected> onPresent,
        Func<TProjected> onAbsent) =>
        this.Router(transaction)
            .StreamFor(transaction: transaction, key: key, project: change =>
                change.ProjectItemChangeFor(key: key, onPresent: onPresent, onAbsent: onAbsent))
            .HoldLazyImpl(
                this.SnapshotCell.SampleLazyMapped(
                    transaction: transaction,
                    f: snapshot =>
                        snapshot.TryGetItem(key: key, item: out Item<TIdentity, TState>? item)
                            ? onPresent(item)
                            : onAbsent()));

    internal override Cell<TProjected> CreateStateCell<TProjected>(
        TransactionInternal transaction,
        TKey key,
        Func<TState, TProjected> onPresent,
        Func<TProjected> onAbsent) =>
        // This reads the new value from the event and does not sample the snapshot cell. A sample
        // of a cell in a transaction gives the value from before the transaction.
        //
        // The seed is lazy for the same cause. This code can build this cell in the transaction
        // that adds its key, for example a row from a structural change. The change stream then
        // sent its value before this construction, thus the seed is the only source for the cell.
        // A sample here, before the lazy step, reads the snapshot from before the transaction,
        // which does not have the key, and the cell then has no value until the next edit to that
        // key. A lazy sample runs after the transaction is stable and gives the correct value.
        //
        // The projection is in the action of the per-key stream and not in a map after it. Thus, the
        // optional type of a wrapper costs no more nodes. The action maps and filters together. A cell for each key
        // of a large collection showed that a second node was a quarter of the cost of a cell.
        this.Router(transaction)
            .StreamFor(transaction: transaction, key: key, project: change =>
                change.ProjectChangeFor(key: key, onPresent: onPresent, onAbsent: onAbsent))
            .HoldLazyImpl(
                this.SnapshotCell.SampleLazyMapped(
                    transaction: transaction,
                    f: snapshot =>
                        snapshot.States.TryGetState(key: key, state: out TState? state)
                            ? onPresent(state)
                            : onAbsent()));
}
