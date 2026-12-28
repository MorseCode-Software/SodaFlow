using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SodaFlow.Async;

internal static class AsyncListenUtility
{
    private static readonly Action NoAction = static () => { };

    /// <summary>
    ///     Runs <paramref name="handler" /> for each send of
    ///     <paramref name="sourceStream" />, through a MapAsync pipeline with no
    ///     results. The wrappers give their ListenAsync overloads only with the
    ///     arguments here, as they do for MapAsync.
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
    ///         the lock, and only when that transaction commits. Thus, no faulted
    ///         Task goes unobserved, and
    ///         <paramref name="handleException" /> can send to a sink, as it can for
    ///         MapAsync. The errors stream also gets the report of an outcome that a
    ///         listener stopped, such as a listener of the items of the status.
    ///     </para>
    ///     <para>
    ///         The result type of the pipeline is UnitInternal. The status hides it,
    ///         thus no wrapper has to give the unit type of its language.
    ///     </para>
    /// </remarks>
    internal static AsyncListenStatus<TInput> ListenAsyncImpl<TInput, TStrategyInput>(
        this Stream<TInput> sourceStream,
        Action<Exception> handleException,
        MapAsyncDeliveryExceptionFactory createDeliveryException,
        MapAsyncEndNotRecordedExceptionFactory createEndNotRecordedException,
        Func<TInput, CancellationToken, Task> handler,
        AsyncConcurrencyStrategyBase<TStrategyInput> strategy,
        Func<TInput, TStrategyInput> inputConverter,
        Stream<UnitInternal>? cancelAllStream,
        Stream<IReadOnlyCollection<TInput>>? cancelMatchingStream,
        bool cancelOnDispose,
        IEqualityComparer<TInput>? cancelMatchingComparer)
    {
        ThrowHelper.ThrowIfNull(argument: sourceStream, paramName: nameof(sourceStream));
        ThrowHelper.ThrowIfNull(argument: handleException, paramName: nameof(handleException));
        ThrowHelper.ThrowIfNull(argument: handler, paramName: nameof(handler));
        ThrowHelper.ThrowIfNull(argument: strategy, paramName: nameof(strategy));
        ThrowHelper.ThrowIfNull(argument: inputConverter, paramName: nameof(inputConverter));

        ListenAsyncOperation<TInput> operation = new(handler);
        StreamSink<Exception> errorsStreamSink = StreamInternal.CreateSinkImpl<Exception>();

        // The listener comes before the pipeline. Thus, the first fault cannot come before it.
        //
        // The report waits for the commit. A transaction that sends an error can fail, and the
        // pipeline then sends that error again, in a report, in a transaction of its own. A report
        // from the transaction that failed gave handleException the same fault two times.
        operation.ErrorsListener = errorsStreamSink.ListenImpl(
            handler: error =>
                TransactionInternal.CurrentTransaction().AfterLast(
                    commit: () =>
                        TransactionInternal.AfterReleaseImpl(() =>
                            ReportAfterTheRelease(handleException: handleException, error: error)),
                    discard: NoAction));

        AsyncMapStatus<TInput, UnitInternal> status = sourceStream.MapAsyncImpl(
            resultsStreamSink: StreamInternal.CreateSinkImpl<UnitInternal>(),
            errorsStreamSink: errorsStreamSink,
            handleException: handleException,
            createDeliveryException: createDeliveryException,
            createEndNotRecordedException: createEndNotRecordedException,
            operation: operation.Run,
            strategy: strategy,
            inputConverter: inputConverter,
            cancelAllStream: cancelAllStream,
            cancelMatchingStream: cancelMatchingStream,
            cancelOnDispose: cancelOnDispose,
            cancelMatchingComparer: cancelMatchingComparer);

        return new AsyncListenStatus<TInput>(status);
    }

    // At the depth limit of the core, a send in handleException cannot open a transaction on this
    // thread. Thus, the report then goes to the thread pool. See AsyncMapPool.
    private static void ReportAfterTheRelease(Action<Exception> handleException, Exception error)
    {
        if (AsyncMapPool.RunsOnThePoolAtTheLimit(
                state: (Handle: handleException, Error: error),
                work: static state => AsyncMapTrampoline.Report(handleException: state.Handle, error: state.Error),
                onFailure: static (state, failure) => AsyncMapTrampoline.Report(handleException: state.Handle, error: failure)))
        {
            return;
        }

        AsyncMapTrampoline.Report(handleException: handleException, error: error);
    }

    // The operation of the pipeline. The pipeline holds Run, and Run holds this object. Thus, the
    // listener of the errors lives for as long as the pipeline, and no code must hold it.
    private sealed class ListenAsyncOperation<TInput>(in Func<TInput, CancellationToken, Task> handler)
    {
        private readonly Func<TInput, CancellationToken, Task> handler = handler;

        // This field only holds the listener. No code reads it.
        // ReSharper disable once NotAccessedField.Local - The field keeps the listener of the errors.
        internal IListenerInternal? ErrorsListener;

        internal async Task<MapAsyncResult<UnitInternal>> Run(TInput input, ResultFactory<UnitInternal> resultFactory, CancellationToken token)
        {
            Task task =
                this.handler(arg1: input, arg2: token)
                ?? throw new InvalidOperationException("The handler of ListenAsync gave null and not a Task.");

            await task.ConfigureAwait(false);

            return resultFactory.FromValue(UnitInternal.Value);
        }
    }
}
