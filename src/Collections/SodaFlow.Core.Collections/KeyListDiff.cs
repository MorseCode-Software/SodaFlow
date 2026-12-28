using System;
using System.Collections.Generic;

namespace SodaFlow.Collections;

/// <summary>One step of a <see cref="KeyListDiff{TKey}" />, at positions of keys.</summary>
/// <param name="kind">An insert, a removal, or a move. A diff gives no replacement.</param>
/// <param name="index">
///     The position where the key entered, where it left, or where it moved to.
/// </param>
/// <param name="oldIndex">For a move, the position that the key left. For each other kind, the index.</param>
internal readonly struct KeyListOperation(in ListOperationKind kind, in int index, in int oldIndex)
{
    internal ListOperationKind Kind { get; } = kind;

    internal int Index { get; } = index;

    internal int OldIndex { get; } = oldIndex;
}

/// <summary>
///     The operations that change one list of keys into a second list of the same
///     keys and others. Each index is correct for the list that the step before it
///     left.
/// </summary>
/// <remarks>
///     <para>
///         The operations come in one sequence. First, the removals, from the
///         highest index down. Then, the moves, by descending target. Each move puts
///         its key just before the key after it in the new sequence, or at the end
///         for the last key. Last, the inserts, by ascending index. A removal from
///         the top does not change the index of a removal below it, and an insert in
///         ascending sequence finds each key before it in its place.
///     </para>
///     <para>
///         The moves are the fewest that are possible. The keys of the longest
///         increasing subsequence of the new positions stay, and each other key
///         moves one time. Thus, the number of moves is the number of keys that
///         stay in the list, minus the length of that subsequence. No sequence of
///         moves can do it with fewer: each key that does not move keeps its order
///         against each other such key.
///     </para>
///     <para>
///         One object does the work for one list. It keeps its buffers for the next
///         diff, thus a diff of a small change allocates only to grow them. The
///         buffers keep no key after a diff. The diff reads one dictionary of the new
///         positions, and marks each other fact in an array by position. Thus, a
///         diff costs one write and one read of the dictionary for each key.
///     </para>
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
internal sealed class KeyListDiff<TKey>
    where TKey : notnull
{
    private readonly IEqualityComparer<TKey> keyEqualityComparer;

    /// <summary>The position of each key in the new list.</summary>
    private readonly Dictionary<TKey, int> newPositions;

    private readonly List<KeyListOperation> operations = [];

    /// <summary>
    ///     The keys that stay in the list, in their sequence as the steps move them.
    ///     Only a diff with a move fills it.
    /// </summary>
    private readonly List<TKey> work = [];

    /// <summary>For each new position, whether the old list has its key.</summary>
    private bool[] newIsKept = [];

    /// <summary>
    ///     For each new position, whether its key is in the longest increasing
    ///     subsequence, thus it does not move.
    /// </summary>
    private bool[] newStays = [];

    /// <summary>For each old position, whether the new list has its key.</summary>
    private bool[] oldIsKept = [];

    /// <summary>For each kept key, the index before it in its subsequence.</summary>
    private int[] previous = [];

    /// <summary>The new position of each kept key, in the old sequence.</summary>
    private int[] sequence = [];

    /// <summary>
    ///     For each length of a subsequence, the index of the kept key that ends the
    ///     subsequence of that length with the smallest position.
    /// </summary>
    private int[] tails = [];

    internal KeyListDiff(IEqualityComparer<TKey> keyEqualityComparer)
    {
        this.keyEqualityComparer = keyEqualityComparer;
        this.newPositions = new Dictionary<TKey, int>(keyEqualityComparer);
    }

    /// <summary>
    ///     Gives the operations from <paramref name="oldList" /> to
    ///     <paramref name="newList" />, or nothing when they are more than
    ///     <paramref name="maxOperations" />.
    /// </summary>
    /// <param name="oldList">The keys before. No key is in it two times.</param>
    /// <param name="oldKeys">The keys of <paramref name="oldList" />, as a set.</param>
    /// <param name="newList">The keys after. No key is in it two times.</param>
    /// <param name="maxOperations">The largest number of operations to give.</param>
    /// <param name="operations">
    ///     The operations, in sequence. The list is valid until the next call.
    /// </param>
    /// <returns>
    ///     <see langword="true" /> with the operations, or <see langword="false" />
    ///     when they are more than <paramref name="maxOperations" />.
    /// </returns>
    /// <remarks>
    ///     This counts the operations before it makes them. Thus, a diff over the
    ///     limit does not make the moves, which cost a scan of the list each. The
    ///     set of the old keys stops a large reset early: each new key that it does
    ///     not have is an insert.
    /// </remarks>
    internal bool TryDiff<TOld, TNew>(
        TOld oldList,
        HashSet<TKey> oldKeys,
        TNew newList,
        int maxOperations,
        out IReadOnlyList<KeyListOperation> operations)
        where TOld : IReadOnlyList<TKey>
        where TNew : IReadOnlyList<TKey>
    {
        operations = this.operations;

        try
        {
            return this.Diff(oldList: oldList, oldKeys: oldKeys, newList: newList, maxOperations: maxOperations);
        }
        finally
        {
            // The buffers keep no key after the diff. Thus, they keep no object out of the list in
            // memory.
            this.newPositions.Clear();
            this.work.Clear();
        }
    }

    // ReSharper disable once SuggestBaseTypeForParameter - A call on the set costs less than one on an interface.
    private bool Diff<TOld, TNew>(TOld oldList, HashSet<TKey> oldKeys, TNew newList, int maxOperations)
        where TOld : IReadOnlyList<TKey>
        where TNew : IReadOnlyList<TKey>
    {
        this.operations.Clear();

        int oldCount = oldList.Count;
        int newCount = newList.Count;

        // Each insert is a key that stays out of the old list, thus also a removal from it, or a key
        // more in the new list. The count of the inserts so far gives the fewest operations. Thus, a
        // reset that changes most keys, as a page turn does, stops after half of the keys.
        if (oldCount - newCount > maxOperations)
        {
            return false;
        }

        int insertsSoFar = 0;
        int firstKept = -1;

        for (int index = 0; index < newCount; index++)
        {
            if (oldKeys.Contains(newList[index]))
            {
                if (firstKept < 0)
                {
                    firstKept = index;
                }

                continue;
            }

            insertsSoFar++;

            if (oldCount - newCount + 2 * insertsSoFar > maxOperations)
            {
                return false;
            }
        }

        if (this.TryShift(
                oldList: oldList,
                newList: newList,
                firstKept: firstKept,
                kept: newCount - insertsSoFar,
                maxOperations: maxOperations))
        {
            return true;
        }

        this.Grow(oldCount: oldCount, newCount: newCount);
        Array.Clear(array: this.newIsKept, index: 0, length: newCount);
        Array.Clear(array: this.newStays, index: 0, length: newCount);

        for (int index = 0; index < newCount; index++)
        {
            this.newPositions.Add(key: newList[index], value: index);
        }

        int kept = 0;

        for (int index = 0; index < oldCount; index++)
        {
            bool isKept = this.newPositions.TryGetValue(key: oldList[index], value: out int position);
            this.oldIsKept[index] = isKept;

            if (!isKept)
            {
                continue;
            }

            this.newIsKept[position] = true;
            this.sequence[kept] = position;
            kept++;
        }

        int removals = oldCount - kept;
        int inserts = newCount - kept;

        if (removals + inserts > maxOperations)
        {
            return false;
        }

        int moves = kept - this.KeepTheLongestIncreasingSubsequence(kept);

        if (removals + moves + inserts > maxOperations)
        {
            return false;
        }

        for (int index = oldCount - 1; index >= 0; index--)
        {
            if (!this.oldIsKept[index])
            {
                this.operations.Add(new KeyListOperation(kind: ListOperationKind.Remove, index: index, oldIndex: index));
            }
        }

        if (moves > 0)
        {
            this.Move(oldList: oldList, newList: newList);
        }

        for (int index = 0; index < newCount; index++)
        {
            if (!this.newIsKept[index])
            {
                this.operations.Add(new KeyListOperation(kind: ListOperationKind.Insert, index: index, oldIndex: index));
            }
        }

        return true;
    }

    /// <summary>
    ///     The diff of a window that moved: the two lists share one run of keys, at
    ///     the start of one list and at a position in the other. A scroll of a page
    ///     is this shape. This test compares keys and reads no dictionary.
    /// </summary>
    /// <returns>
    ///     <see langword="true" /> with the operations, when the lists have this
    ///     shape and the operations are at most <paramref name="maxOperations" />.
    /// </returns>
    /// <remarks>
    ///     A shift moves no key. Thus, its operations are the removals and the
    ///     inserts, in the canonical order, and the moves are the fewest. The search
    ///     for the start of the run stops at the limit, because each key before it
    ///     is one operation.
    /// </remarks>
    private bool TryShift<TOld, TNew>(TOld oldList, TNew newList, int firstKept, int kept, int maxOperations)
        where TOld : IReadOnlyList<TKey>
        where TNew : IReadOnlyList<TKey>
    {
        int oldCount = oldList.Count;
        int newCount = newList.Count;

        if (oldCount == 0 || firstKept < 0)
        {
            return false;
        }

        // The keys at the top of the old list left, and the new list starts inside the old one. Then
        // the old list has the first new key. Otherwise, keys entered at the top, and the first new key
        // that the old list has is the first old key.
        if (firstKept == 0)
        {
            int skipped = this.IndexOfRun(
                longer: oldList,
                shorter: newList,
                first: newList[0],
                maxOperations: maxOperations);

            if (skipped < 0)
            {
                return false;
            }

            int shared = Math.Min(val1: oldCount - skipped, val2: newCount);

            // A key at the top of the old list can come back at the end of the new one. Then the new
            // list keeps more keys than the run. That key is a move, thus the general diff gives it.
            if (kept != shared)
            {
                return false;
            }

            for (int index = oldCount - 1; index >= skipped + shared; index--)
            {
                this.operations.Add(new KeyListOperation(kind: ListOperationKind.Remove, index: index, oldIndex: index));
            }

            for (int index = skipped - 1; index >= 0; index--)
            {
                this.operations.Add(new KeyListOperation(kind: ListOperationKind.Remove, index: index, oldIndex: index));
            }

            for (int index = shared; index < newCount; index++)
            {
                this.operations.Add(new KeyListOperation(kind: ListOperationKind.Insert, index: index, oldIndex: index));
            }

            return true;
        }

        // The old list starts inside the new one, after the keys that entered at the top.
        if (!this.IsRun(longer: newList, start: firstKept, shorter: oldList))
        {
            return false;
        }

        // No key before the run is in the old list. Thus, the old list keeps no key out of the run.
        int stays = Math.Min(val1: newCount - firstKept, val2: oldCount);

        for (int index = oldCount - 1; index >= stays; index--)
        {
            this.operations.Add(new KeyListOperation(kind: ListOperationKind.Remove, index: index, oldIndex: index));
        }

        for (int index = 0; index < firstKept; index++)
        {
            this.operations.Add(new KeyListOperation(kind: ListOperationKind.Insert, index: index, oldIndex: index));
        }

        for (int index = firstKept + stays; index < newCount; index++)
        {
            this.operations.Add(new KeyListOperation(kind: ListOperationKind.Insert, index: index, oldIndex: index));
        }

        return true;
    }

    /// <summary>
    ///     The position in <paramref name="longer" /> where the keys of
    ///     <paramref name="shorter" /> start and follow in sequence, up to the end of
    ///     either list, or -1.
    /// </summary>
    private int IndexOfRun<TLonger, TShorter>(TLonger longer, TShorter shorter, TKey first, int maxOperations)
        where TLonger : IReadOnlyList<TKey>
        where TShorter : IReadOnlyList<TKey>
    {
        int searched = Math.Min(val1: longer.Count, val2: maxOperations + 1);

        for (int index = 0; index < searched; index++)
        {
            if (this.keyEqualityComparer.Equals(x: longer[index], y: first))
            {
                return this.IsRun(longer: longer, start: index, shorter: shorter) ? index : -1;
            }
        }

        return -1;
    }

    /// <summary>
    ///     Whether the keys of <paramref name="shorter" /> follow in sequence in
    ///     <paramref name="longer" /> from <paramref name="start" />, up to the end
    ///     of either list.
    /// </summary>
    private bool IsRun<TLonger, TShorter>(TLonger longer, int start, TShorter shorter)
        where TLonger : IReadOnlyList<TKey>
        where TShorter : IReadOnlyList<TKey>
    {
        int shared = Math.Min(val1: longer.Count - start, val2: shorter.Count);

        for (int index = 0; index < shared; index++)
        {
            if (!this.keyEqualityComparer.Equals(x: longer[start + index], y: shorter[index]))
            {
                return false;
            }
        }

        return true;
    }

    // The moves, by descending target. The keys that stay in the list are in their old sequence after
    // the removals.
    private void Move<TOld, TNew>(TOld oldList, TNew newList)
        where TOld : IReadOnlyList<TKey>
        where TNew : IReadOnlyList<TKey>
    {
        for (int index = 0; index < oldList.Count; index++)
        {
            if (this.oldIsKept[index])
            {
                this.work.Add(oldList[index]);
            }
        }

        // The new position of the kept key after this one, or -1 for the last kept key.
        int next = -1;

        for (int position = newList.Count - 1; position >= 0; position--)
        {
            if (!this.newIsKept[position])
            {
                continue;
            }

            if (!this.newStays[position])
            {
                // The key goes just before the key after it in the new sequence, or to the end. That
                // key is in its place already, because it stays or it moved before this one. A
                // position by its number is not correct: a key that stays and is not in its place
                // yet can be before it.
                TKey key = newList[position];
                int from = this.IndexInWork(key);
                this.work.RemoveAt(from);

                int to = next < 0 ? this.work.Count : this.IndexInWork(newList[next]);
                this.work.Insert(index: to, item: key);

                if (to != from)
                {
                    this.operations.Add(new KeyListOperation(kind: ListOperationKind.Move, index: to, oldIndex: from));
                }
            }

            next = position;
        }
    }

    // The patience method: a binary search for each key, thus O(n log n). It marks the new position of
    // each key in the subsequence, and gives its length.
    private int KeepTheLongestIncreasingSubsequence(int kept)
    {
        int length = 0;

        for (int index = 0; index < kept; index++)
        {
            int value = this.sequence[index];
            int low = 0;
            int high = length;

            while (low < high)
            {
                int middle = (low + high) >> 1;

                if (this.sequence[this.tails[middle]] < value)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            this.previous[index] = low > 0 ? this.tails[low - 1] : -1;
            this.tails[low] = index;

            if (low == length)
            {
                length++;
            }
        }

        for (int index = length > 0 ? this.tails[length - 1] : -1; index >= 0; index = this.previous[index])
        {
            this.newStays[this.sequence[index]] = true;
        }

        return length;
    }

    private int IndexInWork(TKey key)
    {
        for (int index = 0; index < this.work.Count; index++)
        {
            if (this.keyEqualityComparer.Equals(x: this.work[index], y: key))
            {
                return index;
            }
        }

        throw new InvalidOperationException("A key that stays in the list is not in the list of the diff.");
    }

    private void Grow(int oldCount, int newCount)
    {
        if (this.oldIsKept.Length < oldCount)
        {
            this.oldIsKept = new bool[oldCount];
            this.sequence = new int[oldCount];
            this.tails = new int[oldCount];
            this.previous = new int[oldCount];
        }

        if (this.newIsKept.Length < newCount)
        {
            this.newIsKept = new bool[newCount];
            this.newStays = new bool[newCount];
        }
    }
}
