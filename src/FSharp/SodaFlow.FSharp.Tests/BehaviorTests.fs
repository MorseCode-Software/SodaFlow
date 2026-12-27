module SodaFlow.FSharp.Tests.Behavior

open System
open System.Collections.Generic
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

type private TestObject(n1: int, n2: int) =
    let removeStreamSink = sinkS ()
    let changeNumber1StreamSink = sinkS ()
    let changeNumber2StreamSink = sinkS ()
    let number1Cell = changeNumber1StreamSink |> holdS n1
    let number2Cell = changeNumber2StreamSink |> holdS n2

    member val RemoveStream: Stream<unit> = upcast removeStreamSink
    member _.Number1Cell = number1Cell
    member _.Number2Cell = number2Cell
    member val BothNumbersCell = (number1Cell, number2Cell) |> lift2C (fun n1 n2 -> (n1, n2))

    member _.Remove() = removeStreamSink |> sendS ()
    member _.ChangeNumber1 n = changeNumber1StreamSink |> sendS n
    member _.ChangeNumber2 n = changeNumber2StreamSink |> sendS n

type private Sc =
    { a: char option
      b: char option
      sw: Cell<char> option }

type private Sc2 = { c: CellSink<int> }

type private Ss =
    { a: char
      b: char
      sw: Stream<char> option }

type private Ss2 = { s: StreamSink<int> }

type private Test(initialValue: int) =
    member val Value = sinkB initialValue

