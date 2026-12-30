module SodaFlow.FSharp.Async.Tests.MapAsyncTests

open System
open System.Collections.Concurrent
open System.Collections.Generic
open System.Threading
open System.Threading.Tasks
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Async
open SodaFlow.FSharp.Async
open SodaFlow.FSharp.Async.Tests.TestUtil
open SodaFlow.Tests
open TUnit.Core

// The tests below use a custom strategy that this file writes. That strategy subclasses
// AsyncConcurrencyStrategy<'TInput,'TResult,'TState> and overrides Admit, OnCompleted,
// OnCanceled, and CreateState. A previous version of this file said that F# cannot do this. That
// was incorrect, and the causes were more simple than a limit of the compiler:
//   - This project had no ProjectReference to SodaFlow.Core.Async, and had only a
//     reference through SodaFlow.FSharp.Async. The data types of a strategy, such as
//     AsyncQueuedItem and AsyncToStart, need that reference, and a reference through a second
//     project is not sufficient.
//   - AsyncToStart<'T>, AsyncOutcome<'T>, and AsyncStrategyResult<'T> were readonly structs. Each
//     struct has an implicit constructor with no parameter that no code can remove, and F# can
//     call it with a bare default or with Unchecked.defaultof. That made an incorrect instance,
//     with a null item in particular, and did not run the constructor that tests the arguments.
//     The three are sealed classes now, and that removes the hole. There is no path to a default
//     construction around `new`.
//   - The short AsyncConcurrencyStrategy classes of the F# module, which are not generic, used
//     the short `type X = inherit Y` class syntax. That syntax did not always make a constructor
//     that code out of the module can call. The three now use an explicit
//     `type X() = inherit Y()`.
//   - The data types of a strategy are public. F# refuses the construction of a protected
//     type directly in an array literal, such as `[| Ctor(...) |]`, as if that literal were a
//     closure. Also, an F# strategy cannot name a protected type in its base type.

/// Starts each item immediately, as parallelStrategy does. It operates on each 'TStrategyInput,
/// and records the value at the admission and how each item ended. Thus, a test can show that a
/// converter ran, and not only that it compiled.
type private AlwaysStartStrategy<'TStrategyInput>() =
    inherit AsyncConcurrencyStrategy<'TStrategyInput, EmptyState>()

    let admittedValues = ResizeArray<'TStrategyInput>()
    let completions = ResizeArray<string>()

    member _.AdmittedValues = admittedValues
    member _.Completions = completions

    override _.CreateState() = EmptyState

    override _.Admit
        (
            state: EmptyState,
            incoming: AsyncQueuedItem<'TStrategyInput>,
            _tracked: IReadOnlyList<AsyncTrackedItem<'TStrategyInput>>
        ) =
        lock admittedValues (fun () -> admittedValues.Add(incoming.Value))
        let toStart = AsyncToStart<'TStrategyInput>(incoming)
        AsyncStrategyStep<'TStrategyInput, EmptyState>(state, ([| toStart |] :> IReadOnlyList<_>))

    override _.OnCompleted
        (
            state: EmptyState,
            _item: AsyncQueuedItem<'TStrategyInput>,
            completion: AsyncCompletion,
            _tracked: IReadOnlyList<AsyncTrackedItem<'TStrategyInput>>
        ) =
        let mutable how = ""

        completion.MatchVoid(Action(fun () -> how <- "succeeded"), Action<exn>(fun ex -> how <- "failed:" + ex.Message))

        lock completions (fun () -> completions.Add(how))

        AsyncStrategyResult<'TStrategyInput, EmptyState>(state, true, AsyncToStart<'TStrategyInput>.None)

    override _.OnCanceled
        (
            state: EmptyState,
            canceled: IReadOnlyList<AsyncQueuedItem<'TStrategyInput>>,
            _tracked: IReadOnlyList<AsyncTrackedItem<'TStrategyInput>>
        ) =
        for _ in canceled do
            lock completions (fun () -> completions.Add("canceled"))

        AsyncStrategyStep<'TStrategyInput, EmptyState>(state, AsyncToStart<'TStrategyInput>.None)

/// A small custom strategy that uses EmptyState directly. The input type and the result type are
/// `unit`, through the short AsyncConcurrencyStrategy of the F# module, which is not generic. Each
/// value starts immediately, as parallelStrategy does, and this strategy also counts the
/// admissions.
type private CountingStrategy() =
    inherit AsyncConcurrencyStrategy()

    let mutable count = 0

    member _.AdmittedCount = count

    override _.CreateState() = EmptyState

    override _.Admit
        (state: EmptyState, incoming: AsyncQueuedItem<unit>, _tracked: IReadOnlyList<AsyncTrackedItem<unit>>)
        =
        count <- count + 1
        let toStart = AsyncToStart<unit>(incoming)
        AsyncStrategyStep<unit, EmptyState>(state, ([| toStart |] :> IReadOnlyList<_>))

    override _.OnCompleted
        (
            state: EmptyState,
            _item: AsyncQueuedItem<unit>,
            _completion: AsyncCompletion,
            _tracked: IReadOnlyList<AsyncTrackedItem<unit>>
        ) =
        AsyncStrategyResult<unit, EmptyState>(state, true, AsyncToStart<unit>.None)

    override _.OnCanceled
        (
            state: EmptyState,
            _canceled: IReadOnlyList<AsyncQueuedItem<unit>>,
            _tracked: IReadOnlyList<AsyncTrackedItem<unit>>
        ) =
        AsyncStrategyStep<unit, EmptyState>(state, AsyncToStart<unit>.None)

