using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace SodaFlow.Collections;

/// <summary>
///     The full view chain. The C# wrapper and the F# wrapper use it through their
///     own surfaces.
/// </summary>
/// <remarks>
///     Each stage keeps its own <see cref="OrderedKeys{TKey,TIdentity,TState}" />
///     and applies the operations from above. Filter tests a key at an add and at
///     a removal. At an update, and at a move above it, the key can enter the
///     view, go out of the view, or move in it. Sort adds a key or removes a key
///     at an add and at a removal. At an update, and at a move above it, Sort puts
///     the key in its new position at a cost of <c>O(log n)</c>. At an add, a
///     removal, or a move, Take reports the keys that enter its window, leave it,
///     or move in it, and it sends an update for a key in the window. This code
///     sorts a move from above again and does not ignore it. A sort that moves a
///     key reports only the move, and that report is the only value with the new
///     sort value of the key. Thus, a stage below must sort against it, as it
///     sorts against an update.
/// </remarks>
internal static class CollectionViewUtility
{
    /// <summary>
    ///     The quantity of work that a stage does on one change before it builds
    ///     again.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         This counts work and not messages. The work is an add, a removal, or a
    ///         sort in an order that reads the state, and each one writes paths
    ///         through the trees of the stage again. An update that the stage sends
    ///         on, and that does not change a tree, does not count. Such an update is
    ///         for a key that the stage does not hold, which it omits after one
    ///         lookup, or it is in an order that a state edit cannot move, and the
    ///         stage then reports the key at its current position.
    ///     </para>
    ///     <para>
    ///         That difference is most important at the root, because a reset there
    ///         makes each stage in the chain build again. A count of each key in an
    ///         edit gives an incorrect result. A large update to items that a filter
    ///         below does not show, such as a drain of each frozen account, built the
    ///         full chain again for rows that no user sees. A list of those keys costs
    ///         the filter one omission for each key. Each stage sets a limit on its
    ///         own work, thus an update that a stage must sort again counts at that
    ///         stage.
    ///     </para>
    /// </remarks>
    private static int GetMaxNumberOfOperations(int totalItems) => Math.Max(val1: 1000, val2: totalItems / 10);

