using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow.Functional;

namespace SodaFlow.Async;

public static partial class AsyncStreamExtensions
{
    /// <summary>
    ///     Runs an asynchronous handler for each send, for a strategy that does not
    ///     read <typeparamref name="TInput" />: Parallel, Queue, or SwitchLatest.
    ///     See the canonical
    ///     <see
    ///         cref="ListenAsync{TInput,TStrategyInput}(Stream{TInput},Action{Exception},Func{TInput,CancellationToken,Task},AsyncConcurrencyStrategyBase{TStrategyInput},Func{TInput,TStrategyInput},Stream{Unit},Stream{IReadOnlyCollection{TInput}},bool,IEqualityComparer{TInput})" />
    ///     overload for the full parameter contract.
    /// </summary>
    /// <typeparam name="TInput">The type in the source stream.</typeparam>
    /// <param name="source">The stream of inputs.</param>
    /// <param name="handleException">
    ///     Gets each fault of <paramref name="handler" />, and each exception that
    ///     has no caller. A throw from it ends the process.
    /// </param>
    /// <param name="handler">
    ///     The asynchronous work for each input. It starts after the transaction of
    ///     the send releases the lock.
    /// </param>
    /// <param name="strategy">The control of calls that overlap.</param>
    /// <param name="cancelAll">
    ///     This is optional. Each send cancels each tracked call.
    /// </param>
    /// <param name="cancelMatching">
    ///     This is optional. Each send cancels the tracked calls with a given input
    ///     value.
    /// </param>
    /// <param name="cancelOnDispose">
    ///     True when a disposal also cancels the tracked items. The default is true.
    /// </param>
    /// <param name="cancelMatchingComparer">
    ///     This is optional. It compares a value of
    ///     <paramref name="cancelMatching" /> with the input of each tracked call.
    ///     The default is <see cref="EqualityComparer{T}.Default" />.
    /// </param>
    /// <returns>
    ///     The status of the pipeline. A disposal of it stops the pipeline. Keep it.
    ///     When no code holds it, the next garbage collection stops the pipeline.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="source" />, <paramref name="handleException" />,
    ///     <paramref name="handler" />, or <paramref name="strategy" /> is null.
    /// </exception>
    public static AsyncMapStatus<TInput, Unit> ListenAsync<TInput>(
        this Stream<TInput> source,
        Action<Exception> handleException,
        Func<TInput, CancellationToken, Task> handler,
        AsyncConcurrencyStrategyBase<Unit> strategy,
        Stream<Unit>? cancelAll = null,
        Stream<IReadOnlyCollection<TInput>>? cancelMatching = null,
        bool cancelOnDispose = true,
        IEqualityComparer<TInput>? cancelMatchingComparer = null) =>
        source.ListenAsyncImpl(
            handleException: handleException,
            createDeliveryException: MapAsyncDeliveryException.Create,
            createEndNotRecordedException: MapAsyncEndNotRecordedException.Create,
            handler: handler,
            unitValue: Unit.Value,
            strategy: strategy,
            inputConverter: static _ => Unit.Value,
            cancelAll: ToUnitInternalStream(cancelAll),
            cancelMatching: cancelMatching,
            cancelOnDispose: cancelOnDispose,
            cancelMatchingComparer: cancelMatchingComparer);

