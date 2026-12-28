using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace SodaFlow;

internal sealed class EntryPriorityQueue
{
    // The entries of one node in the sequence of the queue, for ChangeRankInSequence. Only the
    // thread that holds the transaction lock uses the queue, thus one list serves each call.
    private readonly List<TransactionInternal.Entry> inSequence = [];

    private readonly HeadAndTail last = new(head: null, tail: null);

    private HeadAndTail?[] entries = new HeadAndTail?[InitialSize];

    private int entriesSize = InitialSize;
    private int maxRank = -1;

    // The minimum rank in the queue, or int.MaxValue when the queue is empty. Each transaction
    // starts with an empty queue. Thus, with zero as the empty value, a transaction whose first
    // entry had a deep rank searched from rank zero. With int.MaxValue, the test in Enqueue that
    // lowers this rank sets it at the first entry. An entry with NullRank goes to the last list
    // and does not touch this rank.
    private int minRank = int.MaxValue;

    // One bit for each rank. Dequeue finds the next rank with an entry from these bits, and does
    // not read each empty bucket. A walk of the buckets cost time for each empty rank between two
    // entries (O59).
    //
    // The bit of each rank after minRank whose bucket holds an entry is set. No other bit has a
    // rule. Thus, a transaction whose entries are all at one rank changes no bit. When a bucket
    // empties, its bit stays set. The search clears a bit like this when it finds one. A version
    // that kept each bit equal to the state of its bucket made each transaction 2 to 5 percent
    // slower.
    private ulong[] occupiedRanks = new ulong[WordsFor(InitialSize)];

    // One bit for each word of occupiedRanks. The bit is set while that word is not zero. Thus, a
    // search reads one word here for each 4,096 ranks whose bits are clear.
    private ulong[] occupiedWords = new ulong[WordsFor(WordsFor(InitialSize))];

    // The number of entries in the buckets of the entries array. Only the checks keep it. It lets
    // CheckQueue walk only the ranks from minRank to maxRank and still find an entry outside them.
    private int rankedCount;

    private const int InitialSize = 1000;

    // The checks below run in a debug build only. A release build removes each call, thus the
    // hot path pays nothing for them. Before, a false constant guarded them, and no build ran
    // them.
    //
    // The checks walk only the ranks from minRank to maxRank. All transactions share the entries
    // array, and it never gets shorter. Thus, a walk of the full array made each operation cost
    // time for the deepest rank that the process ever queued.
    [Conditional("DEBUG")]
    private void CheckQueue()
    {
        int found = 0;

        for (int i = this.minRank; i <= this.maxRank; i++)
        {
            HeadAndTail? e = this.entries[i];

            if (i > this.minRank && e?.Head != null && !this.IsOccupied(i))
            {
                throw new InvalidOperationException("A rank after minRank holds an entry, but its bit is clear.");
            }

            if (e == null)
            {
                continue;
            }

            if (e.Head?.PqPrev != null)
            {
                throw new InvalidOperationException("Head cannot have a previous entry.");
            }

            if (e.Tail?.PqNext != null)
            {
                throw new InvalidOperationException("Tail cannot have a next entry.");
            }

            TransactionInternal.Entry? current = e.Head;

            while (current != null)
            {
                if (current.PqRank != i)
                {
                    throw new InvalidOperationException("Rank was not the expected value.");
                }

                if (!current.InPq)
                {
                    throw new InvalidOperationException("Entry was not marked as being in a priority queue.");
                }

                found++;
                current = current.PqNext;
            }
        }

        if (found != this.rankedCount)
        {
            throw new InvalidOperationException("An entry was outside the range of ranks of the queue.");
        }

        if (this.minRank > this.maxRank)
        {
            return;
        }

        for (int word = this.minRank >> 6; word <= this.maxRank >> 6; word++)
        {
            bool wordHasBits = this.occupiedRanks[word] != 0;
            bool wordBitIsSet = (this.occupiedWords[word >> 6] & (1UL << word)) != 0;

            if (wordHasBits != wordBitIsSet)
            {
                throw new InvalidOperationException("The bit of a word does not agree with the word.");
            }
        }
    }

    private bool IsOccupied(int rank) => (this.occupiedRanks[rank >> 6] & (1UL << rank)) != 0;

    // The number of words that hold one bit for each of 'bits' items. This method does not overflow
    // for a size near int.MaxValue. It can give one word more than necessary.
    private static int WordsFor(int bits) => (bits >> 6) + 1;

