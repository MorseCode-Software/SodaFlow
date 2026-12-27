module SodaFlow.FSharp.Tests.Performance

open System.Collections.Generic
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

[<AutoOpen>]
module private Types =

    type TestObject(stream: Stream<bool>, firstStream: Stream<int>, secondStream: Stream<int>) as this =
        let mutable currentValueCell = constantC 0

        let cell, listener =
            runT (fun () ->
                let cell =
                    ((stream |> mapS (fun v -> if v then 1 else 0), firstStream) |> orElseS, secondStream)
                    |> orElseS
                    |> holdS 0

                let createCell () =
                    (firstStream |> snapshotC cell (+) |> filterS (flip (>) 5),
                     stream
                     |> snapshotAndTakeC ((firstStream |> holdS 0, secondStream |> holdS 1) |> lift2C (+))
                     |> mapS ((+) 1))
                    |> orElseS
                    |> holdS 3

                let _cell2 = createCell ()
                let _cell3 = createCell ()
                let _cell4 = createCell ()
                let _cell5 = createCell ()
                let _cell6 = createCell ()
                let _cell7 = createCell ()
                let _cell8 = createCell ()
                let _cell9 = createCell ()
                currentValueCell <- constantLazyC (cell |> sampleLazyC)
                let listener = cell |> updatesC |> listenS (fun v -> this.CurrentValue <- v)
                (cell, listener))

        member private _.L = listener
        member _.Cell = cell

        member _.CurrentValue
            with get () = currentValueCell |> sampleC
            and set value = currentValueCell <- constantC value

    type TestObject2(id: int, initialIsSelected: bool, selectAllStream: Stream<bool>) =
        let isSelectedStreamSink = sinkS ()

        let isSelectedCell =
            (selectAllStream, isSelectedStreamSink) |> orElseS |> holdS initialIsSelected

        member _.Id = id
        member _.IsSelectedStreamSink = isSelectedStreamSink
        member _.IsSelected = isSelectedCell

type ``Performance Tests``() =

    [<Test>]
    member _.``Test Merge``() =
        task {
            let streamSink = sinkS<unit>()

            let struct (_, obj) =
                loopS (fun loop ->
                    let firstCellStreamSink = sinkWithCoalesceS (fun _ last -> last)
                    let secondCellStreamSink = sinkWithCoalesceS (fun _ last -> last)

                    let l =
                        Array.init 5000 (fun _ -> TestObject(loop, firstCellStreamSink, secondCellStreamSink))

                    struct (streamSink
                            |> snapshotAndTakeC (l |> Seq.map (fun o -> o.Cell) |> liftAllC id)
                            |> mapS (Seq.forall (fun v -> v = 0)),
                            l))

            let values = obj |> Array.map (fun o -> o.CurrentValue)
            do! Expect.Sequence(Seq.init 5000 (fun _ -> 0), values)
        }

    [<Test>]
    member _.``Test Run Construct``() =
        task {
            let objectsCellSink =
                runT (fun () ->
                    let o2 = List.init 10000 (fun n -> TestObject2(n, n < 1500, neverS ()))
                    sinkC o2)

            runT (fun () ->
                objectsCellSink
                |> sendC (List.init 20000 (fun n -> TestObject2(n, n < 500, neverS ()))))

            let sent = objectsCellSink |> sampleC

            do! Expect.Equal(20000, List.length sent)
            do! Expect.Equal(500, sent |> List.filter (fun o -> o.IsSelected |> sampleC) |> List.length)
        }

    [<Test>]
    member _.``Test Run Construct 2``() =
        task {
            let struct (_, (objectsAndIsSelectedCell, selectAllStream, objectsCellSink)) =
                loopC (fun allSelected ->
                    let toggleAllSelectedStreamSink = sinkS ()

                    let selectAllStream =
                        toggleAllSelectedStreamSink
                        |> snapshotAndTakeC allSelected
                        |> mapS (fun a ->
                            match a with
                            | Some a -> not a
                            | None -> true)

                    let o2 = List.init 10000 (fun n -> TestObject2(n, n < 1500, selectAllStream))
                    let objectsCellSink = sinkC o2

                    let objectsAndIsSelectedCell =
                        objectsCellSink
                        |> mapC (Seq.map (fun o -> o.IsSelected |> mapC (fun s -> (o, s))) >> liftAllC id)
                        |> switchC

                    let defaultValue = Some(o2.Length < 1)

                    let allSelectedCell =
                        objectsAndIsSelectedCell
                        |> mapC (fun oo ->
                            if oo.Count > 0 then
                                (if oo |> Seq.forall snd then
                                     Some true
                                 else
                                     (if oo |> Seq.forall (fun (_, isSelected) -> not isSelected) then
                                          Some false
                                      else
                                          None))
                            else
                                defaultValue)

                    struct (allSelectedCell, (objectsAndIsSelectedCell, selectAllStream, objectsCellSink)))

            let out = List<_>()

            let _ =
                (use _l =
                    runT (fun () ->
                        objectsAndIsSelectedCell
                        |> mapC (Seq.where snd >> Seq.length)
                        |> listenC out.Add)

                 runT (fun () ->
                     objectsCellSink
                     |> sendC (List.init 20000 (fun n -> TestObject2(n, n < 500, selectAllStream)))))

            do! Expect.Sequence([ 1500; 500 ], out)
        }
