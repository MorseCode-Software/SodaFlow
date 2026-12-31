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

        return new AsyncPipelineExecutionManager<TInput, TResult, TStrategyInput>(
            strategy: strategy,
            inputConverter: inputConverter,
            handleException: handleException,
            createDeliveryException: createDeliveryException,
            createEndNotRecordedException: createEndNotRecordedException,
            operation: OperationOf(operation),
            cancelAllStream: cancelAllStream,
            cancelWhereStream: cancelWhereStream,
            cancelOnDispose: cancelOnDispose).Attach(sourceStream);
    }

    internal static MapAsyncOperation<TInput, TResult> OperationOf<TInput, TResult>(
        Func<TInput, CancellationToken, Task<TResult>> operation) =>
        new PlainOperation<TInput, TResult>(operation).Run;

    // Gives the operation of the caller, which returns its result, the shape that the pipeline calls.
    private sealed class PlainOperation<TInput, TResult>(in Func<TInput, CancellationToken, Task<TResult>> operation)
    {
        private readonly Func<TInput, CancellationToken, Task<TResult>> operation = operation;

        internal async Task<MapAsyncResult<TResult>> Run(
            TInput input,
            ResultFactory<TResult> resultFactory,
            CancellationToken token)
        {
            Task<TResult> task =
                this.operation(arg1: input, arg2: token)
                ?? throw new InvalidOperationException("The operation of MapAsync gave null and not a Task.");

            return resultFactory.FromValue(await task.ConfigureAwait(false));
        }
    }
}
