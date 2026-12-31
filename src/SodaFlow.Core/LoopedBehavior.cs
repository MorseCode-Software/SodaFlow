using System;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     A forward reference to a <see cref="Behavior{T}" />. It is equal to the
///     <see cref="Behavior{T}" /> that the loop supplies.
/// </summary>
/// <typeparam name="T">The type of values in the behavior loop.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public class LoopedBehavior<T> : Behavior<T>
{
    private readonly LoopedStream<T> streamLoop;

    internal LoopedBehavior()
        : this(new LoopedStream<T>())
    {
    }

    private LoopedBehavior(LoopedStream<T> streamLoop)
        // ReSharper disable once NullableWarningSuppressionIsUsed - initialValue is assigned to valueProperty on
        // the base class. Only SampleNoTransaction() reads that value, and the base replaces it
        // with the lazy initial value of the loop before the return.
        : base(stream: streamLoop, initialValue: default!) =>
        this.streamLoop = streamLoop;

    internal void Loop(TransactionInternal transaction, Behavior<T> behavior)
    {
        // The block is a function of the user, and it can return null. A null here names that
        // mistake, and not a NullReferenceException inside SodaFlow (G118).
        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract - A block can return null.
        if (behavior is null)
        {
            throw new InvalidOperationException(
                "The block of the loop returned null. It must return the behavior that defines the loop.");
        }

        this.streamLoop.Loop(transaction: transaction, stream: behavior.Updates());
        this.SetLazyInitialValue(behavior.SampleLazy(transaction));
    }

    internal void EndBlock() => this.streamLoop.EndBlock();

    internal override T SampleNoTransaction() =>
        this.streamLoop.IsAssigned
            ? base.SampleNoTransaction()
            : throw SwitchFailure.LoopNotDefined(
                message: "LoopedBehavior was sampled before it was looped. Inside the loop, use SampleLazy, which gives the value after the loop closes.",
                blockCanRun: this.streamLoop.BlockCanRun);
}
