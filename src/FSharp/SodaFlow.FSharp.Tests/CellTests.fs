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
            let streamSink = sinkS ()

            { s' = streamSink
              c' = streamSink |> holdLazyS initialValue }

        member this.s = this.s'
        member this.c = this.c'

type ``Cell Tests``() =

    [<Test>]
    member _.``Test Loop``() =
        task {
            let struct (_, (cell, cellStreamSink)) =
                loopC (fun cl ->
                    let cell = cl |> mapC ((*) 5)
                    let cellStreamSink = sinkCS<int>()
                    struct (cellStreamSink |> holdS 3, (cell, cellStreamSink)))

            let output1 = List<_>()
            let output2 = List<_>()
            let listener = cell |> listenC output1.Add
            let secondListener = cell |> updatesC |> listenS output2.Add
            cellStreamSink |> sendS 5
            cellStreamSink |> sendS 7
            secondListener |> unlistenL
            listener |> unlistenL
            do! Expect.Sequence([ 15; 25; 35 ], output1)
            do! Expect.Sequence([ 25; 35 ], output2)
        }

    [<Test>]
    member _.``Test Lift Simultaneous Updates``() =
        task {
            let out = List<_>()
            let cellSink = sinkC 1
            let cell = cellSink |> mapC ((*) 2)
            let listener = (cellSink, cell) |> lift2C (+) |> updatesC |> listenS out.Add
            cellSink |> sendC 2
            cellSink |> sendC 7
            listener |> unlistenL
            do! Expect.Sequence([ 6; 21 ], out)
        }

    [<Test>]
    member _.``Test Lift In SwitchC``() =
        task {
            let list1 = [| Test(0); Test(1); Test(2); Test(3); Test(4) |]
            let list2 = [| Test(5); Test(6); Test(7); Test(8); Test(9) |]
            let cellSink = sinkC list1
            let cell = cellSink |> mapC (Seq.map (fun o -> o.Value) >> liftAllC id) |> switchC
            let streamOutput = List<_>()
            let listener = cell |> updatesC |> listenS streamOutput.Add
            let cellOutput = List<_>()
            let secondListener = cell |> listenC cellOutput.Add
            list1[2].Value |> sendC 12
            list2[1].Value |> sendC 16
            list1[4].Value |> sendC 14

            runT (fun () ->
                list2[2].Value |> sendC 17
                list1[0].Value |> sendC 10
                cellSink |> sendC list2)

            list1[3].Value |> sendC 13
            list2[3].Value |> sendC 18
            secondListener |> unlistenL
            listener |> unlistenL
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
    member _.``SwitchWithC Gives The Map And The Switch``() =
        task {
            let first = sinkC 1
            let second = sinkC 10
            let selected = sinkC false
            let actual = List<_>()
            let expected = List<_>()
            let select isSecond = if isSecond then second else first

            // The selector gives a sink. The result is a cell of the values of that sink.
            use _actualListener = selected |> switchWithC select |> listenC actual.Add
            use _expectedListener = selected |> mapC select |> switchC |> listenC expected.Add

            first |> sendC 2

            runT (fun () ->
                selected |> sendC true
                second |> sendC 20)

            first |> sendC 3
            second |> sendC 21
            do! Expect.Sequence([ 1; 2; 20; 21 ], actual)
            do! Expect.Sequence(expected, actual)
        }

    [<Test>]
    member _.``SwitchWithS Fires The Stream Of The Start Of The Transaction``() =
        task {
            let first = sinkS<int>()
            let second = sinkS<int>()
            let selected = sinkC false
            let selectedBehavior = sinkB false
            let out = List<_>()
            let behaviorOut = List<_>()
            let select isSecond = if isSecond then second else first
            use _listener = selected |> switchWithS select |> listenS out.Add

            use _behaviorListener =
                selectedBehavior |> switchWithSB select |> listenS behaviorOut.Add

            first |> sendS 1

            runT (fun () ->
                selected |> sendC true
                selectedBehavior |> sendB true
                first |> sendS 2
                second |> sendS 3)

            second |> sendS 4
            first |> sendS 5
            do! Expect.Sequence([ 1; 2; 4 ], out)
            do! Expect.Sequence([ 1; 2; 4 ], behaviorOut)
        }

    [<Test>]
    member _.``SwitchWithB Follows The Selected Behavior``() =
        task {
            let first = sinkC 1
            let second = sinkC 10
            let selected = sinkB false
            let select isSecond = if isSecond then second else first
            let behavior = selected |> switchWithBB select
            let cell = selected |> switchWithCB select
            let ofCell = constantC true |> switchWithB select
            do! Expect.Equal(1, behavior |> sampleB)
            do! Expect.Equal(1, cell |> sampleC)
            selected |> sendB true
            second |> sendC 11
            do! Expect.Equal(11, behavior |> sampleB)
            do! Expect.Equal(11, cell |> sampleC)
            do! Expect.Equal(11, ofCell |> sampleB)
        }

    [<Test>]
    member _.``Test Map With SwitchC``() =
        task {
            let list1 = [| Test(0); Test(1); Test(2); Test(3); Test(4) |]
            let list2 = [| Test(5); Test(6); Test(7); Test(8); Test(9) |]
            let cellSink = sinkC list1

            let cell =
                cellSink
                |> mapC ((Seq.map (fun o -> o.Value)) >> liftAllC id)
                |> mapC id
                |> switchC

            let streamOutput = List<_>()
            let listener = cell |> updatesC |> listenS streamOutput.Add
            let cellOutput = List<_>()
            let secondListener = cell |> listenC cellOutput.Add
            list1[2].Value |> sendC 12
            list2[1].Value |> sendC 16
            list1[4].Value |> sendC 14

            runT (fun () ->
                list2[2].Value |> sendC 17
                list1[0].Value |> sendC 10
                cellSink |> sendC list2)

            list1[3].Value |> sendC 13
            list2[3].Value |> sendC 18
            secondListener |> unlistenL
            listener |> unlistenL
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
            let cellSink = sinkC 0
            let firstCell = constantC <| constantC 1
            let secondCell = firstCell |> mapC (fun cell -> (cell, cellSink) |> lift2C (+))
            let listener = secondCell |> switchC |> listenC out.Add
            cellSink |> sendC 2
            cellSink |> sendC 4
            listener |> unlistenL
        }

    [<Test>]
    member _.``Test Lazy Cell Creation``() =
        task {
            let out = List<_>()
            let streamSink = sinkS ()
            let cell = constantC 1 |> mapC (fun _ -> streamSink |> holdS 0)
            streamSink |> sendS 1
            let listener = cell |> switchC |> listenC out.Add
            streamSink |> sendS 3
            streamSink |> sendS 5
            listener |> unlistenL
            do! Expect.Sequence([ 1; 3; 5 ], out)
        }

    [<Test>]
    member _.``Test Cell Values With Previous``() =
        task {
            let streamSink = sinkS ()
            let cell = streamSink |> holdS 0
            let out = List<_>()

            let listener =
                runT (fun () ->
                    let stream =
                        (cell |> updatesC |> snapshotC cell (fun c p -> (c, Some p)),
                         constantLazyC (cell |> sampleLazyC) |> valuesC |> mapS (fun c -> (c, None)))
                        |> orElseS

                    stream |> listenS out.Add)

            streamSink |> sendS 1
            streamSink |> sendS 2
            streamSink |> sendS 3
            streamSink |> sendS 4
            listener |> unlistenL
            do! Expect.Sequence([ (0, None); (1, Some 0); (2, Some 1); (3, Some 2); (4, Some 3) ], out)
        }

    [<Test>]
    member _.``Test Cell Values With Previous Having Initial Update``() =
        task {
            let streamSink = sinkS ()
            let cell = streamSink |> holdS 0
            let out = List<_>()

            let listener =
                runT (fun () ->
                    let stream =
                        (cell |> updatesC |> snapshotC cell (fun c p -> (c, Some p)),
                         constantLazyC (cell |> sampleLazyC) |> valuesC |> mapS (fun c -> (c, None)))
                        |> orElseS

                    streamSink |> sendS 1
                    stream |> listenS out.Add)

            streamSink |> sendS 2
            streamSink |> sendS 3
            streamSink |> sendS 4
            streamSink |> sendS 5
            listener |> unlistenL
            do! Expect.Sequence([ (1, Some 0); (2, Some 1); (3, Some 2); (4, Some 3); (5, Some 4) ], out)
        }

    [<Test>]
    member _.``Test Loop And SwitchC Error``() =
        task {
            let e =
                try
                    loopWithNoCapturesC (fun c ->
                        let streamSink = sinkS ()
                        let cell = streamSink |> holdS (Inner.create (c |> sampleLazyC))
                        cell |> mapC (fun o -> o.c) |> switchC)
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
                    let streamSink = sinkS ()
                    let cell = streamSink |> holdS (Inner.create (c |> sampleLazyC))
                    struct (cell |> mapC (fun o -> o.c) |> switchC |> valuesC |> holdS 3, (cell, streamSink)))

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
            let cellSink = sinkC 1
            let behaviorSink = sinkB 10
            let sumBehavior = lift2B (+) (cellSink, behaviorSink)
            let doubledBehavior = cellSink |> mapB ((*) 2)
            let appliedBehavior = cellSink |> applyB (constantB (fun v -> v + 100))

            cellSink |> sendC 2
            let afterCell = sumBehavior |> sampleB
            behaviorSink |> sendB 20

            do! Expect.Equal(12, afterCell)
            do! Expect.Equal(22, sumBehavior |> sampleB)
            do! Expect.Equal(2, cellSink |> sampleB)
            do! Expect.Equal(4, doubledBehavior |> sampleB)
            do! Expect.Equal(102, appliedBehavior |> sampleB)
        }

    // orElseStreams takes a cell of each type of list, with no map: an F# list, a ResizeArray, and
    // an ImmutableArray, which is a struct.
    [<Test>]
    member _.``orElseStreams gives the first firing of the earliest item for each type of list``() =
        task {
            let firstStreamSink = sinkS<string>()
            let secondStreamSink = sinkS<string>()
            let ofListCellSink = sinkC [ firstStreamSink; secondStreamSink ]

            let ofResizeArrayCellSink =
                sinkC (ResizeArray [ secondStreamSink; firstStreamSink ])

            let ofImmutableArrayCellSink =
                sinkC (Collections.Immutable.ImmutableArray.Create(firstStreamSink, secondStreamSink))

            let fromList = ResizeArray<string>()
            let fromResizeArray = ResizeArray<string>()
            let fromImmutableArray = ResizeArray<string>()
            let selector (thirdStreamSink: StreamSink<string>) : Stream<string> = thirdStreamSink
            use _ = ofListCellSink |> Cell.orElseStreams selector |> listenS fromList.Add

            use _ =
                ofResizeArrayCellSink
                |> Cell.orElseStreams selector
                |> listenS fromResizeArray.Add

            use _ =
                ofImmutableArrayCellSink
                |> Cell.orElseStreams selector
                |> listenS fromImmutableArray.Add

            runT (fun () ->
                secondStreamSink |> sendS "b"
                firstStreamSink |> sendS "a")

            ofListCellSink |> sendC [ secondStreamSink ]
            firstStreamSink |> sendS "a after it left"

            do! Expect.Sequence([ "a" ], fromList)
            do! Expect.Sequence([ "b"; "a after it left" ], fromResizeArray)
            do! Expect.Sequence([ "a"; "a after it left" ], fromImmutableArray)
        }

    // mergeStreams gives each firing of a transaction in one collection. Two items that give one
    // stream give its firing one time.
    [<Test>]
    member _.``mergeStreams gives each firing of a transaction for each type of collection``() =
        task {
            let firstStreamSink = sinkS<string>()
            let secondStreamSink = sinkS<string>()
            let ofListCellSink = sinkC [ firstStreamSink; secondStreamSink; firstStreamSink ]
            let ofSetCellSink = sinkC (Set.ofList [ "a"; "b" ])
            let fromList = ResizeArray<string list>()
            let fromSet = ResizeArray<string list>()

            use _ =
                ofListCellSink
                |> Cell.mergeStreams (fun streamSink -> streamSink :> Stream<string>)
                |> listenS (List.ofSeq >> fromList.Add)

            use _ =
                ofSetCellSink
                |> Cell.mergeStreams (fun name ->
                    if name = "a" then
                        firstStreamSink :> Stream<string>
                    else
                        secondStreamSink)
                |> listenS (List.ofSeq >> fromSet.Add)

            runT (fun () ->
                secondStreamSink |> sendS "b"
                firstStreamSink |> sendS "a")

            ofSetCellSink |> sendC (Set.ofList [ "b" ])
            firstStreamSink |> sendS "a again"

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
