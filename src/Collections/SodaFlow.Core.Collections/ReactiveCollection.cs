using System;
using System.Collections.Generic;
using System.Threading;
using JetBrains.Annotations;

namespace SodaFlow.Collections;

// This is a class and not an interface. There is one implementation of a
// reactive collection and one implementation of a view. No code replaces them
// with a replacement or a mock. A concrete class lets the language wrappers use
// the internal members that are necessary for them, with no cast that can fail.
/// <summary>
///     An ordered collection of items with keys. The collection that you make is
///     one of these, and so is each view from it. Thus, <c>Filter</c> and
///     <c>SortBy</c> accept one and return one, as <c>Where</c> accepts an
///     <c>IEnumerable</c> and returns one.
/// </summary>
/// <remarks>
///     <para>
///         A view answers for itself. Its keys are its own, its changes are its
///         own, and its snapshot and its cells for one item hold its content and
///         nothing more. A key that its criteria removed is not in it. No member
///         here goes back to the collection of the view, as no member of an
///         <c>IEnumerable</c> goes back to its source sequence.
///     </para>
///     <para>
///         Code out of this assembly cannot subclass this class. <c>Cell</c> and
///         <c>Stream</c> have the same agreement.
///     </para>
///     <para>
///         No member here changes a value. The construction of a collection sets
///         the code that can change it, from the edit streams that it receives.
///         The stage that makes a view sets the code that can change that view.
///     </para>
///     <para>
///         The cells for one item are not on this class. Each one answers with an
///         optional value, and each language has a different optional type:
///         <c>Maybe</c> in C# and <c>option</c> in F#. Thus, each language wrapper
///         declares its own cells.
///     </para>
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
[PublicAPI]
public abstract class ReactiveCollection<TKey, TIdentity, TState>
    where TKey : notnull
    where TIdentity : notnull
{
    /// <summary>
    ///     This is a usual object and not a <c>System.Threading.Lock</c>. That type
    ///     came with .NET 9, and no target framework of this package has it. Code
    ///     takes it after the transaction lock and never before. See
    ///     <see cref="CellFor{TSource,TProjected}" />.
    /// </summary>
    private readonly object cacheGate = new();

    /// <summary>
    ///     This is the same for the identities. It is a second dictionary and not one
    ///     shared dictionary. Thus, a reader sees which part of an item a cache reads,
    ///     and a projection of a state cannot find a cache of identities.
    /// </summary>
    private readonly Dictionary<CellProjection, object> identityCaches = new();

    private readonly Dictionary<CellProjection, object> itemCaches = new();

    /// <summary>
    ///     One per-key cell cache per projection, for states. The key is the
    ///     projection and not its projected type, because two projections to one type
    ///     make two different cells for one key. See
    ///     <see cref="CellProjection{TSource,TProjected}" />.
    /// </summary>
    private readonly Dictionary<CellProjection, object> stateCaches = new();

    /// <summary>
    ///     This is internal, thus only this assembly can make one. The class remarks
    ///     give the cause.
    /// </summary>
    internal ReactiveCollection()
    {
    }

    /// <summary>This collection's keys, in order.</summary>
    /// <remarks>
    ///     This changes only at a change of the members or the order of this
    ///     collection. A state edit that moves no key comes to
    ///     <see cref="KeyChangesStream" /> as an update and does not change this cell.
    ///     Thus, an edit that moved no row does not build a list from this cell again.
    /// </remarks>
    public abstract Cell<OrderedKeys<TKey, TIdentity, TState>> KeysCell { get; }

    /// <summary>
    ///     The keys of each result of this collection, also of a result that only
    ///     updates.
    /// </summary>
    /// <remarks>
    ///     <see cref="KeysCell" /> omits a result that only updates. But a sort keeps
    ///     the sort value of each key in its keys. Thus, an update that moves no key
    ///     gives new sort values, and <see cref="KeysCell" /> keeps the old ones. A
    ///     stage below builds from these keys. Thus, an insert there finds its position
    ///     from the current sort values.
    /// </remarks>
    internal abstract Cell<OrderedKeys<TKey, TIdentity, TState>> CurrentKeysCell { get; }

    /// <summary>
    ///     The change to those keys: the keys that entered, the keys that left, the
    ///     keys that moved, and their new positions. They are operations to apply in
    ///     sequence.
    /// </summary>
    /// <remarks>
    ///     This stream has positions and no states, and
    ///     <see cref="ItemChangesStream" /> has states and no positions. A list binds
    ///     to this stream, because a list must know the new position of a row.
    /// </remarks>
    public abstract Stream<CollectionViewChange<TKey, TIdentity, TState>> KeyChangesStream { get; }

    /// <summary>What this collection holds, at one logical version.</summary>
    public abstract Cell<CollectionSnapshot<TKey, TIdentity, TState>> SnapshotCell { get; }

    // A read of this stream never makes this collection sort itself.
    /// <summary>
    ///     The change to the items of this collection: the keys that an edit added,
    ///     removed, or changed, with the new state of each one.
    /// </summary>
    /// <remarks>
    ///     This stream has states and no positions, and it uses keys and not an order.
    ///     Fold it when the answer comes from the values and not from the order, such
    ///     as a total, an average, or a count of the items that agree with a
    ///     predicate.
    /// </remarks>
    public abstract Stream<ItemChange<TKey, TIdentity, TState>> ItemChangesStream { get; }

    /// <summary>
    ///     The changes of <see cref="ItemChangesStream" /> that can change a member or
    ///     a state. A fold reads this stream.
    /// </summary>
    /// <remarks>
    ///     This form is <see cref="ItemChangesStream" />. A view leaves out a change
    ///     that only reorders it, such as a sort that gets a new order. Such a
    ///     change has no edit in its transaction, thus each member and each state
    ///     stays the same.
    /// </remarks>
    internal virtual Stream<ItemChange<TKey, TIdentity, TState>> ItemEditsStream => this.ItemChangesStream;

    /// <summary>
    ///     The immutable part of each item in this collection. It changes only at a
    ///     change of the members.
    /// </summary>
    public abstract Cell<IReadOnlyDictionary<TKey, TIdentity>> ShapeCell { get; }

    /// <summary>
    ///     The collection that holds the store. A collection from its own construction
    ///     is its own store holder. For a view, it is the collection at the start of
    ///     the chain.
    /// </summary>
    /// <remarks>
    ///     This is internal because a view has no use for it. It is here to give
    ///     access to the caches of the cells for one item.
    /// </remarks>
    internal abstract RootCollection<TKey, TIdentity, TState> Root { get; }

    /// <summary>The number of keys that have a per-key stream in the router of this collection. Tests read it.</summary>
    internal abstract int RoutedKeyCount { get; }

    /// <summary>
    ///     Defines a collection from its initial contents and each stream that edits
    ///     it. There is no imperative entry point. This construction sets the code
    ///     that can change the collection.
    /// </summary>
    /// <param name="keySelector">Makes the key of an item from its immutable part.</param>
    /// <param name="initialItems">The collection's initial contents.</param>
    /// <param name="editStreams">Each stream that edits the collection.</param>
    /// <returns>The collection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="keySelector" />, <paramref name="initialItems" />, or
    ///     <paramref name="editStreams" /> is null.
    /// </exception>
    /// <remarks>
    ///     Use the lifting factories of
    ///     <see cref="CollectionEdit{TKey,TIdentity,TState}" /> to change a domain
    ///     stream into edits. Where an edit uses a value from the collection, close
    ///     the cycle with a stream loop at the call, and do not use a sink.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> Create(
        Func<TIdentity, TKey> keySelector,
        IEnumerable<Item<TIdentity, TState>> initialItems,
        params Stream<CollectionEdit<TKey, TIdentity, TState>>[] editStreams)
    {
        ThrowHelper.ThrowIfNull(argument: keySelector, paramName: nameof(keySelector));
        ThrowHelper.ThrowIfNull(argument: initialItems, paramName: nameof(initialItems));
        ThrowHelper.ThrowIfNull(argument: editStreams, paramName: nameof(editStreams));

        return Create(
            keySelector: keySelector,
            keyEqualityComparer: EqualityComparer<TKey>.Default,
            initialItems: initialItems,
            editStreams: editStreams);
    }

    /// <summary>
    ///     Defines a collection from its initial contents and each stream that edits
    ///     it. There is no imperative entry point. This construction sets the code
    ///     that can change the collection.
    /// </summary>
    /// <param name="keySelector">Makes the key of an item from its immutable part.</param>
    /// <param name="keyEqualityComparer">The equality comparer for keys.</param>
    /// <param name="initialItems">The collection's initial contents.</param>
    /// <param name="editStreams">Each stream that edits the collection.</param>
    /// <returns>The collection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="keySelector" />, <paramref name="keyEqualityComparer" />,
    ///     <paramref name="initialItems" />, or <paramref name="editStreams" /> is null.
    /// </exception>
    /// <remarks>
    ///     Use the lifting factories of
    ///     <see cref="CollectionEdit{TKey,TIdentity,TState}" /> to change a domain
    ///     stream into edits. Where an edit uses a value from the collection, close
    ///     the cycle with a stream loop at the call, and do not use a sink.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> Create(
        Func<TIdentity, TKey> keySelector,
        IEqualityComparer<TKey> keyEqualityComparer,
        IEnumerable<Item<TIdentity, TState>> initialItems,
        params Stream<CollectionEdit<TKey, TIdentity, TState>>[] editStreams)
    {
        ThrowHelper.ThrowIfNull(argument: keySelector, paramName: nameof(keySelector));
        ThrowHelper.ThrowIfNull(argument: keyEqualityComparer, paramName: nameof(keyEqualityComparer));
        ThrowHelper.ThrowIfNull(argument: initialItems, paramName: nameof(initialItems));
        ThrowHelper.ThrowIfNull(argument: editStreams, paramName: nameof(editStreams));

        return Create(
            keySelector: keySelector,
            keyEqualityComparer: keyEqualityComparer,
            initialItems: CellInternal.ConstantImpl(initialItems),
            editStreams: editStreams);
    }

    /// <summary>
    ///     Defines a collection from its initial contents and each stream that edits
    ///     it. There is no imperative entry point. This construction sets the code
    ///     that can change the collection.
    /// </summary>
    /// <param name="keySelector">Makes the key of an item from its immutable part.</param>
    /// <param name="initialItems">
    ///     The cell of initial contents. The collection starts from its committed value.
    /// </param>
    /// <param name="editStreams">Each stream that edits the collection.</param>
    /// <returns>The collection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="keySelector" />, <paramref name="initialItems" />, or
    ///     <paramref name="editStreams" /> is null.
    /// </exception>
    /// <remarks>
    ///     Use the lifting factories of
    ///     <see cref="CollectionEdit{TKey,TIdentity,TState}" /> to change a domain
    ///     stream into edits. Where an edit uses a value from the collection, close
    ///     the cycle with a stream loop at the call, and do not use a sink.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> Create(
        Func<TIdentity, TKey> keySelector,
        Cell<IEnumerable<Item<TIdentity, TState>>> initialItems,
        params Stream<CollectionEdit<TKey, TIdentity, TState>>[] editStreams)
    {
        ThrowHelper.ThrowIfNull(argument: keySelector, paramName: nameof(keySelector));
        ThrowHelper.ThrowIfNull(argument: initialItems, paramName: nameof(initialItems));
        ThrowHelper.ThrowIfNull(argument: editStreams, paramName: nameof(editStreams));

        return Create(
            keySelector: keySelector,
            keyEqualityComparer: EqualityComparer<TKey>.Default,
            initialItems: initialItems,
            editStreams: editStreams);
    }

    /// <summary>
    ///     Defines a collection from its initial contents and each stream that edits
    ///     it. There is no imperative entry point. This construction sets the code
    ///     that can change the collection.
    /// </summary>
    /// <param name="keySelector">Makes the key of an item from its immutable part.</param>
    /// <param name="keyEqualityComparer">The equality comparer for keys.</param>
    /// <param name="initialItems">
    ///     The cell of initial contents. The collection starts from its committed value.
    /// </param>
    /// <param name="editStreams">Each stream that edits the collection.</param>
    /// <returns>The collection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="keySelector" />, <paramref name="keyEqualityComparer" />,
    ///     <paramref name="initialItems" />, or <paramref name="editStreams" /> is null.
    /// </exception>
    /// <remarks>
    ///     Use the lifting factories of
    ///     <see cref="CollectionEdit{TKey,TIdentity,TState}" /> to change a domain
    ///     stream into edits. Where an edit uses a value from the collection, close
    ///     the cycle with a stream loop at the call, and do not use a sink.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> Create(
        Func<TIdentity, TKey> keySelector,
        IEqualityComparer<TKey> keyEqualityComparer,
        Cell<IEnumerable<Item<TIdentity, TState>>> initialItems,
        params Stream<CollectionEdit<TKey, TIdentity, TState>>[] editStreams)
    {
        ThrowHelper.ThrowIfNull(argument: keySelector, paramName: nameof(keySelector));
        ThrowHelper.ThrowIfNull(argument: keyEqualityComparer, paramName: nameof(keyEqualityComparer));
        ThrowHelper.ThrowIfNull(argument: initialItems, paramName: nameof(initialItems));
        ThrowHelper.ThrowIfNull(argument: editStreams, paramName: nameof(editStreams));

        return RootCollection<TKey, TIdentity, TState>.CreateImpl(
            keySelector: keySelector,
            keyEqualityComparer: keyEqualityComparer,
            initialItemsCell: initialItems,
            editStreams: editStreams);
    }

    /// <summary>A cell with the number of items, which fires only when that number changes.</summary>
    /// <remarks>
    ///     The root reads the count of its snapshot. Thus, it does not build its
    ///     ordered keys only for a count. A view reads its own keys, which it holds.
    /// </remarks>
    internal Cell<int> CountCellImpl() =>
        (ReferenceEquals(objA: this, objB: this.Root)
                ? this.SnapshotCell.MapImpl(static snapshot => snapshot.Count)
                : this.KeysCell.MapImpl(static keys => keys.Count))
            .CalmImpl(static (before, after) => before == after);

    /// <summary>
    ///     A cell that follows the mutable part of one item, as this collection reads
    ///     it, in the shape from the language wrapper.
    /// </summary>
    /// <remarks>
    ///     A weak cache holds one for each key and for each projected type. Thus, the
    ///     observers of one key through one collection share a node. The same key
    ///     through two views is two cells, because the two views give two answers.
    /// </remarks>
    /// <typeparam name="TProjected">The type that the wrapper gives to the cell.</typeparam>
    /// <param name="key">The key to monitor.</param>
    /// <param name="projection">
    ///     Makes the value of the cell from the state, and from the absence of the
    ///     key. The caller holds one instance for each projected type.
    /// </param>
    /// <returns>The cell.</returns>
    internal Cell<TProjected> StateCellImpl<TProjected>(TKey key, CellProjection<TState, TProjected> projection) =>
        this.CellFor(
            key: key,
            projection: projection,
            caches: this.stateCaches,
            create: static (transaction, collection, cellKey, cellProjection) =>
                collection.CreateStateCell(
                    transaction: transaction,
                    key: cellKey,
                    onPresent: cellProjection.OnPresent,
                    onAbsent: cellProjection.OnAbsent));

    /// <summary>The same for the immutable part of an item.</summary>
    /// <remarks>
    ///     This changes only when the key enters this collection or leaves it. Thus, a
    ///     state edit never sends a value from one, and a hold on one for the life of
    ///     a row costs nothing.
    /// </remarks>
    /// <typeparam name="TProjected">The type that the wrapper gives to the cell.</typeparam>
    /// <param name="key">The key to monitor.</param>
    /// <param name="projection">
    ///     Makes the value of the cell from the identity, and from the absence of
    ///     the key. The caller holds one instance for each projected type.
    /// </param>
    /// <returns>The cell.</returns>
    internal Cell<TProjected> IdentityCellImpl<TProjected>(
        TKey key,
        CellProjection<TIdentity, TProjected> projection) =>
        this.CellFor(
            key: key,
            projection: projection,
            caches: this.identityCaches,
            create: static (transaction, collection, cellKey, cellProjection) =>
                collection.CreateIdentityCell(
                    transaction: transaction,
                    key: cellKey,
                    onPresent: cellProjection.OnPresent,
                    onAbsent: cellProjection.OnAbsent));

    /// <summary>
    ///     The same for the two parts of an item together.
    /// </summary>
    /// <remarks>
    ///     This sends a value at each change that the state cell sends one for,
    ///     because an item holds the state. Use it for a value that reads the two
    ///     parts. Where one binding reads the identity and a different binding reads
    ///     the state, the two cells cost less: the identity cell sleeps through an
    ///     edit to the state.
    /// </remarks>
    /// <typeparam name="TProjected">The type that the wrapper gives to the cell.</typeparam>
    /// <param name="key">The key to monitor.</param>
    /// <param name="projection">
    ///     Makes the value of the cell from the item, and from the absence of the
    ///     key. The caller holds one instance for each projected type.
    /// </param>
    /// <returns>The cell.</returns>
    internal Cell<TProjected> ItemCellImpl<TProjected>(
        TKey key,
        CellProjection<Item<TIdentity, TState>, TProjected> projection) =>
        this.CellFor(
            key: key,
            projection: projection,
            caches: this.itemCaches,
            create: static (transaction, collection, cellKey, cellProjection) =>
                collection.CreateItemCell(
                    transaction: transaction,
                    key: cellKey,
                    onPresent: cellProjection.OnPresent,
                    onAbsent: cellProjection.OnAbsent));

    /// <summary>Builds the cell <see cref="ItemCellImpl{TProjected}" /> will cache.</summary>
    internal abstract Cell<TProjected> CreateItemCell<TProjected>(
        TransactionInternal transaction,
        TKey key,
        Func<Item<TIdentity, TState>, TProjected> onPresent,
        Func<TProjected> onAbsent);

    /// <summary>Builds the cell <see cref="StateCellImpl{TProjected}" /> will cache.</summary>
    internal abstract Cell<TProjected> CreateStateCell<TProjected>(
        TransactionInternal transaction,
        TKey key,
        Func<TState, TProjected> onPresent,
        Func<TProjected> onAbsent);

    /// <summary>
    ///     Builds the cell <see cref="IdentityCellImpl{TProjected}" /> will
    ///     cache.
    /// </summary>
    internal abstract Cell<TProjected> CreateIdentityCell<TProjected>(
        TransactionInternal transaction,
        TKey key,
        Func<TIdentity, TProjected> onPresent,
        Func<TProjected> onAbsent);

    /// <summary>
    ///     Makes the value of a member that its first read builds, and writes it to
    ///     the field of that member.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Call this only in a transaction, after a read of the field with
    ///         <c>Volatile.Read</c> found nothing. A hit then takes no lock, and a
    ///         miss takes only the transaction lock. This reads the
    ///         field again, because a different thread can make the value between
    ///         the first read and the lock. Thus, one member gets one value.
    ///     </para>
    ///     <para>
    ///         Before, each such member was a <see cref="Lazy{T}" /> with a lock of its
    ///         own, and its factory took the transaction lock. A first read with no
    ///         transaction took the lock of the member and then waited for the
    ///         transaction lock. A first read in a transaction on a different thread
    ///         held that lock and waited for the lock of the member. The two threads
    ///         then stopped. <see cref="CellFor{TSource,TProjected}" /> had the same
    ///         defect with the gate of the caches.
    ///     </para>
    /// </remarks>
    /// <param name="field">The field of the member.</param>
    /// <param name="arg">The value that <paramref name="create" /> gets.</param>
    /// <param name="create">Builds the value. It runs one time for one member.</param>
    private protected static T MakeAtFirstRead<TArg, T>(ref T? field, TArg arg, Func<TArg, T> create)
        where T : class
    {
        T? made = field;

        if (made is not null)
        {
            return made;
        }

        made = create(arg);
        Volatile.Write(location: ref field, value: made);

        return made;
    }

    /// <summary>
    ///     The cell for one key from one cache, made at the first request for it.
    /// </summary>
    /// <remarks>
    ///     A request can take two locks: the gate of the caches, and the transaction
    ///     lock, which the creation of a cell takes. A hit takes only the gate. A miss
    ///     takes the transaction lock first and the gate inside it, which is the order
    ///     that a request from a transaction already uses. Thus, no two threads take
    ///     the two locks in opposite orders. Before, a miss took the gate first and
    ///     then waited for the transaction lock. A request from a transaction on a
    ///     different thread held that lock and waited for the gate, and the two
    ///     threads stopped. The second lookup finds a cell that a different thread
    ///     made between the two locks. Thus, one key still gets one cell.
    /// </remarks>
    private Cell<TProjected> CellFor<TSource, TProjected>(
        TKey key,
        CellProjection<TSource, TProjected> projection,
        Dictionary<CellProjection, object> caches,
        CellFactory<TSource, TProjected> create)
    {
        lock (this.cacheGate)
        {
            Cell<TProjected>? cachedCell = this.CacheFor(projection: projection, caches: caches).Get(key);

            if (cachedCell is not null)
            {
                return cachedCell;
            }
        }

        // A lambda that captured the parameters made its closure at the entry to this method. Thus,
        // a hit above also paid for it.
        return TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.CreateCached(
                    transaction: transaction,
                    key: state.Key,
                    projection: state.Projection,
                    caches: state.Caches,
                    create: state.Create),
            state: (Self: this, Key: key, Projection: projection, Caches: caches, Create: create));
    }

    private Cell<TProjected> CreateCached<TSource, TProjected>(
        TransactionInternal transaction,
        TKey key,
        CellProjection<TSource, TProjected> projection,
        Dictionary<CellProjection, object> caches,
        CellFactory<TSource, TProjected> create)
    {
        lock (this.cacheGate)
        {
            ProjectedCellCache<TKey, TProjected> cache = this.CacheFor(projection: projection, caches: caches);
            Cell<TProjected>? cachedCell = cache.Get(key);

            if (cachedCell is not null)
            {
                return cachedCell;
            }

            Cell<TProjected> createdCell =
                create(transaction: transaction, collection: this, key: key, projection: projection);

            cache.Set(key: key, cell: createdCell);

            return createdCell;
        }
    }

    /// <summary>
    ///     Builds the cell that <see cref="CellFor{TSource,TProjected}" /> caches.
    ///     The delegate is static, thus a hit allocates nothing for it.
    /// </summary>
    private delegate Cell<TProjected> CellFactory<TSource, TProjected>(
        TransactionInternal transaction,
        ReactiveCollection<TKey, TIdentity, TState> collection,
        TKey key,
        CellProjection<TSource, TProjected> projection);

    /// <summary>
    ///     The cache for one projection, created the first time that projection is
    ///     given.
    /// </summary>
    /// <remarks>
    ///     This method holds the one cast, and the cast is correct because the key of
    ///     the dictionary is the projection, whose type gives <c>TProjected</c>. Only
    ///     a call with that projection can put an entry at it. A dictionary from a
    ///     projection to a value with the type of the projection as its parameter is
    ///     higher-kinded, and C# cannot give that. Thus, this code makes the statement
    ///     here one time and not at each lookup.
    /// </remarks>
    private ProjectedCellCache<TKey, TProjected> CacheFor<TSource, TProjected>(
        CellProjection<TSource, TProjected> projection,
        Dictionary<CellProjection, object> caches)
    {
        if (caches.TryGetValue(key: projection, value: out object? existing))
        {
            return (ProjectedCellCache<TKey, TProjected>)existing;
        }

        ProjectedCellCache<TKey, TProjected> created = new(this.Root.KeyEqualityComparer);
        caches[projection] = created;

        return created;
    }
}

