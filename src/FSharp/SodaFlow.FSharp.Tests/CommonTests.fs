module SodaFlow.FSharp.Tests.Common

open System.Collections.Generic
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

type ``Common Tests``() =

    [<Test>]
    member _.``Test Base Send 1``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()
            let listener = streamSink |> listenS out.Add
            streamSink |> sendS "a"
            streamSink |> sendS "b"
            listener |> unlistenL
            do! Expect.Sequence([ "a"; "b" ], out)
        }

    [<Test>]
    member _.``Test Operational Split``() =
        task {
            let streamSink = sinkS ()
            let stream = streamSink |> Operational.split
            let out = List<_>()
            let listener = stream |> listenS out.Add
            streamSink |> sendS [| "a"; "b" |]
            listener |> unlistenL
            do! Expect.Sequence([ "a"; "b" ], out)
        }

    [<Test>]
    member _.``Test Operational Defer 1``() =
        task {
            let streamSink = sinkS ()
            let stream = streamSink |> Operational.defer
            let out = List<_>()
            let listener = stream |> listenS out.Add
            streamSink |> sendS "a"
            listener |> unlistenL
            do! Expect.Sequence([ "a" ], out)
            let out = List<_>()
            let listener = stream |> listenS out.Add
            streamSink |> sendS "b"
            listener |> unlistenL
            do! Expect.Sequence([ "b" ], out)
        }

    [<Test>]
    member _.``Test Operational Defer 2``() =
        task {
            let firstStreamSink = sinkS ()
            let secondStreamSink = sinkS ()
            let stream = (firstStreamSink |> Operational.defer, secondStreamSink) |> orElseS
            let out = List<_>()
            let listener = stream |> listenS out.Add
            firstStreamSink |> sendS "a"
            listener |> unlistenL
            do! Expect.Sequence([ "a" ], out)
            let out = List<_>()
            let listener = stream |> listenS out.Add

            runT (fun () ->
                firstStreamSink |> sendS "b"
                secondStreamSink |> sendS "B")

            listener |> unlistenL
            do! Expect.Sequence([ "B"; "b" ], out)
        }

    [<Test>]
    member _.``Test Stream OrElse 1``() =
        task {
            let firstStreamSink = sinkS ()
            let secondStreamSink = sinkS ()
            let stream = (firstStreamSink, secondStreamSink) |> orElseS
            let out = List<_>()
            let listener = stream |> listenS out.Add
            firstStreamSink |> sendS 0
            listener |> unlistenL
            do! Expect.Sequence([ 0 ], out)
            let out = List<_>()
            let listener = stream |> listenS out.Add
            secondStreamSink |> sendS 10
            listener |> unlistenL
            do! Expect.Sequence([ 10 ], out)
            let out = List<_>()
            let listener = stream |> listenS out.Add

            runT (fun () ->
                firstStreamSink |> sendS 2
                secondStreamSink |> sendS 20)

            listener |> unlistenL
            do! Expect.Sequence([ 2 ], out)
            let out = List<_>()
            let listener = stream |> listenS out.Add
            secondStreamSink |> sendS 30
            listener |> unlistenL
            do! Expect.Sequence([ 30 ], out)
        }

    [<Test>]
    member _.``Test Operational Defer Simultaneous``() =
        task {
            let firstStreamSink = sinkS ()
            let secondStreamSink = sinkS ()

            let stream =
                (firstStreamSink |> Operational.defer, secondStreamSink |> Operational.defer)
                |> orElseS

            let out = List<_>()
            let listener = stream |> listenS out.Add
            firstStreamSink |> sendS "A"
            listener |> unlistenL
            do! Expect.Sequence([ "A" ], out)
            let out = List<_>()
            let listener = stream |> listenS out.Add

            runT (fun () ->
                firstStreamSink |> sendS "b"
                secondStreamSink |> sendS "B")

            listener |> unlistenL
            do! Expect.Sequence([ "b" ], out)
        }
