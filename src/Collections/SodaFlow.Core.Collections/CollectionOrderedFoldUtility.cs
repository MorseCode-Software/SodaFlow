using System;

namespace SodaFlow.Collections;

/// <summary>
///     The incremental ordered fold over a collection. The C# wrapper and the F#
///     wrapper use it through their own surfaces.
/// </summary>
/// <remarks>
///     <para>
///         The fold keeps an immutable balanced tree over the positions of the
///         view. Each node holds the value of one item and the combined value of
///         its branch.
///         <see cref="ReactiveCollection{TKey,TIdentity,TState}.KeyChangesStream" />
///         gives each insert, removal, move, and update with its position. Thus,
///         the tree needs no key, and one operation combines again only the nodes
///         on one path from the root. One operation calls <c>combine</c>
///         approximately two times for each level of the tree.
///     </para>
///     <para>
///         <c>combine</c> must be associative. It need not be commutative,
///         because the tree keeps the order of the view. <c>empty</c> is the value
///         of an empty view, and it need not be an identity of <c>combine</c>,
///         because the tree combines only the values of items.
///     </para>
///     <para>
///         A reset builds the tree again from the keys of the change. A change with
///         so many operations that their paths cost more than a build also builds
///         again. See <see cref="IsWide{TKey,TIdentity,TState,TValue}" />.
///     </para>
/// </remarks>
internal static class CollectionOrderedFoldUtility
{
    /// <summary>
    ///     Folds each item of a collection into one cell, in the order of the
    ///     collection, and keeps that cell current with the changes of the
    ///     collection.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TAccumulate">The type of the value that the fold gives.</typeparam>
    /// <param name="collection">The collection to fold.</param>
    /// <param name="select">
    ///     The value of an item, from its identity and its state.
    /// </param>
    /// <param name="empty">The value for no items.</param>
    /// <param name="combine">
    ///     Combines the value of the items before with the value of the items
    ///     after. It must be associative.
    /// </param>
    /// <returns>A cell with the folded value of the items, in their order.</returns>
    internal static Cell<TAccumulate> OrderedFoldImpl<TKey, TIdentity, TState, TAccumulate>(
        ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TIdentity, TState, TAccumulate> select,
        TAccumulate empty,
        Func<TAccumulate, TAccumulate, TAccumulate> combine)
        where TKey : notnull
        where TIdentity : notnull =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                OrderedFold(
                    transaction: transaction,
                    collection: state.Collection,
                    select: state.Select,
                    empty: state.Empty,
                    combine: state.Combine),
            state: (Collection: collection, Select: select, Empty: empty, Combine: combine));

    /// <summary>
    ///     Folds the identity of each item of a collection into one cell, in the
    ///     order of the collection. The cell stays current with each change that
    ///     moves a key.
    /// </summary>
    /// <remarks>
    ///     An identity is constant while the collection has its key. Thus, only a
    ///     change that adds, removes, or moves a key can change this value. The fold
    ///     drops each change that moves no key, and the cell sends no value at such
    ///     a change. A move takes the value of its key along, and the fold does not
    ///     call <paramref name="select" /> for it.
    /// </remarks>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <typeparam name="TAccumulate">The type of the value that the fold gives.</typeparam>
    /// <param name="collection">The collection to fold.</param>
    /// <param name="select">The value of an item, from its identity.</param>
    /// <param name="empty">The value for no items.</param>
    /// <param name="combine">
    ///     Combines the value of the items before with the value of the items
    ///     after. It must be associative.
    /// </param>
    /// <returns>A cell with the folded value of the items, in their order.</returns>
    internal static Cell<TAccumulate> OrderedFoldByIdentityImpl<TKey, TIdentity, TState, TAccumulate>(
        ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TIdentity, TAccumulate> select,
        TAccumulate empty,
        Func<TAccumulate, TAccumulate, TAccumulate> combine)
        where TKey : notnull
        where TIdentity : notnull =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                OrderedFoldByIdentity(
                    transaction: transaction,
                    collection: state.Collection,
                    select: state.Select,
                    empty: state.Empty,
                    combine: state.Combine),
            state: (Collection: collection, Select: select, Empty: empty, Combine: combine));

    private static Cell<TAccumulate> OrderedFold<TKey, TIdentity, TState, TAccumulate>(
        TransactionInternal transaction,
        ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TIdentity, TState, TAccumulate> select,
        TAccumulate empty,
        Func<TAccumulate, TAccumulate, TAccumulate> combine)
        where TKey : notnull
        where TIdentity : notnull
    {
        OrderedFoldTree<TAccumulate> tree = new(combine);
        RootCollection<TKey, TIdentity, TState> root = collection.Root;

        // The first value comes from the keys of the collection and the store, as the cells for
        // one item of a view get theirs. The sample is lazy for the same cause as in the fold of
        // CollectionFoldUtility. The keys give the order, and the store gives the parts of each
        // item. The store of the root holds each key of a view.
        LazySample<OrderedFoldNode<TAccumulate>?> initial =
            collection.KeysCell.SampleLazyMapped(
                transaction: transaction,
                f: keys =>
                    Build(
                        tree: tree,
                        keys: keys,
                        snapshot: root.SnapshotCell.SampleImpl(),
                        select: select));

        // A stage can send a change with no operation that is not a reset. That change moves no
        // key and changes no value, thus the fold drops it.
        return collection.KeyChangesStream
            .FilterImpl(static change => change.IsReset || change.Operations.Count > 0)
            .AccumLazyImpl(
                initialState: initial,
                f: (change, node) =>
                    Apply(
                        tree: tree,
                        change: change,
                        node: node,
                        select: select))
            .MapImpl(node => node is null ? empty : node.Combined);
    }

    private static Cell<TAccumulate> OrderedFoldByIdentity<TKey, TIdentity, TState, TAccumulate>(
        TransactionInternal transaction,
        ReactiveCollection<TKey, TIdentity, TState> collection,
        Func<TIdentity, TAccumulate> select,
        TAccumulate empty,
        Func<TAccumulate, TAccumulate, TAccumulate> combine)
        where TKey : notnull
        where TIdentity : notnull
    {
        OrderedFoldTree<TAccumulate> tree = new(combine);
        RootCollection<TKey, TIdentity, TState> root = collection.Root;

        // The sample is lazy for the same cause as in OrderedFold.
        LazySample<OrderedFoldNode<TAccumulate>?> initial =
            collection.KeysCell.SampleLazyMapped(
                transaction: transaction,
                f: keys =>
                    BuildFromIdentities(
                        tree: tree,
                        keys: keys,
                        snapshot: root.SnapshotCell.SampleImpl(),
                        select: select));

        // A reset always moves keys. An edit of a state that moves no key gives only updates, and
        // an update cannot change an identity. Thus, this filter drops each change that cannot
        // change the value.
        return collection.KeyChangesStream
            .FilterImpl(static change => change.MovesKeys)
            .AccumLazyImpl(
                initialState: initial,
                f: (change, node) =>
                    ApplyIdentities(
                        tree: tree,
                        change: change,
                        node: node,
                        select: select))
            .MapImpl(node => node is null ? empty : node.Combined);
    }

    /// <summary>The tree after one change.</summary>
    /// <remarks>
    ///     The operations come in sequence, and the index of each operation is
    ///     correct for the keys after the operations before it. Thus, this code
    ///     applies them in sequence to the tree. A move is a removal and an insert,
    ///     and it gets the new value of its key, because the edit of a value moves a
    ///     key.
    /// </remarks>
    private static OrderedFoldNode<TAccumulate>? Apply<TKey, TIdentity, TState, TAccumulate>(
        OrderedFoldTree<TAccumulate> tree,
        CollectionViewChange<TKey, TIdentity, TState> change,
        OrderedFoldNode<TAccumulate>? node,
        Func<TIdentity, TState, TAccumulate> select)
        where TKey : notnull
        where TIdentity : notnull
    {
        if (change.IsReset || IsWide(change: change, node: node))
        {
            return Build(tree: tree, keys: change.Keys, snapshot: change.After, select: select);
        }

        OrderedFoldNode<TAccumulate>? result = node;

        // ReSharper disable once ForCanBeConvertedToForeach - A foreach boxes the enumerator of an interface type.
        // ReSharper disable once LoopCanBeConvertedToQuery - A query boxes the same enumerator.
        for (int index = 0; index < change.Operations.Count; index++)
        {
            ViewOperation<TKey> operation = change.Operations[index];

            result = operation switch
            {
                ViewInsert<TKey> insert =>
                    tree.Insert(
                        node: result,
                        index: insert.Index,
                        value: ValueOf(snapshot: change.After, key: insert.Key, select: select)),
                ViewRemove<TKey> remove => tree.Remove(node: result, index: remove.Index, removed: out _),
                ViewMove<TKey> move =>
                    tree.Insert(
                        node: tree.Remove(node: result, index: move.FromIndex, removed: out _),
                        index: move.ToIndex,
                        value: ValueOf(snapshot: change.After, key: move.Key, select: select)),
                ViewUpdate<TKey> update =>
                    tree.Replace(
                        node: result,
                        index: update.Index,
                        value: ValueOf(snapshot: change.After, key: update.Key, select: select)),
                _ => throw new InvalidOperationException($"The operation {operation.GetType().Name} is not known.")
            };
        }

        return result;
    }

    /// <summary>The tree after one change that moves keys.</summary>
    /// <remarks>
    ///     An update cannot change an identity, thus this code skips it. A move keeps
    ///     the value that the key had, and does not call
    ///     <paramref name="select" />. A removal and then an insert of one key can
    ///     replace its identity, thus the insert gets a new value.
    /// </remarks>
    private static OrderedFoldNode<TAccumulate>? ApplyIdentities<TKey, TIdentity, TState, TAccumulate>(
        OrderedFoldTree<TAccumulate> tree,
        CollectionViewChange<TKey, TIdentity, TState> change,
        OrderedFoldNode<TAccumulate>? node,
        Func<TIdentity, TAccumulate> select)
        where TKey : notnull
        where TIdentity : notnull
    {
        if (change.IsReset || IsWide(change: change, node: node))
        {
            return BuildFromIdentities(tree: tree, keys: change.Keys, snapshot: change.After, select: select);
        }

        OrderedFoldNode<TAccumulate>? result = node;

        // ReSharper disable once ForCanBeConvertedToForeach - A foreach boxes the enumerator of an interface type.
        for (int index = 0; index < change.Operations.Count; index++)
        {
            ViewOperation<TKey> operation = change.Operations[index];

            switch (operation)
            {
                case ViewInsert<TKey> insert:
                    result =
                        tree.Insert(
                            node: result,
                            index: insert.Index,
                            value: select(IdentityOf(snapshot: change.After, key: insert.Key)));

                    break;

                case ViewRemove<TKey> remove:
                    result = tree.Remove(node: result, index: remove.Index, removed: out _);

                    break;

                case ViewMove<TKey> move:
                    OrderedFoldNode<TAccumulate>? without =
                        tree.Remove(node: result, index: move.FromIndex, removed: out TAccumulate moved);

                    result = tree.Insert(node: without, index: move.ToIndex, value: moved);

                    break;
            }
        }

        return result;
    }

    /// <summary>
    ///     True when the paths of the operations of a change cost more than a new
    ///     build of the tree.
    /// </summary>
    /// <remarks>
    ///     One operation makes a new node and calls <c>combine</c> at each level of
    ///     the tree, thus its cost is about the height. A build makes one node and
    ///     calls <c>combine</c> one or two times for each item, and it calls
    ///     <c>select</c> one time for each item. Thus, this code builds again when the
    ///     count of the operations times the height is more than the count of the
    ///     items. A filter or a window that moves many keys can send such a change.
    ///     <para>
    ///         The height is the height of the tree before the change, or the
    ///         height of a balanced tree of the items after it, whichever is more.
    ///         Thus, many inserts into a small tree also build again.
    ///     </para>
    /// </remarks>
    private static bool IsWide<TKey, TIdentity, TState, TValue>(
        CollectionViewChange<TKey, TIdentity, TState> change,
        OrderedFoldNode<TValue>? node)
        where TKey : notnull
        where TIdentity : notnull =>
        (long)change.Operations.Count
        * Math.Max(val1: OrderedFoldNode<TValue>.HeightOf(node), val2: LevelsFor(change.Keys.Count))
        > change.Keys.Count;

    /// <summary>The count of the levels of a balanced tree of a count of items.</summary>
    private static int LevelsFor(int count)
    {
        int levels = 0;

        for (int remaining = count; remaining > 0; remaining >>= 1)
        {
            levels++;
        }

        return levels;
    }

    private static OrderedFoldNode<TAccumulate>? Build<TKey, TIdentity, TState, TAccumulate>(
        OrderedFoldTree<TAccumulate> tree,
        OrderedKeys<TKey, TIdentity, TState> keys,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot,
        Func<TIdentity, TState, TAccumulate> select)
        where TKey : notnull
        where TIdentity : notnull
    {
        TAccumulate[] values = new TAccumulate[keys.Count];
        int position = 0;

        foreach (TKey key in keys)
        {
            values[position] = ValueOf(snapshot: snapshot, key: key, select: select);
            position++;
        }

        return tree.Build(values);
    }

    private static OrderedFoldNode<TAccumulate>? BuildFromIdentities<TKey, TIdentity, TState, TAccumulate>(
        OrderedFoldTree<TAccumulate> tree,
        OrderedKeys<TKey, TIdentity, TState> keys,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot,
        Func<TIdentity, TAccumulate> select)
        where TKey : notnull
        where TIdentity : notnull
    {
        TAccumulate[] values = new TAccumulate[keys.Count];
        int position = 0;

        foreach (TKey key in keys)
        {
            values[position] = select(IdentityOf(snapshot: snapshot, key: key));
            position++;
        }

        return tree.Build(values);
    }

    /// <summary>The value of a key that the snapshot must have.</summary>
    /// <remarks>
    ///     An operation names a key that the change gives to the view, and the
    ///     <c>After</c> of the change holds each such key. Thus, a key with no item
    ///     here is a defect of this assembly, and this code does not skip it.
    /// </remarks>
    private static TAccumulate ValueOf<TKey, TIdentity, TState, TAccumulate>(
        CollectionSnapshot<TKey, TIdentity, TState> snapshot,
        TKey key,
        Func<TIdentity, TState, TAccumulate> select)
        where TKey : notnull
        where TIdentity : notnull =>
        snapshot.TryGetHalves(key: key, identity: out TIdentity? identity, state: out TState? state)
            ? select(arg1: identity, arg2: state)
            : throw new InvalidOperationException($"Key '{key}' has no item in the snapshot.");

    /// <summary>The identity of a key that the snapshot must have.</summary>
    /// <remarks>The remarks of <see cref="ValueOf{TKey,TIdentity,TState,TAccumulate}" /> apply.</remarks>
    private static TIdentity IdentityOf<TKey, TIdentity, TState>(
        CollectionSnapshot<TKey, TIdentity, TState> snapshot,
        TKey key)
        where TKey : notnull
        where TIdentity : notnull =>
        snapshot.TryGetIdentity(key: key, identity: out TIdentity? identity)
            ? identity
            : throw new InvalidOperationException($"Key '{key}' has no identity in the snapshot.");
}