// This is a second class beside ReactiveCollection<TKey, TIdentity, TState>
// and not more overloads on that class, because a static method cannot add a
// constraint to the type parameters of its own class. The shape is the shape
// of Cell beside Cell<T>.
/// <summary>
///     Makes collections whose identities hold their own key. Thus, a caller can
///     omit the selector of each other overload.
/// </summary>
/// <remarks>
///     <para>
///         The one difference from the overloads on
///         <see cref="ReactiveCollection{TKey,TIdentity,TState}" /> is the
///         constraint <c>TIdentity : IIdentity&lt;TKey&gt;</c>.
///     </para>
///     <para>
///         The compiler infers <c>TKey</c> from the edit streams. Type inference
///         does not read a constraint, thus it cannot infer <c>TKey</c> from
///         <see cref="IIdentity{TKey}" /> alone.
///         A construction with no edit stream must name the three type arguments,
///         or must use the overloads with a selector.
///     </para>
/// </remarks>
[PublicAPI]
public static class ReactiveCollection
{
    /// <summary>
    ///     Defines a collection from its initial contents, a stream of the items that
    ///     come, a stream of the keys that go, and a stream of the updates. The
    ///     compiler infers the three types from the arguments.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="keySelector">Makes the key of an item from its immutable part.</param>
    /// <param name="initialItems">The collection's initial contents.</param>
    /// <param name="addsStream">Each item that the collection adds.</param>
    /// <param name="removesStream">Each key that the collection removes.</param>
    /// <param name="updatesStream">Each update, as a key and the function that gives its new state.</param>
    /// <returns>The collection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="keySelector" />, <paramref name="initialItems" />,
    ///     <paramref name="addsStream" />, <paramref name="removesStream" />, or
    ///     <paramref name="updatesStream" /> is null.
    /// </exception>
    /// <remarks>
    ///     This is the same as a call with the three streams that
    ///     <see cref="CollectionEdit{TKey,TIdentity,TState}.FromAdds" />,
    ///     <see cref="CollectionEdit{TKey,TIdentity,TState}.FromRemoves" />, and
    ///     <see
    ///         cref="CollectionEdit{TKey,TIdentity,TState}.FromUpdates(Stream{ValueTuple{TKey,Func{TState,TState}}})" />
    ///     give. Give <c>Stream.Never</c> for a kind of edit that the collection
    ///     does not get.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> Create<TKey, TIdentity, TState>(
        Func<TIdentity, TKey> keySelector,
        IEnumerable<Item<TIdentity, TState>> initialItems,
        Stream<Item<TIdentity, TState>> addsStream,
        Stream<TKey> removesStream,
        Stream<(TKey Key, Func<TState, TState> Transform)> updatesStream)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: keySelector, paramName: nameof(keySelector));
        ThrowHelper.ThrowIfNull(argument: initialItems, paramName: nameof(initialItems));
        ThrowHelper.ThrowIfNull(argument: addsStream, paramName: nameof(addsStream));
        ThrowHelper.ThrowIfNull(argument: removesStream, paramName: nameof(removesStream));
        ThrowHelper.ThrowIfNull(argument: updatesStream, paramName: nameof(updatesStream));

        return ReactiveCollection<TKey, TIdentity, TState>.Create(
            keySelector: keySelector,
            initialItems: initialItems,
            CollectionEdit<TKey, TIdentity, TState>.FromAdds(addsStream),
            CollectionEdit<TKey, TIdentity, TState>.FromRemoves(removesStream),
            CollectionEdit<TKey, TIdentity, TState>.FromUpdates(updatesStream));
    }

    /// <summary>
    ///     Defines a collection from its initial contents and each stream that edits
    ///     it, and this code takes the key of each item from the identity.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="initialItems">The collection's initial contents.</param>
    /// <param name="editStreams">Each stream that edits the collection.</param>
    /// <returns>The collection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="initialItems" /> or <paramref name="editStreams" /> is null.
    /// </exception>
    public static ReactiveCollection<TKey, TIdentity, TState> Create<TKey, TIdentity, TState>(
        IEnumerable<Item<TIdentity, TState>> initialItems,
        params Stream<CollectionEdit<TKey, TIdentity, TState>>[] editStreams)
        where TKey : notnull
        where TIdentity : IIdentity<TKey>
    {
        ThrowHelper.ThrowIfNull(argument: initialItems, paramName: nameof(initialItems));
        ThrowHelper.ThrowIfNull(argument: editStreams, paramName: nameof(editStreams));

        return ReactiveCollection<TKey, TIdentity, TState>.Create(
            keySelector: static identity => identity.Key,
            initialItems: initialItems,
            editStreams: editStreams);
    }

    /// <summary>
    ///     Defines a collection from its initial contents and each stream that edits
    ///     it, with an equality comparer for the keys. This code takes the key of
    ///     each item from the identity.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="keyEqualityComparer">The equality comparer for keys.</param>
    /// <param name="initialItems">The collection's initial contents.</param>
    /// <param name="editStreams">Each stream that edits the collection.</param>
    /// <returns>The collection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="keyEqualityComparer" />, <paramref name="initialItems" />, or
    ///     <paramref name="editStreams" /> is null.
    /// </exception>
    public static ReactiveCollection<TKey, TIdentity, TState> Create<TKey, TIdentity, TState>(
        IEqualityComparer<TKey> keyEqualityComparer,
        IEnumerable<Item<TIdentity, TState>> initialItems,
        params Stream<CollectionEdit<TKey, TIdentity, TState>>[] editStreams)
        where TKey : notnull
        where TIdentity : IIdentity<TKey>
    {
        ThrowHelper.ThrowIfNull(argument: keyEqualityComparer, paramName: nameof(keyEqualityComparer));
        ThrowHelper.ThrowIfNull(argument: initialItems, paramName: nameof(initialItems));
        ThrowHelper.ThrowIfNull(argument: editStreams, paramName: nameof(editStreams));

        return ReactiveCollection<TKey, TIdentity, TState>.Create(
            keySelector: static identity => identity.Key,
            keyEqualityComparer: keyEqualityComparer,
            initialItems: initialItems,
            editStreams: editStreams);
    }

    /// <summary>
    ///     Defines a collection from a cell of initial contents and each stream that
    ///     edits it. This code takes the key of each item from the identity.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="initialItems">
    ///     The cell of initial contents. The collection starts from its committed value.
    /// </param>
    /// <param name="editStreams">Each stream that edits the collection.</param>
    /// <returns>The collection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="initialItems" /> or <paramref name="editStreams" /> is null.
    /// </exception>
    public static ReactiveCollection<TKey, TIdentity, TState> Create<TKey, TIdentity, TState>(
        Cell<IEnumerable<Item<TIdentity, TState>>> initialItems,
        params Stream<CollectionEdit<TKey, TIdentity, TState>>[] editStreams)
        where TKey : notnull
        where TIdentity : IIdentity<TKey>
    {
        ThrowHelper.ThrowIfNull(argument: initialItems, paramName: nameof(initialItems));
        ThrowHelper.ThrowIfNull(argument: editStreams, paramName: nameof(editStreams));

        return ReactiveCollection<TKey, TIdentity, TState>.Create(
            keySelector: static identity => identity.Key,
            initialItems: initialItems,
            editStreams: editStreams);
    }

    /// <summary>
    ///     Defines a collection from a cell of initial contents and each stream that
    ///     edits it, with an equality comparer for the keys. This code takes the key
    ///     of each item from the identity.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="keyEqualityComparer">The equality comparer for keys.</param>
    /// <param name="initialItems">
    ///     The cell of initial contents. The collection starts from its committed value.
    /// </param>
    /// <param name="editStreams">Each stream that edits the collection.</param>
    /// <returns>The collection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="keyEqualityComparer" />, <paramref name="initialItems" />, or
    ///     <paramref name="editStreams" /> is null.
    /// </exception>
    public static ReactiveCollection<TKey, TIdentity, TState> Create<TKey, TIdentity, TState>(
        IEqualityComparer<TKey> keyEqualityComparer,
        Cell<IEnumerable<Item<TIdentity, TState>>> initialItems,
        params Stream<CollectionEdit<TKey, TIdentity, TState>>[] editStreams)
        where TKey : notnull
        where TIdentity : IIdentity<TKey>
    {
        ThrowHelper.ThrowIfNull(argument: keyEqualityComparer, paramName: nameof(keyEqualityComparer));
        ThrowHelper.ThrowIfNull(argument: initialItems, paramName: nameof(initialItems));
        ThrowHelper.ThrowIfNull(argument: editStreams, paramName: nameof(editStreams));

        return ReactiveCollection<TKey, TIdentity, TState>.Create(
            keySelector: static identity => identity.Key,
            keyEqualityComparer: keyEqualityComparer,
            initialItems: initialItems,
            editStreams: editStreams);
    }
}
