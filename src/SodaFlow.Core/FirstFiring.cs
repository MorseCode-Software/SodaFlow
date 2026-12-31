using System;

namespace SodaFlow;

// The check for a stream that fires the current value in the transaction of the call: Values of a cell, and
// Operational.Value. With no transaction open, the call opens one of its own, and that one ends before the
// caller has the stream. Thus, no code can get the firing, and the stream is only the updates. The two wrappers
// use this check. Stream.Now also fires in the transaction of the call, and makes its own check.
internal static class FirstFiring
{
    internal static void ThrowIfNoTransaction()
    {
        if (!TransactionInternal.HasCurrentTransaction())
        {
            throw new InvalidOperationException(
                "This stream fires the current value in the transaction that makes it, and no transaction is open. "
                + "Call this in Transaction.Run (Transaction.run in F#). For the changes only, use Updates. For a stream "
                + "that fires one value that the code has, use Stream.Now (Stream.now in F#) in Transaction.Run.");
        }
    }
}