/// <summary>
///     One node of the tree of an ordered fold. The node never changes, thus a
///     transaction that fails leaves the tree of the last transaction as it was.
/// </summary>
/// <typeparam name="TValue">The type of the values.</typeparam>
internal sealed class OrderedFoldNode<TValue>
{
    internal OrderedFoldNode(
        TValue value,
        TValue combined,
        OrderedFoldNode<TValue>? left,
        OrderedFoldNode<TValue>? right)
    {
        this.Value = value;
        this.Combined = combined;
        this.Left = left;
        this.Right = right;
        this.Count = 1 + CountOf(left) + CountOf(right);
        this.Height = 1 + Math.Max(val1: HeightOf(left), val2: HeightOf(right));
    }

    /// <summary>The value of the item at this position.</summary>
    internal TValue Value { get; }

    /// <summary>
    ///     The values of the items of this branch, from the first to the last,
    ///     combined.
    /// </summary>
    internal TValue Combined { get; }

    /// <summary>The branch of the items before this one.</summary>
    internal OrderedFoldNode<TValue>? Left { get; }

    /// <summary>The branch of the items after this one.</summary>
    internal OrderedFoldNode<TValue>? Right { get; }

    /// <summary>The count of the items in this branch.</summary>
    internal int Count { get; }

    /// <summary>The count of the levels of this branch. A leaf has one level.</summary>
    internal int Height { get; }

