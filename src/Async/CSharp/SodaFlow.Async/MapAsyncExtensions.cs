using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow.Async;

/// <summary>
///     Extension methods that connect an impure asynchronous operation to the FRP
///     graph. They listen on a Stream&lt;TInput&gt;, run an async operation for
///     each send, put the result into a StreamSink&lt;TResult&gt;, and give the
///     Queued items and the Running items. They can also connect to streams that
///     cancel Queued work and Running work. The
///     <see cref="AsyncMapStatus{TInput,TResult}" /> that they return is
///     IDisposable, and a disposal of it stops the full pipeline. The ListenAsync
///     methods are MapAsync with no results, for a handler that only does work.
///     <para>
///         The overloads are different only in the path from the <c>TInput</c> of
///         the call to the input type of the <c>strategy</c> argument. Select the
///         overload for your strategy. A strategy that only schedules, such as
///         Parallel, Queue, or SwitchLatest, does not read the input, thus it
///         needs no converter. A strategy that reads the input, such as
///         QueuePerGroup, needs a <c>TInput</c> that is its input type or a
///         subtype of it. Where that is not true, it needs a converter that
///         changes <c>TInput</c> into its input type.
///         Each other overload is the last overload with a fixed converter. The
///         last overload takes the converter explicitly and needs no relation
///         between the types.
///     </para>
/// </summary>
[PublicAPI]
public static partial class AsyncStreamExtensions
{
    /// <summary>
    ///     For a strategy that uses only the schedule and does not read
    ///     <typeparamref name="TInput" />. Those strategies are Parallel, Queue, and
    ///     SwitchLatest.
    ///     This overload changes each input to <see cref="Unit" /> before the
    ///     strategy, thus it needs no converter. See the canonical
    ///     <see
    ///         cref="MapAsync{TInput,TResult,TStrategyInput}(Stream{TInput},StreamSink{TResult},StreamSink{Exception},Action{Exception},MapAsyncOperation{TInput,TResult},AsyncConcurrencyStrategyBase{TStrategyInput},Func{TInput,TStrategyInput},Stream{Unit},Stream{IReadOnlyCollection{TInput}},bool,IEqualityComparer{TInput})" />
    ///     overload for the full parameter contract.
    /// </summary>
    /// <typeparam name="TInput">The type in the source stream.</typeparam>
    /// <typeparam name="TResult">
    ///     The type that <paramref name="operation" /> gives
    ///     when it succeeds.
    /// </typeparam>
    /// <param name="sourceStream">The stream of inputs.</param>
    /// <param name="resultsStreamSink">
    ///     The destination of the value of each run that succeeded, in the sequence of
    ///     their ends.
    /// </param>
    /// <param name="errorsStreamSink">
    ///     The destination of the exception of each run with an error. When a
    ///     listener stops the send of an outcome, the pipeline sends a
    ///     <see cref="MapAsyncDeliveryException" /> here.
    /// </param>
    /// <param name="handleException">
    ///     Gets each exception that has no caller and that
    ///     <paramref name="errorsStreamSink" /> cannot receive. For one end of an
    ///     item, it gets three exceptions at the most. A throw from it ends the
    ///     process.
    /// </param>
    /// <param name="operation">
    ///     The asynchronous work for each input. It can start on a thread other than
    ///     the thread of the send. Thus, it must not depend on a synchronization
    ///     context that it captured.
    /// </param>
    /// <param name="strategy">The control of operations that overlap.</param>
    /// <param name="cancelAllStream">
    ///     This is optional. Each send cancels each tracked
    ///     operation.
    /// </param>
    /// <param name="cancelMatchingStream">
    ///     This is optional. Each send cancels the tracked operations with a given
    ///     input value.
    /// </param>
    /// <param name="cancelOnDispose">
    ///     True when a disposal also cancels the tracked
    ///     items. The default is true.
    /// </param>
    /// <param name="cancelMatchingComparer">
    ///     This is optional. It compares a value of
    ///     <paramref name="cancelMatchingStream" /> with the input of each tracked
    ///     operation. The default is <see cref="EqualityComparer{T}.Default" />.
    /// </param>
    /// <returns>
    ///     An <see cref="AsyncMapStatus{TInput,TResult}" /> that gives the Queued
    ///     items, the Running items, and Execute. A disposal of it stops the pipeline.
    ///     Keep it. When no code holds it, the next garbage collection stops the
    ///     pipeline.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="sourceStream" />, <paramref name="resultsStreamSink" />,
    ///     <paramref name="errorsStreamSink" />,
    ///     <paramref name="handleException" />, <paramref name="operation" />, or
    ///     <paramref name="strategy" /> is null.
    /// </exception>
    public static AsyncMapStatus<TInput, TResult> MapAsync<TInput, TResult>(
        this Stream<TInput> sourceStream,
        StreamSink<TResult> resultsStreamSink,
        StreamSink<Exception> errorsStreamSink,
        Action<Exception> handleException,
        MapAsyncOperation<TInput, TResult> operation,
        AsyncConcurrencyStrategyBase<Unit> strategy,
        Stream<Unit>? cancelAllStream = null,
        Stream<IReadOnlyCollection<TInput>>? cancelMatchingStream = null,
        bool cancelOnDispose = true,
        IEqualityComparer<TInput>? cancelMatchingComparer = null)
    {
        ThrowHelper.ThrowIfNull(argument: sourceStream, paramName: nameof(sourceStream));
        ThrowHelper.ThrowIfNull(argument: resultsStreamSink, paramName: nameof(resultsStreamSink));
        ThrowHelper.ThrowIfNull(argument: errorsStreamSink, paramName: nameof(errorsStreamSink));
        ThrowHelper.ThrowIfNull(argument: handleException, paramName: nameof(handleException));
        ThrowHelper.ThrowIfNull(argument: operation, paramName: nameof(operation));
        ThrowHelper.ThrowIfNull(argument: strategy, paramName: nameof(strategy));

        return sourceStream.MapAsyncImpl(
            resultsStreamSink: resultsStreamSink,
            errorsStreamSink: errorsStreamSink,
            handleException: handleException,
            createDeliveryException: MapAsyncDeliveryException.Create,
            createEndNotRecordedException: MapAsyncEndNotRecordedException.Create,
            operation: operation,
            strategy: strategy,
            inputConverter: static _ => Unit.Value,
            cancelAllStream: ToUnitInternalStream(cancelAllStream),
            cancelMatchingStream: cancelMatchingStream,
            cancelOnDispose: cancelOnDispose,
            cancelMatchingComparer: cancelMatchingComparer);
    }

