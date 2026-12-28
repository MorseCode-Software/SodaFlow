using System;
using System.Threading;
using System.Threading.Tasks;

namespace SodaFlow.Async;

/// <summary>
///     A pipeline that gives streams, with an operation that gets the input and
///     the token. See
///     <see cref="AsyncPipelineExecutionManager{TInput,TResult,TStrategyInput}" />.
/// </summary>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class AsyncPlainPipelineExecutionManager<TInput, TResult, TStrategyInput>
    : AsyncPipelineExecutionManager<TInput, TResult, TStrategyInput>
{
    private readonly Func<TInput, CancellationToken, Task<TResult>> operation;

    internal AsyncPlainPipelineExecutionManager(
        AsyncConcurrencyStrategyBase<TStrategyInput> strategy,
        Func<TInput, TStrategyInput> inputConverter,
        Action<Exception> handleException,
        MapAsyncDeliveryExceptionFactory createDeliveryException,
        MapAsyncEndNotRecordedExceptionFactory createEndNotRecordedException,
        Func<TInput, CancellationToken, Task<TResult>> operation,
        Stream<UnitInternal>? cancelAllStream,
        Stream<Func<AsyncItem<TInput>, bool>>? cancelWhereStream,
        bool cancelOnDispose)
        : base(
            strategy: strategy,
            inputConverter: inputConverter,
            handleException: handleException,
            createDeliveryException: createDeliveryException,
            createEndNotRecordedException: createEndNotRecordedException,
            cancelAllStream: cancelAllStream,
            cancelWhereStream: cancelWhereStream,
            cancelOnDispose: cancelOnDispose) =>
        this.operation = operation;

    private protected override Task<MapAsyncResult<TResult>> CallOperation(
        AsyncItemCancellationSource cancellation,
        TInput input,
        CancellationToken token) =>
        AsyncPipelineUtility.ResultOf(this.operation(arg1: input, arg2: token));
}