    internal static int CountOf(OrderedFoldNode<TValue>? node) => node?.Count ?? 0;

    internal static int HeightOf(OrderedFoldNode<TValue>? node) => node?.Height ?? 0;
}

/// <summary>
///     The operations on the tree of an ordered fold. Each one gives a new tree
///     and keeps the tree that it got. The tree is an AVL tree by position: the
///     count of the items of the left branch gives the position of a node.
/// </summary>
/// <remarks>
///     <para>
///         A node combines the value of its left branch, its own value, and the
///         value of its right branch, in that order. Thus, the value of the root
///         is the combined value of each item in order, and associativity makes
///         that value the same for each shape of the tree.
///     </para>
///     <para>
///         The two branches of each node differ in height by one level at most. A
///         change of one position makes new nodes on one path from the root, and
///         a rotation keeps the rule. Thus, the height is at most approximately 1.44
///         times the binary logarithm of the count of the items.
///     </para>
/// </remarks>
/// <typeparam name="TValue">The type of the values.</typeparam>
internal sealed class OrderedFoldTree<TValue>(in Func<TValue, TValue, TValue> combine)
{
    private readonly Func<TValue, TValue, TValue> combine = combine;

    /// <summary>A balanced tree with the values in their order.</summary>
    /// <param name="values">The values, from the first position to the last.</param>
    /// <returns>The root, or null for no values.</returns>
    internal OrderedFoldNode<TValue>? Build(TValue[] values) =>
        this.Build(values: values, start: 0, count: values.Length);

