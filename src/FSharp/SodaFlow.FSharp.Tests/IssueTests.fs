module SodaFlow.FSharp.Tests.Issue

open System.Collections.Generic
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

module Issue151 =

    type ``Issue 151 Tests``() =

        [<Test>]
        member _.``Pool Double Subtraction: Broken``() =
            task {
                let actual =
                    try
                        let thresholdCellSink = sinkC 10
                        let addPoolStreamSink = sinkS ()

                        let struct (_submitPooledAmount, _pool) =
                            loopS (fun submitPooledAmount ->
                                let poolAddByInputStream = addPoolStreamSink |> mapS (flip (+))
                                let poolRemoveByUsageStream = submitPooledAmount |> mapS (flip (-))

                                let poolCell =
                                    (poolAddByInputStream, poolRemoveByUsageStream) |> mergeS (>>) |> accumS 0 (<|)

                                let inputByAddedStream =
                                    poolAddByInputStream
                                    |> snapshot2C poolCell thresholdCellSink (fun f x t ->
                                        let r = f x
                                        if r >= t then Some r else None)
                                    |> filterSomeS

                                let inputBySatisfactionStream =
                                    poolCell
                                    |> updatesC
                                    |> snapshot2C poolCell thresholdCellSink (fun neu alt t ->
                                        if neu >= t && alt < t then Some neu else None)
                                    |> filterSomeS

                                struct ((inputByAddedStream, inputBySatisfactionStream) |> mergeS max, poolCell))

                        None
                    with e ->
                        Some e

                do!
                    actual
                    |> assertExceptionExists (fun e -> Expect.True((e :? DependencyCycleException), e.GetType().Name))
            }

        [<Test>]
        member _.``Pool Double Subtraction: Fixed``() =
            task {
                let thresholdCellSink = sinkC 10
                let addPoolStreamSink = sinkS ()

                let struct (inputStream, poolCell) =
                    loopS (fun submitPooledAmount ->
                        let poolAddByInputStream = addPoolStreamSink |> mapS (flip (+))

                        let poolRemoveByUsageStream =
                            submitPooledAmount |> mapS (flip (-)) |> Operational.defer

                        let poolCell =
                            (poolAddByInputStream, poolRemoveByUsageStream) |> mergeS (>>) |> accumS 0 (<|)

                        let inputByAddedStream =
                            poolAddByInputStream
                            |> snapshot2C poolCell thresholdCellSink (fun f x t ->
                                let r = f x
                                if r >= t then Some r else None)
                            |> filterSomeS

                        let inputBySatisfactionStream =
                            poolCell
                            |> updatesC
                            |> snapshot2C poolCell thresholdCellSink (fun neu alt t ->
                                if neu >= t && alt < t then Some neu else None)
                            |> filterSomeS

                        struct ((inputByAddedStream, inputBySatisfactionStream) |> mergeS max, poolCell))

                let submissions = List<_>()
                let listener = inputStream |> listenS submissions.Add
                addPoolStreamSink |> sendS 10
                listener |> unlistenL
                do! Expect.Equal(1, submissions.Count)
                do! Expect.Equal(10, submissions[0])
                do! Expect.Equal(0, poolCell |> sampleC)
            }

