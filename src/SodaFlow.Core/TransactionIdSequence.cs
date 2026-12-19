using System;
using System.Runtime.CompilerServices;

namespace SodaFlow;

/// <summary>
///     Gives the ids of the transactions, one after the other. It never gives
///     zero, and each id is larger than the id before it.
/// </summary>
/// <remarks>
///     <para>
///         Zero is the id of a root transaction that has no id, and it is the
///         owner of a <see cref="CaptureSlot{T}" /> that holds no value. A
///         transaction with the id zero gets a value from each empty slot that it
///         reads.
///     </para>
///     <para>
///         An id is also the version of a behavior, and a derivation compares
///         versions by size. If the count goes from the largest value to the
///         smallest value, an unlinked derivation keeps a stale value, and
///         nothing tells the caller. Thus, the increment checks for an
///         overflow: the count stops at the largest value, and each call after
///         it throws. That takes hundreds of years. The count starts at zero
///         and cannot wrap, thus it does not go back to zero.
///     </para>
///     <para>
///         The caller holds the count, and this class holds none. Thus, the count
///         of the transactions stays one static field of a primitive type, and a
///         test can start a sequence at each value.
///     </para>
/// </remarks>
internal static class TransactionIdSequence
{
    /// <summary>
    ///     Gives the id that comes after <paramref name="last" />, and puts that id
    ///     in <paramref name="last" />.
    /// </summary>
    /// <param name="last">The last id that this sequence gave.</param>
    /// <exception cref="OverflowException">
    ///     <paramref name="last" /> is <see cref="long.MaxValue" />. The value of
    ///     <paramref name="last" /> does not change.
    /// </exception>
    // Each transaction that gets an id calls this. Without the attribute, the JIT of .NET 10 keeps
    // the call.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static long Next(ref long last) => checked(++last);
}