    /// <summary>
    ///     Runs an asynchronous handler for each send, for a strategy that reads the
    ///     input. Here <typeparamref name="TInput" /> is the
    ///     <typeparamref name="TStrategyInput" /> of the strategy or a subtype of it,
    ///     thus this overload needs no converter. See the canonical
    ///     <see
    ///         cref="ListenAsync{TInput,TStrategyInput}(Stream{TInput},Action{Exception},Func{TInput,CancellationToken,Task},AsyncConcurrencyStrategyBase{TStrategyInput},Func{TInput,TStrategyInput},Stream{Unit},Stream{IReadOnlyCollection{TInput}},bool,IEqualityComparer{TInput})" />
    ///     overload for the full parameter contract.
    /// </summary>
    /// <typeparam name="TInput">The type in the source stream.</typeparam>
    /// <typeparam name="TStrategyInput">
    ///     The input type of <paramref name="strategy" />. The compiler infers it from
    ///     the type of <paramref name="strategy" />.
    /// </typeparam>
    /// <param name="source">The stream of inputs.</param>
    /// <param name="handleException">
    ///     Gets each fault of <paramref name="handler" />, and each exception that
    ///     has no caller. A throw from it ends the process.
    /// </param>
    /// <param name="handler">
    ///     The asynchronous work for each input. It starts after the transaction of
    ///     the send releases the lock.
    /// </param>
    /// <param name="strategy">The control of calls that overlap.</param>
    /// <param name="cancelAll">
    ///     This is optional. Each send cancels each tracked call.
    /// </param>
    /// <param name="cancelMatching">
    ///     This is optional. Each send cancels the tracked calls with a given input
    ///     value.
    /// </param>
    /// <param name="cancelOnDispose">
    ///     True when a disposal also cancels the tracked items. The default is true.
    /// </param>
    /// <param name="cancelMatchingComparer">
    ///     This is optional. It compares a value of
    ///     <paramref name="cancelMatching" /> with the input of each tracked call.
    ///     The default is <see cref="EqualityComparer{T}.Default" />.
    /// </param>
    /// <returns>
    ///     The status of the pipeline. A disposal of it stops the pipeline. Keep it.
    ///     When no code holds it, the next garbage collection stops the pipeline.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="source" />, <paramref name="handleException" />,
    ///     <paramref name="handler" />, or <paramref name="strategy" /> is null.
    /// </exception>
    public static AsyncMapStatus<TInput, Unit> ListenAsync<TInput, TStrategyInput>(
        this Stream<TInput> source,
        Action<Exception> handleException,
        Func<TInput, CancellationToken, Task> handler,
        AsyncConcurrencyStrategyBase<TStrategyInput> strategy,
        Stream<Unit>? cancelAll = null,
        Stream<IReadOnlyCollection<TInput>>? cancelMatching = null,
        bool cancelOnDispose = true,
        IEqualityComparer<TInput>? cancelMatchingComparer = null)
        where TInput : TStrategyInput =>
        source.ListenAsyncImpl(
            handleException: handleException,
            createDeliveryException: MapAsyncDeliveryException.Create,
            createEndNotRecordedException: MapAsyncEndNotRecordedException.Create,
            handler: handler,
            unitValue: Unit.Value,
            strategy: strategy,
            inputConverter: static v => v,
            cancelAll: ToUnitInternalStream(cancelAll),
            cancelMatching: cancelMatching,
            cancelOnDispose: cancelOnDispose,
            cancelMatchingComparer: cancelMatchingComparer);

