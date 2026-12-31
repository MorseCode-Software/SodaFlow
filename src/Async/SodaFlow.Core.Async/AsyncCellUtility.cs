using System;
using System.Threading;
using System.Threading.Tasks;

namespace SodaFlow.Async;

internal static class AsyncCellUtility
{
    /// <summary>
    ///     Runs <paramref name="operation" /> for the value of
    ///     <paramref name="cell" /> and for each different value after it, and gives
    ///     the state of the newest run as a cell. Each wrapper gives the functions
    ///     that make a state in the type of its language.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The state becomes Loading in the transaction that changes the input.
    ///         Thus, no reader finds an input together with the answer to a different
    ///         input. The strategy is SwitchLatest, thus a run that a newer one
    ///         replaced publishes nothing.
    ///     </para>
    ///     <para>
    ///         Loading comes from the admissions of the pipeline and not from the
    ///         input. After a disposal, the pipeline admits nothing, thus a change of
    ///         the input then changes no state.
    ///     </para>
    /// </remarks>
    /// <returns>The cell of the state, and the pipeline to dispose.</returns>
    internal static (Cell<TState> StateCell, AsyncMapStatus<T> Status) MapAsyncToAStateImpl<T, TResult, TState>(
        this Cell<T> cell,
        Action<Exception> handleException,
        MapAsyncDeliveryExceptionFactory createDeliveryException,
        MapAsyncEndNotRecordedExceptionFactory createEndNotRecordedException,
        Func<T, CancellationToken, Task<TResult>> operation,
        Func<T, T, bool> areEqual,
        Func<MaybeInternal<TResult>, TState> loading,
        Func<TResult, TState> loaded,
        Func<Exception, TState> failed) =>
        TransactionInternal.Apply((_, _) =>
        {
            Cell<T> inputCell = cell.CalmImpl(areEqual);

            AsyncPipelineExecutionManager<T, TResult, UnitInternal> manager =
                new(
                    strategy: AsyncConcurrencyStrategyFactory.SwitchLatest<UnitInternal>(),
                    inputConverter: static _ => UnitInternal.Value,
                    handleException: handleException,
                    createDeliveryException: createDeliveryException,
                    createEndNotRecordedException: createEndNotRecordedException,
                    operation: AsyncPipelineUtility.OperationOf(operation),
                    cancelAllStream: null,
                    cancelWhereStream: null,
                    cancelOnDispose: true);

            AsyncPipeline<T, TResult> pipeline = manager.Attach(inputCell.ValuesImpl);

            // The report of an end that the pipeline could not deliver has a transaction of its own,
            // and the input can change before it. Such a report is not of the current input.
            Stream<Change<TResult>> failuresStream =
                pipeline.ErrorsStream
                    .SnapshotImpl(
                        behavior: inputCell,
                        f: (failure, input) =>
                            (Failure: failure, IsCurrent: areEqual(arg1: failure.Input, arg2: input)))
                    .FilterImpl(static pair => pair.IsCurrent)
                    .MapImpl(static pair => Change<TResult>.Failed(pair.Failure.Exception));

            // A start and an end are never in one transaction. The input comes from the state only
            // through a defer, because the state changes in the transaction of the input.
            Stream<Change<TResult>> changesStream =
                manager.AdmissionsStream.MapImpl(static _ => Change<TResult>.Started)
                    .OrElseImpl(pipeline.ResultsStream.MapImpl(Change<TResult>.Loaded))
                    .OrElseImpl(failuresStream);

            Cell<TState> stateCell =
                changesStream
                    .AccumImpl(
                        initialState: (Last: MaybeInternal<TResult>.None, State: loading(MaybeInternal<TResult>.None)),
                        f: (change, before) =>
                        {
                            MaybeInternal<TResult> last = change.Result.HasValue() ? change.Result : before.Last;

                            return (Last: last,
                                State: change.HasStarted
                                    ? loading(last)
                                    : change.Error.TryGetValue(out Exception error)
                                        ? failed(error)
                                        : change.Result.TryGetValue(out TResult result)
                                            ? loaded(result)
                                            : before.State);
                        })
                    .MapImpl(static pair => pair.State);

            return (StateCell: stateCell, Status: (AsyncMapStatus<T>)pipeline);
        });

    // One change of the state: a start, a result, or a failure.
    private readonly struct Change<TResult>(
        in bool hasStarted,
        in MaybeInternal<TResult> result,
        in MaybeInternal<Exception> error)
    {
        internal static readonly Change<TResult> Started =
            new(hasStarted: true, result: MaybeInternal<TResult>.None, error: MaybeInternal<Exception>.None);

        internal bool HasStarted { get; } = hasStarted;

        internal MaybeInternal<TResult> Result { get; } = result;

        internal MaybeInternal<Exception> Error { get; } = error;

        internal static Change<TResult> Loaded(TResult result) =>
            new(hasStarted: false, result: MaybeInternal.Some(result), error: MaybeInternal<Exception>.None);

        internal static Change<TResult> Failed(Exception error) =>
            new(hasStarted: false, result: MaybeInternal<TResult>.None, error: MaybeInternal.Some(error));
    }
}
