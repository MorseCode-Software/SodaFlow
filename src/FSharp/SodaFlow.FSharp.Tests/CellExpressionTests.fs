module SodaFlow.FSharp.Tests.CellExpressionTests

open System.Collections.Generic
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

// The values of a cell that build makes over count sinks, from the listen on. The first transaction sends to the first
// sink and to the last one. The second transaction sends to the last sink only.
let private valuesOf count (build: (int -> Cell<int>) -> Cell<int>) =
    let cellSinks = Array.init count (fun i -> sinkC (i + 1))
    let values = List<int>()
    use _ = build (fun i -> cellSinks[i]) |> listenC values.Add

    runT (fun () ->
        cellSinks[count - 1] |> sendC 20
        cellSinks[0] |> sendC 10)

    cellSinks[count - 1] |> sendC 30
    List.ofSeq values

type ``Cell Expression Tests``() =

    // Each source has a different factor, thus two sources in the wrong sequence give a different sum.
    [<Test>]
    member _.``an expression gives the values of the lift with the same cells``() =
        task {
            let lift1 (at: int -> Cell<int>) = at 0 |> mapC (fun first -> first)

            let expression1 (at: int -> Cell<int>) =
                cell {
                    let! first = at 0
                    return first
                }

            let lift2 (at: int -> Cell<int>) =
                (at 0, at 1) |> lift2C (fun first second -> first + 2 * second)

            let expression2 (at: int -> Cell<int>) =
                cell {
                    let! first = at 0
                    and! second = at 1
                    return first + 2 * second
                }

            let lift3 (at: int -> Cell<int>) =
                (at 0, at 1, at 2)
                |> lift3C (fun first second third -> first + 2 * second + 3 * third)

            let expression3 (at: int -> Cell<int>) =
                cell {
                    let! first = at 0
                    and! second = at 1
                    and! third = at 2
                    return first + 2 * second + 3 * third
                }

            let lift4 (at: int -> Cell<int>) =
                (at 0, at 1, at 2, at 3)
                |> lift4C (fun first second third fourth -> first + 2 * second + 3 * third + 4 * fourth)

            let expression4 (at: int -> Cell<int>) =
                cell {
                    let! first = at 0
                    and! second = at 1
                    and! third = at 2
                    and! fourth = at 3
                    return first + 2 * second + 3 * third + 4 * fourth
                }

            let lift5 (at: int -> Cell<int>) =
                (at 0, at 1, at 2, at 3, at 4)
                |> lift5C (fun first second third fourth fifth ->
                    first + 2 * second + 3 * third + 4 * fourth + 5 * fifth)

            let expression5 (at: int -> Cell<int>) =
                cell {
                    let! first = at 0
                    and! second = at 1
                    and! third = at 2
                    and! fourth = at 3
                    and! fifth = at 4
                    return first + 2 * second + 3 * third + 4 * fourth + 5 * fifth
                }

            let lift6 (at: int -> Cell<int>) =
                (at 0, at 1, at 2, at 3, at 4, at 5)
                |> lift6C (fun first second third fourth fifth sixth ->
                    first + 2 * second + 3 * third + 4 * fourth + 5 * fifth + 6 * sixth)

            let expression6 (at: int -> Cell<int>) =
                cell {
                    let! first = at 0
                    and! second = at 1
                    and! third = at 2
                    and! fourth = at 3
                    and! fifth = at 4
                    and! sixth = at 5
                    return first + 2 * second + 3 * third + 4 * fourth + 5 * fifth + 6 * sixth
                }

            let lift7 (at: int -> Cell<int>) =
                (at 0, at 1, at 2, at 3, at 4, at 5, at 6)
                |> lift7C (fun first second third fourth fifth sixth seventh ->
                    first
                    + 2 * second
                    + 3 * third
                    + 4 * fourth
                    + 5 * fifth
                    + 6 * sixth
                    + 7 * seventh)

            let expression7 (at: int -> Cell<int>) =
                cell {
                    let! first = at 0
                    and! second = at 1
                    and! third = at 2
                    and! fourth = at 3
                    and! fifth = at 4
                    and! sixth = at 5
                    and! seventh = at 6

                    return
                        first
                        + 2 * second
                        + 3 * third
                        + 4 * fourth
                        + 5 * fifth
                        + 6 * sixth
                        + 7 * seventh
                }

            let lift8 (at: int -> Cell<int>) =
                (at 0, at 1, at 2, at 3, at 4, at 5, at 6, at 7)
                |> lift8C (fun first second third fourth fifth sixth seventh eighth ->
                    first
                    + 2 * second
                    + 3 * third
                    + 4 * fourth
                    + 5 * fifth
                    + 6 * sixth
                    + 7 * seventh
                    + 8 * eighth)

            let expression8 (at: int -> Cell<int>) =
                cell {
                    let! first = at 0
                    and! second = at 1
                    and! third = at 2
                    and! fourth = at 3
                    and! fifth = at 4
                    and! sixth = at 5
                    and! seventh = at 6
                    and! eighth = at 7

                    return
                        first
                        + 2 * second
                        + 3 * third
                        + 4 * fourth
                        + 5 * fifth
                        + 6 * sixth
                        + 7 * seventh
                        + 8 * eighth
                }

            do! Expect.Sequence([ 1; 10; 30 ], valuesOf 1 lift1)
            do! Expect.Sequence([ 1; 10; 30 ], valuesOf 1 expression1)
            do! Expect.Sequence([ 5; 50; 70 ], valuesOf 2 lift2)
            do! Expect.Sequence([ 5; 50; 70 ], valuesOf 2 expression2)
            do! Expect.Sequence([ 14; 74; 104 ], valuesOf 3 lift3)
            do! Expect.Sequence([ 14; 74; 104 ], valuesOf 3 expression3)
            do! Expect.Sequence([ 30; 103; 143 ], valuesOf 4 lift4)
            do! Expect.Sequence([ 30; 103; 143 ], valuesOf 4 expression4)
            do! Expect.Sequence([ 55; 139; 189 ], valuesOf 5 lift5)
            do! Expect.Sequence([ 55; 139; 189 ], valuesOf 5 expression5)
            do! Expect.Sequence([ 91; 184; 244 ], valuesOf 6 lift6)
            do! Expect.Sequence([ 91; 184; 244 ], valuesOf 6 expression6)
            do! Expect.Sequence([ 140; 240; 310 ], valuesOf 7 lift7)
            do! Expect.Sequence([ 140; 240; 310 ], valuesOf 7 expression7)
            do! Expect.Sequence([ 204; 309; 389 ], valuesOf 8 lift8)
            do! Expect.Sequence([ 204; 309; 389 ], valuesOf 8 expression8)
        }

    // No lift takes more than eight cells. The compiler puts the sources of a longer expression together.
    [<Test>]
    member _.``an expression takes more than eight cells``() =
        task {
            let expression (at: int -> Cell<int>) =
                cell {
                    let! first = at 0
                    and! second = at 1
                    and! third = at 2
                    and! fourth = at 3
                    and! fifth = at 4
                    and! sixth = at 5
                    and! seventh = at 6
                    and! eighth = at 7
                    and! ninth = at 8
                    and! tenth = at 9

                    return
                        first
                        + 2 * second
                        + 3 * third
                        + 4 * fourth
                        + 5 * fifth
                        + 6 * sixth
                        + 7 * seventh
                        + 8 * eighth
                        + 9 * ninth
                        + 10 * tenth
                }

            do! Expect.Sequence([ 385; 494; 594 ], valuesOf 10 expression)
        }

    [<Test>]
    member _.``an expression takes cells of different types and has values between the cells and the return``() =
        task {
            let widthCellSink = sinkC 2
            let nameCellSink = sinkC "box"

            let textCell =
                cell {
                    let! width = widthCellSink
                    and! name = nameCellSink
                    let doubled = width * 2
                    return $"{name} {doubled}"
                }

            let texts = List<string>()
            use _ = textCell |> listenC texts.Add
            widthCellSink |> sendC 3
            nameCellSink |> sendC "bag"

            do! Expect.Sequence([ "box 4"; "box 6"; "bag 6" ], texts)
        }

    [<Test>]
    member _.``an expression can have a return in each branch``() =
        task {
            let widthCellSink = sinkC 2
            let limitCellSink = sinkC 3

            let sizeCell =
                cell {
                    let! width = widthCellSink
                    and! limit = limitCellSink
                    if width > limit then return "large" else return "small"
                }

            let sizes = List<string>()
            use _ = sizeCell |> listenC sizes.Add
            widthCellSink |> sendC 4
            limitCellSink |> sendC 5

            do! Expect.Sequence([ "small"; "large"; "small" ], sizes)
        }

    [<Test>]
    member _.``an expression with a return only is a constant cell``() =
        task {
            let fiveCell = cell { return 5 }

            do! Expect.Equal(5, fiveCell |> sampleC)
        }

    [<Test>]
    member _.``an expression reads a looped cell``() =
        task {
            let stepsStreamSink = sinkS<int>()
            let factorCellSink = sinkC 2

            let totalCell =
                loopWithNoCapturesC (fun totalCellLoop ->
                    let scaledCell =
                        cell {
                            let! total = totalCellLoop
                            and! factor = factorCellSink
                            return total * factor
                        }

                    stepsStreamSink |> snapshotC scaledCell (+) |> holdS 1)

            let totals = List<int>()
            use _ = totalCell |> listenC totals.Add
            stepsStreamSink |> sendS 3
            factorCellSink |> sendC 10
            stepsStreamSink |> sendS 4

            do! Expect.Sequence([ 1; 5; 54 ], totals)
        }

    // The counts are those of the lift. A lift with no listener stops its work at the end of the next transaction.
    [<Test>]
    member _.``the code of an expression stops with its listener as the function of a lift does``() =
        task {
            let runsOf (build: (int -> int -> int) -> Cell<int> * Cell<int> -> Cell<int>) =
                let widthCellSink = sinkC 2
                let heightCellSink = sinkC 3
                let runs = ref 0
                let counts = List<int>()
                let areas = List<int>()

                let areaCell =
                    build
                        (fun width height ->
                            runs.Value <- runs.Value + 1
                            width * height)
                        (widthCellSink, heightCellSink)

                let listener = areaCell |> listenC areas.Add
                counts.Add runs.Value
                widthCellSink |> sendC 4
                counts.Add runs.Value
                listener |> unlistenL

                for size in 5..9 do
                    widthCellSink |> sendC size
                    heightCellSink |> sendC size
                    counts.Add runs.Value

                List.ofSeq areas, List.ofSeq counts, areaCell |> sampleC

            let liftedAreas, liftedCounts, liftedLast = runsOf lift2C

            let areas, counts, last =
                runsOf (fun area (widthCell, heightCell) ->
                    cell {
                        let! width = widthCell
                        and! height = heightCell
                        return area width height
                    })

            do! Expect.Sequence([ 6; 12 ], liftedAreas)
            do! Expect.Sequence(liftedAreas, areas)
            do! Expect.Sequence(liftedCounts, counts)
            do! Expect.Equal(liftedCounts[2], List.last liftedCounts)
            do! Expect.Equal(81, liftedLast)
            do! Expect.Equal(81, last)
        }