/// Counts the admissions in its state, through the short AsyncConcurrencyStrategy<'TState> of the
/// F# module, and records the state that each call gets. Each method returns the next state and
/// changes nothing, thus the pipeline puts the state back where a transaction fails.
type private StateCountingStrategy() =
    inherit AsyncConcurrencyStrategy<int>()

    let calls = ResizeArray<string>()

    member _.Calls = calls

    override _.CreateState() = 0

    override _.Admit(state: int, incoming: AsyncQueuedItem<unit>, _tracked: IReadOnlyList<AsyncTrackedItem<unit>>) =
        lock calls (fun () -> calls.Add(sprintf "admit:%d" state))
        let toStart = AsyncToStart<unit>(incoming)
        AsyncStrategyStep<unit, int>(state + 1, ([| toStart |] :> IReadOnlyList<_>))

    override _.OnCompleted
        (
            state: int,
            _item: AsyncQueuedItem<unit>,
            _completion: AsyncCompletion,
            _tracked: IReadOnlyList<AsyncTrackedItem<unit>>
        ) =
        lock calls (fun () -> calls.Add(sprintf "completed:%d" state))
        AsyncStrategyResult<unit, int>(state + 10, true, AsyncToStart<unit>.None)

    override _.OnCanceled
        (state: int, _canceled: IReadOnlyList<AsyncQueuedItem<unit>>, _tracked: IReadOnlyList<AsyncTrackedItem<unit>>)
        =
        lock calls (fun () -> calls.Add(sprintf "canceled:%d" state))
        AsyncStrategyStep<unit, int>(state + 100, AsyncToStart<unit>.None)

/// The state of LatestWaitingStrategy: true while an item runs, and the item that starts when the
/// running item ends.
type private LatestWaitingState =
    { Running: bool
      Waiting: AsyncQueuedItem<unit> voption }

/// Runs one item at a time and keeps one item to start next, the latest. A new value cancels the
/// item that waits and takes its place. Its state names AsyncQueuedItem in its base type and in a
/// record, as the documentation tells a strategy to do. This assembly is not a friend of
/// SodaFlow.Core.Async.
type private LatestWaitingStrategy() =
    inherit AsyncConcurrencyStrategy<LatestWaitingState>()

    override _.CreateState() =
        { Running = false; Waiting = ValueNone }

    override _.Admit
        (state: LatestWaitingState, incoming: AsyncQueuedItem<unit>, _tracked: IReadOnlyList<AsyncTrackedItem<unit>>)
        =
        if not state.Running then
            AsyncStrategyStep<unit, LatestWaitingState>(
                { state with Running = true },
                [| AsyncToStart<unit>(incoming) |]
            )
        else
            state.Waiting |> ValueOption.iter (fun waiting -> waiting.Cancel())

            AsyncStrategyStep<unit, LatestWaitingState>(
                { state with
                    Waiting = ValueSome incoming },
                AsyncToStart<unit>.None
            )

    override _.OnCompleted
        (
            state: LatestWaitingState,
            _item: AsyncQueuedItem<unit>,
            _completion: AsyncCompletion,
            _tracked: IReadOnlyList<AsyncTrackedItem<unit>>
        ) =
        match state.Waiting with
        | ValueSome waiting ->
            AsyncStrategyResult<unit, LatestWaitingState>(
                { Running = true; Waiting = ValueNone },
                true,
                [| AsyncToStart<unit>(waiting) |]
            )
        | ValueNone ->
            AsyncStrategyResult<unit, LatestWaitingState>({ state with Running = false }, true, AsyncToStart<unit>.None)

    // An item that waits and that a new value canceled is no longer in the state. Thus, a
    // cancellation changes nothing here.
    override _.OnCanceled
        (
            state: LatestWaitingState,
            _canceled: IReadOnlyList<AsyncQueuedItem<unit>>,
            _tracked: IReadOnlyList<AsyncTrackedItem<unit>>
        ) =
        AsyncStrategyStep<unit, LatestWaitingState>(state, AsyncToStart<unit>.None)

