module SodaFlow.FSharp.Async.Tests.MapAsyncOfACellTests

open System
open System.Collections.Concurrent
open System.Collections.Generic
open System.Threading
open System.Threading.Tasks
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.FSharp.Async
open SodaFlow.FSharp.Async.Tests.TestUtil
open SodaFlow.Tests
open TUnit.Core

/// The gate of an input does not obey its token. Thus, an operation can give its answer after a newer
/// input replaced it.
type private Gates() =
    let gates = ConcurrentDictionary<string, TaskCompletionSource<int>>()
    let started = List<string>()

    let gateFor input =
        gates.GetOrAdd(input, fun _ -> TaskCompletionSource<int>())

    member _.Started = started

    member _.Release(input: string, result: int) =
        (gateFor input).TrySetResult result |> ignore

    member _.Fail(input: string, error: exn) =
        (gateFor input).TrySetException error |> ignore

    member _.Run (input: string) (_: CancellationToken) : Task<int> =
        lock started (fun () -> started.Add input)
        (gateFor input).Task

type MapAsyncOfACellTests() =

    // A lift of the input and the state finds no input with the answer to a different one.
    [<Test>]
    member _.``mapAsyncC gives the state for the current input only``() =
        task {
            let inputCellSink = sinkC ""
            let gates = Gates()
            use found = inputCellSink |> mapAsyncC unexpected gates.Run
            let pairs = List<string * AsyncValue<int>>()

            use _listener =
                (inputCellSink, found.ValueCell)
                |> lift2C (fun input state -> input, state)
                |> listenC pairs.Add

            let disk = InvalidOperationException "disk"
            gates.Release("", 0)
            waitUntil (fun () -> pairs.Count = 2)
            inputCellSink |> sendC "paris"
            inputCellSink |> sendC "lyon"
            gates.Release("paris", 5)
            gates.Fail("lyon", disk)
            waitUntil (fun () -> pairs.Count = 5)

            do!
                Expect.Sequence(
                    [ "", AsyncValue.Loading None
                      "", AsyncValue.Loaded 0
                      "paris", AsyncValue.Loading(Some 0)
                      "lyon", AsyncValue.Loading(Some 0)
                      "lyon", AsyncValue.Failed disk ],
                    pairs
                )
        }

    [<Test>]
    member _.``mapAsyncWithEqualityComparerC starts nothing for an equal input``() =
        task {
            let inputCellSink = sinkC "a"
            let gates = Gates()

            use _found =
                inputCellSink
                |> mapAsyncWithEqualityComparerC StringComparer.OrdinalIgnoreCase unexpected gates.Run

            inputCellSink |> sendC "A"
            inputCellSink |> sendC "b"
            do! Expect.Sequence([ "a"; "b" ], gates.Started)
        }

    [<Test>]
    member _.``a disposal keeps the state and starts nothing``() =
        task {
            let inputCellSink = sinkC "a"
            let gates = Gates()
            let found = inputCellSink |> mapAsyncC unexpected gates.Run
            gates.Release("a", 1)
            waitUntil (fun () -> found.ValueCell |> sampleC = AsyncValue.Loaded 1)
            found.Dispose()
            inputCellSink |> sendC "b"
            do! Expect.Equal(AsyncValue.Loaded 1, found.ValueCell |> sampleC)
            do! Expect.Sequence([ "a" ], gates.Started)
        }