    /// <summary>
    ///     For a strategy that reads the input. Here <typeparamref name="TInput" /> is
    ///     the <typeparamref name="TStrategyInput" /> of the strategy or a subtype of
    ///     it, thus this overload needs no converter. See the canonical
    ///     <see
    ///         cref="MapAsync{TInput,TResult,TStrategyInput}(Stream{TInput},StreamSink{TResult},StreamSink{Exception},Action{Exception},MapAsyncOperation{TInput,TResult},AsyncConcurrencyStrategyBase{TStrategyInput},Func{TInput,TStrategyInput},Stream{Unit},Stream{IReadOnlyCollection{TInput}},bool,IEqualityComparer{TInput})" />
    ///     overload for the full parameter contract.
    /// </summary>
    /// <typeparam name="TInput">The type in the source stream.</typeparam>
    /// <typeparam name="TResult">
    ///     The type that <paramref name="operation" /> gives
    ///     when it succeeds.
    /// </typeparam>
    /// <typeparam name="TStrategyInput">
    ///     The input type of <paramref name="strategy" />. The compiler infers it from
    ///     the type of <paramref name="strategy" />, and no caller gives it
    ///     explicitly. It is usually <typeparamref name="TInput" />. The
    ///     <c>where TInput : TStrategyInput</c> constraint also lets more than one
    ///     MapAsync call share a strategy that uses a base class or an interface, with
    ///     its own <typeparamref name="TInput" /> in each call. The strategy then uses
    ///     only <typeparamref name="TStrategyInput" />.
    /// </typeparam>
    /// <param name="sourceStream">The stream of inputs.</param>
    /// <param name="resultsStreamSink">
    ///     The destination of the value of each run that succeeded, in the sequence of
    ///     their ends.
    /// </param>
    /// <param name="errorsStreamSink">
    ///     The destination of the exception of each run with an error. When a
    ///     listener stops the send of an outcome, the pipeline sends a
    ///     <see cref="MapAsyncDeliveryException" /> here.
    /// </param>
    /// <param name="handleException">
    ///     Gets each exception that has no caller and that
    ///     <paramref name="errorsStreamSink" /> cannot receive. For one end of an
    ///     item, it gets three exceptions at the most. A throw from it ends the
    ///     process.
    /// </param>
    /// <param name="operation">
    ///     The asynchronous work for each input. It can start on a thread other than
    ///     the thread of the send. Thus, it must not depend on a synchronization
    ///     context that it captured.
    /// </param>
    /// <param name="strategy">The control of operations that overlap.</param>
    /// <param name="cancelAllStream">
    ///     This is optional. Each send cancels each tracked
    ///     operation.
    /// </param>
    /// <param name="cancelMatchingStream">
    ///     This is optional. Each send cancels the tracked operations with a given
    ///     input value.
    /// </param>
    /// <param name="cancelOnDispose">
    ///     True when a disposal also cancels the tracked
    ///     items. The default is true.
    /// </param>
    /// <param name="cancelMatchingComparer">
    ///     This is optional. It compares a value of
    ///     <paramref name="cancelMatchingStream" /> with the input of each tracked
    ///     operation. The default is <see cref="EqualityComparer{T}.Default" />.
    /// </param>
    /// <returns>
    ///     An <see cref="AsyncMapStatus{TInput,TResult}" /> that gives the Queued
    ///     items, the Running items, and Execute. A disposal of it stops the pipeline.
    ///     Keep it. When no code holds it, the next garbage collection stops the
    ///     pipeline.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="sourceStream" />, <paramref name="resultsStreamSink" />,
    ///     <paramref name="errorsStreamSink" />,
    ///     <paramref name="handleException" />, <paramref name="operation" />, or
    ///     <paramref name="strategy" /> is null.
    /// </exception>
    public static AsyncMapStatus<TInput, TResult> MapAsync<TInput, TResult, TStrategyInput>(
        this Stream<TInput> sourceStream,
        StreamSink<TResult> resultsStreamSink,
        StreamSink<Exception> errorsStreamSink,
        Action<Exception> handleException,
        MapAsyncOperation<TInput, TResult> operation,
        AsyncConcurrencyStrategyBase<TStrategyInput> strategy,
        Stream<Unit>? cancelAllStream = null,
        Stream<IReadOnlyCollection<TInput>>? cancelMatchingStream = null,
        bool cancelOnDispose = true,
        IEqualityComparer<TInput>? cancelMatchingComparer = null)
        where TInput : TStrategyInput
    {
        ThrowHelper.ThrowIfNull(argument: sourceStream, paramName: nameof(sourceStream));
        ThrowHelper.ThrowIfNull(argument: resultsStreamSink, paramName: nameof(resultsStreamSink));
        ThrowHelper.ThrowIfNull(argument: errorsStreamSink, paramName: nameof(errorsStreamSink));
        ThrowHelper.ThrowIfNull(argument: handleException, paramName: nameof(handleException));
        ThrowHelper.ThrowIfNull(argument: operation, paramName: nameof(operation));
        ThrowHelper.ThrowIfNull(argument: strategy, paramName: nameof(strategy));

        return sourceStream.MapAsyncImpl(
            resultsStreamSink: resultsStreamSink,
            errorsStreamSink: errorsStreamSink,
            handleException: handleException,
            createDeliveryException: MapAsyncDeliveryException.Create,
            createEndNotRecordedException: MapAsyncEndNotRecordedException.Create,
            operation: operation,
            strategy: strategy,
            inputConverter: static v => v,
            cancelAllStream: ToUnitInternalStream(cancelAllStream),
            cancelMatchingStream: cancelMatchingStream,
            cancelOnDispose: cancelOnDispose,
            cancelMatchingComparer: cancelMatchingComparer);
    }

