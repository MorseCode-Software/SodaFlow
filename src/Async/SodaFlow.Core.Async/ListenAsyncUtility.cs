using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SodaFlow.Async;

internal static class AsyncListenUtility
{
    /// <summary>
    ///     Runs <paramref name="handler" /> for each send of
    ///     <paramref name="source" />, through a MapAsync pipeline with no results.
    ///     The wrappers give their ListenAsync overloads only with the arguments
    ///     here, as they do for MapAsync.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The pipeline starts each call of the handler after the transaction
    ///         releases the lock. Thus, the code of the handler before its first
    ///         await does not run in the lock. In a Listen handler that starts a
    ///         Task, that code runs in the lock.
    ///     </para>
    ///     <para>
    ///         The pipeline sends each fault of a handler to an errors stream of its
    ///         own. A listener of that stream gives the fault to
    ///         <paramref name="handleException" /> after the transaction releases
    ///         the lock. Thus, no faulted Task goes unobserved, and
    ///         <paramref name="handleException" /> can send to a sink, as it can for
    ///         MapAsync. The errors stream also gets the report of an outcome that a
    ///         listener stopped, such as a listener of the items of the status.
    ///     </para>
    ///     <para>
    ///         <paramref name="unitValue" /> is the one value of the result type of
    ///         the wrapper: Unit in C#, and unit in F#.
    ///     </para>
    /// </remarks>
    internal static AsyncMapStatus<TInput, TUnit> ListenAsyncImpl<TInput, TUnit, TStrategyInput>(
        this Stream<TInput> source,
        Action<Exception> handleException,
        MapAsyncDeliveryExceptionFactory createDeliveryException,
        MapAsyncEndNotRecordedExceptionFactory createEndNotRecordedException,
        Func<TInput, CancellationToken, Task> handler,
        TUnit unitValue,
        AsyncConcurrencyStrategyBase<TStrategyInput> strategy,
        Func<TInput, TStrategyInput> inputConverter,
        Stream<UnitInternal>? cancelAll,
        Stream<IReadOnlyCollection<TInput>>? cancelMatching,
        bool cancelOnDispose,
        IEqualityComparer<TInput>? cancelMatchingComparer)
    {
        ThrowHelper.ThrowIfNull(argument: source, paramName: nameof(source));
        ThrowHelper.ThrowIfNull(argument: handleException, paramName: nameof(handleException));
        ThrowHelper.ThrowIfNull(argument: handler, paramName: nameof(handler));
        ThrowHelper.ThrowIfNull(argument: strategy, paramName: nameof(strategy));
        ThrowHelper.ThrowIfNull(argument: inputConverter, paramName: nameof(inputConverter));

        ListenAsyncOperation<TInput, TUnit> operation = new(handler: handler, unitValue: unitValue);
        StreamSink<Exception> errors = StreamInternal.CreateSinkImpl<Exception>();

        // The listener comes before the pipeline. Thus, the first fault cannot come before it.
        operation.ErrorsListener = errors.ListenImpl(
            handler: error =>
                TransactionInternal.AfterReleaseImpl(() =>
                    AsyncMapTrampoline.Report(handleException: handleException, error: error)));

        return source.MapAsyncImpl(
            results: StreamInternal.CreateSinkImpl<TUnit>(),
            errors: errors,
            handleException: handleException,
            createDeliveryException: createDeliveryException,
            createEndNotRecordedException: createEndNotRecordedException,
            operation: operation.Run,
            strategy: strategy,
            inputConverter: inputConverter,
            cancelAll: cancelAll,
            cancelMatching: cancelMatching,
            cancelOnDispose: cancelOnDispose,
            cancelMatchingComparer: cancelMatchingComparer);
    }

    // The operation of the pipeline. The pipeline holds Run, and Run holds this object. Thus, the
    // listener of the errors lives for as long as the pipeline, and no code must hold it.
    private sealed class ListenAsyncOperation<TInput, TUnit>(
        in Func<TInput, CancellationToken, Task> handler,
        in TUnit unitValue)
    {
        private readonly Func<TInput, CancellationToken, Task> handler = handler;
        private readonly TUnit unitValue = unitValue;

        // This field only holds the listener. No code reads it.
        // ReSharper disable once NotAccessedField.Local - The field keeps the listener of the errors.
        internal IListenerInternal? ErrorsListener;

        internal async Task<MapAsyncResult<TUnit>> Run(TInput input, ResultFactory<TUnit> resultFactory, CancellationToken token)
        {
            Task task =
                this.handler(arg1: input, arg2: token)
                ?? throw new InvalidOperationException("The handler of ListenAsync gave null and not a Task.");

            await task.ConfigureAwait(false);

            return resultFactory.FromValue(this.unitValue);
        }
    }
}
