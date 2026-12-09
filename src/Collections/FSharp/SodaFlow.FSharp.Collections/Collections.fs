/// <summary>
///     The F# surface over SodaFlow's reactive collections, and the chain of <c>filter</c>,
///     <c>sortBy</c>, and <c>take</c> views derived from them. In a large keyed collection, an
///     observer of one item gets only the changes that name its key.
/// </summary>
/// <remarks>
///     <para>
///         This module is the F# equivalent of the C# extension methods in SodaFlow.Collections,
///         with the arguments in the sequence of a pipeline. The collection is last, thus
///         <c>collection |> filter p |> take 10</c> reads in the sequence of its operations. A
///         predicate and a selector are F# functions and not a <c>Func</c>, and this boundary
///         changes them.
///     </para>
///     <para>
///         An optional value is the F# <c>option</c>. The core answers with a <c>TryGet</c> and
///         with an integer, and not with an optional type. Thus, each language surface can add its
///         own optional type above the core. This module never uses SodaFlow.Functional, and code
///         that installs this package does not use it.
///     </para>
/// </remarks>
module SodaFlow.FSharp.Collections

open System
open System.Collections.Generic
open System.Runtime.CompilerServices
open SodaFlow
open SodaFlow.Collections

/// <summary>
///     The one projection of a value to its optional type. The core keys its per-key cell caches on
///     the projection instance, thus each call gives the same instance. The state, the identity, and
///     the item of an item all use this one, each with its own type. Thus, the holder has one type
///     parameter. The three caches of a collection are different dictionaries, thus one instance for
///     the state and the identity of one type is safe.
/// </summary>
type private Projection<'T> private () =
    // The constructor takes its parameters by in, thus each delegate is a value with an address.
    static member val Some: CellProjection<'T, 'T option> =
        let onPresent = Func<'T, 'T option>(Some)
        let onAbsent = Func<'T option>(fun () -> None)
        CellProjection<'T, 'T option>(&onPresent, &onAbsent)

// --- construction -------------------------------------------------------------------------

