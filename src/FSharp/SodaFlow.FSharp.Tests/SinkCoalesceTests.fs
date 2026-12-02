module SodaFlow.FSharp.Tests.SinkCoalesce

open System.Collections.Generic
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

// Each test gives the sink an F# lambda, as a caller writes it, and sends 1 and then 2 in one
// transaction. The coalesce gets the value from before the second send and the new value, thus the
// result is 3.

type ``Sink Coalesce Tests``() =
    [<Test>]
    member _.``StreamSink.createWithCoalesce takes an F# function``() =
        task {
            let sink = StreamSink.createWithCoalesce (fun a b -> a + b)
            let out = List<int>()
            use _ = sink |> Stream.listen out.Add

            Transaction.run (fun () ->
                sink |> StreamSink.send 1
                sink |> StreamSink.send 2)

            do! Expect.Sequence([ 3 ], out)
        }

    [<Test>]
    member _.``sinkWithCoalesceS takes an F# function``() =
        task {
            let sink = sinkWithCoalesceS (fun a b -> a + b)
            let out = List<int>()
            use _ = sink |> listenS out.Add

            runT (fun () ->
                sink |> sendS 1
                sink |> sendS 2)

            do! Expect.Sequence([ 3 ], out)
        }

    [<Test>]
    member _.``CellStreamSink.createWithCoalesce takes an F# function``() =
        task {
            let sink = CellStreamSink.createWithCoalesce (fun a b -> a + b)
            let cell = sink |> Stream.hold 0

            Transaction.run (fun () ->
                sink |> StreamSink.send 1
                sink |> StreamSink.send 2)

            do! Expect.Equal(3, cell |> Cell.sample)
        }

    [<Test>]
    member _.``sinkWithCoalesceCS takes an F# function``() =
        task {
            let sink = sinkWithCoalesceCS (fun a b -> a + b)
            let cell = sink |> holdS 0

            runT (fun () ->
                sink |> sendS 1
                sink |> sendS 2)

            do! Expect.Equal(3, cell |> sampleC)
        }

    [<Test>]
    member _.``CellSink.createWithCoalesce takes an F# function``() =
        task {
            let sink = CellSink.createWithCoalesce 0 (fun a b -> a + b)

            Transaction.run (fun () ->
                sink |> CellSink.send 1
                sink |> CellSink.send 2)

            do! Expect.Equal(3, sink |> Cell.sample)
        }

    [<Test>]
    member _.``sinkWithCoalesceC takes an F# function``() =
        task {
            let sink = sinkWithCoalesceC 0 (fun a b -> a + b)

            runT (fun () ->
                sink |> sendC 1
                sink |> sendC 2)

            do! Expect.Equal(3, sink |> sampleC)
        }

    [<Test>]
    member _.``BehaviorSink.createWithCoalesce takes an F# function``() =
        task {
            let sink = BehaviorSink.createWithCoalesce 0 (fun a b -> a + b)

            Transaction.run (fun () ->
                sink |> BehaviorSink.send 1
                sink |> BehaviorSink.send 2)

            do! Expect.Equal(3, sink |> Behavior.sample)
        }

    [<Test>]
    member _.``sinkWithCoalesceB takes an F# function``() =
        task {
            let sink = sinkWithCoalesceB 0 (fun a b -> a + b)

            runT (fun () ->
                sink |> sendB 1
                sink |> sendB 2)

            do! Expect.Equal(3, sink |> sampleB)
        }