    // Sets the bit of a rank. The << operator on a ulong uses only the low six bits of the count.
    // Thus, 1UL << rank selects the bit of the rank in its word.
    private void MarkOccupied(int rank)
    {
        int word = rank >> 6;
        ulong bits = this.occupiedRanks[word];
        this.occupiedRanks[word] = bits | (1UL << rank);

        if (bits == 0)
        {
            this.occupiedWords[word >> 6] |= 1UL << word;
        }
    }

    // Clears the bit of a rank whose bucket is empty.
    private void MarkEmpty(int rank)
    {
        int word = rank >> 6;
        ulong bits = this.occupiedRanks[word] & ~(1UL << rank);
        this.occupiedRanks[word] = bits;

        if (bits == 0)
        {
            this.occupiedWords[word >> 6] &= ~(1UL << word);
        }
    }

    // Sets the bit of a rank whose bucket now holds an entry, if the rank is after minRank. Enqueue
    // calls this after it lowers minRank. Thus, the first entry of a transaction sets no bit.
    private void MarkIfAfterMinimum(int rank)
    {
        if (rank != this.minRank)
        {
            this.MarkOccupied(rank);
        }
    }

    // The first rank from 'from' to maxRank that holds an entry, or -1 when no rank holds one.
    // 'from' must be after minRank. The search clears each set bit of an empty bucket that it finds.
    private int NextOccupied(int from)
    {
        while (true)
        {
            int rank = this.NextSetBit(from);

            if (rank < 0 || rank > this.maxRank)
            {
                return -1;
            }

            if (this.entries[rank]?.Head != null)
            {
                return rank;
            }

            this.MarkEmpty(rank);
            from = rank + 1;
        }
    }

    // The first rank from 'from' whose bit is set, or -1 when no bit is set in the words up to the
    // word of maxRank. A bit after maxRank in the word of maxRank can give a rank after maxRank.
    private int NextSetBit(int from)
    {
        int word = from >> 6;
        ulong bits = this.occupiedRanks[word] & (ulong.MaxValue << from);

        if (bits == 0)
        {
            int lastWord = this.maxRank >> 6;
            word++;

            if (word > lastWord)
            {
                return -1;
            }

            int index = word >> 6;
            int lastIndex = lastWord >> 6;
            ulong words = this.occupiedWords[index] & (ulong.MaxValue << word);

            while (words == 0)
            {
                if (++index > lastIndex)
                {
                    return -1;
                }

                words = this.occupiedWords[index];
            }

            word = (index << 6) + TrailingZeroCount(words);
            bits = this.occupiedRanks[word];
        }

        return (word << 6) + TrailingZeroCount(bits);
    }

    // The runtime has BitOperations from .NET Core 3.0. The net472 and netstandard2.0 builds do not
    // have it. They isolate the lowest set bit. A multiplication by a De Bruijn sequence then puts a
    // different value in the top six bits for each position. 'bits' must not be zero.
    internal static int TrailingZeroCount(ulong bits)
    {
#if NET6_0_OR_GREATER
        return System.Numerics.BitOperations.TrailingZeroCount(bits);
#else
        return DeBruijnPositions[unchecked(((bits & (~bits + 1)) * 0x03F79D71B4CB0A89UL) >> 58)];
#endif
    }

#if !NET6_0_OR_GREATER
    private static readonly byte[] DeBruijnPositions =
    [
        0, 1, 48, 2, 57, 49, 28, 3, 61, 58, 50, 42, 38, 29, 17, 4,
        62, 55, 59, 36, 53, 51, 43, 22, 45, 39, 33, 30, 24, 18, 12, 5,
        63, 47, 56, 27, 60, 41, 37, 16, 54, 35, 52, 21, 44, 32, 23, 11,
        46, 26, 40, 15, 34, 20, 31, 10, 25, 14, 19, 9, 13, 8, 7, 6
    ];
#endif

    [Conditional("DEBUG")]
    private void CountRanked(TransactionInternal.Entry e, int change)
    {
        if (e.PqRank != Node.NullRank)
        {
            this.rankedCount += change;
        }
    }

    internal bool IsEmpty()
    {
        if (this.minRank <= this.maxRank)
        {
            return false;
        }

        this.minRank = int.MaxValue;
        this.maxRank = -1;
        return this.last.Head == null;
    }

