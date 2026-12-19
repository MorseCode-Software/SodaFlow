module SodaFlow.FSharp.Tests.``Denotational Semantics``

open System.Collections.Generic
open System.Runtime.ExceptionServices
open System.Threading.Tasks
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

type ``Denotational Semantics Tests``() =

    let runSimulationWithSimultaneousFirings listen firings =
        let maxKey =
            match firings with
            | [] -> -1
            | _ -> firings |> Seq.collect (Map.toSeq >> Seq.map fst) |> Seq.max

        let out = List<_>()

        let run t =
            for a in
                firings
                |> Seq.collect (fun f ->
                    match f |> Map.tryFind t with
                    | None -> []
                    | Some t -> t) do
                a ()

        match maxKey with
        | -1 ->
            use _l = listen out.Add
            ()
        | _ ->
            use _l =
                runT (fun () ->
                    let l = listen out.Add
                    run 0
                    l)

            for i = 1 to maxKey do
                runT (fun () -> run i)

        out

    let runSimulationWithNoFirings listen =
        runSimulationWithSimultaneousFirings listen List.empty

    let runSimulation listen firings =
        runSimulationWithSimultaneousFirings listen (firings |> List.map (Map.map (fun _ a -> [ a ])))

    let mkStream firings =
        let streamSink = sinkS ()
        let f = firings |> Map.map (fun _ v -> (fun () -> streamSink |> sendS v))

        match f |> Map.tryFindKey (fun k _ -> k < 0) with
        | None -> ()
        | Some _ -> invalidOp "All firings must occur at T >= 0."

        (streamSink :> 'a Stream, f)

    let mkStreamWithCoalesce firings coalesce =
        let streamSink = sinkWithCoalesceS coalesce

        let f =
            firings
            |> List.groupBy fst
            |> Map.ofList
            |> Map.map (fun _ v -> v |> (List.map (fun v -> (fun () -> streamSink |> sendS (snd v)))))

        match f |> Map.tryFindKey (fun k _ -> k < 0) with
        | None -> ()
        | Some _ -> invalidOp "All firings must occur at T >= 0."

        (streamSink :> 'a Stream, f)

    let rec getPermutationsInternal list length =
        if length = 1 then
            list |> List.map (fun o -> [ o ])
        else
            getPermutationsInternal list (length - 1)
            |> List.collect (fun t ->
                list
                |> List.filter (fun e -> t |> List.contains e |> not)
                |> List.map (fun t2 -> List.append t [ t2 ]))

    let getPermutations list =
        getPermutationsInternal list list.Length

    let runPermutations
        (createListAndListener: unit -> (string * Map<int, unit -> unit>) list * (('T -> unit) -> #IListener))
        (``assert``: List<'T> -> Task)
        =
        task {
            let indexes = List.init (createListAndListener () |> fst).Length id

            for list, listener in
                (getPermutations indexes
                 |> List.map (fun ii ->
                     let list, listener = createListAndListener ()
                     (ii |> List.map (fun i -> list[i]), listener))) do
                try
                    let out = runSimulation listener (list |> List.map snd)
                    do! ``assert`` out
                with e ->
                    printfn "Test failed for ordering { %s }." (list |> List.map fst |> String.concat ", ")
                    ExceptionDispatchInfo.Capture(e).Throw()
        }

    [<Test>]
    member _.``Never: Test Case``() =
        task {
            let out = runSimulationWithNoFirings (flip listenS (neverS<int>()))
            do! Expect.Sequence([], out)
        }

    [<Test>]
    member _.``MapS: Test Case``() =
        task {
            let stream, sf = mkStream ([ (0, 5); (1, 10); (2, 12) ] |> Map.ofList)
            let out = runSimulation (flip listenS (stream |> mapS ((+) 1))) [ sf ]
            do! Expect.Sequence([ 6; 11; 13 ], out)
        }

    [<Test>]
    member _.``Snapshot: Test Case``() =
        task {
            let firstStream, s1f = mkStream ([ (0, 'a'); (3, 'b'); (5, 'c') ] |> Map.ofList)
            let secondStream, s2f = mkStream ([ (1, 4); (5, 7) ] |> Map.ofList)
            let cell = secondStream |> holdS 3

            let out =
                runSimulation (flip listenS (firstStream |> snapshotAndTakeC cell)) [ s1f; s2f ]

            do! Expect.Sequence([ 3; 4; 4 ], out)
        }

    [<Test>]
    member _.``Merge: Test Case``() =
        task {
            let firstStream, s1f = mkStream ([ (0, 0); (2, 2) ] |> Map.ofList)
            let secondStream, s2f = mkStream ([ (1, 10); (2, 20); (3, 30) ] |> Map.ofList)

            let out =
                runSimulation (flip listenS ((firstStream, secondStream) |> mergeS (+))) [ s1f; s2f ]

            do! Expect.Sequence([ 0; 10; 22; 30 ], out)
        }

    [<Test>]
    member _.``Filter: Test Case``() =
        task {
            let stream, sf = mkStream ([ (0, 5); (1, 6); (2, 7) ] |> Map.ofList)

            let out =
                runSimulation (flip listenS (stream |> filterS ((flip (%) 2) >> ((<>) 0)))) [ sf ]

            do! Expect.Sequence([ 5; 7 ], out)
        }

    [<Test>]
    member _.``SwitchS: Test Case``() =
        task {
            do!
                runPermutations
                    (fun () ->
                        let firstStream, s1f =
                            mkStream ([ (0, 'a'); (1, 'b'); (2, 'c'); (3, 'd') ] |> Map.ofList)

                        let secondStream, s2f =
                            mkStream ([ (0, 'W'); (1, 'X'); (2, 'Y'); (3, 'Z') ] |> Map.ofList)

                        let switcherStream, switcherF = mkStream ([ 1, secondStream ] |> Map.ofList)
                        let cell = switcherStream |> holdS firstStream
                        let firings = [ ("s1", s1f); ("s2", s2f); ("switcher", switcherF) ]
                        (firings, flip listenS (cell |> switchS)))
                    (fun out -> Expect.Sequence([ 'a'; 'b'; 'Y'; 'Z' ], out))
        }

    [<Test>]
    member _.``Updates: Test Case``() =
        task {
            let stream, sf = mkStream ([ (1, 'b'); (3, 'c') ] |> Map.ofList)
            let cell = stream |> holdS 'a'
            let out = runSimulation (flip listenS (cell |> updatesC)) [ sf ]
            do! Expect.Sequence([ 'b'; 'c' ], out)
        }

    [<Test>]
    member _.``Value: Test Case 1``() =
        task {
            let stream, sf = mkStream ([ (1, 'b'); (3, 'c') ] |> Map.ofList)
            let cell = stream |> holdS 'a'

            let out =
                runSimulation (fun h -> runT (fun () -> cell |> valuesC |> listenS h)) [ sf ]

            do! Expect.Sequence([ 'a'; 'b'; 'c' ], out)
        }

    [<Test>]
    member _.``Value: Test Case 2``() =
        task {
            let stream, sf = mkStream ([ (0, 'b'); (1, 'c'); (3, 'd') ] |> Map.ofList)
            let cell = stream |> holdS 'a'

            let out =
                runSimulation (fun h -> runT (fun () -> cell |> valuesC |> listenS h)) [ sf ]

            do! Expect.Sequence([ 'b'; 'c'; 'd' ], out)
        }

    [<Test>]
    member _.``ListenC: Test Case 1``() =
        task {
            let stream, sf = mkStream ([ (1, 'b'); (3, 'c') ] |> Map.ofList)
            let cell = stream |> holdS 'a'
            let out = runSimulation (flip listenC cell) [ sf ]
            do! Expect.Sequence([ 'a'; 'b'; 'c' ], out)
        }

    [<Test>]
    member _.``ListenC: Test Case 2``() =
        task {
            let stream, sf = mkStream ([ (0, 'b'); (1, 'c'); (3, 'd') ] |> Map.ofList)
            let cell = stream |> holdS 'a'
            let out = runSimulation (flip listenC cell) [ sf ]
            do! Expect.Sequence([ 'b'; 'c'; 'd' ], out)
        }

    [<Test>]
    member _.``Split: Test Case``() =
        task {
            let stream, sf =
                mkStreamWithCoalesce [ (0, [ 'a'; 'b' ]); (1, [ 'c' ]); (1, [ 'd'; 'e' ]) ] List.append

            let out =
                runSimulationWithSimultaneousFirings (flip listenS (stream |> Operational.split)) [ sf ]

            do! Expect.Sequence([ 'a'; 'b'; 'c'; 'd'; 'e' ], out)
        }

    [<Test>]
    member _.``Constant: Test Case``() =
        task {
            let cell = constantC 'a'
            let out = runSimulationWithNoFirings (flip listenC cell)
            do! Expect.Sequence([ 'a' ], out)
        }

    [<Test>]
    member _.``ConstantLazy: Test Case``() =
        task {
            let cell = constantLazyC (lazySample (fun () -> 'a'))
            let out = runSimulationWithNoFirings (flip listenC cell)
            do! Expect.Sequence([ 'a' ], out)
        }

    [<Test>]
    member _.``Hold: Test Case``() =
        task {
            let stream, sf = mkStream ([ (1, 'b'); (3, 'c') ] |> Map.ofList)
            let cell = stream |> holdS 'a'
            let out = runSimulation (flip listenC cell) [ sf ]
            do! Expect.Sequence([ 'a'; 'b'; 'c' ], out)
        }

    [<Test>]
    member _.``MapC: Test Case``() =
        task {
            let stream, sf = mkStream ([ (2, 3); (3, 5) ] |> Map.ofList)
            let cell = stream |> holdS 0
            let out = runSimulation (flip listenC (cell |> mapC ((+) 1))) [ sf ]
            do! Expect.Sequence([ 1; 4; 6 ], out)
        }

    [<Test>]
    member _.``Apply: Test Case``() =
        task {
            let firstStream, s1f = mkStream ([ (1, 200); (2, 300); (4, 400) ] |> Map.ofList)
            let argumentCell = firstStream |> holdS 100
            let secondStream, s2f = mkStream ([ (1, (+) 5); (3, (+) 6) ] |> Map.ofList)
            let functionCell = secondStream |> holdS ((+) 0)

            let out =
                runSimulation (flip listenC (argumentCell |> applyC functionCell)) [ s1f; s2f ]

            do! Expect.Sequence([ 100; 205; 305; 306; 406 ], out)
        }

    [<Test>]
    member _.``SwitchC: Test Case 1``() =
        task {
            do!
                runPermutations
                    (fun () ->
                        let firstStream, s1f =
                            mkStream ([ (0, 'b'); (1, 'c'); (2, 'd'); (3, 'e') ] |> Map.ofList)

                        let firstCell = firstStream |> holdS 'a'

                        let secondStream, s2f =
                            mkStream ([ (0, 'W'); (1, 'X'); (2, 'Y'); (3, 'Z') ] |> Map.ofList)

                        let secondCell = secondStream |> holdS 'V'
                        let switcherStream, switcherF = mkStream ([ 1, secondCell ] |> Map.ofList)
                        let cell = switcherStream |> holdS firstCell
                        let firings = [ ("s1", s1f); ("s2", s2f); ("switcher", switcherF) ]
                        (firings, flip listenC (cell |> switchC)))
                    (fun out -> Expect.Sequence([ 'b'; 'X'; 'Y'; 'Z' ], out))
        }

    [<Test>]
    member _.``SwitchC: Test Case 2``() =
        task {
            do!
                runPermutations
                    (fun () ->
                        let firstStream, s1f =
                            mkStream ([ (0, 'b'); (1, 'c'); (2, 'd'); (3, 'e') ] |> Map.ofList)

                        let firstCell = firstStream |> holdS 'a'
                        let secondStream, s2f = mkStream ([ (1, 'X'); (2, 'Y'); (3, 'Z') ] |> Map.ofList)
                        let secondCell = secondStream |> holdS 'W'
                        let switcherStream, switcherF = mkStream ([ 1, secondCell ] |> Map.ofList)
                        let cell = switcherStream |> holdS firstCell
                        let firings = [ ("s1", s1f); ("s2", s2f); ("switcher", switcherF) ]
                        (firings, flip listenC (cell |> switchC)))
                    (fun out -> Expect.Sequence([ 'b'; 'X'; 'Y'; 'Z' ], out))
        }

    [<Test>]
    member _.``SwitchC: Test Case 3``() =
        task {
            do!
                runPermutations
                    (fun () ->
                        let firstStream, s1f =
                            mkStream ([ (0, 'b'); (1, 'c'); (2, 'd'); (3, 'e') ] |> Map.ofList)

                        let firstCell = firstStream |> holdS 'a'
                        let secondStream, s2f = mkStream ([ (2, 'Y'); (3, 'Z') ] |> Map.ofList)
                        let secondCell = secondStream |> holdS 'X'
                        let switcherStream, switcherF = mkStream ([ 1, secondCell ] |> Map.ofList)
                        let cell = switcherStream |> holdS firstCell
                        let firings = [ ("s1", s1f); ("s2", s2f); ("switcher", switcherF) ]
                        (firings, flip listenC (cell |> switchC)))
                    (fun out -> Expect.Sequence([ 'b'; 'X'; 'Y'; 'Z' ], out))
        }

    [<Test>]
    member _.``SwitchC: Test Case 4``() =
        task {
            do!
                runPermutations
                    (fun () ->
                        let firstStream, s1f =
                            mkStream ([ (0, 'b'); (1, 'c'); (2, 'd'); (3, 'e') ] |> Map.ofList)

                        let firstCell = firstStream |> holdS 'a'

                        let secondStream, s2f =
                            mkStream ([ (0, 'W'); (1, 'X'); (2, 'Y'); (3, 'Z') ] |> Map.ofList)

                        let secondCell = secondStream |> holdS 'V'

                        let thirdStream, s3f =
                            mkStream ([ (0, '2'); (1, '3'); (2, '4'); (3, '5') ] |> Map.ofList)

                        let thirdCell = thirdStream |> holdS '1'

                        let switcherStream, switcherF =
                            mkStream ([ (1, secondCell); (3, thirdCell) ] |> Map.ofList)

                        let cell = switcherStream |> holdS firstCell
                        let firings = [ ("s1", s1f); ("s2", s2f); ("s3", s3f); ("switcher", switcherF) ]
                        (firings, flip listenC (cell |> switchC)))
                    (fun out -> Expect.Sequence([ 'b'; 'X'; 'Y'; '5' ], out))
        }

    [<Test>]
    member _.``Sample: Test Case``() =
        task {
            let streamSink = sinkS ()
            let cell = streamSink |> holdS 'a'
            let sample1 = cell |> sampleC
            streamSink |> sendS 'b'
            let sample2 = cell |> sampleC
            do! Expect.Equal('a', sample1)
            do! Expect.Equal('b', sample2)
        }

    [<Test>]
    member _.``SampleLazy: Test Case``() =
        task {
            let streamSink = sinkS ()
            let cell = streamSink |> holdS 'a'
            let sample1 = cell |> sampleLazyC
            streamSink |> sendS 'b'
            let sample2 = cell |> sampleLazyC
            // Only SodaFlow reads a lazy sample. A constant cell made from one gives its value.
            do! Expect.Equal('a', constantLazyC sample1 |> sampleC)
            do! Expect.Equal('b', constantLazyC sample2 |> sampleC)
        }
