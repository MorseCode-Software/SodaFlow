using System;
using System.Threading;
using System.Threading.Tasks;
using JetBrains.Annotations;

namespace SodaFlow.Async;

/// <summary>
///     A MapAsync pipeline that gives its results and its failures as streams. It
///     is also the only handle to stop the pipeline. See
///     <see cref="AsyncMapStatus.Dispose" />.
/// </summary>
/// <remarks>
///     <para>
///         Keep the pipeline, or a part of the graph that comes from one of its
///         streams or its cells, such as a listener or a cell. When no code holds one
///         of them, the next garbage collection stops the pipeline.
///     </para>
///     <para>
///         A result, the removal of its item from
///         <see cref="AsyncMapStatus{TInput}.ItemsCell" />, and the start of the next
///         item are in one transaction. Thus, a graph that reads them together sees
///         one instant.
///     </para>
/// </remarks>
/// <typeparam name="TInput">The type of the input values.</typeparam>
/// <typeparam name="TResult">The type of the results.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public class AsyncPipeline<TInput, TResult> : AsyncMapStatus<TInput>
{
    private readonly IAsyncPipelineEngine<TInput, TResult> engine;

    internal AsyncPipeline(
        Cell<bool> isRunningCell,
        Cell<AsyncItemsSnapshot<TInput>> itemsCell,
        Stream<TResult> resultsStream,
        Stream<AsyncFailure<TInput>> errorsStream,
        IAsyncPipelineEngine<TInput, TResult> engine)
        : base(isRunningCell: isRunningCell, itemsCell: itemsCell, dispose: engine.Dispose)
    {
        this.ResultsStream = resultsStream;
        this.ErrorsStream = errorsStream;
        this.engine = engine;
    }

    // For the one subclass, which has the parts of a pipeline and one stream more. External code cannot
    // make a subclass.
    private protected AsyncPipeline(AsyncPipeline<TInput, TResult> pipeline)
        : this(
            isRunningCell: pipeline.EachIsRunningCell,
            itemsCell: pipeline.ItemsCell,
            resultsStream: pipeline.ResultsStream,
            errorsStream: pipeline.ErrorsStream,
            engine: pipeline.engine)
    {
    }

    /// <summary>
    ///     The result of each operation that succeeded, in the sequence of the ends
    ///     and not in the sequence of the inputs. The pipeline gives no result from a
    ///     run that a different run replaced, or from a run that a cancellation
    ///     stopped.
    /// </summary>
    public Stream<TResult> ResultsStream { get; }

    /// <summary>
    ///     Each operation that failed, with its input. A cancellation is not a
    ///     failure.
    /// </summary>
    /// <remarks>
    ///     A listener or a strategy that throws can stop the send of an outcome. This
    ///     stream then gives a <see cref="MapAsyncDeliveryExceptionBase" /> with the
    ///     input of that item. Where a strategy throws for more than one item that a
    ///     cancellation ended, the failure has the input of the first one.
    /// </remarks>
    public Stream<AsyncFailure<TInput>> ErrorsStream { get; }

    /// <summary>
    ///     Puts one value into this pipeline and answers with the Task of that value
    ///     alone. The operation of a different pipeline calls it, and waits for the
    ///     result of that one value. Other code sends the value on the source stream.
    ///     <para>
    ///         The Task obeys the rules of
    ///         <see cref="AsyncMapStatus{TInput,TResult}.Execute(TInput)" />, with
    ///         <see cref="ResultsStream" /> and <see cref="ErrorsStream" /> in the
    ///         positions of the results and the errors. Where the operation throws, the
    ///         Task carries the exception of the operation.
    ///     </para>
    /// </summary>
    /// <param name="value">The value to put into the pipeline.</param>
    /// <returns>The Task of this value alone.</returns>
    public Task<TResult> Execute(TInput value) =>
        this.engine.Execute(value: value, token: CancellationToken.None);

    /// <summary>
    ///     Puts the value of a cell into this pipeline and answers with the Task of
    ///     that value alone. This method reads the cell in the transaction that puts
    ///     the value in. The Task obeys the rules of <see cref="Execute(TInput)" />.
    /// </summary>
    /// <param name="valueCell">The cell to read.</param>
    /// <returns>The Task of the value that the cell gives.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="valueCell" /> is null.</exception>
    public Task<TResult> Execute(Cell<TInput> valueCell) =>
        this.Execute(valueCell: valueCell, token: CancellationToken.None);

    /// <summary>
    ///     This is <see cref="Execute(TInput)" /> with a token that cancels
    ///     this one value. An operation gives its own token here. Thus, a
    ///     cancellation of its item also cancels the work that it waits for.
    /// </summary>
    /// <remarks>
    ///     A cancellation of the token cancels the value as a cancellation stream of
    ///     the pipeline does. It cancels the Task also, and the Task then carries the
    ///     token. Where a cancellation of the token comes before the call, the
    ///     pipeline admits nothing. In an open transaction, the cancellation occurs
    ///     after that transaction. After the end of the value, the token has no effect.
    /// </remarks>
    /// <param name="value">The value to put into the pipeline.</param>
    /// <param name="token">
    ///     Cancels this one value. An item that waits does not start, and the operation
    ///     of an item that runs gets the cancellation through its own token. The
    ///     pipeline never publishes the outcome.
    /// </param>
    /// <returns>The Task of this value alone.</returns>
    public Task<TResult> Execute(TInput value, CancellationToken token) =>
        this.engine.Execute(value: value, token: token);

    /// <summary>
    ///     This is <see cref="Execute(Cell{TInput})" /> with a token that cancels
    ///     this one value. An operation gives its own token here. Thus, a
    ///     cancellation of its item also cancels the work that it waits for.
    /// </summary>
    /// <remarks>
    ///     A cancellation of the token cancels the value as a cancellation stream of
    ///     the pipeline does. It cancels the Task also, and the Task then carries the
    ///     token. Where a cancellation of the token comes before the call, the
    ///     pipeline admits nothing. In an open transaction, the cancellation occurs
    ///     after that transaction. After the end of the value, the token has no effect.
    /// </remarks>
    /// <param name="valueCell">The cell to read.</param>
    /// <param name="token">
    ///     Cancels this one value. An item that waits does not start, and the operation
    ///     of an item that runs gets the cancellation through its own token. The
    ///     pipeline never publishes the outcome.
    /// </param>
    /// <returns>The Task of the value that the cell gives.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="valueCell" /> is null.</exception>
    public Task<TResult> Execute(Cell<TInput> valueCell, CancellationToken token)
    {
        ThrowHelper.ThrowIfNull(argument: valueCell, paramName: nameof(valueCell));

        return this.engine.ExecuteFromCell(value: valueCell, token: token);
    }

    // The Execute path for an input that can be missing. Each wrapper adds the public overload with
    // the Maybe type of its language. See AsyncMapStatus<TInput, TResult>.ExecuteIfSome.
    internal void ExecuteIfSome(
        Func<MaybeInternal<TInput>> read,
        ExecuteCompletion<TResult> completion,
        Action onNone) =>
        this.engine.ExecuteIfSome(read: read, completion: completion, onNone: onNone);
}

