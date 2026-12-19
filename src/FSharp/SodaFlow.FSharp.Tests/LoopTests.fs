module SodaFlow.FSharp.Tests.Loop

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
