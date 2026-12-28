using System;
using System.Threading;
using System.Threading.Tasks;

namespace SodaFlow.Async;

internal static class AsyncPipelineUtility
{
    /// <summary>
    ///     Runs <paramref name="operation" /> for each send of
    ///     <paramref name="sourceStream" />, and gives the results and the failures as
    ///     streams. The wrappers give their overloads only with the arguments here, as
    ///     they do for the form with sinks.
    /// </summary>
    internal static AsyncPipeline<TInput, TResult> MapAsyncToStreamsImpl<TInput, TResult, TStrategyInput>(
        this Stream<TInput> sourceStream,
        Action<Exception> handleException,
        MapAsyncDeliveryExceptionFactory createDeliveryException,
        MapAsyncEndNotRecordedExceptionFactory createEndNotRecordedException,
        Func<TInput, CancellationToken, Task<TResult>> operation,
        AsyncConcurrencyStrategyBase<TStrategyInput> strategy,
        Func<TInput, TStrategyInput> inputConverter,
        Stream<UnitInternal>? cancelAllStream,
        Stream<Func<AsyncItem<TInput>, bool>>? cancelWhereStream,
        bool cancelOnDispose)
    {
        ThrowHelper.ThrowIfNull(argument: sourceStream, paramName: nameof(sourceStream));
        ThrowHelper.ThrowIfNull(argument: handleException, paramName: nameof(handleException));
        ThrowHelper.ThrowIfNull(argument: operation, paramName: nameof(operation));
        ThrowHelper.ThrowIfNull(argument: strategy, paramName: nameof(strategy));
        ThrowHelper.ThrowIfNull(argument: inputConverter, paramName: nameof(inputConverter));

        return new AsyncPlainPipelineExecutionManager<TInput, TResult, TStrategyInput>(
            strategy: strategy,
            inputConverter: inputConverter,
            handleException: handleException,
            createDeliveryException: createDeliveryException,
            createEndNotRecordedException: createEndNotRecordedException,
            operation: operation,
            cancelAllStream: cancelAllStream,
            cancelWhereStream: cancelWhereStream,
            cancelOnDispose: cancelOnDispose).Attach(sourceStream);
    }

    /// <summary>
    ///     This is
    ///     <see cref="MapAsyncToStreamsImpl{TInput,TResult,TStrategyInput}" /> for an
    ///     operation that reports its progress.
    /// </summary>
    internal static AsyncPipeline<TInput, TProgress, TResult>
        MapAsyncWithProgressImpl<TInput, TProgress, TResult, TStrategyInput>(
        this Stream<TInput> sourceStream,
        Action<Exception> handleException,
        MapAsyncDeliveryExceptionFactory createDeliveryException,
        MapAsyncEndNotRecordedExceptionFactory createEndNotRecordedException,
        Func<TInput, IProgress<TProgress>, CancellationToken, Task<TResult>> operation,
        AsyncConcurrencyStrategyBase<TStrategyInput> strategy,
        Func<TInput, TStrategyInput> inputConverter,
        Stream<UnitInternal>? cancelAllStream,
        Stream<Func<AsyncItem<TInput>, bool>>? cancelWhereStream,
        bool cancelOnDispose)
    {
        ThrowHelper.ThrowIfNull(argument: sourceStream, paramName: nameof(sourceStream));
        ThrowHelper.ThrowIfNull(argument: handleException, paramName: nameof(handleException));
        ThrowHelper.ThrowIfNull(argument: operation, paramName: nameof(operation));
        ThrowHelper.ThrowIfNull(argument: strategy, paramName: nameof(strategy));
        ThrowHelper.ThrowIfNull(argument: inputConverter, paramName: nameof(inputConverter));

        AsyncProgressPipelineExecutionManager<TInput, TProgress, TResult, TStrategyInput> manager =
            new(
                strategy: strategy,
                inputConverter: inputConverter,
                handleException: handleException,
                createDeliveryException: createDeliveryException,
                createEndNotRecordedException: createEndNotRecordedException,
                operation: operation,
                cancelAllStream: cancelAllStream,
                cancelWhereStream: cancelWhereStream,
                cancelOnDispose: cancelOnDispose);

        return new AsyncPipeline<TInput, TProgress, TResult>(
            pipeline: manager.Attach(sourceStream),
            progressStream: manager.ProgressStream);
    }

    /// <summary>
    ///     Gives the result of an operation the shape that the pipeline reads. A null
    ///     Task is a defect of the operation, and it fails the item.
    /// </summary>
    internal static async Task<MapAsyncResult<TResult>> ResultOf<TResult>(Task<TResult>? task) =>
        ResultFactory<TResult>.Instance.FromValue(
            await (task ?? throw new InvalidOperationException("The operation of MapAsync gave null and not a Task."))
                .ConfigureAwait(false));
}
