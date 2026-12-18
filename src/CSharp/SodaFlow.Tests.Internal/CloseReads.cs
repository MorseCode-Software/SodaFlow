using System;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Reads the value of a cell at the close of a transaction. A lazy sample gives
///     the committed value, thus these tests read the pending update in a different
///     way.
/// </summary>
internal static class CloseReads
{
    /// <summary>
    ///     Runs <paramref name="send" /> in a transaction, and reads the value of the
    ///     cell in a last action of that transaction.
    /// </summary>
    /// <remarks>
    ///     The last action calls <see cref="Behavior{T}.PendingOrCurrent" />, as the
    ///     initial sample of a bindable does. For an unlinked derived cell, that read
    ///     pulls the pending updates of its inputs.
    /// </remarks>
    internal static T ReadAtTheClose<T>(Cell<T> cell, Action send) =>
        TransactionInternal.Apply(code: (transaction, _) =>
        {
            send();

            // An array of one element holds the value, thus no default value of T is necessary.
            T[] value = new T[1];
            transaction.Last(() => value[0] = cell.PendingOrCurrent());

            return value;
        })[0];
}
