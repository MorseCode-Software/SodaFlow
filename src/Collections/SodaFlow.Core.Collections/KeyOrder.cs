using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace SodaFlow.Collections;

// That the type does not name the sort value type is the purpose of this type.
// Without it, a column header needs one view for each column and code to select
// between them, which builds a graph again at each click and does not sort a
// key set again.
/// <summary>
///     One order of the keys of a view, as a value. <c>SortBy</c> sorts on it.
/// </summary>
/// <remarks>
///     <para>
///         An order holds its own sort value type, thus this type does not name
///         that type. Two orders with sort values of different types have the
///         same type here, thus one cell can hold each one and a sort stage can
///         follow it. A column header that a user can click needs that.
///     </para>
///     <para>
///         Code out of this assembly cannot make one. Build them with the
///         factories here, which are the equivalent of the sort methods.
///         <c>SortBy</c> sorts on <c>By</c>, <c>SortByKey</c> sorts on
///         <c>ByKey</c>, and the other pairs agree in the same manner. An order is
///         not attached to the collection of its construction, and only to its
///         type parameters. Thus, each view of the same shape can use one order.
///     </para>
///     <para>
///         An order can have more than one level. <c>ThenBy</c> and the functions
///         with it return this order with one more level, and that level selects
///         only between keys that this order ranks equal. Examples are the name of
///         a holder with a balance, and the second column header that a user
///         clicks. The result is one order, as each other order is, thus it goes
///         in the same cell.
///     </para>
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
[PublicAPI]
public abstract class KeyOrder<TKey, TIdentity, TState>
    where TKey : notnull
    where TIdentity : notnull
{
    /// <summary>
    ///     This is internal, thus only this assembly can make one. The members below
    ///     it are the protocol between two stages. An order removes a type parameter,
    ///     and it is not an abstraction across implementations. Thus, a set that holds
    ///     one does not keep the sort value type through each signature that uses it.
    /// </summary>
    internal KeyOrder()
    {
    }

    /// <summary>
    ///     True when a state edit can change the position of a key in this order.
    /// </summary>
    /// <remarks>
    ///     It is false for an order that makes its sort value from the key or from the
    ///     identity only, and a state edit cannot change the key or the identity.
    ///     Thus, a stage does not sort a key again when it hears only that the key
    ///     changed. <see cref="ByKey()" /> is false, and <c>ByIdentity</c> is also
    ///     false. An order on a full-item selector from the caller is true, because
    ///     this code cannot see if that selector read the state that it got.
    /// </remarks>
    internal abstract bool DependsOnState { get; }

    /// <summary>
    ///     True when this code knows that <paramref name="other" /> orders the keys as
    ///     this order does.
    /// </summary>
    /// <param name="other">The order to compare against.</param>
    /// <returns>
    ///     True only when the two orders are the same and this code knows it. False
    ///     means that this code cannot show that the two are the same, and not that
    ///     the two are different.
    /// </returns>
    /// <remarks>
    ///     This lets a sort stage that gets a new order equal to the order that it
    ///     holds report nothing. An incorrect false costs one build. An incorrect true
    ///     leaves a list in the incorrect order, thus an implementation that cannot
    ///     give the answer must answer false.
    /// </remarks>
    internal abstract bool IsEquivalentTo(KeyOrder<TKey, TIdentity, TState> other);

    /// <summary>
    ///     The keys in this order, when this order is their order in the opposite
    ///     direction at each level. This code then reads the set that holds them from
    ///     its end, and does not sort them or make each sort value again.
    /// </summary>
    /// <param name="keys">
    ///     Keys in an order, which can be this order in the opposite
    ///     direction.
    /// </param>
    /// <param name="reversedKeys">
    ///     The same keys in this order, when this method
    ///     returns true.
    /// </param>
    /// <returns>True when this code put the keys in the opposite direction.</returns>
    /// <remarks>
    ///     This has the agreement of <see cref="IsEquivalentTo" />. Answer false when
    ///     the result is not sure, because the caller builds again at false and uses
    ///     the list at true.
    /// </remarks>
    internal abstract bool TryReverse(
        OrderedKeys<TKey, TIdentity, TState> keys,
        [NotNullWhen(true)] out OrderedKeys<TKey, TIdentity, TState>? reversedKeys);

    /// <summary>Orders by a value projected from each item.</summary>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="selector">Projects the sort value from an item.</param>
    /// <returns>The order.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="selector" /> is null.
    /// </exception>
    /// <remarks>
    ///     With no comparer, a string compares by ordinal, and not by the culture of
    ///     the thread. Each other type compares with its default comparer.
    ///     Two keys with equal sort values stay in the sequence of their arrival.
    ///     Thus, the type of the keys needs no order.
    /// </remarks>
    public static KeyOrder<TKey, TIdentity, TState> By<TSortKey>(Func<TIdentity, TState, TSortKey> selector)
    {
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));

        return By(
            selector: selector,
            sortComparer: DefaultOrderComparer<TSortKey>.Instance,
            keyComparer: ArrivalTieBreak<TKey>.Instance,
            isDescending: false);
    }

    /// <summary>Orders, descending, by a value projected from each item.</summary>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="selector">Projects the sort value from an item.</param>
    /// <returns>The order.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="selector" /> is null.
    /// </exception>
    /// <remarks>
    ///     With no comparer, a string compares by ordinal, and not by the culture of
    ///     the thread. Each other type compares with its default comparer.
    ///     Two keys with equal sort values stay in the sequence of their arrival.
    ///     Thus, the type of the keys needs no order.
    /// </remarks>
    public static KeyOrder<TKey, TIdentity, TState>
        ByDescending<TSortKey>(Func<TIdentity, TState, TSortKey> selector)
    {
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));

        return By(
            selector: selector,
            sortComparer: DefaultOrderComparer<TSortKey>.Instance,
            keyComparer: ArrivalTieBreak<TKey>.Instance,
            isDescending: true);
    }

    /// <summary>Orders by a value from each item, with explicit comparers.</summary>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="selector">Projects the sort value from an item.</param>
    /// <param name="sortComparer">Compares two projected sort values.</param>
    /// <param name="keyComparer">
    ///     Compares two keys with equal sort values. Two keys that this comparer
    ///     ranks equal stay in the sequence of their arrival.
    /// </param>
    /// <param name="isDescending">True when the sort uses the opposite direction.</param>
    /// <returns>The order.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="selector" />, <paramref name="sortComparer" />, or
    ///     <paramref name="keyComparer" /> is null.
    /// </exception>
    public static KeyOrder<TKey, TIdentity, TState> By<TSortKey>(
        Func<TIdentity, TState, TSortKey> selector,
        IComparer<TSortKey> sortComparer,
        IComparer<TKey> keyComparer,
        bool isDescending)
    {
        // TSortKey stays a generic parameter to the comparer, thus this code keeps
        // and compares each sort value as its own type and never boxes it.
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));
        ThrowHelper.ThrowIfNull(argument: sortComparer, paramName: nameof(sortComparer));
        ThrowHelper.ThrowIfNull(argument: keyComparer, paramName: nameof(keyComparer));

        return new SortKeyOrder<TKey, TIdentity, TState, TSortKey>(
            selector: (_, identity, state) => selector(arg1: identity, arg2: state),
            originalSelectorReference: selector,
            sortComparer: sortComparer,
            keyComparer: keyComparer,
            isDescending: isDescending);
    }

    /// <summary>
    ///     Orders by a value from each item, with a comparer for that value. Two keys
    ///     with equal sort values stay in the sequence of their arrival.
    /// </summary>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="selector">Projects the sort value from an item.</param>
    /// <param name="sortComparer">Compares two projected sort values.</param>
    /// <param name="isDescending">True when the sort uses the opposite direction.</param>
    /// <returns>The order.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="selector" /> or <paramref name="sortComparer" /> is null.
    /// </exception>
    /// <remarks>
    ///     This order compares no two keys, thus the type of the keys needs no order.
    ///     A key that an edit removes and then adds is a new arrival. The direction
    ///     applies to the sort values only.
    /// </remarks>
    public static KeyOrder<TKey, TIdentity, TState> By<TSortKey>(
        Func<TIdentity, TState, TSortKey> selector,
        IComparer<TSortKey> sortComparer,
        bool isDescending)
    {
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));
        ThrowHelper.ThrowIfNull(argument: sortComparer, paramName: nameof(sortComparer));

        return By(
            selector: selector,
            sortComparer: sortComparer,
            keyComparer: ArrivalTieBreak<TKey>.Instance,
            isDescending: isDescending);
    }

    /// <summary>
    ///     Orders by a value from the immutable part of each item only. A state edit
    ///     cannot change that part.
    /// </summary>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="selector">Projects the sort value from an identity.</param>
    /// <returns>The order.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="selector" /> is null.
    /// </exception>
    /// <remarks>
    ///     This gives the same order as <c>By</c> for the same values. For
    ///     performance, use it where the selector reads only the identity.
    ///     With no comparer, a string compares by ordinal, and not by the culture of
    ///     the thread. Each other type compares with its default comparer.
    ///     Two keys with equal sort values stay in the sequence of their arrival.
    ///     Thus, the type of the keys needs no order.
    /// </remarks>
    public static KeyOrder<TKey, TIdentity, TState> ByIdentity<TSortKey>(Func<TIdentity, TSortKey> selector)
    {
        // This order costs less to keep than By. A stage in this order does not
        // sort a key again when it hears only that the key changed, and the
        // construction of a stage never reads the state map. The selector does not
        // receive the state, thus a reader can test this property and does not use
        // a statement.
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));

        return ByIdentity(
            selector: selector,
            sortComparer: DefaultOrderComparer<TSortKey>.Instance,
            keyComparer: ArrivalTieBreak<TKey>.Instance,
            isDescending: false);
    }

    /// <summary>
    ///     Orders, descending, by a value from the immutable part of each item only.
    /// </summary>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="selector">Projects the sort value from an identity.</param>
    /// <returns>The order.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="selector" /> is null.
    /// </exception>
    /// <remarks>
    ///     With no comparer, a string compares by ordinal, and not by the culture of
    ///     the thread. Each other type compares with its default comparer.
    ///     Two keys with equal sort values stay in the sequence of their arrival.
    ///     Thus, the type of the keys needs no order.
    /// </remarks>
    public static KeyOrder<TKey, TIdentity, TState>
        ByIdentityDescending<TSortKey>(Func<TIdentity, TSortKey> selector)
    {
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));

        return ByIdentity(
            selector: selector,
            sortComparer: DefaultOrderComparer<TSortKey>.Instance,
            keyComparer: ArrivalTieBreak<TKey>.Instance,
            isDescending: true);
    }

    /// <summary>
    ///     Orders by a value from the immutable part of each item only. A state edit
    ///     cannot change that part.
    /// </summary>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="selector">Projects the sort value from an identity.</param>
    /// <param name="sortComparer">Compares two projected sort values.</param>
    /// <param name="keyComparer">
    ///     Compares two keys with equal sort values. Two keys that this comparer
    ///     ranks equal stay in the sequence of their arrival.
    /// </param>
    /// <param name="isDescending">True when the sort uses the opposite direction.</param>
    /// <returns>The order.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="selector" />, <paramref name="sortComparer" />, or
    ///     <paramref name="keyComparer" /> is null.
    /// </exception>
    public static KeyOrder<TKey, TIdentity, TState> ByIdentity<TSortKey>(
        Func<TIdentity, TSortKey> selector,
        IComparer<TSortKey> sortComparer,
        IComparer<TKey> keyComparer,
        bool isDescending)
    {
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));
        ThrowHelper.ThrowIfNull(argument: sortComparer, paramName: nameof(sortComparer));
        ThrowHelper.ThrowIfNull(argument: keyComparer, paramName: nameof(keyComparer));

        return new SortKeyOrder<TKey, TIdentity, TState, TSortKey>(
            selector: (_, identity) => selector(identity),
            originalSelectorReference: selector,
            sortComparer: sortComparer,
            keyComparer: keyComparer,
            isDescending: isDescending);
    }

    /// <summary>
    ///     Orders by a value from the immutable part of each item only, with a comparer
    ///     for that value. Two keys with equal sort values stay in the sequence of
    ///     their arrival.
    /// </summary>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="selector">Projects the sort value from an identity.</param>
    /// <param name="sortComparer">Compares two projected sort values.</param>
    /// <param name="isDescending">True when the sort uses the opposite direction.</param>
    /// <returns>The order.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="selector" /> or <paramref name="sortComparer" /> is null.
    /// </exception>
    /// <remarks>
    ///     This order compares no two keys, thus the type of the keys needs no order.
    ///     A key that an edit removes and then adds is a new arrival. The direction
    ///     applies to the sort values only.
    /// </remarks>
    public static KeyOrder<TKey, TIdentity, TState> ByIdentity<TSortKey>(
        Func<TIdentity, TSortKey> selector,
        IComparer<TSortKey> sortComparer,
        bool isDescending)
    {
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));
        ThrowHelper.ThrowIfNull(argument: sortComparer, paramName: nameof(sortComparer));

        return ByIdentity(
            selector: selector,
            sortComparer: sortComparer,
            keyComparer: ArrivalTieBreak<TKey>.Instance,
            isDescending: isDescending);
    }

    /// <summary>Orders by key, over any stage.</summary>
    /// <returns>The order.</returns>
    /// <remarks>
    ///     With no comparer, a string compares by ordinal, and not by the culture of
    ///     the thread. Each other type compares with its default comparer.
    ///     A key type with no order makes this call throw. Give such keys a
    ///     comparer, or sort by a value.
    /// </remarks>
    public static KeyOrder<TKey, TIdentity, TState> ByKey() =>
        ByKey(keyComparer: DefaultOrderComparer<TKey>.OfKeys(), isDescending: false);

    /// <summary>Orders by key, descending, over any stage.</summary>
    /// <returns>The order.</returns>
    /// <remarks>
    ///     With no comparer, a string compares by ordinal, and not by the culture of
    ///     the thread. Each other type compares with its default comparer.
    ///     A key type with no order makes this call throw. Give such keys a
    ///     comparer, or sort by a value.
    /// </remarks>
    public static KeyOrder<TKey, TIdentity, TState> ByKeyDescending() =>
        ByKey(keyComparer: DefaultOrderComparer<TKey>.OfKeys(), isDescending: true);

    /// <summary>Orders by key, over any stage, with an explicit comparer.</summary>
    /// <param name="keyComparer">The comparer to order keys by.</param>
    /// <param name="isDescending">True when the sort uses the opposite direction.</param>
    /// <returns>The order.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="keyComparer" /> is null.
    /// </exception>
    public static KeyOrder<TKey, TIdentity, TState> ByKey(IComparer<TKey> keyComparer, bool isDescending)
    {
        ThrowHelper.ThrowIfNull(argument: keyComparer, paramName: nameof(keyComparer));

        // The selector is a lambda and not a method group, thus each order from
        // this code shares one delegate instance. That lets this code identify two
        // orders with the same comparer as the same order, and two orders with the
        // same comparer in opposite directions as the reverse of each other. The
        // compiler caches a lambda that captures nothing. It caches a method group
        // only from C# 11, and this assembly also compiles at C# 10.
        Func<TKey, TIdentity, TKey> selector = static (key, _) => key;

        return new SortKeyOrder<TKey, TIdentity, TState, TKey>(
            selector: selector,
            originalSelectorReference: selector,
            sortComparer: keyComparer,
            keyComparer: keyComparer,
            isDescending: isDescending);
    }

    /// <summary>
    ///     Orders by arrival - the collection's own order, available over any
    ///     stage.
    /// </summary>
    /// <returns>The order.</returns>
    /// <remarks>
    ///     The items come in the sequence of their enumeration at the construction of
    ///     the collection, and then in the sequence of the edits that added them. A
    ///     key that an edit removes and then adds is a new arrival. With a sort, this
    ///     is the path from a cell back to no sort. It is the third state of a column
    ///     header that moves between ascending, descending, and off. This code never
    ///     compares the keys, thus an order of the keys is not necessary. It also
    ///     never reads a second level, because two keys never come at the same time.
    /// </remarks>
    public static KeyOrder<TKey, TIdentity, TState> ByArrival() => ArrivalOrder<TKey, TIdentity, TState>.Instance;

    /// <summary>This order, with its ties broken by a value projected from each item.</summary>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="selector">Projects the next level's sort value from an item.</param>
    /// <returns>
    ///     The refined order. This order does not change, and other code can use
    ///     it alone.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="selector" /> is null.
    /// </exception>
    /// <remarks>
    ///     This is the equivalent of <c>ThenBy</c> after <c>OrderBy</c>. The new level
    ///     selects only between keys that this order ranks equal. The key is the last
    ///     level, with the comparer of the first level.
    ///     With no comparer, a string compares by ordinal, and not by the culture of
    ///     the thread. Each other type compares with its default comparer.
    /// </remarks>
    public KeyOrder<TKey, TIdentity, TState> ThenBy<TSortKey>(Func<TIdentity, TState, TSortKey> selector)
    {
        // An order with one level or two levels keeps the sort value type of each
        // level to its comparer, and boxes nothing. An order with three levels or
        // more holds each sort value as an object. Thus, a level whose sort value
        // is a value type boxes it one time for each key that the order sorts. A
        // comparison allocates nothing.
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));

        return this.ThenBy(
            selector: selector,
            sortComparer: DefaultOrderComparer<TSortKey>.Instance,
            isDescending: false);
    }

    /// <summary>
    ///     This order, with its ties broken, descending, by a value projected
    ///     from each item.
    /// </summary>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="selector">Projects the next level's sort value from an item.</param>
    /// <returns>
    ///     The refined order. This order does not change, and other code can use
    ///     it alone.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="selector" /> is null.
    /// </exception>
    /// <remarks>
    ///     With no comparer, a string compares by ordinal, and not by the culture of
    ///     the thread. Each other type compares with its default comparer.
    /// </remarks>
    public KeyOrder<TKey, TIdentity, TState> ThenByDescending<TSortKey>(Func<TIdentity, TState, TSortKey> selector)
    {
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));

        return this.ThenBy(
            selector: selector,
            sortComparer: DefaultOrderComparer<TSortKey>.Instance,
            isDescending: true);
    }

    /// <summary>This order, with its ties broken by a value projected from each item.</summary>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="selector">Projects the next level's sort value from an item.</param>
    /// <param name="sortComparer">Compares two of the next level's sort values.</param>
    /// <param name="isDescending">
    ///     True when this level uses the opposite direction, at each direction of the
    ///     levels above it.
    /// </param>
    /// <returns>
    ///     The refined order. This order does not change, and other code can use
    ///     it alone.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="selector" /> or <paramref name="sortComparer" /> is null.
    /// </exception>
    /// <remarks>
    ///     There is no key comparer for this call. The key is the last level in each
    ///     order, and the construction of the first level selected the comparer for
    ///     it.
    /// </remarks>
    public KeyOrder<TKey, TIdentity, TState> ThenBy<TSortKey>(
        Func<TIdentity, TState, TSortKey> selector,
        IComparer<TSortKey> sortComparer,
        bool isDescending)
    {
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));
        ThrowHelper.ThrowIfNull(argument: sortComparer, paramName: nameof(sortComparer));

        return this.Then(
            next: new SortLevel<TKey, TIdentity, TState, TSortKey>(
                selector: (_, identity, state) => selector(arg1: identity, arg2: state),
                identitySelector: null,
                selectorReference: selector,
                comparer: sortComparer,
                isDescending: isDescending));
    }

    /// <summary>
    ///     This order, with a second level for keys with equal sort values, by a value
    ///     from the immutable part of each item only.
    /// </summary>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="selector">Projects the next level's sort value from an identity.</param>
    /// <returns>
    ///     The refined order. This order does not change, and other code can use
    ///     it alone.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="selector" /> is null.
    /// </exception>
    /// <remarks>
    ///     The refined order uses the identity only when this order also uses the
    ///     identity only.
    ///     One level that reads the state is sufficient to let a state edit move a
    ///     key.
    ///     With no comparer, a string compares by ordinal, and not by the culture of
    ///     the thread. Each other type compares with its default comparer.
    /// </remarks>
    public KeyOrder<TKey, TIdentity, TState> ThenByIdentity<TSortKey>(Func<TIdentity, TSortKey> selector)
    {
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));

        return this.ThenByIdentity(
            selector: selector,
            sortComparer: DefaultOrderComparer<TSortKey>.Instance,
            isDescending: false);
    }

    /// <summary>
    ///     This order, with a second level for keys with equal sort values,
    ///     descending, by a value from the immutable part of each item only.
    /// </summary>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="selector">Projects the next level's sort value from an identity.</param>
    /// <returns>
    ///     The refined order. This order does not change, and other code can use
    ///     it alone.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="selector" /> is null.
    /// </exception>
    /// <remarks>
    ///     With no comparer, a string compares by ordinal, and not by the culture of
    ///     the thread. Each other type compares with its default comparer.
    /// </remarks>
    public KeyOrder<TKey, TIdentity, TState> ThenByIdentityDescending<TSortKey>(Func<TIdentity, TSortKey> selector)
    {
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));

        return this.ThenByIdentity(
            selector: selector,
            sortComparer: DefaultOrderComparer<TSortKey>.Instance,
            isDescending: true);
    }

    /// <summary>
    ///     This order, with a second level for keys with equal sort values, by a value
    ///     from the immutable part of each item only.
    /// </summary>
    /// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
    /// <param name="selector">Projects the next level's sort value from an identity.</param>
    /// <param name="sortComparer">Compares two of the next level's sort values.</param>
    /// <param name="isDescending">
    ///     True when this level uses the opposite direction, at each direction of the
    ///     levels above it.
    /// </param>
    /// <returns>
    ///     The refined order. This order does not change, and other code can use
    ///     it alone.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="selector" /> or <paramref name="sortComparer" /> is null.
    /// </exception>
    public KeyOrder<TKey, TIdentity, TState> ThenByIdentity<TSortKey>(
        Func<TIdentity, TSortKey> selector,
        IComparer<TSortKey> sortComparer,
        bool isDescending)
    {
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));
        ThrowHelper.ThrowIfNull(argument: sortComparer, paramName: nameof(sortComparer));

        return this.Then(
            next: new SortLevel<TKey, TIdentity, TState, TSortKey>(
                selector: null,
                identitySelector: (_, identity) => selector(identity),
                selectorReference: selector,
                comparer: sortComparer,
                isDescending: isDescending));
    }

    /// <summary>
    ///     This order with one more level, and that level selects only between keys
    ///     that this order ranks equal.
    /// </summary>
    /// <typeparam name="TNext">The type of the sort value of the level.</typeparam>
    /// <param name="next">
    ///     The level, with the selector from the caller. This code compares two orders
    ///     with that selector, level by level.
    /// </param>
    /// <returns>The refined order.</returns>
    /// <remarks>
    ///     A level on the identity never receives the state. Thus, the combined order
    ///     can give a correct answer for a state edit that moves a key. This method is
    ///     internal and generic, because only the implementation knows its own sort
    ///     value type. An order with two levels needs the two types for a compare
    ///     operation with no boxing.
    /// </remarks>
    internal abstract KeyOrder<TKey, TIdentity, TState> Then<TNext>(SortLevel<TKey, TIdentity, TState, TNext> next);

    /// <summary>
    ///     A key set that holds <paramref name="keys" />, in this order.
    /// </summary>
    /// <param name="keys">
    ///     The keys to add. This code omits a key that the snapshot
    ///     does not have.
    /// </param>
    /// <param name="snapshot">The collection that gives the sort value of each key.</param>
    /// <returns>The set.</returns>
    /// <remarks>
    ///     This also lets a filter keep the order of its upstream collection and not
    ///     know the sort value of that order. The filter reads the order from the set
    ///     of the upstream, and gets a set that compares in the same manner and holds
    ///     the members that the filter keeps.
    ///     This method operates on all keys together and does not call
    ///     <see cref="OrderedKeys{TKey,TIdentity,TState}.Add" /> for each key, and
    ///     that is its purpose. One key at a time is n immutable writes, and each
    ///     write copies its path through the tree and allocates a wrapper. A stage
    ///     build had that cost. A build through a builder writes into nodes that are
    ///     not frozen and freezes them one time. That is two and one half times
    ///     faster, with one thirteenth of the allocation, on the criteria change in
    ///     <c>KeyedCollectionViewBenchmarks</c>.
    ///     A build stays expensive, and no code here can change that. A build of an
    ///     immutable tree costs one allocation for each node, and the same view from
    ///     LINQ sorts an array with no allocation. Thus, a change of criteria stays
    ///     some times more expensive than the same result with no chain, and the
    ///     documentation tells a reader to debounce a criteria from a keystroke.
    /// </remarks>
    internal abstract OrderedKeys<TKey, TIdentity, TState> CreateFrom(
        IEnumerable<TKey> keys,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot);

    internal abstract KeyOrder<TKey, TIdentity, TState> With(IEqualityComparer<TKey> keyEqualityComparer);
}
