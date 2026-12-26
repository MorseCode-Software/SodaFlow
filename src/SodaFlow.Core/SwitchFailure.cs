using System;
using System.Runtime.CompilerServices;

namespace SodaFlow;

// The first selection of a switch after the transaction that made the switch failed. A failure
// discards the sends of a transaction, and not the graph that it made. The switch stays in the
// graph, but the failure can discard its first selection. SwitchS, SwitchB, and SwitchC then
// select in the transaction that the failure opens. See TransactionInternal.AfterFailureImpl.
internal static class SwitchFailure
{
    // Each exception that a loop with no definition threw after its block ended. The table uses
    // only the key, and each value is null. The table holds each key weakly, thus it keeps no
    // exception alive. It is safe for each thread.
    private static readonly ConditionalWeakTable<InvalidOperationException, object?> LoopsNotDefined = new();

    // Samples the outer behavior of a switch for the selection after a failure. Answers no value
    // where the sample reads a loop that has no definition. The failed body did not define that
    // loop, and no later code can define it. Thus, the outer behavior has no value, and the switch
    // stays with no selection. Each other throw goes to the caller, after the exception that failed
    // the transaction. The test is on the instance that a loop threw. Thus, an
    // InvalidOperationException from different code goes to the caller.
    internal static MaybeInternal<T> SampleOuter<T>(Behavior<T> outerBehavior)
    {
        try
        {
            return MaybeInternal<T>.Some(outerBehavior.SampleNoTransaction());
        }
        catch (InvalidOperationException e) when (LoopsNotDefined.TryGetValue(key: e, value: out _))
        {
            return MaybeInternal<T>.None;
        }
    }

    // True for an exception that a loop threw when no code could define it. A lazy sample that a failed
    // transaction did not read uses this test too. See LazySample.
    internal static bool IsLoopNotDefined(Exception exception) =>
        exception is InvalidOperationException e && LoopsNotDefined.TryGetValue(key: e, value: out _);

    // The exception for a sample of a loop that has no definition. The type and the message are the
    // same in each condition. The table above records the instance only where the block of the loop
    // ended. A read while the block runs is a mistake in the block, and the caller must get it. That
    // is also true where the block runs in the function of an operator.
    internal static InvalidOperationException LoopNotDefined(string message, bool blockCanRun)
    {
        InvalidOperationException exception = new(message);

        if (!blockCanRun)
        {
            LoopsNotDefined.Add(key: exception, value: null);
        }

        return exception;
    }
}
