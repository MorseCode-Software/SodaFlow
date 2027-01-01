using System;

namespace SodaFlow.Analyzers;

/// <summary>
///     A count of the states in the locations that a read of a loop leaves,
///     and of their levels. See <see cref="LoopRegion.MaxSizeOfWhatALoopLeaves" />.
/// </summary>
/// <remarks>
///     A state that two parts share is in the count one time for each part.
///     A walk that makes a new state for each part, such as
///     <see cref="LoopState.WithAlso" />, also goes to it one time for each
///     part. The count stops after it goes over a
///     limit. Thus, it does not do more work than the limits.
/// </remarks>
internal struct StateMeasure
{
    /// <summary>The number of states that the count found.</summary>
    public int Size { get; private set; }

    /// <summary>
    ///     The most levels that the count found. A state with no members and
    ///     no content has 1 level. Each level of members or of content adds 1.
    /// </summary>
    public int Height { get; private set; }

    /// <summary>True when the count went over a limit. The count then stops.</summary>
    public readonly bool IsOver =>
        this.Size > LoopRegion.MaxSizeOfWhatALoopLeaves || this.Height > LoopRegion.MaxHeightOfWhatALoopLeaves;

    /// <summary>
    ///     Counts one state. False when the count went over a limit before.
    ///     Then the count does not change, and the caller does not count the
    ///     states in the state.
    /// </summary>
    /// <param name="level">The level of the state: 1 for the state of a location.</param>
    public bool Count(int level)
    {
        if (this.IsOver)
        {
            return false;
        }

        this.Size++;
        this.Height = Math.Max(val1: this.Height, val2: level);

        return true;
    }
}