    /// <summary>
    ///     The fully general shape. Each other MapAsync overload is this overload with
    ///     a fixed converter. It is the only overload with no necessary relation
    ///     between <typeparamref name="TInput" /> and
    ///     <typeparamref name="TStrategyInput" />, because the caller gives
    ///     <paramref name="inputConverter" /> explicitly. Use a narrower overload
    ///     where one applies, because those overloads let most calls omit that
    ///     converter. Use this overload when the input type of
    ///     <paramref name="strategy" /> has no inheritance relation to the
    ///     <typeparamref name="TInput" /> of the call.
    /// </summary>
    /// <typeparam name="TInput">
    ///     The type in the source stream. It is the input for each call of
    ///     <paramref name="operation" />, the type in
    ///     <see cref="AsyncMapStatus{TInput}.ItemsCell" />, and the type that
    ///     <paramref name="cancelMatchingStream" /> compares.
    /// </typeparam>
    /// <typeparam name="TResult">
    ///     The type that <paramref name="operation" /> gives when it succeeds. The
    ///     pipeline sends it to <paramref name="resultsStreamSink" />.
    /// </typeparam>
    /// <typeparam name="TStrategyInput">
    ///     The input type of <paramref name="strategy" />. The compiler infers it from
    ///     the type of <paramref name="strategy" />, and no caller gives it
    ///     explicitly. It needs no inheritance relation to
    ///     <typeparamref name="TInput" />, because <paramref name="inputConverter" />
    ///     makes it explicitly.
    /// </typeparam>
    /// <param name="sourceStream">
    ///     The stream of inputs. The pipeline gives each send to
    ///     <paramref name="strategy" />, and the strategy starts it immediately or
    ///     makes it wait. After a disposal of the status, the pipeline ignores each
    ///     subsequent send.
    /// </param>
    /// <param name="resultsStreamSink">
    ///     This is necessary. The pipeline sends the return value of each operation
    ///     that succeeded here, in the sequence of their ends and not in the sequence
    ///     of the inputs.
    ///     The pipeline does not send a result from a run that a different run
    ///     replaced, or from a run that a cancellation stopped. See
    ///     <paramref name="strategy" />.
    /// </param>
    /// <param name="errorsStreamSink">
    ///     This is necessary. The pipeline sends each operation with an error here.
    ///     It also sends a <see cref="MapAsyncDeliveryException" /> here when a
    ///     listener stops the send of an outcome. There is no call of this method
    ///     with no destination for the errors.
    /// </param>
    /// <param name="handleException">
    ///     This is necessary. The pipeline gives it each exception that has no caller
    ///     and that <paramref name="errorsStreamSink" /> cannot receive. A listener
    ///     can stop a send, and the pipeline can then fail to end the item or to
    ///     report that failure. The pipeline tries such an end again after each
    ///     subsequent transaction, and gives this action three failures of one end
    ///     at the most. A defect in the pipeline also comes here. The pipeline
    ///     continues after each call. A throw from this action ends the process, as
    ///     a throw from the handler of a timer system does.
    /// </param>
    /// <param name="operation">
    ///     The asynchronous work for each input. The pipeline calls it inline, thus it
    ///     does not go to a thread pool before its own await. It receives a
    ///     CancellationToken that combines the cancellation of this item with each
    ///     token from the strategy. An operation that obeys that token lets
    ///     <paramref name="cancelAllStream" />,
    ///     <paramref name="cancelMatchingStream" />, and
    ///     <paramref name="cancelOnDispose" /> stop work that started. An operation
    ///     that ignores the token continues to its end, and the cancellation then
    ///     only stops the publication of its result. There is no overload with no
    ///     token. An item that starts at its admission starts on the thread that
    ///     sent its input. An item that waits starts on the thread that ended an
    ///     earlier item, usually a thread of the pool. Thus, the operation must not
    ///     depend on a synchronization context that it captured, and must move work
    ///     to a different thread itself.
    /// </param>
    /// <param name="strategy">
    ///     The control of requests that overlap. A strategy instance holds no state of
    ///     its own, and more than one MapAsync call can use the same instance safely,
    ///     at the same time.
    ///     Each call gets its own new state, thus two pipelines never share a
    ///     scheduling state.
    /// </param>
    /// <param name="inputConverter">
    ///     Changes each <typeparamref name="TInput" /> value to the
    ///     <typeparamref name="TStrategyInput" /> of <paramref name="strategy" />,
    ///     before the admission.
    /// </param>
    /// <param name="cancelAllStream">
    ///     This is optional. Each send cancels each tracked operation, Queued or
    ///     Running. The pipeline does not start a canceled Queued item at its turn. A
    ///     cancellation stops a Running operation only if that operation monitors its
    ///     CancellationToken.
    /// </param>
    /// <param name="cancelMatchingStream">
    ///     This is optional. Each send cancels the tracked operations, Queued or
    ///     Running, whose input value is in the collection of that send, as
    ///     <paramref name="cancelMatchingComparer" /> compares them. The limits of
    ///     <paramref name="cancelAllStream" /> also apply here.
    /// </param>
    /// <param name="cancelOnDispose">
    ///     True when a disposal of the <see cref="AsyncMapStatus" /> also cancels each
    ///     item that the pipeline tracks at that time, Queued or Running. The default
    ///     is true. At each value, a disposal always stops the admission of more
    ///     values. A disposal does not stop the output. Each operation that runs
    ///     continues to its end and publishes to
    ///     <paramref name="resultsStreamSink" /> or to
    ///     <paramref name="errorsStreamSink" /> after the call returns. With true
    ///     that output is usually not important, because the pipeline never
    ///     publishes a canceled outcome and an operation that obeys its token makes
    ///     none. An operation that ignores its token makes one, and with false that
    ///     output is the purpose.
    /// </param>
    /// <param name="cancelMatchingComparer">
    ///     This is optional. It compares a value of
    ///     <paramref name="cancelMatchingStream" /> with the input of each tracked
    ///     operation. The default is <see cref="EqualityComparer{T}.Default" />. Give
    ///     one where two inputs are the same request but are not equal. Examples are
    ///     a record that holds a time and a key, and a query string compared without
    ///     case. It runs in the transaction of the send.
    /// </param>
    /// <returns>
    ///     An <see cref="AsyncMapStatus{TInput,TResult}" />. IsRunningCell is a
    ///     Cell&lt;bool&gt; that is true while one call or more has the Running
    ///     status, and a Queued item does not make it true. It updates with no glitch,
    ///     in the transaction of the event that changes it. ItemsCell gives each
    ///     tracked value with its status. Execute puts one value in, for an operation
    ///     that drives a second pipeline. A disposal of the status stops the pipeline.
    ///     Keep the status. When no code holds it, the next garbage collection stops
    ///     the pipeline.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="sourceStream" />, <paramref name="resultsStreamSink" />,
    ///     <paramref name="errorsStreamSink" />,
    ///     <paramref name="handleException" />, <paramref name="operation" />,
    ///     <paramref name="strategy" />, or <paramref name="inputConverter" /> is
    ///     null.
    /// </exception>
    public static AsyncMapStatus<TInput, TResult> MapAsync<TInput, TResult, TStrategyInput>(
        this Stream<TInput> sourceStream,
        StreamSink<TResult> resultsStreamSink,
        StreamSink<Exception> errorsStreamSink,
        Action<Exception> handleException,
        MapAsyncOperation<TInput, TResult> operation,
        AsyncConcurrencyStrategyBase<TStrategyInput> strategy,
        Func<TInput, TStrategyInput> inputConverter,
        Stream<Unit>? cancelAllStream = null,
        Stream<IReadOnlyCollection<TInput>>? cancelMatchingStream = null,
        bool cancelOnDispose = true,
        IEqualityComparer<TInput>? cancelMatchingComparer = null)
    {
        ThrowHelper.ThrowIfNull(argument: sourceStream, paramName: nameof(sourceStream));
        ThrowHelper.ThrowIfNull(argument: resultsStreamSink, paramName: nameof(resultsStreamSink));
        ThrowHelper.ThrowIfNull(argument: errorsStreamSink, paramName: nameof(errorsStreamSink));
        ThrowHelper.ThrowIfNull(argument: handleException, paramName: nameof(handleException));
        ThrowHelper.ThrowIfNull(argument: operation, paramName: nameof(operation));
        ThrowHelper.ThrowIfNull(argument: strategy, paramName: nameof(strategy));
        ThrowHelper.ThrowIfNull(argument: inputConverter, paramName: nameof(inputConverter));

        return sourceStream.MapAsyncImpl(
            resultsStreamSink: resultsStreamSink,
            errorsStreamSink: errorsStreamSink,
            handleException: handleException,
            createDeliveryException: MapAsyncDeliveryException.Create,
            createEndNotRecordedException: MapAsyncEndNotRecordedException.Create,
            operation: operation,
            strategy: strategy,
            inputConverter: inputConverter,
            cancelAllStream: ToUnitInternalStream(cancelAllStream),
            cancelMatchingStream: cancelMatchingStream,
            cancelOnDispose: cancelOnDispose,
            cancelMatchingComparer: cancelMatchingComparer);
    }

    // SodaFlow.Core.Async takes its cancelAllStream as a Stream<UnitInternal>, because Core has no
    // public type of its own for a value that a caller does not use. This code maps and does not
    // cast, and that keeps UnitInternal out of each signature above. UnitInternal is internal to
    // SodaFlow.Core, and code that consumes this library cannot name it. Thus,
    // SodaFlow.Functional.Unit is the only unit type that a C# caller sees. The F# wrapper does
    // the same for its own unit. See toUnitInternalStream there.
    private static Stream<UnitInternal>? ToUnitInternalStream(Stream<Unit>? cancelAllStream) =>
        cancelAllStream?.MapImpl(static _ => UnitInternal.Value);
}