    /// <summary>
    ///     Runs <paramref name="handler" /> for each send of
    ///     <paramref name="source" />, and <paramref name="strategy" /> selects the
    ///     time of each call. Do not use a Listen handler that starts a Task for this
    ///     work. Such a handler starts its Task in the transaction, with the lock
    ///     held, and no code observes a fault of that Task.
    ///     <para>
    ///         This is MapAsync with no results. Each other ListenAsync overload is
    ///         this overload with a fixed converter. Use this overload when the input
    ///         type of <paramref name="strategy" /> has no inheritance relation to the
    ///         <typeparamref name="TInput" /> of the call.
    ///     </para>
    /// </summary>
    /// <typeparam name="TInput">
    ///     The type in the source stream. It is the input for each call of
    ///     <paramref name="handler" />, the type in
    ///     <see cref="AsyncMapStatus{TInput}.Items" />, and the type that
    ///     <paramref name="cancelMatching" /> compares.
    /// </typeparam>
    /// <typeparam name="TStrategyInput">
    ///     The input type of <paramref name="strategy" />. The compiler infers it from
    ///     the type of <paramref name="strategy" />. It needs no inheritance relation
    ///     to <typeparamref name="TInput" />, because
    ///     <paramref name="inputConverter" /> makes it explicitly.
    /// </typeparam>
    /// <param name="source">
    ///     The stream of inputs. The pipeline gives each send to
    ///     <paramref name="strategy" />, and the strategy starts it immediately or
    ///     makes it wait. After a disposal of the status, the pipeline ignores each
    ///     subsequent send.
    /// </param>
    /// <param name="handleException">
    ///     This is necessary. It gets each fault of <paramref name="handler" />, after
    ///     the transaction that records the fault releases the lock. Thus, it can send
    ///     to a sink. It also gets each exception that has no caller, as the
    ///     handleException of MapAsync does. A cancellation that the token of the
    ///     call caused is not a fault. A throw from this action ends the process, as
    ///     a throw from the handler of a timer system does.
    /// </param>
    /// <param name="handler">
    ///     The asynchronous work for each input. The pipeline starts it after the
    ///     transaction of the send releases the lock. Thus, its code before its first
    ///     await does not run in the lock. It receives a CancellationToken that
    ///     combines the cancellation of this item with each token from the strategy.
    ///     A handler that obeys that token lets <paramref name="cancelAll" />,
    ///     <paramref name="cancelMatching" />, and a disposal stop work that started.
    ///     An item that waits starts on the thread that ended an earlier item, usually
    ///     a thread of the pool. Thus, the handler must not use a synchronization
    ///     context that it captured. A handler that gives null and
    ///     not a Task is a fault.
    /// </param>
    /// <param name="strategy">
    ///     The control of calls that overlap. A strategy instance holds no state of
    ///     its own, and more than one pipeline can use the same instance safely, at
    ///     the same time.
    /// </param>
    /// <param name="inputConverter">
    ///     Changes each <typeparamref name="TInput" /> value to the
    ///     <typeparamref name="TStrategyInput" /> of <paramref name="strategy" />,
    ///     before the admission.
    /// </param>
    /// <param name="cancelAll">
    ///     This is optional. Each send cancels each tracked call, Queued or Running.
    ///     The pipeline does not start a canceled Queued item at its turn. A
    ///     cancellation stops a Running call only if that call monitors its
    ///     CancellationToken.
    /// </param>
    /// <param name="cancelMatching">
    ///     This is optional. Each send cancels the tracked calls, Queued or Running,
    ///     whose input value is in the collection of that send, as
    ///     <paramref name="cancelMatchingComparer" /> compares them. The limits of
    ///     <paramref name="cancelAll" /> also apply here.
    /// </param>
    /// <param name="cancelOnDispose">
    ///     True when a disposal of the status also cancels each item that the
    ///     pipeline tracks at that time, Queued or Running. The default is true. At
    ///     each value, a disposal stops the admission of more values. A call that
    ///     runs at the disposal and ignores its token continues to its end, and
    ///     <paramref name="handleException" /> gets its fault.
    /// </param>
    /// <param name="cancelMatchingComparer">
    ///     This is optional. It compares a value of
    ///     <paramref name="cancelMatching" /> with the input of each tracked call. The
    ///     default is <see cref="EqualityComparer{T}.Default" />. It runs in the
    ///     transaction of the send, and a throw from it fails that transaction and
    ///     cancels nothing.
    /// </param>
    /// <returns>
    ///     An <see cref="AsyncMapStatus{TInput,TResult}" />, as MapAsync gives.
    ///     IsRunning is true while one call or more has the Running status. Items
    ///     gives each tracked value with its status. Execute starts one call and gives
    ///     a Task that ends with it. That Task also gets the fault of the call, and
    ///     <paramref name="handleException" /> gets the fault too. A disposal of the
    ///     status stops the pipeline. Keep the status. When no code holds it, the next
    ///     garbage collection stops the pipeline.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="source" />, <paramref name="handleException" />,
    ///     <paramref name="handler" />, <paramref name="strategy" />, or
    ///     <paramref name="inputConverter" /> is null.
    /// </exception>
    public static AsyncMapStatus<TInput, Unit> ListenAsync<TInput, TStrategyInput>(
        this Stream<TInput> source,
        Action<Exception> handleException,
        Func<TInput, CancellationToken, Task> handler,
        AsyncConcurrencyStrategyBase<TStrategyInput> strategy,
        Func<TInput, TStrategyInput> inputConverter,
        Stream<Unit>? cancelAll = null,
        Stream<IReadOnlyCollection<TInput>>? cancelMatching = null,
        bool cancelOnDispose = true,
        IEqualityComparer<TInput>? cancelMatchingComparer = null) =>
        source.ListenAsyncImpl(
            handleException: handleException,
            createDeliveryException: MapAsyncDeliveryException.Create,
            createEndNotRecordedException: MapAsyncEndNotRecordedException.Create,
            handler: handler,
            unitValue: Unit.Value,
            strategy: strategy,
            inputConverter: inputConverter,
            cancelAll: ToUnitInternalStream(cancelAll),
            cancelMatching: cancelMatching,
            cancelOnDispose: cancelOnDispose,
            cancelMatchingComparer: cancelMatchingComparer);
}
