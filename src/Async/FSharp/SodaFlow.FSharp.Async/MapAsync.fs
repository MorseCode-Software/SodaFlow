/// <summary>
///     Connects an impure asynchronous operation to the FRP graph. These functions listen on a
///     <c>Stream&lt;'TInput&gt;</c>, run an async operation for each send, put the result into a
///     <c>StreamSink&lt;'TResult&gt;</c>, and give the Queued items and the Running items. They can
///     also connect to streams that cancel Queued work and Running work. The status that each
///     function here returns is IDisposable, and a disposal of it stops the full pipeline. The
///     <c>mapAsync</c> functions return an <c>AsyncMapStatus&lt;'TInput, 'TResult&gt;</c>, and the
///     <c>listenAsync</c> functions return an <c>AsyncListenStatus&lt;'TInput&gt;</c>.
/// </summary>
/// <remarks>
///     This module is the F# equivalent of AsyncStreamExtensions, AsyncConcurrencyStrategy,
///     AsyncMapStatusExtensions, and AsyncListenStatusExtensions in the C# wrapper SodaFlow.Async.
///     It uses the F# <c>unit</c> and not <c>SodaFlow.Functional.Unit</c> for a value that a
///     strategy does not use. It uses
///     <c>option</c> where C# uses <c>Maybe</c>. F# has no overload and no optional parameter on a
///     let-bound function. Thus, the MapAsync overloads in C# are functions with different names
///     here, and each cancellation argument is explicit and has no default.
/// </remarks>
module SodaFlow.FSharp.Async

open System
open System.Collections.Generic
open System.Runtime.CompilerServices
open System.Threading
open System.Threading.Tasks
open SodaFlow
open SodaFlow.Async

// The three short classes below are the equivalent of AsyncConcurrencyStrategy,
// AsyncConcurrencyStrategy<TState>, and AsyncConcurrencyStrategy<TInput,TState> in the C# wrapper.
// They have no relation to the strategies of the library below, which call the shared generic
// AsyncConcurrencyStrategyFactory in Core directly and do not use these classes.

/// <summary>
///     The state type of a custom strategy that has no state of its own.
/// </summary>
/// <remarks>
///     A custom strategy with no state uses this type as its state type, and not <c>unit</c>. The
///     <see cref="T:SodaFlow.FSharp.Async.AsyncConcurrencyStrategy" /> below, which is not
///     generic, uses this type.
/// </remarks>
// This type is here because F# cannot override an abstract member whose signature becomes a bare
// unit -> unit segment. Such a signature is ambiguous between a member with no parameter and a
// member with a unit parameter. CreateState has that signature when a strategy uses unit as its
// own state type. A type with its own name prevents that.
[<Struct>]
type EmptyState = EmptyState

/// <summary>
///     A short base class for a custom strategy that reads no input, because the input type is
///     <c>unit</c>, and that keeps a scheduling state of its own.
/// </summary>
/// <typeparam name="TState">
///     The scheduling state of this strategy for each call. It is opaque to a caller, and it is
///     never part of a mapAsync signature.
/// </typeparam>
[<AbstractClass>]
type AsyncConcurrencyStrategy<'TState>() =
    inherit AsyncConcurrencyStrategy<unit, 'TState>()

/// <summary>
///     A short base class for a custom strategy that reads no input, and that keeps no state of
///     its own. Its state type is <see cref="T:SodaFlow.FSharp.Async.EmptyState" />.
/// </summary>
[<AbstractClass>]
type AsyncConcurrencyStrategy() =
    inherit AsyncConcurrencyStrategy<unit, EmptyState>()

/// <summary>
///     The exception that a MapAsync pipeline sends to its errors when it cannot send the outcome
///     of an operation.
/// </summary>
/// <remarks>
///     <see cref="T:SodaFlow.Async.MapAsyncDeliveryExceptionBase" /> tells when a pipeline sends
///     this exception, and what <c>InnerException</c> holds. This type adds
///     <c>UndeliveredError</c>.
/// </remarks>
// This type has no primary constructor, because each constructor calls a different constructor of
// the base, as the constructors of System.Exception do.
[<Sealed>]
type MapAsyncDeliveryException =
    inherit MapAsyncDeliveryExceptionBase

    val private undeliveredError: exn option

    /// <summary>Makes an exception with the default message.</summary>
    new() =
        { inherit MapAsyncDeliveryExceptionBase(MapAsyncDeliveryExceptionBase.DefaultMessage)
          undeliveredError = None }

    /// <summary>Makes an exception with a message.</summary>
    /// <param name="message">The message that describes the failure.</param>
    new(message: string) =
        { inherit MapAsyncDeliveryExceptionBase(message)
          undeliveredError = None }

    /// <summary>Makes an exception with a message and an inner exception.</summary>
    /// <param name="message">The message that describes the failure.</param>
    /// <param name="innerException">The exception of the listener or of the strategy.</param>
    new(message: string, innerException: exn) =
        { inherit MapAsyncDeliveryExceptionBase(message, innerException)
          undeliveredError = None }

    /// <summary>
    ///     Makes an exception with a message, an inner exception, and an undelivered error.
    /// </summary>
    /// <param name="message">The message that describes the failure.</param>
    /// <param name="innerException">The exception of the listener or of the strategy.</param>
    /// <param name="undeliveredError">
    ///     The error that the pipeline did not deliver, or <c>None</c>. See
    ///     <c>UndeliveredError</c>.
    /// </param>
    new(message: string, innerException: exn, undeliveredError: exn option) =
        { inherit MapAsyncDeliveryExceptionBase(message, innerException)
          undeliveredError = undeliveredError }

    /// <summary>
    ///     The error of the item that the failed transaction did not deliver. It is <c>None</c>
    ///     where the outcome was a result, and where the strategy did not publish the outcome.
    /// </summary>
    /// <remarks>
    ///     An operation that throws gives this error. A function from
    ///     <c>ResultFactory.Construct</c> that throws gives it also. A listener that throws after
    ///     the send of the error stops that send. A listener after the throw then did not get the
    ///     error. A strategy that throws in <c>OnCompleted</c>, or after it, stops the end before
    ///     the send. In the two conditions, the Task of Execute did not get the error. Thus, this
    ///     property is the one record of the error.
    /// </remarks>
    member this.UndeliveredError = this.undeliveredError

/// <summary>
///     The exception that the Task of an Execute call fails with when a MapAsync pipeline cannot
///     record the end of the item of that call.
/// </summary>
/// <remarks>
///     <see cref="T:SodaFlow.Async.MapAsyncEndNotRecordedExceptionBase" /> tells when a pipeline
///     gives this exception. This type adds <c>Report</c>.
/// </remarks>
// This type has no primary constructor, because the two constructors give different messages to the
// base, as the constructors of MapAsyncDeliveryException do.
[<Sealed>]
type MapAsyncEndNotRecordedException =
    inherit MapAsyncEndNotRecordedExceptionBase

    val private report: MapAsyncDeliveryException

    /// <summary>Makes an exception with the default message.</summary>
    /// <param name="report">The report that the errors get.</param>
    /// <exception cref="T:System.ArgumentNullException"><paramref name="report" /> is null.</exception>
    new(report: MapAsyncDeliveryException) =
        { inherit
            MapAsyncEndNotRecordedExceptionBase(
                MapAsyncEndNotRecordedExceptionBase.DefaultMessage,
                (if isNull (box report) then
                     nullArg (nameof report)
                 else
                     report)
            )
          report = report }

    /// <summary>Makes an exception with a message.</summary>
    /// <param name="message">The message that describes the failure.</param>
    /// <param name="report">The report that the errors get.</param>
    /// <exception cref="T:System.ArgumentNullException"><paramref name="report" /> is null.</exception>
    new(message: string, report: MapAsyncDeliveryException) =
        { inherit
            MapAsyncEndNotRecordedExceptionBase(
                message,
                (if isNull (box report) then
                     nullArg (nameof report)
                 else
                     report)
            )
          report = report }

    /// <summary>
    ///     The report that the errors get for the same failure. It is also the
    ///     <c>InnerException</c>.
    /// </summary>
    /// <remarks>
    ///     The report holds the exception of the listener or of the strategy that stopped the
    ///     first transaction. Where the outcome that the pipeline did not send is an exception, the
    ///     report holds it also.
    /// </remarks>
    member this.Report = this.report

// The factory that this package gives to MapAsyncImpl.
let private deliveryExceptionFactory =
    MapAsyncDeliveryExceptionFactory(fun message innerException undeliveredError ->
        MapAsyncDeliveryException(message, innerException, undeliveredError.Match((fun e -> Some e), (fun () -> None)))
        :> MapAsyncDeliveryExceptionBase)

// The factory that this package gives to MapAsyncImpl. The pipeline makes the report with
// deliveryExceptionFactory, thus the report always has the type of this package.
let private endNotRecordedExceptionFactory =
    MapAsyncEndNotRecordedExceptionFactory(fun report ->
        MapAsyncEndNotRecordedException(report :?> MapAsyncDeliveryException) :> MapAsyncEndNotRecordedExceptionBase)

let private parallelInstance = AsyncConcurrencyStrategyFactory.Parallel()
let private queueInstance = AsyncConcurrencyStrategyFactory.Queue<unit>()
let private switchLatestInstance = AsyncConcurrencyStrategyFactory.SwitchLatest()