/// <summary>
///     A MapAsync pipeline whose operation reports its progress. It adds
///     <see cref="ProgressStream" /> to
///     <see cref="AsyncPipeline{TInput,TResult}" />.
/// </summary>
/// <typeparam name="TInput">The type of the input values.</typeparam>
/// <typeparam name="TProgress">The type of the reported values.</typeparam>
/// <typeparam name="TResult">The type of the results.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public sealed class AsyncPipeline<TInput, TProgress, TResult> : AsyncPipeline<TInput, TResult>
{
    internal AsyncPipeline(
        AsyncPipeline<TInput, TResult> pipeline,
        Stream<AsyncProgress<TInput, TProgress>> progressStream)
        : base(pipeline) =>
        this.ProgressStream = progressStream;

    /// <summary>
    ///     Each value that an operation reports, with the input of its item. An item
    ///     that ended, or that a cancellation or a different run stopped, gives no
    ///     value here, also where its operation continues to report.
    /// </summary>
    public Stream<AsyncProgress<TInput, TProgress>> ProgressStream { get; }
}

// The part of an execution manager that an AsyncPipeline calls. The type of the manager has the input
// type of the strategy, which no caller of the pipeline sees. One reference to this interface is
// smaller than a delegate for each method.
internal interface IAsyncPipelineEngine<TInput, TResult>
{
    void Dispose();

    Task<TResult> Execute(TInput value, CancellationToken token);

    Task<TResult> ExecuteFromCell(Cell<TInput> value, CancellationToken token);

    void ExecuteIfSome(Func<MaybeInternal<TInput>> read, ExecuteCompletion<TResult> completion, Action onNone);
}
