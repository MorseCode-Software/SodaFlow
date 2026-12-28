using System;
using System.Threading.Tasks;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow.Async;

/// <summary>
///     The Execute overload of <see cref="AsyncListenStatus{TInput}" /> that uses
///     <see cref="Maybe{T}" />. This overload is an extension method, and not a
///     member of the type.
/// </summary>
// SodaFlow.Core.Async cannot refer to Maybe, thus this overload is here and not on the type.
[PublicAPI]
public static class AsyncListenStatusExtensions
{
    /// <summary>
    ///     Puts the value of a cell into the pipeline only where the cell holds Some,
    ///     and answers with the Task of that value alone. This method reads the cell
    ///     in the transaction that puts the value in, as
    ///     <see cref="AsyncListenStatus{TInput}.Execute(Cell{TInput})" /> does.
    ///     <para>
    ///         Where the cell holds Some at that instant, the pipeline admits its
    ///         value. The Task then gives true when the handler completes, and it
    ///         obeys the rules of
    ///         <see cref="AsyncListenStatus{TInput}.Execute(TInput)" /> for each
    ///         other condition.
    ///     </para>
    ///     <para>
    ///         Where the cell holds None at that instant, the pipeline admits nothing
    ///         and the handler does not run. The Task gives false. This method does
    ///         not wait for the cell to hold Some. A cancellation never gives false,
    ///         thus false always tells that the cell held None.
    ///     </para>
    /// </summary>
    /// <typeparam name="TInput">The type of the input values.</typeparam>
    /// <param name="status">The pipeline that gets the value.</param>
    /// <param name="valueCell">The cell to read.</param>
    /// <returns>
    ///     A Task that gives true when the handler of the value completes, or false
    ///     where the cell holds None.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="status" /> or <paramref name="valueCell" /> is null.
    /// </exception>
    public static Task<bool> Execute<TInput>(this AsyncListenStatus<TInput> status, Cell<Maybe<TInput>> valueCell)
    {
        ThrowHelper.ThrowIfNull(argument: status, paramName: nameof(status));
        ThrowHelper.ThrowIfNull(argument: valueCell, paramName: nameof(valueCell));

        return status.ExecuteIfSome(
            read: () =>
                valueCell.SampleImpl()
                    .Match(
                        onSome: MaybeInternal.Some,
                        onNone: static () => MaybeInternal<TInput>.None));
    }
}