/// <summary>
///     Defines a collection from its initial contents and each stream that edits it. There is no
///     imperative entry point. This construction sets the code that can change the collection.
/// </summary>
/// <param name="keySelector">Makes the key of an item from its immutable part.</param>
/// <param name="initialItems">The collection's initial contents.</param>
/// <param name="editStreams">Each stream that edits the collection.</param>
/// <returns>The collection.</returns>
let create
    (keySelector: 'TIdentity -> 'TKey)
    (initialItems: seq<Item<'TIdentity, 'TState>>)
    (editStreams: seq<Stream<CollectionEdit<'TKey, 'TIdentity, 'TState>>>)
    =
    ReactiveCollection<'TKey, 'TIdentity, 'TState>
        .Create(Func<_, _> keySelector, initialItems, Array.ofSeq editStreams)

/// <summary>
///     Defines a collection as <c>create</c> does, with an equality comparer for the keys.
/// </summary>
/// <param name="keyEqualityComparer">The equality comparer for keys.</param>
/// <param name="keySelector">Makes the key of an item from its immutable part.</param>
/// <param name="initialItems">The collection's initial contents.</param>
/// <param name="editStreams">Each stream that edits the collection.</param>
/// <returns>The collection.</returns>
let createWith
    (keyEqualityComparer: IEqualityComparer<'TKey>)
    (keySelector: 'TIdentity -> 'TKey)
    (initialItems: seq<Item<'TIdentity, 'TState>>)
    (editStreams: seq<Stream<CollectionEdit<'TKey, 'TIdentity, 'TState>>>)
    =
    ReactiveCollection<'TKey, 'TIdentity, 'TState>
        .Create(Func<_, _> keySelector, keyEqualityComparer, initialItems, Array.ofSeq editStreams)

/// <summary>
///     Defines a collection whose identities hold their own key, thus a selector is not
///     necessary.
/// </summary>
/// <param name="initialItems">The collection's initial contents.</param>
/// <param name="editStreams">Each stream that edits the collection.</param>
/// <returns>The collection.</returns>
let createByIdentity
    (initialItems: seq<Item<'TIdentity, 'TState>>)
    (editStreams: seq<Stream<CollectionEdit<'TKey, 'TIdentity, 'TState>>>)
    =
    ReactiveCollection.Create<'TKey, 'TIdentity, 'TState>(initialItems, Array.ofSeq editStreams)

/// <summary>
///     Defines a collection as <c>createByIdentity</c> does, with an equality comparer for the
///     keys.
/// </summary>
/// <param name="keyEqualityComparer">The equality comparer for keys.</param>
/// <param name="initialItems">The collection's initial contents.</param>
/// <param name="editStreams">Each stream that edits the collection.</param>
/// <returns>The collection.</returns>
let createByIdentityWith
    (keyEqualityComparer: IEqualityComparer<'TKey>)
    (initialItems: seq<Item<'TIdentity, 'TState>>)
    (editStreams: seq<Stream<CollectionEdit<'TKey, 'TIdentity, 'TState>>>)
    =
    ReactiveCollection.Create<'TKey, 'TIdentity, 'TState>(
        keyEqualityComparer,
        initialItems,
        Array.ofSeq editStreams
    )

/// <summary>
///     Defines a collection as <c>create</c> does, with the initial contents from a cell. The
///     transaction that builds the collection samples the cell at its close.
/// </summary>
/// <param name="keySelector">Makes the key of an item from its immutable part.</param>
/// <param name="initialItems">The collection's initial contents, sampled lazily.</param>
/// <param name="editStreams">Each stream that edits the collection.</param>
/// <returns>The collection.</returns>
let createC
    (keySelector: 'TIdentity -> 'TKey)
    (initialItems: Cell<seq<Item<'TIdentity, 'TState>>>)
    (editStreams: seq<Stream<CollectionEdit<'TKey, 'TIdentity, 'TState>>>)
    =
    ReactiveCollection<'TKey, 'TIdentity, 'TState>
        .Create(Func<_, _> keySelector, initialItems, Array.ofSeq editStreams)

/// <summary>
///     Defines a collection as <c>createWith</c> does, with the initial contents from a cell.
/// </summary>
/// <param name="keyEqualityComparer">The equality comparer for keys.</param>
/// <param name="keySelector">Makes the key of an item from its immutable part.</param>
/// <param name="initialItems">The collection's initial contents, sampled lazily.</param>
/// <param name="editStreams">Each stream that edits the collection.</param>
/// <returns>The collection.</returns>
let createWithC
    (keyEqualityComparer: IEqualityComparer<'TKey>)
    (keySelector: 'TIdentity -> 'TKey)
    (initialItems: Cell<seq<Item<'TIdentity, 'TState>>>)
    (editStreams: seq<Stream<CollectionEdit<'TKey, 'TIdentity, 'TState>>>)
    =
    ReactiveCollection<'TKey, 'TIdentity, 'TState>
        .Create(Func<_, _> keySelector, keyEqualityComparer, initialItems, Array.ofSeq editStreams)

/// <summary>
///     Defines a collection as <c>createByIdentity</c> does, with the initial contents from a
///     cell.
/// </summary>
/// <param name="initialItems">The collection's initial contents, sampled lazily.</param>
/// <param name="editStreams">Each stream that edits the collection.</param>
/// <returns>The collection.</returns>
let createByIdentityC
    (initialItems: Cell<seq<Item<'TIdentity, 'TState>>>)
    (editStreams: seq<Stream<CollectionEdit<'TKey, 'TIdentity, 'TState>>>)
    =
    ReactiveCollection.Create<'TKey, 'TIdentity, 'TState>(initialItems, Array.ofSeq editStreams)

/// <summary>
///     Defines a collection as <c>createByIdentityWith</c> does, with the initial contents from
///     a cell.
/// </summary>
/// <param name="keyEqualityComparer">The equality comparer for keys.</param>
/// <param name="initialItems">The collection's initial contents, sampled lazily.</param>
/// <param name="editStreams">Each stream that edits the collection.</param>
/// <returns>The collection.</returns>
let createByIdentityWithC
    (keyEqualityComparer: IEqualityComparer<'TKey>)
    (initialItems: Cell<seq<Item<'TIdentity, 'TState>>>)
    (editStreams: seq<Stream<CollectionEdit<'TKey, 'TIdentity, 'TState>>>)
    =
    ReactiveCollection.Create<'TKey, 'TIdentity, 'TState>(
        keyEqualityComparer,
        initialItems,
        Array.ofSeq editStreams
    )

/// <summary>An item, from its immutable part and its mutable part.</summary>
/// <param name="identity">The immutable part, which gives the key.</param>
/// <param name="state">The mutable part.</param>
/// <returns>The item.</returns>
let item (identity: 'TIdentity) (state: 'TState) =
    Item<'TIdentity, 'TState>(identity, state)

// --- edits --------------------------------------------------------------------------------

/// <summary>An edit applying one transform to one key.</summary>
/// <param name="key">The key to transform.</param>
/// <param name="transform">The transform to apply to that key's state.</param>
/// <returns>The edit.</returns>
let updateEdit (key: 'TKey) (transform: 'TState -> 'TState) : CollectionEdit<'TKey, 'TIdentity, 'TState> =
    CollectionEdit<'TKey, 'TIdentity, 'TState>.Update(key, Func<_, _> transform)

/// <summary>An edit adding items.</summary>
/// <param name="items">The items to add.</param>
/// <returns>The edit.</returns>
let addEdit (items: seq<Item<'TIdentity, 'TState>>) : CollectionEdit<'TKey, 'TIdentity, 'TState> =
    CollectionEdit<'TKey, 'TIdentity, 'TState>.Add(Array.ofSeq items)

/// <summary>An edit removing keys.</summary>
/// <param name="keys">The keys to remove.</param>
/// <returns>The edit.</returns>
let removeEdit (keys: seq<'TKey>) : CollectionEdit<'TKey, 'TIdentity, 'TState> =
    CollectionEdit<'TKey, 'TIdentity, 'TState>.Remove(Array.ofSeq keys)

/// <summary>Lifts a stream of keyed transforms into edits.</summary>
/// <param name="updatesStream">The stream of keyed transforms.</param>
/// <returns>The stream of edits.</returns>
let fromUpdates
    (updatesStream: Stream<'TKey * ('TState -> 'TState)>)
    : Stream<CollectionEdit<'TKey, 'TIdentity, 'TState>> =
    updatesStream
    |> mapS (fun (key, transform) -> CollectionEdit<'TKey, 'TIdentity, 'TState>.Update(key, Func<_, _> transform))

/// <summary>Lifts a stream of transforms for one fixed key into edits.</summary>
/// <param name="key">The key the transforms apply to.</param>
/// <param name="transformsStream">The stream of transforms.</param>
/// <returns>The stream of edits.</returns>
let fromUpdatesFor
    (key: 'TKey)
    (transformsStream: Stream<'TState -> 'TState>)
    : Stream<CollectionEdit<'TKey, 'TIdentity, 'TState>> =
    transformsStream
    |> mapS (fun transform -> CollectionEdit<'TKey, 'TIdentity, 'TState>.Update(key, Func<_, _> transform))

/// <summary>Lifts a stream of new states for one fixed key into edits.</summary>
/// <param name="key">The key the states apply to.</param>
/// <param name="statesStream">The stream of new states.</param>
/// <returns>The stream of edits.</returns>
let fromStates (key: 'TKey) (statesStream: Stream<'TState>) : Stream<CollectionEdit<'TKey, 'TIdentity, 'TState>> =
    statesStream
    |> mapS (fun state -> CollectionEdit<'TKey, 'TIdentity, 'TState>.Update(key, Func<_, _>(fun _ -> state)))

/// <summary>Lifts a stream of items into edits which add them.</summary>
/// <param name="addsStream">The stream of items to add.</param>
/// <returns>The stream of edits.</returns>
let fromAdds (addsStream: Stream<Item<'TIdentity, 'TState>>) : Stream<CollectionEdit<'TKey, 'TIdentity, 'TState>> =
    addsStream
    |> mapS (fun e -> CollectionEdit<'TKey, 'TIdentity, 'TState>.Add [| e |])

/// <summary>Lifts a stream of keys into edits which remove them.</summary>
/// <param name="removesStream">The stream of keys to remove.</param>
/// <returns>The stream of edits.</returns>
let fromRemoves (removesStream: Stream<'TKey>) : Stream<CollectionEdit<'TKey, 'TIdentity, 'TState>> =
    removesStream
    |> mapS (fun key -> CollectionEdit<'TKey, 'TIdentity, 'TState>.Remove [| key |])

// --- observation --------------------------------------------------------------------------

/// <summary>
///     The mutable part of the item. It is <c>None</c> while the collection or view that it reads
///     has no such key.
/// </summary>
/// <param name="key">The key to monitor.</param>
/// <param name="collection">The collection or view to read.</param>
/// <returns>A cell tracking that key's state.</returns>
/// <remarks>
///     The cost is low, thus code can make one for each bound row. It gets only the changes that
///     name its key, and it does not read the other items. Each collection and each view keeps a
///     weak cache of these cells, one for each key. Thus, N observers of one key through one view
///     share a cell. Two views give two cells, because each view answers for its own members.
///     The key can be missing now. A removal sends <c>None</c>, and a subsequent add with the same
///     key sends <c>Some</c> again. Thus, a view that binds to a key can continue after the item.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let stateCell (key: 'TKey) (collection: ReactiveCollection<'TKey, 'TIdentity, 'TState>) =
    collection.StateCellImpl(key, Projection<'TState>.Some)

/// <summary>The immutable part of the item. It is <c>None</c> while the key is missing.</summary>
/// <param name="key">The key to monitor.</param>
/// <param name="collection">The collection or view to read.</param>
/// <returns>A cell tracking that key's identity.</returns>
/// <remarks>It sends a value only at a structural change, thus it costs almost nothing to
/// hold.</remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let identityCell (key: 'TKey) (collection: ReactiveCollection<'TKey, 'TIdentity, 'TState>) =
    collection.IdentityCellImpl(key, Projection<'TIdentity>.Some)

/// <summary>
///     The two parts of the item together. It is <c>None</c> while the store has no such key.
/// </summary>
/// <param name="key">The key to monitor.</param>
/// <param name="collection">The collection or view to read.</param>
/// <returns>A cell tracking that key's item.</returns>
/// <remarks>
///     Use this for a value that reads the identity and the state together. It gives one
///     optional value, and not two. Thus, no code must answer for an identity with no state, or
///     for a state with no identity. The store cannot give those two conditions.
///     It sends a value at each edit to the state of its key, as <c>stateCell</c> does. Where one
///     binding reads the identity and a different binding reads the state, use the two cells and
///     not this one. <c>identityCell</c> sleeps through an edit to the state, and a value from
///     this one does not.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let itemCell (key: 'TKey) (collection: ReactiveCollection<'TKey, 'TIdentity, 'TState>) =
    collection.ItemCellImpl(key, Projection<Item<'TIdentity, 'TState>>.Some)

/// <summary>The two parts of the item for a key, when there is one.</summary>
/// <param name="key">The key to look up.</param>
/// <param name="snapshot">The snapshot to look in.</param>
/// <returns>The item, or <c>None</c> when the key is missing.</returns>
let lookup (key: 'TKey) (snapshot: CollectionSnapshot<'TKey, 'TIdentity, 'TState>) =
    match snapshot.TryGetItem key with
    | true, item -> Some item
    | _ -> None

/// <summary>The state for a key, when there is one.</summary>
/// <param name="key">The key to look up.</param>
/// <param name="states">The state map to look in.</param>
/// <returns>The state, or <c>None</c> when the key is missing.</returns>
let lookupState (key: 'TKey) (states: StateMap<'TKey, 'TState>) =
    match states.TryGetState key with
    | true, state -> Some state
    | _ -> None

/// <summary>
///     The result of a change on one key. The two levels are deliberate and they give
///     different data. The outer <c>option</c> gives if the key changed, and <c>None</c> means no
///     event for this observer. The inner <c>option</c> gives if the key is in the collection
///     after the change, thus a removal comes as <c>Some None</c>.
/// </summary>
/// <param name="key">The key to read.</param>
/// <param name="change">The change to read.</param>
/// <returns>The change to that key, when there is one.</returns>
let changeFor (key: 'TKey) (change: ItemChange<'TKey, 'TIdentity, 'TState>) =
    match change.TryGetNewState key with
    | true, state -> Some(Some state)
    | _ -> if change.WasChanged key then Some None else None

/// <summary>The position of a key in an ordered set, when the set has that key.</summary>
/// <param name="key">The key to look for.</param>
/// <param name="keys">The ordered set to look in.</param>
/// <returns>Its position, or <c>None</c> when the key is missing.</returns>
/// <remarks>
///     The core answers -1 for a missing key, which is the convention of each other
///     <c>IndexOf</c> in the framework, and it keeps that answer private. This is the only
///     <c>IndexOf</c> in the public F# API, and it answers with an F# type.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let indexOf (key: 'TKey) (keys: OrderedKeys<'TKey, 'TIdentity, 'TState>) =
    match keys.IndexOfInternal key with
    | index when index >= 0 -> Some index
    | _ -> None

/// <summary>The shared item store. Each view of the same root has it.</summary>
/// <param name="collection">The collection or view to read.</param>
/// <returns>A cell that holds the full store.</returns>
let snapshotCell (collection: ReactiveCollection<'TKey, 'TIdentity, 'TState>) = collection.SnapshotCell

/// <summary>This collection's keys, in order.</summary>
/// <param name="collection">The collection or view to read.</param>
/// <returns>A cell holding the ordered keys.</returns>
let keysCell (collection: ReactiveCollection<'TKey, 'TIdentity, 'TState>) = collection.KeysCell

/// <summary>
///     The change to the keys of this view: the keys that entered, the keys that left, the keys
///     that moved, and their new positions. This stream has positions and no states, and
///     <c>itemChangesStream</c> has states and no positions.
/// </summary>
/// <param name="collection">The collection or view to read.</param>
/// <returns>The stream of changes.</returns>
let keyChangesStream (collection: ReactiveCollection<'TKey, 'TIdentity, 'TState>) = collection.KeyChangesStream

/// <summary>
///     Names the kind of one operation of <c>keyChangesStream</c>, with its key and its positions.
///     Each operation is one of the four kinds, thus a match on the four cases is complete.
/// </summary>
/// <param name="operation">An operation from <c>Operations</c> of a view change.</param>
/// <returns>
///     <c>ViewInsert (key, index)</c>, <c>ViewRemove (key, index)</c>,
///     <c>ViewMove (key, fromIndex, toIndex)</c>, or <c>ViewUpdate (key, index)</c>.
/// </returns>
/// <remarks>
///     A move carries no update: the move is the sort, from a change to the value of the key. Thus,
///     read a move as an update that also moved the key. A reset carries no operations. Read
///     <c>IsReset</c> first, and then read the keys of the change again.
///     <para>
///         A match through this pattern allocates the case and its tuple, which holds the key:
///         for an <c>int</c> key, 56 bytes for each operation, and 64 for a move, on .NET 10.
///         A type test, such as
///         <c>:? ViewInsert&lt;_&gt; as insert</c>, allocates nothing. Use a type test in a loop
///         over the operations of a large change.
///     </para>
/// </remarks>
let (|ViewInsert|ViewRemove|ViewMove|ViewUpdate|) (operation: ViewOperation<'TKey>) =
    match operation with
    | :? ViewInsert<'TKey> as insert -> ViewInsert(insert.Key, insert.Index)
    | :? ViewRemove<'TKey> as remove -> ViewRemove(remove.Key, remove.Index)
    | :? ViewMove<'TKey> as move -> ViewMove(move.Key, move.FromIndex, move.ToIndex)
    | _ ->
        // ViewOperation has no other subclass: its constructor is private protected.
        let update = operation :?> ViewUpdate<'TKey>
        ViewUpdate(update.Key, update.Index)

/// <summary>The outer view. It sends a value only at a change of the item count or a change of a
/// key.</summary>
/// <param name="collection">The collection to read.</param>
/// <returns>A cell holding the identity map.</returns>
let shapeCell (collection: ReactiveCollection<'TKey, 'TIdentity, 'TState>) = collection.ShapeCell

/// <summary>
///     The change to the store: the keys of the items that an edit added, removed, or changed,
///     with the new state of each one. This stream has states and no positions, and
///     <c>keyChangesStream</c> has positions and no states.
///     It is on the root only, because it gives the shared store and not one view. For a total
///     across a filtered view, fold <c>keyChangesStream</c>.
/// </summary>
/// <param name="collection">The root collection to read.</param>
/// <returns>The stream of keyed changes.</returns>
let itemChangesStream (collection: ReactiveCollection<'TKey, 'TIdentity, 'TState>) = collection.ItemChangesStream

// --- views --------------------------------------------------------------------------------

/// <summary>Reorders by key, over any stage.</summary>
/// <param name="upstream">The collection or view to reorder.</param>
/// <returns>A view ordered by key.</returns>
/// <remarks>
///     With no comparer, a string compares by ordinal, and not by the culture of the thread. Each
///     other type compares with its default comparer.
///     A key type with no order makes this call throw. Give such keys a comparer, or sort by a
///     value.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let sortByKey (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>) =
    CollectionViewUtility.SortByKeyImpl(upstream, DefaultOrderComparer<'TKey>.OfKeys(), false)

/// <summary>Reorders by key, descending, over any stage.</summary>
/// <param name="upstream">The collection or view to reorder.</param>
/// <returns>A view ordered by key, descending.</returns>
/// <remarks>
///     With no comparer, a string compares by ordinal, and not by the culture of the thread. Each
///     other type compares with its default comparer.
///     A key type with no order makes this call throw. Give such keys a comparer, or sort by a
///     value.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let sortByKeyDescending (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>) =
    CollectionViewUtility.SortByKeyImpl(upstream, DefaultOrderComparer<'TKey>.OfKeys(), true)

/// <summary>Reorders by key, over any stage, with an explicit comparer.</summary>
/// <param name="keyComparer">The comparer to order keys by.</param>
/// <param name="isDescending">True when the sort uses the opposite direction.</param>
/// <param name="upstream">The collection or view to reorder.</param>
/// <returns>A view ordered by key.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let sortByKeyWith
    (keyComparer: IComparer<'TKey>)
    (isDescending: bool)
    (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>)
    =
    CollectionViewUtility.SortByKeyImpl(upstream, keyComparer, isDescending)

/// <summary>Reorders by arrival, which is the order of the collection. It is available above
/// each stage.</summary>
/// <param name="upstream">The collection or view to reorder.</param>
/// <returns>A view in the order its items arrived.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let sortByArrival (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>) =
    CollectionViewUtility.SortByArrivalImpl upstream

/// <summary>Narrows the view and keeps the upstream order.</summary>
/// <param name="predicate">True when an item is in the view.</param>
/// <param name="upstream">The collection or view to narrow.</param>
/// <returns>A view with the items that the predicate accepts.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let filter (predicate: 'TIdentity -> 'TState -> bool) (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>) =
    CollectionViewUtility.FilterImpl(upstream, CellInternal.ConstantImpl(Func<_, _, _> predicate))

/// <summary>
///     Narrows the view with a predicate that can change. Each change to the predicate tests each
///     item of the upstream again. The view reports the keys that entered and left as inserts and
///     removals, not as a reset. Thus, a criteria from a keystroke needs a Calm stage above this
///     one.
/// </summary>
/// <param name="predicateCell">The predicate in force.</param>
/// <param name="upstream">The collection or view to narrow.</param>
/// <returns>A view with the items that the predicate accepts.</returns>
/// <remarks>
///     When more keys move than a list of them is worth, this stage builds again and reports a
///     reset. That build costs <c>O(m log m)</c> in the size of the upstream.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let filterC
    (predicateCell: Cell<'TIdentity -> 'TState -> bool>)
    (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>)
    =
    CollectionViewUtility.FilterImpl(upstream, predicateCell |> mapC (fun predicate -> Func<_, _, _> predicate))

/// <summary>
///     Narrows the view with a predicate that reads criteria from a cell, such as the text of a
///     search box or a toggle. Each change to the criteria tests each item of the upstream again.
///     The view reports the keys that entered and left as inserts and removals, not as a reset.
///     Thus, a criteria from a keystroke needs a Calm stage above this one.
/// </summary>
/// <param name="criteriaCell">The criteria in force.</param>
/// <param name="predicate">True when an item is in the view, from the criteria and the item.</param>
/// <param name="upstream">The collection or view to narrow.</param>
/// <returns>A view with the items that the predicate accepts.</returns>
/// <remarks>
///     This is <c>filterC</c> with the criteria apart from the function, thus the caller does not
///     map the cell to a function. When more keys move than a list of them is worth, this stage
///     builds again and reports a reset. That build costs <c>O(m log m)</c> in the size of the
///     upstream.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let filterCriteriaC
    (criteriaCell: Cell<'TCriteria>)
    (predicate: 'TCriteria -> 'TIdentity -> 'TState -> bool)
    (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>)
    =
    CollectionViewUtility.FilterImpl(
        upstream,
        criteriaCell
        |> mapC (fun criteria -> Func<_, _, _>(fun identity state -> predicate criteria identity state))
    )

/// <summary>Reorders the view by a value projected from each item.</summary>
/// <param name="selector">Projects the sort value from an item.</param>
/// <param name="upstream">The collection or view to reorder.</param>
/// <returns>A view ordered by that value.</returns>
/// <remarks>
///     With no comparer, a string compares by ordinal, and not by the culture of the thread. Each
///     other type compares with its default comparer.
///     Two keys with equal sort values stay in the sequence of their arrival. Thus, the type of
///     the keys needs no order.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let sortBy (selector: 'TIdentity -> 'TState -> 'TSortKey) (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>) =
    CollectionViewUtility.SortByImpl(
        upstream,
        Func<_, _, _> selector,
        DefaultOrderComparer<'TSortKey>.Instance,
        ArrivalTieBreak<'TKey>.Instance,
        false
    )

/// <summary>Reorders the view, descending, by a value projected from each item.</summary>
/// <param name="selector">Projects the sort value from an item.</param>
/// <param name="upstream">The collection or view to reorder.</param>
/// <returns>A view ordered by that value, descending.</returns>
/// <remarks>
///     With no comparer, a string compares by ordinal, and not by the culture of the thread. Each
///     other type compares with its default comparer.
///     Two keys with equal sort values stay in the sequence of their arrival. Thus, the type of
///     the keys needs no order.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let sortByDescending
    (selector: 'TIdentity -> 'TState -> 'TSortKey)
    (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>)
    =
    CollectionViewUtility.SortByImpl(
        upstream,
        Func<_, _, _> selector,
        DefaultOrderComparer<'TSortKey>.Instance,
        ArrivalTieBreak<'TKey>.Instance,
        true
    )

/// <summary>
///     Narrows the view with a predicate on the immutable part of each item, which is its
///     identity. A state edit cannot change that part.
/// </summary>
/// <param name="predicate">True when an item is in the view, from its identity.</param>
/// <param name="upstream">The collection or view to narrow.</param>
/// <returns>A view with the items that the predicate accepts.</returns>
/// <remarks>
///     This gives the same members as <c>filter</c> for the same answers, and it costs less to
///     keep. A state edit cannot move a key into this filter or out of it, thus the stage does not
///     test the predicate again and does not read the previous membership of the key. The
///     predicate receives the identity and not the state, thus it cannot read the state that it
///     says it does not read.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let filterByIdentity (predicate: 'TIdentity -> bool) (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>) =
    CollectionViewUtility.FilterByIdentityImpl(upstream, CellInternal.ConstantImpl(Func<_, _> predicate))

/// <summary>
///     Narrows the view with a predicate on the identity of each item that can change. Each change
///     to the predicate tests each item of the upstream again. The view reports the keys that
///     entered and left as inserts and removals, not as a reset. Thus, a criteria from a keystroke
///     needs a Calm stage above this one.
/// </summary>
/// <param name="predicateCell">The predicate in force.</param>
/// <param name="upstream">The collection or view to narrow.</param>
/// <returns>A view with the items that the predicate accepts.</returns>
/// <remarks>
///     See <c>filterByIdentity</c>. A state edit still does not test the predicate. When a change
///     to the predicate moves more keys than a list of them is worth, this stage builds again and
///     reports a reset. That build costs <c>O(m log m)</c> in the size of the upstream.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let filterByIdentityC
    (predicateCell: Cell<'TIdentity -> bool>)
    (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>)
    =
    CollectionViewUtility.FilterByIdentityImpl(upstream, predicateCell |> mapC (fun predicate -> Func<_, _> predicate))

/// <summary>
///     Narrows the view with a predicate on the identity of each item that reads criteria from a
///     cell. Each change to the criteria tests each item of the upstream again. The view reports
///     the keys that entered and left as inserts and removals, not as a reset. Thus, a criteria
///     from a keystroke needs a Calm stage above this one.
/// </summary>
/// <param name="criteriaCell">The criteria in force.</param>
/// <param name="predicate">True when an item is in the view, from the criteria and its identity.</param>
/// <param name="upstream">The collection or view to narrow.</param>
/// <returns>A view with the items that the predicate accepts.</returns>
/// <remarks>
///     This is <c>filterByIdentityC</c> with the criteria apart from the function. A state edit
///     still does not test the predicate. When a change to the criteria moves more keys than a
///     list of them is worth, this stage builds again and reports a reset. That build costs
///     <c>O(m log m)</c> in the size of the upstream.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let filterByIdentityCriteriaC
    (criteriaCell: Cell<'TCriteria>)
    (predicate: 'TCriteria -> 'TIdentity -> bool)
    (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>)
    =
    CollectionViewUtility.FilterByIdentityImpl(
        upstream,
        criteriaCell
        |> mapC (fun criteria -> Func<_, _>(fun identity -> predicate criteria identity))
    )

/// <summary>
///     Reorders the view by a value from the immutable part of each item, which is its identity.
///     A state edit cannot change that part.
/// </summary>
/// <param name="selector">Projects the sort value from an item's identity.</param>
/// <param name="upstream">The collection or view to reorder.</param>
/// <returns>A view ordered by that value.</returns>
/// <remarks>
///     This gives the same order as <c>sortBy</c> for the same values, and it costs less to keep.
///     A state edit cannot move a key in this order, thus a stage does not sort a key again when
///     it hears only that the key changed, and the construction of the stage never reads the state
///     map. The selector receives the identity and not the state, thus it cannot read the state
///     that it says it does not read.
///     With no comparer, a string compares by ordinal, and not by the culture of
///     the thread. Each other type compares with its default comparer.
///     Two keys with equal sort values stay in the sequence of their arrival. Thus, the type of
///     the keys needs no order.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let sortByIdentity (selector: 'TIdentity -> 'TSortKey) (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>) =
    CollectionViewUtility.SortByIdentityImpl(
        upstream,
        Func<_, _> selector,
        DefaultOrderComparer<'TSortKey>.Instance,
        ArrivalTieBreak<'TKey>.Instance,
        false
    )

/// <summary>
///     Reorders the view, descending, by a value projected from each item's identity.
/// </summary>
/// <param name="selector">Projects the sort value from an item's identity.</param>
/// <param name="upstream">The collection or view to reorder.</param>
/// <returns>A view ordered by that value, descending.</returns>
/// <remarks>
///     With no comparer, a string compares by ordinal, and not by the culture of the thread. Each
///     other type compares with its default comparer.
///     Two keys with equal sort values stay in the sequence of their arrival. Thus, the type of
///     the keys needs no order.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let sortByIdentityDescending
    (selector: 'TIdentity -> 'TSortKey)
    (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>)
    =
    CollectionViewUtility.SortByIdentityImpl(
        upstream,
        Func<_, _> selector,
        DefaultOrderComparer<'TSortKey>.Instance,
        ArrivalTieBreak<'TKey>.Instance,
        true
    )

/// <summary>
///     Reorders the view by a value projected from each item's identity, with explicit comparers.
/// </summary>
/// <param name="selector">Projects the sort value from an item's identity.</param>
/// <param name="sortComparer">Compares two projected sort values.</param>
/// <param name="keyComparer">Compares two keys with equal sort values, thus the order is total.</param>
/// <param name="isDescending">True when the sort uses the opposite direction.</param>
/// <param name="upstream">The collection or view to reorder.</param>
/// <returns>A view in that order.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let sortByIdentityWith
    (selector: 'TIdentity -> 'TSortKey)
    (sortComparer: IComparer<'TSortKey>)
    (keyComparer: IComparer<'TKey>)
    (isDescending: bool)
    (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>)
    =
    CollectionViewUtility.SortByIdentityImpl(upstream, Func<_, _> selector, sortComparer, keyComparer, isDescending)

/// <summary>
///     Reorders the view by a value projected from each item's identity, with a comparer for that
///     value. Two keys with equal sort values stay in the sequence of their arrival.
/// </summary>
/// <param name="selector">Projects the sort value from an item's identity.</param>
/// <param name="sortComparer">Compares two projected sort values.</param>
/// <param name="isDescending">True when the sort uses the opposite direction.</param>
/// <param name="upstream">The collection or view to reorder.</param>
/// <returns>A view in that order.</returns>
/// <remarks>
///     This order compares no two keys, thus the type of the keys needs no order. A key that an
///     edit removes and then adds is a new arrival. The direction applies to the sort values only.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let sortByIdentityComparer
    (selector: 'TIdentity -> 'TSortKey)
    (sortComparer: IComparer<'TSortKey>)
    (isDescending: bool)
    (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>)
    =
    CollectionViewUtility.SortByIdentityImpl(
        upstream,
        Func<_, _> selector,
        sortComparer,
        ArrivalTieBreak<'TKey>.Instance,
        isDescending
    )

/// <summary>
///     Reorders the view with explicit comparers. The sort key type stays a generic parameter to
///     the comparer, thus this code compares each sort value as its own type and never boxes
///     it.
/// </summary>
/// <param name="selector">Projects the sort value from an item.</param>
/// <param name="sortComparer">Compares two projected sort values.</param>
/// <param name="keyComparer">Compares two keys with equal sort values, thus the order is total.</param>
/// <param name="isDescending">True when the sort uses the opposite direction.</param>
/// <param name="upstream">The collection or view to reorder.</param>
/// <returns>A view in that order.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let sortByWith
    (selector: 'TIdentity -> 'TState -> 'TSortKey)
    (sortComparer: IComparer<'TSortKey>)
    (keyComparer: IComparer<'TKey>)
    (isDescending: bool)
    (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>)
    =
    CollectionViewUtility.SortByImpl(upstream, Func<_, _, _> selector, sortComparer, keyComparer, isDescending)

/// <summary>
///     Reorders the view by a value projected from each item, with a comparer for that value. Two
///     keys with equal sort values stay in the sequence of their arrival.
/// </summary>
/// <param name="selector">Projects the sort value from an item.</param>
/// <param name="sortComparer">Compares two projected sort values.</param>
/// <param name="isDescending">True when the sort uses the opposite direction.</param>
/// <param name="upstream">The collection or view to reorder.</param>
/// <returns>A view in that order.</returns>
/// <remarks>
///     This order compares no two keys, thus the type of the keys needs no order. A key that an
///     edit removes and then adds is a new arrival. The direction applies to the sort values only.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let sortByComparer
    (selector: 'TIdentity -> 'TState -> 'TSortKey)
    (sortComparer: IComparer<'TSortKey>)
    (isDescending: bool)
    (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>)
    =
    CollectionViewUtility.SortByImpl(
        upstream,
        Func<_, _, _> selector,
        sortComparer,
        ArrivalTieBreak<'TKey>.Instance,
        isDescending
    )

/// <summary>Reorders the view by an order that does not change.</summary>
/// <param name="order">The order to sort by.</param>
/// <param name="upstream">The collection or view to reorder.</param>
/// <returns>A view in that order.</returns>
/// <remarks>
///     This is the shape of a sort with more than one level whose levels do not change. Build the
///     order with <c>orderBy</c> and <c>thenBy</c>, and send the collection here. An order that
///     changes goes in a cell. See <c>sortByOrderC</c>.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let sortByOrder
    (order: KeyOrder<'TKey, 'TIdentity, 'TState>)
    (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>)
    =
    CollectionViewUtility.SortByImpl(upstream, CellInternal.ConstantImpl order)

/// <summary>Reorders the view by whichever order the cell currently holds.</summary>
/// <param name="orderCell">The order for the sort. It can change.</param>
/// <param name="upstream">The collection or view to reorder.</param>
/// <returns>A view in whichever order that cell holds.</returns>
/// <remarks>
///     This stage is the base of the other sorts, and the order of each one does not change. This
///     stage is also the shape of a column header that a user can click. Build the orders with
///     <c>orderBy</c> and the functions below it, which are the equivalent of those sorts. An
///     order holds its own sort value type, thus one cell can hold orders that sort on values of
///     different types.
///     A new order is a change of criteria, as each other criteria is. It builds this stage again
///     and reports a reset. A stage below sorts again in the new order and no code tells it to,
///     because a filter builds from the current order of its upstream. It is always a reset, also
///     when the new order is the previous order in the opposite direction. A change of order is
///     never a set of moves, because a move is for a key that a change of value moved.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let sortByOrderC
    (orderCell: Cell<KeyOrder<'TKey, 'TIdentity, 'TState>>)
    (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>)
    =
    CollectionViewUtility.SortByImpl(upstream, orderCell)

/// <summary>An order by a value projected from each item.</summary>
/// <param name="selector">Projects the sort value from an item.</param>
/// <returns>The order.</returns>
/// <remarks>
///     With no comparer, a string compares by ordinal, and not by the culture of the thread. Each
///     other type compares with its default comparer.
///     Two keys with equal sort values stay in the sequence of their arrival. Thus, the type of
///     the keys needs no order.
/// </remarks>
let orderBy (selector: 'TIdentity -> 'TState -> 'TSortKey) : KeyOrder<'TKey, 'TIdentity, 'TState> =
    KeyOrder<'TKey, 'TIdentity, 'TState>
        .By(Func<_, _, _> selector)

/// <summary>An order, descending, by a value projected from each item.</summary>
/// <param name="selector">Projects the sort value from an item.</param>
/// <returns>The order.</returns>
/// <remarks>
///     With no comparer, a string compares by ordinal, and not by the culture of the thread. Each
///     other type compares with its default comparer.
///     Two keys with equal sort values stay in the sequence of their arrival. Thus, the type of
///     the keys needs no order.
/// </remarks>
let orderByDescending (selector: 'TIdentity -> 'TState -> 'TSortKey) : KeyOrder<'TKey, 'TIdentity, 'TState> =
    KeyOrder<'TKey, 'TIdentity, 'TState>
        .ByDescending(Func<_, _, _> selector)

/// <summary>
///     An order by a value from each item, with explicit comparers. The sort key type stays a
///     generic parameter to the comparer, thus this code compares each sort value as its own type
///     and never boxes it.
/// </summary>
/// <param name="selector">Projects the sort value from an item.</param>
/// <param name="sortComparer">Compares two projected sort values.</param>
/// <param name="keyComparer">Compares two keys with equal sort values, thus the order is total.</param>
/// <param name="isDescending">True when the sort uses the opposite direction.</param>
/// <returns>The order.</returns>
let orderByWith
    (selector: 'TIdentity -> 'TState -> 'TSortKey)
    (sortComparer: IComparer<'TSortKey>)
    (keyComparer: IComparer<'TKey>)
    (isDescending: bool)
    : KeyOrder<'TKey, 'TIdentity, 'TState> =
    KeyOrder<'TKey, 'TIdentity, 'TState>.By(Func<_, _, _> selector, sortComparer, keyComparer, isDescending)

/// <summary>
///     An order by a value from each item, with a comparer for that value. Two keys with equal sort
///     values stay in the sequence of their arrival.
/// </summary>
/// <param name="selector">Projects the sort value from an item.</param>
/// <param name="sortComparer">Compares two projected sort values.</param>
/// <param name="isDescending">True when the sort uses the opposite direction.</param>
/// <returns>The order.</returns>
/// <remarks>
///     This order compares no two keys, thus the type of the keys needs no order. A key that an
///     edit removes and then adds is a new arrival. The direction applies to the sort values only.
/// </remarks>
let orderByComparer
    (selector: 'TIdentity -> 'TState -> 'TSortKey)
    (sortComparer: IComparer<'TSortKey>)
    (isDescending: bool)
    : KeyOrder<'TKey, 'TIdentity, 'TState> =
    KeyOrder<'TKey, 'TIdentity, 'TState>.By(Func<_, _, _> selector, sortComparer, isDescending)

/// <summary>
///     An order by a value from the immutable part of each item only. A state edit cannot change
///     that part.
/// </summary>
/// <param name="selector">Projects the sort value from an identity.</param>
/// <returns>The order.</returns>
/// <remarks>
///     This costs less to keep than <c>orderBy</c> for the same values. A stage in this order
///     does not sort a key again when it hears only that the key changed, and the construction of
///     a stage never reads the state map. The selector does not receive the state, thus it cannot
///     read the state that it says it does not read.
///     With no comparer, a string compares by ordinal, and not by the culture of
///     the thread. Each other type compares with its default comparer.
///     Two keys with equal sort values stay in the sequence of their arrival. Thus, the type of
///     the keys needs no order.
/// </remarks>
let orderByIdentity (selector: 'TIdentity -> 'TSortKey) : KeyOrder<'TKey, 'TIdentity, 'TState> =
    KeyOrder<'TKey, 'TIdentity, 'TState>
        .ByIdentity(Func<_, _> selector)

/// <summary>
///     An order, descending, by a value from the immutable part of each item only.
/// </summary>
/// <param name="selector">Projects the sort value from an identity.</param>
/// <returns>The order.</returns>
/// <remarks>
///     With no comparer, a string compares by ordinal, and not by the culture of the thread. Each
///     other type compares with its default comparer.
///     Two keys with equal sort values stay in the sequence of their arrival. Thus, the type of
///     the keys needs no order.
/// </remarks>
let orderByIdentityDescending (selector: 'TIdentity -> 'TSortKey) : KeyOrder<'TKey, 'TIdentity, 'TState> =
    KeyOrder<'TKey, 'TIdentity, 'TState>
        .ByIdentityDescending(Func<_, _> selector)

/// <summary>
///     An order by a value from the immutable part of each item only, with explicit
///     comparers.
/// </summary>
/// <param name="selector">Projects the sort value from an identity.</param>
/// <param name="sortComparer">Compares two projected sort values.</param>
/// <param name="keyComparer">Compares two keys with equal sort values, thus the order is total.</param>
/// <param name="isDescending">True when the sort uses the opposite direction.</param>
/// <returns>The order.</returns>
let orderByIdentityWith
    (selector: 'TIdentity -> 'TSortKey)
    (sortComparer: IComparer<'TSortKey>)
    (keyComparer: IComparer<'TKey>)
    (isDescending: bool)
    : KeyOrder<'TKey, 'TIdentity, 'TState> =
    KeyOrder<'TKey, 'TIdentity, 'TState>.ByIdentity(Func<_, _> selector, sortComparer, keyComparer, isDescending)

/// <summary>
///     An order by a value from the immutable part of each item only, with a comparer for that
///     value. Two keys with equal sort values stay in the sequence of their arrival.
/// </summary>
/// <param name="selector">Projects the sort value from an identity.</param>
/// <param name="sortComparer">Compares two projected sort values.</param>
/// <param name="isDescending">True when the sort uses the opposite direction.</param>
/// <returns>The order.</returns>
/// <remarks>
///     This order compares no two keys, thus the type of the keys needs no order. A key that an
///     edit removes and then adds is a new arrival. The direction applies to the sort values only.
/// </remarks>
let orderByIdentityComparer
    (selector: 'TIdentity -> 'TSortKey)
    (sortComparer: IComparer<'TSortKey>)
    (isDescending: bool)
    : KeyOrder<'TKey, 'TIdentity, 'TState> =
    KeyOrder<'TKey, 'TIdentity, 'TState>.ByIdentity(Func<_, _> selector, sortComparer, isDescending)

/// <summary>An order by key, over any stage.</summary>
/// <returns>The order.</returns>
/// <remarks>
///     With no comparer, a string compares by ordinal, and not by the culture of the thread. Each
///     other type compares with its default comparer.
///     A key type with no order makes this call throw. Give such keys a comparer, or sort by a
///     value.
/// </remarks>
let orderByKey () : KeyOrder<'TKey, 'TIdentity, 'TState> =
    KeyOrder<'TKey, 'TIdentity, 'TState>.ByKey()

/// <summary>An order by key, descending, over any stage.</summary>
/// <returns>The order.</returns>
/// <remarks>
///     With no comparer, a string compares by ordinal, and not by the culture of the thread. Each
///     other type compares with its default comparer.
///     A key type with no order makes this call throw. Give such keys a comparer, or sort by a
///     value.
/// </remarks>
let orderByKeyDescending () : KeyOrder<'TKey, 'TIdentity, 'TState> =
    KeyOrder<'TKey, 'TIdentity, 'TState>.ByKeyDescending()

/// <summary>An order by key, over any stage, with an explicit comparer.</summary>
/// <param name="keyComparer">The comparer to order keys by.</param>
/// <param name="isDescending">True when the sort uses the opposite direction.</param>
/// <returns>The order.</returns>
let orderByKeyWith (keyComparer: IComparer<'TKey>) (isDescending: bool) : KeyOrder<'TKey, 'TIdentity, 'TState> =
    KeyOrder<'TKey, 'TIdentity, 'TState>.ByKey(keyComparer, isDescending)

/// <summary>An order by arrival, which is the order of the collection. It is available above
/// each stage.</summary>
/// <returns>The order.</returns>
/// <remarks>
///     With a sort, this is the path from a cell back to no sort. It is the third state of a
///     column header that moves between ascending, descending, and off.
/// </remarks>
let orderByArrival () : KeyOrder<'TKey, 'TIdentity, 'TState> =
    KeyOrder<'TKey, 'TIdentity, 'TState>.ByArrival()

/// <summary>An order with a second level, by a value from each item, for keys with equal sort
/// values.</summary>
/// <param name="selector">Projects the next level's sort value from an item.</param>
/// <param name="order">The order to refine. It does not change.</param>
/// <returns>The refined order.</returns>
/// <remarks>
///     This is the equivalent of <c>ThenBy</c> after <c>OrderBy</c> in LINQ. The new level
///     selects only between keys that the order ranks equal. An order with one level or two
///     levels keeps the sort value type of each level to its comparer, and boxes nothing. An order
///     with three levels or more holds each sort value as an object. Thus, a level whose sort
///     value is a value type boxes it one time for each key that the order sorts. A comparison
///     allocates nothing. The key is the last level in each order.
///     With no comparer, a string compares by ordinal, and not by the culture of
///     the thread. Each other type compares with its default comparer.
/// </remarks>
let thenBy
    (selector: 'TIdentity -> 'TState -> 'TSortKey)
    (order: KeyOrder<'TKey, 'TIdentity, 'TState>)
    : KeyOrder<'TKey, 'TIdentity, 'TState> =
    order.ThenBy(Func<_, _, _> selector)

/// <summary>An order with a second level, descending, by a value from each item, for keys with
/// equal sort values.</summary>
/// <param name="selector">Projects the next level's sort value from an item.</param>
/// <param name="order">The order to refine. It does not change.</param>
/// <returns>The refined order.</returns>
/// <remarks>
///     With no comparer, a string compares by ordinal, and not by the culture of the thread. Each
///     other type compares with its default comparer.
/// </remarks>
let thenByDescending
    (selector: 'TIdentity -> 'TState -> 'TSortKey)
    (order: KeyOrder<'TKey, 'TIdentity, 'TState>)
    : KeyOrder<'TKey, 'TIdentity, 'TState> =
    order.ThenByDescending(Func<_, _, _> selector)

/// <summary>An order with a second level, by a value from each item, for keys with equal sort
/// values, with a comparer.</summary>
/// <param name="selector">Projects the next level's sort value from an item.</param>
/// <param name="sortComparer">Compares two of the next level's sort values.</param>
/// <param name="isDescending">
///     True when this level uses the opposite direction, at each direction of the levels above it.
/// </param>
/// <param name="order">The order to refine. It does not change.</param>
/// <returns>The refined order.</returns>
/// <remarks>
///     There is no key comparer for this call. The key is the last level in each order, and the
///     construction of the first level selected the comparer for it.
/// </remarks>
let thenByWith
    (selector: 'TIdentity -> 'TState -> 'TSortKey)
    (sortComparer: IComparer<'TSortKey>)
    (isDescending: bool)
    (order: KeyOrder<'TKey, 'TIdentity, 'TState>)
    : KeyOrder<'TKey, 'TIdentity, 'TState> =
    order.ThenBy(Func<_, _, _> selector, sortComparer, isDescending)

/// <summary>
///     An order with a second level, by a value from the immutable part of each item only, for
///     keys with equal sort values.
/// </summary>
/// <param name="selector">Projects the next level's sort value from an identity.</param>
/// <param name="order">The order to refine. It does not change.</param>
/// <returns>The refined order.</returns>
/// <remarks>
///     The refined order uses the identity only when the order that it refines also uses the
///     identity only. One level that reads the state is sufficient to let a state edit move a
///     key.
///     With no comparer, a string compares by ordinal, and not by the culture of
///     the thread. Each other type compares with its default comparer.
/// </remarks>
let thenByIdentity
    (selector: 'TIdentity -> 'TSortKey)
    (order: KeyOrder<'TKey, 'TIdentity, 'TState>)
    : KeyOrder<'TKey, 'TIdentity, 'TState> =
    order.ThenByIdentity(Func<_, _> selector)

/// <summary>
///     An order with a second level, descending, by a value from the immutable part of each item
///     only, for keys with equal sort values.
/// </summary>
/// <param name="selector">Projects the next level's sort value from an identity.</param>
/// <param name="order">The order to refine. It does not change.</param>
/// <returns>The refined order.</returns>
/// <remarks>
///     With no comparer, a string compares by ordinal, and not by the culture of the thread. Each
///     other type compares with its default comparer.
/// </remarks>
let thenByIdentityDescending
    (selector: 'TIdentity -> 'TSortKey)
    (order: KeyOrder<'TKey, 'TIdentity, 'TState>)
    : KeyOrder<'TKey, 'TIdentity, 'TState> =
    order.ThenByIdentityDescending(Func<_, _> selector)

/// <summary>
///     An order with a second level, by a value from the immutable part of each item only, for
///     keys with equal sort values, with a comparer.
/// </summary>
/// <param name="selector">Projects the next level's sort value from an identity.</param>
/// <param name="sortComparer">Compares two of the next level's sort values.</param>
/// <param name="isDescending">
///     True when this level uses the opposite direction, at each direction of the levels above it.
/// </param>
/// <param name="order">The order to refine. It does not change.</param>
/// <returns>The refined order.</returns>
let thenByIdentityWith
    (selector: 'TIdentity -> 'TSortKey)
    (sortComparer: IComparer<'TSortKey>)
    (isDescending: bool)
    (order: KeyOrder<'TKey, 'TIdentity, 'TState>)
    : KeyOrder<'TKey, 'TIdentity, 'TState> =
    order.ThenByIdentity(Func<_, _> selector, sortComparer, isDescending)

/// <summary>
///     The first <c>limit</c> keys of the upstream — the top-n of whatever ordering and filtering
///     precedes it.
/// </summary>
/// <remarks>
///     A negative <c>limit</c> throws <c>ArgumentOutOfRangeException</c>. <c>takeC</c> counts a
///     negative value as zero, because a throw there fails the transaction that moved the cell.
/// </remarks>
/// <param name="limit">The number of keys to keep.</param>
/// <param name="upstream">The collection or view to window.</param>
/// <returns>A view of that window.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let take (limit: int) (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>) =
    CollectionViewUtility.TakeImpl(upstream, limit)

/// <summary>The first keys of the upstream, and that count can change.</summary>
/// <param name="limitCell">The number of keys to keep.</param>
/// <param name="upstream">The collection or view to window.</param>
/// <returns>A view of that window.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let takeC (limitCell: Cell<int>) (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>) =
    CollectionViewUtility.TakeImpl(upstream, limitCell)

/// <summary>
///     <c>limit</c> keys of the upstream starting at <c>offset</c> — a page of whatever ordering
///     and filtering precedes it.
/// </summary>
/// <remarks>
///     There is no <c>skip</c> for a pair with <c>take</c>, for this cause. A window with the two
///     ends has a limit, thus this stage stays <c>O(limit)</c> for each transaction. A skip alone
///     gives a view whose size follows the collection. A page also needs the two ends.
///     A negative <c>offset</c> or <c>limit</c> throws <c>ArgumentOutOfRangeException</c>.
///     <c>sliceC</c> counts a negative value as zero, because a throw there fails the
///     transaction that moved the cell.
/// </remarks>
/// <param name="offset">The number of keys before the start of the window.</param>
/// <param name="limit">The number of keys to keep.</param>
/// <param name="upstream">The collection or view to window.</param>
/// <returns>A view of that window.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let slice (offset: int) (limit: int) (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>) =
    CollectionViewUtility.SliceImpl(upstream, offset, limit)

/// <summary>
///     A page of the upstream where each end can change. Send a new offset to move to a different
///     page.
/// </summary>
/// <param name="offsetCell">The number of keys before the start of the window.</param>
/// <param name="limitCell">The number of keys to keep.</param>
/// <param name="upstream">The collection or view to window.</param>
/// <returns>A view of that window.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let sliceC (offsetCell: Cell<int>) (limitCell: Cell<int>) (upstream: ReactiveCollection<'TKey, 'TIdentity, 'TState>) =
    CollectionViewUtility.SliceImpl(upstream, offsetCell, limitCell)

/// <summary>
///     One object per key, in this collection's order, so a list can bind to something stable.
/// </summary>
/// <remarks>
///     This is the end of a chain and not a stage in one. The result is objects, and an object
///     has no identity and no state for a subsequent stage. <c>project</c> runs one time for each
///     key and this code keeps the object. Thus, a collection whose items changed, and whose
///     members and order did not change, gives the same objects in the same sequence. Build each
///     object from <c>stateCell</c> and <c>identityCell</c>, and the object then follows its own
///     item.
///     <para />
///     <c>MappedItems.DefaultRetainedBeyondTheView</c> limits the objects that this code keeps.
///     Use <c>mapRetaining</c> to set that limit, and <c>mapWith</c> to set it and to get a message
///     at each removal.
/// </remarks>
/// <param name="project">Builds the object for one key.</param>
/// <param name="collection">The collection or view to project.</param>
/// <returns>The projected objects, and the means to release them.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let map (project: 'TKey -> 'TResult) (collection: ReactiveCollection<'TKey, 'TIdentity, 'TState>) =
    CollectionViewUtility.MapImpl(collection, Func<_, _> project, MappedItems.DefaultRetainedBeyondTheView, null)

/// <summary>
///     The same, choosing how much to keep and hearing about what is dropped.
/// </summary>
/// <remarks>
///     The limit counts the keys that <i>left</i>. This code keeps each key that is here now, at
///     each value of the limit, thus a limit below the size of the collection cannot remove an
///     object from the screen. <c>onEvicted</c> is the position to release the resources of a
///     projected object. A disposal of the result releases the objects that this code holds, and
///     an eviction never reaches those.
///     <para>
///         <c>onEvicted</c> runs after the transaction that removed the object, when the items no
///         longer hold the object and no transaction is open. Thus, it can send, and each send is a
///         transaction of its own. A transaction that fails removes no object that the items hold.
///         A call that throws does not fail the transaction that removed the object, and does not
///         stop the calls after it. The exception comes out of the call that opened that
///         transaction, after the commit.
///     </para>
/// </remarks>
/// <param name="retainedBeyondTheView">The number of keys that left to keep objects for.</param>
/// <param name="onEvicted">This receives an object whose key this code removed.</param>
/// <param name="project">Builds the object for one key.</param>
/// <param name="collection">The collection or view to project.</param>
/// <returns>The projected objects, and the means to release them.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mapWith
    (retainedBeyondTheView: int)
    (onEvicted: 'TResult -> unit)
    (project: 'TKey -> 'TResult)
    (collection: ReactiveCollection<'TKey, 'TIdentity, 'TState>)
    =
    CollectionViewUtility.MapImpl(collection, Func<_, _> project, retainedBeyondTheView, Action<_> onEvicted)

/// <summary>
///     The same as <c>map</c>, choosing how much to keep, with no message at a removal.
/// </summary>
/// <remarks>
///     The limit counts the keys that <i>left</i>. This code keeps each key that is here now, at
///     each value of the limit, thus a limit below the size of the collection cannot remove an
///     object from the screen. For objects that hold resources, such as bindables, use
///     <c>mapWith</c>, whose <c>onEvicted</c> releases them.
/// </remarks>
/// <param name="retainedBeyondTheView">The number of keys that left to keep objects for.</param>
/// <param name="project">Builds the object for one key.</param>
/// <param name="collection">The collection or view to project.</param>
/// <returns>The projected objects, and the means to release them.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mapRetaining
    (retainedBeyondTheView: int)
    (project: 'TKey -> 'TResult)
    (collection: ReactiveCollection<'TKey, 'TIdentity, 'TState>)
    =
    CollectionViewUtility.MapImpl(collection, Func<_, _> project, retainedBeyondTheView, null)

/// <summary>
///     Merges one stream from each projected object into one stream.
/// </summary>
/// <remarks>
///     <para>
///         This gives what a switch of a merge gives:
///         <c>mapped.Items |> Cell.map (Seq.map selector >> Stream.orElseAll) |> Cell.switchS</c>,
///         at a lower cost. That switch builds a new merge at each new list, with one link for each
///         object. Here, a new list links only each stream that is new and removes only each stream
///         that left. A stream that stays keeps its link.
///     </para>
///     <para>
///         A new list takes effect at the commit of its transaction, as in the switch. Thus, an
///         object that left gives its firing of that transaction, and an object that came gives
///         none. Where two streams fire in one transaction, the stream of the object earlier in the
///         list wins. Two objects that give the same stream give it one time, at the position of the
///         first.
///     </para>
///     <para>
///         <c>selector</c> runs for each object of each new list, in the transaction of that list.
///         Thus, give the stream that the object holds, and do not build a stream in it. A throw
///         fails that transaction, and the merge keeps the list from before.
///     </para>
/// </remarks>
/// <param name="selector">Gives the stream of one object.</param>
/// <param name="mapped">The projected objects, from <c>map</c> or <c>mapWith</c>.</param>
/// <returns>The first firing of each transaction, from the earliest object that fires.</returns>
let mergeStreams (selector: 'TResult -> Stream<'TEvent>) (mapped: MappedItems<'TResult>) =
    mapped.MergeStreams(Func<_, _> selector)

/// <summary>
///     Folds each item into one cell, and keeps that cell current as the collection changes.
/// </summary>
/// <remarks>
///     <para>
///         The cost of one edit is the count of the keys in that edit, and not the count of the
///         items. Each change carries the states before it and the states after it. Thus, this code
///         removes the previous value of a key and adds the new one. A fold written by hand usually
///         reads the store again, which is <c>O(n)</c> for each edit.
///     </para>
///     <para>
///         <c>add</c> and <c>subtract</c> must make a group with <c>zero</c>: <c>subtract</c> must
///         remove each value that <c>add</c> includes, and <c>zero</c> changes no value. A sum and a
///         count are groups. A maximum is not one, because no function removes a value from a
///         maximum, and this operation cannot give one. Read the first key of a view with a sort
///         for that. The group must also be commutative: this code adds and subtracts in the
///         sequence of the keys of a change.
///     </para>
///     <para>
///         The accumulated type belongs to the caller, thus a group gives more than a sum. A pair
///         of a sum and a count, with a map after it, gives an average. A map of one counter for
///         each group gives a count for each group. A select of 1 or 0 counts the items that a
///         condition accepts, with no filter stage. Where <c>add</c> and <c>subtract</c> are one
///         function, such as exclusive or, the value is a fingerprint of the states.
///     </para>
///     <para>
///         A view folds its own items. The fold of a filter stage adds an item as the filter accepts
///         it, and removes the item as the filter refuses it. Thus, the value follows the view and
///         not the store.
///     </para>
///     <para>
///         A floating-point type is a group that loses precision. Each edit adds one operation to
///         the value. Thus, a long sequence of edits can move the value away from the sum of the
///         items. Fold a decimal, or an integer of the smallest unit, where that matters.
///     </para>
/// </remarks>
/// <param name="select">
///     The part of an item that this fold adds, from its identity and its state, such as a balance.
/// </param>
/// <param name="zero">The value for no items, which must be the identity of <c>add</c>.</param>
/// <param name="add">Adds the value of one item to the accumulated value.</param>
/// <param name="subtract">Removes the value of one item from the accumulated value.</param>
/// <param name="collection">The collection or view to fold.</param>
/// <returns>A cell with the folded value of the items that the collection holds.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let fold
    (select: 'TIdentity -> 'TState -> 'TAccumulate)
    (zero: 'TAccumulate)
    (add: 'TAccumulate -> 'TAccumulate -> 'TAccumulate)
    (subtract: 'TAccumulate -> 'TAccumulate -> 'TAccumulate)
    (collection: ReactiveCollection<'TKey, 'TIdentity, 'TState>)
    =
    CollectionFoldUtility.FoldImpl(collection, Func<_, _, _> select, zero, Func<_, _, _> add, Func<_, _, _> subtract)

/// <summary>
///     Folds the identity of each item into one cell, and keeps that cell current as the collection
///     adds and removes items.
/// </summary>
/// <remarks>
///     <para>
///         This gives the same value as <c>fold</c> with a select that reads only the identity, and
///         it costs less to keep. A state edit cannot change an identity, thus this fold reads only
///         the changes that add or remove an item. The cell sends no value at a state edit, and the
///         cost of that edit here is one test. The select receives the identity and not the state,
///         thus it cannot read the state that it says it does not read.
///     </para>
///     <para>
///         A count of the items, and a count for each group of an identity, are the usual examples.
///         The rules of <c>add</c>, <c>subtract</c>, and <c>zero</c> are the rules of <c>fold</c>.
///     </para>
///     <para>
///         A slice can name a key that stays in its window as a removal and an add. A state edit
///         that moves the keys of the window does this. The cell then sends a value that is equal
///         to its previous value.
///     </para>
/// </remarks>
/// <param name="select">The part of an identity that this fold adds.</param>
/// <param name="zero">The value for no items, which must be the identity of <c>add</c>.</param>
/// <param name="add">Adds the value of one item to the accumulated value.</param>
/// <param name="subtract">Removes the value of one item from the accumulated value.</param>
/// <param name="collection">The collection or view to fold.</param>
/// <returns>A cell with the folded value of the items that the collection holds.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let foldByIdentity
    (select: 'TIdentity -> 'TAccumulate)
    (zero: 'TAccumulate)
    (add: 'TAccumulate -> 'TAccumulate -> 'TAccumulate)
    (subtract: 'TAccumulate -> 'TAccumulate -> 'TAccumulate)
    (collection: ReactiveCollection<'TKey, 'TIdentity, 'TState>)
    =
    CollectionFoldUtility.FoldByIdentityImpl(
        collection,
        Func<_, _> select,
        zero,
        Func<_, _, _> add,
        Func<_, _, _> subtract
    )
