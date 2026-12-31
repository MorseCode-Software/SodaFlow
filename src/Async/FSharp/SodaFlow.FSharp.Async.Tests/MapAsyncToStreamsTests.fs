module SodaFlow.FSharp.Async.Tests.MapAsyncToStreamsTests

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

/// An operation whose end a test controls, as ControlledOperation, with the shape of the functions
/// that give streams.
type private ControlledTask<'TInput, 'TResult when 'TInput: equality and 'TInput: not null>() =
    let gates = ConcurrentDictionary<'TInput, TaskCompletionSource<'TResult>>()
    let started = ConcurrentDictionary<'TInput, bool>()

    let gateFor input =
        gates.GetOrAdd(input, fun _ -> TaskCompletionSource<'TResult>())

    member _.HasStarted(input: 'TInput) = started.ContainsKey input
    member _.IsCanceled(input: 'TInput) = (gateFor input).Task.IsCanceled

    member _.Release(input: 'TInput, result: 'TResult) =
        (gateFor input).TrySetResult result |> ignore

    member _.Fail(input: 'TInput, error: exn) =
        (gateFor input).TrySetException error |> ignore

    member _.Run (input: 'TInput) (token: CancellationToken) : Task<'TResult> =
        started[input] <- true
        let gate = gateFor input
        token.Register(fun () -> gate.TrySetCanceled token |> ignore) |> ignore
        gate.Task

let private count (pipeline: AsyncPipeline<_, _>) = (pipeline.ItemsCell |> sampleC).Count

type MapAsyncToStreamsTests() =

    [<Test>]
    member _.``mapAsyncS gives the results and a failure with its input``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let op = ControlledTask<string, int>()

            use pipeline = sourceStreamSink |> mapAsyncS unexpected op.Run (parallelStrategy ())

            let results = List<int>()
            let failures = List<AsyncFailure<string>>()
            use _resultsListener = pipeline.ResultsStream |> listenS results.Add
            use _failuresListener = pipeline.ErrorsStream |> listenS failures.Add

            let disk = InvalidOperationException "disk"
            sourceStreamSink |> sendS "a"
            sourceStreamSink |> sendS "b"
            op.Fail("a", disk)
            waitUntil (fun () -> failures.Count = 1)
            op.Release("b", 2)
            waitUntil (fun () -> results.Count = 1)

            do! Expect.Sequence([ 2 ], results)
            do! Expect.Equal("a", failures[0].Input)
            do! Expect.Same(disk, failures[0].Exception)
        }

    [<Test>]
    member _.``IsRunningCell fires only when its value changes``() =
        task {
            let sourceStreamSink = sinkS<int>()
            let op = ControlledTask<int, int>()
            use pipeline = sourceStreamSink |> mapAsyncS unexpected op.Run (queueStrategy ())
            let running = List<bool>()
            use _listener = pipeline.IsRunningCell |> listenC running.Add

            for i in 1..3 do
                sourceStreamSink |> sendS i

            for i in 1..3 do
                op.Release(i, i)

            waitUntil (fun () -> count pipeline = 0)
            do! Expect.Sequence([ false; true; false ], running)
        }

    // The key of the group is the first letter.
    [<Test>]
    member _.``mapAsyncByInputS takes a strategy that reads the input``() =
        task {
            let sourceStreamSink = sinkS<string>()
            let op = ControlledTask<string, string>()

            use pipeline =
                sourceStreamSink
                |> mapAsyncByInputS unexpected op.Run (queuePerGroupStrategy (fun (value: string) -> value[0]))

            for value in [ "a1"; "a2"; "b1" ] do
                sourceStreamSink |> sendS value

            do! Expect.True(op.HasStarted "a1")
            do! Expect.False(op.HasStarted "a2")
            do! Expect.True(op.HasStarted "b1")
            do! Expect.Equal(3, count pipeline)
        }

    [<Test>]
    [<Arguments(true)>]
    [<Arguments(false)>]
    member _.``each function with options cancels all the items or the items that a function accepts``
        (readsInput: bool)
        =
        task {
            let sourceStreamSink = sinkS<int>()
            let cancelAllStreamSink = sinkS<unit>()
            let cancelAboveStreamSink = sinkS<int>()
            let op = ControlledTask<int, int>()

            let options =
                { AsyncPipelineOptions.defaults with
                    CancelAllStream = Some cancelAllStreamSink
                    CancelWhereStream =
                        cancelAboveStreamSink
                        |> mapS (fun limit (item: AsyncItem<int>) -> item.Value > limit)
                        |> Some }

            use pipeline =
                if readsInput then
                    sourceStreamSink
                    |> mapAsyncByInputWithOptionsS options unexpected op.Run (queuePerGroupStrategy id)
                else
                    sourceStreamSink
                    |> mapAsyncWithOptionsS options unexpected op.Run (parallelStrategy ())

            for i in 1..4 do
                sourceStreamSink |> sendS i

            cancelAboveStreamSink |> sendS 2
            waitUntil (fun () -> count pipeline = 2)
            do! Expect.Sequence([ false; false; true; true ], [ 1..4 ] |> List.map op.IsCanceled)

            cancelAllStreamSink |> sendS ()
            waitUntil (fun () -> count pipeline = 0)
            do! Expect.Sequence([ true; true ], [ 1..2 ] |> List.map op.IsCanceled)
        }

    [<Test>]
    [<Arguments(true)>]
    [<Arguments(false)>]
    member _.``a disposal cancels the items or lets them end, as CancelOnDispose says``(cancelOnDispose: bool) =
        task {
            let sourceStreamSink = sinkS<int>()
            let op = ControlledTask<int, int>()

            let pipeline =
                sourceStreamSink
                |> mapAsyncWithOptionsS
                    { AsyncPipelineOptions.defaults with
                        CancelOnDispose = cancelOnDispose }
                    unexpected
                    op.Run
                    (queueStrategy ())

            let results = List<int>()
            use _listener = pipeline.ResultsStream |> listenS results.Add

            sourceStreamSink |> sendS 1
            sourceStreamSink |> sendS 2
            pipeline.Dispose()
            sourceStreamSink |> sendS 3
            op.Release(1, 10)
            op.Release(2, 20)
            waitUntil (fun () -> count pipeline = 0)

            do! Expect.Sequence((if cancelOnDispose then [] else [ 10; 20 ]), results)
            do! Expect.Equal(cancelOnDispose, op.IsCanceled 1)
            do! Expect.False(op.HasStarted 3)
        }

    [<Test>]
    member _.``the default options cancel at a disposal and have no stream``() =
        task {
            let options = AsyncPipelineOptions.defaults<int>
            do! Expect.True options.CancelAllStream.IsNone
            do! Expect.True options.CancelWhereStream.IsNone
            do! Expect.True options.CancelOnDispose
        }

    [<Test>]
    member _.``a value in a transaction that fails starts nothing``() =
        task {
            let sourceStreamSink = sinkS<int>()
            let op = ControlledTask<int, int>()
            use pipeline = sourceStreamSink |> mapAsyncS unexpected op.Run (queueStrategy ())

            do!
                Expect.Throws<InvalidOperationException>(fun () ->
                    runT (fun () ->
                        sourceStreamSink |> sendS 1
                        raise (InvalidOperationException "The test fails this transaction.")))

            do! Expect.Equal(0, count pipeline)
            sourceStreamSink |> sendS 2
            do! Expect.True(op.HasStarted 2)
            do! Expect.False(op.HasStarted 1)
        }

    // Each result that is above zero goes back to the source.
    [<Test>]
    member _.``the source can come from the results through a loop``() =
        task {
            let startsStreamSink = sinkS<int>()

            let struct (_, pipeline) =
                loopS (fun resultsStreamLoop ->
                    let pipeline =
                        orElseS (startsStreamSink, resultsStreamLoop |> filterS (fun n -> n > 0))
                        |> mapAsyncS unexpected (fun n _ -> Task.FromResult(n - 1)) (queueStrategy ())

                    struct (pipeline.ResultsStream, pipeline))

            let results = List<int>()
            use _listener = pipeline.ResultsStream |> listenS results.Add
            startsStreamSink |> sendS 3
            waitUntil (fun () -> results.Count = 3 && count pipeline = 0)
            do! Expect.Sequence([ 2; 1; 0 ], results)
            pipeline.Dispose()
        }

    [<Test>]
    member _.``Execute reads a cell that can hold None``() =
        task {
            let inputCellSink = sinkC (None: string option)

            use pipeline =
                neverS<string>()
                |> mapAsyncS unexpected (fun value _ -> Task.FromResult value.Length) (parallelStrategy ())

            let! value = pipeline.Execute "value"
            do! Expect.Equal(5, value)
            let! nothing = pipeline.Execute inputCellSink
            do! Expect.Equal(None, nothing)
            inputCellSink |> sendC (Some "ab")
            let! some = pipeline.Execute inputCellSink
            do! Expect.Equal(Some 2, some)

            do!
                Expect.Throws<ArgumentNullException>(fun () ->
                    pipeline.Execute(Unchecked.defaultof<Cell<string option>>) |> ignore)
        }
