using System;
using System.Collections.Generic;

namespace SodaFlow;

internal static class CellExtensionMethodsInternal
{
    // These overloads check the copy for a null element, as the overloads of LiftBehaviorsImpl do.
    internal static Cell<TResult> LiftCellsImpl<T, T2, TResult>(
        this IEnumerable<T2> c,
        Func<IReadOnlyList<T>, TResult> f,
        string paramName)
        where T2 : Cell<T>
    {
        T2[] inputs = [.. c];
        Elements.ThrowIfAnyNull(items: inputs, paramName: paramName);

        return LiftCellsImpl(inputs: inputs, f: f);
    }

    internal static Cell<TResult> LiftCellsImpl<T, T2, TResult>(
        this IReadOnlyCollection<T2> c,
        Func<IReadOnlyList<T>, TResult> f,
        string paramName)
        where T2 : Cell<T>
    {
        T2[] inputs = [.. c];
        Elements.ThrowIfAnyNull(items: inputs, paramName: paramName);

        return LiftCellsImpl(inputs: inputs, f: f);
    }

    // The list lift of BehaviorExtensionMethodsInternal, held in a cell. The array is the lift's
    // own copy, as it is there.
    private static Cell<TResult> LiftCellsImpl<T, T2, TResult>(T2[] inputs, Func<IReadOnlyList<T>, TResult> f)
        where T2 : Cell<T> =>
        TransactionInternal.Apply(
            code: static (transaction1, _, state) =>
                BehaviorExtensionMethodsInternal.LiftBehaviors(
                        transaction1: transaction1,
                        inputs: state.Inputs,
                        f: state.F)
                    .HoldCell(transaction1),
            state: (Inputs: inputs, F: f));
}
