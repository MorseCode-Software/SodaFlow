using System;
using System.Threading;
using System.Threading.Tasks;

namespace SodaFlow.Async;

/// <summary>
///     A pipeline that gives streams, with an operation that also reports its
///     progress. See
///     <see cref="AsyncPipelineExecutionManager{TInput,TResult,TStrategyInput}" />.
/// </summary>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class AsyncProgressPipelineExecutionManager<TInput, TProgress, TResult, TStrategyInput>
    : AsyncPipelineExecutionManager<TInput, TResult, TStrategyInput>
{
    private readonly Func<TInput, IProgress<TProgress>, CancellationToken, Task<TResult>> operation;
    private readonly PipelineStreamSink<AsyncProgress<TInput, TProgress>> progressStreamSink;

    internal AsyncProgressPipelineExecutionManager(
        AsyncConcurrencyStrategyBase<TStrategyInput> strategy,
        Func<TInput, TStrategyInput> inputConverter,
        Action<Exception> handleException,
        MapAsyncDeliveryExceptionFactory createDeliveryException,
        MapAsyncEndNotRecordedExceptionFactory createEndNotRecordedException,
        Func<TInput, IProgress<TProgress>, CancellationToken, Task<TResult>> operation,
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
            cancelOnDispose: cancelOnDispose)
    {
        this.operation = operation;
        this.progressStreamSink = new PipelineStreamSink<AsyncProgress<TInput, TProgress>> { Pipeline = this };
    }

    internal Stream<AsyncProgress<TInput, TProgress>> ProgressStream => this.progressStreamSink;

    private protected override Task<MapAsyncResult<TResult>> CallOperation(
        AsyncItemCancellationSource cancellation,
        TInput input,
        CancellationToken token) =>
        AsyncPipelineUtility.ResultOf(
            this.operation(
                arg1: input,
                arg2: new Reporter(manager: this, input: input, cancellation: cancellation),
                arg3: token));

    // The IProgress of one item. Code can keep it and call it after the end of the item.
    private sealed class Reporter(
        in AsyncProgressPipelineExecutionManager<TInput, TProgress, TResult, TStrategyInput> manager,
        in TInput input,
        in AsyncItemCancellationSource cancellation) : IProgress<TProgress>
    {
        private readonly AsyncItemCancellationSource cancellation = cancellation;
        private readonly TInput input = input;

        private readonly AsyncProgressPipelineExecutionManager<TInput, TProgress, TResult, TStrategyInput> manager =
            manager;

        // True after the transaction that ended the item or canceled it. A transaction that reads this holds
        // the lock, thus no end and no cancel can commit before its send.
        private bool IsOver => this.cancellation.IsCancelCommitted || this.cancellation.HasEnded;

        // In an open transaction, a send can throw, thus the report waits for the end of that transaction.
        // At the depth limit of the core, it goes to the thread pool. See AsyncMapPool.
        public void Report(TProgress value)
        {
            if (this.IsOver)
            {
                return;
            }

            if (TransactionInternal.HasCurrentTransaction())
            {
                TransactionInternal.AfterReleaseImpl(() => this.Report(value));

                return;
            }

            if (AsyncMapPool.RunsOnThePoolAtTheLimit(
                    state: (Self: this, Value: value),
                    work: static state => state.Self.Send(state.Value),
                    onFailure: static (state, failure) => state.Self.manager.Report(failure)))
            {
                return;
            }

            this.Send(value);
        }

        // A listener that throws is not a failure of the operation, thus the operation does not get the
        // exception.
        private void Send(TProgress value)
        {
            try
            {
                TransactionInternal.ApplyInNewTransaction(
                    code: static (_, state) =>
                    {
                        if (!state.Self.IsOver)
                        {
                            state.Self.manager.progressStreamSink.SendImpl(
                                new AsyncProgress<TInput, TProgress>(input: state.Self.input, value: state.Value));
                        }

                        return UnitInternal.Value;
                    },
                    state: (Self: this, Value: value));
            }
            catch (Exception failure)
            {
                this.manager.Report(failure);
            }
        }
    }
}
