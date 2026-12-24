using System;
using System.Collections.Generic;
using System.Threading;

namespace SodaFlow.Collections;

/// <summary>
///     One stage of a chain: its own keys and order, and each value from them.
/// </summary>
/// <remarks>
///     A stage is a collection. Its content, its change, its items, and their
///     identities answer for this stage and not for the store below it. The only
///     path to the store is
///     <see cref="ReactiveCollection{TKey,TIdentity,TState}.Root" />, which is
///     internal and is here for the caches of the cells for one item.
/// </remarks>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class ViewStage<TKey, TIdentity, TState> : ReactiveCollection<TKey, TIdentity, TState>
    where TKey : notnull
    where TIdentity : notnull
{
    private readonly Func<Cell<CollectionSnapshot<TKey, TIdentity, TState>>> snapshotCellFactory;

    // The step that makes ItemChangesStream and ItemEditsStream. See ItemStreams.
    private TwoOutputMap<CollectionViewChange<TKey, TIdentity, TState>, ItemChange<TKey, TIdentity, TState>>? itemStreams;

    private Cell<IReadOnlyDictionary<TKey, TIdentity>>? shapeCell;

    /// <summary>
    ///     The first read builds it, thus a stage that no code reads has no cost for
    ///     it. See
    ///     <see cref="ReactiveCollection{TKey,TIdentity,TState}.MakeAtFirstRead{TArg,T}" />
    ///     for the locks.
    /// </summary>
    /// <remarks>
    ///     Each one of these is one node for each stage, and the graph calculates it
    ///     again at each transaction. A measurement of the scope on the snapshot,
    ///     before this code made it lazy, showed approximately one fifth of the cost
    ///     of an edit across a chain. The same applies to the two above it. Most
    ///     consumers read the keys, the changes, and the cells for one item, and never
    ///     read the items of a view together.
    /// </remarks>
    private Cell<CollectionSnapshot<TKey, TIdentity, TState>>? snapshotCell;

    /// <summary>The stage above this one, or the collection if this is the first.</summary>
    private readonly ReactiveCollection<TKey, TIdentity, TState> source;

    // The router of the per-key cells. The transaction of the first per-key cell makes it. See KeyedRouter.
    private ViewChangeRouter<TKey, TIdentity, TState>? router;

    internal ViewStage(
        ReactiveCollection<TKey, TIdentity, TState> source,
        Cell<OrderedKeys<TKey, TIdentity, TState>> keysCell,
        Cell<OrderedKeys<TKey, TIdentity, TState>> currentKeysCell,
        Func<Cell<CollectionSnapshot<TKey, TIdentity, TState>>> snapshotCell,
        Stream<CollectionViewChange<TKey, TIdentity, TState>> keyChangesStream)
    {
        this.source = source;
        this.KeysCell = keysCell;
        this.CurrentKeysCell = currentKeysCell;
        this.KeyChangesStream = keyChangesStream;
        this.snapshotCellFactory = snapshotCell;
    }

    /// <inheritdoc />
    public override Cell<OrderedKeys<TKey, TIdentity, TState>> KeysCell { get; }

    /// <inheritdoc />
    /// <remarks>This is the cell that the stage loops its own state through.</remarks>
    internal override Cell<OrderedKeys<TKey, TIdentity, TState>> CurrentKeysCell { get; }

    /// <inheritdoc />
    public override Stream<CollectionViewChange<TKey, TIdentity, TState>> KeyChangesStream { get; }

    /// <inheritdoc />
    public override Cell<CollectionSnapshot<TKey, TIdentity, TState>> SnapshotCell =>
        Volatile.Read(ref this.snapshotCell) ??
        TransactionInternal.Apply(
            code: static (_, _, stage) =>
                MakeAtFirstRead(
                    field: ref stage.snapshotCell,
                    arg: stage,
                    create: static s => s.snapshotCellFactory()),
            state: this);

    internal override int RoutedKeyCount => this.router?.KeyCount ?? 0;

    private ViewChangeRouter<TKey, TIdentity, TState> Router(TransactionInternal transaction) =>
        this.router ??= new ViewChangeRouter<TKey, TIdentity, TState>(
            transaction: transaction,
            sourceStream: this.KeyChangesStream,
            comparer: this.source.Root.KeyEqualityComparer);

    /// <inheritdoc />
    /// <remarks>
    ///     These are the items of this stage as deltas with keys. A view change names
    ///     the keys that entered, the keys that left, and the keys that changed. Thus,
    ///     this code changes the shape of the data and does not calculate it again. A
    ///     read of it also never makes the stage sort itself, which is the contract of
    ///     the item stream of the collection.
    /// </remarks>
    public override Stream<ItemChange<TKey, TIdentity, TState>> ItemChangesStream => this.ItemStreams.AllStream;

    /// <inheritdoc />
    /// <remarks>
    ///     A change that only reorders this stage reports each key of the stage as a
    ///     reset, and changes no member and no state. This stream leaves it out.
    ///     <see cref="ItemChangesStream" /> reports it. With no listener on that
    ///     stream, the step makes no item change for it, which reads each key.
    /// </remarks>
    internal override Stream<ItemChange<TKey, TIdentity, TState>> ItemEditsStream => this.ItemStreams.ChosenStream;

    /// <summary>
    ///     One step makes the item change of each change of this stage, and sends
    ///     it into <see cref="ItemChangesStream" /> and <see cref="ItemEditsStream" />.
    ///     The first read of either stream makes the step and the two streams.
    /// </summary>
    /// <remarks>
    ///     A fold reads the edits, and other code can read the changes of the same
    ///     stage. Two maps made the item change of an edit two times, and each one
    ///     cost a queue entry at each change. The step makes it only when a stream
    ///     that takes the change has a listener. Thus, a change that only reorders
    ///     the stage, with no listener on the changes, reads no key.
    /// </remarks>
    private TwoOutputMap<CollectionViewChange<TKey, TIdentity, TState>, ItemChange<TKey, TIdentity, TState>> ItemStreams =>
        Volatile.Read(ref this.itemStreams) ??
        TransactionInternal.Apply(
            code: static (_, _, stage) =>
                MakeAtFirstRead(
                    field: ref stage.itemStreams,
                    arg: stage,
                    create: static s =>
                        TwoOutputMap<CollectionViewChange<TKey, TIdentity, TState>, ItemChange<TKey, TIdentity, TState>>.Make(
                            sourceStream: s.KeyChangesStream,
                            f: change => change.ToItemChange(s.source.Root.KeyEqualityComparer),
                            predicate: static change => !change.ReordersOnly)),
            state: this);

    /// <inheritdoc />
    /// <remarks>
    ///     Only a change of the members changes this, thus it costs less to hold than
    ///     the snapshot. A state edit changes the order of a view and does not change
    ///     its content, and this cell sends no value at that change.
    /// </remarks>
    public override Cell<IReadOnlyDictionary<TKey, TIdentity>> ShapeCell =>
        Volatile.Read(ref this.shapeCell) ??
        TransactionInternal.Apply(
            code: static (transaction, _, stage) =>
                MakeAtFirstRead(
                    field: ref stage.shapeCell,
                    arg: (Stage: stage, Trans: transaction),
                    create: static a =>
                        a.Stage.KeyChangesStream
                            .ChooseInternal(static change =>
                                change.ChangesMembership
                                    ? MaybeInternal.Some(change.After.Identities)
                                    : MaybeInternal<IReadOnlyDictionary<TKey, TIdentity>>.None)
                            .HoldLazyImpl(
                                a.Stage.SnapshotCell.SampleLazyMapped(
                                    transaction: a.Trans,
                                    f: static snapshot => snapshot.Identities))),
            state: this);

    /// <inheritdoc />
    internal override RootCollection<TKey, TIdentity, TState> Root => this.source.Root;

    /// <inheritdoc />
    /// <remarks>
    ///     This comes from the change stream of this stage, and that keeps its cost
    ///     low. The alternative is a lift of the cell of the collection against the
    ///     keys of this view. That alternative puts one cell node for each observer in
    ///     the path of the view, and the graph reads it at each change of the view,
    ///     with a change of order that names no key of the observer. A measurement
    ///     showed two times the cost of a usual edit. This stream removes itself, and
    ///     it measures the same as an observer on the collection.
    /// </remarks>
    internal override Cell<TProjected> CreateStateCell<TProjected>(
        TransactionInternal transaction,
        TKey key,
        Func<TState, TProjected> onPresent,
        Func<TProjected> onAbsent)
    {
        // This uses the keys of this stage and the store, and not the snapshot of this stage. A
        // seed from SnapshotCell reads better, and it makes the lazy scoped cell of this stage and
        // of each stage above it. This code defers that node, because it costs approximately one
        // fifth of an edit.
        ReactiveCollection<TKey, TIdentity, TState> root = this.source.Root;

        return this.Router(transaction)
            .StreamFor(transaction: transaction, key: key, project: change =>
                change.ProjectChangeFor(key: key, onPresent: onPresent, onAbsent: onAbsent))
            .HoldLazyImpl(
                this.KeysCell.SampleLazyMapped(
                    transaction: transaction,
                    f: keys =>
                        keys.Contains(key)
                        && root.SnapshotCell.SampleImpl().States.TryGetState(key: key, state: out TState? state)
                            ? onPresent(state)
                            : onAbsent()));
    }

    /// <inheritdoc />
    /// <remarks>
    ///     This comes from the change stream of this stage, as the state cell does,
    ///     and it takes the same operations. An update and a move thus send a value
    ///     from one of these.
    /// </remarks>
    internal override Cell<TProjected> CreateItemCell<TProjected>(
        TransactionInternal transaction,
        TKey key,
        Func<Item<TIdentity, TState>, TProjected> onPresent,
        Func<TProjected> onAbsent)
    {
        ReactiveCollection<TKey, TIdentity, TState> root = this.source.Root;

        return this.Router(transaction)
            .StreamFor(transaction: transaction, key: key, project: change =>
                change.ProjectItemChangeFor(key: key, onPresent: onPresent, onAbsent: onAbsent))
            .HoldLazyImpl(
                this.KeysCell.SampleLazyMapped(
                    transaction: transaction,
                    f: keys =>
                        keys.Contains(key)
                        && root.SnapshotCell.SampleImpl()
                            .TryGetItem(key: key, item: out Item<TIdentity, TState>? item)
                            ? onPresent(item)
                            : onAbsent()));
    }

    /// <inheritdoc />
    /// <remarks>
    ///     This comes from the change stream of this stage, as the state cell does. An
    ///     update and a move never come to it, thus an observer of the identity of one
    ///     item through a view gets a value only when that key enters the view or
    ///     leaves it.
    /// </remarks>
    internal override Cell<TProjected> CreateIdentityCell<TProjected>(
        TransactionInternal transaction,
        TKey key,
        Func<TIdentity, TProjected> onPresent,
        Func<TProjected> onAbsent)
    {
        ReactiveCollection<TKey, TIdentity, TState> root = this.source.Root;

        return this.Router(transaction)
            .StreamFor(transaction: transaction, key: key, project: change =>
                change.ProjectIdentityChangeFor(key: key, onPresent: onPresent, onAbsent: onAbsent))
            .HoldLazyImpl(
                this.KeysCell.SampleLazyMapped(
                    transaction: transaction,
                    f: keys =>
                        keys.Contains(key)
                        && root.SnapshotCell.SampleImpl()
                            .TryGetIdentity(key: key, identity: out TIdentity? identity)
                            ? onPresent(identity)
                            : onAbsent()));
    }
}