module Issue138 =
    open System

    [<AutoOpen>]
    module private Types =

        type TestObject =
            private
                { Input1': StreamSink<int>
                  Input2': StreamSink<int>
                  Output': Cell<int> }

            static member create() =
                let firstInputCellStreamSink = sinkWithCoalesceS (fun _ last -> last)
                let input1Cell = firstInputCellStreamSink |> holdS 3
                let secondInputCellStreamSink = sinkWithCoalesceS (fun _ last -> last)
                let input2Cell = secondInputCellStreamSink |> holdS 2
                let outputCell = (input1Cell, input2Cell) |> lift2C (+)

                { Input1' = firstInputCellStreamSink
                  Input2' = secondInputCellStreamSink
                  Output' = outputCell }

            member this.Input1 = this.Input1'
            member this.Input2 = this.Input2'
            member this.Output = this.Output'

        [<RequireQualifiedAccess>]
        module TestObject =
            let input1 (o: TestObject) = o.Input1
            let input2 (o: TestObject) = o.Input2
            let output (o: TestObject) = o.Output

    (*
     * Desired behavior:
     *     A list of items of type TestObject are held in a cell.  TestObject contains a cell of type int named Output, which is calculated from other values.
     *     Any time a new TestObject is created, it will have the values for the cells from which Output is calculated.  The sum of all Output values in the list should always be 50 or greater.
     *)
    type ``Issue 138 Tests``() =

        (*
         * Switch over the sum of the Output cells in the list.
         * This won't work because we would need to recurse to keep the list correct when the sum is very low (only one item can be added per transaction).
         * The current implementation throws an exception stating that a dependency cycle was detected, and I think this is the correct behavior.
         *)
        [<Test>]
        member _.``Test SwitchC Loop``() =
            task {
                let actual =
                    try
                        let cellStreamSink = sinkWithCoalesceS (fun _ last -> last)

                        let _cell: Cell<TestObject list> =
                            loopWithNoCapturesC (fun cell ->
                                (cellStreamSink |> mapS (fun v _ -> v),
                                 cell
                                 |> mapC (Seq.map TestObject.output >> liftAllC Seq.sum)
                                 |> switchC
                                 |> updatesC
                                 |> filterS (flip (<) 50)
                                 |> mapToS (List.append (List.singleton <| TestObject.create ())))
                                |> mergeS (>>)
                                |> snapshotC cell (<|)
                                |> holdS (List.init 10 (fun _ -> TestObject.create ())))

                        None
                    with
                    | :? AggregateException as e ->
                        e.InnerExceptions |> Seq.tryFind (fun e -> e :? DependencyCycleException)
                    | e -> Some e

                do!
                    actual
                    |> assertExceptionExists (fun e -> Expect.True((e :? DependencyCycleException), e.GetType().Name))
            }

        (*
         * Switch over the sum of the Output cell value streams in the list.
         * This won't work both because we miss the first Values stream event when the list changes and also because we would need to recurse to keep the list correct when the sum is very low (only one item can be added per transaction).
         *)
        [<Test>]
        member _.``Test SwitchS Values Loop``() =
            task {
                let cellStreamSink = sinkWithCoalesceS (fun _ last -> last)

                let cell: Cell<TestObject list> =
                    loopWithNoCapturesC (fun cell ->
                        (cellStreamSink |> mapS (fun v _ -> v),
                         cell
                         |> mapC (Seq.map TestObject.output >> liftAllC Seq.sum >> valuesC)
                         |> switchS
                         |> filterS (flip (<) 50)
                         |> mapToS (List.append (List.singleton <| TestObject.create ())))
                        |> mergeS (>>)
                        |> snapshotC cell (<|)
                        |> holdS (List.init 10 (fun _ -> TestObject.create ())))

                let objectCounts = List<_>()
                objectCounts.Add -1
                let listener = cell |> listenC (objectCounts.Add << List.length)
                objectCounts.Add -1
                // ReSharper disable once FSharpRedundantDotInIndexer - Inpection is incorrect as the dot is needed here.
                (cell |> sampleC).[2].Input1 |> sendS 1
                objectCounts.Add -1
                // ReSharper disable once FSharpRedundantDotInIndexer - Inpection is incorrect as the dot is needed here.
                (cell |> sampleC).[1].Input1 |> sendS -20
                objectCounts.Add -1
                cellStreamSink |> sendS List.empty
                objectCounts.Add -1
                listener |> unlistenL

                // Ideal result, likely not achievable.
                //Expect.SameItems ([-1;10;-1;11;-1;15;-1;10;-1], objectCounts)

                // Glitchy result, also not returned by this method.
                //Expect.SameItems ([-1;10;-1;11;-1;12;13;14;15;-1;0;1;2;3;4;5;6;7;8;9;10;-1], objectCounts)

                // Incorrect result we will see.
                do! Expect.SameItems([ -1; 10; -1; 11; -1; 12; -1; 0; -1 ], objectCounts)
            }

        (*
         * Switch over the sum of the Output cells in the list, deferring the firings from the Values stream.
         * This will work because it allows the Values to recurse by firing each step in a new transaction immediately following the transaction for the previous step.
         * The only drawback to this method is that each step of the recursion is in a new transaction, so it exhibits "glitchy" behavior where the intermediate invalid states are externally visible.
         *)
        [<Test>]
        member _.``Test SwitchC Deferred Loop``() =
            task {
                let cellStreamSink = sinkWithCoalesceS (fun _ last -> last)

                let cell: Cell<TestObject list> =
                    loopWithNoCapturesC (fun cell ->
                        (cellStreamSink,
                         cell
                         |> mapC (Seq.map TestObject.output >> liftAllC Seq.sum)
                         |> switchC
                         |> valuesC
                         |> Operational.defer
                         |> filterS (flip (<) 50)
                         |> mapToS (List.append (List.singleton <| TestObject.create ()))
                         |> snapshotC cell (<|))
                        |> orElseS
                        |> holdS (List.init 10 (fun _ -> TestObject.create ())))

                let objectCounts = List<_>()
                objectCounts.Add -1
                let listener = cell |> listenC (objectCounts.Add << List.length)
                objectCounts.Add -1
                // ReSharper disable once FSharpRedundantDotInIndexer - Inpection is incorrect as the dot is needed here.
                (cell |> sampleC).[2].Input1 |> sendS 1
                objectCounts.Add -1
                // ReSharper disable once FSharpRedundantDotInIndexer - Inpection is incorrect as the dot is needed here.
                (cell |> sampleC).[1].Input1 |> sendS -20
                objectCounts.Add -1
                cellStreamSink |> sendS List.empty
                objectCounts.Add -1
                listener |> unlistenL

                // Ideal result, likely not achievable.
                //Expect.SameItems ([-1;10;-1;11;-1;15;-1;10;-1], objectCounts)

                // Glitchy result, but correct otherwise.
                do!
                    Expect.SameItems(
                        [ -1; 10; -1; 11; -1; 12; 13; 14; 15; -1; 0; 1; 2; 3; 4; 5; 6; 7; 8; 9; 10; -1 ],
                        objectCounts
                    )
            }

        (*
         * Switch over the sum of the Output cells in the list, deferring the firings from the Values stream, and use a better API.
         * This is identical to the previous solution except that it uses a special version of SwitchC which defers the Values stream firings.
         * Using this API, we can better capture the intent of the SwitchC call and allow the type system to eventually check for valid usages of the looped cell.
         * Note that when the types are modified, the SwitchCWithDeferredValues() call will actually become SwitchC().DeferredValues() with SwitchC() on the cell loop returning a special type
         * containing the DeferredValues() and DeferredUpdates() methods.
         *)
        [<Test>]
        member _.``Test SwitchC Deferred Loop With Better API``() =
            // This is not in the task block, on purpose. A generic function in one prevents a static
            // compilation of the state machine. F# then uses a dynamic implementation with a lower speed,
            // and does not report an error.
            let switchCWithDeferredValues cell =
                cell |> switchC |> valuesC |> Operational.defer

            task {
                let cellStreamSink = sinkWithCoalesceS (fun _ last -> last)

                let cell: Cell<TestObject list> =
                    loopWithNoCapturesC (fun cell ->
                        (cellStreamSink,
                         cell
                         |> mapC (Seq.map TestObject.output >> liftAllC Seq.sum)
                         |> switchCWithDeferredValues
                         |> filterS (flip (<) 50)
                         |> mapToS (List.append (List.singleton <| TestObject.create ()))
                         |> snapshotC cell (<|))
                        |> orElseS
                        |> holdS (List.init 10 (fun _ -> TestObject.create ())))

                let objectCounts = List<_>()
                objectCounts.Add -1
                let listener = cell |> listenC (objectCounts.Add << List.length)
                objectCounts.Add -1
                // ReSharper disable once FSharpRedundantDotInIndexer - Inpection is incorrect as the dot is needed here.
                (cell |> sampleC).[2].Input1 |> sendS 1
                objectCounts.Add -1
                // ReSharper disable once FSharpRedundantDotInIndexer - Inpection is incorrect as the dot is needed here.
                (cell |> sampleC).[1].Input1 |> sendS -20
                objectCounts.Add -1
                cellStreamSink |> sendS List.empty
                objectCounts.Add -1
                listener |> unlistenL

                // Ideal result, likely not achievable.
                //Expect.SameItems ([-1;10;-1;11;-1;15;-1;10;-1], objectCounts)

                // Glitchy result, but correct otherwise.
                do!
                    Expect.SameItems(
                        [ -1; 10; -1; 11; -1; 12; 13; 14; 15; -1; 0; 1; 2; 3; 4; 5; 6; 7; 8; 9; 10; -1 ],
                        objectCounts
                    )
            }