type ``Behavior Tests``() =

    [<Test>]
    member _.``Test Hold``() =
        task {
            let streamSink = sinkS ()
            let cell = streamSink |> holdS 0
            let out = List<_>()
            let listener = cell |> listenC out.Add
            streamSink |> sendS 2
            streamSink |> sendS 9
            listener |> unlistenL
            do! Expect.Sequence([ 0; 2; 9 ], out)
        }

    [<Test>]
    member _.``Test Send Null``() =
        task {
            let cellSink = sinkC ""
            let out = List<_>()
            let listener = cellSink |> listenC out.Add
            cellSink |> sendC "0"
            cellSink |> sendC null
            cellSink |> sendC "1"
            listener |> unlistenL
            do! Expect.Sequence([ ""; "0"; null; "1" ], out)
        }

    [<Test>]
    member _.``Test Hold Updates``() =
        task {
            let streamSink = sinkS ()
            let cell = streamSink |> holdS 0
            let out = List<_>()
            let listener = cell |> updatesC |> listenS out.Add
            streamSink |> sendS 2
            streamSink |> sendS 9
            listener |> unlistenL
            do! Expect.Sequence([ 2; 9 ], out)
        }

    [<Test>]
    member _.``Test Snapshot``() =
        task {
            let behaviorSink = sinkB 0
            let triggerStreamSink = sinkS ()
            let out = List<_>()

            let listener =
                triggerStreamSink
                |> snapshotB behaviorSink (fun x y -> (string x) + " " + (string y))
                |> listenS out.Add

            triggerStreamSink |> sendS 100L
            behaviorSink |> sendB 2
            triggerStreamSink |> sendS 200L
            behaviorSink |> sendB 9
            behaviorSink |> sendB 1
            triggerStreamSink |> sendS 300L
            listener |> unlistenL
            do! Expect.Sequence([ "100 0"; "200 2"; "300 1" ], out)
        }

    [<Test>]
    member _.``Test Listen``() =
        task {
            let cellSink = sinkC 9
            let out = List<_>()
            let listener = cellSink |> listenC out.Add
            cellSink |> sendC 2
            cellSink |> sendC 7
            listener |> unlistenL
            do! Expect.Sequence([ 9; 2; 7 ], out)
        }

    [<Test>]
    member _.``Test ListenOnce``() =
        task {
            let cellSink = sinkC 9
            let out = List<_>()
            let listener = runT (fun () -> cellSink |> valuesC |> listenOnceS out.Add)
            cellSink |> sendC 2
            cellSink |> sendC 7
            listener |> unlistenL
            do! Expect.Sequence([ 9 ], out)
        }

    [<Test>]
    member _.``Test ListenOnce Updates``() =
        task {
            let cellSink = sinkC 9
            let out = List<_>()
            let listener = runT (fun () -> cellSink |> updatesC |> listenOnceS out.Add)
            cellSink |> sendC 2
            cellSink |> sendC 7
            listener |> unlistenL
            do! Expect.Sequence([ 2 ], out)
        }

    [<Test>]
    member _.``Test ListenOnceAsync``() =
        task {
            let cellSink = sinkC 9
            let! result = runT (fun () -> cellSink |> valuesC |> listenOnceAsyncS)
            cellSink |> sendC 2
            cellSink |> sendC 7
            do! Expect.Equal(9, result)
        }

    [<Test>]
    member _.``Test Updates``() =
        task {
            let cellSink = sinkC 9
            let out = List<_>()
            use _l = cellSink |> updatesC |> listenS out.Add
            cellSink |> sendC 2
            cellSink |> sendC 7
            do! Expect.Sequence([ 2; 7 ], out)
        }

    [<Test>]
    member _.``Test Values``() =
        task {
            let cellSink = sinkC 9
            let out = List<_>()
            use _l = runT (fun () -> cellSink |> valuesC |> listenS out.Add)
            cellSink |> sendC 2
            cellSink |> sendC 7
            do! Expect.Sequence([ 9; 2; 7 ], out)
        }

    [<Test>]
    member _.``Test CellLoop Complex``() =
        task {
            let streamSink = sinkS ()
            let addItemStreamSink = sinkS ()
            let removeItemsStreamSink = sinkS ()

            let listCell =
                loopWithNoCapturesC (fun listCell ->
                    ((addItemStreamSink, (streamSink |> mapS (fun v -> v, v)))
                     |> orElseS
                     |> mapS (fun o -> (fun c -> Seq.append c [ (TestObject o) ] |> Array.ofSeq)),
                     removeItemsStreamSink
                     |> mapS (fun o -> (fun c -> c |> Seq.except o |> Array.ofSeq)))
                    |> mergeS (fun f g -> (fun c -> f c |> g))
                    |> snapshotC listCell id
                    |> holdS Array.empty)

            let secondListener =
                runT (fun () ->
                    listCell
                    |> valuesC
                    |> listenS (fun c ->
                        postT (fun () ->
                            if c.Length > 0 then
                                let n1, n2 = (c |> Array.last).BothNumbersCell |> sampleC

                                if n1 = 9 && n2 = 9 then
                                    addItemStreamSink |> sendS (0, 0))))

            let _yo =
                Seq.map (fun (o: TestObject) -> o.RemoveStream |> mapToS [| o |])
                >> mergeAllS Array.append

            let thirdListener =
                runT (fun () ->
                    listCell
                    |> mapC (Seq.map (fun o -> o.RemoveStream |> mapToS [| o |]) >> mergeAllS Array.append)
                    |> switchS
                    |> listenS (fun o -> postT (fun () -> removeItemsStreamSink |> sendS o)))

            let fourthListener =
                runT (fun () ->
                    listCell
                    |> mapC (fun c ->
                        if c.Length > 0 then
                            ((c |> Array.last).Number1Cell, (c |> Array.last).Number2Cell)
                            |> lift2C (fun x y -> x = 9 && y = 9)
                            |> updatesC
                        else
                            neverS ())
                    |> switchS
                    |> filterS id
                    |> listenS (fun _ -> postT (fun () -> addItemStreamSink |> sendS (0, 0))))

            let out = List<_>()

            let listener =
                listCell
                |> mapC (fun c ->
                    c
                    |> Seq.map (fun o -> (o.Number1Cell, o.Number2Cell) |> lift2C (fun x y -> x, y))
                    |> liftAllC id)
                |> switchC
                |> listenC out.Add

            addItemStreamSink |> sendS (5, 2)
            addItemStreamSink |> sendS (9, 2)
            (listCell |> sampleC |> (fun o -> o[0])).Remove()
            addItemStreamSink |> sendS (2, 9)
            (listCell |> sampleC |> (fun o -> o[1])).ChangeNumber1 9
            addItemStreamSink |> sendS (9, 9)
            streamSink |> sendS 5
            streamSink |> sendS 9

            runT (fun () ->
                addItemStreamSink |> sendS (5, 5)
                streamSink |> sendS 5)

            (listCell |> sampleC |> (fun o -> o[8])).ChangeNumber2 9
            (listCell |> sampleC |> (fun o -> o[8])).ChangeNumber1 9
            listener |> unlistenL
            secondListener |> unlistenL
            thirdListener |> unlistenL
            fourthListener |> unlistenL

            let expected =
                [| Array.empty
                   [| (5, 2) |]
                   [| (5, 2); (9, 2) |]
                   [| (9, 2) |]
                   [| (9, 2); (2, 9) |]
                   [| (9, 2); (9, 9) |]
                   [| (9, 2); (9, 9); (0, 0) |]
                   [| (9, 2); (9, 9); (0, 0); (9, 9) |]
                   [| (9, 2); (9, 9); (0, 0); (9, 9); (0, 0) |]
                   [| (9, 2); (9, 9); (0, 0); (9, 9); (0, 0); (5, 5) |]
                   [| (9, 2); (9, 9); (0, 0); (9, 9); (0, 0); (5, 5); (9, 9) |]
                   [| (9, 2); (9, 9); (0, 0); (9, 9); (0, 0); (5, 5); (9, 9); (0, 0) |]
                   [| (9, 2); (9, 9); (0, 0); (9, 9); (0, 0); (5, 5); (9, 9); (0, 0); (5, 5) |]
                   [| (9, 2); (9, 9); (0, 0); (9, 9); (0, 0); (5, 5); (9, 9); (0, 0); (5, 9) |]
                   [| (9, 2); (9, 9); (0, 0); (9, 9); (0, 0); (5, 5); (9, 9); (0, 0); (9, 9) |]
                   [| (9, 2)
                      (9, 9)
                      (0, 0)
                      (9, 9)
                      (0, 0)
                      (5, 5)
                      (9, 9)
                      (0, 0)
                      (9, 9)
                      (0, 0) |] |]

            do! Expect.Equal(expected.Length, out.Count)

            for i in 0 .. expected.Length - 1 do
                let e = expected[i]
                let o = out[i]
                do! Expect.Equal(e.Length, o.Count)

                for j in 0 .. e.Length - 1 do
                    do! Expect.Equal(e[j], o[j])
        }

    [<Test>]
    member _.``Test CellLoop``() =
        task {
            let streamSink = sinkS ()

            let cell =
                loopWithNoCapturesC (fun cell -> streamSink |> snapshotC cell (+) |> holdS 1)

            let out = List<_>()
            let listener = cell |> listenC out.Add
            streamSink |> sendS 3
            streamSink |> sendS 4
            streamSink |> sendS 7
            streamSink |> sendS 8
            listener |> unlistenL
            do! Expect.Sequence([ 1; 4; 8; 15; 23 ], out)
        }

    [<Test>]
    member _.``Test CellLoop Throws Exception``() =
        task {
            let actual =
                try
                    let streamSink = sinkS ()

                    let cell =
                        loopWithNoCapturesC (fun cell ->
                            (cell |> updatesC |> filterS (fun v -> v % 2 = 0) |> mapS ((+) 1), streamSink)
                            |> mergeS (fun _ r -> r)
                            |> holdS 1)

                    let out = List<_>()
                    let listener = cell |> listenC out.Add
                    streamSink |> sendS 3
                    streamSink |> sendS 4
                    streamSink |> sendS 7
                    streamSink |> sendS 8
                    listener |> unlistenL
                    None
                with
                | :? AggregateException as e ->
                    e.InnerExceptions |> Seq.tryFind (fun e -> e :? DependencyCycleException)
                | e -> Some e

            do!
                actual
                |> assertExceptionExists (fun e -> Expect.True((e :? DependencyCycleException), e.GetType().Name))
        }

    [<Test>]
    member _.``Test CellLoop SwitchS``() =
        task {
            let addStreamSink = sinkS ()

            let cell: Cell<TestObject[]> =
                loopWithNoCapturesC (fun cell ->
                    (cell
                     |> mapC (Seq.map (fun o -> o.RemoveStream |> mapToS [| o |]) >> mergeAllS Array.append)
                     |> switchS
                     |> mapS Array.except,
                     (addStreamSink |> mapS Array.singleton |> mapS Array.append))
                    |> mergeS (>>)
                    |> snapshotC cell (<|)
                    |> holdS Array.empty)

            let out = List<_>()
            let listener = cell |> listenC (out.Add << Array.length)
            let t1 = TestObject(1, 1)
            addStreamSink |> sendS t1
            let t2 = TestObject(2, 2)
            addStreamSink |> sendS t2
            let t3 = TestObject(3, 3)
            addStreamSink |> sendS t3
            t2.Remove()
            let t4 = TestObject(4, 4)

            runT (fun () ->
                addStreamSink |> sendS t4
                t3.Remove())

            let t5 = TestObject(5, 5)
            addStreamSink |> sendS t5
            listener |> unlistenL
            do! Expect.Sequence([ 0; 1; 2; 3; 2; 2; 3 ], out)
        }

    [<Test>]
    member _.``Test Cell Values``() =
        task {
            let cellSink = sinkC 9
            let out = List<_>()
            let listener = runT (fun () -> cellSink |> valuesC |> listenS out.Add)
            cellSink |> sendC 2
            cellSink |> sendC 7
            listener |> unlistenL
            do! Expect.Sequence([ 9; 2; 7 ], out)
        }

    // A Values stream from a transaction that sent a value before this fires with the value from
    // that transaction. It does not fire with the value that the cell held at the start. A second
    // Values stream from the handler of the first one must see the same value. It must not miss
    // that value because it attached in the middle of the transaction.
    [<Test>]
    member _.``Test Values Attached Late``() =
        task {
            let cellSink = sinkC 9
            let out = List<_>()
            let mutable l2 = None

            let listener =
                runT (fun () ->
                    cellSink |> sendC 5

                    cellSink
                    |> valuesC
                    |> listenS (fun _ ->
                        if l2.IsNone then
                            l2 <- Some(cellSink |> valuesC |> listenS out.Add)))

            cellSink |> sendC 2
            cellSink |> sendC 7
            listener |> unlistenL
            l2 |> Option.iter unlistenL
            do! Expect.Sequence([ 5; 2; 7 ], out)
        }

    [<Test>]
    member _.``Test Cell Values No Transaction``() =
        task {
            let cellSink = sinkC 9
            do! Expect.Throws<InvalidOperationException>(fun () -> cellSink |> valuesC |> ignore)
        }

    [<Test>]
    member _.``Test Value No Transaction``() =
        task {
            let behaviorSink = sinkB 9
            do! Expect.Throws<InvalidOperationException>(fun () -> behaviorSink |> Operational.value |> ignore)
        }

    [<Test>]
    member _.``Test Value Then Map``() =
        task {
            let behaviorSink = sinkB 9
            let out = List<_>()

            let listener =
                runT (fun () -> behaviorSink |> Operational.value |> mapS ((+) 100) |> listenS out.Add)

            behaviorSink |> sendB 2
            behaviorSink |> sendB 7
            listener |> unlistenL
            do! Expect.Sequence([ 109; 102; 107 ], out)
        }

    [<Test>]
    member _.``Test Cell Values Then Map``() =
        task {
            let cellSink = sinkC 9
            let out = List<_>()

            let listener =
                runT (fun () -> cellSink |> valuesC |> mapS ((+) 100) |> listenS out.Add)

            cellSink |> sendC 2
            cellSink |> sendC 7
            listener |> unlistenL
            do! Expect.Sequence([ 109; 102; 107 ], out)
        }

    [<Test>]
    member _.``Test Value Then Merge``() =
        task {
            let firstBehaviorSink = sinkB 9
            let secondBehaviorSink = sinkB 2
            let out = List<_>()

            let listener =
                runT (fun () ->
                    (firstBehaviorSink |> Operational.value, secondBehaviorSink |> Operational.value)
                    |> mergeS (+)
                    |> listenS out.Add)

            firstBehaviorSink |> sendB 1
            secondBehaviorSink |> sendB 4

            runT (fun () ->
                firstBehaviorSink |> sendB 7
                secondBehaviorSink |> sendB 5)

            listener |> unlistenL
            do! Expect.Sequence([ 11; 1; 4; 12 ], out)
        }

    [<Test>]
    member _.``Test Cell Values Then Merge``() =
        task {
            let firstCellSink = sinkC 9
            let secondCellSink = sinkC 2
            let out = List<_>()

            let listener =
                runT (fun () ->
                    (firstCellSink |> valuesC, secondCellSink |> valuesC)
                    |> mergeS (+)
                    |> listenS out.Add)

            firstCellSink |> sendC 1
            secondCellSink |> sendC 4

            runT (fun () ->
                firstCellSink |> sendC 7
                secondCellSink |> sendC 5)

            listener |> unlistenL
            do! Expect.Sequence([ 11; 1; 4; 12 ], out)
        }

    [<Test>]
    member _.``Test Value Then Filter``() =
        task {
            let behaviorSink = sinkB 9
            let out = List<_>()

            let listener =
                runT (fun () ->
                    behaviorSink
                    |> Operational.value
                    |> filterS (fun x -> x % 2 <> 0)
                    |> listenS out.Add)

            behaviorSink |> sendB 2
            behaviorSink |> sendB 7
            listener |> unlistenL
            do! Expect.Sequence([ 9; 7 ], out)
        }

    [<Test>]
    member _.``Test Cell Values Then Filter``() =
        task {
            let cellSink = sinkC 9
            let out = List<_>()

            let listener =
                runT (fun () -> cellSink |> valuesC |> filterS (fun x -> x % 2 <> 0) |> listenS out.Add)

            cellSink |> sendC 2
            cellSink |> sendC 7
            listener |> unlistenL
            do! Expect.Sequence([ 9; 7 ], out)
        }

    [<Test>]
    member _.``Test Value Then Once``() =
        task {
            let behaviorSink = sinkB 9
            let out = List<_>()

            let listener =
                runT (fun () -> behaviorSink |> Operational.value |> onceS |> listenS out.Add)

            behaviorSink |> sendB 2
            behaviorSink |> sendB 7
            listener |> unlistenL
            do! Expect.Sequence([ 9 ], out)
        }

    [<Test>]
    member _.``Test Cell Values Then Once``() =
        task {
            let cellSink = sinkC 9
            let out = List<_>()
            let listener = runT (fun () -> cellSink |> valuesC |> onceS |> listenS out.Add)
            cellSink |> sendC 2
            cellSink |> sendC 7
            listener |> unlistenL
            do! Expect.Sequence([ 9 ], out)
        }

    [<Test>]
    member _.``Test Value Then Late Listen``() =
        task {
            let behaviorSink = sinkB 9
            let out = List<_>()
            let valueStream = runT (fun () -> behaviorSink |> Operational.value)
            behaviorSink |> sendB 8
            let listener = valueStream |> listenS out.Add
            behaviorSink |> sendB 2
            behaviorSink |> sendB 7
            listener |> unlistenL
            do! Expect.Sequence([ 2; 7 ], out)
        }

    [<Test>]
    member _.``Test Cell Values Then Late Listen``() =
        task {
            let cellSink = sinkC 9
            let out = List<_>()
            let valueStream = runT (fun () -> cellSink |> valuesC)
            cellSink |> sendC 8
            let listener = valueStream |> listenS out.Add
            cellSink |> sendC 2
            cellSink |> sendC 7
            listener |> unlistenL
            do! Expect.Sequence([ 2; 7 ], out)
        }

    [<Test>]
    member _.``Test Map``() =
        task {
            let cellSink = sinkC 6
            let out = List<_>()
            let listener = cellSink |> mapC string |> listenC out.Add
            cellSink |> sendC 8
            listener |> unlistenL
            do! Expect.Sequence([ "6"; "8" ], out)
        }

    [<Test>]
    member _.``Test Map Late Listen``() =
        task {
            let cellSink = sinkC 6
            let out = List<_>()
            let cell = cellSink |> mapC string
            cellSink |> sendC 2
            let listener = cell |> listenC out.Add
            cellSink |> sendC 8
            listener |> unlistenL
            do! Expect.Sequence([ "2"; "8" ], out)
        }

    [<Test>]
    member _.``Test Calm``() =
        task {
            let cellSink = sinkC 2
            let out = List<_>()
            let listener = cellSink |> calmC |> listenC out.Add
            cellSink |> sendC 2
            cellSink |> sendC 2
            cellSink |> sendC 4
            cellSink |> sendC 2
            cellSink |> sendC 4
            cellSink |> sendC 4
            cellSink |> sendC 2
            cellSink |> sendC 2
            listener |> unlistenL
            do! Expect.Sequence([ 2; 4; 2; 4; 2 ], out)
        }

    [<Test>]
    member _.``Test Calm 2``() =
        task {
            let cellSink = sinkC 2
            let out = List<_>()
            let listener = cellSink |> calmC |> listenC out.Add
            cellSink |> sendC 4
            cellSink |> sendC 2
            cellSink |> sendC 4
            cellSink |> sendC 4
            cellSink |> sendC 2
            cellSink |> sendC 2
            listener |> unlistenL
            do! Expect.Sequence([ 2; 4; 2; 4; 2 ], out)
        }

    [<Test>]
    member _.``Test Apply``() =
        task {
            let functionCellSink = sinkC (fun x -> "1 " + string x)
            let argumentCellSink = sinkC 5L
            let out = List<_>()
            let listener = argumentCellSink |> applyC functionCellSink |> listenC out.Add
            functionCellSink |> sendC (fun x -> "12 " + string x)
            argumentCellSink |> sendC 6L
            listener |> unlistenL
            do! Expect.Sequence([ "1 5"; "12 5"; "12 6" ], out)
        }

    [<Test>]
    member _.``Test Lift``() =
        task {
            let firstCellSink = sinkC 1
            let secondCellSink = sinkC 5L
            let out = List<_>()

            let listener =
                (firstCellSink, secondCellSink)
                |> lift2C (fun x y -> string x + " " + string y)
                |> listenC out.Add

            firstCellSink |> sendC 12
            secondCellSink |> sendC 6L
            listener |> unlistenL
            do! Expect.Sequence([ "1 5"; "12 5"; "12 6" ], out)
        }

    [<Test>]
    member _.``Test Lift Glitch``() =
        task {
            let firstCellSink = sinkC 1
            let thirdCell = firstCellSink |> mapC ((*) 3)
            let fifthCell = firstCellSink |> mapC ((*) 5)
            let cell = (thirdCell, fifthCell) |> lift2C (fun x y -> string x + " " + string y)
            let out = List<_>()
            let listener = cell |> listenC out.Add
            firstCellSink |> sendC 2
            listener |> unlistenL
            do! Expect.Sequence([ "3 5"; "6 10" ], out)
        }

    [<Test>]
    member _.``Test Lift From Simultaneous``() =
        task {
            let firstCellSink, secondCellSink =
                runT (fun () ->
                    let firstCellSink = sinkC 3
                    let secondCellSink = sinkC 5
                    secondCellSink |> sendC 7
                    (firstCellSink, secondCellSink))

            let out = List<_>()
            let listener = (firstCellSink, secondCellSink) |> lift2C (+) |> listenC out.Add
            listener |> unlistenL
            do! Expect.Sequence([ 10 ], out)
        }

    [<Test>]
    member _.``Test Hold Is Delayed``() =
        task {
            let streamSink = sinkS ()
            let cell = streamSink |> holdS 0
            let pairStream = streamSink |> snapshotC cell (fun a b -> string a + " " + string b)
            let out = List<_>()
            let listener = pairStream |> listenS out.Add
            streamSink |> sendS 2
            streamSink |> sendS 3
            listener |> unlistenL
            do! Expect.Sequence([ "2 0"; "3 2" ], out)
        }

    [<Test>]
    member _.``Test SwitchC``() =
        task {
            let sscStreamSink = sinkS<Sc>()
            let firstCell = sscStreamSink |> mapS (fun s -> s.a) |> filterSomeS |> holdS 'A'
            let secondCell = sscStreamSink |> mapS (fun s -> s.b) |> filterSomeS |> holdS 'a'

            let cswCell =
                sscStreamSink |> mapS (fun s -> s.sw) |> filterSomeS |> holdS firstCell

            let outCell = cswCell |> switchC
            let out = List<_>()
            let listener = outCell |> listenC out.Add

            sscStreamSink
            |> sendS
                { a = Option.Some 'B'
                  b = Option.Some 'b'
                  sw = Option.None }

            sscStreamSink
            |> sendS
                { a = Option.Some 'C'
                  b = Option.Some 'c'
                  sw = Option.Some secondCell }

            sscStreamSink
            |> sendS
                { a = Option.Some 'D'
                  b = Option.Some 'd'
                  sw = Option.None }

            sscStreamSink
            |> sendS
                { a = Option.Some 'E'
                  b = Option.Some 'e'
                  sw = Option.Some firstCell }

            sscStreamSink
            |> sendS
                { a = Option.Some 'F'
                  b = Option.Some 'f'
                  sw = Option.None }

            sscStreamSink
            |> sendS
                { a = Option.None
                  b = Option.None
                  sw = Option.Some secondCell }

            sscStreamSink
            |> sendS
                { a = Option.None
                  b = Option.None
                  sw = Option.Some firstCell }

            sscStreamSink
            |> sendS
                { a = Option.Some 'G'
                  b = Option.Some 'g'
                  sw = Option.Some secondCell }

            sscStreamSink
            |> sendS
                { a = Option.Some 'H'
                  b = Option.Some 'h'
                  sw = Option.Some firstCell }

            sscStreamSink
            |> sendS
                { a = Option.Some 'I'
                  b = Option.Some 'i'
                  sw = Option.Some firstCell }

            listener |> unlistenL
            do! Expect.Sequence([ 'A'; 'B'; 'c'; 'd'; 'E'; 'F'; 'f'; 'F'; 'g'; 'H'; 'I' ], out)
        }

    [<Test>]
    member _.``Test SwitchC Simultaneous``() =
        task {
            let sc1 = { c = sinkC 0 }
            let cscCellSink = sinkC sc1
            let outCell = cscCellSink |> mapC (fun b -> b.c) |> switchC
            let out = List<_>()
            let listener = outCell |> listenC out.Add
            let sc2 = { c = sinkC 3 }
            let sc3 = { c = sinkC 4 }
            let sc4 = { c = sinkC 7 }
            sc1.c |> sendC 1
            sc1.c |> sendC 2
            cscCellSink |> sendC sc2
            sc1.c |> sendC 3
            sc2.c |> sendC 4
            sc3.c |> sendC 5
            cscCellSink |> sendC sc3
            sc3.c |> sendC 6
            sc3.c |> sendC 7

            runT (fun () ->
                sc3.c |> sendC 2
                cscCellSink |> sendC sc4
                sc4.c |> sendC 8)

            sc4.c |> sendC 9
            listener |> unlistenL
            do! Expect.Sequence([ 0; 1; 2; 3; 4; 5; 6; 7; 8; 9 ], out)
        }

    // A switch stops the listener on the stream it leaves. The switch keeps one mutable listener
    // and points it at the new stream, and that set is what stops the old one.
    [<Test>]
    member _.``a stream switched away from does not reach the output``() =
        task {
            let firstStreamSink = sinkS ()
            let secondStreamSink = sinkS ()
            let selectedCellSink = sinkC (firstStreamSink :> Stream<int>)
            let out = List<_>()
            let listener = selectedCellSink |> switchS |> listenS out.Add

            firstStreamSink |> sendS 1
            selectedCellSink |> sendC secondStreamSink
            firstStreamSink |> sendS 2
            secondStreamSink |> sendS 3
            listener |> unlistenL

            do! Expect.Sequence([ 1; 3 ], out)
        }

    // The same for a cell. switchC goes through switchB, whose commit points the mutable listener
    // at the new behavior.
    [<Test>]
    member _.``a cell switched away from does not reach the output``() =
        task {
            let firstCellSink = sinkC 1
            let secondCellSink = sinkC 10
            let selectedCellSink = sinkC (firstCellSink :> Cell<int>)
            let out = List<_>()
            let listener = selectedCellSink |> switchC |> listenC out.Add

            selectedCellSink |> sendC secondCellSink
            firstCellSink |> sendC 2
            secondCellSink |> sendC 11
            listener |> unlistenL

            do! Expect.Sequence([ 1; 10; 11 ], out)
        }

    [<Test>]
    member _.``Test SwitchS``() =
        task {
            let sssStreamSink = sinkS ()
            let firstStream = sssStreamSink |> mapS (fun s -> s.a)
            let secondStream = sssStreamSink |> mapS (fun s -> s.b)

            let cswCell =
                sssStreamSink |> mapS (fun s -> s.sw) |> filterSomeS |> holdS firstStream

            let outStream = cswCell |> switchS
            let out = List<_>()
            let listener = outStream |> listenS out.Add
            sssStreamSink |> sendS { a = 'A'; b = 'a'; sw = Option.None }
            sssStreamSink |> sendS { a = 'B'; b = 'b'; sw = Option.None }

            sssStreamSink
            |> sendS
                { a = 'C'
                  b = 'c'
                  sw = Option.Some secondStream }

            sssStreamSink |> sendS { a = 'D'; b = 'd'; sw = Option.None }

            sssStreamSink
            |> sendS
                { a = 'E'
                  b = 'e'
                  sw = Option.Some firstStream }

            sssStreamSink |> sendS { a = 'F'; b = 'f'; sw = Option.None }

            sssStreamSink
            |> sendS
                { a = 'G'
                  b = 'g'
                  sw = Option.Some secondStream }

            sssStreamSink
            |> sendS
                { a = 'H'
                  b = 'h'
                  sw = Option.Some firstStream }

            sssStreamSink
            |> sendS
                { a = 'I'
                  b = 'i'
                  sw = Option.Some firstStream }

            listener |> unlistenL
            do! Expect.Sequence([ 'A'; 'B'; 'C'; 'd'; 'e'; 'F'; 'G'; 'h'; 'I' ], out)
        }

    [<Test>]
    member _.``Test SwitchS Simultaneous``() =
        task {
            let ss1 = { s = sinkS () }
            let cssBehaviorSink = sinkB ss1
            let outStream = cssBehaviorSink |> mapB (fun b -> b.s) |> switchSB
            let out = List<_>()
            let listener = outStream |> listenS out.Add
            let ss2 = { s = sinkS () }
            let ss3 = { s = sinkS () }
            let ss4 = { s = sinkS () }
            ss1.s |> sendS 0
            ss1.s |> sendS 1
            ss1.s |> sendS 2
            cssBehaviorSink |> sendB ss2
            ss1.s |> sendS 7
            ss2.s |> sendS 3
            ss2.s |> sendS 4
            ss3.s |> sendS 2
            cssBehaviorSink |> sendB ss3
            ss3.s |> sendS 5
            ss3.s |> sendS 6
            ss3.s |> sendS 7

            runT (fun () ->
                ss3.s |> sendS 8
                cssBehaviorSink |> sendB ss4
                ss4.s |> sendS 2)

            ss4.s |> sendS 9
            listener |> unlistenL
            do! Expect.Sequence([ 0; 1; 2; 3; 4; 5; 6; 7; 8; 9 ], out)
        }

    [<Test>]
    member _.``Test Lift List``() =
        task {
            let cellSinks = List.init 50 (fun _ -> sinkC 1)
            let sumCell = cellSinks |> liftAllC Seq.sum
            let out = List<_>()

            let _ =
                (use _l = sumCell |> listenC out.Add
                 cellSinks[4] |> sendC 5
                 cellSinks[5] |> sendC 5

                 runT (fun () ->
                     cellSinks[9] |> sendC 5
                     cellSinks[17] |> sendC 5
                     cellSinks[41] |> sendC 5
                     cellSinks[48] |> sendC 5))

            do! Expect.Sequence([ 50; 54; 58; 74 ], out)
        }

    [<Test>]
    member _.``Test Lift Loop List``() =
        task {
            let struct (cell, s) =
                runT (fun () ->
                    let struct (_, (cell, s)) =
                        loopC (fun c1 ->
                            let firstCellSink = sinkC 1

                            let struct (_, (cell, s)) =
                                loopC (fun c2 ->
                                    let secondCellSink = sinkC 1

                                    let struct (_, (cell, s)) =
                                        loopC (fun c3 ->
                                            let thirdCellSink = sinkC 1

                                            let struct (_, (cell, s)) =
                                                loopC (fun c4 ->
                                                    let fourthCellSink = sinkC 1

                                                    let struct (_, (cell, cellSink)) =
                                                        loopC (fun c5 ->
                                                            let fifthCellSink = sinkC 1

                                                            struct (fifthCellSink,
                                                                    ([| c1; c2; c3; c4; c5 |] |> liftAllC Seq.sum,
                                                                     fifthCellSink)))

                                                    struct (fourthCellSink, (cell, [| cellSink; fourthCellSink |])))

                                            struct (thirdCellSink, (cell, s |> Array.append [| thirdCellSink |])))

                                    struct (secondCellSink, (cell, s |> Array.append [| secondCellSink |])))

                            struct (firstCellSink, (cell, s |> Array.append [| firstCellSink |])))

                    struct (cell, s))

            let out = List<_>()
            let listener = cell |> listenC out.Add
            s[2] |> sendC 5
            s[3] |> sendC 5

            runT (fun () ->
                s[1] |> sendC 5
                s[4] |> sendC 5)

            listener |> unlistenL
            do! Expect.Sequence([ 5; 9; 13; 21 ], out)
        }

    [<Test>]
    member _.``Test Lift List Large``() =
        task {
            let cellSinks = List.init 500 (fun _ -> sinkC 1)
            let sumCell = cellSinks |> liftAllC Seq.sum
            let out = List<_>()
            let listener = sumCell |> listenC out.Add
            cellSinks[4] |> sendC 5
            cellSinks[5] |> sendC 5

            runT (fun () ->
                cellSinks[9] |> sendC 5
                cellSinks[17] |> sendC 5
                cellSinks[41] |> sendC 5
                cellSinks[48] |> sendC 5)

            listener |> unlistenL
            do! Expect.Sequence([ 500; 504; 508; 524 ], out)
        }

    [<Test>]
    member _.``Test Lift List Large Many Updates``() =
        task {
            let cellSinks = List.init 500 (fun _ -> sinkC 1)
            let sumCell = cellSinks |> liftAllC Seq.sum
            let out = List<_>()
            let listener = sumCell |> listenC out.Add

            for i = 0 to 99 do
                cellSinks[i * 5] |> sendC 5
                cellSinks[i * 5 + 1] |> sendC 5

                runT (fun () ->
                    cellSinks[i * 5 + 2] |> sendC 5
                    cellSinks[i * 5 + 3] |> sendC 5
                    cellSinks[i * 5 + 4] |> sendC 5)

            listener |> unlistenL

            let expected =
                List.Cons(
                    500,
                    List.concat (List.init 100 (fun i -> [ 500 + 20 * i + 4; 500 + 20 * i + 8; 500 + 20 * i + 20 ]))
                )

            do! Expect.Sequence(expected, out)
        }

    [<Test>]
    member _.``Test Lift Changes While Listening``() =
        task {
            let cellSinks = List.init 50 (fun _ -> sinkC 1)
            let sumCell = cellSinks |> liftAllC Seq.sum
            let out = List<_>()

            let listener =
                runT (fun () ->
                    cellSinks[4] |> sendC 5
                    let listener = sumCell |> listenC out.Add
                    cellSinks[5] |> sendC 5
                    listener)

            cellSinks[9] |> sendC 5

            runT (fun () ->
                cellSinks[17] |> sendC 5
                cellSinks[41] |> sendC 5
                cellSinks[48] |> sendC 5)

            listener.Dispose()
            do! Expect.Sequence([ 58; 62; 74 ], out)
        }

    [<Test>]
    member _.``SwitchC On CellLoop``() =
        task {
            let struct (_, (cell, firstCellSink, secondCellSink, cellSink)) =
                loopC (fun cl ->
                    let firstCellSink = sinkC 1
                    let secondCellSink = sinkC 11
                    let cell = cl |> switchC
                    let cellSink = sinkC (firstCellSink :> Cell<_>)
                    struct (cellSink, (cell, firstCellSink, secondCellSink, cellSink)))

            let out = List<_>()
            let listener = cell |> listenC out.Add
            firstCellSink |> sendC 2
            secondCellSink |> sendC 12

            runT (fun () ->
                firstCellSink |> sendC 3
                secondCellSink |> sendC 13
                cellSink |> sendC (upcast secondCellSink))

            firstCellSink |> sendC 4
            secondCellSink |> sendC 14
            listener |> unlistenL
            do! Expect.Sequence([ 1; 2; 13; 14 ], out)
        }

    [<Test>]
    member _.``SwitchS On BehaviorLoop``() =
        task {
            let struct (_, (stream, firstStreamSink, secondStreamSink, behaviorSink)) =
                loopB (fun bl ->
                    let firstStreamSink = sinkS<int>()
                    let secondStreamSink = sinkS<int>()
                    let stream = bl |> switchSB
                    let behaviorSink = sinkB (firstStreamSink :> Stream<_>)
                    struct (behaviorSink, (stream, firstStreamSink, secondStreamSink, behaviorSink)))

            let out = List<_>()
            let listener = stream |> listenS out.Add
            firstStreamSink |> sendS 2
            secondStreamSink |> sendS 12

            runT (fun () ->
                firstStreamSink |> sendS 3
                secondStreamSink |> sendS 13
                behaviorSink |> sendB (upcast secondStreamSink))

            firstStreamSink |> sendS 4
            secondStreamSink |> sendS 14
            listener |> unlistenL
            do! Expect.Sequence([ 2; 3; 14 ], out)
        }

    [<Test>]
    member _.``SwitchC Catch First``() =
        task {
            let out = List<_>()

            let firstCellSink, secondCellSink, behaviorSink, listener =
                runT (fun () ->
                    let firstCellSink = sinkC 1
                    let secondCellSink = sinkC 11
                    let behaviorSink = sinkB (firstCellSink :> Cell<_>)
                    let cell = behaviorSink |> switchCB
                    firstCellSink |> sendC 2
                    secondCellSink |> sendC 12
                    behaviorSink |> sendB (upcast secondCellSink)
                    let listener = cell |> listenC out.Add
                    (firstCellSink, secondCellSink, behaviorSink, listener))

            firstCellSink |> sendC 3
            secondCellSink |> sendC 13

            runT (fun () ->
                firstCellSink |> sendC 4
                secondCellSink |> sendC 14
                behaviorSink |> sendB (upcast firstCellSink))

            firstCellSink |> sendC 5
            secondCellSink |> sendC 15
            listener |> unlistenL
            do! Expect.Sequence([ 12; 13; 4; 5 ], out)
        }

    [<Test>]
    member _.``SwitchS Catch First``() =
        task {
            let out = List<_>()

            let firstStreamSink, secondStreamSink, behaviorSink, listener =
                runT (fun () ->
                    let firstStreamSink = sinkS<int>()
                    let secondStreamSink = sinkS<int>()
                    let behaviorSink = sinkB (firstStreamSink :> Stream<_>)
                    let stream = behaviorSink |> switchSB
                    firstStreamSink |> sendS 2
                    secondStreamSink |> sendS 12
                    behaviorSink |> sendB (upcast secondStreamSink)
                    let listener = stream |> listenS out.Add
                    (firstStreamSink, secondStreamSink, behaviorSink, listener))

            firstStreamSink |> sendS 3
            secondStreamSink |> sendS 13

            runT (fun () ->
                firstStreamSink |> sendS 4
                secondStreamSink |> sendS 14
                behaviorSink |> sendB (upcast firstStreamSink))

            firstStreamSink |> sendS 5
            secondStreamSink |> sendS 15
            listener |> unlistenL
            do! Expect.Sequence([ 2; 13; 14; 5 ], out)
        }

    [<Test>]
    member _.``SwitchS Catch First Before``() =
        task {
            let out = List<_>()

            let firstStreamSink, secondStreamSink, behaviorSink, listener =
                runT (fun () ->
                    let firstStreamSink = sinkS<int>()
                    let secondStreamSink = sinkS<int>()
                    let behaviorSink = sinkB (firstStreamSink :> Stream<_>)
                    firstStreamSink |> sendS 2
                    secondStreamSink |> sendS 12
                    behaviorSink |> sendB (upcast secondStreamSink)
                    let stream = behaviorSink |> switchSB
                    let listener = stream |> listenS out.Add
                    (firstStreamSink, secondStreamSink, behaviorSink, listener))

            firstStreamSink |> sendS 3
            secondStreamSink |> sendS 13

            runT (fun () ->
                firstStreamSink |> sendS 4
                secondStreamSink |> sendS 14
                behaviorSink |> sendB (upcast firstStreamSink))

            firstStreamSink |> sendS 5
            secondStreamSink |> sendS 15
            listener |> unlistenL
            do! Expect.Sequence([ 2; 13; 14; 5 ], out)
        }

    [<Test>]
    member _.``Test Lift In SwitchC``() =
        task {
            let list1 = [| Test(0); Test(1); Test(2); Test(3); Test(4) |]
            let list2 = [| Test(5); Test(6); Test(7); Test(8); Test(9) |]
            let behaviorSink = sinkB list1

            let behavior =
                behaviorSink |> mapB ((Seq.map (fun o -> o.Value)) >> liftAllB id) |> switchBB

            let streamOutput = List<_>()
            let listener = behavior |> Operational.updates |> listenS streamOutput.Add
            let cellOutput = List<_>()

            let secondListener =
                runT (fun () -> behavior |> Operational.value |> listenS cellOutput.Add)

            list1[2].Value |> sendB 12
            list2[1].Value |> sendB 16
            list1[4].Value |> sendB 14

            runT (fun () ->
                list2[2].Value |> sendB 17
                list1[0].Value |> sendB 10
                behaviorSink |> sendB list2)

            list1[3].Value |> sendB 13
            list2[3].Value |> sendB 18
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
    member _.``Test Map With SwitchC``() =
        task {
            let list1 = [| Test(0); Test(1); Test(2); Test(3); Test(4) |]
            let list2 = [| Test(5); Test(6); Test(7); Test(8); Test(9) |]
            let behaviorSink = sinkB list1

            let behavior =
                behaviorSink
                |> mapB ((Seq.map (fun o -> o.Value)) >> liftAllB id)
                |> mapB id
                |> switchBB

            let streamOutput = List<_>()
            let listener = behavior |> Operational.updates |> listenS streamOutput.Add
            let cellOutput = List<_>()

            let secondListener =
                runT (fun () -> behavior |> Operational.value |> listenS cellOutput.Add)

            list1[2].Value |> sendB 12
            list2[1].Value |> sendB 16
            list1[4].Value |> sendB 14

            runT (fun () ->
                list2[2].Value |> sendB 17
                list1[0].Value |> sendB 10
                behaviorSink |> sendB list2)

            list1[3].Value |> sendB 13
            list2[3].Value |> sendB 18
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

    // A list with a null element throws ArgumentException at the call. The exception names the
    // argument of liftAll and the index of the null. An array is a collection, and a seq expression
    // is not. Thus, the two tests go through the two paths of liftAll.
    [<Test>]
    member _.``liftAll of an array with a null behavior throws at the call``() =
        task {
            let behaviors: Behavior<int>[] = [| constantB 1; null |]
            let call () = behaviors |> liftAllB Seq.sum |> ignore
            do! Expect.Throws<ArgumentException>(call)

            let e =
                try
                    call ()
                    null
                with :? ArgumentException as e ->
                    e

            do! Expect.Equal("behaviors", e.ParamName)
            do! Expect.True(e.Message.Contains "index 1 ")
        }

    [<Test>]
    member _.``liftAll of a seq with a null behavior throws at the call``() =
        task {
            let behaviors: seq<Behavior<int>> =
                seq {
                    constantB 1
                    null
                }

            let call () = behaviors |> liftAllB Seq.sum |> ignore
            do! Expect.Throws<ArgumentException>(call)

            let e =
                try
                    call ()
                    null
                with :? ArgumentException as e ->
                    e

            do! Expect.Equal("behaviors", e.ParamName)
            do! Expect.True(e.Message.Contains "index 1 ")
        }
