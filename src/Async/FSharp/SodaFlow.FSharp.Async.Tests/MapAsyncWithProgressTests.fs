module SodaFlow.FSharp.Async.Tests.MapAsyncWithProgressTests

open System
open System.Collections.Generic
open System.Threading
open System.Threading.Tasks
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.FSharp.Async
open SodaFlow.FSharp.Async.Tests.TestUtil
open SodaFlow.Tests
open TUnit.Core

type MapAsyncWithProgressTests() =

    // Each function gives the reports and the result. The two with options also give the option.
    [<Test>]
    [<Arguments(false, false)>]
    [<Arguments(false, true)>]
    [<Arguments(true, false)>]
    [<Arguments(true, true)>]
    member _.``each function with progress gives each report with its input``(readsInput: bool, hasOptions: bool) =
        task {
            let sourceStreamSink = sinkS<string>()
            let gate = TaskCompletionSource<string>()

            let operation (input: string) (progress: IProgress<int>) (_: CancellationToken) =
                progress.Report input.Length
                gate.Task

            let options =
                { AsyncPipelineOptions.defaults with
                    CancelOnDispose = false }

            let pipeline =
                match readsInput, hasOptions with
                | false, false ->
                    sourceStreamSink
                    |> mapAsyncWithProgressS unexpected operation (parallelStrategy ())
                | false, true ->
                    sourceStreamSink
                    |> mapAsyncWithProgressAndOptionsS options unexpected operation (parallelStrategy ())
                | true, false ->
                    sourceStreamSink
                    |> mapAsyncByInputWithProgressS unexpected operation (queuePerGroupStrategy id)
                | true, true ->
                    sourceStreamSink
                    |> mapAsyncByInputWithProgressAndOptionsS options unexpected operation (queuePerGroupStrategy id)

            let reports = List<string * int>()
            let results = List<string>()

            use _progressListener =
                pipeline.ProgressStream
                |> listenS (fun progress -> reports.Add(progress.Input, progress.Value))

            use _resultsListener = pipeline.ResultsStream |> listenS results.Add

            sourceStreamSink |> sendS "abc"
            do! Expect.Sequence([ "abc", 3 ], reports)

            pipeline.Dispose()
            gate.SetResult "done"
            waitUntil (fun () -> (pipeline.ItemsCell |> sampleC).Count = 0)
            do! Expect.Sequence((if hasOptions then [ "done" ] else []), results)
        }
