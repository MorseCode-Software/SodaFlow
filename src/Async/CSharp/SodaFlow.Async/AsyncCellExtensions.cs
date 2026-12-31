using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow.Async;

/// <summary>
///     The extension method that makes an asynchronous function of a cell.
/// </summary>
[PublicAPI]
public static class AsyncCellExtensions
{
    /// <summary>
    ///     Runs <paramref name="operation" /> for the value of
    ///     <paramref name="cell" />, and again for each different value after it. It
    ///     gives the state for the current value: Loading, Loaded, or Failed.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The state becomes Loading in the transaction that changes the input, and
    ///         the operation for the earlier input gets a cancellation. That operation
    ///         publishes nothing, also where it ignores the cancellation.
    ///     </para>
    ///     <para>
    ///         The first operation starts after the transaction of this call. An input
    ///         that is equal to the one before it starts no operation. A transaction that
    ///         fails starts none.
    ///     </para>
    /// </remarks>
    /// <typeparam name="T">The type of the input.</typeparam>
    /// <typeparam name="TResult">The type that <paramref name="operation" /> gives.</typeparam>
    /// <param name="cell">The cell of the input.</param>
    /// <param name="handleException">
    ///     Gets each exception that has no caller and that the state cannot show, such
    ///     as one from a listener of the state. A throw from it ends the process.
    /// </param>
    /// <param name="operation">
    ///     The asynchronous work for one input. Its token is canceled when the input
    ///     changes. The operation can start on a thread other than the thread of the
    ///     send. Thus, it must not depend on a synchronization context that it captured.
    /// </param>
    /// <param name="comparer">
    ///     This is optional. It tells if two inputs are equal. The default is
    ///     <see cref="EqualityComparer{T}.Default" />.
    /// </param>
    /// <returns>
    ///     The function, with the cell of its state. A disposal of it stops it. Keep
    ///     it. When no code holds it, or a part of the graph that comes from it, the
    ///     next garbage collection stops it.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="cell" />, <paramref name="handleException" />, or
    ///     <paramref name="operation" /> is null.
    /// </exception>
    public static AsyncCell<TResult> MapAsync<T, TResult>(
        this Cell<T> cell,
        Action<Exception> handleException,
        Func<T, CancellationToken, Task<TResult>> operation,
        IEqualityComparer<T>? comparer = null)
    {
        ThrowHelper.ThrowIfNull(argument: cell, paramName: nameof(cell));
        ThrowHelper.ThrowIfNull(argument: handleException, paramName: nameof(handleException));
        ThrowHelper.ThrowIfNull(argument: operation, paramName: nameof(operation));

        (Cell<AsyncValue<TResult>> stateCell, AsyncMapStatus<T> status) =
            cell.MapAsyncToAStateImpl(
                handleException: handleException,
                createDeliveryException: MapAsyncDeliveryException.Create,
                createEndNotRecordedException: MapAsyncEndNotRecordedException.Create,
                operation: operation,
                areEqual: (comparer ?? EqualityComparer<T>.Default).Equals,
                loading: static last =>
                    AsyncValue<TResult>.Loading(
                        last.Match(onSome: Maybe<TResult>.Some, onNone: static () => Maybe<TResult>.None)),
                loaded: AsyncValue<TResult>.Loaded,
                failed: AsyncValue<TResult>.Failed);

        return new AsyncCell<TResult>(valueCell: stateCell, pipeline: status);
    }
}