    internal void Enqueue(TransactionInternal.Entry e)
    {
        if (e.PqRank != e.Node.Rank)
        {
            throw new InvalidOperationException("Enqueue requires ranks to agree.");
        }

        // A rank is an index into the entries array. Thus, the array must be longer than the
        // rank, and this test uses >= and not >. The size must double again and again until the
        // array holds the rank, because one increase is not sufficient for a rank far after the
        // end.
        if (e.PqRank != Node.NullRank && e.PqRank >= this.entriesSize)
        {
            int newSize = this.entriesSize;

            while (newSize <= e.PqRank)
            {
                if (newSize > int.MaxValue / 2)
                {
                    newSize = int.MaxValue;
                    break;
                }

                newSize *= 2;
            }

            Array.Resize(array: ref this.entries, newSize: newSize);
            Array.Resize(array: ref this.occupiedRanks, newSize: WordsFor(newSize));
            Array.Resize(array: ref this.occupiedWords, newSize: WordsFor(WordsFor(newSize)));
            this.entriesSize = newSize;
        }

        if (e.InPq)
        {
            return;
        }

        e.InPq = true;
        this.CountRanked(e: e, change: 1);

        HeadAndTail? entry;

        if (e.PqRank == Node.NullRank)
        {
            entry = this.last;

            if (entry.Head == null)
            {
                entry.Head = entry.Tail = e;

                this.CheckQueue();

                return;
            }
        }
        else
        {
            if (e.PqRank < this.minRank)
            {
                // The previous minimum rank is now after minRank. Thus, it must have its bit. When
                // the queue is empty, minRank is int.MaxValue and maxRank is -1, and no bit changes.
                if (this.minRank <= this.maxRank)
                {
                    this.MarkOccupied(this.minRank);
                }

                this.minRank = e.PqRank;
            }

            if (e.PqRank > this.maxRank)
            {
                this.maxRank = e.PqRank;
            }

            entry = this.entries[e.PqRank];

            if (entry == null)
            {
                this.entries[e.PqRank] = new HeadAndTail(head: e, tail: e);
                this.MarkIfAfterMinimum(e.PqRank);

                this.CheckQueue();

                return;
            }

            if (entry.Head == null)
            {
                entry.Head = entry.Tail = e;
                this.MarkIfAfterMinimum(e.PqRank);

                this.CheckQueue();

                return;
            }
        }

        // ReSharper disable once NullableWarningSuppressionIsUsed - entry.Tail can only be null when entry.Head is
        // also null.  In that case, the two are set to a non-null value above.
        entry.Tail!.PqNext = e;
        e.PqPrev = entry.Tail;
        entry.Tail = e;

        this.CheckQueue();
    }

    public TransactionInternal.Entry? Dequeue()
    {
        if (this.minRank > this.maxRank)
        {
            return this.DequeueLast();
        }

        TransactionInternal.Entry? result = this.entries[this.minRank]?.Head;

        // A change of rank can remove the last entry from the bucket at minRank.
        if (result == null)
        {
            int next = this.NextOccupied(this.minRank + 1);

            if (next < 0)
            {
                return this.DequeueLast();
            }

            this.minRank = next;

            // ReSharper disable once NullableWarningSuppressionIsUsed - NextOccupied gives only a rank whose bucket
            // holds an entry.
            HeadAndTail bucket = this.entries[next]!;

            // ReSharper disable once NullableWarningSuppressionIsUsed - NextOccupied gives only a rank whose bucket
            // holds an entry.
            result = bucket.Head!;
        }

        // The result is the head of its bucket. Thus, the bucket is empty after the removal when the
        // result has no next entry.
        bool emptiesBucket = result.PqNext == null;
        this.Remove(result);

        if (emptiesBucket)
        {
            // The usual transaction has entries at one rank only. This test then empties the queue
            // with no search.
            int next = this.minRank == this.maxRank ? -1 : this.NextOccupied(this.minRank + 1);

            if (next < 0)
            {
                this.minRank = int.MaxValue;
                this.maxRank = -1;
            }
            else
            {
                this.minRank = next;
            }
        }

        this.CheckNoSmallerRankThan(result);

        return result;
    }

    // No rank holds an entry. Thus, the entries with NullRank run now.
    private TransactionInternal.Entry? DequeueLast()
    {
        this.minRank = int.MaxValue;
        this.maxRank = -1;

        if (this.last.Head != null)
        {
            TransactionInternal.Entry result = this.last.Head;
            this.Remove(result);
            return result;
        }

        this.CheckQueue();

        return null;
    }

    private void Remove(TransactionInternal.Entry e)
    {
        if (!e.InPq)
        {
            return;
        }

        e.InPq = false;
        this.CountRanked(e: e, change: -1);

        // ReSharper disable once NullableWarningSuppressionIsUsed - e.InPq would be false if the entry was not able
        // to be found in the queue.
        HeadAndTail entry = e.PqRank == Node.NullRank ? this.last : this.entries[e.PqRank]!;

        e.PqPrev?.PqNext = e.PqNext;
        e.PqNext?.PqPrev = e.PqPrev;

        if (entry.Head == e)
        {
            entry.Head = entry.Head.PqNext;
        }

        if (entry.Tail == e)
        {
            entry.Tail = entry.Tail.PqPrev;
        }

        if (entry.Head == null)
        {
            entry.Tail = null;
        }

        e.PqNext = null;
        e.PqPrev = null;

        this.CheckBucketIsInQueue(entry);
    }

