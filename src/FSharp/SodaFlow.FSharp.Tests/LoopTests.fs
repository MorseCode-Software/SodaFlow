module SodaFlow.FSharp.Tests.Loop

open System
open System.Collections.Generic
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

type ``Loop Tests``() =

    [<Test>]
    member _.``Functional Stream Loop``() =
        task {
            let streamSink = sinkS ()

            let resultStream =
                loopWithNoCapturesS (fun r -> streamSink |> snapshotC (r |> holdS 0) (+))

            let out = List<_>()
            let listener = resultStream |> listenS out.Add
            streamSink |> sendS 1
            streamSink |> sendS 2
            streamSink |> sendS 3
            listener |> unlistenL
            do! Expect.Sequence([ 1; 3; 6 ], out)
        }

    [<Test>]
    member _.``Functional Stream Loop With Captures``() =
        task {
            let streamSink = sinkS ()

            let struct (resultStream, secondStream) =
                loopS (fun r -> struct (streamSink |> snapshotC (r |> holdS 0) (+), streamSink |> mapS ((*) 2)))

            let out = List<_>()
            let out2 = List<_>()

            let _ =
                (use _l = resultStream |> listenS out.Add
                 use _l = secondStream |> listenS out2.Add
                 streamSink |> sendS 1
                 streamSink |> sendS 2
                 streamSink |> sendS 3)

            do! Expect.Sequence([ 1; 3; 6 ], out)
            do! Expect.Sequence([ 2; 4; 6 ], out2)
        }

    [<Test>]
    member _.``Functional Behavior Loop``() =
        task {
            let behaviorSink = sinkB 0

            let resultBehavior =
                loopWithNoCapturesB (fun r ->
                    behaviorSink |> Operational.updates |> snapshotB r (+) |> holdS 0 |> asBehaviorC)

            let out = List<_>()

            let listener =
                runT (fun () -> resultBehavior |> Operational.value |> listenS out.Add)

            behaviorSink |> sendB 1
            behaviorSink |> sendB 2
            behaviorSink |> sendB 3
            listener |> unlistenL
            do! Expect.Sequence([ 0; 1; 3; 6 ], out)
        }

    [<Test>]
    member _.``Functional Behavior Loop With Captures``() =
        task {
            let behaviorSink = sinkB 0

            let struct (resultBehavior, secondBehavior) =
                loopB (fun r ->
                    struct (behaviorSink |> Operational.updates |> snapshotB r (+) |> holdS 0 |> asBehaviorC,
                            behaviorSink |> mapB ((*) 2)))

            let out = List<_>()
            let out2 = List<_>()

            let _ =
                (use _l = runT (fun () -> resultBehavior |> Operational.value |> listenS out.Add)
                 use _l = runT (fun () -> secondBehavior |> Operational.value |> listenS out2.Add)
                 behaviorSink |> sendB 1
                 behaviorSink |> sendB 2
                 behaviorSink |> sendB 3)

            do! Expect.Sequence([ 0; 1; 3; 6 ], out)
            do! Expect.Sequence([ 0; 2; 4; 6 ], out2)
        }

    [<Test>]
    member _.``Functional Cell Loop``() =
        task {
            let cellSink = sinkC 0

            let resultCell =
                loopWithNoCapturesC (fun r -> cellSink |> updatesC |> snapshotC r (+) |> holdS 0)

            let out = List<_>()
            let listener = runT (fun () -> resultCell |> listenC out.Add)
            cellSink |> sendC 1
            cellSink |> sendC 2
            cellSink |> sendC 3
            listener |> unlistenL
            do! Expect.Sequence([ 0; 1; 3; 6 ], out)
        }

    [<Test>]
    member _.``Functional Cell Loop With Captures``() =
        task {
            let cellSink = sinkC 0

            let struct (resultCell, secondCell) =
                loopC (fun r -> struct (cellSink |> updatesC |> snapshotC r (+) |> holdS 0, cellSink |> mapC ((*) 2)))

            let out = List<_>()
            let out2 = List<_>()

            let _ =
                (use _l = runT (fun () -> resultCell |> listenC out.Add)
                 use _l = secondCell |> listenC out2.Add
                 cellSink |> sendC 1
                 cellSink |> sendC 2
                 cellSink |> sendC 3)

            do! Expect.Sequence([ 0; 1; 3; 6 ], out)
            do! Expect.Sequence([ 0; 2; 4; 6 ], out2)
        }

    // B155: a block that samples its loop too early in the function of an operator fails the send,
    // and the operator gets the next value. 6.1.1 gave no exception, and the operator stopped.
    [<Test>]
    member _.``A Loop Block That Samples Its Loop Too Early In A Map Fails The Send``() =
        task {
            let buildCell value =
                loopWithNoCapturesC (fun loopCell -> constantC (if value = 2 then sampleC loopCell else value * 10))
                |> sampleC

            let buildBehavior value =
                loopWithNoCapturesB (fun loopBehavior ->
                    constantB (if value = 2 then sampleB loopBehavior else value * 10))
                |> sampleB

            for build in [ buildCell; buildBehavior ] do
                let streamSink = sinkS ()
                let out = List<_>()
                use _l = streamSink |> mapS build |> listenS out.Add
                streamSink |> sendS 1
                do! Expect.Throws<InvalidOperationException>(fun () -> streamSink |> sendS 2)
                streamSink |> sendS 3
                do! Expect.Sequence([ 10; 30 ], out)
        }

    // An operator from a block that threw reads a loop with no definition. It does not fail a later
    // send.
    [<Test>]
    member _.``A Lift From A Loop Block That Threw Does Not Fail A Later Send``() =
        task {
            let streamSink = sinkS ()
            let inputCell = streamSink |> holdS 0
            let out = List<_>()
            let keep = List<obj>()
            use _l = streamSink |> listenS out.Add

            do!
                Expect.Throws<InvalidOperationException>(fun () ->
                    loopWithNoCapturesC (fun loopCell ->
                        keep.Add(lift2C (+) (inputCell, loopCell) |> updatesC |> holdS 0)
                        raise (InvalidOperationException "block"))
                    |> ignore)

            streamSink |> sendS 1
            streamSink |> sendS 2
            do! Expect.Sequence([ 1; 2 ], out)
            do! Expect.Equal(1, keep.Count)
        }