/// <summary>
///     The values that came to a stage in one transaction: a change from above, a
///     new criteria, or the two together.
/// </summary>
internal sealed class StageInput<TKey, TIdentity, TState, TCriteria>
    where TKey : notnull
    where TIdentity : notnull
{
    internal StageInput(
        MaybeInternal<CollectionViewChange<TKey, TIdentity, TState>> change,
        MaybeInternal<TCriteria> criteria)
    {
        this.Change = change;
        this.Criteria = criteria;
    }

    internal MaybeInternal<CollectionViewChange<TKey, TIdentity, TState>> Change { get; }

    internal MaybeInternal<TCriteria> Criteria { get; }
}

/// <summary>
///     What a stage produced in one transaction, before it becomes a change
///     event.
/// </summary>
internal sealed class StageResult<TKey, TIdentity, TState>
    where TKey : notnull
    where TIdentity : notnull
{
    internal StageResult(
        OrderedKeys<TKey, TIdentity, TState> keys,
        IReadOnlyList<ViewOperation<TKey>> operations,
        bool isReset,
        CollectionSnapshot<TKey, TIdentity, TState> before,
        CollectionSnapshot<TKey, TIdentity, TState> after,
        bool movesKeys,
        bool changesMembership,
        bool reordersOnly)
    {
        this.Keys = keys;
        this.Operations = operations;
        this.IsReset = isReset;
        this.Before = before;
        this.After = after;
        this.MovesKeys = movesKeys;
        this.ChangesMembership = changesMembership;
        this.ReordersOnly = reordersOnly;
    }

    internal OrderedKeys<TKey, TIdentity, TState> Keys { get; }

    internal IReadOnlyList<ViewOperation<TKey>> Operations { get; }

    internal bool IsReset { get; }

    internal CollectionSnapshot<TKey, TIdentity, TState> Before { get; }

    internal CollectionSnapshot<TKey, TIdentity, TState> After { get; }

    /// <summary>
    ///     Whether this result changes what the stage holds, or the order it
    ///     holds it in.
    /// </summary>
    /// <remarks>
    ///     Each operation except an update changes this: an add, a removal, a move, or
    ///     a reset. A result with only updates keeps each key at its position, but its
    ///     keys can be a new version, because a sort that moved no key builds a
    ///     version with the new sort value.
    /// </remarks>
    internal bool MovesKeys { get; }

    /// <summary>
    ///     Whether this change alters what the view holds, rather than only
    ///     where.
    /// </summary>
    /// <remarks>
    ///     A change of order is not a change of the members, thus a cell on the shape
    ///     sends no value at one.
    /// </remarks>
    internal bool ChangesMembership { get; }

    /// <summary>
    ///     True when this is a reset that changed only the order. The stage holds the
    ///     keys that it held, and no value of those keys changed.
    /// </summary>
    /// <remarks>
    ///     See
    ///     <see cref="CollectionViewChange{TKey,TIdentity,TState}.ReordersOnly" />.
    /// </remarks>
    internal bool ReordersOnly { get; }
}