    // The entry that Dequeue selected has the smallest rank in the queue.
    [Conditional("DEBUG")]
    private void CheckNoSmallerRankThan(TransactionInternal.Entry result)
    {
        // CheckQueue below finds an entry outside these ranks.
        for (int i = this.minRank; i <= this.maxRank; i++)
        {
            HeadAndTail? bucket = this.entries[i];

            if (bucket == null)
            {
                continue;
            }

            TransactionInternal.Entry? current = bucket.Head;

            while (current != null)
            {
                if (current.PqRank < result.PqRank)
                {
                    throw new InvalidOperationException(
                        "Priority queue contains less than the expected number of elements.");
                }

                current = current.PqNext;
            }
        }

        this.CheckQueue();
    }

    // After a removal, each entry left in the bucket is still marked as in the queue.
    [Conditional("DEBUG")]
    private void CheckBucketIsInQueue(HeadAndTail entry)
    {
        this.CheckQueue();

        TransactionInternal.Entry? current = entry.Head;

        while (current != null)
        {
            if (!current.InPq)
            {
                throw new InvalidOperationException("Entry was expected to be in the priority queue.");
            }

            current = current.PqNext;
        }
    }

    public void ChangeRank(TransactionInternal.Entry e, int newRank)
    {
        this.Remove(e);
        e.PqRank = newRank;
        this.Enqueue(e);
    }

    /// <summary>
    ///     Gives each entry of a node the rank of the node, and keeps the sequence
    ///     that the entries have in the queue.
    /// </summary>
    /// <remarks>
    ///     Use this when <paramref name="nodeEntries" /> is not in the sequence of the
    ///     queue. An entry of the node with a lower rank came into the queue before
    ///     one with a higher rank, because a rank only increases. Thus, this reads
    ///     the bucket of each rank that an entry has, from the lowest rank, and
    ///     takes the entries of the node from it. A bucket also holds the entries
    ///     of each other node of that rank, thus the read costs time for all of
    ///     them. The list of the node is in the sequence of the queue after this.
    /// </remarks>
    /// <param name="node">The node whose rank changed.</param>
    /// <param name="nodeEntries">The entries of the node, which is its own list.</param>
    public void ChangeRankInSequence(Node node, List<TransactionInternal.Entry> nodeEntries)
    {
        int rank = -1;

        while (true)
        {
            // The next rank above the previous one that an entry of the node has in the queue.
            int next = int.MaxValue;

            // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
            for (int i = 0; i < nodeEntries.Count; i++)
            {
                TransactionInternal.Entry e = nodeEntries[i];

                if (e.InPq && e.PqRank > rank && e.PqRank < next)
                {
                    next = e.PqRank;
                }
            }

            if (next == int.MaxValue)
            {
                break;
            }

            for (TransactionInternal.Entry? e = this.entries[next]?.Head; e != null; e = e.PqNext)
            {
                if (ReferenceEquals(objA: e.Node, objB: node))
                {
                    this.inSequence.Add(e);
                }
            }

            rank = next;
        }

        // An entry that is not in the queue has no position in it. It goes after the others, in
        // the sequence of the list, and ChangeRank puts it in the queue as before.
        if (this.inSequence.Count < nodeEntries.Count)
        {
            // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
            // ReSharper disable once LoopCanBeConvertedToQuery - A query makes an enumerator and a delegate.
            for (int i = 0; i < nodeEntries.Count; i++)
            {
                if (!nodeEntries[i].InPq)
                {
                    this.inSequence.Add(nodeEntries[i]);
                }
            }
        }

        for (int i = 0; i < this.inSequence.Count; i++)
        {
            TransactionInternal.Entry e = this.inSequence[i];
            e.MoveInNode(entries: nodeEntries, index: i);
            this.ChangeRank(e: e, newRank: node.Rank);
        }

        node.EntriesMoved = false;
        this.inSequence.Clear();

        if (this.inSequence.Capacity > 1024)
        {
            this.inSequence.Capacity = 0;
        }
    }

    // No in on these parameters, against CLAUDE.md. With in on the five hot types of C47, the timing
    // on .NET 10 found a merge and a send into ten maps about 2% slower. This type is on those paths,
    // thus it keeps the form without in. The timing measured the five types together, not each one.
    private sealed class HeadAndTail(TransactionInternal.Entry? head, TransactionInternal.Entry? tail)
    {
        public TransactionInternal.Entry? Head = head;
        public TransactionInternal.Entry? Tail = tail;
    }
}