let private dropWhileRunningInstance =
    AsyncConcurrencyStrategyFactory.DropWhileRunning<unit>()

let private queueLatestInstance =
    AsyncConcurrencyStrategyFactory.QueueLatest<unit>()

/// <summary>
///     Each send starts its own operation immediately. The results come in the sequence of their
///     ends.
/// </summary>
/// <returns>
///     A strategy for <c>mapAsync</c>. It holds no state of its own, thus each number of
///     <c>mapAsync</c> calls can use the same instance safely, at the same time. Each call gets
///     its own scheduling state.
/// </returns>
let parallelStrategy () : AsyncConcurrencyStrategyBase<unit> = parallelInstance

/// <summary>
///     At most <paramref name="maxConcurrency" /> operations run at a time. A send above that limit
///     goes to the queue, and the queue starts in sequence as operations end. The results come in
///     the sequence of their ends.
/// </summary>
/// <param name="maxConcurrency">
///     The most operations that run at one time. A value of one gives the schedule of
///     <c>queueStrategy</c>.
/// </param>
/// <returns>
///     A strategy for <c>mapAsync</c>. More than one call can use it, on the conditions of
///     <c>parallelStrategy</c>.
/// </returns>
/// <exception cref="T:System.ArgumentOutOfRangeException">
///     <paramref name="maxConcurrency" /> is less than one.
/// </exception>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let parallelWithLimitStrategy (maxConcurrency: int) : AsyncConcurrencyStrategyBase<unit> =
    AsyncConcurrencyStrategyFactory.ParallelWithLimit<unit>(maxConcurrency)

/// <summary>
///     One operation or no operation runs at a time. A subsequent send goes to the queue, and the
///     queue runs in sequence.
/// </summary>
/// <returns>
///     A strategy for <c>mapAsync</c>. More than one call can use it, on the conditions of
///     <c>parallelStrategy</c>.
/// </returns>
let queueStrategy () : AsyncConcurrencyStrategyBase<unit> = queueInstance

/// <summary>
///     A new send cancels the operation that runs and replaces it. The pipeline never publishes
///     the result of the run that it replaces, at each state of the cancellation token in that
///     operation.
/// </summary>
/// <returns>
///     A strategy for <c>mapAsync</c>. More than one call can use it, on the conditions of
///     <c>parallelStrategy</c>.
/// </returns>
let switchLatestStrategy () : AsyncConcurrencyStrategyBase<unit> = switchLatestInstance

/// <summary>
///     One operation or no operation runs at a time. A send while an operation runs does not start.
///     It ends as canceled, thus its <c>Execute</c> Task is canceled, and it sends nothing to the
///     results or to the errors.
/// </summary>
/// <returns>
///     A strategy for <c>mapAsync</c>. More than one call can use it, on the conditions of
///     <c>parallelStrategy</c>.
/// </returns>
let dropWhileRunningStrategy () : AsyncConcurrencyStrategyBase<unit> = dropWhileRunningInstance

/// <summary>
///     One operation or no operation runs at a time, and only the newest send waits. A send while
///     an operation runs replaces the send that waits. The replaced send ends as canceled, thus its
///     <c>Execute</c> Task is canceled. When the operation ends, the send that waits starts.
/// </summary>
/// <returns>
///     A strategy for <c>mapAsync</c>. More than one call can use it, on the conditions of
///     <c>parallelStrategy</c>.
/// </returns>
let queueLatestStrategy () : AsyncConcurrencyStrategyBase<unit> = queueLatestInstance

/// <summary>
///     One queue for each group, and each queue operates independently. In one group, a
///     subsequent send goes behind the sends before it, as <c>queueStrategy</c> does. Two different
///     groups do not wait for each other. This is <c>queuePerGroupStrategy</c> with an explicit
///     comparer for the group keys.
/// </summary>
/// <param name="groupComparer">The equality comparer for the group keys.</param>
/// <param name="getGroup">
///     Calculates the group key of an input value. It must give the same key each time for the
///     same input value. The strategy can call it more than once for a value, or use the key from
///     an earlier call.
/// </param>
/// <returns>
///     A strategy for <c>mapAsyncWithInputConverter</c>. It reads the input, thus a caller cannot
///     give it to <c>mapAsync</c>. More than one call can use it, on the conditions of
///     <c>parallelStrategy</c>.
/// </returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let queuePerGroupStrategyWithComparer (groupComparer: IEqualityComparer<'TGroup>) (getGroup: 'TInput -> 'TGroup) =
    AsyncConcurrencyStrategyFactory.QueuePerGroup<unit, _, _>(getGroup, groupComparer)

/// <summary>
///     One queue for each group, with the default equality comparer for <c>'TGroup</c> as the key
///     comparer. See <c>queuePerGroupStrategyWithComparer</c> to give your own comparer.
/// </summary>
/// <param name="getGroup">
///     Calculates the group key of an input value. It must give the same key each time for the
///     same input value. See
///     <c>queuePerGroupStrategyWithComparer</c>.
/// </param>
/// <returns>
///     A strategy for <c>mapAsyncWithInputConverter</c>. It reads the input, thus a caller cannot
///     give it to <c>mapAsync</c>. More than one call can use it, on the conditions of
///     <c>parallelStrategy</c>.
/// </returns>
let queuePerGroupStrategy (getGroup: 'TInput -> 'TGroup) =
    getGroup |> queuePerGroupStrategyWithComparer EqualityComparer<'TGroup>.Default

// The MapAsyncImpl in Core takes its cancelAll as a Stream<UnitInternal>, because Core has no
// public type for a value that a caller does not use. This code maps and does not cast, and that
// keeps UnitInternal out of each signature in this module. UnitInternal is internal to
// SodaFlow.Core, and code that consumes this library cannot name it. This code gives `null` for
// None, because the parameter in Core is a usual nullable reference.
[<MethodImpl(MethodImplOptions.NoInlining)>]
let private toUnitInternalStream (cancelAll: Stream<unit> option) : Stream<UnitInternal> =
    match cancelAll with
    | Some stream -> stream.MapImpl(Func<_, _>(fun (_: unit) -> UnitInternal.Value))
    | None -> null

// The mapAsync functions below are different only in the path from the 'TInput of the call to the
// input type of `strategy`. The overloads in the C# wrapper are different along the same axis.
// These are functions with different names, because F# has no optional parameter and no overload
// on a let binding.
//
//   mapAsync                     strategy reads no input     (parallelStrategy, queueStrategy,
//                                                             switchLatestStrategy,
//                                                             parallelWithLimitStrategy,
//                                                             dropWhileRunningStrategy,
//                                                             queueLatestStrategy)
//   mapAsyncWithInputConverter   strategy reads the input    (queuePerGroupStrategy)
//
// There is no function for a 'TInput that is a subtype of the input type of the strategy. F#
// cannot give that constraint between two open type parameters, and `fun v -> v` as the converter
// gives the same result. `source` is last in each function, thus these functions compose with |>.
// cancelAll, cancelMatching, and cancelOnDispose are necessary arguments here and are optional in
// C#. Give None, None, and true for the usual condition.

