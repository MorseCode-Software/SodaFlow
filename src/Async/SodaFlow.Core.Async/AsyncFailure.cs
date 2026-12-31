using System;
using JetBrains.Annotations;

namespace SodaFlow.Async;

/// <summary>
///     The failure of one item of an <see cref="AsyncPipeline{TInput,TResult}" />:
///     the input of the item, and the exception.
/// </summary>
/// <typeparam name="TInput">The type of the input values.</typeparam>
[PublicAPI]
public sealed class AsyncFailure<TInput>
{
    /// <summary>Holds an input with the exception of its operation.</summary>
    /// <param name="input">The input of the operation that failed.</param>
    /// <param name="exception">The exception.</param>
    /// <exception cref="ArgumentNullException"><paramref name="exception" /> is null.</exception>
    public AsyncFailure(TInput input, Exception exception)
    {
        ThrowHelper.ThrowIfNull(argument: exception, paramName: nameof(exception));

        this.Input = input;
        this.Exception = exception;
    }

    /// <summary>
    ///     The input of the operation that failed, as the source stream gave it.
    /// </summary>
    public TInput Input { get; }

    /// <summary>
    ///     The exception that the operation threw. Where a listener or a strategy
    ///     stopped the send of an outcome, it is the
    ///     <see cref="MapAsyncDeliveryExceptionBase" /> that reports this.
    /// </summary>
    public Exception Exception { get; }
}
