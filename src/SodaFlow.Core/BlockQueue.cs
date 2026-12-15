using System;

namespace SodaFlow;

/// <summary>
///     The overflow of a queue of a transaction: a queue in a chain of arrays of
///     <see cref="BlockSize" /> entries, which never copies.
/// </summary>
/// <remarks>
///     <para>
///         Only a transaction of more entries than one list holds makes one. See
///         <c>TransactionInternal.LargestQueue</c>. Each array is far below the
///         large object heap.
///     </para>
///     <para>
///         A take that empties the first array moves that array after the last.
///         Thus, a queue that a drain empties while it fills uses its arrays again.
///         An enumeration starts at the first entry. It also reads each entry that
///         an add puts in the queue during the enumeration. Only the thread that
///         holds the transaction lock uses a queue of a transaction.
///     </para>
/// </remarks>
/// <typeparam name="T">The type of the entries.</typeparam>
internal sealed class BlockQueue<T>
{
    /// <summary>The number of entries in each array.</summary>
    internal const int BlockSize = 1024;

    // The array of the first entry. Each array before the tail is full.
    private Block head;

    // The position of the first entry in the head.
    private int headIndex;

    // The array that the next add fills. Arrays that the queue emptied can come after it.
    private Block tail;

    /// <summary>Makes an empty queue with one array.</summary>
    internal BlockQueue() => this.head = this.tail = new Block();

    /// <summary>The number of entries in the queue.</summary>
    internal int Count { get; private set; }

    /// <summary>Adds an entry at the end.</summary>
    /// <param name="entry">The entry to add.</param>
    internal void Add(in T entry)
    {
        Block block = this.tail;

        if (block.Filled == BlockSize)
        {
            block = this.tail = block.Next ??= new Block();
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

    /// <summary>Gives an enumerator from the first entry.</summary>
    /// <returns>The enumerator.</returns>
    public Enumerator GetEnumerator() => new(first: this.head, firstIndex: this.headIndex);

    /// <summary>
    ///     Reads the entries from the first. It also reads each entry that an add
    ///     puts in the queue during the enumeration.
    /// </summary>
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

    /// <summary>One array of entries, and the array after it.</summary>
    internal sealed class Block
    {
        /// <summary>The entries.</summary>
        internal T[] Entries { get; } = new T[BlockSize];

        /// <summary>The number of entries that adds wrote to this array.</summary>
        internal int Filled { get; set; }

        /// <summary>The next array, or null.</summary>
        internal Block? Next { get; set; }
    }
}