/// <summary>
///     This is <c>mapAsync</c> with the comparer that <paramref name="cancelMatching" /> uses. See
///     <c>mapAsync</c> for the other parameters.
/// </summary>
/// <param name="cancelMatchingComparer">
///     Compares a value of <paramref name="cancelMatching" /> with the input of each tracked
///     operation. <c>mapAsync</c> gives <c>EqualityComparer.Default</c>. Give a comparer where two
///     inputs are the same request but are not equal. Examples are a record that holds a time and a
///     key, and a query string compared without case. It runs in the transaction of the send.
/// </param>
/// <param name="results">The destination of the return value of each operation that succeeded.</param>
/// <param name="errors">The destination of each operation with an error.</param>
/// <param name="handleException">
///     Gets each exception that has no caller and that <paramref name="errors" /> cannot receive.
///     For one end of an item, it gets three exceptions at the most. A throw from it ends the
///     process.
/// </param>
/// <param name="operation">The asynchronous work for each input.</param>
/// <param name="strategy">The control of operations that overlap.</param>
/// <param name="cancelAll"><c>Some</c> stream that cancels each tracked operation, or <c>None</c>.</param>
/// <param name="cancelMatching">
///     <c>Some</c> stream that cancels the tracked operations whose input is in each collection
///     that it sends, as <paramref name="cancelMatchingComparer" /> compares them, or <c>None</c>.
/// </param>
/// <param name="cancelOnDispose">True when a disposal also cancels the tracked items.</param>
/// <param name="source">The stream of inputs.</param>
/// <returns>The status of the pipeline. See <c>mapAsync</c>.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mapAsyncWithCancelMatchingComparer
    (cancelMatchingComparer: IEqualityComparer<'TInput>)
    (results: StreamSink<'TResult>)
    (errors: StreamSink<exn>)
    (handleException: exn -> unit)
    (operation: 'TInput -> ResultFactory<'TResult> -> CancellationToken -> Task<MapAsyncResult<'TResult>>)
    (strategy: AsyncConcurrencyStrategyBase<unit>)
    (cancelAll: Stream<unit> option)
    (cancelMatching: Stream<IReadOnlyCollection<'TInput>> option)
    (cancelOnDispose: bool)
    (source: Stream<'TInput>)
    : AsyncMapStatus<'TInput, 'TResult> =
    AsyncStreamUtility.MapAsyncImpl<'TInput, 'TResult, unit>(
        source,
        results,
        errors,
        Action<exn> handleException,
        deliveryExceptionFactory,
        endNotRecordedExceptionFactory,
        MapAsyncOperation<_, _> operation,
        strategy,
        Func<_, _>(fun (_: 'TInput) -> ()),
        (cancelAll |> toUnitInternalStream),
        (cancelMatching |> Option.toObj),
        cancelOnDispose,
        cancelMatchingComparer
    )

/// <summary>
///     This is <c>mapAsyncWithInputConverter</c> with the comparer that
///     <paramref name="cancelMatching" /> uses. See <c>mapAsyncWithCancelMatchingComparer</c> for
///     the comparer and <c>mapAsyncWithInputConverter</c> for the other parameters.
/// </summary>
/// <param name="cancelMatchingComparer">
///     Compares a value of <paramref name="cancelMatching" /> with the input of each tracked
///     operation. <c>mapAsyncWithInputConverter</c> gives <c>EqualityComparer.Default</c>.
/// </param>
/// <param name="results">The destination of the return value of each operation that succeeded.</param>
/// <param name="errors">The destination of each operation with an error.</param>
/// <param name="handleException">
///     Gets each exception that has no caller and that <paramref name="errors" /> cannot receive.
///     For one end of an item, it gets three exceptions at the most. A throw from it ends the
///     process.
/// </param>
/// <param name="operation">The asynchronous work for each input.</param>
/// <param name="strategy">The control of operations that overlap.</param>
/// <param name="inputConverter">Makes the value that the strategy reads from each input.</param>
/// <param name="cancelAll"><c>Some</c> stream that cancels each tracked operation, or <c>None</c>.</param>
/// <param name="cancelMatching">
///     <c>Some</c> stream that cancels the tracked operations whose input is in each collection
///     that it sends, as <paramref name="cancelMatchingComparer" /> compares them, or <c>None</c>.
/// </param>
/// <param name="cancelOnDispose">True when a disposal also cancels the tracked items.</param>
/// <param name="source">The stream of inputs.</param>
/// <returns>The status of the pipeline. See <c>mapAsync</c>.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mapAsyncWithInputConverterAndCancelMatchingComparer
    (cancelMatchingComparer: IEqualityComparer<'TInput>)
    (results: StreamSink<'TResult>)
    (errors: StreamSink<exn>)
    (handleException: exn -> unit)
    (operation: 'TInput -> ResultFactory<'TResult> -> CancellationToken -> Task<MapAsyncResult<'TResult>>)
    (strategy: AsyncConcurrencyStrategyBase<'TStrategyInput>)
    (inputConverter: 'TInput -> 'TStrategyInput)
    (cancelAll: Stream<unit> option)
    (cancelMatching: Stream<IReadOnlyCollection<'TInput>> option)
    (cancelOnDispose: bool)
    (source: Stream<'TInput>)
    : AsyncMapStatus<'TInput, 'TResult> =
    AsyncStreamUtility.MapAsyncImpl<'TInput, 'TResult, 'TStrategyInput>(
        source,
        results,
        errors,
        Action<exn> handleException,
        deliveryExceptionFactory,
        endNotRecordedExceptionFactory,
        MapAsyncOperation<_, _> operation,
        strategy,
        Func<_, _> inputConverter,
        (cancelAll |> toUnitInternalStream),
        (cancelMatching |> Option.toObj),
        cancelOnDispose,
        cancelMatchingComparer
    )

/// <summary>
///     Runs <paramref name="operation" /> for each send of <paramref name="source" />. It sends a
///     value that succeeded to <paramref name="results" /> and a value with an error to
///     <paramref name="errors" />, and <paramref name="strategy" /> selects the time of each run.
///     This function is for a strategy that reads no input and no result:
///     <c>parallelStrategy</c>, <c>queueStrategy</c>, <c>switchLatestStrategy</c>,
///     <c>parallelWithLimitStrategy</c>, <c>dropWhileRunningStrategy</c>, and
///     <c>queueLatestStrategy</c>.
/// </summary>
/// <param name="results">
///     The pipeline sends the return value of each operation that succeeded here, in the sequence
///     of their ends and not in the sequence of the inputs. The pipeline does not send a result
///     from a run that a different run replaced, or from a run that a cancellation stopped.
/// </param>
/// <param name="errors">
///     The pipeline sends each operation with an error here. It also sends a
///     <see cref="T:SodaFlow.FSharp.Async.MapAsyncDeliveryException" /> here when a listener
///     stops the send of an outcome. There is no call of this function with no destination for
///     the errors.
/// </param>
/// <param name="handleException">
///     The pipeline gives it each exception that has no caller and that <paramref name="errors" />
///     cannot receive. A listener can stop a send, and the pipeline can then fail to end the item or
///     to report that failure. The pipeline tries such an end again after each subsequent
///     transaction, and gives this function three failures of one end at the most. A defect in the
///     pipeline also comes here. The pipeline continues after each call. A throw from this function
///     ends the process, as a throw from the handler of a timer system does.
/// </param>
/// <param name="operation">
///     The asynchronous work for each input. The pipeline calls it inline, thus it does not go to
///     a thread pool before its own await. It receives a CancellationToken that combines the
///     cancellation of this item with each token from the strategy. An operation that obeys that
///     token lets <paramref name="cancelAll" />, <paramref name="cancelMatching" />, and
///     <paramref name="cancelOnDispose" /> stop work that started. An operation that ignores the
///     token continues to its end, and the cancellation then only stops the publication of its
///     result. An item that starts at its admission starts on the thread that sent its input. An
///     item that waits starts on the thread that ended an earlier item, usually a thread of the
///     pool. Thus, the operation must not depend on a synchronization context that it captured,
///     and must move work to a different thread itself.
/// </param>
/// <param name="strategy">
///     The control of operations that overlap. It holds no state of its own, and more than one
///     call can use it safely, at the same time.
/// </param>
/// <param name="cancelAll">
///     <c>Some</c> stream where each send cancels each tracked operation, Queued or Running, or
///     <c>None</c>. The pipeline does not start a canceled Queued item at its turn. A Running
///     operation stops only if it monitors its CancellationToken.
/// </param>
/// <param name="cancelMatching">
///     <c>Some</c> stream where each send cancels the tracked operations, Queued or Running, whose
///     input value is in the collection of that send, or <c>None</c>. This uses the default
///     equality comparer for <c>'TInput</c>. The limits of <paramref name="cancelAll" /> also
///     apply here.
/// </param>
/// <param name="cancelOnDispose">
///     True when a disposal of the status also cancels each item that the pipeline tracks at that
///     time, Queued or Running. At each value, a disposal always stops the admission of more
///     values. A disposal does not stop the output. Each operation that runs continues to its end
///     and then publishes to <paramref name="results" /> or to <paramref name="errors" />.
/// </param>
/// <param name="source">
///     The stream of inputs. The pipeline gives each send to <paramref name="strategy" />, and the
///     strategy starts it immediately or makes it wait. After a disposal of the status, the
///     pipeline ignores each subsequent send.
/// </param>
/// <returns>
///     An <c>AsyncMapStatus&lt;'TInput, 'TResult&gt;</c>. <c>IsRunningCell</c> is a
///     <c>Cell&lt;bool&gt;</c> that is true while one call or more has the Running status, and a
///     Queued item does not make it true. It updates with no glitch, in the transaction of the
///     event that changes it. <c>ItemsCell</c> gives each tracked value with its status.
///     <c>Execute</c> puts one value in, for an operation that drives a second pipeline. A
///     disposal of it stops the pipeline. Keep it. When no code holds it, the next garbage
///     collection stops the pipeline.
/// </returns>
let mapAsync
    (results: StreamSink<'TResult>)
    (errors: StreamSink<exn>)
    (handleException: exn -> unit)
    (operation: 'TInput -> ResultFactory<'TResult> -> CancellationToken -> Task<MapAsyncResult<'TResult>>)
    (strategy: AsyncConcurrencyStrategyBase<unit>)
    (cancelAll: Stream<unit> option)
    (cancelMatching: Stream<IReadOnlyCollection<'TInput>> option)
    (cancelOnDispose: bool)
    (source: Stream<'TInput>)
    : AsyncMapStatus<'TInput, 'TResult> =
    mapAsyncWithCancelMatchingComparer
        EqualityComparer<'TInput>.Default
        results
        errors
        handleException
        operation
        strategy
        cancelAll
        cancelMatching
        cancelOnDispose
        source

/// <summary>
///     This is <c>mapAsync</c> for a strategy that reads the input, such as
///     <c>queuePerGroupStrategy</c>. <paramref name="inputConverter" /> makes the value that the
///     strategy reads. Give <c>fun v -&gt; v</c> where <c>'TInput</c> is that type. See
///     <c>mapAsync</c> for the full contract of the parameters that the two functions share.
/// </summary>
/// <param name="results">The destination of the return value of each operation that succeeded.</param>
/// <param name="errors">
///     The destination of each operation with an error, and of a
///     <see cref="T:SodaFlow.FSharp.Async.MapAsyncDeliveryException" /> for each send of an
///     outcome that a listener stops.
/// </param>
/// <param name="handleException">
///     Gets each exception that has no caller and that <paramref name="errors" /> cannot receive.
///     For one end of an item, it gets three exceptions at the most. A throw from it ends the
///     process.
/// </param>
/// <param name="operation">
///     The asynchronous work for each input. It can start on a thread other than the thread of
///     the send. Thus, it must not depend on a synchronization context that it captured.
/// </param>
/// <param name="strategy">The control of operations that overlap.</param>
/// <param name="inputConverter">
///     Changes each <c>'TInput</c> to the <c>'TStrategyInput</c> of the strategy, before the
///     admission.
/// </param>
/// <param name="cancelAll"><c>Some</c> stream that cancels each tracked operation, or <c>None</c>.</param>
/// <param name="cancelMatching">
///     <c>Some</c> stream that cancels the tracked operations with a given input value, or
///     <c>None</c>.
/// </param>
/// <param name="cancelOnDispose">
///     True when a disposal of the status also cancels each item that the pipeline tracks at that
///     time.
/// </param>
/// <param name="source">The stream of inputs.</param>
/// <returns>
///     An <c>AsyncMapStatus&lt;'TInput, 'TResult&gt;</c> that gives the Queued items, the Running
///     items, and <c>Execute</c>. A disposal of it stops the pipeline. Keep it. When no code
///     holds it, the next garbage collection stops the pipeline.
/// </returns>
let mapAsyncWithInputConverter
    (results: StreamSink<'TResult>)
    (errors: StreamSink<exn>)
    (handleException: exn -> unit)
    (operation: 'TInput -> ResultFactory<'TResult> -> CancellationToken -> Task<MapAsyncResult<'TResult>>)
    (strategy: AsyncConcurrencyStrategyBase<'TStrategyInput>)
    (inputConverter: 'TInput -> 'TStrategyInput)
    (cancelAll: Stream<unit> option)
    (cancelMatching: Stream<IReadOnlyCollection<'TInput>> option)
    (cancelOnDispose: bool)
    (source: Stream<'TInput>)
    : AsyncMapStatus<'TInput, 'TResult> =
    mapAsyncWithInputConverterAndCancelMatchingComparer
        EqualityComparer<'TInput>.Default
        results
        errors
        handleException
        operation
        strategy
        inputConverter
        cancelAll
        cancelMatching
        cancelOnDispose
        source

// The listenAsync functions below are mapAsync with no results, for a handler that only does work.
// They have the same names and the same arguments as the mapAsync functions, with no results and
// no errors. Do not use a listenS handler that starts a Task for this work. Such a handler starts its
// Task in the transaction, with the lock held, and no code observes a fault of that Task.

/// <summary>
///     This is <c>listenAsync</c> with the comparer that <paramref name="cancelMatching" /> uses.
///     See <c>listenAsync</c> for the other parameters.
/// </summary>
/// <param name="cancelMatchingComparer">
///     Compares a value of <paramref name="cancelMatching" /> with the input of each tracked call.
///     <c>listenAsync</c> gives <c>EqualityComparer.Default</c>.
/// </param>
/// <param name="handleException">
///     Gets each fault of <paramref name="handler" />, and each exception that has no caller. A
///     throw from it ends the process.
/// </param>
/// <param name="handler">The asynchronous work for each input.</param>
/// <param name="strategy">The control of calls that overlap.</param>
/// <param name="cancelAll"><c>Some</c> stream that cancels each tracked call, or <c>None</c>.</param>
/// <param name="cancelMatching">
///     <c>Some</c> stream that cancels the tracked calls whose input is in each collection that
///     it sends, as <paramref name="cancelMatchingComparer" /> compares them, or <c>None</c>.
/// </param>
/// <param name="cancelOnDispose">True when a disposal also cancels the tracked items.</param>
/// <param name="source">The stream of inputs.</param>
/// <returns>The status of the pipeline. See <c>listenAsync</c>.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let listenAsyncWithCancelMatchingComparer
    (cancelMatchingComparer: IEqualityComparer<'TInput>)
    (handleException: exn -> unit)
    (handler: 'TInput -> CancellationToken -> Task)
    (strategy: AsyncConcurrencyStrategyBase<unit>)
    (cancelAll: Stream<unit> option)
    (cancelMatching: Stream<IReadOnlyCollection<'TInput>> option)
    (cancelOnDispose: bool)
    (source: Stream<'TInput>)
    : AsyncListenStatus<'TInput> =
    AsyncListenUtility.ListenAsyncImpl<'TInput, unit>(
        source,
        Action<exn> handleException,
        deliveryExceptionFactory,
        endNotRecordedExceptionFactory,
        Func<_, _, _> handler,
        strategy,
        Func<_, _>(fun (_: 'TInput) -> ()),
        (cancelAll |> toUnitInternalStream),
        (cancelMatching |> Option.toObj),
        cancelOnDispose,
        cancelMatchingComparer
    )

/// <summary>
///     This is <c>listenAsyncWithInputConverter</c> with the comparer that
///     <paramref name="cancelMatching" /> uses. See <c>listenAsync</c> for the other parameters.
/// </summary>
/// <param name="cancelMatchingComparer">
///     Compares a value of <paramref name="cancelMatching" /> with the input of each tracked call.
/// </param>
/// <param name="handleException">
///     Gets each fault of <paramref name="handler" />, and each exception that has no caller. A
///     throw from it ends the process.
/// </param>
/// <param name="handler">The asynchronous work for each input.</param>
/// <param name="strategy">The control of calls that overlap.</param>
/// <param name="inputConverter">
///     Changes each <c>'TInput</c> to the <c>'TStrategyInput</c> of the strategy, before the
///     admission.
/// </param>
/// <param name="cancelAll"><c>Some</c> stream that cancels each tracked call, or <c>None</c>.</param>
/// <param name="cancelMatching">
///     <c>Some</c> stream that cancels the tracked calls with a given input value, or <c>None</c>.
/// </param>
/// <param name="cancelOnDispose">True when a disposal also cancels the tracked items.</param>
/// <param name="source">The stream of inputs.</param>
/// <returns>The status of the pipeline. See <c>listenAsync</c>.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let listenAsyncWithInputConverterAndCancelMatchingComparer
    (cancelMatchingComparer: IEqualityComparer<'TInput>)
    (handleException: exn -> unit)
    (handler: 'TInput -> CancellationToken -> Task)
    (strategy: AsyncConcurrencyStrategyBase<'TStrategyInput>)
    (inputConverter: 'TInput -> 'TStrategyInput)
    (cancelAll: Stream<unit> option)
    (cancelMatching: Stream<IReadOnlyCollection<'TInput>> option)
    (cancelOnDispose: bool)
    (source: Stream<'TInput>)
    : AsyncListenStatus<'TInput> =
    AsyncListenUtility.ListenAsyncImpl<'TInput, 'TStrategyInput>(
        source,
        Action<exn> handleException,
        deliveryExceptionFactory,
        endNotRecordedExceptionFactory,
        Func<_, _, _> handler,
        strategy,
        Func<_, _> inputConverter,
        (cancelAll |> toUnitInternalStream),
        (cancelMatching |> Option.toObj),
        cancelOnDispose,
        cancelMatchingComparer
    )

/// <summary>
///     Runs <paramref name="handler" /> for each send of <paramref name="source" />, and
///     <paramref name="strategy" /> selects the time of each call. This is <c>mapAsync</c> with no
///     results. This function is for a strategy that reads no input: <c>parallelStrategy</c>,
///     <c>queueStrategy</c>, <c>switchLatestStrategy</c>, <c>parallelWithLimitStrategy</c>,
///     <c>dropWhileRunningStrategy</c>, and <c>queueLatestStrategy</c>.
/// </summary>
/// <param name="handleException">
///     It gets each fault of <paramref name="handler" />, after the transaction that records the
///     fault ends. Thus, it can send to a sink. It also gets each exception that has
///     no caller, as the <c>handleException</c> of <c>mapAsync</c> does. A cancellation that the
///     token of the call caused is not a fault. A throw from it ends the process, as a throw from
///     the handler of a timer system does.
/// </param>
/// <param name="handler">
///     The asynchronous work for each input. The pipeline starts it after the transaction of the
///     send ends. Thus, its code before its first await does not run in a transaction. It
///     receives a CancellationToken that combines the cancellation of this item with each token
///     from the strategy. An item that waits starts on the thread that ended an earlier item,
///     usually a thread of the pool. Thus, the handler must not use a synchronization context that
///     it captured. A handler that gives null and not a Task is a fault.
/// </param>
/// <param name="strategy">
///     The control of calls that overlap. It holds no state of its own, and more than one call can
///     use it safely, at the same time.
/// </param>
/// <param name="cancelAll">
///     <c>Some</c> stream where each send cancels each tracked call, Queued or Running, or
///     <c>None</c>. The pipeline does not start a canceled Queued item at its turn. A Running call
///     stops only if it monitors its CancellationToken.
/// </param>
/// <param name="cancelMatching">
///     <c>Some</c> stream where each send cancels the tracked calls, Queued or Running, whose input
///     value is in the collection of that send, or <c>None</c>. This uses the default equality
///     comparer for <c>'TInput</c>. The limits of <paramref name="cancelAll" /> also apply here.
/// </param>
/// <param name="cancelOnDispose">
///     True when a disposal of the status also cancels each item that the pipeline tracks at that
///     time, Queued or Running. At each value, a disposal stops the admission of more values. A
///     call that runs at the disposal and ignores its token continues to its end, and
///     <paramref name="handleException" /> gets its fault.
/// </param>
/// <param name="source">
///     The stream of inputs. After a disposal of the status, the pipeline ignores each subsequent
///     send.
/// </param>
/// <returns>
///     An <c>AsyncListenStatus&lt;'TInput&gt;</c>. <c>IsRunningCell</c> is true while one call or
///     more has the Running status. <c>ItemsCell</c> gives each tracked value with its status.
///     <c>Execute</c> starts one call and gives a Task that ends with it. That Task also gets the
///     fault of the call, and <paramref name="handleException" /> gets the fault too. A disposal of
///     the status stops the pipeline. Keep it. When no code holds it, the next garbage collection
///     stops the pipeline. A caller that reads only <c>IsRunningCell</c> can keep the status as an
///     <c>AsyncListenStatus</c>.
/// </returns>
let listenAsync
    (handleException: exn -> unit)
    (handler: 'TInput -> CancellationToken -> Task)
    (strategy: AsyncConcurrencyStrategyBase<unit>)
    (cancelAll: Stream<unit> option)
    (cancelMatching: Stream<IReadOnlyCollection<'TInput>> option)
    (cancelOnDispose: bool)
    (source: Stream<'TInput>)
    : AsyncListenStatus<'TInput> =
    listenAsyncWithCancelMatchingComparer
        EqualityComparer<'TInput>.Default
        handleException
        handler
        strategy
        cancelAll
        cancelMatching
        cancelOnDispose
        source

/// <summary>
///     This is <c>listenAsync</c> for a strategy that reads the input, such as
///     <c>queuePerGroupStrategy</c>. <paramref name="inputConverter" /> makes the value that the
///     strategy reads. Give <c>fun v -&gt; v</c> where <c>'TInput</c> is that type. See
///     <c>listenAsync</c> for the full contract of the parameters that the two functions share.
/// </summary>
/// <param name="handleException">
///     Gets each fault of <paramref name="handler" />, and each exception that has no caller. A
///     throw from it ends the process.
/// </param>
/// <param name="handler">The asynchronous work for each input.</param>
/// <param name="strategy">The control of calls that overlap.</param>
/// <param name="inputConverter">
///     Changes each <c>'TInput</c> to the <c>'TStrategyInput</c> of the strategy, before the
///     admission.
/// </param>
/// <param name="cancelAll"><c>Some</c> stream that cancels each tracked call, or <c>None</c>.</param>
/// <param name="cancelMatching">
///     <c>Some</c> stream that cancels the tracked calls with a given input value, or <c>None</c>.
/// </param>
/// <param name="cancelOnDispose">True when a disposal also cancels the tracked items.</param>
/// <param name="source">The stream of inputs.</param>
/// <returns>The status of the pipeline. See <c>listenAsync</c>.</returns>
let listenAsyncWithInputConverter
    (handleException: exn -> unit)
    (handler: 'TInput -> CancellationToken -> Task)
    (strategy: AsyncConcurrencyStrategyBase<'TStrategyInput>)
    (inputConverter: 'TInput -> 'TStrategyInput)
    (cancelAll: Stream<unit> option)
    (cancelMatching: Stream<IReadOnlyCollection<'TInput>> option)
    (cancelOnDispose: bool)
    (source: Stream<'TInput>)
    : AsyncListenStatus<'TInput> =
    listenAsyncWithInputConverterAndCancelMatchingComparer
        EqualityComparer<'TInput>.Default
        handleException
        handler
        strategy
        inputConverter
        cancelAll
        cancelMatching
        cancelOnDispose
        source

/// <summary>
///     The optional parts of a pipeline that the <c>mapAsyncWithOptionsS</c> functions make. Change a
///     copy of <c>AsyncPipelineOptions.defaults</c>, thus you give only the parts that you change.
/// </summary>
/// <typeparam name="TInput">The type of the input values.</typeparam>
[<NoComparison; NoEquality>]
type AsyncPipelineOptions<'TInput> =
    {
        /// <summary>
        ///     <c>Some</c> stream where each send cancels each item that the pipeline tracks, Queued
        ///     or Running, or <c>None</c>. The pipeline does not start a canceled Queued item. A
        ///     Running operation stops only if it monitors its CancellationToken, and the pipeline
        ///     never publishes its outcome. After a disposal with <c>CancelOnDispose</c> false, a send
        ///     still cancels the items that go on to their ends.
        /// </summary>
        CancelAllStream: Stream<unit> option

        /// <summary>
        ///     <c>Some</c> stream where each send gives a function, and cancels each tracked item for
        ///     which that function gives true, or <c>None</c>. The rules of <c>CancelAllStream</c>
        ///     apply. Read a key in the value to cancel the items of that key. To cancel one item,
        ///     compare <c>Id</c> with that of an item from <c>ItemsCell</c>. The function runs in the
        ///     transaction of the send. A throw from it fails that transaction, and cancels nothing.
        /// </summary>
        CancelWhereStream: Stream<AsyncItem<'TInput> -> bool> option

        /// <summary>
        ///     True when a disposal of the pipeline also cancels each item that the pipeline tracks
        ///     at that time. With false, those items go on to their ends, the Queued ones also, and
        ///     the pipeline publishes their outcomes. In each condition, a disposal stops the
        ///     admission of more values.
        /// </summary>
        CancelOnDispose: bool
    }

/// <summary>The default options of a pipeline.</summary>
[<CompilationRepresentation(CompilationRepresentationFlags.ModuleSuffix)>]
module AsyncPipelineOptions =

    /// <summary>
    ///     No cancellation stream, and a disposal that cancels each item that the pipeline tracks.
    /// </summary>
    let defaults<'TInput> : AsyncPipelineOptions<'TInput> =
        { CancelAllStream = None
          CancelWhereStream = None
          CancelOnDispose = true }

// The pipeline calls a Func, and a caller here gives an F# function.
[<MethodImpl(MethodImplOptions.NoInlining)>]
let private toPredicateStream
    (cancelWhereStream: Stream<AsyncItem<'TInput> -> bool> option)
    : Stream<Func<AsyncItem<'TInput>, bool>> =
    match cancelWhereStream with
    | Some stream -> stream.MapImpl(Func<_, _>(fun (isToCancel: AsyncItem<'TInput> -> bool) -> Func<_, _> isToCancel))
    | None -> null

// The functions below give the results and the failures as streams. The functions above send them to
// two sinks of the caller. A strategy that reads the input has functions of its own here, because
// parallelStrategy, queueStrategy, and switchLatestStrategy give a strategy of unit.
//
//   mapAsyncS          strategy reads no input     (parallelStrategy, queueStrategy,
//                                                   switchLatestStrategy)
//   mapAsyncByInputS   strategy reads the input    (queuePerGroupStrategy)

/// <summary>
///     This is <c>mapAsyncS</c> with options: the streams that cancel items, and the effect of a
///     disposal.
/// </summary>
/// <param name="options">
///     The cancellation streams, and the effect of a disposal on the items in progress. Change a copy
///     of <c>AsyncPipelineOptions.defaults</c>.
/// </param>
/// <param name="handleException">
///     Gets each exception that has no caller and that <c>ErrorsStream</c> cannot give, such as one
///     from a listener of that stream. For one end of an item, it gets three exceptions at the most.
///     A throw from it ends the process.
/// </param>
/// <param name="operation">
///     The asynchronous work for each input. Its token cancels this one item. An operation that
///     ignores the token continues to its end, and a cancellation then only stops the publication
///     of its result. The operation can start on a thread other than the thread of the send. Thus,
///     it must not depend on a synchronization context that it captured.
/// </param>
/// <param name="strategy">The control of operations that overlap.</param>
/// <param name="sourceStream">
///     The stream of inputs. After a disposal of the pipeline, the pipeline ignores each subsequent
///     send.
/// </param>
/// <returns>
///     The pipeline, with its results, its failures, the items that it tracks, and <c>Execute</c>. A
///     disposal of it stops the pipeline. Keep it. When no code holds it, or a part of the graph that
///     comes from it, the next garbage collection stops the pipeline.
/// </returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mapAsyncWithOptionsS
    (options: AsyncPipelineOptions<'TInput>)
    (handleException: exn -> unit)
    (operation: 'TInput -> CancellationToken -> Task<'TResult>)
    (strategy: AsyncConcurrencyStrategyBase<unit>)
    (sourceStream: Stream<'TInput>)
    : AsyncPipeline<'TInput, 'TResult> =
    AsyncPipelineUtility.MapAsyncToStreamsImpl<'TInput, 'TResult, unit>(
        sourceStream,
        Action<exn> handleException,
        deliveryExceptionFactory,
        endNotRecordedExceptionFactory,
        Func<_, _, _> operation,
        strategy,
        Func<_, _>(fun (_: 'TInput) -> ()),
        (options.CancelAllStream |> toUnitInternalStream),
        (options.CancelWhereStream |> toPredicateStream),
        options.CancelOnDispose
    )

/// <summary>
///     This is <c>mapAsyncByInputS</c> with options: the streams that cancel items, and the effect of
///     a disposal.
/// </summary>
/// <param name="options">
///     The cancellation streams, and the effect of a disposal on the items in progress. Change a copy
///     of <c>AsyncPipelineOptions.defaults</c>.
/// </param>
/// <param name="handleException">
///     Gets each exception that has no caller and that <c>ErrorsStream</c> cannot give, such as one
///     from a listener of that stream. For one end of an item, it gets three exceptions at the most.
///     A throw from it ends the process.
/// </param>
/// <param name="operation">
///     The asynchronous work for each input. Its token cancels this one item. An operation that
///     ignores the token continues to its end, and a cancellation then only stops the publication
///     of its result. The operation can start on a thread other than the thread of the send. Thus,
///     it must not depend on a synchronization context that it captured.
/// </param>
/// <param name="strategy">The control of operations that overlap.</param>
/// <param name="sourceStream">
///     The stream of inputs. After a disposal of the pipeline, the pipeline ignores each subsequent
///     send.
/// </param>
/// <returns>
///     The pipeline, with its results, its failures, the items that it tracks, and <c>Execute</c>. A
///     disposal of it stops the pipeline. Keep it. When no code holds it, or a part of the graph that
///     comes from it, the next garbage collection stops the pipeline.
/// </returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mapAsyncByInputWithOptionsS
    (options: AsyncPipelineOptions<'TInput>)
    (handleException: exn -> unit)
    (operation: 'TInput -> CancellationToken -> Task<'TResult>)
    (strategy: AsyncConcurrencyStrategyBase<'TInput>)
    (sourceStream: Stream<'TInput>)
    : AsyncPipeline<'TInput, 'TResult> =
    AsyncPipelineUtility.MapAsyncToStreamsImpl<'TInput, 'TResult, 'TInput>(
        sourceStream,
        Action<exn> handleException,
        deliveryExceptionFactory,
        endNotRecordedExceptionFactory,
        Func<_, _, _> operation,
        strategy,
        Func<_, _>(fun (v: 'TInput) -> v),
        (options.CancelAllStream |> toUnitInternalStream),
        (options.CancelWhereStream |> toPredicateStream),
        options.CancelOnDispose
    )

/// <summary>
///     Runs <paramref name="operation" /> for each send of <paramref name="sourceStream" />, and gives
///     the results and the failures as the <c>ResultsStream</c> and the <c>ErrorsStream</c> of the
///     pipeline that it returns. A failure carries its input. This function is for a strategy that
///     reads no input, such as <c>parallelStrategy</c>, <c>queueStrategy</c>, and
///     <c>switchLatestStrategy</c>. Where a result must contain a part of a SodaFlow graph, use
///     <c>mapAsync</c>, because its operation can give a function that makes the result in the
///     transaction.
/// </summary>
/// <param name="handleException">
///     Gets each exception that has no caller and that <c>ErrorsStream</c> cannot give, such as one
///     from a listener of that stream. For one end of an item, it gets three exceptions at the most.
///     A throw from it ends the process.
/// </param>
/// <param name="operation">
///     The asynchronous work for each input. Its token cancels this one item. An operation that
///     ignores the token continues to its end, and a cancellation then only stops the publication
///     of its result. The operation can start on a thread other than the thread of the send. Thus,
///     it must not depend on a synchronization context that it captured.
/// </param>
/// <param name="strategy">The control of operations that overlap.</param>
/// <param name="sourceStream">
///     The stream of inputs. After a disposal of the pipeline, the pipeline ignores each subsequent
///     send.
/// </param>
/// <returns>
///     The pipeline, with its results, its failures, the items that it tracks, and <c>Execute</c>. A
///     disposal of it stops the pipeline. Keep it. When no code holds it, or a part of the graph that
///     comes from it, the next garbage collection stops the pipeline.
/// </returns>
let mapAsyncS
    (handleException: exn -> unit)
    (operation: 'TInput -> CancellationToken -> Task<'TResult>)
    (strategy: AsyncConcurrencyStrategyBase<unit>)
    (sourceStream: Stream<'TInput>)
    : AsyncPipeline<'TInput, 'TResult> =
    mapAsyncWithOptionsS AsyncPipelineOptions.defaults handleException operation strategy sourceStream

/// <summary>
///     This is <c>mapAsyncS</c> for a strategy that reads the input, such as
///     <c>queuePerGroupStrategy</c>.
/// </summary>
/// <param name="handleException">
///     Gets each exception that has no caller and that <c>ErrorsStream</c> cannot give, such as one
///     from a listener of that stream. For one end of an item, it gets three exceptions at the most.
///     A throw from it ends the process.
/// </param>
/// <param name="operation">
///     The asynchronous work for each input. Its token cancels this one item. An operation that
///     ignores the token continues to its end, and a cancellation then only stops the publication
///     of its result. The operation can start on a thread other than the thread of the send. Thus,
///     it must not depend on a synchronization context that it captured.
/// </param>
/// <param name="strategy">The control of operations that overlap.</param>
/// <param name="sourceStream">
///     The stream of inputs. After a disposal of the pipeline, the pipeline ignores each subsequent
///     send.
/// </param>
/// <returns>
///     The pipeline, with its results, its failures, the items that it tracks, and <c>Execute</c>. A
///     disposal of it stops the pipeline. Keep it. When no code holds it, or a part of the graph that
///     comes from it, the next garbage collection stops the pipeline.
/// </returns>
let mapAsyncByInputS
    (handleException: exn -> unit)
    (operation: 'TInput -> CancellationToken -> Task<'TResult>)
    (strategy: AsyncConcurrencyStrategyBase<'TInput>)
    (sourceStream: Stream<'TInput>)
    : AsyncPipeline<'TInput, 'TResult> =
    mapAsyncByInputWithOptionsS AsyncPipelineOptions.defaults handleException operation strategy sourceStream

/// <summary>
///     This is <c>mapAsyncWithProgressS</c> with options: the streams that cancel items, and the effect of a
///     disposal.
/// </summary>
/// <param name="options">
///     The cancellation streams, and the effect of a disposal on the items in progress. Change a copy
///     of <c>AsyncPipelineOptions.defaults</c>.
/// </param>
/// <param name="handleException">
///     Gets each exception that has no caller and that <c>ErrorsStream</c> cannot give, such as one
///     from a listener of that stream. For one end of an item, it gets three exceptions at the most.
///     A throw from it ends the process.
/// </param>
/// <param name="operation">
///     The asynchronous work for each input. Each call of <c>Report</c> of its second argument sends a
///     value to <c>ProgressStream</c>, in a transaction of its own. An item that ended or that a
///     cancellation stopped sends none. Its token cancels this one item. An operation that ignores the
///     token continues to its end, and a cancellation then only stops the publication
///     of its result. The operation can start on a thread other than the thread of the send. Thus,
///     it must not depend on a synchronization context that it captured.
/// </param>
/// <param name="strategy">The control of operations that overlap.</param>
/// <param name="sourceStream">
///     The stream of inputs. After a disposal of the pipeline, the pipeline ignores each subsequent
///     send.
/// </param>
/// <returns>
///     The pipeline, with its results, its failures, the items that it tracks, and <c>Execute</c>. A
///     disposal of it stops the pipeline. Keep it. When no code holds it, or a part of the graph that
///     comes from it, the next garbage collection stops the pipeline.
/// </returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mapAsyncWithProgressAndOptionsS
    (options: AsyncPipelineOptions<'TInput>)
    (handleException: exn -> unit)
    (operation: 'TInput -> IProgress<'TProgress> -> CancellationToken -> Task<'TResult>)
    (strategy: AsyncConcurrencyStrategyBase<unit>)
    (sourceStream: Stream<'TInput>)
    : AsyncPipeline<'TInput, 'TProgress, 'TResult> =
    AsyncPipelineUtility.MapAsyncWithProgressImpl<'TInput, 'TProgress, 'TResult, unit>(
        sourceStream,
        Action<exn> handleException,
        deliveryExceptionFactory,
        endNotRecordedExceptionFactory,
        Func<_, _, _, _> operation,
        strategy,
        Func<_, _>(fun (_: 'TInput) -> ()),
        (options.CancelAllStream |> toUnitInternalStream),
        (options.CancelWhereStream |> toPredicateStream),
        options.CancelOnDispose
    )

/// <summary>
///     This is <c>mapAsyncByInputWithProgressS</c> with options: the streams that cancel items, and the effect of
///     a disposal.
/// </summary>
/// <param name="options">
///     The cancellation streams, and the effect of a disposal on the items in progress. Change a copy
///     of <c>AsyncPipelineOptions.defaults</c>.
/// </param>
/// <param name="handleException">
///     Gets each exception that has no caller and that <c>ErrorsStream</c> cannot give, such as one
///     from a listener of that stream. For one end of an item, it gets three exceptions at the most.
///     A throw from it ends the process.
/// </param>
/// <param name="operation">
///     The asynchronous work for each input. Each call of <c>Report</c> of its second argument sends a
///     value to <c>ProgressStream</c>, in a transaction of its own. An item that ended or that a
///     cancellation stopped sends none. Its token cancels this one item. An operation that ignores the
///     token continues to its end, and a cancellation then only stops the publication
///     of its result. The operation can start on a thread other than the thread of the send. Thus,
///     it must not depend on a synchronization context that it captured.
/// </param>
/// <param name="strategy">The control of operations that overlap.</param>
/// <param name="sourceStream">
///     The stream of inputs. After a disposal of the pipeline, the pipeline ignores each subsequent
///     send.
/// </param>
/// <returns>
///     The pipeline, with its results, its failures, the items that it tracks, and <c>Execute</c>. A
///     disposal of it stops the pipeline. Keep it. When no code holds it, or a part of the graph that
///     comes from it, the next garbage collection stops the pipeline.
/// </returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mapAsyncByInputWithProgressAndOptionsS
    (options: AsyncPipelineOptions<'TInput>)
    (handleException: exn -> unit)
    (operation: 'TInput -> IProgress<'TProgress> -> CancellationToken -> Task<'TResult>)
    (strategy: AsyncConcurrencyStrategyBase<'TInput>)
    (sourceStream: Stream<'TInput>)
    : AsyncPipeline<'TInput, 'TProgress, 'TResult> =
    AsyncPipelineUtility.MapAsyncWithProgressImpl<'TInput, 'TProgress, 'TResult, 'TInput>(
        sourceStream,
        Action<exn> handleException,
        deliveryExceptionFactory,
        endNotRecordedExceptionFactory,
        Func<_, _, _, _> operation,
        strategy,
        Func<_, _>(fun (v: 'TInput) -> v),
        (options.CancelAllStream |> toUnitInternalStream),
        (options.CancelWhereStream |> toPredicateStream),
        options.CancelOnDispose
    )

/// <summary>
///     This is <c>mapAsyncS</c> for an operation that reports its progress. Each value that it reports
///     comes on the <c>ProgressStream</c> of the pipeline, with the input of its item.
/// </summary>
/// <param name="handleException">
///     Gets each exception that has no caller and that <c>ErrorsStream</c> cannot give, such as one
///     from a listener of that stream. For one end of an item, it gets three exceptions at the most.
///     A throw from it ends the process.
/// </param>
/// <param name="operation">
///     The asynchronous work for each input. Each call of <c>Report</c> of its second argument sends a
///     value to <c>ProgressStream</c>, in a transaction of its own. An item that ended or that a
///     cancellation stopped sends none. Its token cancels this one item. An operation that ignores the
///     token continues to its end, and a cancellation then only stops the publication
///     of its result. The operation can start on a thread other than the thread of the send. Thus,
///     it must not depend on a synchronization context that it captured.
/// </param>
/// <param name="strategy">The control of operations that overlap.</param>
/// <param name="sourceStream">
///     The stream of inputs. After a disposal of the pipeline, the pipeline ignores each subsequent
///     send.
/// </param>
/// <returns>
///     The pipeline, with its results, its failures, the items that it tracks, and <c>Execute</c>. A
///     disposal of it stops the pipeline. Keep it. When no code holds it, or a part of the graph that
///     comes from it, the next garbage collection stops the pipeline.
/// </returns>
let mapAsyncWithProgressS
    (handleException: exn -> unit)
    (operation: 'TInput -> IProgress<'TProgress> -> CancellationToken -> Task<'TResult>)
    (strategy: AsyncConcurrencyStrategyBase<unit>)
    (sourceStream: Stream<'TInput>)
    : AsyncPipeline<'TInput, 'TProgress, 'TResult> =
    mapAsyncWithProgressAndOptionsS AsyncPipelineOptions.defaults handleException operation strategy sourceStream

/// <summary>
///     This is <c>mapAsyncWithProgressS</c> for a strategy that reads the input, such as
///     <c>queuePerGroupStrategy</c>.
/// </summary>
/// <param name="handleException">
///     Gets each exception that has no caller and that <c>ErrorsStream</c> cannot give, such as one
///     from a listener of that stream. For one end of an item, it gets three exceptions at the most.
///     A throw from it ends the process.
/// </param>
/// <param name="operation">
///     The asynchronous work for each input. Each call of <c>Report</c> of its second argument sends a
///     value to <c>ProgressStream</c>, in a transaction of its own. An item that ended or that a
///     cancellation stopped sends none. Its token cancels this one item. An operation that ignores the
///     token continues to its end, and a cancellation then only stops the publication
///     of its result. The operation can start on a thread other than the thread of the send. Thus,
///     it must not depend on a synchronization context that it captured.
/// </param>
/// <param name="strategy">The control of operations that overlap.</param>
/// <param name="sourceStream">
///     The stream of inputs. After a disposal of the pipeline, the pipeline ignores each subsequent
///     send.
/// </param>
/// <returns>
///     The pipeline, with its results, its failures, the items that it tracks, and <c>Execute</c>. A
///     disposal of it stops the pipeline. Keep it. When no code holds it, or a part of the graph that
///     comes from it, the next garbage collection stops the pipeline.
/// </returns>
let mapAsyncByInputWithProgressS
    (handleException: exn -> unit)
    (operation: 'TInput -> IProgress<'TProgress> -> CancellationToken -> Task<'TResult>)
    (strategy: AsyncConcurrencyStrategyBase<'TInput>)
    (sourceStream: Stream<'TInput>)
    : AsyncPipeline<'TInput, 'TProgress, 'TResult> =
    mapAsyncByInputWithProgressAndOptionsS AsyncPipelineOptions.defaults handleException operation strategy sourceStream

/// <summary>
///     The state of an asynchronous function of a cell. <c>ValueCell</c> of an <c>AsyncCell</c> holds
///     one.
/// </summary>
// The attribute keeps the names of the cases out of code that opens this module.
[<RequireQualifiedAccess; NoComparison>]
type AsyncValue<'T> =
    /// <summary>
    ///     An operation runs for the current input. <c>lastValue</c> is the value of the last operation
    ///     that succeeded, or <c>None</c>. That operation was for a different input.
    /// </summary>
    | Loading of lastValue: 'T option
    /// <summary>The value for the current input.</summary>
    | Loaded of value: 'T
    /// <summary>The operation for the current input failed.</summary>
    | Failed of error: exn

/// <summary>
///     An asynchronous function of a cell, which <c>mapAsyncC</c> makes. Keep it, or a part of the
///     graph that comes from <c>ValueCell</c>. When no code holds one of them, the next garbage
///     collection stops it.
/// </summary>
/// <typeparam name="TResult">The type that the operation gives.</typeparam>
[<Sealed>]
type AsyncCell<'TResult> internal (valueCell: Cell<AsyncValue<'TResult>>, pipeline: IDisposable) =

    /// <summary>
    ///     The state for the current value of the input cell. It becomes <c>Loading</c> in the
    ///     transaction that changes the input. Thus, no reader finds an input together with the value
    ///     or the failure of a different input.
    /// </summary>
    member _.ValueCell = valueCell

    /// <summary>
    ///     Stops this function. It cancels the operation that runs, and starts no more operations.
    ///     <c>ValueCell</c> keeps its state. A second call does nothing.
    /// </summary>
    member _.Dispose() = pipeline.Dispose()

    interface IDisposable with
        member this.Dispose() = this.Dispose()

/// <summary>
///     This is <c>mapAsyncC</c> with the comparer that tells if two inputs are equal.
/// </summary>
/// <param name="equalityComparer">The comparer. An equal input starts no operation.</param>
/// <param name="handleException">
///     Gets each exception that has no caller and that the state cannot show, such as one from a
///     listener of the state. A throw from it ends the process.
/// </param>
/// <param name="operation">
///     The asynchronous work for one input. Its token is canceled when the input changes. The
///     operation can start on a thread other than the thread of the send. Thus, it must not depend on
///     a synchronization context that it captured.
/// </param>
/// <param name="cell">The cell of the input.</param>
/// <returns>The function, with the cell of its state. See <c>mapAsyncC</c>.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mapAsyncWithEqualityComparerC
    (equalityComparer: IEqualityComparer<'T>)
    (handleException: exn -> unit)
    (operation: 'T -> CancellationToken -> Task<'TResult>)
    (cell: Cell<'T>)
    : AsyncCell<'TResult> =
    let struct (stateCell, status) =
        AsyncCellUtility.MapAsyncToAStateImpl<'T, 'TResult, AsyncValue<'TResult>>(
            cell,
            Action<exn> handleException,
            deliveryExceptionFactory,
            endNotRecordedExceptionFactory,
            Func<_, _, _> operation,
            Func<_, _, _>(fun x y -> equalityComparer.Equals(x, y)),
            Func<_, _>(fun (last: MaybeInternal<'TResult>) ->
                AsyncValue.Loading(last.Match((fun v -> Some v), (fun () -> None)))),
            Func<_, _> AsyncValue.Loaded,
            Func<_, _> AsyncValue.Failed
        )

    new AsyncCell<'TResult>(stateCell, status)

/// <summary>
///     Runs <paramref name="operation" /> for the value of <paramref name="cell" />, and again for each
///     different value after it. It gives the state for the current value: <c>Loading</c>,
///     <c>Loaded</c>, or <c>Failed</c>.
/// </summary>
/// <remarks>
///     The state becomes <c>Loading</c> in the transaction that changes the input, and the operation
///     for the earlier input gets a cancellation. That operation publishes nothing, also where it
///     ignores the cancellation. The first operation starts after the transaction of this call. An
///     input that is equal to the one before it starts no operation, and a transaction that fails
///     starts none.
/// </remarks>
/// <param name="handleException">
///     Gets each exception that has no caller and that the state cannot show, such as one from a
///     listener of the state. A throw from it ends the process.
/// </param>
/// <param name="operation">
///     The asynchronous work for one input. Its token is canceled when the input changes. The
///     operation can start on a thread other than the thread of the send. Thus, it must not depend on
///     a synchronization context that it captured.
/// </param>
/// <param name="cell">The cell of the input.</param>
/// <returns>
///     The function, with the cell of its state. A disposal of it stops it. Keep it. When no code holds
///     it, or a part of the graph that comes from it, the next garbage collection stops it.
/// </returns>
let mapAsyncC
    (handleException: exn -> unit)
    (operation: 'T -> CancellationToken -> Task<'TResult>)
    (cell: Cell<'T>)
    : AsyncCell<'TResult> =
    mapAsyncWithEqualityComparerC EqualityComparer<'T>.Default handleException operation cell

// The C# wrapper adds the same overload for Maybe<'T>, in AsyncMapStatusExtensions. This assembly
// adds it as an optional type extension, thus it is in scope where this module is open. An
// intrinsic Execute that applies wins over this member. Thus, where 'TInput is itself an option, a
// Cell<'TInput> goes to the intrinsic overload, and this member takes a Cell<'TInput option>.
type AsyncMapStatus<'TInput, 'TResult> with

    /// <summary>
    ///     Puts the value of a cell into this pipeline only where the cell holds <c>Some</c>, and
    ///     answers with the Task of that value alone. This method reads the cell in the transaction
    ///     that puts the value in, as the <c>Execute</c> overload for a <c>Cell&lt;'TInput&gt;</c>
    ///     does.
    ///     <para>
    ///         Where the cell holds <c>Some</c> at that instant, the pipeline admits its value. The
    ///         Task then gives <c>Some</c> with the result, and it obeys the rules of
    ///         <c>Execute</c> for each other condition.
    ///     </para>
    ///     <para>
    ///         Where the cell holds <c>None</c> at that instant, the pipeline admits nothing and
    ///         the operation does not run. The Task gives <c>None</c>. This method does not wait
    ///         for the cell to hold <c>Some</c>. A cancellation never gives <c>None</c>, thus
    ///         <c>None</c> always tells that the cell held <c>None</c>.
    ///     </para>
    /// </summary>
    /// <param name="value">The cell to read.</param>
    /// <returns>
    ///     The Task of the value that the cell gives, or a Task that gives <c>None</c> where the
    ///     cell holds <c>None</c>.
    /// </returns>
    member status.Execute(value: Cell<'TInput option>) : Task<'TResult option> =
        status.Execute(value, CancellationToken.None)

    /// <summary>
    ///     This is <c>Execute</c> of a <c>Cell&lt;'TInput option&gt;</c> with a token that cancels
    ///     this one value. An operation gives its own token here. Thus, a cancellation of its item
    ///     also cancels the work that it waits for. Where a cancellation of the token comes before the
    ///     call, the pipeline admits nothing, and this gives a canceled Task.
    /// </summary>
    /// <param name="value">The cell to read.</param>
    /// <param name="token">
    ///     Cancels this one value. An item that waits does not start, and the operation of an item
    ///     that runs gets the cancellation through its own token. The pipeline never publishes the
    ///     outcome.
    /// </param>
    /// <returns>The Task of the value that the cell gives. See <c>Execute</c> with no token.</returns>
    [<MethodImpl(MethodImplOptions.NoInlining)>]
    member status.Execute(value: Cell<'TInput option>, token: CancellationToken) : Task<'TResult option> =
        if isNull value then
            nullArg (nameof value)

        if token.IsCancellationRequested then
            Task.FromCanceled<'TResult option> token
        else
            let completion =
                ExecuteCompletion<'TResult, 'TResult option>.Create(Func<_, _> Some, token)

            status.ExecuteIfSome(
                Func<_>(fun () ->
                    match value.SampleImpl() with
                    | Some v -> MaybeInternal.Some v
                    | None -> MaybeInternal<'TInput>.None),
                completion,
                Action(fun () -> completion.TrySetOutput None)
            )

            completion.Task

// The C# wrapper adds the same overload for Maybe<'T>, in AsyncListenStatusExtensions. This
// assembly adds it as an optional type extension, as it does for AsyncMapStatus above.
type AsyncListenStatus<'TInput> with

    /// <summary>
    ///     Puts the value of a cell into this pipeline only where the cell holds <c>Some</c>, and
    ///     answers with the Task of that value alone. This method reads the cell in the transaction
    ///     that puts the value in, as the <c>Execute</c> overload for a <c>Cell&lt;'TInput&gt;</c>
    ///     does.
    ///     <para>
    ///         Where the cell holds <c>Some</c> at that instant, the pipeline admits its value. The
    ///         Task then gives <c>true</c> when the handler completes, and it obeys the rules of
    ///         <c>Execute</c> for each other condition.
    ///     </para>
    ///     <para>
    ///         Where the cell holds <c>None</c> at that instant, the pipeline admits nothing and
    ///         the handler does not run. The Task gives <c>false</c>. This method does not wait for
    ///         the cell to hold <c>Some</c>. A cancellation never gives <c>false</c>, thus
    ///         <c>false</c> always tells that the cell held <c>None</c>.
    ///     </para>
    /// </summary>
    /// <param name="value">The cell to read.</param>
    /// <returns>
    ///     A Task that gives <c>true</c> when the handler of the value completes, or <c>false</c>
    ///     where the cell holds <c>None</c>.
    /// </returns>
    member status.Execute(value: Cell<'TInput option>) : Task<bool> =
        status.Execute(value, CancellationToken.None)

    /// <summary>
    ///     This is <c>Execute</c> of a <c>Cell&lt;'TInput option&gt;</c> with a token that cancels
    ///     this one value. An operation gives its own token here. Thus, a cancellation of its item
    ///     also cancels the work that it waits for. Where a cancellation of the token comes before the
    ///     call, the pipeline admits nothing, and this gives a canceled Task.
    /// </summary>
    /// <param name="value">The cell to read.</param>
    /// <param name="token">
    ///     Cancels this one value. An item that waits does not start, and the operation of an item
    ///     that runs gets the cancellation through its own token. The pipeline never publishes the
    ///     outcome.
    /// </param>
    /// <returns>The Task of the value that the cell gives. See <c>Execute</c> with no token.</returns>
    [<MethodImpl(MethodImplOptions.NoInlining)>]
    member status.Execute(value: Cell<'TInput option>, token: CancellationToken) : Task<bool> =
        if isNull value then
            nullArg (nameof value)

        status.ExecuteIfSome(
            Func<_>(fun () ->
                match value.SampleImpl() with
                | Some v -> MaybeInternal.Some v
                | None -> MaybeInternal<'TInput>.None),
            token
        )

// The C# wrapper adds the same overload for Maybe<'T>, in AsyncPipelineExtensions. This assembly adds
// it as an optional type extension, as it does for AsyncMapStatus above.
type AsyncPipeline<'TInput, 'TResult> with

    /// <summary>
    ///     Puts the value of a cell into this pipeline only where the cell holds <c>Some</c>, and
    ///     answers with the Task of that value alone. This method reads the cell in the transaction
    ///     that puts the value in.
    ///     <para>
    ///         Where the cell holds <c>Some</c> at that instant, the pipeline admits its value. The
    ///         Task then gives <c>Some</c> with the result, and it obeys the rules of
    ///         <c>Execute</c> for each other condition.
    ///     </para>
    ///     <para>
    ///         Where the cell holds <c>None</c> at that instant, the pipeline admits nothing and
    ///         the operation does not run. The Task gives <c>None</c>. This method does not wait
    ///         for the cell to hold <c>Some</c>. A cancellation never gives <c>None</c>, thus
    ///         <c>None</c> always tells that the cell held <c>None</c>.
    ///     </para>
    /// </summary>
    /// <param name="valueCell">The cell to read.</param>
    /// <returns>
    ///     The Task of the value that the cell gives, or a Task that gives <c>None</c> where the
    ///     cell holds <c>None</c>.
    /// </returns>
    member pipeline.Execute(valueCell: Cell<'TInput option>) : Task<'TResult option> =
        pipeline.Execute(valueCell, CancellationToken.None)

    /// <summary>
    ///     This is <c>Execute</c> of a <c>Cell&lt;'TInput option&gt;</c> with a token that cancels
    ///     this one value. An operation gives its own token here. Thus, a cancellation of its item
    ///     also cancels the work that it waits for. Where a cancellation of the token comes before the
    ///     call, the pipeline admits nothing, and this gives a canceled Task.
    /// </summary>
    /// <param name="valueCell">The cell to read.</param>
    /// <param name="token">
    ///     Cancels this one value. An item that waits does not start, and the operation of an item
    ///     that runs gets the cancellation through its own token. The pipeline never publishes the
    ///     outcome.
    /// </param>
    /// <returns>The Task of the value that the cell gives. See <c>Execute</c> with no token.</returns>
    [<MethodImpl(MethodImplOptions.NoInlining)>]
    member pipeline.Execute(valueCell: Cell<'TInput option>, token: CancellationToken) : Task<'TResult option> =
        if isNull valueCell then
            nullArg (nameof valueCell)

        if token.IsCancellationRequested then
            Task.FromCanceled<'TResult option> token
        else
            let completion =
                ExecuteCompletion<'TResult, 'TResult option>.Create(Func<_, _> Some, token)

            pipeline.ExecuteIfSome(
                Func<_>(fun () ->
                    match valueCell.SampleImpl() with
                    | Some v -> MaybeInternal.Some v
                    | None -> MaybeInternal<'TInput>.None),
                completion,
                Action(fun () -> completion.TrySetOutput None)
            )

            completion.Task
