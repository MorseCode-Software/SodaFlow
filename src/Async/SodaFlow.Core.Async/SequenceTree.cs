using System;

namespace SodaFlow.Async;

/// <summary>
///     Tells if a value of a <see cref="SequenceTree{TValue,TMark}" /> has the mark.
///     The tree keeps the count of the values with the mark in each node.
/// </summary>
/// <typeparam name="TValue">The type of the values.</typeparam>
internal interface ISequenceMark<in TValue>
{
    /// <summary>True when <paramref name="value" /> has the mark.</summary>
    bool IsMarked(TValue value);
}

// The mark of a tree that marks no value.
internal readonly struct NoSequenceMark<TValue> : ISequenceMark<TValue>
{
    public bool IsMarked(TValue value) => false;
}

/// <summary>
///     Gives values with their keys, one at a time, in the sequence of the keys,
///     to <see cref="SequenceTree{TValue,TMark}.FromSorted{TSource}" />.
/// </summary>
/// <typeparam name="TValue">The type of the values.</typeparam>
internal interface ISequenceSource<out TValue>
{
    /// <summary>Gives the next value, and its key in <paramref name="key" />.</summary>
    /// <exception cref="InvalidOperationException">The source has no more values.</exception>
    TValue Next(out long key);
}

/// <summary>
///     An immutable set of values, each with a key, in the sequence of the keys.
///     Each edit gives a new tree, and the tree before the edit stays as it was.
///     The two trees share each node that the edit did not change.
/// </summary>
/// <remarks>
///     <para>
///         The tree keeps its balance. Thus, an add, a remove, and a change of a
///         value each copy one path from the root. A search for a key or for a
///         position reads one path. The length of that path increases with the
///         logarithm of the count.
///     </para>
///     <para>
///         Each node keeps the count of the values below it, and the count of
///         those with the mark. Thus, a read of these counts, or of the first
///         value without the mark, does not walk the tree.
///     </para>
///     <para>
///         The default value of this struct is the empty tree.
///     </para>
/// </remarks>
/// <typeparam name="TValue">The type of the values.</typeparam>
/// <typeparam name="TMark">
///     Marks the values that the tree counts. A struct, thus the JIT compiles
///     the test into each tree type and makes no call through an interface.
/// </typeparam>
// An AVL tree that copies the path of each edit. The keys of the async pipeline only increase,
// thus most adds go to the right end. An AVL tree keeps that case balanced with no more work.
internal readonly struct SequenceTree<TValue, TMark>
    where TMark : struct, ISequenceMark<TValue>
{
    private readonly Node? root;

    private SequenceTree(Node? root) => this.root = root;

    /// <summary>The count of the values.</summary>
    public int Count => this.root?.Size ?? 0;

    /// <summary>The count of the values with the mark.</summary>
    public int MarkedCount => this.root?.Marked ?? 0;

    // The count of the nodes on the longest path from the root. A test reads it to check the balance.
    internal int Height => HeightOf(this.root);

    /// <summary>Gives a tree with <paramref name="value" /> at <paramref name="key" /> also.</summary>
    /// <exception cref="InvalidOperationException">The tree has a value at <paramref name="key" />.</exception>
    public SequenceTree<TValue, TMark> Add(long key, TValue value) =>
        new(Insert(node: this.root, key: key, value: value));

    /// <summary>
    ///     Gives a tree where <paramref name="value" /> replaces the value at
    ///     <paramref name="key" />. Where the tree has no value at that key, it gives
    ///     this tree.
    /// </summary>
    public SequenceTree<TValue, TMark> SetValue(long key, TValue value) =>
        new(Replace(node: this.root, key: key, value: value));

    /// <summary>
    ///     Gives a tree without the value at <paramref name="key" />. Where the tree
    ///     has no value at that key, it gives this tree.
    /// </summary>
    public SequenceTree<TValue, TMark> Remove(long key) => new(Delete(node: this.root, key: key));

    /// <summary>
    ///     Gives a tree with each value of <paramref name="values" />, and no other
    ///     value. <paramref name="keyOf" /> gives the key of each value.
    /// </summary>
    /// <param name="values">The values, in the sequence of their keys.</param>
    /// <param name="keyOf">Gives the key of a value.</param>
    /// <exception cref="InvalidOperationException">
    ///     A key is not more than the key before it.
    /// </exception>
    public static SequenceTree<TValue, TMark> FromSorted(TValue[] values, Func<TValue, long> keyOf)
    {
        ArraySource source = new(values: values, keyOf: keyOf);

        return FromSorted(count: values.Length, source: ref source);
    }

    /// <summary>
    ///     Gives a tree with the next <paramref name="count" /> values of
    ///     <paramref name="source" />, and no other value.
    /// </summary>
    /// <remarks>
    ///     The tree has one node for each value and no other node. It does no
    ///     rotation, because a sorted run gives a tree that has its balance. The
    ///     tree is the same as one that adds the values one at a time. Thus, a
    ///     subsequent add at the end copies no more nodes than there.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    ///     A key is not more than the key before it.
    /// </exception>
    public static SequenceTree<TValue, TMark> FromSorted<TSource>(int count, ref TSource source)
        where TSource : struct, ISequenceSource<TValue>
    {
        long previous = 0;
        bool started = false;

        return new SequenceTree<TValue, TMark>(
            Build(count: count, source: ref source, previous: ref previous, started: ref started));
    }

    // The searches give the node and not its value, thus a search that finds nothing gives null.
    // An out parameter of the type of the value cannot be null where nothing is found, and
    // MaybeNullWhen is not available on each target.

    /// <summary>Finds the node at <paramref name="key" />.</summary>
    /// <returns>The node, or null where the tree has no value at <paramref name="key" />.</returns>
    public Node? Find(long key)
    {
        Node? node = this.root;

        while (node != null && key != node.Key)
        {
            node = key < node.Key ? node.Left : node.Right;
        }

        return node;
    }

    /// <summary>Finds the node with the lowest key.</summary>
    /// <returns>The node, or null where the tree is empty.</returns>
    public Node? FindFirst()
    {
        Node? node = this.root;

        while (node?.Left != null)
        {
            node = node.Left;
        }

        return node;
    }

    /// <summary>Finds the node with the lowest key of the values without the mark.</summary>
    /// <returns>The node, or null where each value of the tree has the mark.</returns>
    public Node? FindFirstUnmarked()
    {
        Node? node = this.root;

        if (node == null || node.Size == node.Marked)
        {
            return null;
        }

        // Each node on this path has a value without the mark below it. Where the left side
        // has none and this node has the mark, the right side has one.
        while (true)
        {
            if (node.Left is { } left && left.Size > left.Marked)
            {
                node = left;
            }
            else if (!default(TMark).IsMarked(node.Value))
            {
                return node;
            }
            else
            {
                // ReSharper disable once NullableWarningSuppressionIsUsed - The count above shows a value that is not marked on the right side.
                node = node.Right!;
            }
        }
    }

    /// <summary>Gives the value at <paramref name="index" /> in the sequence of the keys.</summary>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     <paramref name="index" /> is not a position in the tree.
    /// </exception>
    public TValue ElementAt(int index)
    {
        if ((uint)index >= (uint)this.Count)
        {
            throw new ArgumentOutOfRangeException(paramName: nameof(index));
        }

        Node? node = this.root;

        while (node != null)
        {
            int leftSize = node.Left?.Size ?? 0;

            if (index < leftSize)
            {
                node = node.Left;
            }
            else if (index == leftSize)
            {
                return node.Value;
            }
            else
            {
                index -= leftSize + 1;
                node = node.Right;
            }
        }

        throw new InvalidOperationException("The counts of the tree do not agree with its nodes.");
    }

    /// <summary>Gives the values in a new array, in the sequence of the keys.</summary>
    public TValue[] ToArray()
    {
        TValue[] values = new TValue[this.Count];
        int i = 0;

        foreach (TValue value in this)
        {
            values[i++] = value;
        }

        return values;
    }

    /// <summary>Gives an enumerator of the values, in the sequence of the keys.</summary>
    public Enumerator GetEnumerator() => new(this.root);

    private static int HeightOf(Node? node) => node?.Height ?? 0;

    // The left side is full, thus each of its levels has each node. The right side has the values that
    // remain, and its height is that of the left side, or one more. A sequence of adds at the end gives
    // that same tree. Two equal halves also have the balance, but there the last level is full on the
    // right side at some counts. Each subsequent add at the end then copied one more node, until the
    // tree became higher.
    //
    // The source gives the values in sequence, thus the build makes the left side first. After the
    // first value, `previous` holds the key of the last value.
    private static Node? Build<TSource>(int count, ref TSource source, ref long previous, ref bool started)
        where TSource : struct, ISequenceSource<TValue>
    {
        if (count == 0)
        {
            return null;
        }

        int leftCount = FullLeftSide(count);
        Node? left = Build(count: leftCount, source: ref source, previous: ref previous, started: ref started);
        TValue value = source.Next(out long key);

        if (started && key <= previous)
        {
            throw new InvalidOperationException("The keys are not in an increasing sequence.");
        }

        previous = key;
        started = true;

        Node? right =
            Build(count: count - leftCount - 1, source: ref source, previous: ref previous, started: ref started);

        return new Node(key: key, value: value, left: left, right: right);
    }

    // The count of the values on the left side of a tree that `count` adds at the end make. An add
    // that makes the right side two levels higher turns the root, and the left side then takes the next
    // full size. That occurs at three times a power of two.
    private static int FullLeftSide(int count)
    {
        int size = 1;

        // The division prevents an overflow of three times the size.
        while (size <= count / 3)
        {
            size *= 2;
        }

        return size - 1;
    }

    private static Node Insert(Node? node, long key, TValue value)
    {
        if (node == null)
        {
            return new Node(key: key, value: value, left: null, right: null);
        }

        if (key < node.Key)
        {
            return Balance(
                key: node.Key,
                value: node.Value,
                left: Insert(node: node.Left, key: key, value: value),
                right: node.Right);
        }

        if (key > node.Key)
        {
            return Balance(
                key: node.Key,
                value: node.Value,
                left: node.Left,
                right: Insert(node: node.Right, key: key, value: value));
        }

        throw new InvalidOperationException("The tree has a value at this key.");
    }

    // Gives the same node where the key is not in the tree. Thus, the callers on the path copy no
    // node for a change that did not occur.
    private static Node? Replace(Node? node, long key, TValue value)
    {
        if (node == null)
        {
            return null;
        }

        if (key < node.Key)
        {
            Node? left = Replace(node: node.Left, key: key, value: value);

            return ReferenceEquals(objA: left, objB: node.Left)
                ? node
                : new Node(key: node.Key, value: node.Value, left: left, right: node.Right);
        }

        if (key > node.Key)
        {
            Node? right = Replace(node: node.Right, key: key, value: value);

            return ReferenceEquals(objA: right, objB: node.Right)
                ? node
                : new Node(key: node.Key, value: node.Value, left: node.Left, right: right);
        }

        return new Node(key: key, value: value, left: node.Left, right: node.Right);
    }

    // Gives the same node where the key is not in the tree, as Replace does.
    private static Node? Delete(Node? node, long key)
    {
        if (node == null)
        {
            return null;
        }

        if (key < node.Key)
        {
            Node? left = Delete(node: node.Left, key: key);

            return ReferenceEquals(objA: left, objB: node.Left)
                ? node
                : Balance(key: node.Key, value: node.Value, left: left, right: node.Right);
        }

        if (key > node.Key)
        {
            Node? right = Delete(node: node.Right, key: key);

            return ReferenceEquals(objA: right, objB: node.Right)
                ? node
                : Balance(key: node.Key, value: node.Value, left: node.Left, right: right);
        }

        if (node.Left == null)
        {
            return node.Right;
        }

        if (node.Right == null)
        {
            return node.Left;
        }

        // The node with the lowest key on the right side takes the position of this node.
        Node lowest = node.Right;

        while (lowest.Left != null)
        {
            lowest = lowest.Left;
        }

        return Balance(key: lowest.Key, value: lowest.Value, left: node.Left, right: DeleteLowest(node.Right));
    }

    private static Node? DeleteLowest(Node node) =>
        node.Left == null
            ? node.Right
            : Balance(key: node.Key, value: node.Value, left: DeleteLowest(node.Left), right: node.Right);

    // Makes a node from two sides. The difference between the heights of the two sides is two at
    // the most, and where it is two, this turns the node. Each edit changes the height of a side by
    // one at the most.
    private static Node Balance(long key, TValue value, Node? left, Node? right)
    {
        int leftHeight = HeightOf(left);
        int rightHeight = HeightOf(right);

        if (left != null && leftHeight > rightHeight + 1)
        {
            if (HeightOf(left.Left) >= HeightOf(left.Right))
            {
                return new Node(
                    key: left.Key,
                    value: left.Value,
                    left: left.Left,
                    right: new Node(key: key, value: value, left: left.Right, right: right));
            }

            // ReSharper disable once NullableWarningSuppressionIsUsed - The right side of `left` is higher than its left side, thus it is not null.
            Node middle = left.Right!;

            return new Node(
                key: middle.Key,
                value: middle.Value,
                left: new Node(key: left.Key, value: left.Value, left: left.Left, right: middle.Left),
                right: new Node(key: key, value: value, left: middle.Right, right: right));
        }

        if (right != null && rightHeight > leftHeight + 1)
        {
            if (HeightOf(right.Right) >= HeightOf(right.Left))
            {
                return new Node(
                    key: right.Key,
                    value: right.Value,
                    left: new Node(key: key, value: value, left: left, right: right.Left),
                    right: right.Right);
            }

            // ReSharper disable once NullableWarningSuppressionIsUsed - The left side of `right` is higher than its right side, thus it is not null.
            Node middle = right.Left!;

            return new Node(
                key: middle.Key,
                value: middle.Value,
                left: new Node(key: key, value: value, left: left, right: middle.Left),
                right: new Node(key: right.Key, value: right.Value, left: middle.Right, right: right.Right));
        }

        return new Node(key: key, value: value, left: left, right: right);
    }

    /// <summary>The enumerator of the values of a tree, in the sequence of the keys.</summary>
    public struct Enumerator
    {
        // The nodes whose values and right sides the enumerator did not read. The top is the next value. A
        // path from the root holds each of them, thus the height of the tree is sufficient.
        private readonly Node?[] stack;
        private int depth;
        private Node? current;

        internal Enumerator(Node? root)
        {
            this.stack = root == null ? [] : new Node?[root.Height];
            this.depth = 0;
            this.current = null;
            this.PushTheLeftSide(root);
        }

        /// <summary>The value at the position of the enumerator.</summary>
        // ReSharper disable once NullableWarningSuppressionIsUsed - Read only after MoveNext gave true.
        public readonly TValue Current => this.current!.Value;

        /// <summary>The key at the position of the enumerator.</summary>
        // ReSharper disable once NullableWarningSuppressionIsUsed - Read only after MoveNext gave true.
        public readonly long CurrentKey => this.current!.Key;

        /// <summary>Moves the enumerator to the next value.</summary>
        /// <returns>True when there is a value at the new position.</returns>
        public bool MoveNext()
        {
            if (this.depth == 0)
            {
                this.current = null;

                return false;
            }

            // ReSharper disable once NullableWarningSuppressionIsUsed - Each position under the depth holds a node.
            Node next = this.stack[--this.depth]!;

            this.current = next;
            this.PushTheLeftSide(next.Right);

            return true;
        }

        private void PushTheLeftSide(Node? node)
        {
            while (node != null)
            {
                this.stack[this.depth++] = node;
                node = node.Left;
            }
        }
    }

    // The values of an array, in sequence, with the keys that a function gives.
    private struct ArraySource(in TValue[] values, in Func<TValue, long> keyOf) : ISequenceSource<TValue>
    {
        private readonly TValue[] values = values;
        private readonly Func<TValue, long> keyOf = keyOf;
        private int next;

        public TValue Next(out long key)
        {
            if (this.next == this.values.Length)
            {
                throw new InvalidOperationException("The source has no more values.");
            }

            TValue value = this.values[this.next++];
            key = this.keyOf(value);

            return value;
        }
    }

    // One node. It does not change after its construction. An edit makes new nodes on its path,
    // and keeps each other node.
    internal sealed class Node(in long key, in TValue value, in Node? left, in Node? right)
    {
        public readonly long Key = key;
        public readonly TValue Value = value;
        public readonly Node? Left = left;
        public readonly Node? Right = right;
        public readonly int Height = 1 + Math.Max(val1: HeightOf(left), val2: HeightOf(right));
        public readonly int Size = 1 + (left?.Size ?? 0) + (right?.Size ?? 0);

        public readonly int Marked =
            (default(TMark).IsMarked(value) ? 1 : 0) + (left?.Marked ?? 0) + (right?.Marked ?? 0);
    }
}