    /// <summary>The tree with a value put at a position.</summary>
    /// <param name="node">The root of the tree.</param>
    /// <param name="index">The position of the new value, from 0 to the count of the items.</param>
    /// <param name="value">The value to put there.</param>
    /// <returns>The root of the new tree.</returns>
    /// <exception cref="InvalidOperationException">The position is not in the tree.</exception>
    internal OrderedFoldNode<TValue> Insert(OrderedFoldNode<TValue>? node, int index, TValue value)
    {
        if (node is null)
        {
            return index == 0
                ? new OrderedFoldNode<TValue>(value: value, combined: value, left: null, right: null)
                : throw new InvalidOperationException($"The position {index} is not in the tree.");
        }

        int leftCount = OrderedFoldNode<TValue>.CountOf(node.Left);

        return index <= leftCount
            ? this.Balance(
                value: node.Value,
                left: this.Insert(node: node.Left, index: index, value: value),
                right: node.Right)
            : this.Balance(
                value: node.Value,
                left: node.Left,
                right: this.Insert(node: node.Right, index: index - leftCount - 1, value: value));
    }

    /// <summary>The tree with the value at a position taken out.</summary>
    /// <param name="node">The root of the tree.</param>
    /// <param name="index">The position of the value to take out.</param>
    /// <param name="removed">The value that this operation took out.</param>
    /// <returns>The root of the new tree, or null for no items.</returns>
    /// <exception cref="InvalidOperationException">The position is not in the tree.</exception>
    internal OrderedFoldNode<TValue>? Remove(OrderedFoldNode<TValue>? node, int index, out TValue removed)
    {
        if (node is null)
        {
            throw new InvalidOperationException($"The position {index} is not in the tree.");
        }

        int leftCount = OrderedFoldNode<TValue>.CountOf(node.Left);

        if (index < leftCount)
        {
            return this.Balance(
                value: node.Value,
                left: this.Remove(node: node.Left, index: index, removed: out removed),
                right: node.Right);
        }

        if (index > leftCount)
        {
            return this.Balance(
                value: node.Value,
                left: node.Left,
                right: this.Remove(node: node.Right, index: index - leftCount - 1, removed: out removed));
        }

        removed = node.Value;

        if (node.Left is null)
        {
            return node.Right;
        }

        if (node.Right is null)
        {
            return node.Left;
        }

        // The first item of the right branch takes the place of this node.
        OrderedFoldNode<TValue>? right = this.RemoveFirst(node: node.Right, first: out TValue first);

        return this.Balance(value: first, left: node.Left, right: right);
    }