type ``MapAsync Tests``() =

    [<Test>]
    member _.``parallelStrategy starts both immediately and publishes in completion order``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<string, string>()
            let received = List<string>()
            let listener = resultsStreamSink |> listenS received.Add

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (parallelStrategy ())
                    None
                    None
                    true

            sourceStreamSink |> sendS "a"
            sourceStreamSink |> sendS "b"

            waitUntil (fun () -> op.HasStarted "a" && op.HasStarted "b")

            op.Release("b", "B")
            waitUntil (fun () -> received.Count = 1)
            op.Release("a", "A")
            waitUntil (fun () -> received.Count = 2)

            do! Expect.Sequence([ "B"; "A" ], received)

            status.Dispose()
            listener |> unlistenL
        }

    [<Test>]
    member _.``a custom strategy that keeps an item in its state starts it later``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<string, string>()
            let received = List<string>()
            let listener = resultsStreamSink |> listenS received.Add

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (LatestWaitingStrategy())
                    None
                    None
                    true

            sourceStreamSink |> sendS "a"
            waitUntil (fun () -> op.HasStarted "a")

            // b waits in the state, and c takes its place.
            sourceStreamSink |> sendS "b"
            sourceStreamSink |> sendS "c"

            op.Release("a", "A")
            waitUntil (fun () -> op.HasStarted "c")
            op.Release("c", "C")

            waitUntil (fun () -> received.Count = 2)
            do! Expect.Sequence([ "A"; "C" ], received)
            do! Expect.False(op.HasStarted "b")

            status.Dispose()
            listener |> unlistenL
        }

    [<Test>]
    member _.``parallelWithLimitStrategy 2 starts the third send when one of the first two ends``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<string, string>()
            let received = List<string>()
            let listener = resultsStreamSink |> listenS received.Add

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (parallelWithLimitStrategy 2)
                    None
                    None
                    true

            sourceStreamSink |> sendS "a"
            sourceStreamSink |> sendS "b"
            sourceStreamSink |> sendS "c"

            waitUntil (fun () -> op.HasStarted "a" && op.HasStarted "b")
            do! Expect.False(op.HasStarted "c")

            op.Release("b", "B")
            waitUntil (fun () -> op.HasStarted "c")
            op.Release("c", "C")
            waitUntil (fun () -> received.Count = 2)
            op.Release("a", "A")

            waitUntil (fun () -> received.Count = 3)
            do! Expect.Sequence([ "B"; "C"; "A" ], received)

            status.Dispose()
            listener |> unlistenL
        }

    [<Test>]
    member _.``parallelWithLimitStrategy 0 throws``() =
        task { do! Expect.Throws<ArgumentOutOfRangeException>(fun () -> parallelWithLimitStrategy 0 |> ignore) }

    [<Test>]
    member _.``dropWhileRunningStrategy cancels a send while one runs and never starts it``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<string, string>()
            let received = List<string>()
            let listener = resultsStreamSink |> listenS received.Add

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (dropWhileRunningStrategy ())
                    None
                    None
                    true

            sourceStreamSink |> sendS "a"
            waitUntil (fun () -> op.HasStarted "a")

            let dropped = status.Execute "b"
            do! Expect.True(dropped.IsCanceled)

            op.Release("a", "A")
            waitUntil (fun () -> received.Count = 1)

            do! Expect.False(op.HasStarted "b")
            do! Expect.Sequence([ "A" ], received)

            status.Dispose()
            listener |> unlistenL
        }

    [<Test>]
    member _.``queueLatestStrategy replaces the send that waits with a newer send``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<string, string>()
            let received = List<string>()
            let listener = resultsStreamSink |> listenS received.Add

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (queueLatestStrategy ())
                    None
                    None
                    true

            sourceStreamSink |> sendS "a"
            waitUntil (fun () -> op.HasStarted "a")

            let replaced = status.Execute "b"
            sourceStreamSink |> sendS "c"
            do! Expect.True(replaced.IsCanceled)

            op.Release("a", "A")
            waitUntil (fun () -> op.HasStarted "c")
            op.Release("c", "C")
            waitUntil (fun () -> received.Count = 2)

            do! Expect.False(op.HasStarted "b")
            do! Expect.Sequence([ "A"; "C" ], received)

            status.Dispose()
            listener |> unlistenL
        }

    [<Test>]
    member _.``queueStrategy runs one at a time in FIFO order``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<string, string>()
            let received = List<string>()
            let listener = resultsStreamSink |> listenS received.Add

            let status =
                sourceStreamSink
                |> mapAsync resultsStreamSink errorsStreamSink unexpected op.Operation (queueStrategy ()) None None true

            sourceStreamSink |> sendS "a"
            sourceStreamSink |> sendS "b"

            waitUntil (fun () -> op.HasStarted "a")
            do! Expect.False(op.HasStarted "b")

            op.Release("a", "A")
            waitUntil (fun () -> op.HasStarted "b")
            op.Release("b", "B")

            waitUntil (fun () -> received.Count = 2)
            do! Expect.Sequence([ "A"; "B" ], received)

            status.Dispose()
            listener |> unlistenL
        }

    // The operation of each item behind item 0 completes synchronously. The release of item 0 then
    // starts, ends, and flushes each item on the thread of the release. Before, each item did that in
    // a call from the item before it, and the stack overflowed at fewer than 1,000 items.
    [<Test>]
    member _.``queueStrategy delivers 10,000 synchronous results in order without a stack overflow``() =
        task {
            let count = 10_000
            let sourceStreamSink = sinkS<int>()
            let resultsStreamSink = sinkS<int>()
            let errorsStreamSink = sinkS<exn>()
            let gate = TaskCompletionSource<bool>()
            let received = List<int>()
            let listener = resultsStreamSink |> listenS received.Add

            let operation (v: int) (factory: ResultFactory<int>) (_: CancellationToken) =
                if v = 0 then
                    task {
                        let! _ = gate.Task.ConfigureAwait(false)
                        return factory.FromValue v
                    }
                else
                    Task.FromResult(factory.FromValue v)

            let status =
                sourceStreamSink
                |> mapAsync resultsStreamSink errorsStreamSink unexpected operation (queueStrategy ()) None None true

            for i in 0..count do
                sourceStreamSink |> sendS i

            let release = Thread(fun () -> gate.SetResult true)
            release.Start()

            // The limit only stops a hang. Under the load of a full test run, the work itself can
            // take more than 30 s.
            do! Expect.True(release.Join(TimeSpan.FromMinutes 5.0))
            do! Expect.Sequence([ 0..count ], received)
            do! Expect.Equal(0, (status.ItemsCell |> sampleC).Count)

            status.Dispose()
            listener |> unlistenL
        }

    [<Test>]
    member _.``switchLatestStrategy never publishes a superseded run``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<string, string>()
            let received = List<string>()
            let listener = resultsStreamSink |> listenS received.Add

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (switchLatestStrategy ())
                    None
                    None
                    true

            sourceStreamSink |> sendS "a"
            waitUntil (fun () -> op.HasStarted "a")
            sourceStreamSink |> sendS "b"
            waitUntil (fun () -> op.HasStarted "b")

            op.Release("a", "A")
            op.Release("b", "B")
            waitUntil (fun () -> received.Count = 1)

            Thread.Sleep(100)
            do! Expect.Sequence([ "B" ], received)

            status.Dispose()
            listener |> unlistenL
        }

    /// switchLatestStrategy cancels the run in flight for each new value, and records the new value
    /// as its current run. A transaction that fails must do neither. The two maps put the listener
    /// that throws after the listener of the pipeline on the stream.
    [<Test>]
    member _.``a send that fails keeps the run in flight of switchLatestStrategy and its result``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<string, string>()
            let received = List<string>()
            let listener = resultsStreamSink |> listenS received.Add

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (switchLatestStrategy ())
                    None
                    None
                    true

            sourceStreamSink |> sendS "a"
            waitUntil (fun () -> op.HasStarted "a")

            let throwerListener =
                sourceStreamSink
                |> Stream.map id
                |> Stream.map id
                |> listenS (fun (_: string) -> raise (InvalidOperationException "The test fails this transaction."))

            do! Expect.Throws<InvalidOperationException>(fun () -> sourceStreamSink |> sendS "b")

            throwerListener |> unlistenL

            do! Expect.False(op.HasStarted "b")

            op.Release("a", "A")
            waitUntil (fun () -> (status.ItemsCell |> sampleC).Count = 0)

            do! Expect.Sequence([ "A" ], received)

            status.Dispose()
            listener |> unlistenL
        }

    /// A strategy returns its next state, and the pipeline keeps it. A transaction that fails
    /// discards the state that its call returned, thus the next call gets the state from before.
    [<Test>]
    member _.``a custom strategy gets its state back after an admission that fails``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<string, string>()
            let strategy = StateCountingStrategy()

            let status =
                sourceStreamSink
                |> mapAsync resultsStreamSink errorsStreamSink unexpected op.Operation strategy None None true

            sourceStreamSink |> sendS "a"
            waitUntil (fun () -> op.HasStarted "a")

            let throwerListener =
                sourceStreamSink
                |> Stream.map id
                |> Stream.map id
                |> listenS (fun (_: string) -> raise (InvalidOperationException "The test fails this transaction."))

            do! Expect.Throws<InvalidOperationException>(fun () -> sourceStreamSink |> sendS "b")

            throwerListener |> unlistenL

            sourceStreamSink |> sendS "c"
            waitUntil (fun () -> op.HasStarted "c")

            do! Expect.Sequence([ "admit:0"; "admit:1"; "admit:1" ], strategy.Calls)

            status.Dispose()
        }

    [<Test>]
    member _.``queuePerGroupStrategy lets different groups run concurrently but serializes within a group``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<string, string>()
            let received = List<string>()
            let listener = resultsStreamSink |> listenS received.Add

            let getGroup (v: string) = v.Split('-').[0]
            let strategy = queuePerGroupStrategy getGroup

            let status =
                sourceStreamSink
                |> mapAsyncWithInputConverter
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    strategy
                    id
                    None
                    None
                    true

            sourceStreamSink |> sendS "g1-a"
            sourceStreamSink |> sendS "g1-b"
            sourceStreamSink |> sendS "g2-a"

            waitUntil (fun () -> op.HasStarted "g1-a" && op.HasStarted "g2-a")
            do! Expect.False(op.HasStarted "g1-b")

            op.Release("g1-a", "A1")
            waitUntil (fun () -> op.HasStarted "g1-b")

            op.Release("g1-b", "B1")
            op.Release("g2-a", "A2")
            waitUntil (fun () -> received.Count = 3)

            do! Expect.SameItems([ "A1"; "B1"; "A2" ], received)

            status.Dispose()
            listener |> unlistenL
        }

    [<Test>]
    member _.``queuePerGroupStrategyWithComparer uses the supplied comparer for group keys``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<string, string>()
            let received = List<string>()
            let listener = resultsStreamSink |> listenS received.Add

            // The group comparer is not sensitive to a capital letter, thus "A-1" and "a-2" have
            // one group.
            let getGroup (v: string) = v.Split('-').[0]

            let strategy =
                queuePerGroupStrategyWithComparer StringComparer.OrdinalIgnoreCase getGroup

            let status =
                sourceStreamSink
                |> mapAsyncWithInputConverter
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    strategy
                    id
                    None
                    None
                    true

            sourceStreamSink |> sendS "A-1"
            sourceStreamSink |> sendS "a-2"

            waitUntil (fun () -> op.HasStarted "A-1")
            do! Expect.False(op.HasStarted "a-2", "a-2 shares a group with A-1 under a case-insensitive comparer.")

            op.Release("A-1", "R1")
            waitUntil (fun () -> op.HasStarted "a-2")
            op.Release("a-2", "R2")

            waitUntil (fun () -> received.Count = 2)
            do! Expect.SameItems([ "R1"; "R2" ], received)

            status.Dispose()
            listener |> unlistenL
        }

    [<Test>]
    member _.``a custom strategy using EmptyState works``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<unit>()
            let errorsStreamSink = sinkS<exn>()
            let received = List<unit>()
            let listener = resultsStreamSink |> listenS received.Add
            let strategy = CountingStrategy()

            let operation (_: string) (resultFactory: ResultFactory<unit>) (_: CancellationToken) =
                Task.FromResult(resultFactory.FromValue(()))

            let status =
                sourceStreamSink
                |> mapAsync resultsStreamSink errorsStreamSink unexpected operation strategy None None true

            sourceStreamSink |> sendS "a"
            sourceStreamSink |> sendS "b"

            waitUntil (fun () -> received.Count = 2)
            do! Expect.Equal(2, strategy.AdmittedCount)

            status.Dispose()
            listener |> unlistenL
        }

    [<Test>]
    member _.``cancelAll cancels every tracked operation``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let cancelAllStreamSink = sinkS<unit>()
            let op = ControlledOperation<string, string>()
            let received = List<string>()
            let listener = resultsStreamSink |> listenS received.Add

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (parallelStrategy ())
                    (Some cancelAllStreamSink)
                    None
                    true

            sourceStreamSink |> sendS "a"
            sourceStreamSink |> sendS "b"
            waitUntil (fun () -> op.HasStarted "a" && op.HasStarted "b")

            cancelAllStreamSink |> sendS ()
            waitUntil (fun () -> op.IsCanceled "a" && op.IsCanceled "b")
            waitUntil (fun () -> status.Items |> sampleC |> Seq.isEmpty)

            do! Expect.Equal(0, received.Count, "A canceled outcome must never be published.")

            status.Dispose()
            listener |> unlistenL
        }

    /// A cancellation is an effect out of the graph, and a transaction that fails must not make it.
    /// The two maps put the listener that throws after the listener of the pipeline on the stream.
    /// Thus, the pipeline gets the cancellation before the throw.
    [<Test>]
    member _.``cancelAll in a transaction that fails cancels no operation``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let cancelAllStreamSink = sinkS<unit>()
            let op = ControlledOperation<string, string>()
            let received = List<string>()
            let listener = resultsStreamSink |> listenS received.Add

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (parallelStrategy ())
                    (Some cancelAllStreamSink)
                    None
                    true

            let throwerListener =
                cancelAllStreamSink
                |> Stream.map id
                |> Stream.map id
                |> listenS (fun () -> raise (InvalidOperationException "The test fails this transaction."))

            sourceStreamSink |> sendS "a"
            waitUntil (fun () -> op.HasStarted "a")

            do! Expect.Throws<InvalidOperationException>(fun () -> cancelAllStreamSink |> sendS ())

            op.Release("a", "A")
            waitUntil (fun () -> received.Count = 1)

            do! Expect.Sequence([ "A" ], received)

            status.Dispose()
            throwerListener |> unlistenL
            listener |> unlistenL
        }

    /// The operation returns in a transaction, thus its flush waits for the release of the lock. The
    /// same transaction then sends cancelAllStreamSink. Thus, the cancel commits after the end of the
    /// operation and before its flush. The operation ignores its token, and the cancel must hold its
    /// result.
    [<Test>]
    member _.``a cancelAll that commits before the flush of an operation that returned publishes nothing``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let cancelAllStreamSink = sinkS<unit>()
            let gate = TaskCompletionSource<string>()
            let received = ConcurrentQueue<string>()
            let listener = resultsStreamSink |> listenS received.Enqueue

            let operation (_: string) (factory: ResultFactory<string>) (_: CancellationToken) =
                task {
                    let! value = gate.Task.ConfigureAwait(false)
                    return factory.FromValue value
                }

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    operation
                    (parallelStrategy ())
                    (Some cancelAllStreamSink)
                    None
                    true

            let executed = status.Execute "a"

            runT (fun () ->
                // The continuation of the operation runs here, inline.
                gate.SetResult "A"
                cancelAllStreamSink |> sendS ())

            do! Expect.True(received.IsEmpty, "A canceled outcome must never be published.")
            do! Expect.True(executed.IsCanceled)
            do! Expect.Equal(0, (status.ItemsCell |> sampleC).Count)

            status.Dispose()
            listener |> unlistenL
        }

    [<Test>]
    member _.``cancelMatching cancels only tracked operations for matching input values``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let cancelMatchingStreamSink = sinkS<IReadOnlyCollection<string>>()
            let op = ControlledOperation<string, string>()
            let received = List<string>()
            let listener = resultsStreamSink |> listenS received.Add

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (parallelStrategy ())
                    None
                    (Some cancelMatchingStreamSink)
                    true

            sourceStreamSink |> sendS "a"
            sourceStreamSink |> sendS "b"
            waitUntil (fun () -> op.HasStarted "a" && op.HasStarted "b")

            cancelMatchingStreamSink |> sendS ([| "a" |] :> IReadOnlyCollection<string>)

            op.Release("b", "B")
            waitUntil (fun () -> received.Count = 1)

            Thread.Sleep(100)
            do! Expect.Sequence([ "B" ], received)

            status.Dispose()
            listener |> unlistenL
        }

    // A comparer that ignores case finds "b" equal to the input "B", and the send cancels that item.
    [<Test>]
    member _.``cancelMatching with a comparer cancels the inputs that the comparer finds equal``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let cancelMatchingStreamSink = sinkS<IReadOnlyCollection<string>>()
            let op = ControlledOperation<string, string>()
            let received = List<string>()
            let listener = resultsStreamSink |> listenS received.Add

            let status =
                sourceStreamSink
                |> mapAsyncWithCancelMatchingComparer
                    StringComparer.OrdinalIgnoreCase
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (parallelStrategy ())
                    None
                    (Some cancelMatchingStreamSink)
                    true

            sourceStreamSink |> sendS "a"
            sourceStreamSink |> sendS "B"
            waitUntil (fun () -> op.HasStarted "a" && op.HasStarted "B")

            cancelMatchingStreamSink |> sendS ([| "b" |] :> IReadOnlyCollection<string>)
            waitUntil (fun () -> status.ItemsCell |> sampleC |> Seq.exists (fun item -> item.Value = "B") |> not)

            op.Release("a", "A")
            op.Release("B", "B")
            waitUntil (fun () -> status.ItemsCell |> sampleC |> Seq.isEmpty)
            do! Expect.Sequence([ "A" ], received)

            status.Dispose()
            listener |> unlistenL
        }

    [<Test>]
    member _.``cancelOnDispose true cancels an in-flight item``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<string, string>()
            let received = List<string>()
            let listener = resultsStreamSink |> listenS received.Add

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (parallelStrategy ())
                    None
                    None
                    true

            sourceStreamSink |> sendS "a"
            waitUntil (fun () -> op.HasStarted "a")

            status.Dispose()
            waitUntil (fun () -> op.IsCanceled "a")

            do! Expect.Equal(0, received.Count)

            listener |> unlistenL
        }

    [<Test>]
    member _.``cancelOnDispose false lets an in-flight item finish and publish``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<string, string>()
            let received = List<string>()
            let listener = resultsStreamSink |> listenS received.Add

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (parallelStrategy ())
                    None
                    None
                    false

            sourceStreamSink |> sendS "a"
            waitUntil (fun () -> op.HasStarted "a")

            status.Dispose()
            op.Release("a", "A")

            waitUntil (fun () -> received.Count = 1)
            do! Expect.Sequence([ "A" ], received)

            listener |> unlistenL
        }

    [<Test>]
    member _.``a failed operation publishes to errors``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let thrown = InvalidOperationException("boom")
            let received = List<exn>()
            let listener = errorsStreamSink |> listenS received.Add

            let operation (_: string) (_: ResultFactory<string>) (_: CancellationToken) : Task<MapAsyncResult<string>> =
                Task.FromException<MapAsyncResult<string>>(thrown)

            let status =
                sourceStreamSink
                |> mapAsync resultsStreamSink errorsStreamSink unexpected operation (parallelStrategy ()) None None true

            sourceStreamSink |> sendS "hello"
            waitUntil (fun () -> received.Count = 1)
            do! Expect.Same(thrown, received[0])

            status.Dispose()
            listener |> unlistenL
        }

    [<Test>]
    member _.``ItemsCell and IsRunningCell reflect queued and running status``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<string, string>()

            let status =
                sourceStreamSink
                |> mapAsync resultsStreamSink errorsStreamSink unexpected op.Operation (queueStrategy ()) None None true

            do! Expect.False(status.IsRunningCell |> sampleC)
            do! Expect.Equal(0, (status.ItemsCell |> sampleC).Count)

            sourceStreamSink |> sendS "a"
            sourceStreamSink |> sendS "b"
            waitUntil (fun () -> op.HasStarted "a")
            waitUntil (fun () -> status.IsRunningCell |> sampleC)

            let items = status.ItemsCell |> sampleC
            do! Expect.Equal(2, items.Count)

            op.Release("a", "A")
            waitUntil (fun () -> op.HasStarted "b")
            op.Release("b", "B")

            waitUntil (fun () -> (status.ItemsCell |> sampleC).Count = 0)
            do! Expect.False(status.IsRunningCell |> sampleC)

            status.Dispose()
        }

    [<Test>]
    member _.``Execute gives the result of one value and obeys the strategy``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<string, string>()

            let status =
                sourceStreamSink
                |> mapAsync resultsStreamSink errorsStreamSink unexpected op.Operation (queueStrategy ()) None None true

            let first = status.Execute "a"
            waitUntil (fun () -> op.HasStarted "a")

            let second = status.Execute "b"
            Thread.Sleep 100

            // queueStrategy holds the second value while the first one runs.
            do! Expect.False(op.HasStarted "b")

            op.Release("a", "A")
            waitUntil (fun () -> op.HasStarted "b")
            op.Release("b", "B")

            let! firstResult = first
            let! secondResult = second

            do! Expect.Equal("A", firstResult)
            do! Expect.Equal("B", secondResult)

            status.Dispose()
        }

    [<Test>]
    member _.``Execute cancels its task when a cancellation stops the value``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let cancelAllStreamSink = sinkS<unit>()
            let op = ControlledOperation<string, string>()

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (parallelStrategy ())
                    (Some cancelAllStreamSink)
                    None
                    true

            let task = status.Execute "a"
            waitUntil (fun () -> op.HasStarted "a")

            cancelAllStreamSink |> sendS ()
            waitUntil (fun () -> task.IsCompleted)

            do! Expect.True(task.IsCanceled)

            status.Dispose()
        }

    [<Test>]
    member _.``Execute reads a cell in the transaction of the send``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let inputCellSink = sinkC "a"
            let op = ControlledOperation<string, string>()

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (parallelStrategy ())
                    None
                    None
                    true

            // The call that the documentation gives for F#, with no parentheses.
            let task = status.Execute inputCellSink

            waitUntil (fun () -> op.HasStarted "a")

            // A new value of the cell does not go to the item that runs.
            inputCellSink |> sendC "b"
            Thread.Sleep 100
            do! Expect.False(op.HasStarted "b")

            op.Release("a", "A")
            let! result = task
            do! Expect.Equal("A", result)

            status.Dispose()
        }

    [<Test>]
    member _.``Execute with an option cell gives Some with the result where the cell holds Some``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let inputCellSink = sinkC (Some "a")
            let op = ControlledOperation<string, string>()

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (parallelStrategy ())
                    None
                    None
                    true

            let task = status.Execute inputCellSink

            waitUntil (fun () -> op.HasStarted "a")
            op.Release("a", "A")

            let! result = task
            do! Expect.Equal(Some "A", result)

            status.Dispose()
        }

    [<Test>]
    member _.``Execute with an option cell gives None and admits nothing where the cell holds None``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let inputCellSink = sinkC (None: string option)
            let started = ConcurrentQueue<string>()

            let operation (v: string) (factory: ResultFactory<string>) (_: CancellationToken) =
                started.Enqueue v
                Task.FromResult(factory.FromValue(v.ToUpperInvariant()))

            let status =
                sourceStreamSink
                |> mapAsync resultsStreamSink errorsStreamSink unexpected operation (parallelStrategy ()) None None true

            let task = status.Execute inputCellSink
            waitUntil (fun () -> task.IsCompleted)

            do! Expect.Equal(TaskStatus.RanToCompletion, task.Status)
            do! Expect.Equal(None, task.Result)
            do! Expect.True(started.IsEmpty, "A cell that holds None puts no value into the pipeline.")
            do! Expect.Equal(0, (status.ItemsCell |> sampleC).Count)

            status.Dispose()
        }

    [<Test>]
    member _.``Execute with an option cell reads the cell in the transaction of the send``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let inputCellSink = sinkC (None: string option)
            let op = ControlledOperation<string, string>()

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (parallelStrategy ())
                    None
                    None
                    true

            // A sample in this transaction gives None. The call defers, thus the read is in a new
            // transaction, where the cell holds Some.
            let task =
                runT (fun () ->
                    inputCellSink |> sendC (Some "b")
                    status.Execute inputCellSink)

            waitUntil (fun () -> op.HasStarted "b")
            op.Release("b", "B")

            let! result = task
            do! Expect.Equal(Some "B", result, "The read is in the transaction of the send.")

            status.Dispose()
        }

    [<Test>]
    member _.``Execute with an option cell tests for None in the transaction of the send``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let inputCellSink = sinkC (Some "a")
            let op = ControlledOperation<string, string>()

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (parallelStrategy ())
                    None
                    None
                    true

            // A sample in this transaction gives Some, but the cell holds None in the transaction of
            // the send. Thus, a test at the call admits "a", and a test at the send admits nothing.
            let task =
                runT (fun () ->
                    inputCellSink |> sendC None
                    status.Execute inputCellSink)

            // A wait with a time limit, because a test at the call admits "a", and no code releases
            // it. A bare await then waits permanently and does not fail.
            waitUntil (fun () -> task.IsCompleted)

            let! result = task
            do! Expect.Equal(None, result)
            do! Expect.False(op.HasStarted "a", "The test for None is in the transaction of the send.")

            status.Dispose()
        }

    [<Test>]
    member _.``Execute with an option cell is canceled and does not give None by a cancellation``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let cancelAllStreamSink = sinkS<unit>()
            let inputCellSink = sinkC (Some "a")
            let op = ControlledOperation<string, string>()

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (parallelStrategy ())
                    (Some cancelAllStreamSink)
                    None
                    true

            let task = status.Execute inputCellSink
            waitUntil (fun () -> op.HasStarted "a")

            cancelAllStreamSink |> sendS ()
            waitUntil (fun () -> task.IsCompleted)

            do! Expect.True(task.IsCanceled)

            status.Dispose()
        }

    [<Test>]
    member _.``Execute with an option cell carries the exception of the operation``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let inputCellSink = sinkC (Some "a")
            let op = ControlledOperation<string, string>()
            let thrown = InvalidOperationException "boom"

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (parallelStrategy ())
                    None
                    None
                    true

            let task = status.Execute inputCellSink
            waitUntil (fun () -> op.HasStarted "a")

            op.Fail("a", thrown)
            waitUntil (fun () -> task.IsCompleted)

            // ControlledOperation reads t.Result in a continuation, thus the operation itself throws
            // an AggregateException that contains `thrown`. The pipeline gives that exception
            // unchanged, and GetBaseException finds `thrown` in it.
            do! Expect.True(task.IsFaulted)
            do! Expect.Same(thrown, task.Exception.GetBaseException())

            status.Dispose()
        }

    [<Test>]
    member _.``Execute with an option cell throws for a null cell``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<string, string>()

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unexpected
                    op.Operation
                    (parallelStrategy ())
                    None
                    None
                    true

            do!
                Expect.Throws<ArgumentNullException>(
                    (fun () -> status.Execute(null: Cell<string option>) |> ignore),
                    "A null cell has no value to read."
                )

            status.Dispose()
        }

    [<Test>]
    member _.``Execute where the input type is an option takes a nested option cell``() =
        task {
            let sourceStreamSink = sinkS<string option>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()

            let operation (v: string option) (factory: ResultFactory<string>) (_: CancellationToken) =
                Task.FromResult(factory.FromValue(defaultArg v "none"))

            let status =
                sourceStreamSink
                |> mapAsync resultsStreamSink errorsStreamSink unexpected operation (parallelStrategy ()) None None true

            // A Cell<'TInput> goes to the intrinsic overload, which admits None as a value.
            let plain = status.Execute(sinkC (None: string option))

            // A Cell<'TInput option> goes to the overload for an option. Some None admits the value
            // None, and None admits nothing.
            let someNone = status.Execute(sinkC (Some(None: string option)))
            let none = status.Execute(sinkC (None: string option option))

            waitUntil (fun () -> plain.IsCompleted && someNone.IsCompleted && none.IsCompleted)

            do! Expect.Equal("none", plain.Result)
            do! Expect.Equal(Some "none", someNone.Result)
            do! Expect.Equal(None, none.Result)

            status.Dispose()
        }

    [<Test>]
    member _.``a listener that stops a result gives a MapAsyncDeliveryException with no undelivered error``() =
        task {
            let sourceStreamSink = sinkS<int>()
            let resultsStreamSink = sinkS<int>()
            let errorsStreamSink = sinkS<exn>()
            let listenerError = InvalidOperationException("results listener")
            let failures = List<exn>()

            let resultsListener =
                resultsStreamSink |> listenS (fun (_: int) -> raise listenerError)

            let errorsListener = errorsStreamSink |> listenS failures.Add

            let operation (v: int) (factory: ResultFactory<int>) (_: CancellationToken) =
                Task.FromResult(factory.FromValue v)

            let status =
                sourceStreamSink
                |> mapAsync resultsStreamSink errorsStreamSink unexpected operation (parallelStrategy ()) None None true

            sourceStreamSink |> sendS 1
            waitUntil (fun () -> failures.Count = 1)

            match failures[0] with
            | :? MapAsyncDeliveryException as report ->
                do! Expect.Same(listenerError, report.InnerException)
                do! Expect.Equal(None, report.UndeliveredError)
            | other -> failwith $"The errors got {other.GetType()}, and not MapAsyncDeliveryException."

            status.Dispose()
            resultsListener |> unlistenL
            errorsListener |> unlistenL
        }

    // A listener on ItemsCell throws while the item leaves ItemsCell. Thus, the two transactions of the end fail,
    // and the item stays in ItemsCell.
    [<Test>]
    member _.``Execute fails with a MapAsyncEndNotRecordedException when both transactions of the end fail``() =
        task {
            let sourceStreamSink = sinkS<int>()
            let resultsStreamSink = sinkS<int>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<int, int>()
            let reported = ConcurrentQueue<exn>()
            let unhandled = ConcurrentQueue<exn>()
            let mutable failing = false

            let status =
                sourceStreamSink
                |> mapAsync
                    resultsStreamSink
                    errorsStreamSink
                    unhandled.Enqueue
                    op.Operation
                    (queueStrategy ())
                    None
                    None
                    true

            let errorsListener = errorsStreamSink |> listenS reported.Enqueue

            let itemsListener =
                status.ItemsCell
                |> updatesC
                |> listenS (fun items ->
                    if Volatile.Read(&failing) && items.Count = 0 then
                        raise (InvalidOperationException("items listener")))

            let executed = status.Execute 1
            waitUntil (fun () -> op.HasStarted 1)

            Volatile.Write(&failing, true)
            op.Release(1, 10)

            // The pipeline fails the task before it sends the report to the errors.
            waitUntil (fun () -> executed.IsCompleted && not reported.IsEmpty)

            match executed.Exception.InnerException with
            | :? MapAsyncEndNotRecordedException as notRecorded ->
                do! Expect.Same(Seq.exactlyOne reported, notRecorded.Report)
                do! Expect.Same(notRecorded.Report, notRecorded.InnerException)
            | other -> failwith $"The task got {other.GetType()}, and not MapAsyncEndNotRecordedException."

            do! Expect.Equal(1, (status.ItemsCell |> sampleC).Count)

            Volatile.Write(&failing, false)
            status.Dispose()
            errorsListener |> unlistenL
            itemsListener |> unlistenL
        }

    [<Test>]
    member _.``a listener that stops an error gives that error as Some in the report``() =
        task {
            let sourceStreamSink = sinkS<int>()
            let resultsStreamSink = sinkS<int>()
            let errorsStreamSink = sinkS<exn>()
            let operationError = InvalidOperationException("operation")
            let listenerError = InvalidOperationException("errors listener")
            let reported = List<exn>()

            let listener =
                errorsStreamSink
                |> listenS (fun error ->
                    if obj.ReferenceEquals(error, operationError) then
                        raise listenerError

                    reported.Add error)

            let operation (_: int) (_: ResultFactory<int>) (_: CancellationToken) =
                Task.FromException<MapAsyncResult<int>>(operationError)

            let status =
                sourceStreamSink
                |> mapAsync resultsStreamSink errorsStreamSink unexpected operation (parallelStrategy ()) None None true

            sourceStreamSink |> sendS 1
            waitUntil (fun () -> reported.Count = 1)

            match reported[0] with
            | :? MapAsyncDeliveryException as report ->
                do! Expect.Same(listenerError, report.InnerException)
                do! Expect.Equal(Some(operationError :> exn), report.UndeliveredError)
            | other -> failwith $"The errors got {other.GetType()}, and not MapAsyncDeliveryException."

            status.Dispose()
            listener |> unlistenL
        }
