using System;
using System.Collections.Generic;
using JetBrains.Annotations;

namespace SodaFlow.Collections;

// This code builds the order of a stage only at the first read of it. After a
// change to a predicate, the stages below the filter adjust and do not build
// again. When more keys move than a list of them is worth, the filter builds
// again at a cost of O(m log m). A change to a limit, an offset, or an order
// builds that stage and each stage below it again. There is no Skip, because a
// window with a limit at each end has a low cost.
/// <summary>
///     The C# surface of the view chain of a collection. <c>Filter</c>,
///     <c>SortBy</c>, and <c>Take</c> accept an
///     <see cref="ReactiveCollection{TKey,TIdentity,TState}" /> and return one, as
///     <c>Where</c> takes an <c>IEnumerable</c> and returns one.
/// </summary>
/// <remarks>
///     <para>
///         The stages make a chain. Each stage reads the ordered keys of the stage
///         above it and makes its own ordered keys, thus the sequence in the code
///         is the sequence of the operations. The root collection keeps its items
///         in the sequence of their arrival.
///     </para>
///     <para>
///         A change to a predicate tests each key of the upstream again. It
///         reports the keys that entered and left as inserts and removals, not as
///         a reset. When a change moves many keys, the filter reports a reset,
///         and so does each stage below it. A change to a limit, an offset, or an
///         order always reports a reset from that stage and each stage below it.
///         For performance, put a Calm stage above a criteria from a keystroke.
///     </para>
///     <para>
///         <see
///             cref="Take{TKey,TIdentity,TState}(ReactiveCollection{TKey,TIdentity,TState},int)" />
///         and
///         <see
///             cref="Slice{TKey,TIdentity,TState}(ReactiveCollection{TKey,TIdentity,TState},int,int)" />
///         compare their previous window against their new window. Thus, a change
///         of order in the window comes as removals and adds, and not as moves.
///         There is no <c>Skip</c>. Use <c>Slice</c>.
///     </para>
///     <para>
///         A <c>Filter</c> after a <c>Take</c> filters the window and thus gives
///         <c>limit</c> items or fewer. Write the <c>Filter</c> first for a
///         different result.
///     </para>
/// </remarks>
[PublicAPI]
public static class CollectionViewExtensionMethods
{
    /// <summary>Reorders by key, over any stage.</summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="upstream">The collection or view to reorder.</param>
    /// <returns>A view of <paramref name="upstream" /> ordered by key.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" /> is null.
    /// </exception>
    /// <remarks>
    ///     With no comparer, a string compares by ordinal, and not by the culture of
    ///     the thread. Each other type compares with its default comparer.
    ///     A key type with no order makes this call throw. Give such keys a
    ///     comparer, or sort by a value.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> SortByKey<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));

