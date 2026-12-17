module SodaFlow.FSharp.Tests.Cell

open System
open System.Collections.Generic
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

[<AutoOpen>]
module private Types =
    type Test(initialValue: int) =
        member val Value = sinkC initialValue

    type Inner =
        private
            { s': StreamSink<int>
              c': Cell<int> }

        static member create initialValue =
            let s = sinkS ()

            { s' = s
              c' = s |> holdLazyS initialValue }

        member this.s = this.s'
        member this.c = this.c'

type ``Cell Tests``() =

    [<Test>]
    member _.``Test Loop``() =
        task {
            let struct (_, (c, s)) =
                loopC (fun cl ->
                    let c = cl |> mapC ((*) 5)
                    let s = sinkCS<int>()
                    struct (s |> holdS 3, (c, s)))

            let output1 = List<_>()
            let output2 = List<_>()
            let l = c |> listenC output1.Add
            let l2 = c |> updatesC |> listenS output2.Add
            s |> sendS 5
            s |> sendS 7
            l2 |> unlistenL
            l |> unlistenL
            do! Expect.Sequence([ 15; 25; 35 ], output1)
            do! Expect.Sequence([ 25; 35 ], output2)
        }

    [<Test>]
    member _.``Test Lift Simultaneous Updates``() =
        task {
            let out = List<_>()
            let cellSink = sinkC 1
            let cell = cellSink |> mapC ((*) 2)
            let l = (cellSink, cell) |> lift2C (+) |> updatesC |> listenS out.Add
            cellSink |> sendC 2
            cellSink |> sendC 7
            l |> unlistenL
            do! Expect.Sequence([ 6; 21 ], out)
        }

    [<Test>]
    member _.``Test Lift In SwitchC``() =
        task {
            let list1 = [| Test(0); Test(1); Test(2); Test(3); Test(4) |]
            let list2 = [| Test(5); Test(6); Test(7); Test(8); Test(9) |]
            let v = sinkC list1
            let c = v |> mapC (Seq.map (fun o -> o.Value) >> liftAllC id) |> switchC
            let streamOutput = List<_>()
            let l = c |> updatesC |> listenS streamOutput.Add
            let cellOutput = List<_>()
            let l2 = c |> listenC cellOutput.Add
            list1[2].Value |> sendC 12
            list2[1].Value |> sendC 16
            list1[4].Value |> sendC 14

            runT (fun () ->
                list2[2].Value |> sendC 17
                list1[0].Value |> sendC 10
                v |> sendC list2)

            list1[3].Value |> sendC 13
            list2[3].Value |> sendC 18
            l2 |> unlistenL
            l |> unlistenL
            do! Expect.Equal(4, streamOutput.Count)
            do! Expect.Equal(5, cellOutput.Count)
            do! Expect.Sequence([ 0; 1; 2; 3; 4 ], cellOutput[0])
            do! Expect.Sequence([ 0; 1; 12; 3; 4 ], streamOutput[0])
            do! Expect.Sequence([ 0; 1; 12; 3; 4 ], cellOutput[1])
            do! Expect.Sequence([ 0; 1; 12; 3; 14 ], streamOutput[1])
            do! Expect.Sequence([ 0; 1; 12; 3; 14 ], cellOutput[2])
            do! Expect.Sequence([ 5; 16; 17; 8; 9 ], streamOutput[2])
            do! Expect.Sequence([ 5; 16; 17; 8; 9 ], cellOutput[3])
            do! Expect.Sequence([ 5; 16; 17; 18; 9 ], streamOutput[3])
            do! Expect.Sequence([ 5; 16; 17; 18; 9 ], cellOutput[4])
        }

    [<Test>]
    member _.``Test Map With SwitchC``() =
        task {
            let list1 = [| Test(0); Test(1); Test(2); Test(3); Test(4) |]
            let list2 = [| Test(5); Test(6); Test(7); Test(8); Test(9) |]
            let v = sinkC list1

            let c =
                v |> mapC ((Seq.map (fun o -> o.Value)) >> liftAllC id) |> mapC id |> switchC

            let streamOutput = List<_>()
            let l = c |> updatesC |> listenS streamOutput.Add
            let cellOutput = List<_>()
            let l2 = c |> listenC cellOutput.Add
            list1[2].Value |> sendC 12
            list2[1].Value |> sendC 16
            list1[4].Value |> sendC 14

            runT (fun () ->
                list2[2].Value |> sendC 17
                list1[0].Value |> sendC 10
                v |> sendC list2)

            list1[3].Value |> sendC 13
            list2[3].Value |> sendC 18
            l2 |> unlistenL
            l |> unlistenL
            do! Expect.Equal(4, streamOutput.Count)
            do! Expect.Equal(5, cellOutput.Count)
            do! Expect.Sequence([ 0; 1; 2; 3; 4 ], cellOutput[0])
            do! Expect.Sequence([ 0; 1; 12; 3; 4 ], streamOutput[0])
            do! Expect.Sequence([ 0; 1; 12; 3; 4 ], cellOutput[1])
            do! Expect.Sequence([ 0; 1; 12; 3; 14 ], streamOutput[1])
            do! Expect.Sequence([ 0; 1; 12; 3; 14 ], cellOutput[2])
            do! Expect.Sequence([ 5; 16; 17; 8; 9 ], streamOutput[2])
            do! Expect.Sequence([ 5; 16; 17; 8; 9 ], cellOutput[3])
            do! Expect.Sequence([ 5; 16; 17; 18; 9 ], streamOutput[3])
            do! Expect.Sequence([ 5; 16; 17; 18; 9 ], cellOutput[4])
        }

    [<Test>]
    member _.``Test Lift Cells In SwitchC``() =
        task {
            let out = List<_>()
            let s = sinkC 0
            let c = constantC <| constantC 1
            let r = c |> mapC (fun c -> (c, s) |> lift2C (+))
            let l = r |> switchC |> listenC out.Add
            s |> sendC 2
            s |> sendC 4
            l |> unlistenL
        }

    [<Test>]
    member _.``Test Lazy Cell Creation``() =
        task {
            let out = List<_>()
            let s = sinkS ()
            let c = constantC 1 |> mapC (fun _ -> s |> holdS 0)
            s |> sendS 1
            let l = c |> switchC |> listenC out.Add
            s |> sendS 3
            s |> sendS 5
            l |> unlistenL
            do! Expect.Sequence([ 1; 3; 5 ], out)
        }

    [<Test>]
    member _.``Test Cell Values With Previous``() =
        task {
            let s = sinkS ()
            let c = s |> holdS 0
            let out = List<_>()

            let l =
                runT (fun () ->
                    let r =
                        (c |> updatesC |> snapshotC c (fun c p -> (c, Some p)),
                         constantLazyC (c |> sampleLazyC) |> valuesC |> mapS (fun c -> (c, None)))
                        |> orElseS

                    r |> listenS out.Add)

            s |> sendS 1
            s |> sendS 2
            s |> sendS 3
            s |> sendS 4
            l |> unlistenL
            do! Expect.Sequence([ (0, None); (1, Some 0); (2, Some 1); (3, Some 2); (4, Some 3) ], out)
        }

    [<Test>]
    member _.``Test Cell Values With Previous Having Initial Update``() =
        task {
            let s = sinkS ()
            let c = s |> holdS 0
            let out = List<_>()

            let l =
                runT (fun () ->
                    let r =
                        (c |> updatesC |> snapshotC c (fun c p -> (c, Some p)),
                         constantLazyC (c |> sampleLazyC) |> valuesC |> mapS (fun c -> (c, None)))
                        |> orElseS

                    s |> sendS 1
                    r |> listenS out.Add)

            s |> sendS 2
            s |> sendS 3
            s |> sendS 4
            s |> sendS 5
            l |> unlistenL
            do! Expect.Sequence([ (1, Some 0); (2, Some 1); (3, Some 2); (4, Some 3); (5, Some 4) ], out)
        }

    [<Test>]
    member _.``Test Loop And SwitchC Error``() =
        task {
            let e =
                try
                    loopWithNoCapturesC (fun c ->
                        let s = sinkS ()
                        let cc = s |> holdS (Inner.create (c |> sampleLazyC))
                        cc |> mapC (fun o -> o.c) |> switchC)
                    |> ignore

                    None
                with :? InvalidOperationException as e ->
                    Some e

            do!
                e
                |> assertExceptionExists (fun e ->
                    Expect.Equal(
                        "This lazy sample forces itself. The loop that it samples is not closed, or the initial value "
                        + "of a cell reads that cell.",
                        e.Message
                    ))
        }

    [<Test>]
    member _.``Test Loop And SwitchC``() =
        task {
            let struct (resultCell, (innerCell, innerStreamSink)) =
                loopC (fun c ->
                    let s = sinkS ()
                    let cc = s |> holdS (Inner.create (c |> sampleLazyC))
                    struct (cc |> mapC (fun o -> o.c) |> switchC |> valuesC |> holdS 3, (cc, s)))

            let out = List<_>()

            let _ =
                (use _l = resultCell |> listenC out.Add
                 (innerCell |> sampleC).s |> sendS 5

                 innerStreamSink
                 |> sendS (Inner.create (resultCell |> sampleLazyC |> LazySample.map (fun v -> v - 1)))

                 (innerCell |> sampleC).s |> sendS 7)

            do! Expect.Sequence([ 3; 5; 4; 7 ], out)
        }

    // A function of the Behavior module takes a cell with no asBehavior, and the lift of a cell
    // and a behavior is a behavior.
    [<Test>]
    member _.``A cell lifts with a behavior``() =
        task {
            let c = sinkC 1
            let b = sinkB 10
            let sum = lift2B (+) (c, b)
            let doubled = c |> mapB ((*) 2)
            let applied = c |> applyB (constantB (fun v -> v + 100))

            c |> sendC 2
            let afterCell = sum |> sampleB
            b |> sendB 20

            do! Expect.Equal(12, afterCell)
            do! Expect.Equal(22, sum |> sampleB)
            do! Expect.Equal(2, c |> sampleB)
            do! Expect.Equal(4, doubled |> sampleB)
            do! Expect.Equal(102, applied |> sampleB)
        }

    // orElseStreams takes a cell of each type of list, with no map: an F# list, a ResizeArray, and
    // an ImmutableArray, which is a struct.
    [<Test>]
    member _.``orElseStreams gives the first firing of the earliest item for each type of list``() =
        task {
            let a = sinkS<string>()
            let b = sinkS<string>()
            let ofList = sinkC [ a; b ]
            let ofResizeArray = sinkC (ResizeArray [ b; a ])
            let ofImmutableArray = sinkC (Collections.Immutable.ImmutableArray.Create(a, b))
            let fromList = ResizeArray<string>()
            let fromResizeArray = ResizeArray<string>()
            let fromImmutableArray = ResizeArray<string>()
            let selector (s: StreamSink<string>) : Stream<string> = s
            use _ = ofList |> Cell.orElseStreams selector |> listenS fromList.Add
            use _ = ofResizeArray |> Cell.orElseStreams selector |> listenS fromResizeArray.Add

            use _ =
                ofImmutableArray
                |> Cell.orElseStreams selector
                |> listenS fromImmutableArray.Add

            runT (fun () ->
                b |> sendS "b"
                a |> sendS "a")

            ofList |> sendC [ b ]
            a |> sendS "a after it left"

            do! Expect.Sequence([ "a" ], fromList)
            do! Expect.Sequence([ "b"; "a after it left" ], fromResizeArray)
            do! Expect.Sequence([ "a"; "a after it left" ], fromImmutableArray)
        }

    // mergeStreams gives each firing of a transaction in one collection. Two items that give one
    // stream give its firing one time.
    [<Test>]
    member _.``mergeStreams gives each firing of a transaction for each type of collection``() =
        task {
            let a = sinkS<string>()
            let b = sinkS<string>()
            let ofList = sinkC [ a; b; a ]
            let ofSet = sinkC (Set.ofList [ "a"; "b" ])
            let fromList = ResizeArray<string list>()
            let fromSet = ResizeArray<string list>()

            use _ =
                ofList
                |> Cell.mergeStreams (fun s -> s :> Stream<string>)
                |> listenS (List.ofSeq >> fromList.Add)

            use _ =
                ofSet
                |> Cell.mergeStreams (fun name -> if name = "a" then a :> Stream<string> else b)
                |> listenS (List.ofSeq >> fromSet.Add)

            runT (fun () ->
                b |> sendS "b"
                a |> sendS "a")

            ofSet |> sendC (Set.ofList [ "b" ])
            a |> sendS "a again"

            do! Expect.Sequence([ [ "a"; "b" ]; [ "a again" ] ], fromList)
            do! Expect.Sequence([ [ "a"; "b" ] ], fromSet)
        }

    // A list with a null element throws ArgumentException at the call. The exception names the
    // argument of liftAll and the index of the null. An array is a collection, and a seq expression
    // is not. Thus, the two tests go through the two paths of liftAll.
    [<Test>]
    member _.``liftAll of an array with a null cell throws at the call``() =
        task {
            let cells: Cell<int>[] = [| constantC 1; null |]
            let call () = cells |> liftAllC Seq.sum |> ignore
            do! Expect.Throws<ArgumentException>(call)

            let e =
                try
                    call ()
                    null
                with :? ArgumentException as e ->
                    e

            do! Expect.Equal("cells", e.ParamName)
            do! Expect.True(e.Message.Contains "index 1 ")
        }

    [<Test>]
    member _.``liftAll of a seq with a null cell throws at the call``() =
        task {
            let cells: seq<Cell<int>> =
                seq {
                    constantC 1
                    null
                }

            let call () = cells |> liftAllC Seq.sum |> ignore
            do! Expect.Throws<ArgumentException>(call)

            let e =
                try
                    call ()
                    null
                with :? ArgumentException as e ->
                    e

            do! Expect.Equal("cells", e.ParamName)
            do! Expect.True(e.Message.Contains "index 1 ")
        }