    /// <summary>
    ///     Builds the root order of a collection, which is each key in the sequence of
    ///     its arrival. <see cref="ReactiveCollection{TKey,TIdentity,TState}" /> calls
    ///     this at the first read of the keys in order, and not before.
    /// </summary>
    internal static ReactiveCollection<TKey, TIdentity, TState> CreateRootImpl<TKey, TIdentity, TState>(
        ReactiveCollection<TKey, TIdentity, TState> collection)
        where TKey : notnull
        where TIdentity : notnull
    {
        KeyOrder<TKey, TIdentity, TState> order =
            KeyOrder<TKey, TIdentity, TState>.ByArrival().With(collection.Root.KeyEqualityComparer);

        return TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                CreateRoot(transaction: transaction, collection: state.Collection, order: state.Order),
            state: (Collection: collection, Order: order));
    }

    private static ReactiveCollection<TKey, TIdentity, TState> CreateRoot<TKey, TIdentity, TState>(
        TransactionInternal transaction,
        ReactiveCollection<TKey, TIdentity, TState> collection,
        KeyOrder<TKey, TIdentity, TState> order)
        where TKey : notnull
        where TIdentity : notnull
    {
        (Cell<OrderedKeys<TKey, TIdentity, TState>> keysCell,
            Stream<CollectionViewChange<TKey, TIdentity, TState>> resultsStream) =
            LoopedCell<OrderedKeys<TKey, TIdentity, TState>>.WithCapturesImpl(
                transaction: transaction,
                state: (Collection: collection, Order: order),
                f: static (stateLoopCell, state) =>
                {
                    (ReactiveCollection<TKey, TIdentity, TState> collection, KeyOrder<TKey, TIdentity, TState> order) =
                        state;

                    Stream<CollectionViewChange<TKey, TIdentity, TState>> resultsStream =
                        collection.ItemChangesStream
                            .SnapshotImpl(
                                behavior: stateLoopCell,
                                f: (change, state) =>
                                    ProcessRoot(change: change, state: state)
                                        .Match(
                                            onSome: static result => result,
                                            onNone: () =>
                                            {
                                                OrderedKeys<TKey, TIdentity, TState> rebuilt =
                                                    RebuildRoot(order: order, snapshot: change.After);

                                                return new CollectionViewChange<TKey, TIdentity, TState>(
                                                    keys: rebuilt,
                                                    operations: [],
                                                    isReset: true,
                                                    before: change.Before,
                                                    after: change.After,
                                                    movesKeys: true,
                                                    changesMembership: true,
                                                    reordersOnly: false,
                                                    edit: change);
                                            }));

                    Cell<OrderedKeys<TKey, TIdentity, TState>> keysCell =
                        resultsStream
                            .MapImpl(static result => result.Keys)
                            .HoldLazyImpl(
                                collection.SnapshotCell.SampleLazyImpl()
                                    .MapImpl(snapshot => RebuildRoot(order: order, snapshot: snapshot)));

                    return (Cell: keysCell, Captures: resultsStream);
                });

        return new ViewStage<TKey, TIdentity, TState>(
            source: collection,
            keysCell: PublishedKeys(resultsStream: resultsStream, stateKeysBehavior: keysCell),
            currentKeysCell: keysCell,
            // The order of the root holds each key, thus a scope on it puts the store in a
            // filter that accepts each key.
            snapshotCell: () => collection.SnapshotCell,
            keyChangesStream: ToChangesStream(resultsStream));
    }

    /// <summary>Reorders by key, over any stage.</summary>
    internal static ReactiveCollection<TKey, TIdentity, TState> SortByKeyImpl<TKey, TIdentity, TState>(
        ReactiveCollection<TKey, TIdentity, TState> upstream,
        IComparer<TKey> keyComparer,
        bool isDescending)
        where TKey : notnull
        where TIdentity : notnull =>
        SortByImpl(
            upstream: upstream,
            orderCell: CellInternal.ConstantImpl(
                KeyOrder<TKey, TIdentity, TState>.ByKey(keyComparer: keyComparer, isDescending: isDescending)));

    /// <summary>
    ///     Reorders by arrival, which is the order of the collection. It is available
    ///     above each stage.
    /// </summary>
    internal static ReactiveCollection<TKey, TIdentity, TState> SortByArrivalImpl<TKey, TIdentity, TState>(
        ReactiveCollection<TKey, TIdentity, TState> upstream)
        where TKey : notnull
        where TIdentity : notnull =>
        SortByImpl(
            upstream: upstream,
            orderCell: CellInternal.ConstantImpl(KeyOrder<TKey, TIdentity, TState>.ByArrival()));

    /// <summary>
    ///     Narrows the view and keeps the upstream order. The stage puts its members
    ///     into a set that comes from the order of the upstream. Thus, the stage does
    ///     not know the sort value of that order, and it does not monitor a position
    ///     in the upstream list.
    /// </summary>
    internal static ReactiveCollection<TKey, TIdentity, TState> FilterImpl<TKey, TIdentity, TState>(
        ReactiveCollection<TKey, TIdentity, TState> upstream,
        Cell<Func<TIdentity, TState, bool>> predicateCell)
        where TKey : notnull
        where TIdentity : notnull =>
        BuildStage(
            upstream: upstream,
            criteriaCell: predicateCell,
            rebuild: RebuildFilter,
            processNewCriteria: ProcessFilterNewCriteria,
            process: ProcessFilter,
            reorder: ReorderFilter,
            rebase: null);

    /// <summary>
    ///     Reorders the view. <typeparamref name="TSortKey" /> stays a generic
    ///     parameter to the comparer, thus this code keeps and compares each sort
    ///     value as its own type and never boxes it.
    /// </summary>
    internal static ReactiveCollection<TKey, TIdentity, TState> SortByImpl<TKey, TIdentity, TState, TSortKey>(
        ReactiveCollection<TKey, TIdentity, TState> upstream,
        Func<TIdentity, TState, TSortKey> selector,
        IComparer<TSortKey> sortComparer,
        IComparer<TKey> keyComparer,
        bool isDescending)
        where TKey : notnull
        where TIdentity : notnull =>
        SortByImpl(
            upstream: upstream,
            orderCell: CellInternal.ConstantImpl(
                KeyOrder<TKey, TIdentity, TState>.By(
                    selector: selector,
                    sortComparer: sortComparer,
                    keyComparer: keyComparer,
                    isDescending: isDescending)));

    /// <summary>
    ///     Narrows the view with a predicate on the immutable part of each item only.
    ///     A state edit cannot change that part.
    /// </summary>
    /// <remarks>
    ///     This gives the same members as
    ///     <see cref="FilterImpl{TKey,TIdentity,TState}" /> for the same answers, and
    ///     it costs less to keep. A state edit cannot move a key into this filter or
    ///     out of it, thus the stage never tests the predicate on such a key again.
    ///     The stage sorts a key that it holds, and in an order that reads no state
    ///     that operation only reports the update. The predicate does not receive the
    ///     state, thus a reader can test this property and does not use a statement.
    /// </remarks>
    internal static ReactiveCollection<TKey, TIdentity, TState> FilterByIdentityImpl<TKey, TIdentity, TState>(
        ReactiveCollection<TKey, TIdentity, TState> upstream,
        Cell<Func<TIdentity, bool>> predicateCell)
        where TKey : notnull
        where TIdentity : notnull =>
        BuildStage(
            upstream: upstream,
            criteriaCell: predicateCell,
            rebuild: RebuildFilterByIdentity,
            processNewCriteria: ProcessFilterByIdentityNewCriteria,
            process: ProcessFilterByIdentity,
            reorder: ReorderFilter,
            rebase: null);

    /// <summary>
    ///     Reorders the view by a value from the immutable part of each item only. A
    ///     state edit cannot change that part.
    /// </summary>
    /// <remarks>
    ///     This gives the same order as
    ///     <see cref="SortByImpl{TKey,TIdentity,TState,TSortKey}" /> for the same
    ///     values, and it costs less to keep. A stage in this order does not sort a
    ///     key again when it hears only that the key changed, and the construction of
    ///     a stage never reads the state map. The selector does not receive the state,
    ///     thus a reader can test this property and does not use a statement.
    /// </remarks>
    internal static ReactiveCollection<TKey, TIdentity, TState> SortByIdentityImpl<TKey, TIdentity, TState, TSortKey>(
        ReactiveCollection<TKey, TIdentity, TState> upstream,
        Func<TIdentity, TSortKey> selector,
        IComparer<TSortKey> sortComparer,
        IComparer<TKey> keyComparer,
        bool isDescending)
        where TKey : notnull
        where TIdentity : notnull =>
        SortByImpl(
            upstream: upstream,
            orderCell: CellInternal.ConstantImpl(
                KeyOrder<TKey, TIdentity, TState>.ByIdentity(
                    selector: selector,
                    sortComparer: sortComparer,
                    keyComparer: keyComparer,
                    isDescending: isDescending)));

    /// <summary>Reorders the view by whichever order the cell currently holds.</summary>
    /// <remarks>
    ///     <para>
    ///         This stage is the base of each other sort, and the order of each one
    ///         does not change. This stage holds the order as criteria and does not
    ///         capture it in a closure. Thus, one stage can follow a column header
    ///         that a user clicks. An order holds its own sort key type, thus the type
    ///         of the cell does not name that type, and two orders in one cell can
    ///         have different sort key types.
    ///     </para>
    ///     <para>
    ///         A new order is a usual change of criteria, and this stage always
    ///         reports it as a reset. The stage builds again in the new order. When
    ///         the new order is the order that the stage holds in the opposite
    ///         direction, the stage sorts its keys again with the sort values that it
    ///         has. The report is a reset in the two conditions. The one order with a
    ///         different answer is an order equivalent to the order that the stage
    ///         holds, which is no change and reports nothing. A stage below sorts
    ///         again in the new order and no code tells it to, because a filter uses
    ///         the current order of its upstream collection.
    ///     </para>
    ///     <para>
    ///         The reset reports only a change of order, because no other change came
    ///         to this stage in the transaction. A filter below moves its members to
    ///         the new order and does not test its predicate again. A sort below keeps
    ///         its list. The two stages send the same report on. A window below builds
    ///         again, because a change of order changes the keys in the window. See
    ///         <see cref="CollectionViewChange{TKey,TIdentity,TState}.ReordersOnly" />
    ///         .
    ///     </para>
    ///     <para>
    ///         Never report a change of order as moves, at each count of the keys that
    ///         move. A move means a change to the value of a key, and the stages below
    ///         use that rule. A filter sorts a key that moved in the order that it
    ///         holds, and the key then stays in the previous order. Each stage below,
    ///         and each cell for one item, reads a move as a change of value, thus
    ///         each one sorts again or sends a value for no cause. See
    ///         <see cref="ViewMove{TKey}" />.
    ///     </para>
    /// </remarks>
    internal static ReactiveCollection<TKey, TIdentity, TState> SortByImpl<TKey, TIdentity, TState>(
        ReactiveCollection<TKey, TIdentity, TState> upstream,
        Cell<KeyOrder<TKey, TIdentity, TState>> orderCell)
        where TKey : notnull
        where TIdentity : notnull =>
        BuildStage(
            upstream: upstream,
            criteriaCell: orderCell.MapImpl(order => order.With(upstream.Root.KeyEqualityComparer)),
            rebuild: static (order, upstreamKeys, snapshot) =>
                RebuildSort(order: order, upstreamKeys: upstreamKeys, snapshot: snapshot),
            processNewCriteria: ProcessSortNewCriteria,
            process: static (_, keys, change) => ProcessSort(state: keys, change: change),
            // The order of the stage and its members do not change, thus the list that it holds
            // is the list from a new build.
            reorder: static (state, _) => state,
            // In a transaction that edited no item, each key that stays has its sort value. Thus, the
            // stage can edit the list that it holds, and does not sort each key again.
            rebase: static (state, members, snapshot) => state.Rebase(members: members, snapshot: snapshot));

    /// <summary>
    ///     The first <c>limit</c> keys of the upstream, which are the highest keys of
    ///     the order and the filter above this stage.
    /// </summary>
    /// <remarks>
    ///     This stage reports only the keys that enter the window, leave it, or move
    ///     in it, and an update for a key in the window that changed. A key that only
    ///     shifts gets no operation, because the insert or the removal before it
    ///     moves its position. The stage reads the keys that the operations from
    ///     above name and the keys at the edges of the window. Thus, the cost of an
    ///     edit does not increase with the limit.
    /// </remarks>
    internal static ReactiveCollection<TKey, TIdentity, TState> TakeImpl<TKey, TIdentity, TState>(
        ReactiveCollection<TKey, TIdentity, TState> upstream,
        Cell<int> limitCell)
        where TKey : notnull
        where TIdentity : notnull =>
        SliceImpl(upstream: upstream, offsetCell: CellInternal.ConstantImpl(0), limitCell: limitCell);

    /// <summary>
    ///     The first <paramref name="limit" /> keys, for a limit that does not change.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     <paramref name="limit" /> is negative. See
    ///     <see cref="SliceImpl{TKey,TIdentity,TState}(ReactiveCollection{TKey,TIdentity,TState},int,int)" />.
    /// </exception>
    internal static ReactiveCollection<TKey, TIdentity, TState> TakeImpl<TKey, TIdentity, TState>(
        ReactiveCollection<TKey, TIdentity, TState> upstream,
        int limit)
        where TKey : notnull
        where TIdentity : notnull =>
        SliceImpl(upstream: upstream, offset: 0, limit: limit);

    /// <summary>
    ///     A window of <paramref name="limit" /> keys that starts at
    ///     <paramref name="offset" />, for ends that do not change.
    /// </summary>
    /// <remarks>
    ///     A negative value is an error in the arithmetic of the caller. A constant
    ///     comes from the code that builds the view, thus this overload throws at that
    ///     point. The cell overload counts a negative value as zero, because a cell
    ///     moves in a transaction, and a throw there fails that transaction.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     <paramref name="offset" /> or <paramref name="limit" /> is negative.
    /// </exception>
    internal static ReactiveCollection<TKey, TIdentity, TState> SliceImpl<TKey, TIdentity, TState>(
        ReactiveCollection<TKey, TIdentity, TState> upstream,
        int offset,
        int limit)
        where TKey : notnull
        where TIdentity : notnull
    {
        if (offset < 0)
        {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(offset),
                actualValue: offset,
                message: "The offset of a slice cannot be negative.");
        }

        if (limit < 0)
        {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(limit),
                actualValue: limit,
                message: "The limit of a window cannot be negative.");
        }

        return SliceImpl(
            upstream: upstream,
            offsetCell: CellInternal.ConstantImpl(offset),
            limitCell: CellInternal.ConstantImpl(limit));
    }

    /// <summary>
    ///     A window of <c>limit</c> keys that starts at <c>offset</c>, which is a page
    ///     of the order and the filter above this stage.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         This stage is the base of
    ///         <see cref="TakeImpl{TKey,TIdentity,TState}(ReactiveCollection{TKey,TIdentity,TState},Cell{int})" />,
    ///         and a <c>TakeImpl</c> is a window with an offset of zero.
    ///     </para>
    ///     <para>
    ///         There is no skip. This stage changes the operations from above into
    ///         operations of its window. An add above the window moves one key into
    ///         it, and a removal above the window moves one key out of it. A skip has
    ///         one edge, thus the same method can serve a skip. But a skip gives a
    ///         view whose size follows the collection, and this rule prevents that. A
    ///         page needs the two ends, and this stage gives them.
    ///     </para>
    ///     <para>
    ///         A negative offset or limit in a cell counts as zero. The overload for
    ///         constants throws instead, and says why.
    ///     </para>
    /// </remarks>
    internal static ReactiveCollection<TKey, TIdentity, TState> SliceImpl<TKey, TIdentity, TState>(
        ReactiveCollection<TKey, TIdentity, TState> upstream,
        Cell<int> offsetCell,
        Cell<int> limitCell)
        where TKey : notnull
        where TIdentity : notnull =>
        BuildStage(
            upstream: upstream,
            criteriaCell: offsetCell.LiftImpl(
                secondCell: limitCell,
                f: static (offset, limit) => (Offset: offset, Limit: limit)),
            rebuild: static (bounds, upstreamKeys, _) =>
                RebuildSlice(upstreamKeys: upstreamKeys, offset: bounds.Offset, limit: bounds.Limit),
            processNewCriteria: static (_, createResultFromRebuild, _, _, _, _, _) => createResultFromRebuild(),
            process: static (bounds, keys, change) => ProcessSlice(bounds: bounds, state: keys, change: change),
            // A change of the order above a window changes the keys in the window.
            reorder: null,
            rebase: null,
            // A cell can send the offset or the limit that it has, such as a page number that a lift
            // clamps at each change of the count. A negative bound counts as zero.
            isSameCriteria: static (bounds, boundsBefore) =>
                Math.Max(val1: bounds.Offset, val2: 0) == Math.Max(val1: boundsBefore.Offset, val2: 0)
                && Math.Max(val1: bounds.Limit, val2: 0) == Math.Max(val1: boundsBefore.Limit, val2: 0));

    private static ReactiveCollection<TKey, TIdentity, TState> BuildStage<TKey, TIdentity, TState, TCriteria>(
        ReactiveCollection<TKey, TIdentity, TState> upstream,
        Cell<TCriteria> criteriaCell,
        Rebuild<TCriteria, TKey, TIdentity, TState> rebuild,
        ProcessNewCriteria<TCriteria, TKey, TIdentity, TState> processNewCriteria,
        Process<TCriteria, TKey, TIdentity, TState> process,
        Reorder<TKey, TIdentity, TState>? reorder,
        Rebase<TKey, TIdentity, TState>? rebase,
        Func<TCriteria, TCriteria, bool>? isSameCriteria = null)
        where TKey : notnull
        where TIdentity : notnull =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                BuildStage(
                    transaction: transaction,
                    upstream: state.Upstream,
                    criteriaCell: state.CriteriaCell,
                    rebuild: state.Rebuild,
                    processNewCriteria: state.ProcessNewCriteria,
                    process: state.Process,
                    reorder: state.Reorder,
                    rebase: state.Rebase,
                    isSameCriteria: state.IsSameCriteria),
            state: (
                Upstream: upstream,
                CriteriaCell: criteriaCell,
                Rebuild: rebuild,
                ProcessNewCriteria: processNewCriteria,
                Process: process,
                Reorder: reorder,
                Rebase: rebase,
                IsSameCriteria: isSameCriteria));

    private static ReactiveCollection<TKey, TIdentity, TState> BuildStage<TKey, TIdentity, TState, TCriteria>(
        TransactionInternal transaction,
        ReactiveCollection<TKey, TIdentity, TState> upstream,
        Cell<TCriteria> criteriaCell,
        Rebuild<TCriteria, TKey, TIdentity, TState> rebuild,
        ProcessNewCriteria<TCriteria, TKey, TIdentity, TState> processNewCriteria,
        Process<TCriteria, TKey, TIdentity, TState> process,
        Reorder<TKey, TIdentity, TState>? reorder,
        Rebase<TKey, TIdentity, TState>? rebase,
        Func<TCriteria, TCriteria, bool>? isSameCriteria)
        where TKey : notnull
        where TIdentity : notnull
    {
        (Cell<OrderedKeys<TKey, TIdentity, TState>> keysCell,
            Stream<CollectionViewChange<TKey, TIdentity, TState>> resultsStream) =
            LoopedCell<OrderedKeys<TKey, TIdentity, TState>>.WithCapturesImpl(
                transaction: transaction,
                state: (
                    Upstream: upstream,
                    CriteriaCell: criteriaCell,
                    Rebuild: rebuild,
                    ProcessNewCriteria: processNewCriteria,
                    Process: process,
                    Reorder: reorder,
                    Rebase: rebase,
                    IsSameCriteria: isSameCriteria),
                f: static (stateLoopCell, state) =>
                {
                    (ReactiveCollection<TKey, TIdentity, TState> upstream,
                        Cell<TCriteria> criteriaCell,
                        Rebuild<TCriteria, TKey, TIdentity, TState> rebuild,
                        ProcessNewCriteria<TCriteria, TKey, TIdentity, TState> processNewCriteria,
                        Process<TCriteria, TKey, TIdentity, TState> process,
                        Reorder<TKey, TIdentity, TState>? reorder,
                        Rebase<TKey, TIdentity, TState>? rebase,
                        Func<TCriteria, TCriteria, bool>? isSameCriteria) = state;

                    // This is the store, and not the view of the store in the stage above. A read of
                    // upstream.SnapshotCell here makes the lazy scoped cell of each stage in the chain,
                    // which is the cost that the deferral prevents. This code needs no scope, because the
                    // code below gives an explicit scope to the value that it receives.
                    Cell<CollectionSnapshot<TKey, TIdentity, TState>> storeSnapshotCell = upstream.Root.SnapshotCell;

                    // One node that takes a change from above and a new criteria as two slots. Before, a map
                    // of each input made a StageInput with one slot full, and a merge of the two combined
                    // them. That was three nodes, and up to three objects in a transaction that had the two.
                    Stream<StageInput<TKey, TIdentity, TState, TCriteria>> inputStream =
                        upstream.KeyChangesStream.MergeMaybesImpl(
                            secondStream: criteriaCell.UpdatesImpl,
                            f: static (change, criteria) =>
                                new StageInput<TKey, TIdentity, TState, TCriteria>(change: change, criteria: criteria));

                    // The snapshot reads the criteria, the keys above, and the store as three cells.
                    // Before, a lift of the three held them in one object. The lift cost a cell and a hold
                    // at the construction, and an object at each change of any of the three. Each cell
                    // gives the snapshot the value from before the transaction, as the lift did.
                    Stream<CollectionViewChange<TKey, TIdentity, TState>> resultsStream =
                        inputStream.SnapshotImpl(
                            firstBehavior: stateLoopCell,
                            secondBehavior: criteriaCell,
                            thirdBehavior: upstream.CurrentKeysCell,
                            fourthBehavior: storeSnapshotCell,
                            f: (input, state, criteriaBefore, upstreamKeysBefore, snapshotBefore) =>
                            {
                                // Each value in the input is newer than the three samples from before the
                                // transaction.
                                TCriteria criteria =
                                    input.Criteria.Match(onSome: static c => c, onNone: () => criteriaBefore);

                                CollectionSnapshot<TKey, TIdentity, TState> snapshot =
                                    input.Change.Match(
                                        onSome: static change => change.After,
                                        onNone: () => snapshotBefore);

                                OrderedKeys<TKey, TIdentity, TState> upstreamKeys =
                                    input.Change.Match(
                                        onSome: static change => change.Keys,
                                        onNone: () => upstreamKeysBefore);

                                // A stage with a test of its criteria omits a criteria that is the same as the
                                // one that it holds. An edit in that transaction then stays a list of
                                // operations, and with no edit the stage sends nothing.
                                bool hasCriteriaChange =
                                    input.Criteria.Match(onSome: static _ => true, onNone: static () => false)
                                    && (isSameCriteria is null || !isSameCriteria(arg1: criteria, arg2: criteriaBefore));

                                bool mustRebuild =
                                    input.Change.Match(
                                        onSome: change => hasCriteriaChange || change.IsReset,
                                        onNone: static () => false);

                                if (mustRebuild)
                                {
                                    // A change of order above, with no criteria of this stage to apply,
                                    // does not change the members of this stage or their values.
                                    return input.Change.Match(
                                        onSome: change =>
                                            !hasCriteriaChange && change.ReordersOnly && reorder is not null
                                                ? CreateReorder(reorder(state: state, change: change))
                                                : RebaseOrRebuild(change),
                                        onNone: Rebuild);
                                }

                                return input.Change.Match(
                                    onSome: change =>
                                        ConvertOutcomeMaybe(process(criteria: criteria, state: state, change: change)),
                                    onNone: () =>
                                    {
                                        if (hasCriteriaChange)
                                        {
                                            return processNewCriteria(
                                                createResultFromStageOutcome: ConvertOutcome,
                                                createResultFromRebuild: Rebuild,
                                                createResultForReorder: CreateReorder,
                                                criteria: criteria,
                                                upstreamKeys: upstreamKeys,
                                                snapshot: snapshot,
                                                state: state);
                                        }

                                        CollectionSnapshot<TKey, TIdentity, TState> beforeAndAfter =
                                            snapshot.ScopedTo(state);

                                        return new CollectionViewChange<TKey, TIdentity, TState>(
                                            keys: state,
                                            operations: [],
                                            isReset: false,
                                            before: beforeAndAfter,
                                            after: beforeAndAfter,
                                            movesKeys: false,
                                            changesMembership: false,
                                            reordersOnly: false,
                                            edit: null);
                                    });

                                // With no change from above, the two sides of the result share one store.
                                ItemChange<TKey, TIdentity, TState>? GetEdit() =>
                                    input.Change.Match<ItemChange<TKey, TIdentity, TState>?>(
                                        onSome: static change => change.Edit,
                                        onNone: static () => null);

                                CollectionViewChange<TKey, TIdentity, TState> CreateReset(
                                    OrderedKeys<TKey, TIdentity, TState> keys,
                                    bool reordersOnly) =>
                                    new(
                                        keys: keys,
                                        operations: [],
                                        isReset: true,
                                        before: snapshotBefore.ScopedTo(state),
                                        after: snapshot.ScopedTo(keys),
                                        movesKeys: true,
                                        changesMembership: !reordersOnly,
                                        reordersOnly: reordersOnly,
                                        edit: GetEdit());

                                CollectionViewChange<TKey, TIdentity, TState> CreateReorder(
                                    OrderedKeys<TKey, TIdentity, TState> keys) =>
                                    CreateReset(keys: keys, reordersOnly: true);

                                // A reset from above, with no criteria of this stage, in a transaction
                                // that edited no item. Each key that stays has its value from before.
                                CollectionViewChange<TKey, TIdentity, TState> RebaseOrRebuild(
                                    CollectionViewChange<TKey, TIdentity, TState> change) =>
                                    !hasCriteriaChange
                                    && rebase is not null
                                    && EditsNoItem(before: snapshotBefore, after: change.After)
                                    && rebase(state: state, members: change.Keys, snapshot: snapshot) is { } rebased
                                        ? CreateReset(keys: rebased, reordersOnly: false)
                                        : Rebuild();

                                CollectionViewChange<TKey, TIdentity, TState> Rebuild() =>
                                    CreateReset(
                                        keys: rebuild(criteria: criteria, upstreamKeys: upstreamKeys, snapshot: snapshot),
                                        reordersOnly: false);

                                CollectionViewChange<TKey, TIdentity, TState> ConvertOutcome(
                                    StageOutcome<TKey, TIdentity, TState> outcome) =>
                                    new(
                                        keys: outcome.Keys,
                                        operations: outcome.Operations,
                                        isReset: false,
                                        before: snapshotBefore.ScopedTo(state),
                                        after: snapshot.ScopedTo(outcome.Keys),
                                        movesKeys: outcome.MovesKeys,
                                        changesMembership: outcome.ChangesMembership,
                                        reordersOnly: false,
                                        edit: GetEdit());

                                CollectionViewChange<TKey, TIdentity, TState> ConvertOutcomeMaybe(
                                    MaybeInternal<StageOutcome<TKey, TIdentity, TState>> outcome) =>
                                    outcome.Match(onSome: ConvertOutcome, onNone: Rebuild);
                            });

                    Cell<OrderedKeys<TKey, TIdentity, TState>> keysCell =
                        resultsStream
                            .MapImpl(static result => result.Keys)
                            .HoldLazyImpl(
                                LazySampleInternal.LiftImpl(
                                    sample1: criteriaCell.SampleLazyImpl(),
                                    sample2: upstream.CurrentKeysCell.SampleLazyImpl(),
                                    sample3: storeSnapshotCell.SampleLazyImpl(),
                                    f: (criteria, upstreamKeys, snapshot) =>
                                        rebuild(criteria: criteria, upstreamKeys: upstreamKeys, snapshot: snapshot)));

                    return (Cell: keysCell, Captures: resultsStream);
                });

        return new ViewStage<TKey, TIdentity, TState>(
            source: upstream,
            keysCell: PublishedKeys(resultsStream: resultsStream, stateKeysBehavior: keysCell),
            currentKeysCell: keysCell,
            // The cell above it is behind the keys of this stage, and this code builds it
            // only when other code reads it.
            snapshotCell: () =>
                TransactionInternal.Apply(
                    code: static (_, _, state) =>
                        state.Upstream.SnapshotCell.LiftImpl(
                            secondCell: state.KeysCell,
                            f: static (snapshot, keys) => snapshot.ScopedTo(keys)),
                    state: (Upstream: upstream, KeysCell: keysCell)),
            keyChangesStream: ToChangesStream(resultsStream));
    }

    private static Stream<CollectionViewChange<TKey, TIdentity, TState>> ToChangesStream<TKey, TIdentity, TState>(
        Stream<CollectionViewChange<TKey, TIdentity, TState>> resultsStream)
        where TKey : notnull
        where TIdentity : notnull =>
        // A result with no operation and no reset changes nothing in the view, thus no consumer
        // gets it.
        resultsStream.FilterImpl(static result => result.IsReset || result.Operations.Count > 0);

    /// <summary>
    ///     The keys that a stage gives to other code. They move only at a change of
    ///     its members or its order.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         This is not the cell that the stage loops its own state through. That
    ///         cell takes each result, because a sort that moves no key builds a new
    ///         version of the keys with the new sort value, and the next edit sorts
    ///         against that version.
    ///     </para>
    ///     <para>
    ///         This cell omits a result that only updates. Its keys have the same
    ///         members in the same order as the version that it holds, thus a consumer
    ///         has no change to react to.
    ///         Without this, each state edit that comes to the stage builds a
    ///         projection of those keys, a bound list, or a count again. This code
    ///         starts from the value of the loop cell, thus the construction builds
    ///         the keys of the stage one time and not two times.
    ///     </para>
    /// </remarks>
    private static Cell<OrderedKeys<TKey, TIdentity, TState>> PublishedKeys<TKey, TIdentity, TState>(
        Stream<CollectionViewChange<TKey, TIdentity, TState>> resultsStream,
        Behavior<OrderedKeys<TKey, TIdentity, TState>> stateKeysBehavior)
        where TKey : notnull
        where TIdentity : notnull =>
        resultsStream
            .ChooseInternal(static result =>
                result.MovesKeys
                    ? MaybeInternal.Some(result.Keys)
                    : MaybeInternal<OrderedKeys<TKey, TIdentity, TState>>.None)
            .HoldLazyImpl(stateKeysBehavior.SampleLazyImpl());

    /// <summary>
    ///     Increases the operation counter. It returns <see langword="false" /> when
    ///     the count is above the maximum number of operations.
    /// </summary>
    /// <param name="numberOfOperations">The operation counter, passed by reference.</param>
    /// <param name="maxNumberOfOperations">The maximum number of operations allowed.</param>
    /// <returns>
    ///     <see langword="true" /> when the count is not above the maximum number of
    ///     operations, and <see langword="false" /> when the count is above the
    ///     maximum.
    /// </returns>
    private static bool OperationAddedWasValid(ref int numberOfOperations, int maxNumberOfOperations)
    {
        if (numberOfOperations == maxNumberOfOperations)
        {
            return false;
        }

        numberOfOperations++;

        return true;
    }

    #region Map

    /// <summary>
    ///     One object for each key, in the order of the collection. This code builds
    ///     the list again only at a move of the keys.
    /// </summary>
    /// <remarks>
    ///     The projection runs one time for each key and this code keeps the object.
    ///     Thus, a collection whose items changed, and whose members and order did not
    ///     change, gives the same objects in the same sequence. That stops a new build
    ///     of a bound list at a change to the value of one row.
    /// </remarks>
    internal static MappedItems<TResult> MapImpl<TKey, TIdentity, TState, TResult>(
        ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TKey, TResult> project,
        int retainedBeyondTheView,
        Action<TResult>? onEvicted)
        where TKey : notnull
        where TIdentity : notnull
    {
        if (retainedBeyondTheView < 0)
        {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(retainedBeyondTheView),
                actualValue: retainedBeyondTheView,
                message: "A projection cannot retain a negative number of departed keys.");
        }

        MappedItemCache<TKey, TResult> cache =
            new(
                project: project,
                retainedBeyondTheView: retainedBeyondTheView,
                onEvicted: onEvicted,
                keyEqualityComparer: collection.Root.KeyEqualityComparer);

        // The disposal sends here.
        StreamSink<UnitInternal> releasesStreamSink = new();

        // One transaction, thus the first value and the first update use one version of the keys.
        Cell<IReadOnlyList<TResult>> itemsCell =
            TransactionInternal.RunImpl(() =>
                releasesStreamSink.MapToImpl<IReadOnlyList<TResult>>([])
                    .OrElseImpl(collection.KeysCell.UpdatesImpl.MapImpl(cache.ProjectUnlessReleased).FilterSomeInternal())
                    .HoldLazyImpl(
                        collection.KeysCell.SampleLazyMappedImpl(keys =>
                            cache.ProjectUnlessReleased(keys)
                                .Match(
                                    onSome: static projected => projected,
                                    onNone: static () => []))));

        // The release runs at the call and not in the graph. The transaction stops a change of the
        // keys on a different thread during the release. The cache is empty before the first eviction
        // callback runs, thus a callback that throws leaves no object for a second release.
        //
        // The eviction callbacks run after this transaction releases the lock, as the callbacks of an
        // eviction do. Thus, a callback can send, also when a callback of the graph made this call.
        // A callback that throws does not discard the send below. Before, the callbacks ran here, and
        // a send from one joined this transaction.
        //
        // Outside a callback, the send makes the items empty in the transaction of the call. The
        // release wins over a change of the keys in it.
        //
        // In a callback, and from the drain on, the sink refuses the send. A caller can dispose a
        // projection in a listener, in the function of a lift, or in an eviction callback. Thus, the
        // send occurs in a posted action. Until then, the items keep the released objects. The post
        // runs after the commit, while the transaction holds the lock. Thus, no transaction on a
        // different thread can read the items before the send. A send after the release of the lock
        // let a different thread read them first. Before that, a stream that was not a sink got the
        // send directly. In a callback, that put a second firing of the merge into the transaction. A
        // cell that read the items and a different cell then got an earlier value of the different
        // cell.
        //
        // A transaction that fails discards the send, but the cache stays released. Thus, the discard
        // sends again after that transaction. A failure also drops a post and calls its failure
        // action, which does the same. After a failure, the transaction cannot receive a send. Thus,
        // that send must wait for the release of the lock.
        return new MappedItems<TResult>(
            itemsCell: itemsCell,
            dispose: () =>
                TransactionInternal.Apply(
                    code: static (transaction, _, state) =>
                    {
                        if (state.Cache.Release() is not { } held)
                        {
                            return UnitInternal.Value;
                        }

                        StreamSink<UnitInternal> releasesStreamSink = state.Releases;
                        MappedItemCache<TKey, TResult> cache = state.Cache;

                        TransactionInternal.AfterReleaseImpl(() => cache.Evict(held));

                        if (transaction.RefusesSend)
                        {
                            TransactionInternal.PostImpl(
                                action: () => releasesStreamSink.SendImpl(UnitInternal.Value),
                                onFailure: _ => SendAfterTheTransaction(releasesStreamSink));

                            return UnitInternal.Value;
                        }

                        transaction.Last(
                            commit: static () =>
                            {
                            },
                            discard: () => SendAfterTheTransaction(releasesStreamSink));

                        releasesStreamSink.SendImpl(UnitInternal.Value);

                        return UnitInternal.Value;
                    },
                    state: (Cache: cache, Releases: releasesStreamSink)));
    }

    // After the release, no transaction is open. Thus, the send opens a transaction of its own, and
    // ApplyInNewTransaction throws where one is open.
    private static void SendAfterTheTransaction(StreamSink<UnitInternal> releasesStreamSink) =>
        TransactionInternal.AfterReleaseImpl(() =>
            TransactionInternal.ApplyInNewTransaction(
                code: static (_, streamSink) =>
                {
                    streamSink.SendImpl(UnitInternal.Value);

                    return UnitInternal.Value;
                },
                state: releasesStreamSink));

    #endregion

    #region Group

    /// <summary>
    ///     A view of the members of one group, in the order of the upstream. See
    ///     <see cref="GroupIndex{TGroup,TKey,TIdentity,TState}" />.
    /// </summary>
    /// <typeparam name="TGroup">The type of the groups.</typeparam>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="transaction">The transaction of the construction.</param>
    /// <param name="upstream">The collection with the groups.</param>
    /// <param name="groupSelector">Gives the group of an item.</param>
    /// <param name="inputStream">
    ///     The changes that name the group of the view, and the new values of
    ///     <paramref name="groupCell" />. It can give more changes.
    /// </param>
    /// <param name="groupCell">The group of the view, or nothing for an empty view.</param>
    /// <param name="membersCell">The members of each group.</param>
    internal static ReactiveCollection<TKey, TIdentity, TState> CreateGroupView<TGroup, TKey, TIdentity, TState>(
        TransactionInternal transaction,
        ReactiveCollection<TKey, TIdentity, TState> upstream,
        GroupSelector<TGroup, TIdentity, TState> groupSelector,
        Stream<GroupInput<TGroup, TKey, TIdentity, TState>> inputStream,
        Cell<MaybeInternal<TGroup>> groupCell,
        Cell<ImmutableDictionary<TGroup, ImmutableHashSet<TKey>>> membersCell)
        where TGroup : notnull
        where TKey : notnull
        where TIdentity : notnull
    {
        (Cell<OrderedKeys<TKey, TIdentity, TState>> keysCell,
            Stream<CollectionViewChange<TKey, TIdentity, TState>> resultsStream) =
            LoopedCell<OrderedKeys<TKey, TIdentity, TState>>.WithCapturesImpl(
                transaction: transaction,
                state: (
                    Upstream: upstream,
                    GroupSelector: groupSelector,
                    InputStream: inputStream,
                    GroupCell: groupCell,
                    MembersCell: membersCell),
                f: static (stateLoopCell, state) =>
                {
                    (ReactiveCollection<TKey, TIdentity, TState> upstream,
                        GroupSelector<TGroup, TIdentity, TState> groupSelector,
                        Stream<GroupInput<TGroup, TKey, TIdentity, TState>> inputStream,
                        Cell<MaybeInternal<TGroup>> groupCell,
                        Cell<ImmutableDictionary<TGroup, ImmutableHashSet<TKey>>> membersCell) = state;

                    // The store and not the snapshot of the stage above, as in BuildStage.
                    Cell<CollectionSnapshot<TKey, TIdentity, TState>> storeSnapshotCell = upstream.Root.SnapshotCell;

                    Stream<CollectionViewChange<TKey, TIdentity, TState>> resultsStream =
                        inputStream
                            .SnapshotImpl(
                                firstBehavior: stateLoopCell,
                                secondBehavior: groupCell,
                                thirdBehavior: upstream.CurrentKeysCell,
                                fourthBehavior: storeSnapshotCell,
                                fifthBehavior: membersCell,
                                f: (input, state, groupBefore, upstreamKeysBefore, snapshotBefore, membersBefore) =>
                                    ProcessGroup(
                                        groupSelector: groupSelector,
                                        input: input,
                                        state: state,
                                        groupBefore: groupBefore,
                                        upstreamKeysBefore: upstreamKeysBefore,
                                        snapshotBefore: snapshotBefore,
                                        membersBefore: membersBefore))
                            .FilterSomeInternal();

                    Cell<OrderedKeys<TKey, TIdentity, TState>> keysCell =
                        resultsStream
                            .MapImpl(static result => result.Keys)
                            .HoldLazyImpl(
                                LazySampleInternal.LiftImpl(
                                    sample1: groupCell.SampleLazyImpl(),
                                    sample2: upstream.CurrentKeysCell.SampleLazyImpl(),
                                    sample3: storeSnapshotCell.SampleLazyImpl(),
                                    sample4: membersCell.SampleLazyImpl(),
                                    f: static (group, upstreamKeys, snapshot, members) =>
                                        RebuildGroup(
                                            group: group,
                                            upstreamKeys: upstreamKeys,
                                            snapshot: snapshot,
                                            members: members)));

                    return (Cell: keysCell, Captures: resultsStream);
                });

        return new ViewStage<TKey, TIdentity, TState>(
            source: upstream,
            keysCell: PublishedKeys(resultsStream: resultsStream, stateKeysBehavior: keysCell),
            currentKeysCell: keysCell,
            snapshotCell: () =>
                TransactionInternal.Apply(
                    code: static (_, _, state) =>
                        state.Upstream.SnapshotCell.LiftImpl(
                            secondCell: state.KeysCell,
                            f: static (snapshot, keys) => snapshot.ScopedTo(keys)),
                    state: (Upstream: upstream, KeysCell: keysCell)),
            keyChangesStream: ToChangesStream(resultsStream));
    }

    private static OrderedKeys<TKey, TIdentity, TState> RebuildGroup<TGroup, TKey, TIdentity, TState>(
        MaybeInternal<TGroup> group,
        OrderedKeys<TKey, TIdentity, TState> upstreamKeys,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot,
        ImmutableDictionary<TGroup, ImmutableHashSet<TKey>> members)
        where TGroup : notnull
        where TKey : notnull
        where TIdentity : notnull =>
        FileAll(
            order: upstreamKeys.Order,
            keys: group.TryGetValue(out TGroup value)
                && members.TryGet(key: value, value: out ImmutableHashSet<TKey>? membersOfTheGroup)
                    ? membersOfTheGroup
                    : [],
            snapshot: snapshot);

    private static MaybeInternal<CollectionViewChange<TKey, TIdentity, TState>>
        ProcessGroup<TGroup, TKey, TIdentity, TState>(
            GroupSelector<TGroup, TIdentity, TState> groupSelector,
            GroupInput<TGroup, TKey, TIdentity, TState> input,
            OrderedKeys<TKey, TIdentity, TState> state,
            MaybeInternal<TGroup> groupBefore,
            OrderedKeys<TKey, TIdentity, TState> upstreamKeysBefore,
            CollectionSnapshot<TKey, TIdentity, TState> snapshotBefore,
            ImmutableDictionary<TGroup, ImmutableHashSet<TKey>> membersBefore)
        where TGroup : notnull
        where TKey : notnull
        where TIdentity : notnull
    {
        bool hasChange = input.Change.TryGetValue(out GroupedChange<TGroup, TKey, TIdentity, TState> grouped);
        CollectionViewChange<TKey, TIdentity, TState>? change = hasChange ? grouped.Change : null;
        MaybeInternal<TGroup> group = input.Group.TryGetValue(out MaybeInternal<TGroup> newGroup) ? newGroup : groupBefore;
        CollectionSnapshot<TKey, TIdentity, TState> snapshot = change?.After ?? snapshotBefore;
        bool hasGroup = group.TryGetValue(out TGroup value);
        bool hadGroup = groupBefore.TryGetValue(out TGroup valueBefore);

        bool isSameGroup =
            hasGroup == hadGroup && (!hasGroup || groupSelector.EqualityComparer.Equals(x: value, y: valueBefore));

        if (!isSameGroup || change is { IsReset: true, ReordersOnly: false })
        {
            return Rebuild();
        }

        // With no group, the view is empty and stays empty.
        if (change is null || !hasGroup)
        {
            return MaybeInternal<CollectionViewChange<TKey, TIdentity, TState>>.None;
        }

        if (change.IsReset)
        {
            return CreateReset(keys: ReorderFilter(state: state, change: change), reordersOnly: true);
        }

        if (!grouped.Operations.TryGetValue(key: value, value: out List<ViewOperation<TKey>>? operations))
        {
            return MaybeInternal<CollectionViewChange<TKey, TIdentity, TState>>.None;
        }

        MaybeInternal<StageOutcome<TKey, TIdentity, TState>> outcome =
            ProcessFilter(
                predicate: (identity, itemState) =>
                    groupSelector.EqualityComparer.Equals(x: groupSelector.GroupOf(identity: identity, state: itemState), y: value),
                state: state,
                change: new CollectionViewChange<TKey, TIdentity, TState>(
                    before: change.Before,
                    after: change.After,
                    keys: change.Keys,
                    operations: operations,
                    isReset: false,
                    movesKeys: change.MovesKeys,
                    changesMembership: change.ChangesMembership,
                    reordersOnly: false,
                    edit: change.Edit));

        return outcome.TryGetValue(out StageOutcome<TKey, TIdentity, TState> stageOutcome)
            ? MaybeInternal.Some(
                new CollectionViewChange<TKey, TIdentity, TState>(
                    before: snapshotBefore.ScopedTo(state),
                    after: snapshot.ScopedTo(stageOutcome.Keys),
                    keys: stageOutcome.Keys,
                    operations: stageOutcome.Operations,
                    isReset: false,
                    movesKeys: stageOutcome.MovesKeys,
                    changesMembership: stageOutcome.ChangesMembership,
                    reordersOnly: false,
                    edit: change.Edit))
            : Rebuild();

        MaybeInternal<CollectionViewChange<TKey, TIdentity, TState>> Rebuild() =>
            CreateReset(
                keys: RebuildGroup(
                    group: group,
                    upstreamKeys: change?.Keys ?? upstreamKeysBefore,
                    snapshot: snapshot,
                    members: hasChange ? grouped.Members : membersBefore),
                reordersOnly: false);

        MaybeInternal<CollectionViewChange<TKey, TIdentity, TState>> CreateReset(
            OrderedKeys<TKey, TIdentity, TState> keys,
            bool reordersOnly) =>
            MaybeInternal.Some(
                new CollectionViewChange<TKey, TIdentity, TState>(
                    before: snapshotBefore.ScopedTo(state),
                    after: snapshot.ScopedTo(keys),
                    keys: keys,
                    operations: [],
                    isReset: true,
                    movesKeys: true,
                    changesMembership: !reordersOnly,
                    reordersOnly: reordersOnly,
                    edit: change?.Edit));
    }

    #endregion

    #region Selection

    /// <summary>A selection of several keys of a collection.</summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="collection">The collection or view to select in.</param>
    /// <param name="initialSelection">The first selection.</param>
    /// <param name="selectionsStreams">The requests of the graph.</param>
    internal static MultipleSelection<TKey> CreateMultipleSelectionImpl<TKey, TIdentity, TState>(
        ReactiveCollection<TKey, TIdentity, TState> collection,
        IEnumerable<TKey> initialSelection,
        IEnumerable<Stream<SelectionEdit<TKey>>> selectionsStreams)
        where TKey : notnull
        where TIdentity : notnull =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Collection is RootCollection<TKey, TIdentity, TState> root
                    ? CollectionSelection<TKey>.Create(
                        transaction: transaction,
                        source: new RootSelectionSource<TKey, TIdentity, TState>(root),
                        keyEqualityComparer: root.KeyEqualityComparer,
                        initialSelection: state.InitialSelection,
                        selectionsStreams: state.SelectionsStreams)
                    : CollectionSelection<TKey>.Create(
                        transaction: transaction,
                        source: new ViewSelectionSource<TKey, TIdentity, TState>(state.Collection),
                        keyEqualityComparer: state.Collection.Root.KeyEqualityComparer,
                        initialSelection: state.InitialSelection,
                        selectionsStreams: state.SelectionsStreams),
            state: (
                Collection: collection,
                // A copy, as each request keeps one. The first read of the selection comes after the call.
                InitialSelection: initialSelection.ToArray(),
                SelectionsStreams: selectionsStreams));

    /// <summary>The selected items of a collection, as a view in the order of the collection.</summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="upstream">
    ///     The collection of the items. It can be a different one from the collection of
    ///     the selection.
    /// </param>
    /// <param name="selection">The selected keys.</param>
    /// <exception cref="ArgumentException">
    ///     The collection and the selection compare keys with different comparers.
    /// </exception>
    internal static ReactiveCollection<TKey, TIdentity, TState> SelectedImpl<TKey, TIdentity, TState>(
        ReactiveCollection<TKey, TIdentity, TState> upstream,
        MultipleSelection<TKey> selection)
        where TKey : notnull
        where TIdentity : notnull
    {
        if (!upstream.Root.KeyEqualityComparer.Equals(selection.EqualityComparer))
        {
            throw new ArgumentException(
                message: "The collection and the selection compare their keys with different equality comparers. Thus, they do "
                + "not agree on which keys are one key. Give the two the same comparer.",
                paramName: nameof(selection));
        }

        return TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                CreateSelectedView(transaction: transaction, upstream: state.Upstream, selection: state.Selection),
            state: (Upstream: upstream, Selection: selection));
    }

    private static ReactiveCollection<TKey, TIdentity, TState> CreateSelectedView<TKey, TIdentity, TState>(
        TransactionInternal transaction,
        ReactiveCollection<TKey, TIdentity, TState> upstream,
        MultipleSelection<TKey> selection)
        where TKey : notnull
        where TIdentity : notnull
    {
        (Cell<OrderedKeys<TKey, TIdentity, TState>> keysCell,
            Stream<CollectionViewChange<TKey, TIdentity, TState>> resultsStream) =
            LoopedCell<OrderedKeys<TKey, TIdentity, TState>>.WithCapturesImpl(
                transaction: transaction,
                state: (Upstream: upstream, Selection: selection),
                f: static (stateLoopCell, state) =>
                {
                    (ReactiveCollection<TKey, TIdentity, TState> upstream, MultipleSelection<TKey> selection) = state;
                    Func<TIdentity, TKey> keySelector = upstream.Root.KeySelector;

                    // The store and not the snapshot of the stage above, as in BuildStage.
                    Cell<CollectionSnapshot<TKey, TIdentity, TState>> storeSnapshotCell = upstream.Root.SnapshotCell;

                    Stream<CollectionViewChange<TKey, TIdentity, TState>> resultsStream =
                        upstream.KeyChangesStream
                            .MergeMaybesImpl(
                                secondStream: selection.ChangesStream,
                                f: static (change, selectionChange) => (Change: change, SelectionChange: selectionChange))
                            .SnapshotImpl(
                                firstBehavior: stateLoopCell,
                                secondBehavior: upstream.CurrentKeysCell,
                                thirdBehavior: storeSnapshotCell,
                                fourthBehavior: selection.SelectedCell,
                                f: (input, state, upstreamKeysBefore, snapshotBefore, selectedBefore) =>
                                    ProcessSelected(
                                        keySelector: keySelector,
                                        change: input.Change.TryGetValue(
                                            out CollectionViewChange<TKey, TIdentity, TState> change)
                                            ? change
                                            : null,
                                        selectionChange: input.SelectionChange.TryGetValue(
                                            out SelectionChange<TKey> selectionChange)
                                            ? selectionChange
                                            : null,
                                        state: state,
                                        upstreamKeysBefore: upstreamKeysBefore,
                                        snapshotBefore: snapshotBefore,
                                        selectedBefore: selectedBefore))
                            .FilterSomeInternal();

                    Cell<OrderedKeys<TKey, TIdentity, TState>> keysCell =
                        resultsStream
                            .MapImpl(static result => result.Keys)
                            .HoldLazyImpl(
                                LazySampleInternal.LiftImpl(
                                    sample1: selection.SelectedCell.SampleLazyImpl(),
                                    sample2: upstream.CurrentKeysCell.SampleLazyImpl(),
                                    sample3: storeSnapshotCell.SampleLazyImpl(),
                                    f: static (selected, upstreamKeys, snapshot) =>
                                        RebuildSelected(
                                            selected: selected,
                                            upstreamKeys: upstreamKeys,
                                            snapshot: snapshot)));

                    return (Cell: keysCell, Captures: resultsStream);
                });

        return new ViewStage<TKey, TIdentity, TState>(
            source: upstream,
            keysCell: PublishedKeys(resultsStream: resultsStream, stateKeysBehavior: keysCell),
            currentKeysCell: keysCell,
            snapshotCell: () =>
                TransactionInternal.Apply(
                    code: static (_, _, state) =>
                        state.Upstream.SnapshotCell.LiftImpl(
                            secondCell: state.KeysCell,
                            f: static (snapshot, keys) => snapshot.ScopedTo(keys)),
                    state: (Upstream: upstream, KeysCell: keysCell)),
            keyChangesStream: ToChangesStream(resultsStream));
    }

    /// <summary>
    ///     The selected keys that the upstream has. The cost is in proportion to the
    ///     selected keys, and not to the upstream.
    /// </summary>
    private static OrderedKeys<TKey, TIdentity, TState> RebuildSelected<TKey, TIdentity, TState>(
        IEnumerable<TKey> selected,
        OrderedKeys<TKey, TIdentity, TState> upstreamKeys,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
        where TKey : notnull
        where TIdentity : notnull
    {
        List<TKey> keys = [];

        foreach (TKey selectedKey in selected)
        {
            if (upstreamKeys.TryGetKey(named: selectedKey, key: out TKey key))
            {
                keys.Add(key);
            }
        }

        return FileAll(order: upstreamKeys.Order, keys: keys, snapshot: snapshot);
    }

    /// <summary>
    ///     The change of the view of the selected items. The view is a filter with the
    ///     predicate "is selected".
    /// </summary>
    /// <remarks>
    ///     A filter tests an item again at an update of it. Thus, a key that enters or
    ///     leaves the selection goes to the filter as an update.
    /// </remarks>
    private static MaybeInternal<CollectionViewChange<TKey, TIdentity, TState>> ProcessSelected<TKey, TIdentity, TState>(
        Func<TIdentity, TKey> keySelector,
        CollectionViewChange<TKey, TIdentity, TState>? change,
        SelectionChange<TKey>? selectionChange,
        OrderedKeys<TKey, TIdentity, TState> state,
        OrderedKeys<TKey, TIdentity, TState> upstreamKeysBefore,
        CollectionSnapshot<TKey, TIdentity, TState> snapshotBefore,
        SelectedValues<TKey> selectedBefore)
        where TKey : notnull
        where TIdentity : notnull
    {
        SelectedValues<TKey> selected = selectionChange?.After ?? selectedBefore;
        OrderedKeys<TKey, TIdentity, TState> upstreamKeys = change?.Keys ?? upstreamKeysBefore;
        CollectionSnapshot<TKey, TIdentity, TState> snapshot = change?.After ?? snapshotBefore.ScopedTo(upstreamKeysBefore);

        if (selectionChange is null && change is { IsReset: true, ReordersOnly: true })
        {
            return CreateReset(keys: ReorderFilter(state: state, change: change), reordersOnly: true);
        }

        // The filter can refuse a change with too many operations. Such a change of the selection does not go there.
        if (change is { IsReset: true }
            || selectionChange?.ChangedValues.Count > GetMaxNumberOfOperations(state.Count))
        {
            return Rebuild();
        }

        List<ViewOperation<TKey>> operations = SelectedOperations();

        if (operations.Count == 0)
        {
            return MaybeInternal<CollectionViewChange<TKey, TIdentity, TState>>.None;
        }

        MaybeInternal<StageOutcome<TKey, TIdentity, TState>> outcome =
            ProcessFilter(
                predicate: (identity, _) => selected.Contains(keySelector(identity)),
                state: state,
                change: new CollectionViewChange<TKey, TIdentity, TState>(
                    before: change?.Before ?? snapshot,
                    after: snapshot,
                    keys: upstreamKeys,
                    operations: operations,
                    isReset: false,
                    movesKeys: change?.MovesKeys ?? false,
                    changesMembership: change?.ChangesMembership ?? false,
                    reordersOnly: false,
                    edit: change?.Edit));

        return outcome.TryGetValue(out StageOutcome<TKey, TIdentity, TState> stageOutcome)
            ? MaybeInternal.Some(
                new CollectionViewChange<TKey, TIdentity, TState>(
                    before: snapshotBefore.ScopedTo(state),
                    after: snapshot.ScopedTo(stageOutcome.Keys),
                    keys: stageOutcome.Keys,
                    operations: stageOutcome.Operations,
                    isReset: false,
                    movesKeys: stageOutcome.MovesKeys,
                    changesMembership: stageOutcome.ChangesMembership,
                    reordersOnly: false,
                    edit: change?.Edit))
            : Rebuild();

        // The operations of the upstream that name a selected item, or an item that this view has. Then, an update for each
        // key of the selection change that none of them names.
        List<ViewOperation<TKey>> SelectedOperations()
        {
            List<ViewOperation<TKey>> found = [];

            if (change is not null)
            {
                // ReSharper disable once LoopCanBeConvertedToQuery - A query allocates an iterator and a closure at each change.
                foreach (ViewOperation<TKey> operation in change.Operations)
                {
                    if (selected.Contains(operation.Key) || state.Contains(operation.Key))
                    {
                        found.Add(operation);
                    }
                }
            }

            if (selectionChange is null)
            {
                return found;
            }

            HashSet<TKey> named =
            [
                with(comparer: snapshot.IdentitiesImpl.KeyComparer),
                .. found.Select(static operation => operation.Key),
            ];

            // ReSharper disable once LoopCanBeConvertedToQuery - The same cause.
            foreach (TKey key in selectionChange.ChangedValues)
            {
                int index = named.Contains(key) ? -1 : upstreamKeys.IndexOfInternal(key);

                if (index >= 0)
                {
                    found.Add(new ViewUpdate<TKey>(key: upstreamKeys[index], index: index));
                }
            }

            return found;
        }

        MaybeInternal<CollectionViewChange<TKey, TIdentity, TState>> Rebuild() =>
            CreateReset(
                keys: RebuildSelected(selected: selected, upstreamKeys: upstreamKeys, snapshot: snapshot),
                reordersOnly: false);

        MaybeInternal<CollectionViewChange<TKey, TIdentity, TState>> CreateReset(
            OrderedKeys<TKey, TIdentity, TState> keys,
            bool reordersOnly) =>
            MaybeInternal.Some(
                new CollectionViewChange<TKey, TIdentity, TState>(
                    before: snapshotBefore.ScopedTo(state),
                    after: snapshot.ScopedTo(keys),
                    keys: keys,
                    operations: [],
                    isReset: true,
                    movesKeys: true,
                    changesMembership: !reordersOnly,
                    reordersOnly: reordersOnly,
                    edit: change?.Edit));
    }

    #endregion

    private delegate OrderedKeys<TKey, TIdentity, TState> Rebuild<in TCriteria, TKey, TIdentity, TState>(
        TCriteria criteria,
        OrderedKeys<TKey, TIdentity, TState> upstreamKeys,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
        where TKey : notnull
        where TIdentity : notnull;

    private delegate CollectionViewChange<TKey, TIdentity, TState> ProcessNewCriteria<
        in TCriteria, TKey, TIdentity, TState>(
        Func<StageOutcome<TKey, TIdentity, TState>, CollectionViewChange<TKey, TIdentity, TState>>
            createResultFromStageOutcome,
        Func<CollectionViewChange<TKey, TIdentity, TState>> createResultFromRebuild,
        Func<OrderedKeys<TKey, TIdentity, TState>, CollectionViewChange<TKey, TIdentity, TState>>
            createResultForReorder,
        TCriteria criteria,
        OrderedKeys<TKey, TIdentity, TState> upstreamKeys,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot,
        OrderedKeys<TKey, TIdentity, TState> state)
        where TKey : notnull
        where TIdentity : notnull;

    /// <summary>
    ///     The keys of a stage after a reset from the stage above, in a transaction
    ///     that edited no item, or null for a new build.
    /// </summary>
    /// <param name="state">The current content of the stage.</param>
    /// <param name="members">The keys of the stage above after the reset.</param>
    /// <param name="snapshot">The store after the transaction.</param>
    private delegate OrderedKeys<TKey, TIdentity, TState>? Rebase<TKey, TIdentity, TState>(
        OrderedKeys<TKey, TIdentity, TState> state,
        OrderedKeys<TKey, TIdentity, TState> members,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
        where TKey : notnull
        where TIdentity : notnull;

    /// <summary>True when a transaction edited no item of the store.</summary>
    /// <remarks>
    ///     The collection makes a new identity map at a structural edit and a new
    ///     state map at each edit of a state. It keeps each map when an edit does not
    ///     change it. Thus, the same two maps before and after mean the same items
    ///     with the same states.
    /// </remarks>
    private static bool EditsNoItem<TKey, TIdentity, TState>(
        CollectionSnapshot<TKey, TIdentity, TState> before,
        CollectionSnapshot<TKey, TIdentity, TState> after)
        where TKey : notnull
        where TIdentity : notnull =>
        ReferenceEquals(objA: before.IdentitiesImpl, objB: after.IdentitiesImpl)
        && ReferenceEquals(objA: before.StatesImpl, objB: after.StatesImpl);

    /// <summary>
    ///     The keys of a stage after the stage above it changed its order and nothing
    ///     else changed. This applies to a stage that can answer with no new build.
    /// </summary>
    /// <param name="state">The current content of the stage.</param>
    /// <param name="change">
    ///     The change of order. Its keys are the keys of the stage
    ///     above, in the new order.
    /// </param>
    private delegate OrderedKeys<TKey, TIdentity, TState> Reorder<TKey, TIdentity, TState>(
        OrderedKeys<TKey, TIdentity, TState> state,
        CollectionViewChange<TKey, TIdentity, TState> change)
        where TKey : notnull
        where TIdentity : notnull;

    private delegate MaybeInternal<StageOutcome<TKey, TIdentity, TState>>
        Process<in TCriteria, TKey, TIdentity, TState>(
            TCriteria criteria,
            OrderedKeys<TKey, TIdentity, TState> state,
            CollectionViewChange<TKey, TIdentity, TState> change)
        where TKey : notnull
        where TIdentity : notnull;

    #region Root

    private static OrderedKeys<TKey, TIdentity, TState> RebuildRoot<TKey, TIdentity, TState>(
        KeyOrder<TKey, TIdentity, TState> order,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
        where TKey : notnull
        where TIdentity : notnull =>
        FileAll(order: order, keys: snapshot.Identities.Keys, snapshot: snapshot);

    private static MaybeInternal<CollectionViewChange<TKey, TIdentity, TState>> ProcessRoot<TKey, TIdentity, TState>(
        ItemChange<TKey, TIdentity, TState> change,
        OrderedKeys<TKey, TIdentity, TState> state)
        where TKey : notnull
        where TIdentity : notnull
    {
        int maxNumberOfOperations = GetMaxNumberOfOperations(state.Count);

        // Only an operation that adds a key to the order, or removes a key from it, counts. The
        // root uses the order of arrival, and no update can move a key in that order. Thus, an
        // update costs the root one lookup, and each stage below counts its own cost.
        if (change.Added.Count + change.Removed.Count > maxNumberOfOperations)
        {
            return MaybeInternal<CollectionViewChange<TKey, TIdentity, TState>>.None;
        }

        OrderedKeys<TKey, TIdentity, TState> keys = state;
        List<ViewOperation<TKey>> operations = [];
        bool movesKeys = false;
        bool changesMembership = false;

        foreach (TKey key in change.Removed)
        {
            int index = keys.IndexOfInternal(key);

            if (index >= 0)
            {
                operations.Add(new ViewRemove<TKey>(key: key, index: index));
                movesKeys = true;
                changesMembership = true;
                keys = keys.Remove(key);
            }
        }

        foreach (TKey key in change.NewStates.Keys)
        {
            if (change.WasAdded(key))
            {
                // An add of a key that is here now is a replacement of an item in one edit: a
                // removal and then an add. The key is a new arrival and goes to the end. Thus, this
                // code reports a removal at its previous position before it reports an add at its
                // new position. With only an add, a list that binds to this counts the key two
                // times.
                int replaced = keys.IndexOfInternal(key);

                if (replaced >= 0)
                {
                    // The removal names the key that leaves, in the spelling that a consumer got
                    // with its insert. A comparer that ignores case lets the add use a different
                    // spelling, and the new item keeps the spelling of the add.
                    operations.Add(new ViewRemove<TKey>(key: keys[replaced], index: replaced));
                    keys = keys.Remove(key);
                }

                keys = keys.Add(key: key, snapshot: change.After);

                int index = keys.IndexOfInternal(key);

                operations.Add(new ViewInsert<TKey>(key: key, index: index));
                movesKeys = true;
                changesMembership = true;
            }
            else
            {
                // The root uses the order of arrival, and an update is not an arrival, thus an
                // update moves no key here. This code must report it, because a stage below can
                // sort or filter on the state that changed.
                int index = keys.IndexOfInternal(key);

                if (index >= 0)
                {
                    operations.Add(new ViewUpdate<TKey>(key: key, index: index));
                }
            }
        }

        return MaybeInternal<CollectionViewChange<TKey, TIdentity, TState>>.Some(
            new CollectionViewChange<TKey, TIdentity, TState>(
                keys: keys,
                operations: operations,
                isReset: false,
                before: change.Before,
                after: change.After,
                movesKeys: movesKeys,
                changesMembership: changesMembership,
                reordersOnly: false,
                edit: change));
    }

    #endregion

    #region Filter

    private static OrderedKeys<TKey, TIdentity, TState> RebuildFilter<TKey, TIdentity, TState>(
        Func<TIdentity, TState, bool> predicate,
        OrderedKeys<TKey, TIdentity, TState> upstreamKeys,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
        where TKey : notnull
        where TIdentity : notnull =>
        // The set of the upstream gives the keys in its order, thus this stage sorts as its upstream
        // sorts and does not know that order. See OrderedKeys.Keep.
        upstreamKeys.Keep(keeps: key => Passes(key: key, predicate: predicate, snapshot: snapshot), snapshot: snapshot);

    private static OrderedKeys<TKey, TIdentity, TState> RebuildFilterByIdentity<TKey, TIdentity, TState>(
        Func<TIdentity, bool> predicate,
        OrderedKeys<TKey, TIdentity, TState> upstreamKeys,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
        where TKey : notnull
        where TIdentity : notnull =>
        upstreamKeys.Keep(
            keeps: key => PassesByIdentity(key: key, predicate: predicate, snapshot: snapshot),
            snapshot: snapshot);

    /// <summary>The members of a filter, in the new order of its upstream.</summary>
    /// <remarks>
    ///     No value that the predicate reads changed, thus the members do not change.
    ///     This code puts them in the new order, and does not read the full upstream
    ///     and test each item again. When the order is the order that the stage holds,
    ///     which occurs for a change of order from above a stage that kept its own
    ///     order, the members are in that order. When the new order is the order of
    ///     the members in the opposite direction, a view reads the members from their
    ///     end, and no key gets a new entry. See ReversedKeys.
    /// </remarks>
    private static OrderedKeys<TKey, TIdentity, TState> ReorderFilter<TKey, TIdentity, TState>(
        OrderedKeys<TKey, TIdentity, TState> state,
        CollectionViewChange<TKey, TIdentity, TState> change)
        where TKey : notnull
        where TIdentity : notnull
    {
        if (ReferenceEquals(objA: state.Order, objB: change.Keys.Order))
        {
            return state;
        }

        return change.Keys.Order.TryReverse(keys: state, reversedKeys: out OrderedKeys<TKey, TIdentity, TState>? reversedKeys)
            ? reversedKeys
            : FileAll(order: change.Keys.Order, keys: state, snapshot: change.After);
    }

    private static CollectionViewChange<TKey, TIdentity, TState> ProcessFilterNewCriteria<TKey, TIdentity, TState>(
        Func<StageOutcome<TKey, TIdentity, TState>, CollectionViewChange<TKey, TIdentity, TState>>
            createResultFromStageOutcome,
        Func<CollectionViewChange<TKey, TIdentity, TState>> createResultFromRebuild,
        Func<OrderedKeys<TKey, TIdentity, TState>, CollectionViewChange<TKey, TIdentity, TState>>
            createResultForReorder,
        Func<TIdentity, TState, bool> predicate,
        OrderedKeys<TKey, TIdentity, TState> upstreamKeys,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot,
        OrderedKeys<TKey, TIdentity, TState> state)
        where TKey : notnull
        where TIdentity : notnull
    {
        int maxNumberOfOperations = GetMaxNumberOfOperations(state.Count);
        List<TKey>? changedKeys = null;

        // This pass edits nothing. A change over the limit builds the stage again, and each
        // edit before that build is work with no result.
        // ReSharper disable once LoopCanBePartlyConvertedToQuery - A query allocates an iterator
        // and a closure at each change of criteria, and it calls a delegate for each key.
        foreach (TKey key in upstreamKeys)
        {
            if (Passes(key: key, predicate: predicate, snapshot: snapshot) == state.Contains(key))
            {
                continue;
            }

            changedKeys ??= [];

            if (changedKeys.Count == maxNumberOfOperations)
            {
                return createResultFromRebuild();
            }

            changedKeys.Add(key);
        }

        return createResultFromStageOutcome(ChangeSides(state: state, changedKeys: changedKeys, snapshot: snapshot));
    }

    private static CollectionViewChange<TKey, TIdentity, TState> ProcessFilterByIdentityNewCriteria<
        TKey, TIdentity, TState>(
        Func<StageOutcome<TKey, TIdentity, TState>, CollectionViewChange<TKey, TIdentity, TState>>
            createResultFromStageOutcome,
        Func<CollectionViewChange<TKey, TIdentity, TState>> createResultFromRebuild,
        Func<OrderedKeys<TKey, TIdentity, TState>, CollectionViewChange<TKey, TIdentity, TState>>
            createResultForReorder,
        Func<TIdentity, bool> predicate,
        OrderedKeys<TKey, TIdentity, TState> upstreamKeys,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot,
        OrderedKeys<TKey, TIdentity, TState> state)
        where TKey : notnull
        where TIdentity : notnull
    {
        int maxNumberOfOperations = GetMaxNumberOfOperations(state.Count);
        List<TKey>? changedKeys = null;

        // This pass edits nothing. A change over the limit builds the stage again, and each
        // edit before that build is work with no result.
        // ReSharper disable once LoopCanBePartlyConvertedToQuery - A query allocates an iterator
        // and a closure at each change of criteria, and it calls a delegate for each key.
        foreach (TKey key in upstreamKeys)
        {
            if (PassesByIdentity(key: key, predicate: predicate, snapshot: snapshot) == state.Contains(key))
            {
                continue;
            }

            changedKeys ??= [];

            if (changedKeys.Count == maxNumberOfOperations)
            {
                return createResultFromRebuild();
            }

            changedKeys.Add(key);
        }

        return createResultFromStageOutcome(ChangeSides(state: state, changedKeys: changedKeys, snapshot: snapshot));
    }

    /// <summary>
    ///     Moves each of <paramref name="changedKeys" /> to its other side: out of the
    ///     set when the set holds the key, and into the set when it does not.
    /// </summary>
    /// <param name="state">The keys of the filter before the new criteria.</param>
    /// <param name="changedKeys">
    ///     The keys whose test with the new criteria disagrees with the set, in the
    ///     order of the stage above. It is null when no key changed sides.
    /// </param>
    /// <param name="snapshot">The collection that gives the sort value of a key that enters.</param>
    /// <returns>The new keys, with one operation for each key, in the sequence of the edits.</returns>
    /// <remarks>
    ///     The position in each operation is the position of the key at that point
    ///     in the sequence. Thus, a consumer that applies the operations in turn gets
    ///     the new keys. Each edit writes paths through the trees of the set again.
    ///     Thus, the caller counts the keys first, and does not call this for a
    ///     change over its limit.
    /// </remarks>
    private static StageOutcome<TKey, TIdentity, TState> ChangeSides<TKey, TIdentity, TState>(
        OrderedKeys<TKey, TIdentity, TState> state,
        List<TKey>? changedKeys,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
        where TKey : notnull
        where TIdentity : notnull
    {
        if (changedKeys is null)
        {
            return new StageOutcome<TKey, TIdentity, TState>(
                keys: state,
                operations: [],
                movesKeys: false,
                changesMembership: false);
        }

        OrderedKeys<TKey, TIdentity, TState> keys = state;
        List<ViewOperation<TKey>> operations = new(changedKeys.Count);

        foreach (TKey key in changedKeys)
        {
            int index = keys.IndexOfInternal(key);

            if (index < 0)
            {
                keys = keys.Add(key: key, snapshot: snapshot);
                operations.Add(new ViewInsert<TKey>(key: key, index: keys.IndexOfInternal(key)));
            }
            else
            {
                operations.Add(new ViewRemove<TKey>(key: key, index: index));
                keys = keys.Remove(key);
            }
        }

        return new StageOutcome<TKey, TIdentity, TState>(
            keys: keys,
            operations: operations,
            movesKeys: true,
            changesMembership: true);
    }

    private static MaybeInternal<StageOutcome<TKey, TIdentity, TState>> ProcessFilter<TKey, TIdentity, TState>(
        Func<TIdentity, TState, bool> predicate,
        OrderedKeys<TKey, TIdentity, TState> state,
        CollectionViewChange<TKey, TIdentity, TState> change)
        where TKey : notnull
        where TIdentity : notnull
    {
        int maxNumberOfOperations = GetMaxNumberOfOperations(state.Count);
        int numberOfOperations = 0;

        // In an order that reads no state, a sort is one lookup and one update, and the limit does
        // not count those. See GetMaxNumberOfOperations.
        bool refilingCostsWork = state.Order.DependsOnState;

        OrderedKeys<TKey, TIdentity, TState> keys = state;
        List<ViewOperation<TKey>> operations = [];
        bool movesKeys = false;
        bool changesMembership = false;

        foreach (ViewOperation<TKey> operation in change.Operations)
        {
            switch (operation)
            {
                case ViewInsert<TKey> insert:
                    if (Include(key: insert.Key, alreadyPassed: false))
                    {
                        if (!OperationAddedWasValid(
                                numberOfOperations: ref numberOfOperations,
                                maxNumberOfOperations: maxNumberOfOperations))
                        {
                            return MaybeInternal<StageOutcome<TKey, TIdentity, TState>>.None;
                        }
                    }

                    break;

                case ViewRemove<TKey> remove:
                    if (Exclude(remove.Key))
                    {
                        if (!OperationAddedWasValid(
                                numberOfOperations: ref numberOfOperations,
                                maxNumberOfOperations: maxNumberOfOperations))
                        {
                            return MaybeInternal<StageOutcome<TKey, TIdentity, TState>>.None;
                        }
                    }

                    break;

                case ViewUpdate<TKey> update:
                    if (Refresh(update.Key))
                    {
                        if (!OperationAddedWasValid(
                                numberOfOperations: ref numberOfOperations,
                                maxNumberOfOperations: maxNumberOfOperations))
                        {
                            return MaybeInternal<StageOutcome<TKey, TIdentity, TState>>.None;
                        }
                    }

                    break;

                case ViewMove<TKey> move:
                    if (Refresh(move.Key))
                    {
                        if (!OperationAddedWasValid(
                                numberOfOperations: ref numberOfOperations,
                                maxNumberOfOperations: maxNumberOfOperations))
                        {
                            return MaybeInternal<StageOutcome<TKey, TIdentity, TState>>.None;
                        }
                    }

                    break;

                default:
                    throw new InvalidOperationException("Unhandled operation type: " + operation.GetType().FullName);
            }
        }

        return MaybeInternal.Some(
            new StageOutcome<TKey, TIdentity, TState>(
                keys: keys,
                operations: operations,
                movesKeys: movesKeys,
                changesMembership: changesMembership));

        bool Include(TKey key, bool alreadyPassed)
        {
            if (!alreadyPassed && !Passes(key: key, predicate: predicate, snapshot: change.After))
            {
                return false;
            }

            keys = keys.Add(key: key, snapshot: change.After);

            int index = keys.IndexOfInternal(key);

            operations.Add(new ViewInsert<TKey>(key: key, index: index));
            movesKeys = true;
            changesMembership = true;

            return true;
        }

        bool Exclude(TKey key)
        {
            int index = keys.IndexOfInternal(key);

            // A missing key is not an error here. A removal from above names each key that leaves
            // the stage above, with the keys that this filter never accepted.
            if (index >= 0)
            {
                operations.Add(new ViewRemove<TKey>(key: key, index: index));
                movesKeys = true;
                changesMembership = true;
                keys = keys.Remove(key);

                return true;
            }

            return false;
        }

        // True when the update or the move cost this stage work that its limit counts.
        bool Refresh(TKey key)
        {
            bool was = keys.Contains(key);
            bool now = Passes(key: key, predicate: predicate, snapshot: change.After);

            if (was)
            {
                if (now)
                {
                    if (Refile(keys: ref keys, operations: operations, key: key, snapshot: change.After))
                    {
                        movesKeys = true;
                    }

                    return refilingCostsWork;
                }

                // The stage holds the key, thus Exclude removes it, sets the two flags, and returns true.
                return Exclude(key);
            }

            // The predicate passed, thus Include adds the key, sets the two flags, and returns true.
            return now && Include(key: key, alreadyPassed: true);
        }
    }

    /// <summary>
    ///     The operation of a filter on the identity only. At an update, and at a
    ///     move, it sorts a key that it holds again and never tests a key again.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         An update and a move give a new state and nothing else, thus the two
    ///         cannot move a key into this filter or out of it. The predicate test on
    ///         the usual path calculates a known answer, and one lookup with no result
    ///         answers for a key that this stage does not hold.
    ///     </para>
    ///     <para>
    ///         An update can move a key in the filter. This stage keeps the order of
    ///         its upstream collection. When that order reads the state, a state edit
    ///         changes the sort value of a key that the stage holds, and the upstream
    ///         can report that as a move or not. A value can change and not move the
    ///         key across a second key, and the next arrival then sorts against an
    ///         incorrect value. Thus, this code sorts a key that it holds again, and
    ///         reports the positions of this stage. In an order that reads no state,
    ///         that sort is one lookup and one update, which is the only operation
    ///         here.
    ///     </para>
    /// </remarks>
    private static MaybeInternal<StageOutcome<TKey, TIdentity, TState>>
        ProcessFilterByIdentity<TKey, TIdentity, TState>(
            Func<TIdentity, bool> predicate,
            OrderedKeys<TKey, TIdentity, TState> state,
            CollectionViewChange<TKey, TIdentity, TState> change)
        where TKey : notnull
        where TIdentity : notnull
    {
        int maxNumberOfOperations = GetMaxNumberOfOperations(state.Count);
        int numberOfOperations = 0;

        // This is the same as the usual filter. A sort in an order that reads no state does not
        // count.
        bool refilingCostsWork = state.Order.DependsOnState;

        OrderedKeys<TKey, TIdentity, TState> keys = state;
        List<ViewOperation<TKey>> operations = [];
        bool movesKeys = false;
        bool changesMembership = false;

        foreach (ViewOperation<TKey> operation in change.Operations)
        {
            switch (operation)
            {
                case ViewInsert<TKey> insert:
                {
                    if (!PassesByIdentity(key: insert.Key, predicate: predicate, snapshot: change.After))
                    {
                        break;
                    }

                    keys = keys.Add(key: insert.Key, snapshot: change.After);

                    int inserted = keys.IndexOfInternal(insert.Key);

                    operations.Add(new ViewInsert<TKey>(key: insert.Key, index: inserted));
                    movesKeys = true;
                    changesMembership = true;

                    if (!OperationAddedWasValid(
                            numberOfOperations: ref numberOfOperations,
                            maxNumberOfOperations: maxNumberOfOperations))
                    {
                        return MaybeInternal<StageOutcome<TKey, TIdentity, TState>>.None;
                    }

                    break;
                }

                case ViewRemove<TKey> remove:
                {
                    int removed = keys.IndexOfInternal(remove.Key);

                    if (removed >= 0)
                    {
                        operations.Add(new ViewRemove<TKey>(key: remove.Key, index: removed));
                        movesKeys = true;
                        changesMembership = true;

                        if (!OperationAddedWasValid(
                                numberOfOperations: ref numberOfOperations,
                                maxNumberOfOperations: maxNumberOfOperations))
                        {
                            return MaybeInternal<StageOutcome<TKey, TIdentity, TState>>.None;
                        }

                        keys = keys.Remove(remove.Key);
                    }

                    break;
                }

                case ViewUpdate<TKey> update:
                {
                    if (Refresh(update.Key))
                    {
                        if (!OperationAddedWasValid(
                                numberOfOperations: ref numberOfOperations,
                                maxNumberOfOperations: maxNumberOfOperations))
                        {
                            return MaybeInternal<StageOutcome<TKey, TIdentity, TState>>.None;
                        }
                    }

                    break;
                }

                case ViewMove<TKey> move:
                {
                    if (Refresh(move.Key))
                    {
                        if (!OperationAddedWasValid(
                                numberOfOperations: ref numberOfOperations,
                                maxNumberOfOperations: maxNumberOfOperations))
                        {
                            return MaybeInternal<StageOutcome<TKey, TIdentity, TState>>.None;
                        }
                    }

                    break;
                }

                default:
                    throw new InvalidOperationException("Unhandled operation type: " + operation.GetType().FullName);
            }
        }

        return MaybeInternal.Some(
            new StageOutcome<TKey, TIdentity, TState>(
                keys: keys,
                operations: operations,
                movesKeys: movesKeys,
                changesMembership: changesMembership));

        // True when the update or the move cost this stage work that its limit counts.
        bool Refresh(TKey key)
        {
            if (!keys.Contains(key))
            {
                return false;
            }

            if (Refile(keys: ref keys, operations: operations, key: key, snapshot: change.After))
            {
                movesKeys = true;
            }

            return refilingCostsWork;
        }
    }

    #endregion

    #region Sort

    private static OrderedKeys<TKey, TIdentity, TState> RebuildSort<TKey, TIdentity, TState>(
        KeyOrder<TKey, TIdentity, TState> order,
        IEnumerable<TKey> upstreamKeys,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
        where TKey : notnull
        where TIdentity : notnull =>
        FileAll(order: order, keys: upstreamKeys, snapshot: snapshot);

    /// <summary>The report of a sort stage at a new order, when nothing else changed.</summary>
    /// <remarks>
    ///     It is a reset, or nothing for an order equivalent to the order that the
    ///     stage holds. It is never a set of operations. A second use of the sort
    ///     values that the stage holds, for an order in the opposite direction,
    ///     prevents a new sort value for each key. It does not prevent the report of a
    ///     reset. See
    ///     <see
    ///         cref="SortByImpl{TKey,TIdentity,TState}(ReactiveCollection{TKey,TIdentity,TState},Cell{KeyOrder{TKey,TIdentity,TState}})" />
    ///     for why a change of order cannot be reported as moves.
    /// </remarks>
    private static CollectionViewChange<TKey, TIdentity, TState> ProcessSortNewCriteria<TKey, TIdentity, TState>(
        Func<StageOutcome<TKey, TIdentity, TState>, CollectionViewChange<TKey, TIdentity, TState>>
            createResultFromStageOutcome,
        Func<CollectionViewChange<TKey, TIdentity, TState>> createResultFromRebuild,
        Func<OrderedKeys<TKey, TIdentity, TState>, CollectionViewChange<TKey, TIdentity, TState>>
            createResultForReorder,
        KeyOrder<TKey, TIdentity, TState> order,
        OrderedKeys<TKey, TIdentity, TState> upstreamKeys,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot,
        OrderedKeys<TKey, TIdentity, TState> state)
        where TKey : notnull
        where TIdentity : notnull
    {
        if (order.IsEquivalentTo(state.Order))
        {
            return new CollectionViewChange<TKey, TIdentity, TState>(
                keys: state,
                operations: [],
                before: snapshot,
                after: snapshot,
                movesKeys: false,
                changesMembership: false,
                isReset: false,
                reordersOnly: false,
                edit: null);
        }

        // This code runs only when the order is the one change that came to this stage in the
        // transaction. Thus, the stage holds the keys that it held, with their values, and each
        // answer is a change of order.
        return createResultForReorder(
            order.TryReverse(keys: state, reversedKeys: out OrderedKeys<TKey, TIdentity, TState>? reversedKeys)
                ? reversedKeys
                : RebuildSort(order: order, upstreamKeys: upstreamKeys, snapshot: snapshot));
    }

    private static MaybeInternal<StageOutcome<TKey, TIdentity, TState>> ProcessSort<TKey, TIdentity, TState>(
        OrderedKeys<TKey, TIdentity, TState> state,
        CollectionViewChange<TKey, TIdentity, TState> change)
        where TKey : notnull
        where TIdentity : notnull
    {
        OrderedKeys<TKey, TIdentity, TState> keys = state;
        List<ViewOperation<TKey>> operations = [];
        bool movesKeys = false;
        bool changesMembership = false;

        int maxNumberOfOperations = GetMaxNumberOfOperations(state.Count);
        int numberOfOperations = 0;

        // A sort in an order that reads no state does not count. See GetMaxNumberOfOperations.
        bool refilingCostsWork = state.Order.DependsOnState;

        // A sort holds each key of the stage above it, thus each operation names a key that the
        // sort holds. In an order that reads the state, each one of those operations costs work.
        // Thus, this code knows before the work if the change is above the limit, and does not know
        // it after the work at the limit. A new build discards that work.
        if (refilingCostsWork && change.Operations.Count > maxNumberOfOperations)
        {
            return MaybeInternal<StageOutcome<TKey, TIdentity, TState>>.None;
        }

        foreach (ViewOperation<TKey> operation in change.Operations)
        {
            switch (operation)
            {
                case ViewInsert<TKey> insert:
                {
                    keys = keys.Add(key: insert.Key, snapshot: change.After);

                    int index = keys.IndexOfInternal(insert.Key);

                    operations.Add(new ViewInsert<TKey>(key: insert.Key, index: index));
                    movesKeys = true;
                    changesMembership = true;

                    if (!OperationAddedWasValid(
                            numberOfOperations: ref numberOfOperations,
                            maxNumberOfOperations: maxNumberOfOperations))
                    {
                        return MaybeInternal<StageOutcome<TKey, TIdentity, TState>>.None;
                    }

                    break;
                }

                case ViewRemove<TKey> remove:
                {
                    int index = keys.IndexOfInternal(remove.Key);

                    // This is the same as an update. A sort holds each key of its upstream, thus a
                    // key that it cannot find to remove is a defect above it.
                    if (index < 0)
                    {
                        throw new InvalidOperationException("A sort can only hear a remove for a key it holds.");
                    }

                    operations.Add(new ViewRemove<TKey>(key: remove.Key, index: index));
                    movesKeys = true;
                    changesMembership = true;

                    if (!OperationAddedWasValid(
                            numberOfOperations: ref numberOfOperations,
                            maxNumberOfOperations: maxNumberOfOperations))
                    {
                        return MaybeInternal<StageOutcome<TKey, TIdentity, TState>>.None;
                    }

                    keys = keys.Remove(remove.Key);

                    break;
                }

                case ViewUpdate<TKey> update:
                    if (Refile(keys: ref keys, operations: operations, key: update.Key, snapshot: change.After))
                    {
                        movesKeys = true;
                    }

                    if (refilingCostsWork
                        && !OperationAddedWasValid(
                            numberOfOperations: ref numberOfOperations,
                            maxNumberOfOperations: maxNumberOfOperations))
                    {
                        return MaybeInternal<StageOutcome<TKey, TIdentity, TState>>.None;
                    }

                    break;

                case ViewMove<TKey> move:
                    if (Refile(keys: ref keys, operations: operations, key: move.Key, snapshot: change.After))
                    {
                        movesKeys = true;
                    }

                    if (refilingCostsWork
                        && !OperationAddedWasValid(
                            numberOfOperations: ref numberOfOperations,
                            maxNumberOfOperations: maxNumberOfOperations))
                    {
                        return MaybeInternal<StageOutcome<TKey, TIdentity, TState>>.None;
                    }

                    break;

                default:
                    throw new InvalidOperationException("Unhandled operation type: " + operation.GetType().FullName);
            }
        }

        return MaybeInternal.Some(
            new StageOutcome<TKey, TIdentity, TState>(
                keys: keys,
                operations: operations,
                movesKeys: movesKeys,
                changesMembership: changesMembership));
    }

    #endregion

    #region Slice

    private static OrderedKeys<TKey, TIdentity, TState> RebuildSlice<TKey, TIdentity, TState>(
        OrderedKeys<TKey, TIdentity, TState> upstreamKeys,
        int offset,
        int limit)
        where TKey : notnull
        where TIdentity : notnull =>
        new RangeKeys<TKey, TIdentity, TState>(
            source: upstreamKeys,
            offset: offset,
            limit: limit);

    private static MaybeInternal<StageOutcome<TKey, TIdentity, TState>> ProcessSlice<TKey, TIdentity, TState>(
        (int Offset, int Limit) bounds,
        OrderedKeys<TKey, TIdentity, TState> state,
        CollectionViewChange<TKey, TIdentity, TState> change)
        where TKey : notnull
        where TIdentity : notnull
    {
        OrderedKeys<TKey, TIdentity, TState> keys =
            new RangeKeys<TKey, TIdentity, TState>(source: change.Keys, offset: bounds.Offset, limit: bounds.Limit);

        if (change.MovesKeys || change.ChangesMembership)
        {
            return CompareWindows(before: state, after: keys, change: change);
        }

        // No key moved above this stage, thus each key keeps its position in the window. A key that
        // stays in the window also needs its update, or a stage below this one does not learn about
        // the change to its state.
        List<ViewOperation<TKey>> operations = [];

        // This code uses an index and not an enumeration, because a foreach on the interface boxes an
        // enumerator.
        // ReSharper disable once ForCanBeConvertedToForeach
        for (int position = 0; position < change.Operations.Count; position++)
        {
            ViewOperation<TKey> operation = change.Operations[position];

            if (operation is not (ViewUpdate<TKey> or ViewMove<TKey>))
            {
                continue;
            }

            int index = keys.IndexOfInternal(operation.Key);

            if (index >= 0)
            {
                operations.Add(new ViewUpdate<TKey>(key: operation.Key, index: index));
            }
        }

        return MaybeInternal.Some(
            new StageOutcome<TKey, TIdentity, TState>(
                keys: keys,
                operations: operations,
                movesKeys: false,
                changesMembership: false));
    }

    /// <summary>
    ///     The operations of a window at a change above it that moves keys or
    ///     changes the members. They name only the keys that enter the window,
    ///     leave it, move in it, or have an update.
    /// </summary>
    /// <param name="before">The window before the change.</param>
    /// <param name="after">The window after the change.</param>
    /// <param name="change">The change of the stage above.</param>
    /// <returns>
    ///     The operations, or nothing when the change is too large for a list of
    ///     operations. The stage then builds again.
    /// </returns>
    /// <remarks>
    ///     <para>
    ///         A key that only shifts in the window gets no operation. The insert or
    ///         the removal before it already moves its position. A key that the
    ///         stage above moves, and that stays in the window, gets a move in the
    ///         positions of the window. When the move does not change its position
    ///         at that point in the sequence, it gets an update. A key that the
    ///         stage above inserts again, and that stays in the window, gets a
    ///         removal and an insert, as above. Each other key gets one operation or
    ///         none.
    ///     </para>
    ///     <para>
    ///         The operations above do not name each key that changes position. A
    ///         key that they do not name keeps its order against each other such
    ///         key. Thus, such keys enter or leave the window only at its two
    ///         edges. A walk from each edge of each window finds them, and it stops
    ///         at the first such key that the other window holds. Thus, this code
    ///         reads the keys that the operations name and the keys at the edges.
    ///         It does not read the full window, and the cost does not increase
    ///         with the limit.
    ///     </para>
    ///     <para>
    ///         The sequence of the operations is the removals from the last
    ///         position, then the moves in the sequence of their new positions,
    ///         then the inserts from the first position, and then the updates. Each
    ///         index is the index at the time that its operation applies. A key
    ///         that the operations above do not name, and that each window holds,
    ///         is stable. A key that moves is placed directly after the stable keys
    ///         and the moved keys that come before it in the new window. Its
    ///         position is the count of the stable keys before it, its gap, plus
    ///         the count of the moved keys before it.
    ///     </para>
    /// </remarks>
    private static MaybeInternal<StageOutcome<TKey, TIdentity, TState>> CompareWindows<TKey, TIdentity, TState>(
        OrderedKeys<TKey, TIdentity, TState> before,
        OrderedKeys<TKey, TIdentity, TState> after,
        CollectionViewChange<TKey, TIdentity, TState> change)
        where TKey : notnull
        where TIdentity : notnull
    {
        // A walk returns this when the change is too large for a list of operations.
        const int tooLarge = int.MinValue;

        IEqualityComparer<TKey> keyEqualityComparer = change.KeyEqualityComparer;
        int maxNumberOfOperations = GetMaxNumberOfOperations(before.Count);
        int numberOfOperations = 0;

        // Each key that one of the two windows holds, and that an operation above names or that
        // enters or leaves at an edge.
        List<WindowKey<TKey>> windowKeys = [];

        // The position of each key in windowKeys, for a change that names more keys than a scan
        // finds at a low cost.
        Dictionary<TKey, int>? positions = null;

        // This code uses an index and not an enumeration, because a foreach on the interface boxes an
        // enumerator.
        // ReSharper disable once ForCanBeConvertedToForeach
        for (int position = 0; position < change.Operations.Count; position++)
        {
            ViewOperation<TKey> operation = change.Operations[position];

            WindowNaming naming =
                operation switch
                {
                    ViewInsert<TKey> => WindowNaming.Inserted,
                    ViewRemove<TKey> => WindowNaming.Removed,
                    ViewMove<TKey> => WindowNaming.Moved,
                    ViewUpdate<TKey> => WindowNaming.Updated,
                    _ => throw new InvalidOperationException(
                        "Unhandled operation type: " + operation.GetType().FullName)
                };

            int found = Find(operation.Key);

            if (found >= 0)
            {
                WindowKey<TKey> windowKey = windowKeys[found];

                if (!windowKey.Shifts
                    && naming != WindowNaming.Updated
                    && !OperationAddedWasValid(
                        numberOfOperations: ref numberOfOperations,
                        maxNumberOfOperations: maxNumberOfOperations))
                {
                    return MaybeInternal<StageOutcome<TKey, TIdentity, TState>>.None;
                }

                windowKeys[found] = windowKey.NamedBy(naming: naming, key: operation.Key);

                continue;
            }

            int beforeIndex = before.IndexOfInternal(operation.Key);
            int afterIndex = after.IndexOfInternal(operation.Key);

            // A key out of the two windows does not change the window. It can only shift it, and
            // the walks below find the keys of that shift.
            if (beforeIndex < 0 && afterIndex < 0)
            {
                continue;
            }

            if (naming != WindowNaming.Updated
                && !OperationAddedWasValid(
                    numberOfOperations: ref numberOfOperations,
                    maxNumberOfOperations: maxNumberOfOperations))
            {
                return MaybeInternal<StageOutcome<TKey, TIdentity, TState>>.None;
            }

            Add(
                new WindowKey<TKey>(
                    key: operation.Key,
                    beforeIndex: beforeIndex,
                    afterIndex: afterIndex,
                    naming: naming));
        }

        int beforeCount = before.Count;
        int afterCount = after.Count;

        // A walk from the front stops at the first stable key. A walk from the back then stops
        // before that position, thus two walks never read one key two times.
        int frontOfAfter = Walk(window: after, other: before, start: 0, end: afterCount, step: 1, enters: true);

        if (frontOfAfter == tooLarge
            || (frontOfAfter < afterCount
                && Walk(window: after, other: before, start: afterCount - 1, end: frontOfAfter, step: -1, enters: true)
                == tooLarge))
        {
            return MaybeInternal<StageOutcome<TKey, TIdentity, TState>>.None;
        }

        int frontOfBefore = Walk(window: before, other: after, start: 0, end: beforeCount, step: 1, enters: false);

        if (frontOfBefore == tooLarge
            || (frontOfBefore < beforeCount
                && Walk(
                    window: before,
                    other: after,
                    start: beforeCount - 1,
                    end: frontOfBefore,
                    step: -1,
                    enters: false)
                == tooLarge))
        {
            return MaybeInternal<StageOutcome<TKey, TIdentity, TState>>.None;
        }

        List<ViewOperation<TKey>> operations = [];
        bool movesKeys = false;
        bool changesMembership = false;

        // The removals, from the last position. Thus, each index is the index in the window before.
        windowKeys.Sort(static (first, second) => second.BeforeIndex.CompareTo(first.BeforeIndex));

        // ReSharper disable once ForCanBeConvertedToForeach
        for (int position = 0; position < windowKeys.Count && windowKeys[position].BeforeIndex >= 0; position++)
        {
            WindowKey<TKey> windowKey = windowKeys[position];

            if (windowKey.Leaves)
            {
                // The window before has the key that leaves in its previous spelling.
                operations.Add(
                    new ViewRemove<TKey>(key: before[windowKey.BeforeIndex], index: windowKey.BeforeIndex));

                movesKeys = true;
                changesMembership = true;
            }
        }

        // The keys that move, in the sequence of the window after the removals, each with its gap
        // there. A key that leaves or moves is not stable, thus it is not in the count of a gap.
        List<(int AfterIndex, int Gap, bool Placed)>? moving = null;
        int unstable = 0;

        for (int position = windowKeys.Count - 1; position >= 0; position--)
        {
            WindowKey<TKey> windowKey = windowKeys[position];

            if (windowKey.BeforeIndex < 0)
            {
                continue;
            }

            if (windowKey.Moves)
            {
                moving ??= [];
                moving.Add((windowKey.AfterIndex, Gap: windowKey.BeforeIndex - unstable, Placed: false));
                unstable++;
            }
            else if (windowKey.Leaves)
            {
                unstable++;
            }
        }

        windowKeys.Sort(static (first, second) => first.AfterIndex.CompareTo(second.AfterIndex));

        if (moving is not null)
        {
            // The moves, in the sequence of the window after the change. Each key goes directly
            // after the keys before it in that window. Those keys are stable, or they moved before
            // it. In a gap, the keys that this loop placed come before the keys that it did not
            // place yet.
            unstable = 0;

            // ReSharper disable once ForCanBeConvertedToForeach
            for (int position = 0; position < windowKeys.Count; position++)
            {
                WindowKey<TKey> windowKey = windowKeys[position];

                if (windowKey.Moves)
                {
                    int gap = windowKey.AfterIndex - unstable;
                    int from = 0;

                    while (moving[from].AfterIndex != windowKey.AfterIndex)
                    {
                        from++;
                    }

                    int fromIndex = moving[from].Gap + from;
                    moving.RemoveAt(from);

                    int to = 0;

                    while (to < moving.Count
                           && (moving[to].Gap < gap || (moving[to].Gap == gap && moving[to].Placed)))
                    {
                        to++;
                    }

                    moving.Insert(index: to, item: (windowKey.AfterIndex, Gap: gap, Placed: true));

                    int toIndex = gap + to;

                    if (fromIndex != toIndex)
                    {
                        operations.Add(new ViewMove<TKey>(key: windowKey.Key, fromIndex: fromIndex, toIndex: toIndex));
                        movesKeys = true;
                    }
                    else
                    {
                        operations.Add(new ViewUpdate<TKey>(key: windowKey.Key, index: toIndex));
                    }

                    unstable++;
                }
                else if (windowKey.Enters)
                {
                    unstable++;
                }
            }
        }

        // The inserts, from the first position. Thus, each index is the index in the window after.
        // ReSharper disable once ForCanBeConvertedToForeach
        for (int position = 0; position < windowKeys.Count; position++)
        {
            WindowKey<TKey> windowKey = windowKeys[position];

            if (windowKey.Enters)
            {
                operations.Add(new ViewInsert<TKey>(key: windowKey.Key, index: windowKey.AfterIndex));
                movesKeys = true;
                changesMembership = true;
            }
        }

        // The updates of the stable keys. Each key is at its position in the window after.
        // ReSharper disable once ForCanBeConvertedToForeach - An index over the list does not box an enumerator.
        // ReSharper disable once LoopCanBeConvertedToQuery - A query makes an enumerator and a delegate.
        for (int position = 0; position < windowKeys.Count; position++)
        {
            WindowKey<TKey> windowKey = windowKeys[position];

            if (windowKey.Updates)
            {
                operations.Add(new ViewUpdate<TKey>(key: windowKey.Key, index: windowKey.AfterIndex));
            }
        }

        return MaybeInternal.Some(
            new StageOutcome<TKey, TIdentity, TState>(
                keys: after,
                operations: operations,
                movesKeys: movesKeys,
                changesMembership: changesMembership));

        int Find(TKey key)
        {
            if (positions is not null)
            {
                // ReSharper disable once CanSimplifyDictionaryTryGetValueWithGetValueOrDefault - netstandard2.0 and net472 have no GetValueOrDefault.
                return positions.TryGetValue(key: key, value: out int found) ? found : -1;
            }

            // ReSharper disable once ForCanBeConvertedToForeach
            for (int position = 0; position < windowKeys.Count; position++)
            {
                if (keyEqualityComparer.Equals(x: windowKeys[position].Key, y: key))
                {
                    return position;
                }
            }

            return -1;
        }

        void Add(WindowKey<TKey> windowKey)
        {
            windowKeys.Add(windowKey);

            if (positions is not null)
            {
                positions.Add(key: windowKey.Key, value: windowKeys.Count - 1);
            }
            else if (windowKeys.Count > CollectionViewChange<TKey, TIdentity, TState>.MinimumOperationsForIndex)
            {
                positions = new Dictionary<TKey, int>(capacity: windowKeys.Count * 2, comparer: keyEqualityComparer);

                for (int position = 0; position < windowKeys.Count; position++)
                {
                    positions.Add(key: windowKeys[position].Key, value: position);
                }
            }
        }

        // The position of the first stable key from one edge of a window, or end when there is none.
        // Each key before it enters the window or leaves it, or an operation above names it.
        // ReSharper disable once SuggestBaseTypeForParameter - The indexer of OrderedKeys needs no call through an interface.
        int Walk(
            OrderedKeys<TKey, TIdentity, TState> window,
            OrderedKeys<TKey, TIdentity, TState> other,
            int start,
            int end,
            int step,
            bool enters)
        {
            for (int position = start; position != end; position += step)
            {
                TKey key = window[position];
                int found = Find(key);

                if (found >= 0)
                {
                    // A key that has only an update keeps its position, thus it can be stable.
                    WindowKey<TKey> windowKey = windowKeys[found];

                    if (!windowKey.Shifts && windowKey is { BeforeIndex: >= 0, AfterIndex: >= 0 })
                    {
                        return position;
                    }

                    continue;
                }

                if (other.IndexOfInternal(key) >= 0)
                {
                    return position;
                }

                if (!OperationAddedWasValid(
                        numberOfOperations: ref numberOfOperations,
                        maxNumberOfOperations: maxNumberOfOperations))
                {
                    return tooLarge;
                }

                Add(
                    new WindowKey<TKey>(
                        key: key,
                        beforeIndex: enters ? -1 : position,
                        afterIndex: enters ? position : -1,
                        naming: WindowNaming.None));
            }

            return end;
        }
    }

    /// <summary>What the operations of the stage above say about a key of a window.</summary>
    [Flags]
    private enum WindowNaming : byte
    {
        /// <summary>No operation names the key. It entered or left at an edge.</summary>
        None = 0,

        /// <summary>An insert names the key.</summary>
        Inserted = 1,

        /// <summary>A removal names the key.</summary>
        Removed = 2,

        /// <summary>A move names the key.</summary>
        Moved = 4,

        /// <summary>An update names the key.</summary>
        Updated = 8
    }

    /// <summary>
    ///     A key of one of the two windows of a change, with its two positions.
    /// </summary>
    private readonly struct WindowKey<TKey>
        where TKey : notnull
    {
        internal WindowKey(TKey key, int beforeIndex, int afterIndex, WindowNaming naming)
        {
            this.Key = key;
            this.BeforeIndex = beforeIndex;
            this.AfterIndex = afterIndex;
            this.Naming = naming;
        }

        /// <summary>
        ///     The key in the spelling of the window after the change, or of the
        ///     window before for a key that leaves.
        /// </summary>
        internal TKey Key { get; }

        /// <summary>The position in the window before the change, or -1.</summary>
        internal int BeforeIndex { get; }

        /// <summary>The position in the window after the change, or -1.</summary>
        internal int AfterIndex { get; }

        private WindowNaming Naming { get; }

        /// <summary>True when an operation above can change the position of the key.</summary>
        internal bool Shifts => (this.Naming & ~WindowNaming.Updated) != WindowNaming.None;

        /// <summary>True when the key leaves the window, or leaves it and enters again.</summary>
        internal bool Leaves => this.BeforeIndex >= 0 && (this.AfterIndex < 0 || this.IsInserted);

        /// <summary>True when the key enters the window, or leaves it and enters again.</summary>
        internal bool Enters => this.AfterIndex >= 0 && (this.BeforeIndex < 0 || this.IsInserted);

        /// <summary>True when the key stays in the window and the stage above moved it.</summary>
        internal bool Moves => this.Stays && (this.Naming & WindowNaming.Moved) != WindowNaming.None;

        /// <summary>True when the key stays in the window, is stable, and has an update.</summary>
        internal bool Updates =>
            this.Stays
            && (this.Naming & WindowNaming.Moved) == WindowNaming.None
            && (this.Naming & WindowNaming.Updated) != WindowNaming.None;

        private bool IsInserted => (this.Naming & WindowNaming.Inserted) != WindowNaming.None;

        private bool Stays => this.BeforeIndex >= 0 && this.AfterIndex >= 0 && !this.IsInserted;

        /// <summary>The same key with one more operation above that names it.</summary>
        /// <remarks>
        ///     An insert gives the spelling of the new item. Each other operation
        ///     keeps the spelling that the key has.
        /// </remarks>
        internal WindowKey<TKey> NamedBy(WindowNaming naming, TKey key) =>
            new(
                key: naming == WindowNaming.Inserted ? key : this.Key,
                beforeIndex: this.BeforeIndex,
                afterIndex: this.AfterIndex,
                naming: this.Naming | naming);
    }

    #endregion

    #region Shared

    /// <summary>Puts each key into a new set, in one order.</summary>
    /// <remarks>
    ///     This operates on all keys together, thus a new build does not cost one
    ///     write for each key. See
    ///     <see cref="KeyOrder{TKey,TIdentity,TState}.CreateFrom" />.
    /// </remarks>
    private static OrderedKeys<TKey, TIdentity, TState> FileAll<TKey, TIdentity, TState>(
        KeyOrder<TKey, TIdentity, TState> order,
        IEnumerable<TKey> keys,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
        where TKey : notnull
        where TIdentity : notnull =>
        order.CreateFrom(keys: keys, snapshot: snapshot);

    /// <summary>
    ///     True when an item agrees with a predicate that reads its identity and not
    ///     its state.
    ///     That is one lookup and not two.
    /// </summary>
    private static bool PassesByIdentity<TKey, TIdentity, TState>(
        TKey key,
        Func<TIdentity, bool> predicate,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
        where TKey : notnull
        where TIdentity : notnull =>
        snapshot.TryGetIdentity(key: key, identity: out TIdentity? identity) && predicate(identity);

    private static bool Passes<TKey, TIdentity, TState>(
        TKey key,
        Func<TIdentity, TState, bool> predicate,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
        where TKey : notnull
        where TIdentity : notnull =>
        snapshot.TryGetHalves(key: key, identity: out TIdentity? identity, state: out TState? state)
        && predicate(arg1: identity, arg2: state);

    /// <summary>
    ///     Puts a key that the stage holds at its new sort value, and reports one
    ///     operation. That operation is a move when the position changed, and an
    ///     update when it did not change.
    /// </summary>
    /// <returns>True when the key moved.</returns>
    /// <remarks>
    ///     <para>
    ///         This code reports a move alone, with no update. The move is the sort,
    ///         and the new value of the key moved it. Thus, a consumer, and a stage
    ///         below, reads the move as an update that also moved the key.
    ///     </para>
    ///     <para>
    ///         An order that cannot move a key at a state edit omits the sort, which
    ///         copies a path through each of two trees. Each caller comes here at each
    ///         state edit to a key that it holds, thus this is the incremental path. An
    ///         order that makes its sort value from the key or from the identity can
    ///         never move a key at a state edit. The order of the root is such an
    ///         order, and so is each filter directly above it.
    ///     </para>
    ///     <para>
    ///         An order that reads the state sorts the key again with one add, and
    ///         does not remove the key first. The add keeps the set when the comparer
    ///         finds the new sort value equal to the filed sort value. That is the
    ///         usual update, and it then copies no tree and searches for no position.
    ///     </para>
    ///     <para>
    ///         This code always sorts in the order of <paramref name="keys" />, and
    ///         never in the order of the upstream. A sort sets that order itself, thus
    ///         this is always correct for a sort. A filter keeps the order of its
    ///         upstream collection, and this is correct for a filter because a change
    ///         of order is always a reset and never a move. A change of value in an
    ///         order that did not change causes each operation that comes here. For
    ///         the same cause, the short path is correct at a move and at an update.
    ///         In an order that reads no state, a change of value cannot move a key,
    ///         at each operation that reports it.
    ///     </para>
    ///     <para>
    ///         The key must be a key that the stage holds and a key that the snapshot
    ///         has. Each caller sorts only the keys that it holds, for operations that
    ///         name keys in the snapshot. Thus, a key that fails one of the two tests
    ///         is a defect above this code.
    ///         This method throws an exception for a key that the stage does not hold,
    ///         and a sort of a key that the snapshot does not hold throws an exception
    ///         in <c>Project</c>. It does not report an operation with no position.
    ///     </para>
    /// </remarks>
    private static bool Refile<TKey, TIdentity, TState>(
        ref OrderedKeys<TKey, TIdentity, TState> keys,
        ICollection<ViewOperation<TKey>> operations,
        TKey key,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
        where TKey : notnull
        where TIdentity : notnull
    {
        int fromIndex = keys.IndexOfInternal(key);

        if (fromIndex < 0)
        {
            throw new InvalidOperationException("A stage can only re-file a key it holds.");
        }

        if (!keys.Order.DependsOnState)
        {
            operations.Add(new ViewUpdate<TKey>(key: key, index: fromIndex));

            return false;
        }

        OrderedKeys<TKey, TIdentity, TState> filed = keys;
        keys = keys.Add(key: key, snapshot: snapshot);

        if (ReferenceEquals(objA: keys, objB: filed))
        {
            operations.Add(new ViewUpdate<TKey>(key: key, index: fromIndex));

            return false;
        }

        int toIndex = keys.IndexOfInternal(key);

        if (fromIndex != toIndex)
        {
            operations.Add(new ViewMove<TKey>(key: key, fromIndex: fromIndex, toIndex: toIndex));

            return true;
        }

        operations.Add(new ViewUpdate<TKey>(key: key, index: toIndex));

        return false;
    }

    #endregion
}

/// <summary>
///     The result of the incremental step of a stage. This is a named type and not
///     the value tuple of the initial code. This assembly also compiles at C# 10
///     for netstandard2.0 and net472, where a tuple in the return position of a
///     generic delegate costs a System.ValueTuple reference and gives no better
///     readability here.
/// </summary>
internal sealed class StageOutcome<TKey, TIdentity, TState>
    where TKey : notnull
    where TIdentity : notnull
{
    internal StageOutcome(
        OrderedKeys<TKey, TIdentity, TState> keys,
        IReadOnlyList<ViewOperation<TKey>> operations,
        bool movesKeys,
        bool changesMembership)
    {
        this.Keys = keys;
        this.Operations = operations;
        this.MovesKeys = movesKeys;
        this.ChangesMembership = changesMembership;
    }

    internal OrderedKeys<TKey, TIdentity, TState> Keys { get; }

    internal IReadOnlyList<ViewOperation<TKey>> Operations { get; }

    internal bool MovesKeys { get; }

    internal bool ChangesMembership { get; }
}
