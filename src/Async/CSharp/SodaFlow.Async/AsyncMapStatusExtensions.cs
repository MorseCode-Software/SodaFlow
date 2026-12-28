using System;
using System.Threading.Tasks;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow.Async;

/// <summary>
///     The Execute overloads of <see cref="AsyncMapStatus{TInput,TResult}" /> that
///     use <see cref="Maybe{T}" />. These overloads are extension methods, and not
///     members of the type.
/// </summary>
// SodaFlow.Core.Async cannot refer to Maybe, thus these overloads are here and not on the type.
[PublicAPI]
public static class AsyncMapStatusExtensions
{
    /// <summary>
    ///     Puts the value of a cell into the pipeline only where the cell holds Some,
    ///     and answers with the Task of that value alone. This method reads the cell
    ///     in the transaction that puts the value in, as
    ///     <see cref="AsyncMapStatus{TInput,TResult}.Execute(Cell{TInput})" /> does.
    ///     <para>
    ///         Where the cell holds Some at that instant, the pipeline admits its
    ///         value. The Task then gives Some with the result, and it obeys the rules
    ///         of <see cref="AsyncMapStatus{TInput,TResult}.Execute(TInput)" /> for
    ///         each other condition. Read the remarks of that method.
    ///     </para>
    ///     <para>
    ///         Where the cell holds None at that instant, the pipeline admits nothing
    ///         and the operation does not run. The Task gives None. This method does
    ///         not wait for the cell to hold Some. A cancellation never gives None,
    ///         thus None always tells that the cell held None.
    ///     </para>
    /// </summary>
    /// <typeparam name="TInput">The type of the input values.</typeparam>
    /// <typeparam name="TResult">The type of the results.</typeparam>
    /// <param name="status">The pipeline that gets the value.</param>
    /// <param name="valueCell">The cell to read.</param>
    /// <returns>
    ///     The Task of the value that the cell gives, or a Task that gives None where
    ///     the cell holds None.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="status" /> or <paramref name="valueCell" /> is null.
    /// </exception>
    public static Task<Maybe<TResult>> Execute<TInput, TResult>(
        this AsyncMapStatus<TInput, TResult> status,
        Cell<Maybe<TInput>> valueCell)
    {
        ThrowHelper.ThrowIfNull(argument: status, paramName: nameof(status));
        ThrowHelper.ThrowIfNull(argument: valueCell, paramName: nameof(valueCell));

        ExecuteCompletion<TResult, Maybe<TResult>> completion = new(Maybe<TResult>.Some);

        status.ExecuteIfSome(
            read: () =>
                valueCell.SampleImpl()
                    .Match(
                        onSome: MaybeInternal.Some,
                        onNone: static () => MaybeInternal<TInput>.None),
            completion: completion,
            onNone: () => completion.TrySetOutput(Maybe<TResult>.None));

        return completion.Task;
    }
}