        return upstream.SortByKey(keyComparer: DefaultOrderComparer<TKey>.OfKeys(), isDescending: false);
    }

    /// <summary>Reorders by key, descending, over any stage.</summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="upstream">The collection or view to reorder.</param>
    /// <returns>A view of <paramref name="upstream" /> ordered by key, descending.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" /> is null.
    /// </exception>
    /// <remarks>
    ///     With no comparer, a string compares by ordinal, and not by the culture of
    ///     the thread. Each other type compares with its default comparer.
    ///     A key type with no order makes this call throw. Give such keys a
    ///     comparer, or sort by a value.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> SortByKeyDescending<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));

        return upstream.SortByKey(keyComparer: DefaultOrderComparer<TKey>.OfKeys(), isDescending: true);
    }

    /// <summary>Reorders by key, over any stage, with an explicit comparer.</summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="upstream">The collection or view to reorder.</param>
    /// <param name="keyComparer">The comparer to order keys by.</param>
    /// <param name="isDescending">True when the sort uses the opposite direction.</param>
    /// <returns>A view of <paramref name="upstream" /> ordered by key.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" /> or <paramref name="keyComparer" /> is null.
    /// </exception>
    public static ReactiveCollection<TKey, TIdentity, TState> SortByKey<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        IComparer<TKey> keyComparer,
        bool isDescending)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: keyComparer, paramName: nameof(keyComparer));

        return CollectionViewUtility.SortByKeyImpl(upstream: upstream, keyComparer: keyComparer, isDescending: isDescending);
    }

    /// <summary>
    ///     Reorders by arrival, which is the order of the collection. It is available
    ///     above each stage.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="upstream">The collection or view to reorder.</param>
    /// <returns>A view of <paramref name="upstream" /> in the order its items arrived.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" /> is null.
    /// </exception>
    public static ReactiveCollection<TKey, TIdentity, TState> SortByArrival<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));

        return CollectionViewUtility.SortByArrivalImpl(upstream);
    }

    /// <summary>Narrows the view and keeps the upstream order.</summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="upstream">The collection or view to narrow.</param>
    /// <param name="predicate">True when an item is in the view.</param>
    /// <returns>A view with the items that the predicate accepts.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" /> or <paramref name="predicate" /> is null.
    /// </exception>
    public static ReactiveCollection<TKey, TIdentity, TState> Filter<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        Func<TIdentity, TState, bool> predicate)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: predicate, paramName: nameof(predicate));

        return CollectionViewUtility.FilterImpl(upstream: upstream, predicateCell: Cell.Constant(predicate));
    }

    /// <summary>
    ///     Narrows the view with a predicate that can change. Each change to the
    ///     predicate tests each item of the upstream again, and reports the keys that
    ///     entered and left as inserts and removals, not as a reset.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="upstream">The collection or view to narrow.</param>
    /// <param name="predicateCell">The predicate in force.</param>
    /// <returns>A view with the items that the predicate accepts.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" /> or <paramref name="predicateCell" /> is null.
    /// </exception>
    /// <remarks>
    ///     When a change moves many keys, this stage reports a reset.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> Filter<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        Cell<Func<TIdentity, TState, bool>> predicateCell)
        where TKey : notnull
        where TIdentity : notnull
    {
        // When more keys move than a list of them is worth, this stage builds
        // again. That build costs O(m log m) in the size of the upstream.
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: predicateCell, paramName: nameof(predicateCell));

        return CollectionViewUtility.FilterImpl(upstream: upstream, predicateCell: predicateCell);
    }

    /// <summary>
    ///     Narrows the view with a predicate from a different source, such as a search
    ///     box or a toggle. Each change to the criteria tests each item of the
    ///     upstream again. For performance, put a Calm stage above a criteria from a
    ///     keystroke.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TCriteria">The type of the criteria for the predicate.</typeparam>
    /// <param name="upstream">The collection or view to narrow.</param>
    /// <param name="criteriaCell">The criteria in force.</param>
    /// <param name="predicate">
    ///     Whether an item belongs in the view, given the
    ///     criteria.
    /// </param>
    /// <returns>A view with the items that the predicate accepts.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" />, <paramref name="criteriaCell" />, or
    ///     <paramref name="predicate" /> is null.
    /// </exception>
    /// <remarks>
    ///     A change to the criteria reports the keys that entered and left as inserts
    ///     and removals, not as a reset. When a change moves many keys, this stage
    ///     reports a reset.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> Filter<TKey, TIdentity, TState, TCriteria>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        Cell<TCriteria> criteriaCell,
        Func<TCriteria, TIdentity, TState, bool> predicate)
        where TKey : notnull
        where TIdentity : notnull
    {
        // When more keys move than a list of them is worth, this stage builds
        // again. That build costs O(m log m) in the size of the upstream.
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: criteriaCell, paramName: nameof(criteriaCell));
        ThrowHelper.ThrowIfNull(argument: predicate, paramName: nameof(predicate));

        return CollectionViewUtility.FilterImpl(
            upstream: upstream,
            predicateCell: criteriaCell.Map(criteria =>
                (Func<TIdentity, TState, bool>)(
                    (identity, state) => predicate(arg1: criteria, arg2: identity, arg3: state))));
    }

    /// <summary>Reorders the view by a value projected from each item.</summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="upstream">The collection or view to reorder.</param>
    /// <param name="selector">Projects the sort value from an item.</param>
    /// <returns>A view ordered by that value.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" /> or <paramref name="selector" /> is null.
    /// </exception>
    /// <remarks>
    ///     With no comparer, a string compares by ordinal, and not by the culture of
    ///     the thread. Each other type compares with its default comparer.
    ///     Two keys with equal sort values stay in the sequence of their arrival.
    ///     Thus, the type of the keys needs no order.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> SortBy<TKey, TIdentity, TState, TSortKey>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        Func<TIdentity, TState, TSortKey> selector)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));

        return upstream.SortBy(
            selector: selector,
            sortComparer: DefaultOrderComparer<TSortKey>.Instance,
            keyComparer: ArrivalTieBreak<TKey>.Instance,
            isDescending: false);
    }

    /// <summary>Reorders the view, descending, by a value projected from each item.</summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="upstream">The collection or view to reorder.</param>
    /// <param name="selector">Projects the sort value from an item.</param>
    /// <returns>A view ordered by that value, descending.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" /> or <paramref name="selector" /> is null.
    /// </exception>
    /// <remarks>
    ///     With no comparer, a string compares by ordinal, and not by the culture of
    ///     the thread. Each other type compares with its default comparer.
    ///     Two keys with equal sort values stay in the sequence of their arrival.
    ///     Thus, the type of the keys needs no order.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> SortByDescending<TKey, TIdentity, TState, TSortKey>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        Func<TIdentity, TState, TSortKey> selector)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));

        return upstream.SortBy(
            selector: selector,
            sortComparer: DefaultOrderComparer<TSortKey>.Instance,
            keyComparer: ArrivalTieBreak<TKey>.Instance,
            isDescending: true);
    }

    /// <summary>
    ///     Reorders the view by a value projected from each item, with a comparer for
    ///     that value. Two keys with equal sort values stay in the sequence of their
    ///     arrival.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="upstream">The collection or view to reorder.</param>
    /// <param name="selector">Projects the sort value from an item.</param>
    /// <param name="sortComparer">Compares two projected sort values.</param>
    /// <param name="isDescending">True when the sort uses the opposite direction.</param>
    /// <returns>A view in that order.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" />, <paramref name="selector" />, or
    ///     <paramref name="sortComparer" /> is null.
    /// </exception>
    /// <remarks>
    ///     This order compares no two keys, thus the type of the keys needs no order.
    ///     A key that an edit removes and then adds is a new arrival. The direction
    ///     applies to the sort values only.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> SortBy<TKey, TIdentity, TState, TSortKey>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        Func<TIdentity, TState, TSortKey> selector,
        IComparer<TSortKey> sortComparer,
        bool isDescending)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));
        ThrowHelper.ThrowIfNull(argument: sortComparer, paramName: nameof(sortComparer));

        return upstream.SortBy(
            selector: selector,
            sortComparer: sortComparer,
            keyComparer: ArrivalTieBreak<TKey>.Instance,
            isDescending: isDescending);
    }

    /// <summary>
    ///     Reorders the view by a value projected from each item, with explicit
    ///     comparers.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="upstream">The collection or view to reorder.</param>
    /// <param name="selector">Projects the sort value from an item.</param>
    /// <param name="sortComparer">Compares two projected sort values.</param>
    /// <param name="keyComparer">
    ///     Compares two keys with equal sort values. Two keys that this comparer
    ///     ranks equal stay in the sequence of their arrival.
    /// </param>
    /// <param name="isDescending">True when the sort uses the opposite direction.</param>
    /// <returns>A view in that order.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" />, <paramref name="selector" />,
    ///     <paramref name="sortComparer" />, or <paramref name="keyComparer" /> is
    ///     null.
    /// </exception>
    public static ReactiveCollection<TKey, TIdentity, TState> SortBy<TKey, TIdentity, TState, TSortKey>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        Func<TIdentity, TState, TSortKey> selector,
        IComparer<TSortKey> sortComparer,
        IComparer<TKey> keyComparer,
        bool isDescending)
        where TKey : notnull
        where TIdentity : notnull
    {
        // TSortKey stays a generic parameter to the comparer, thus this code keeps
        // and compares each sort value as its own type and never boxes it.
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));
        ThrowHelper.ThrowIfNull(argument: sortComparer, paramName: nameof(sortComparer));
        ThrowHelper.ThrowIfNull(argument: keyComparer, paramName: nameof(keyComparer));

        return CollectionViewUtility.SortByImpl(
            upstream: upstream,
            selector: selector,
            sortComparer: sortComparer,
            keyComparer: keyComparer,
            isDescending: isDescending);
    }

    /// <summary>Reorders the view by whichever order the cell currently holds.</summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="upstream">The collection or view to reorder.</param>
    /// <param name="orderCell">The order for the sort. It can change.</param>
    /// <returns>A view in whichever order that cell holds.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" /> or <paramref name="orderCell" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         The order of each other sort does not change. This stage is the shape
    ///         of a column header that a user can click.
    ///         Build the orders with the factories of
    ///         <see cref="KeyOrder{TKey,TIdentity,TState}" />, which are the
    ///         equivalent of those sorts. An order holds its own sort value type, thus
    ///         one cell can hold orders that sort on values of different types.
    ///     </para>
    ///     <para>
    ///         A new order is a change of criteria, as each other criteria is. It
    ///         reports a reset. A stage below follows the new order, and no code
    ///         must tell it to. It is always a reset, also when the new order is the
    ///         previous order in the opposite direction. A change of order is never a
    ///         set of moves, because a move is for a key that a change of value moved.
    ///     </para>
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> SortBy<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        Cell<KeyOrder<TKey, TIdentity, TState>> orderCell)
        where TKey : notnull
        where TIdentity : notnull
    {
        // This stage is the base of the other sorts. A new order builds this
        // stage again. A stage below sorts again in the new order, because a
        // filter builds from the current order of its upstream.
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: orderCell, paramName: nameof(orderCell));

        return CollectionViewUtility.SortByImpl(upstream: upstream, orderCell: orderCell);
    }

    /// <summary>Reorders the view by an order that does not change.</summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="upstream">The collection or view to reorder.</param>
    /// <param name="order">The order to sort by.</param>
    /// <returns>A view in that order.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" /> or <paramref name="order" /> is null.
    /// </exception>
    /// <remarks>
    ///     This is the shape of a sort with more than one level whose levels do not
    ///     change. Build the order with the factories of
    ///     <see cref="KeyOrder{TKey,TIdentity,TState}" /> and with <c>ThenBy</c>, and
    ///     give it here. An order that changes goes in a cell. See the overload that
    ///     takes one.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> SortBy<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        KeyOrder<TKey, TIdentity, TState> order)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: order, paramName: nameof(order));

        return CollectionViewUtility.SortByImpl(upstream: upstream, orderCell: Cell.Constant(order));
    }

    /// <summary>
    ///     Narrows the view with a predicate on the immutable part of each item, which
    ///     is its identity. A state edit cannot change that part.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="upstream">The collection or view to narrow.</param>
    /// <param name="predicate">
    ///     Whether an item belongs in the view, given its
    ///     identity.
    /// </param>
    /// <returns>A view with the items that the predicate accepts.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" /> or <paramref name="predicate" /> is null.
    /// </exception>
    /// <remarks>
    ///     This gives the same members as <c>Filter</c> for the same answers. For
    ///     performance, use it where the predicate reads only the identity. A state
    ///     edit does not test the predicate again, and the stage sends the update on.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> FilterByIdentity<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        Func<TIdentity, bool> predicate)
        where TKey : notnull
        where TIdentity : notnull
    {
        // This filter costs less to keep than Filter. A state edit cannot move a
        // key into this filter or out of it. Thus, the stage does not read the
        // previous membership of the key. The predicate receives the identity and
        // not the state, thus it cannot read the state that it says it does not
        // read.
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: predicate, paramName: nameof(predicate));

        return CollectionViewUtility.FilterByIdentityImpl(upstream: upstream, predicateCell: Cell.Constant(predicate));
    }

    /// <summary>
    ///     Narrows the view with a predicate on the identity of each item that can
    ///     change. Each change to the predicate tests each item of the upstream again,
    ///     and reports the keys that entered and left as inserts and removals, not as
    ///     a reset.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="upstream">The collection or view to narrow.</param>
    /// <param name="predicateCell">The predicate in force.</param>
    /// <returns>A view with the items that the predicate accepts.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" /> or <paramref name="predicateCell" /> is null.
    /// </exception>
    /// <remarks>
    ///     See
    ///     <see
    ///         cref="FilterByIdentity{TKey,TIdentity,TState}(ReactiveCollection{TKey,TIdentity,TState},Func{TIdentity,bool})" />
    ///     . A state edit also does not test the predicate. When a change to the
    ///     predicate moves many keys, this stage reports a reset.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> FilterByIdentity<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        Cell<Func<TIdentity, bool>> predicateCell)
        where TKey : notnull
        where TIdentity : notnull
    {
        // When more keys move than a list of them is worth, this stage builds
        // again. That build costs O(m log m) in the size of the upstream.
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: predicateCell, paramName: nameof(predicateCell));

        return CollectionViewUtility.FilterByIdentityImpl(upstream: upstream, predicateCell: predicateCell);
    }

    /// <summary>
    ///     Narrows the view with a predicate on the identity of each item from a
    ///     different source, such as a search box or a toggle. Each change to the
    ///     criteria tests each item of the upstream again. For performance, put a
    ///     Calm stage above a criteria from a keystroke.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TCriteria">The type of the criteria for the predicate.</typeparam>
    /// <param name="upstream">The collection or view to narrow.</param>
    /// <param name="criteriaCell">The criteria in force.</param>
    /// <param name="predicate">
    ///     Whether an item belongs in the view, given the criteria
    ///     and its identity.
    /// </param>
    /// <returns>A view with the items that the predicate accepts.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" />, <paramref name="criteriaCell" />, or
    ///     <paramref name="predicate" /> is null.
    /// </exception>
    /// <remarks>
    ///     See
    ///     <see
    ///         cref="FilterByIdentity{TKey,TIdentity,TState}(ReactiveCollection{TKey,TIdentity,TState},Func{TIdentity,bool})" />
    ///     . A change to the criteria reports the keys that entered and left as
    ///     inserts and removals, not as a reset. A state edit also does not test the
    ///     predicate. When a change moves many keys, this stage reports a reset.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> FilterByIdentity<TKey, TIdentity, TState, TCriteria>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        Cell<TCriteria> criteriaCell,
        Func<TCriteria, TIdentity, bool> predicate)
        where TKey : notnull
        where TIdentity : notnull
    {
        // When more keys move than a list of them is worth, this stage builds
        // again. That build costs O(m log m) in the size of the upstream.
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: criteriaCell, paramName: nameof(criteriaCell));
        ThrowHelper.ThrowIfNull(argument: predicate, paramName: nameof(predicate));

        return CollectionViewUtility.FilterByIdentityImpl(
            upstream: upstream,
            predicateCell: criteriaCell.Map(criteria =>
                (Func<TIdentity, bool>)(identity => predicate(arg1: criteria, arg2: identity))));
    }

    /// <summary>
    ///     Reorders the view by a value from the immutable part of each item, which is
    ///     its identity. A state edit cannot change that part.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="upstream">The collection or view to reorder.</param>
    /// <param name="selector">Projects the sort value from an item's identity.</param>
    /// <returns>A view ordered by that value.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" /> or <paramref name="selector" /> is null.
    /// </exception>
    /// <remarks>
    ///     This gives the same order as <c>SortBy</c> for the same values. For
    ///     performance, use it where the selector reads only the identity.
    ///     With no comparer, a string compares by ordinal, and not by the culture of
    ///     the thread. Each other type compares with its default comparer.
    ///     Two keys with equal sort values stay in the sequence of their arrival.
    ///     Thus, the type of the keys needs no order.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> SortByIdentity<TKey, TIdentity, TState, TSortKey>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        Func<TIdentity, TSortKey> selector)
        where TKey : notnull
        where TIdentity : notnull
    {
        // This sort costs less to keep than SortBy. A state edit cannot move a key
        // in this order. Thus, a stage does not sort a key again when it hears only
        // that the key changed. The construction of the stage never reads the
        // state map. The selector receives the identity and not the state, thus it
        // cannot read the state that it says it does not read.
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));

        return upstream.SortByIdentity(
            selector: selector,
            sortComparer: DefaultOrderComparer<TSortKey>.Instance,
            keyComparer: ArrivalTieBreak<TKey>.Instance,
            isDescending: false);
    }

    /// <summary>
    ///     Reorders the view, descending, by a value from the identity of each item.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="upstream">The collection or view to reorder.</param>
    /// <param name="selector">Projects the sort value from an item's identity.</param>
    /// <returns>A view ordered by that value, descending.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" /> or <paramref name="selector" /> is null.
    /// </exception>
    /// <remarks>
    ///     See
    ///     <see
    ///         cref="SortByIdentity{TKey,TIdentity,TState,TSortKey}(ReactiveCollection{TKey,TIdentity,TState},Func{TIdentity,TSortKey})" />
    ///     .
    ///     With no comparer, a string compares by ordinal, and not by the culture of
    ///     the thread. Each other type compares with its default comparer.
    ///     Two keys with equal sort values stay in the sequence of their arrival.
    ///     Thus, the type of the keys needs no order.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> SortByIdentityDescending<TKey, TIdentity, TState,
        TSortKey>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        Func<TIdentity, TSortKey> selector)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));

        return upstream.SortByIdentity(
            selector: selector,
            sortComparer: DefaultOrderComparer<TSortKey>.Instance,
            keyComparer: ArrivalTieBreak<TKey>.Instance,
            isDescending: true);
    }

    /// <summary>
    ///     Reorders the view by a value from the identity of each item, with a
    ///     comparer for that value. Two keys with equal sort values stay in the
    ///     sequence of their arrival.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="upstream">The collection or view to reorder.</param>
    /// <param name="selector">Projects the sort value from an item's identity.</param>
    /// <param name="sortComparer">Compares two projected sort values.</param>
    /// <param name="isDescending">True when the sort uses the opposite direction.</param>
    /// <returns>A view in that order.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" />, <paramref name="selector" />, or
    ///     <paramref name="sortComparer" /> is null.
    /// </exception>
    /// <remarks>
    ///     This order compares no two keys, thus the type of the keys needs no order.
    ///     A key that an edit removes and then adds is a new arrival. The direction
    ///     applies to the sort values only.
    /// </remarks>
    public static ReactiveCollection<TKey, TIdentity, TState> SortByIdentity<TKey, TIdentity, TState, TSortKey>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        Func<TIdentity, TSortKey> selector,
        IComparer<TSortKey> sortComparer,
        bool isDescending)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));
        ThrowHelper.ThrowIfNull(argument: sortComparer, paramName: nameof(sortComparer));

        return upstream.SortByIdentity(
            selector: selector,
            sortComparer: sortComparer,
            keyComparer: ArrivalTieBreak<TKey>.Instance,
            isDescending: isDescending);
    }

    /// <summary>
    ///     Reorders the view by a value from the identity of each item, with explicit
    ///     comparers.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="upstream">The collection or view to reorder.</param>
    /// <param name="selector">Projects the sort value from an item's identity.</param>
    /// <param name="sortComparer">Compares two projected sort values.</param>
    /// <param name="keyComparer">
    ///     Compares two keys with equal sort values. Two keys that this comparer
    ///     ranks equal stay in the sequence of their arrival.
    /// </param>
    /// <param name="isDescending">True when the sort uses the opposite direction.</param>
    /// <returns>A view in that order.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" />, <paramref name="selector" />,
    ///     <paramref name="sortComparer" />, or <paramref name="keyComparer" /> is
    ///     null.
    /// </exception>
    public static ReactiveCollection<TKey, TIdentity, TState> SortByIdentity<TKey, TIdentity, TState, TSortKey>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        Func<TIdentity, TSortKey> selector,
        IComparer<TSortKey> sortComparer,
        IComparer<TKey> keyComparer,
        bool isDescending)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));
        ThrowHelper.ThrowIfNull(argument: sortComparer, paramName: nameof(sortComparer));
        ThrowHelper.ThrowIfNull(argument: keyComparer, paramName: nameof(keyComparer));

        return CollectionViewUtility.SortByIdentityImpl(
            upstream: upstream,
            selector: selector,
            sortComparer: sortComparer,
            keyComparer: keyComparer,
            isDescending: isDescending);
    }

    /// <summary>
    ///     The first <paramref name="limit" /> keys of the upstream, which are the
    ///     highest keys of the order and the filter above this stage.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="upstream">The collection or view to window.</param>
    /// <param name="limit">How many keys to keep.</param>
    /// <returns>A view of that window.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     <paramref name="limit" /> is negative. The overload that takes a cell
    ///     counts a negative value as zero instead.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" /> is null.
    /// </exception>
    public static ReactiveCollection<TKey, TIdentity, TState> Take<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        int limit)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));

        return CollectionViewUtility.TakeImpl(upstream: upstream, limit: limit);
    }

    /// <summary>The first keys of the upstream, and that count can change.</summary>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" /> or <paramref name="limitCell" /> is null.
    /// </exception>
    /// <remarks>
    ///     A negative count in the cell counts as zero.
    /// </remarks>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="upstream">The collection or view to window.</param>
    /// <param name="limitCell">How many keys to keep.</param>
    /// <returns>A view of that window.</returns>
    public static ReactiveCollection<TKey, TIdentity, TState> Take<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        Cell<int> limitCell)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: limitCell, paramName: nameof(limitCell));

        return CollectionViewUtility.TakeImpl(upstream: upstream, limitCell: limitCell);
    }

    /// <summary>
    ///     <paramref name="limit" /> keys of the upstream that start at
    ///     <paramref name="offset" />, which are a page of the order and the filter
    ///     above this stage.
    /// </summary>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" /> is null.
    /// </exception>
    /// <remarks>
    ///     There is no <c>Skip</c> for a pair with <c>Take</c>. Use this stage, which
    ///     sets the two ends of the window.
    /// </remarks>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="upstream">The collection or view to window.</param>
    /// <param name="offset">The number of keys before the start of the window.</param>
    /// <param name="limit">How many keys to keep.</param>
    /// <returns>A view of that window.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     <paramref name="offset" /> or <paramref name="limit" /> is negative. The
    ///     overload that takes cells counts a negative value as zero instead.
    /// </exception>
    public static ReactiveCollection<TKey, TIdentity, TState> Slice<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        int offset,
        int limit)
        where TKey : notnull
        where TIdentity : notnull
    {
        // There is no Skip, for this cause. A window with the two ends has a
        // limit, thus this stage stays O(limit) for each transaction. A skip alone
        // gives a view whose size follows the collection.
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));

        return CollectionViewUtility.SliceImpl(upstream: upstream, offset: offset, limit: limit);
    }

    /// <summary>
    ///     A page of the upstream where each end can change. Send a new offset to move
    ///     to a different page.
    /// </summary>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="upstream" />, <paramref name="offsetCell" />, or
    ///     <paramref name="limitCell" /> is null.
    /// </exception>
    /// <remarks>
    ///     A negative offset or count in a cell counts as zero.
    /// </remarks>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="upstream">The collection or view to window.</param>
    /// <param name="offsetCell">The number of keys before the start of the window.</param>
    /// <param name="limitCell">How many keys to keep.</param>
    /// <returns>A view of that window.</returns>
    public static ReactiveCollection<TKey, TIdentity, TState> Slice<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> upstream,
        Cell<int> offsetCell,
        Cell<int> limitCell)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: upstream, paramName: nameof(upstream));
        ThrowHelper.ThrowIfNull(argument: offsetCell, paramName: nameof(offsetCell));
        ThrowHelper.ThrowIfNull(argument: limitCell, paramName: nameof(limitCell));

        return CollectionViewUtility.SliceImpl(upstream: upstream, offsetCell: offsetCell, limitCell: limitCell);
    }

    /// <summary>
    ///     One object for each key, in the order of this collection, thus a list can
    ///     bind to a stable object. This overload releases nothing when it removes
    ///     an object. For objects that hold resources, such as bindables, use the
    ///     overload that takes <c>onEvicted</c>.
    /// </summary>
    /// <inheritdoc
    ///     cref="Map{TKey,TIdentity,TState,TResult}(ReactiveCollection{TKey,TIdentity,TState},Func{TKey,TResult},Action{TResult},int)"
    ///     path="/remarks" />
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TResult">The type of the object for each key.</typeparam>
    /// <param name="collection">The collection or view to project.</param>
    /// <param name="project">
    ///     Builds the object for one key. It runs one time for each
    ///     key that this code keeps.
    /// </param>
    /// <param name="retainedBeyondTheView">
    ///     The number of keys that left to keep objects for. The default is correct
    ///     for a screen with pages across a large collection. For performance, use a
    ///     larger value when a move back to a page is frequent, and a smaller value
    ///     when the objects are large.
    /// </param>
    /// <returns>
    ///     The projected objects and the path to release them. Bind a list control to
    ///     <c>CreateList</c> of a bindable factory with this object, and read
    ///     <c>ItemsCell</c> in the graph. Dispose this object with the other
    ///     resources of the caller.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" /> or <paramref name="project" /> is null.
    /// </exception>
    public static MappedItems<TResult> Map<TKey, TIdentity, TState, TResult>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TKey, TResult> project,
        int retainedBeyondTheView = MappedItems.DefaultRetainedBeyondTheView)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: project, paramName: nameof(project));

        return CollectionViewUtility.MapImpl(
            collection: collection,
            project: project,
            retainedBeyondTheView: retainedBeyondTheView,
            onEvicted: null);
    }

    /// <summary>
    ///     One object for each key, in the order of this collection, thus a list can
    ///     bind to a stable object.
    /// </summary>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" />, <paramref name="project" />, or
    ///     <paramref name="onEvicted" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         This is the last step of a chain and not one more stage in one. The
    ///         result is a list of projected objects and not a collection, because a
    ///         projection has no identity and no state for a subsequent stage to
    ///         filter on or to sort on.
    ///     </para>
    ///     <para>
    ///         The result keeps its rows by the operations of the view. Thus, an edit
    ///         costs the size of the change, and not the size of the view.
    ///         <c>ListChangesStream</c> gives each change by position. A list control
    ///         that binds to <c>CreateList</c> of this result gets one event for each
    ///         insert, removal, or move, and keeps its rows and its selection.
    ///     </para>
    ///     <para>
    ///         <paramref name="project" /> runs one time for each key and this code
    ///         keeps the object. Thus, a collection whose items changed, and whose
    ///         members and order did not change, gives the same objects in the same
    ///         sequence. That stops a new build of each row of a bound list at a
    ///         change to the value of one row. Build the bindings of a row from
    ///         <see cref="CollectionExtensionMethods.StateCell{TKey,TIdentity,TState}" />
    ///         and
    ///         <see
    ///             cref="CollectionExtensionMethods.IdentityCell{TKey,TIdentity,TState}" />
    ///         in the projection, and each row then follows its own item.
    ///     </para>
    ///     <para>
    ///         The objects that this code keeps have a limit. Without a limit, a
    ///         projection across a large collection holds an object for each key that
    ///         it showed. The limit counts the keys that <i>left</i>. This code keeps
    ///         each key that is here now, at each value of the limit, thus a limit
    ///         below the size of the collection cannot remove a row that the code
    ///         reads again immediately. The keys that left go out in the sequence of
    ///         their departure, and the first key to go out is the key with the
    ///         longest interval since it left. Thus, a move between the same two pages
    ///         builds no object again.
    ///     </para>
    /// </remarks>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TResult">The type of the object for each key.</typeparam>
    /// <param name="collection">The collection or view to project.</param>
    /// <param name="project">
    ///     Builds the object for one key. It runs one time for each
    ///     key that this code keeps.
    /// </param>
    /// <param name="onEvicted">
    ///     This receives an object that this code removed, and it is the position to
    ///     release the resources of that object. A projection that builds bindables
    ///     must dispose them here, or they continue after the rows that held them.
    ///     <para>
    ///         The callback runs after the transaction that removed the object, when
    ///         <c>ItemsCell</c> no longer holds the object and no transaction is open.
    ///         Thus, it can send, and each send is a transaction of its own.
    ///     </para>
    /// </param>
    /// <param name="retainedBeyondTheView">
    ///     The number of keys that left to keep objects for. The default is correct
    ///     for a screen with pages across a large collection. For performance, use a
    ///     larger value when a move back to a page is frequent, and a smaller value
    ///     when the objects are large.
    /// </param>
    /// <returns>
    ///     The projected objects and the path to release them. Bind a list control to
    ///     <c>CreateList</c> of a bindable factory with this object, and read
    ///     <c>ItemsCell</c> in the graph. Dispose this object with the other
    ///     resources of the caller.
    /// </returns>
    public static MappedItems<TResult> Map<TKey, TIdentity, TState, TResult>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TKey, TResult> project,
        Action<TResult> onEvicted,
        int retainedBeyondTheView = MappedItems.DefaultRetainedBeyondTheView)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: project, paramName: nameof(project));
        ThrowHelper.ThrowIfNull(argument: onEvicted, paramName: nameof(onEvicted));

        return CollectionViewUtility.MapImpl(
            collection: collection,
            project: project,
            retainedBeyondTheView: retainedBeyondTheView,
            onEvicted: onEvicted);
    }
}
