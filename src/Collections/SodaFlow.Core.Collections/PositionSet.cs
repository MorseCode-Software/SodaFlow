using System;

namespace SodaFlow.Collections;

/// <summary>
///     A set of positions in a sequence of known length. The positions come in
///     ascending order.
/// </summary>
/// <remarks>
///     A small set is a list of its positions. When the next size of the list is
///     larger than one bit for each position of the sequence, the set changes to
///     those bits. Thus, a large set costs its bits, and the lists before the
///     change cost less than two times the bits. A filter that refuses each key of
///     100,000 keys made a list of 100,000 entries and allocated 2 MB. The bits of
///     100,000 positions cost 12.5 KB.
/// </remarks>
internal sealed class PositionSet
{
    private readonly int length;
    private int[] positions = new int[4];
    private int[]? bits;

    /// <summary>Initializes a new instance of the <see cref="PositionSet" /> class.</summary>
    /// <param name="length">The length of the sequence.</param>
    public PositionSet(int length) => this.length = length;

    /// <summary>The number of positions in the set.</summary>
    public int Count { get; private set; }

    /// <summary>True while the set is a list of its positions, and false when it holds bits.</summary>
    public bool IsList => this.bits is null;

    /// <summary>Adds a position that is larger than each position in the set.</summary>
    /// <param name="position">The position.</param>
    public void Add(int position)
    {
        if (this.bits is null && this.Count == this.positions.Length)
        {
            int words = (this.length + 31) >> 5;

            if (this.Count * 2 > words)
            {
                this.bits = new int[words];

                for (int i = 0; i < this.Count; i++)
                {
                    int earlier = this.positions[i];
                    this.bits[earlier >> 5] |= 1 << (earlier & 31);
                }

                this.positions = [];
            }
            else
            {
                Array.Resize(array: ref this.positions, newSize: this.Count * 2);
            }
        }

        if (this.bits is null)
        {
            this.positions[this.Count] = position;
        }
        else
        {
            this.bits[position >> 5] |= 1 << (position & 31);
        }

        this.Count++;
    }

    /// <summary>True when the set holds a position.</summary>
    /// <param name="position">The position.</param>
    /// <returns>True when the set holds the position.</returns>
    public bool Contains(int position) =>
        this.bits is null
            ? Array.BinarySearch(array: this.positions, index: 0, length: this.Count, value: position) >= 0
            : (this.bits[position >> 5] & (1 << (position & 31))) != 0;

    /// <summary>
    ///     Gives the positions in ascending order, one for each call. The cursor
    ///     starts at zero, and only this method changes it.
    /// </summary>
    /// <param name="cursor">The state of the walk.</param>
    /// <param name="position">The next position, when there is one.</param>
    /// <returns>False when the walk gave each position.</returns>
    public bool TryNext(ref int cursor, out int position)
    {
        if (this.bits is null)
        {
            if (cursor < this.Count)
            {
                position = this.positions[cursor++];
                return true;
            }

            position = -1;
            return false;
        }

        // The cursor is the first position that the walk did not read. An empty rest of a word moves
        // the cursor to the start of the next word.
        while (cursor < this.length)
        {
            uint rest = (uint)this.bits[cursor >> 5] >> (cursor & 31);

            if (rest == 0)
            {
                cursor = ((cursor >> 5) + 1) << 5;
                continue;
            }

            while ((rest & 1) == 0)
            {
                rest >>= 1;
                cursor++;
            }

            position = cursor++;
            return true;
        }

        position = -1;
        return false;
    }
}
