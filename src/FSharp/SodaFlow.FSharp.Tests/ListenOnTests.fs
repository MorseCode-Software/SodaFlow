module SodaFlow.FSharp.Tests.ListenOn

open System
open System.Collections.Generic
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

// Covers the F# surface. The C# tests cover the queue of the values and the disposal.

let private runAll (queue: Queue<Action>) =
    while queue.Count > 0 do
        queue.Dequeue().Invoke()

type ``Listen On Tests``() =

    [<Test>]
    member _.``a stream value goes to the post function and then to the handler``() =
        task {
            let queue = Queue<Action>()
            let streamSink = sinkS<int> ()
            let seen = List<int>()
            use _ = streamSink |> Stream.listenOn queue.Enqueue seen.Add
            streamSink |> sendS 1
            streamSink |> sendS 2
            do! Expect.Equal(0, seen.Count)
            runAll queue
            do! Expect.Sequence([ 1; 2 ], seen)
        }

    [<Test>]
    member _.``a cell gives its current value and then each update``() =
        task {
            let queue = Queue<Action>()
            let cellSink = sinkC 5
            let seen = List<int>()
            use _ = cellSink |> Cell.listenOn queue.Enqueue seen.Add
            cellSink |> sendC 6
            runAll queue
            do! Expect.Sequence([ 5; 6 ], seen)
        }

    [<Test>]
    member _.``the shorthand forms listen through the post function``() =
        task {
            let queue = Queue<Action>()
            let streamSink = sinkS<int> ()
            let cellSink = sinkC 1
            let seen = List<int>()
            use _ = streamSink |> listenOnS queue.Enqueue seen.Add
            use _ = cellSink |> listenOnC queue.Enqueue seen.Add
            streamSink |> sendS 10
            runAll queue
            do! Expect.Sequence([ 1; 10 ], seen)
        }
