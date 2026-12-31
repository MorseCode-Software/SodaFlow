using System;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     A forward reference to a <see cref="Stream{T}" />. It is equal to the
///     <see cref="Stream{T}" /> that the loop supplies.
/// </summary>
/// <typeparam name="T">The type of values fired by the stream loop.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public class LoopedStream<T> : Stream<T>
{
    // The transaction that made this loop. The block of the loop runs in it, and each value of Id
    // is for one transaction. Zero is no transaction.
    private readonly long transactionId = TransactionInternal.GetCurrentTransaction()?.Id ?? 0;

    // Only Loop writes this, and the transaction lock is held there. A different thread can read it.
    private volatile bool isAssigned;

    private bool blockEnded;

    internal LoopedStream()
        : base(new LoopKeepListenersAlive())
    {
    }

    internal bool IsAssigned => this.isAssigned;

    // True while the block of this loop can run. A read of the loop is then a mistake in the block.
    // After that, no code can define a loop that has no definition. The published wrappers of 6.0.0
    // to 6.1.1 do not call EndBlock. Thus, the end of the transaction also ends the block.
    internal bool BlockCanRun =>
        !this.blockEnded && TransactionInternal.GetCurrentTransaction()?.Id == this.transactionId;

    // Each block form of a cell or a behavior calls this in a finally, thus also after the block or
    // Loop threw. The block forms of a stream do not call it, because only a cell and a behavior read
    // BlockCanRun.
    internal void EndBlock() => this.blockEnded = true;

    internal void Loop(TransactionInternal transaction, Stream<T> stream)
    {
        // The block is a function of the user, and it can return null. A null here names that
        // mistake, and not a NullReferenceException inside SodaFlow (G118).
        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract - A block can return null.
        if (stream is null)
        {
            throw new InvalidOperationException(
                "The block of the loop returned null. It must return the stream that defines the loop.");
        }

        if (this.isAssigned)
        {
            throw new InvalidOperationException("Loop was looped more than once.");
        }

        this.isAssigned = true;

        this.AttachListenerInternal(
            stream.Listen(
                target: this.Node,
                transaction: transaction,
                action: new SendInto<T>(this),
                suppressEarlierFirings: false));

        // The constructor gives each loop stream a set of this type.
        ((LoopKeepListenersAlive)this.KeepListenersAlive).Close(stream.KeepListenersAlive);
    }
}
