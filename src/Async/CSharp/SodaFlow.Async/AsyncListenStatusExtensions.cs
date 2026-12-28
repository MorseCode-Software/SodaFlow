using System;
using System.Threading;
using System.Threading.Tasks;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow.Async;

/// <summary>
///     The Execute overloads of <see cref="AsyncListenStatus{TInput}" /> that use
///     <see cref="Maybe{T}" />. These overloads are extension methods, and not
///     members of the type.
/// </summary>
// SodaFlow.Core.Async cannot refer to Maybe, thus these overloads are here and not on the type.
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
    /// <param name="value">The cell to read.</param>
    /// <returns>
    ///     A Task that gives true when the handler of the value completes, or false
    ///     where the cell holds None.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="status" /> or <paramref name="value" /> is null.
    /// </exception>
    public static Task<bool> Execute<TInput>(this AsyncListenStatus<TInput> status, Cell<Maybe<TInput>> value) =>
        status.Execute(value: value, token: CancellationToken.None);

    /// <summary>
    ///     Puts the value of a cell into the pipeline only where the cell holds Some,
    ///     with a token that cancels this one value. A handler gives its own token
    ///     here. Thus, a cancellation of its item also cancels the work that it waits
    ///     for.
    /// </summary>
    /// <remarks>
    ///     This has the rules of the overload with no token, and the token has the
    ///     rules of
    ///     <see cref="AsyncListenStatus{TInput}.Execute(TInput,CancellationToken)" />.
    /// </remarks>
    /// <typeparam name="TInput">The type of the input values.</typeparam>
    /// <param name="status">The pipeline that gets the value.</param>
    /// <param name="value">The cell to read.</param>
    /// <param name="token">
    ///     Cancels this one value. An item that waits does not start, and the operation
    ///     of an item that runs gets the cancellation through its own token. The
    ///     pipeline never publishes the outcome.
    /// </param>
    /// <returns>
    ///     A Task that gives true when the handler of the value completes, or false
    ///     where the cell holds None.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="status" /> or <paramref name="value" /> is null.
    /// </exception>
    public static Task<bool> Execute<TInput>(
        this AsyncListenStatus<TInput> status,
        Cell<Maybe<TInput>> value,
        CancellationToken token)
    {
        ThrowHelper.ThrowIfNull(argument: status, paramName: nameof(status));
        ThrowHelper.ThrowIfNull(argument: value, paramName: nameof(value));

        return status.ExecuteIfSome(
            read: () =>
                value.SampleImpl()
                    .Match(
                        onSome: MaybeInternal.Some,
                        onNone: static () => MaybeInternal<TInput>.None),
            token: token);
    }
}
