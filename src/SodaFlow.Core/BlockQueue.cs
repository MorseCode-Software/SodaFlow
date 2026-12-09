using System;

namespace SodaFlow;

/// <summary>
///     A queue that keeps its entries in a chain of arrays, and never copies an
///     entry into a larger array.
/// </summary>
/// <remarks>
///     <para>
///         A transaction keeps its sends, its targets, its samples, and its last
///         actions in queues of this type. A <see cref="System.Collections.Generic.List{T}" />
///         or a <see cref="System.Collections.Generic.Queue{T}" /> doubles into a new array
///         and copies each entry. At some thousands of entries, that array goes on the large
///         object heap, and enough of those arrays start a collection of generation 2. A
///         transaction that links some thousands of bindings fills these queues that much.
///     </para>
///     <para>
///         This queue adds an array when its last array is full. An array doubles from 4
///         entries to <see cref="LargestBlock" />, and then stays at that size. Thus, no array
///         goes on the large object heap for an entry of up to 64 bytes. An array that the
///         queue empties goes after the last array, and the queue fills it again. Thus, a queue
///         that a drain empties while it fills allocates nothing after its first arrays.
///     </para>
///     <para>
///         An enumeration starts at the first entry that is in the queue. It also reads each
///         entry that an add puts in the queue during the enumeration. Only the thread that
///         holds the transaction lock uses a queue of a transaction.
///     </para>
/// </remarks>
/// <typeparam name="T">The type of an entry.</typeparam>
internal sealed class BlockQueue<T>
{
    /// <summary>The size of the first array.</summary>
    internal const int FirstBlock = 4;

    /// <summary>
    ///     The size of the largest array. An array of 1,024 entries of 64 bytes is
    ///     64 KB, and the large object heap starts at 85,000 bytes.
    /// </summary>
    internal const int LargestBlock = 1024;

    // The array of the first entry. Each array before the tail is full.
    private Block head;

    // The position of the first entry in the head.
    private int headIndex;

    // The array that the next add fills. Arrays that the queue emptied can come after it.
    private Block tail;

    /// <summary>Makes an empty queue with one array of <see cref="FirstBlock" /> entries.</summary>
    internal BlockQueue() => this.head = this.tail = new Block(FirstBlock);

    /// <summary>The number of entries in the queue.</summary>
    internal int Count { get; private set; }

    /// <summary>Adds an entry at the end.</summary>
    /// <param name="entry">The entry to add.</param>
    internal void Add(in T entry)
    {
        Block block = this.tail;

        if (block.Filled == block.Entries.Length)
        {
            block = this.Grow();
        }

        block.Entries[block.Filled++] = entry;
        this.Count++;
    }

    /// <summary>Removes the first entry and gives it.</summary>
    /// <returns>The first entry.</returns>
    /// <exception cref="InvalidOperationException">The queue is empty.</exception>
    internal T Take()
    {
        if (this.Count == 0)
        {
            throw new InvalidOperationException("The queue is empty.");
        }

        Block block = this.head;
        T entry = block.Entries[this.headIndex];
        // ReSharper disable once NullableWarningSuppressionIsUsed - The slot is out of the queue, and only an add writes it before a later read.
        block.Entries[this.headIndex] = default!;
        this.headIndex++;
        this.Count--;

        if (this.headIndex == block.Filled)
        {
            this.headIndex = 0;

            block.Filled = 0;

            // Each array before the tail has a next array. The empty array goes after the tail,
            // and a later add fills it again.
            if (!ReferenceEquals(objA: block, objB: this.tail) && block.Next is { } next)
            {
                this.head = next;
                block.Next = this.tail.Next;
                this.tail.Next = block;
            }
        }

        return entry;
    }

    /// <summary>
    ///     Removes all entries. The queue keeps its first array, and the arrays after
    ///     it while all of them together hold no more than
    ///     <paramref name="capacity" /> entries.
    /// </summary>
    /// <param name="capacity">The largest number of entries that the kept arrays hold.</param>
    /// <returns>
    ///     False when the first array alone holds more than
    ///     <paramref name="capacity" /> entries. The queue is then empty and correct,
    ///     but too large to keep as a spare.
    /// </returns>
    internal bool ClearTo(int capacity)
    {
        for (Block? block = this.head; block != null; block = block.Next)
        {
            Array.Clear(array: block.Entries, index: 0, length: block.Filled);
            block.Filled = 0;
        }

        Block first = this.head;
        int kept = first.Entries.Length;
        Block last = first;

        while (last.Next is { } next && kept + next.Entries.Length <= capacity)
        {
            kept += next.Entries.Length;
            last = next;
        }

        // The next add fills the first array. The kept arrays after it wait for Grow.
        last.Next = null;
        this.tail = first;
        this.headIndex = 0;
        this.Count = 0;

        return first.Entries.Length <= capacity;
    }

    /// <summary>Gives an enumerator from the first entry.</summary>
    /// <returns>The enumerator.</returns>
    public Enumerator GetEnumerator() => new(first: this.head, firstIndex: this.headIndex);

    // Moves to the next array, which an earlier take emptied or which this makes. Each array
    // doubles until it has LargestBlock entries.
    private Block Grow()
    {
        Block block = this.tail;
        Block next = block.Next ??= new Block(Math.Min(val1: block.Entries.Length * 2, val2: LargestBlock));
        this.tail = next;

        return next;
    }

    /// <summary>Reads the entries from the first, including each entry that an add puts in the queue meanwhile.</summary>
    internal struct Enumerator(in Block first, in int firstIndex)
    {
        private Block block = first;

        private int index = firstIndex - 1;

        /// <summary>The current entry.</summary>
        public readonly T Current => this.block.Entries[this.index];

        /// <summary>Moves to the next entry.</summary>
        /// <returns>True when there is a next entry.</returns>
        public bool MoveNext()
        {
            while (true)
            {
                if (++this.index < this.block.Filled)
                {
                    return true;
                }

                // Each array before the tail is full. An array after the tail is empty. At the
                // end, the enumeration stays at the last array, past its last entry.
                if (this.block.Next is not { } next)
                {
                    this.index = this.block.Filled;

                    return false;
                }

                this.block = next;
                this.index = -1;
            }
        }
    }

    /// <summary>One array of the chain, with the number of entries that it holds.</summary>
    internal sealed class Block(in int size)
    {
        /// <summary>The entries.</summary>
        internal T[] Entries { get; } = new T[size];

        /// <summary>The number of entries from the start of the array.</summary>
        internal int Filled { get; set; }

        /// <summary>The next array, or null.</summary>
        internal Block? Next { get; set; }
    }
}
