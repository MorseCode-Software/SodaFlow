using System;
using JetBrains.Annotations;

namespace SodaFlow.Collections;

/// <summary>
///     The C# surface of the fold over a collection. A fold gives one cell from
///     the items that a collection holds. A total of a balance and a count of the
///     items of a view are two of them.
/// </summary>
[PublicAPI]
public static class CollectionFoldExtensionMethods
{
    /// <summary>
    ///     Folds each item into one cell, and keeps that cell current as the
    ///     collection changes.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TAccumulate">The type of the value that the fold gives.</typeparam>
    /// <param name="collection">The collection or view to fold.</param>
    /// <param name="select">
    ///     The part of an item that this fold adds, from its identity and its state,
    ///     such as a balance.
    /// </param>
    /// <param name="zero">
    ///     The value for no items, which must be the identity of
    ///     <paramref name="add" />.
    /// </param>
    /// <param name="add">Adds the value of one item to the accumulated value.</param>
    /// <param name="subtract">
    ///     Removes the value of one item from the accumulated value. It must remove
    ///     each value that <paramref name="add" /> includes.
    /// </param>
    /// <returns>A cell with the folded value of the items that the collection holds.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" />, <paramref name="select" />,
    ///     <paramref name="add" />, or <paramref name="subtract" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         <paramref name="add" /> and <paramref name="subtract" /> must make a
    ///         group with <paramref name="zero" />: <paramref name="subtract" /> must
    ///         remove each value that <paramref name="add" /> includes, and
    ///         <paramref name="zero" /> changes no value. A sum and a count are
    ///         groups. A maximum is not one, because no function removes a value from
    ///         a maximum, and this operation cannot give one. Use
    ///         <see
    ///             cref="OrderedFold{TKey,TIdentity,TState,TAccumulate}(ReactiveCollection{TKey,TIdentity,TState},Func{TIdentity,TState,TAccumulate},TAccumulate,Func{TAccumulate,TAccumulate,TAccumulate})" />
    ///         for that. The group must also be commutative: this code adds and
    ///         subtracts in the sequence of the keys of a change.
    ///     </para>
    ///     <para>
    ///         The fold does not follow the order of a view. A value can depend on the
    ///         order, such as a comparison of each item with the item before it. For such
    ///         a value, use
    ///         <see
    ///             cref="OrderedFold{TKey,TIdentity,TState,TAccumulate}(ReactiveCollection{TKey,TIdentity,TState},Func{TIdentity,TState,TAccumulate},TAccumulate,Func{TAccumulate,TAccumulate,TAccumulate})" />.
    ///     </para>
    ///     <para>
    ///         <typeparamref name="TAccumulate" /> is the type of the caller, thus a
    ///         group gives more than a sum. A pair of a sum and a count, with a Map
    ///         after it, gives an average.
    ///         A map of one counter for each group gives a count for each group, where
    ///         <paramref name="add" /> adds one to a counter and
    ///         <paramref name="subtract" /> removes one. A select of 1 or 0 counts the
    ///         items that a condition accepts, with no Filter stage. Where
    ///         <paramref name="add" /> and <paramref name="subtract" /> are one
    ///         function, such as exclusive or, the value is a fingerprint of the
    ///         states.
    ///     </para>
    ///     <para>
    ///         A view folds its own items. The fold of a Filter stage adds an item as
    ///         the filter accepts it, and removes the item as the filter refuses it.
    ///         Thus, the value follows the view and not the store.
    ///     </para>
    ///     <para>
    ///         A floating-point type is a group that loses precision. Each edit adds
    ///         one operation to the value. Thus, a long sequence of edits can move the
    ///         value away from the sum of the items. Fold a decimal, or an integer of
    ///         the smallest unit, where that matters:
    ///         the Accounts sample holds a balance in cents for this cause.
    ///     </para>
    /// </remarks>
    public static Cell<TAccumulate> UnorderedFold<TKey, TIdentity, TState, TAccumulate>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TIdentity, TState, TAccumulate> select,
        TAccumulate zero,
        Func<TAccumulate, TAccumulate, TAccumulate> add,
        Func<TAccumulate, TAccumulate, TAccumulate> subtract)
        where TKey : notnull
        where TIdentity : notnull
    {
        // The cost of one edit is the count of the keys in that edit, and not the
        // count of the items. Each change carries the states before it and the
        // states after it. Thus, this code removes the previous value of a key and
        // adds the new one. A fold written by hand usually reads the store again,
        // which is O(n) for each edit.
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: select, paramName: nameof(select));
        ThrowHelper.ThrowIfNull(argument: add, paramName: nameof(add));
        ThrowHelper.ThrowIfNull(argument: subtract, paramName: nameof(subtract));

        return CollectionFoldUtility.FoldImpl(
            collection: collection,
            select: select,
            zero: zero,
            add: add,
            subtract: subtract);
    }

    /// <summary>
    ///     Folds the identity of each item into one cell, and keeps that cell current
    ///     as the collection adds and removes items.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TAccumulate">The type of the value that the fold gives.</typeparam>
    /// <param name="collection">The collection or view to fold.</param>
    /// <param name="select">The part of an identity that this fold adds.</param>
    /// <param name="zero">
    ///     The value for no items, which must be the identity of
    ///     <paramref name="add" />.
    /// </param>
    /// <param name="add">Adds the value of one item to the accumulated value.</param>
    /// <param name="subtract">
    ///     Removes the value of one item from the accumulated value. It must remove
    ///     each value that <paramref name="add" /> includes.
    /// </param>
    /// <returns>A cell with the folded value of the items that the collection holds.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" />, <paramref name="select" />,
    ///     <paramref name="add" />, or <paramref name="subtract" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         This gives the same value as
    ///         <see
    ///             cref="UnorderedFold{TKey,TIdentity,TState,TAccumulate}(ReactiveCollection{TKey,TIdentity,TState},Func{TIdentity,TState,TAccumulate},TAccumulate,Func{TAccumulate,TAccumulate,TAccumulate},Func{TAccumulate,TAccumulate,TAccumulate})" />
    ///         with a select that reads only the identity. For performance, use this
    ///         fold where the select reads only the identity. The cell sends no value
    ///         at an edit of a state.
    ///     </para>
    ///     <para>
    ///         A count of the items, and a count for each group of an identity, are
    ///         the usual examples. The rules of <paramref name="add" />,
    ///         <paramref name="subtract" />, and <paramref name="zero" /> are the
    ///         rules of UnorderedFold. This fold also does not follow the order of a
    ///         view. The remarks of UnorderedFold say what to use for a value that
    ///         depends on the order.
    ///     </para>
    ///     <para>
    ///         A slice can name a key that stays in its window as a removal and an
    ///         add. An edit of a state that moves the keys of the window does this.
    ///         The cell then sends a value that is equal to its previous value.
    ///     </para>
    /// </remarks>
    public static Cell<TAccumulate> UnorderedFoldByIdentity<TKey, TIdentity, TState, TAccumulate>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TIdentity, TAccumulate> select,
        TAccumulate zero,
        Func<TAccumulate, TAccumulate, TAccumulate> add,
        Func<TAccumulate, TAccumulate, TAccumulate> subtract)
        where TKey : notnull
        where TIdentity : notnull
    {
        // This fold costs less to keep than UnorderedFold. An edit of a state cannot change
        // an identity, thus this fold reads only the changes that add or remove an
        // item. The cost of an edit of a state here is one test. The select
        // receives the identity and not the state, thus it cannot read the state
        // that it says it does not read.
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: select, paramName: nameof(select));
        ThrowHelper.ThrowIfNull(argument: add, paramName: nameof(add));
        ThrowHelper.ThrowIfNull(argument: subtract, paramName: nameof(subtract));

        return CollectionFoldUtility.FoldByIdentityImpl(
            collection: collection,
            select: select,
            zero: zero,
            add: add,
            subtract: subtract);
    }

    /// <summary>
    ///     Folds the value of each item into one cell, in the order of the
    ///     collection, and keeps that cell current as the collection changes.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TAccumulate">The type of the value that the fold gives.</typeparam>
    /// <param name="collection">The collection or view to fold.</param>
    /// <param name="select">
    ///     The value of an item, from its identity and its state, such as a score
    ///     or a name.
    /// </param>
    /// <param name="zero">The value for no items.</param>
    /// <param name="combine">
    ///     Combines the value of the items before with the value of the items
    ///     after. It must be associative.
    /// </param>
    /// <returns>
    ///     A cell with the values of the items that the collection holds, combined
    ///     in the order of the collection.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" />, <paramref name="select" />, or
    ///     <paramref name="combine" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         The value is <c>combine(combine(v1, v2), v3)</c> for the items 1, 2,
    ///         and 3 of the collection, in its order. <paramref name="combine" />
    ///         must be associative: <c>combine(combine(a, b), c)</c> must be equal
    ///         to <c>combine(a, combine(b, c))</c>. It need not be commutative, thus
    ///         the order of the view counts. A maximum, a minimum, the first item
    ///         that agrees with a condition, and text in the order of the view are
    ///         examples.
    ///     </para>
    ///     <para>
    ///         <paramref name="zero" /> is the value of an empty collection. The fold
    ///         combines only the values of items. Thus, <paramref name="zero" /> need
    ///         not be an identity of <paramref name="combine" />. A maximum can use a
    ///         value that tells that there are no items, such as null.
    ///     </para>
    ///     <para>
    ///         An edit of one item calls <paramref name="combine" /> approximately
    ///         two times the binary logarithm of the count of the items. A reset of
    ///         the view, such as a new sort order, calls <paramref name="select" />
    ///         one time for each item. The fold keeps one node for each item. For a
    ///         sum or a count, use
    ///         <see
    ///             cref="UnorderedFold{TKey,TIdentity,TState,TAccumulate}(ReactiveCollection{TKey,TIdentity,TState},Func{TIdentity,TState,TAccumulate},TAccumulate,Func{TAccumulate,TAccumulate,TAccumulate},Func{TAccumulate,TAccumulate,TAccumulate})" />,
    ///         which keeps one value.
    ///     </para>
    ///     <para>
    ///         Use this fold for a value of a fixed size. Text or a list of each item
    ///         grows with the view, and each edit then copies it again.
    ///     </para>
    ///     <para>
    ///         A view folds its own items, in its own order. Thus, the value follows
    ///         a filter, a sort, and a window.
    ///     </para>
    /// </remarks>
    public static Cell<TAccumulate> OrderedFold<TKey, TIdentity, TState, TAccumulate>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TIdentity, TState, TAccumulate> select,
        TAccumulate zero,
        Func<TAccumulate, TAccumulate, TAccumulate> combine)
        where TKey : notnull
        where TIdentity : notnull
    {
        // The fold keeps a balanced tree over the positions of the view, with the
        // combined value of each branch. Thus, an edit combines again only the
        // nodes on one path from the root.
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: select, paramName: nameof(select));
        ThrowHelper.ThrowIfNull(argument: combine, paramName: nameof(combine));

        return CollectionOrderedFoldUtility.OrderedFoldImpl(
            collection: collection,
            select: select,
            zero: zero,
            combine: combine);
    }

    /// <summary>
    ///     Folds the value of the identity of each item into one cell, in the order
    ///     of the collection, and keeps that cell current as the collection adds,
    ///     removes, and moves items.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TAccumulate">The type of the value that the fold gives.</typeparam>
    /// <param name="collection">The collection or view to fold.</param>
    /// <param name="select">The value of an item, from its identity.</param>
    /// <param name="zero">The value for no items.</param>
    /// <param name="combine">
    ///     Combines the value of the items before with the value of the items
    ///     after. It must be associative.
    /// </param>
    /// <returns>
    ///     A cell with the values of the items that the collection holds, combined
    ///     in the order of the collection.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" />, <paramref name="select" />, or
    ///     <paramref name="combine" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         This gives the same value as
    ///         <see
    ///             cref="OrderedFold{TKey,TIdentity,TState,TAccumulate}(ReactiveCollection{TKey,TIdentity,TState},Func{TIdentity,TState,TAccumulate},TAccumulate,Func{TAccumulate,TAccumulate,TAccumulate})" />
    ///         with a select that reads only the identity. The rules of
    ///         <paramref name="combine" /> and <paramref name="zero" /> are the
    ///         rules of OrderedFold.
    ///     </para>
    ///     <para>
    ///         An edit of a state that moves no item sends no value. An edit that
    ///         moves an item moves its value, and does not call
    ///         <paramref name="select" />. Thus, the names of the items in the order
    ///         of a sort by score change only when an item moves.
    ///     </para>
    /// </remarks>
    public static Cell<TAccumulate> OrderedFoldByIdentity<TKey, TIdentity, TState, TAccumulate>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TIdentity, TAccumulate> select,
        TAccumulate zero,
        Func<TAccumulate, TAccumulate, TAccumulate> combine)
        where TKey : notnull
        where TIdentity : notnull
    {
        // This fold reads only the changes that move a key, because an edit of a
        // state cannot change an identity. The select receives the identity and
        // not the state, thus it cannot read the state that it says it does not
        // read.
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: select, paramName: nameof(select));
        ThrowHelper.ThrowIfNull(argument: combine, paramName: nameof(combine));

        return CollectionOrderedFoldUtility.OrderedFoldByIdentityImpl(
            collection: collection,
            select: select,
            zero: zero,
            combine: combine);
    }

    /// <summary>
    ///     The previous name of
    ///     <see cref="UnorderedFold{TKey,TIdentity,TState,TAccumulate}(ReactiveCollection{TKey,TIdentity,TState},Func{TIdentity,TState,TAccumulate},TAccumulate,Func{TAccumulate,TAccumulate,TAccumulate},Func{TAccumulate,TAccumulate,TAccumulate})" />,
    ///     which gives the same cell.
    /// </summary>
    /// <inheritdoc cref="UnorderedFold{TKey,TIdentity,TState,TAccumulate}(ReactiveCollection{TKey,TIdentity,TState},Func{TIdentity,TState,TAccumulate},TAccumulate,Func{TAccumulate,TAccumulate,TAccumulate},Func{TAccumulate,TAccumulate,TAccumulate})" />
    [Obsolete("Use UnorderedFold, which gives the same cell. The new name says that this fold does not follow the order of a view.")]
    public static Cell<TAccumulate> Fold<TKey, TIdentity, TState, TAccumulate>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TIdentity, TState, TAccumulate> select,
        TAccumulate zero,
        Func<TAccumulate, TAccumulate, TAccumulate> add,
        Func<TAccumulate, TAccumulate, TAccumulate> subtract)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: select, paramName: nameof(select));
        ThrowHelper.ThrowIfNull(argument: add, paramName: nameof(add));
        ThrowHelper.ThrowIfNull(argument: subtract, paramName: nameof(subtract));

        return CollectionFoldUtility.FoldImpl(
            collection: collection,
            select: select,
            zero: zero,
            add: add,
            subtract: subtract);
    }

    /// <summary>
    ///     The previous name of
    ///     <see cref="UnorderedFoldByIdentity{TKey,TIdentity,TState,TAccumulate}(ReactiveCollection{TKey,TIdentity,TState},Func{TIdentity,TAccumulate},TAccumulate,Func{TAccumulate,TAccumulate,TAccumulate},Func{TAccumulate,TAccumulate,TAccumulate})" />,
    ///     which gives the same cell.
    /// </summary>
    /// <inheritdoc cref="UnorderedFoldByIdentity{TKey,TIdentity,TState,TAccumulate}(ReactiveCollection{TKey,TIdentity,TState},Func{TIdentity,TAccumulate},TAccumulate,Func{TAccumulate,TAccumulate,TAccumulate},Func{TAccumulate,TAccumulate,TAccumulate})" />
    [Obsolete("Use UnorderedFoldByIdentity, which gives the same cell. The new name says that this fold does not follow the order of a view.")]
    public static Cell<TAccumulate> FoldByIdentity<TKey, TIdentity, TState, TAccumulate>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TIdentity, TAccumulate> select,
        TAccumulate zero,
        Func<TAccumulate, TAccumulate, TAccumulate> add,
        Func<TAccumulate, TAccumulate, TAccumulate> subtract)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: select, paramName: nameof(select));
        ThrowHelper.ThrowIfNull(argument: add, paramName: nameof(add));
        ThrowHelper.ThrowIfNull(argument: subtract, paramName: nameof(subtract));

        return CollectionFoldUtility.FoldByIdentityImpl(
            collection: collection,
            select: select,
            zero: zero,
            add: add,
            subtract: subtract);
    }
}
