using System;

namespace SodaFlow;

// The first selection of a switch after the transaction that made the switch failed. A failure
// discards the sends of a transaction, and not the graph that it made. The switch stays in the
// graph, but the failure can discard its first selection. SwitchS, SwitchB, and SwitchC come here
// from the discard of a last action, after the lock is free.
internal static class SwitchFailure
{
    // The selection runs in a new transaction. A throw from it does not go to the caller. The
    // caller gets the exception that failed the transaction, which is the cause. Such a throw
    // occurs where the outer behavior has no value, as a loop that the failed body did not define.
    // The switch then has no selection, and nothing can give it one.
    internal static void SelectAfterAFailure<TState>(Action<TransactionInternal, TState> select, TState state)
    {
        try
        {
            TransactionInternal.ApplyInNewTransaction(
                code: static (trans, s) =>
                {
                    s.Select(arg1: trans, arg2: s.State);

                    return UnitInternal.Value;
                },
                state: (Select: select, State: state));
        }
        catch (Exception)
        {
            // See the comment of this method.
        }
    }
}
