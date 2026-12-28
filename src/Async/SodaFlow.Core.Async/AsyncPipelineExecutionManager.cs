using System;
using System.Threading;
using System.Threading.Tasks;

namespace SodaFlow.Async;

/// <summary>
///     The form of the pipeline that gives streams. It makes the two sinks, and
///     an error carries the input of its item. A disposal that does not cancel
///     keeps the listeners of the cancellation streams until the last item ends.
///     See <see cref="AsyncMapExecutionManager{TInput,TResult,TStrategyInput}" />.
/// </summary>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class AsyncPipelineExecutionManager<TInput, TResult, TStrategyInput>
    : AsyncMapExecutionManager<TInput, TResult, TStrategyInput>, IAsyncPipelineEngine<TInput, TResult>
{
    private readonly Stream<Func<AsyncItem<TInput>, bool>>? cancelWhereStream;
    private readonly PipelineStreamSink<AsyncFailure<TInput>> errorsStreamSink;
    private readonly PipelineStreamSink<TResult> resultsStreamSink;

    private Stream<UnitInternal>? admissionsStream;
    private IListener? cancelWhereListener;

    // Finds the end of the last item after a disposal that does not cancel. See
    // EndTheListenersOfADisposalThatDoesNotCancel.
    private IListener? lastEndListener;

    internal AsyncPipelineExecutionManager(
        AsyncConcurrencyStrategyBase<TStrategyInput> strategy,
        Func<TInput, TStrategyInput> inputConverter,
        Action<Exception> handleException,
        MapAsyncDeliveryExceptionFactory createDeliveryException,
        MapAsyncEndNotRecordedExceptionFactory createEndNotRecordedException,
        MapAsyncOperation<TInput, TResult> operation,
        Stream<UnitInternal>? cancelAllStream,
        Stream<Func<AsyncItem<TInput>, bool>>? cancelWhereStream,
        bool cancelOnDispose)
        : this(
            strategy: strategy,
            inputConverter: inputConverter,
            resultsStreamSink: new PipelineStreamSink<TResult>(),
            handleException: handleException,
            createDeliveryException: createDeliveryException,
            createEndNotRecordedException: createEndNotRecordedException,
            operation: operation,
            cancelAllStream: cancelAllStream,
            cancelWhereStream: cancelWhereStream,
            cancelOnDispose: cancelOnDispose)
    {
    }

    // The base sends the results, thus it gets the sink that this type also holds.
    private AsyncPipelineExecutionManager(
        AsyncConcurrencyStrategyBase<TStrategyInput> strategy,
        Func<TInput, TStrategyInput> inputConverter,
        PipelineStreamSink<TResult> resultsStreamSink,
        Action<Exception> handleException,
        MapAsyncDeliveryExceptionFactory createDeliveryException,
        MapAsyncEndNotRecordedExceptionFactory createEndNotRecordedException,
        MapAsyncOperation<TInput, TResult> operation,
        Stream<UnitInternal>? cancelAllStream,
        Stream<Func<AsyncItem<TInput>, bool>>? cancelWhereStream,
        bool cancelOnDispose)
        : base(
            strategy: strategy,
            inputConverter: inputConverter,
            resultsStreamSink: resultsStreamSink,
            handleException: handleException,
            createDeliveryException: createDeliveryException,
            createEndNotRecordedException: createEndNotRecordedException,
            operation: operation,
            cancelAllStream: cancelAllStream,
            cancelOnDispose: cancelOnDispose)
    {
        this.resultsStreamSink = resultsStreamSink;
        this.errorsStreamSink = new PipelineStreamSink<AsyncFailure<TInput>>();
        this.cancelWhereStream = cancelWhereStream;

        resultsStreamSink.Pipeline = this;
        this.errorsStreamSink.Pipeline = this;
    }

    // Fires in the transaction of each value that the pipeline admits.
    internal Stream<UnitInternal> AdmissionsStream =>
        this.admissionsStream ?? throw new InvalidOperationException("The pipeline is not attached.");

    private bool HasCancellationStream => this.HasCancelAllStream || this.cancelWhereStream != null;

    internal AsyncPipeline<TInput, TResult> Attach(Stream<TInput> sourceStream) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
            {
                Cell<TrackedQueue> trackedCell =
                    state.Self.AttachInTransaction(transaction: transaction, sourceStream: state.Source);

                return new AsyncPipeline<TInput, TResult>(
                    isRunningCell: IsRunningCellOf(trackedCell),
                    itemsCell: ItemsCellOf(trackedCell),
                    resultsStream: state.Self.resultsStreamSink,
                    errorsStream: state.Self.errorsStreamSink,
                    engine: state.Self);
            },
            state: (Self: this, Source: sourceStream));

    void IAsyncPipelineEngine<TInput, TResult>.Dispose() => this.Dispose();

    Task<TResult> IAsyncPipelineEngine<TInput, TResult>.Execute(TInput value, CancellationToken token) =>
        this.Execute(value: value, token: token);

    Task<TResult> IAsyncPipelineEngine<TInput, TResult>.ExecuteFromCell(Cell<TInput> value, CancellationToken token) =>
        this.ExecuteFromCell(value: value, token: token);

    void IAsyncPipelineEngine<TInput, TResult>.ExecuteIfSome(
        Func<MaybeInternal<TInput>> read,
        ExecuteCompletion<TResult> completion,
        Action onNone) =>
        this.ExecuteIfSome(read: read, completion: completion, onNone: onNone);

    private protected override void SendError(TInput input, Exception error) =>
        this.errorsStreamSink.SendImpl(new AsyncFailure<TInput>(input: input, exception: error));

    // With no input, there is no item to name, thus the report goes to handleException.
    private protected override void SendReport(MaybeInternal<TInput> input, MapAsyncDeliveryExceptionBase report)
    {
        if (!input.TryGetValue(out TInput value))
        {
            this.Report(report);

            return;
        }

        TransactionInternal.ApplyInNewTransaction(
            code: static (_, state) =>
            {
                state.Errors.SendImpl(state.Failure);

                return UnitInternal.Value;
            },
            state: (Errors: this.errorsStreamSink,
                Failure: new AsyncFailure<TInput>(input: value, exception: report)));
    }

    private protected override void KeepTheAdmissions(Stream<TrackedQueue> admissionsStream) =>
        this.admissionsStream = admissionsStream.MapImpl(static _ => UnitInternal.Value);

    private protected override void ListenToTheCancellations()
    {
        if (this.cancelWhereStream != null)
        {
            // The function is code of the caller. It runs in the transaction of the send, thus a throw
            // from it fails that transaction and cancels nothing.
            this.cancelWhereListener =
                this.cancelWhereStream
                    .SnapshotImpl(
                        behavior: this.TrackedCell,
                        f: static (isToCancel, queue) => (IsToCancel: isToCancel, Queue: queue))
                    .ListenImpl(pair =>
                        this.CancelAfterCommit(pair.Queue.FindAll(e => pair.IsToCancel(e.ToItem()))));
        }

        // Only a pipeline that can need this makes it, because it runs at each update of the queue.
        // The removal waits for the commit. Where the transaction fails, the item is still in the
        // queue, and a cancellation can still stop it.
        if (!this.CancelsOnDispose && this.HasCancellationStream)
        {
            this.lastEndListener =
                this.TrackedCell.UpdatesImpl.ListenImpl(queue =>
                {
                    if (queue.Count == 0 && this.IsDisposed)
                    {
                        TransactionInternal.CurrentTransaction()
                            .AfterLast(commit: this.RemoveListeners, discard: static () => { });
                    }
                });
        }
    }

    // The items that the pipeline tracks go on to their ends, thus a cancellation stream must still
    // stop them. The listeners go at the end of the last item. Where the pipeline tracks no item, no
    // end comes. This reads the queue after the transaction, because an admission in this
    // transaction can come before the disposal.
    private protected override void EndTheListenersOfADisposalThatDoesNotCancel()
    {
        if (this.HasCancellationStream)
        {
            TransactionInternal.AfterReleaseImpl(this.RemoveTheListenersOfAnEmptyPipeline);
        }
    }

    // At the depth limit of the core, the sample cannot open a transaction on this thread. See
    // AsyncMapPool.
    private void RemoveTheListenersOfAnEmptyPipeline()
    {
        if (AsyncMapPool.RunsOnThePoolAtTheLimit(
                state: this,
                work: static self => self.RemoveTheListenersOfAnEmptyPipeline(),
                onFailure: static (self, failure) => self.Report(failure)))
        {
            return;
        }

        if (this.TrackedCell.SampleImpl().Count == 0)
        {
            this.RemoveListeners();
        }
    }

    private protected override void RemoveListeners()
    {
        base.RemoveListeners();
        this.cancelWhereListener?.Dispose();
        this.lastEndListener?.Dispose();
    }

    // A sink that holds its pipeline. A listener holds the stream that it listens to, and a cell holds
    // the streams that it comes from. Thus, code that holds only a part of the graph below the results
    // or the errors keeps the pipeline, as the cells of the status do.
    private sealed class PipelineStreamSink<T> : StreamSink<T>
    {
        // ReSharper disable once UnusedAutoPropertyAccessor.Global - This only keeps the pipeline.
        internal object? Pipeline { get; set; }
    }
}