    /// <summary>The tree with a new value at a position.</summary>
    /// <param name="node">The root of the tree.</param>
    /// <param name="index">The position of the value to replace.</param>
    /// <param name="value">The new value.</param>
    /// <returns>The root of the new tree.</returns>
    /// <exception cref="InvalidOperationException">The position is not in the tree.</exception>
    internal OrderedFoldNode<TValue> Replace(OrderedFoldNode<TValue>? node, int index, TValue value)
    {
        if (node is null)
        {
            throw new InvalidOperationException($"The position {index} is not in the tree.");
        }

        int leftCount = OrderedFoldNode<TValue>.CountOf(node.Left);

        // The shape does not change, thus no rotation is necessary.
        return index < leftCount
            ? this.Make(
                value: node.Value,
                left: this.Replace(node: node.Left, index: index, value: value),
                right: node.Right)
            : index > leftCount
                ? this.Make(
                    value: node.Value,
                    left: node.Left,
                    right: this.Replace(node: node.Right, index: index - leftCount - 1, value: value))
                : this.Make(value: value, left: node.Left, right: node.Right);
    }

    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the array, which each caller gives.
    private OrderedFoldNode<TValue>? Build(TValue[] values, int start, int count)
    {
        if (count == 0)
        {
            return null;
        }

        int middle = start + count / 2;

        return this.Make(
            value: values[middle],
            left: this.Build(values: values, start: start, count: middle - start),
            right: this.Build(values: values, start: middle + 1, count: start + count - middle - 1));
    }

