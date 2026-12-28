using System;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow.Functional;

namespace SodaFlow.Async;

public static partial class AsyncStreamExtensions
{
    /// <summary>
    ///     Runs <paramref name="operation" /> for each send of
    ///     <paramref name="sourceStream" />, and gives the results and the failures as
    ///     streams of the pipeline that it returns. This overload is for a strategy
    ///     that does not read the input, such as Parallel, Queue, and SwitchLatest.
    /// </summary>
    /// <remarks>
    ///     The pipeline makes its two streams, and no other code can send into them. A
    ///     failure carries its input. Where a result must contain a part of a SodaFlow
    ///     graph, use an overload with two sinks, because its operation can give a
    ///     function that makes the result in the transaction.
    /// </remarks>
    /// <typeparam name="TInput">The type in the source stream.</typeparam>
    /// <typeparam name="TResult">The type that <paramref name="operation" /> gives.</typeparam>
    /// <param name="sourceStream">
    ///     The stream of inputs. After a disposal of the pipeline, the pipeline ignores
    ///     each subsequent send.
    /// </param>
    /// <param name="handleException">
    ///     Gets each exception that has no caller and that the errors stream cannot
    ///     give, such as one from a listener of that stream. For one end of an item, it
    ///     gets three exceptions at the most. A throw from it ends the process.
    /// </param>
    /// <param name="operation">
    ///     The asynchronous work for each input. Its token cancels this one item. An
    ///     operation that ignores the token continues to its end, and a cancellation
    ///     then only stops the publication of its result. The operation can start on a
    ///     thread other than the thread of the send. Thus, it must not depend on a
    ///     synchronization context that it captured.
    /// </param>
    /// <param name="strategy">The control of operations that overlap.</param>
    /// <param name="options">
    ///     This is optional. It gives the cancellation streams, and the effect of a
    ///     disposal on the items in progress.
    /// </param>
    /// <returns>
    ///     The pipeline, with its results, its failures, the items that it tracks, and
    ///     Execute. A disposal of it stops the pipeline. Keep it. When no code holds
    ///     it, or a part of the graph that comes from it, the next garbage collection
    ///     stops the pipeline.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="sourceStream" />, <paramref name="handleException" />,
    ///     <paramref name="operation" />, or <paramref name="strategy" /> is null.
    /// </exception>
    public static AsyncPipeline<TInput, TResult> MapAsync<TInput, TResult>(
        this Stream<TInput> sourceStream,
        Action<Exception> handleException,
        Func<TInput, CancellationToken, Task<TResult>> operation,
        AsyncConcurrencyStrategyBase<Unit> strategy,
        AsyncPipelineOptions<TInput>? options = null)
    {
        ThrowHelper.ThrowIfNull(argument: sourceStream, paramName: nameof(sourceStream));
        ThrowHelper.ThrowIfNull(argument: handleException, paramName: nameof(handleException));
        ThrowHelper.ThrowIfNull(argument: operation, paramName: nameof(operation));
        ThrowHelper.ThrowIfNull(argument: strategy, paramName: nameof(strategy));

        return sourceStream.MapAsyncToStreamsImpl(
            handleException: handleException,
            createDeliveryException: MapAsyncDeliveryException.Create,
            createEndNotRecordedException: MapAsyncEndNotRecordedException.Create,
            operation: operation,
            strategy: strategy,
            inputConverter: static _ => Unit.Value,
            cancelAllStream: ToUnitInternalStream(options?.CancelAllStream),
            cancelWhereStream: options?.CancelWhereStream,
            cancelOnDispose: options?.CancelOnDispose ?? true);
    }

    /// <summary>
    ///     Runs <paramref name="operation" /> for each send of
    ///     <paramref name="sourceStream" />, and gives the results and the failures as
    ///     streams of the pipeline that it returns. This overload is for a strategy
    ///     that reads the input, such as QueuePerGroup.
    /// </summary>
    /// <remarks>
    ///     The pipeline makes its two streams, and no other code can send into them. A
    ///     failure carries its input. Where a result must contain a part of a SodaFlow
    ///     graph, use an overload with two sinks, because its operation can give a
    ///     function that makes the result in the transaction.
    /// </remarks>
    /// <typeparam name="TInput">The type in the source stream.</typeparam>
    /// <typeparam name="TResult">The type that <paramref name="operation" /> gives.</typeparam>
    /// <typeparam name="TStrategyInput">
    ///     The input type of <paramref name="strategy" />, which is
    ///     <typeparamref name="TInput" /> or a base type of it. The compiler infers it.
    /// </typeparam>
    /// <param name="sourceStream">
    ///     The stream of inputs. After a disposal of the pipeline, the pipeline ignores
    ///     each subsequent send.
    /// </param>
    /// <param name="handleException">
    ///     Gets each exception that has no caller and that the errors stream cannot
    ///     give, such as one from a listener of that stream. For one end of an item, it
    ///     gets three exceptions at the most. A throw from it ends the process.
    /// </param>
    /// <param name="operation">
    ///     The asynchronous work for each input. Its token cancels this one item. An
    ///     operation that ignores the token continues to its end, and a cancellation
    ///     then only stops the publication of its result. The operation can start on a
    ///     thread other than the thread of the send. Thus, it must not depend on a
    ///     synchronization context that it captured.
    /// </param>
    /// <param name="strategy">The control of operations that overlap.</param>
    /// <param name="options">
    ///     This is optional. It gives the cancellation streams, and the effect of a
    ///     disposal on the items in progress.
    /// </param>
    /// <returns>
    ///     The pipeline, with its results, its failures, the items that it tracks, and
    ///     Execute. A disposal of it stops the pipeline. Keep it. When no code holds
    ///     it, or a part of the graph that comes from it, the next garbage collection
    ///     stops the pipeline.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="sourceStream" />, <paramref name="handleException" />,
    ///     <paramref name="operation" />, or <paramref name="strategy" /> is null.
    /// </exception>
    public static AsyncPipeline<TInput, TResult> MapAsync<TInput, TResult, TStrategyInput>(
        this Stream<TInput> sourceStream,
        Action<Exception> handleException,
        Func<TInput, CancellationToken, Task<TResult>> operation,
        AsyncConcurrencyStrategyBase<TStrategyInput> strategy,
        AsyncPipelineOptions<TInput>? options = null)
        where TInput : TStrategyInput
    {
        ThrowHelper.ThrowIfNull(argument: sourceStream, paramName: nameof(sourceStream));
        ThrowHelper.ThrowIfNull(argument: handleException, paramName: nameof(handleException));
        ThrowHelper.ThrowIfNull(argument: operation, paramName: nameof(operation));
        ThrowHelper.ThrowIfNull(argument: strategy, paramName: nameof(strategy));

        return sourceStream.MapAsyncToStreamsImpl(
            handleException: handleException,
            createDeliveryException: MapAsyncDeliveryException.Create,
            createEndNotRecordedException: MapAsyncEndNotRecordedException.Create,
            operation: operation,
            strategy: strategy,
            inputConverter: static v => v,
            cancelAllStream: ToUnitInternalStream(options?.CancelAllStream),
            cancelWhereStream: options?.CancelWhereStream,
            cancelOnDispose: options?.CancelOnDispose ?? true);
    }
}
