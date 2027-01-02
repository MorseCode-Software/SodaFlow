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
            let streamSink = StreamSink.createWithCoalesce (fun a b -> a + b)
            let out = List<int>()
            use _ = streamSink |> Stream.listen out.Add

            Transaction.run (fun () ->
                streamSink |> StreamSink.send 1
                streamSink |> StreamSink.send 2)

            do! Expect.Sequence([ 3 ], out)
        }

    [<Test>]
    member _.``sinkWithCoalesceS takes an F# function``() =
        task {
            let streamSink = sinkWithCoalesceS (fun a b -> a + b)
            let out = List<int>()
            use _ = streamSink |> listenS out.Add

            runT (fun () ->
                streamSink |> sendS 1
                streamSink |> sendS 2)

            do! Expect.Sequence([ 3 ], out)
        }

    [<Test>]
    member _.``StreamSink.keepLatest keeps the last value of a transaction``() =
        task {
            let streamSink = StreamSink.createWithCoalesce StreamSink.keepLatest
            let out = List<int>()

            use _ = streamSink |> Stream.listen out.Add

            Transaction.run (fun () ->
                streamSink |> StreamSink.send 1
                streamSink |> StreamSink.send 2
                streamSink |> StreamSink.send 3)

            streamSink |> StreamSink.send 4

            do! Expect.Sequence([ 3; 4 ], out)
        }

    // These tests cover the obsolete sink until its removal.
    #nowarn "44"

    [<Test>]
    member _.``CellStreamSink.create keeps the last value of a transaction``() =
        task {
            let cellStreamSink = CellStreamSink.create ()
            let cell = cellStreamSink |> Stream.hold 0

            Transaction.run (fun () ->
                cellStreamSink |> StreamSink.send 1
                cellStreamSink |> StreamSink.send 2)

            do! Expect.Equal(2, cell |> Cell.sample)
        }

    [<Test>]
    member _.``sinkCS keeps the last value of a transaction``() =
        task {
            let cellStreamSink = sinkCS ()
            let cell = cellStreamSink |> holdS 0

            runT (fun () ->
                cellStreamSink |> sendS 1
                cellStreamSink |> sendS 2)

            do! Expect.Equal(2, cell |> sampleC)
        }

    [<Test>]
    member _.``CellStreamSink.createWithCoalesce takes an F# function``() =
        task {
            let cellStreamSink = CellStreamSink.createWithCoalesce (fun a b -> a + b)
            let cell = cellStreamSink |> Stream.hold 0

            Transaction.run (fun () ->
                cellStreamSink |> StreamSink.send 1
                cellStreamSink |> StreamSink.send 2)

            do! Expect.Equal(3, cell |> Cell.sample)
        }

    [<Test>]
    member _.``sinkWithCoalesceCS takes an F# function``() =
        task {
            let cellStreamSink = sinkWithCoalesceCS (fun a b -> a + b)
            let cell = cellStreamSink |> holdS 0

            runT (fun () ->
                cellStreamSink |> sendS 1
                cellStreamSink |> sendS 2)

            do! Expect.Equal(3, cell |> sampleC)
        }

    #warnon "44"

    [<Test>]
    member _.``CellSink.createWithCoalesce takes an F# function``() =
        task {
            let cellSink = CellSink.createWithCoalesce 0 (fun a b -> a + b)

            Transaction.run (fun () ->
                cellSink |> CellSink.send 1
                cellSink |> CellSink.send 2)

            do! Expect.Equal(3, cellSink |> Cell.sample)
        }

    [<Test>]
    member _.``sinkWithCoalesceC takes an F# function``() =
        task {
            let cellSink = sinkWithCoalesceC 0 (fun a b -> a + b)

            runT (fun () ->
                cellSink |> sendC 1
                cellSink |> sendC 2)

            do! Expect.Equal(3, cellSink |> sampleC)
        }

    [<Test>]
    member _.``BehaviorSink.createWithCoalesce takes an F# function``() =
        task {
            let behaviorSink = BehaviorSink.createWithCoalesce 0 (fun a b -> a + b)

            Transaction.run (fun () ->
                behaviorSink |> BehaviorSink.send 1
                behaviorSink |> BehaviorSink.send 2)

            do! Expect.Equal(3, behaviorSink |> Behavior.sample)
        }

    [<Test>]
    member _.``sinkWithCoalesceB takes an F# function``() =
        task {
            let behaviorSink = sinkWithCoalesceB 0 (fun a b -> a + b)

            runT (fun () ->
                behaviorSink |> sendB 1
                behaviorSink |> sendB 2)

            do! Expect.Equal(3, behaviorSink |> sampleB)
        }