    private OrderedFoldNode<TValue>? RemoveFirst(OrderedFoldNode<TValue> node, out TValue first)
    {
        if (node.Left is null)
        {
            first = node.Value;

            return node.Right;
        }

        return this.Balance(
            value: node.Value,
            left: this.RemoveFirst(node: node.Left, first: out first),
            right: node.Right);
    }

    /// <summary>
    ///     A node from two branches whose heights differ by two levels at most. A
    ///     rotation makes the difference one level at most.
    /// </summary>
    private OrderedFoldNode<TValue> Balance(TValue value, OrderedFoldNode<TValue>? left, OrderedFoldNode<TValue>? right)
    {
        int leftHeight = OrderedFoldNode<TValue>.HeightOf(left);
        int rightHeight = OrderedFoldNode<TValue>.HeightOf(right);

        if (left is not null && leftHeight > rightHeight + 1)
        {
            // This code does a single rotation when the outer branch is as high as the inner branch,
            // or higher. It does a double rotation when the inner branch is higher.
            if (left.Right is not { } inner || OrderedFoldNode<TValue>.HeightOf(left.Left) >= inner.Height)
            {
                return this.Make(
                    value: left.Value,
                    left: left.Left,
                    right: this.Make(value: value, left: left.Right, right: right));
            }

            return this.Make(
                value: inner.Value,
                left: this.Make(value: left.Value, left: left.Left, right: inner.Left),
                right: this.Make(value: value, left: inner.Right, right: right));
        }

        if (right is not null && rightHeight > leftHeight + 1)
        {
            if (right.Left is not { } inner || OrderedFoldNode<TValue>.HeightOf(right.Right) >= inner.Height)
            {
                return this.Make(
                    value: right.Value,
                    left: this.Make(value: value, left: left, right: right.Left),
                    right: right.Right);
            }

            return this.Make(
                value: inner.Value,
                left: this.Make(value: value, left: left, right: inner.Left),
                right: this.Make(value: right.Value, left: inner.Right, right: right.Right));
        }

        return this.Make(value: value, left: left, right: right);
    }

    /// <summary>
    ///     A node with its combined value: the left branch, then the value, then the
    ///     right branch.
    /// </summary>
    private OrderedFoldNode<TValue> Make(TValue value, OrderedFoldNode<TValue>? left, OrderedFoldNode<TValue>? right)
    {
        TValue combined = left is null ? value : this.combine(arg1: left.Combined, arg2: value);

        if (right is not null)
        {
            combined = this.combine(arg1: combined, arg2: right.Combined);
        }

        return new OrderedFoldNode<TValue>(value: value, combined: combined, left: left, right: right);
    }
}
