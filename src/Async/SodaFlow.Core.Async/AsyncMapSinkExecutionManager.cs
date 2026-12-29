using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SodaFlow.Async;

/// <summary>
///     The form of the pipeline that sends to the sinks of the caller. An error
///     is the exception alone, and a cancelMatching stream names the inputs to
///     cancel. See
///     <see cref="AsyncMapExecutionManager{TInput,TResult,TStrategyInput}" />.
/// </summary>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class AsyncMapSinkExecutionManager<TInput, TResult, TStrategyInput>
    : AsyncMapExecutionManager<TInput, TResult, TStrategyInput>
{
    private readonly IEqualityComparer<TInput> cancelMatchingComparer;
    private readonly Stream<IReadOnlyCollection<TInput>>? cancelMatchingStream;
    private readonly StreamSink<Exception> errorsStreamSink;
    private readonly MapAsyncOperation<TInput, TResult> operation;

    private IListener? cancelMatchingListener;

    internal AsyncMapSinkExecutionManager(
        AsyncConcurrencyStrategyBase<TStrategyInput> strategy,
        Func<TInput, TStrategyInput> inputConverter,
        StreamSink<TResult> resultsStreamSink,
        StreamSink<Exception> errorsStreamSink,
        Action<Exception> handleException,
        MapAsyncDeliveryExceptionFactory createDeliveryException,
        MapAsyncEndNotRecordedExceptionFactory createEndNotRecordedException,
        MapAsyncOperation<TInput, TResult> operation,
        Stream<UnitInternal>? cancelAllStream,
        Stream<IReadOnlyCollection<TInput>>? cancelMatchingStream,
        bool cancelOnDispose,
        IEqualityComparer<TInput> cancelMatchingComparer)
        : base(
            strategy: strategy,
            inputConverter: inputConverter,
            resultsStreamSink: resultsStreamSink,
            handleException: handleException,
            createDeliveryException: createDeliveryException,
            createEndNotRecordedException: createEndNotRecordedException,
            cancelAllStream: cancelAllStream,
            cancelOnDispose: cancelOnDispose)
    {
        this.errorsStreamSink = errorsStreamSink;
        this.operation = operation;
        this.cancelMatchingStream = cancelMatchingStream;
        this.cancelMatchingComparer = cancelMatchingComparer;
    }

    // A static lambda passes this and the source as the state, thus Attach captures nothing.
    internal AsyncMapStatus<TInput, TResult> Attach(Stream<TInput> sourceStream) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
            {
                Cell<TrackedQueue> trackedCell =
                    state.Self.AttachInTransaction(transaction: transaction, sourceStream: state.Source);

                return new AsyncMapStatus<TInput, TResult>(
                    isRunningCell: IsRunningCellOf(trackedCell),
                    itemsCell: ItemsCellOf(trackedCell),
                    dispose: state.Self.Dispose,
                    execute: state.Self.Execute,
                    executeCell: state.Self.ExecuteFromCell,
                    executeIfSome: state.Self.ExecuteIfSome);
            },
            state: (Self: this, Source: sourceStream));

    private protected override Task<MapAsyncResult<TResult>> CallOperation(
        AsyncItemCancellationSource cancellation,
        TInput input,
        CancellationToken token) =>
        this.operation(input: input, resultFactory: ResultFactory<TResult>.Instance, token: token);

    private protected override void SendError(TInput input, Exception error) =>
        this.errorsStreamSink.SendImpl(error);

    private protected override void SendReport(MaybeInternal<TInput> input, MapAsyncDeliveryExceptionBase report) =>
        TransactionInternal.ApplyInNewTransaction(
            code: static (_, state) =>
            {
                state.Errors.SendImpl(state.Report);

                return UnitInternal.Value;
            },
            state: (Errors: this.errorsStreamSink, Report: report));

    private protected override void ListenToTheCancellations()
    {
        if (this.cancelMatchingStream != null)
        {
            this.cancelMatchingListener =
                this.cancelMatchingStream
                    .SnapshotImpl(
                        behavior: this.TrackedCell,
                        f: static (toCancel, queue) => (ToCancel: toCancel, Queue: queue))
                    .ListenImpl(pair =>
                    {
                        if (pair.ToCancel.Count == 0)
                        {
                            return;
                        }

                        // This compares against the initial TInput value of each tracked Entry,
                        // which is Entry.Value, with the comparer that the caller gave.
                        // cancelMatching uses TInput and not TStrategyInput, thus this code needs
                        // no conversion.
                        //
                        // The selection runs here, in the transaction, and not with the cancel
                        // after it. It calls the comparer, which is code of the caller.
                        // A throw from that code here fails the transaction and cancels nothing.
                        // ReSharper disable once UseCollectionExpression - The constructor makes the set with room for each input, and a spread makes it grow.
                        HashSet<TInput> targets = new(collection: pair.ToCancel, comparer: this.cancelMatchingComparer);

                        this.CancelAfterCommit(pair.Queue.FindAll(e => targets.Contains(e.Value)));
                    });
        }
    }

    // No send waits for these listeners, thus they go now. A send here also throws in a callback,
    // and this disposal is legal there.
    private protected override void EndTheListenersOfADisposalThatDoesNotCancel() => this.RemoveListeners();

    private protected override void RemoveListeners()
    {
        base.RemoveListeners();
        this.cancelMatchingListener?.Dispose();
    }
}
