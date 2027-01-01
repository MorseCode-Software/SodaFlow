module SodaFlow.FSharp.Collections.Tests.OrderedFoldTests

open System
open System.Collections.Generic
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Collections
open SodaFlow.FSharp.Collections
open SodaFlow.Tests
open TUnit.Core

/// The immutable part of a row. The key is its Id.
type RowIdentity = { Id: int; Tag: string }

/// The mutable part of a row.
type RowState = { Label: string; Points: int }

let private row id label points =
    item { Id = id; Tag = sprintf "T%d" id } { Label = label; Points = points }

let private idOf (identity: RowIdentity) = identity.Id

/// The labels of a view, in its order. Text is associative and not commutative, thus a label in the
/// wrong place fails a test.
let private labels (view: ReactiveCollection<int, RowIdentity, RowState>) =
    view |> orderedFold (fun _ state -> state.Label) "" (+)

/// The tags of the identities of a view, in its order.
let private tags (view: ReactiveCollection<int, RowIdentity, RowState>) =
    view |> orderedFoldByIdentity (fun identity -> identity.Tag) "" (+)

/// The labels and the tags from the keys and the snapshot of a view, with no fold.
let private expected (view: ReactiveCollection<int, RowIdentity, RowState>) =
    runT (fun () ->
        let snapshot = view |> snapshotCell |> sampleC
        let keys = List.ofSeq (view |> keysCell |> sampleC)

        String.Join(
            "",
            keys
            |> List.map (fun key ->
                match snapshot.States.TryGetState key with
                | true, state -> state.Label
                | _ -> "?")
        ),
        String.Join("", keys |> List.map (fun key -> snapshot.Identities[key].Tag)))

/// One seed of the random check: the count of the checks, and a line for each fold whose value is
/// not the value from the keys and the snapshot of its view.
let private checkSeed seed =
    let random = Random(seed)

    let letter () =
        string (char (int 'a' + random.Next 26))

    let editsStreamSink = sinkS<CollectionEdit<int, RowIdentity, RowState>>()
    let present = HashSet<int>()

    // Some seeds start with many items, thus an edit of one key goes on a path of the tree and not
    // to a new build.
    let count =
        if random.Next 2 = 0 then
            random.Next 5
        else
            20 + random.Next 40

    let initial =
        [ for _ in 1..count do
              let id = random.Next(1, 80)

              if present.Add id then
                  row id (letter ()) (random.Next 50) ]

    let collection = create idOf initial [ editsStreamSink ]

    let orders =
        [| orderBy (fun _ (state: RowState) -> state.Points)
           orderByDescending (fun _ (state: RowState) -> state.Points)
           orderBy (fun _ (state: RowState) -> state.Label)
           orderByKey () |]

    let orderCellSink = sinkC orders[0]
    let leastCellSink = sinkC 10
    let offsetCellSink = sinkC 2
    let limitCellSink = sinkC 8
    let sorted = collection |> sortByOrderC orderCellSink

    let views =
        [ collection
          sorted
          sorted
          |> filterCriteriaC leastCellSink (fun least _ state -> state.Points >= least)
          sorted |> takeC limitCellSink
          sorted |> sliceC offsetCellSink limitCellSink ]

    let folds =
        ResizeArray(views |> List.map (fun view -> view, labels view, tags view))

    let failures = ResizeArray<string>()
    let mutable checks = 0

    for step in 0..39 do
        // A fold built later starts from the keys and the store at that time.
        if step = 15 then
            folds.AddRange(views |> List.map (fun view -> view, labels view, tags view))

        let edits = ResizeArray<CollectionEdit<int, RowIdentity, RowState>>()
        let share = if random.Next 5 = 0 then 30 else 3

        for id in 1..80 do
            if random.Next 80 < share then
                if present.Add id then
                    edits.Add(addEdit [ row id (letter ()) (random.Next 50) ])
                else
                    match random.Next 4 with
                    | 0 ->
                        present.Remove id |> ignore
                        edits.Add(removeEdit [ id ])
                    | 1 ->
                        let label = letter ()
                        edits.Add(updateEdit id (fun state -> { state with Label = label }))
                    | 2 ->
                        let replacement =
                            item
                                { Id = id; Tag = sprintf "R%d" step }
                                { Label = letter ()
                                  Points = random.Next 50 }

                        edits.Add((removeEdit [ id ]).CombineWith(addEdit [ replacement ]))
                    | _ ->
                        let points = random.Next 50
                        edits.Add(updateEdit id (fun state -> { state with Points = points }))

        let order =
            if random.Next 8 = 0 then
                Some orders[random.Next orders.Length]
            else
                None

        let least = if random.Next 8 = 0 then Some(random.Next 40) else None
        let offset = if random.Next 8 = 0 then Some(random.Next 6) else None
        let limit = if random.Next 8 = 0 then Some(random.Next 15) else None

        runT (fun () ->
            if edits.Count > 0 then
                editsStreamSink
                |> sendS (edits |> Seq.reduce (fun left right -> left.CombineWith right))

            order |> Option.iter (fun value -> orderCellSink |> sendC value)
            least |> Option.iter (fun value -> leastCellSink |> sendC value)
            offset |> Option.iter (fun value -> offsetCellSink |> sendC value)
            limit |> Option.iter (fun value -> limitCellSink |> sendC value))

        for view, labelsCell, tagsCell in folds do
            let actual = labelsCell |> sampleC, tagsCell |> sampleC

            if actual <> expected view then
                failures.Add(sprintf "seed %d, step %d: %A, expected %A" seed step actual (expected view))

            checks <- checks + 1

    checks, List.ofSeq failures

type ``Ordered Fold Tests``() =

    [<Test>]
    member _.``an ordered fold of no items gives the empty value``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, RowIdentity, RowState>>()
            let collection = create idOf [] [ editsStreamSink ]

            // The empty value is not an identity of the combine. The fold combines only the values of items.
            let labelsCell = collection |> orderedFold (fun _ state -> state.Label) "-" (+)

            let tagsCell =
                collection |> orderedFoldByIdentity (fun identity -> identity.Tag) "-" (+)

            do! Expect.Equal(("-", "-"), (labelsCell |> sampleC, tagsCell |> sampleC))

            editsStreamSink |> sendS (addEdit [ row 1 "a" 1 ])
            do! Expect.Equal(("a", "T1"), (labelsCell |> sampleC, tagsCell |> sampleC))

            editsStreamSink |> sendS (removeEdit [ 1 ])
            do! Expect.Equal(("-", "-"), (labelsCell |> sampleC, tagsCell |> sampleC))
        }

    [<Test>]
    member _.``an ordered fold gives a maximum``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, RowIdentity, RowState>>()

            let collection =
                create idOf [ row 1 "a" 10; row 2 "b" 30; row 3 "c" 20 ] [ editsStreamSink ]

            let bestCell = collection |> orderedFold (fun _ state -> Some state.Points) None max
            let seen = ResizeArray [ bestCell |> sampleC ]

            // A maximum cannot remove a value. Thus, the fold must find the next maximum.
            editsStreamSink |> sendS (updateEdit 2 (fun state -> { state with Points = 5 }))
            seen.Add(bestCell |> sampleC)
            editsStreamSink |> sendS (addEdit [ row 4 "d" 40 ])
            seen.Add(bestCell |> sampleC)
            editsStreamSink |> sendS (removeEdit [ 4 ])
            seen.Add(bestCell |> sampleC)
            editsStreamSink |> sendS (removeEdit [ 1; 2; 3 ])
            seen.Add(bestCell |> sampleC)

            do! Expect.Sequence([ Some 30; Some 20; Some 40; Some 20; None ], seen)
        }

    [<Test>]
    member _.``an ordered fold follows a sort through inserts, moves, updates, and removals``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, RowIdentity, RowState>>()

            let collection =
                create idOf [ row 1 "a" 10; row 2 "b" 20; row 3 "c" 30 ] [ editsStreamSink ]

            let sorted = collection |> sortBy (fun _ state -> state.Points)
            let labelsCell = labels sorted

            do! Expect.Equal("abc", labelsCell |> sampleC)

            editsStreamSink |> sendS (addEdit [ row 4 "d" 25 ])
            do! Expect.Equal("abdc", labelsCell |> sampleC, "an insert")

            editsStreamSink
            |> sendS (updateEdit 1 (fun state -> { state with Points = 40 }))

            do! Expect.Equal("bdca", labelsCell |> sampleC, "a move")

            editsStreamSink
            |> sendS (updateEdit 4 (fun state -> { state with Label = "D" }))

            do! Expect.Equal("bDca", labelsCell |> sampleC, "an update")

            editsStreamSink |> sendS (removeEdit [ 3 ])
            do! Expect.Equal("bDa", labelsCell |> sampleC, "a removal")
        }

    [<Test>]
    member _.``an ordered fold follows a new sort order, new filter criteria, and a window``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, RowIdentity, RowState>>()

            let collection =
                create idOf [ row 1 "a" 10; row 2 "b" 30; row 3 "c" 20; row 4 "d" 40 ] [ editsStreamSink ]

            let orderCellSink = sinkC (orderBy (fun _ (state: RowState) -> state.Points))
            let leastCellSink = sinkC 0
            let limitCellSink = sinkC 3
            let offsetCellSink = sinkC 1
            let sorted = collection |> sortByOrderC orderCellSink

            let filtered =
                sorted
                |> filterCriteriaC leastCellSink (fun least _ state -> state.Points >= least)

            let sortedCell = labels sorted
            let filteredTagsCell = tags filtered
            let topCell = labels (sorted |> takeC limitCellSink)
            let pageCell = labels (sorted |> sliceC offsetCellSink limitCellSink)

            do! Expect.Equal(("acbd", "acb", "cbd"), (sortedCell |> sampleC, topCell |> sampleC, pageCell |> sampleC))

            orderCellSink
            |> sendC (orderByDescending (fun _ (state: RowState) -> state.Points))

            do! Expect.Equal(("dbca", "dbc", "bca"), (sortedCell |> sampleC, topCell |> sampleC, pageCell |> sampleC))
            do! Expect.Equal("T4T2T3T1", filteredTagsCell |> sampleC)

            leastCellSink |> sendC 25
            do! Expect.Equal("T4T2", filteredTagsCell |> sampleC)

            limitCellSink |> sendC 2
            offsetCellSink |> sendC 2
            do! Expect.Equal(("db", "ca"), (topCell |> sampleC, pageCell |> sampleC))
        }

    [<Test>]
    member _.``an ordered fold by identity sends nothing at an edit that moves nothing``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, RowIdentity, RowState>>()

            let collection =
                create idOf [ row 1 "a" 10; row 2 "b" 20; row 3 "c" 30 ] [ editsStreamSink ]

            let sorted = collection |> sortBy (fun _ state -> state.Points)
            let selects = ref 0

            let tagsCell =
                sorted
                |> orderedFoldByIdentity
                    (fun identity ->
                        selects.Value <- selects.Value + 1
                        identity.Tag)
                    ""
                    (+)

            let seen = ResizeArray<string>()
            use _ = tagsCell |> updatesC |> listenS seen.Add

            do! Expect.Equal("T1T2T3", tagsCell |> sampleC)

            editsStreamSink
            |> sendS (updateEdit 2 (fun state -> { state with Label = "B" }))

            editsStreamSink
            |> sendS (updateEdit 2 (fun state -> { state with Points = 25 }))

            do! Expect.Equal(0, seen.Count, "an edit that moves no key")

            // The move takes its value along, thus select does not run.
            editsStreamSink
            |> sendS (updateEdit 1 (fun state -> { state with Points = 50 }))

            do! Expect.Sequence([ "T2T3T1" ], seen)
            do! Expect.Equal(3, selects.Value)
        }

    [<Test>]
    member _.``a failed transaction leaves the committed value``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, RowIdentity, RowState>>()
            let collection = create idOf [ row 1 "a" 10; row 2 "b" 20 ] [ editsStreamSink ]
            let sorted = collection |> sortBy (fun _ state -> state.Points)
            let labelsCell = labels sorted
            let tagsCell = tags sorted

            do!
                Expect.Throws<InvalidOperationException>(fun () ->
                    runT (fun () ->
                        editsStreamSink
                        |> sendS (
                            (addEdit [ row 3 "c" 0 ])
                                .CombineWith(updateEdit 1 (fun state -> { state with Points = 30 }))
                        )

                        raise (InvalidOperationException "body")))

            do! Expect.Equal(("ab", "T1T2"), (labelsCell |> sampleC, tagsCell |> sampleC))

            editsStreamSink |> sendS (addEdit [ row 3 "c" 15 ])
            do! Expect.Equal(("acb", "T1T3T2"), (labelsCell |> sampleC, tagsCell |> sampleC))
        }

    /// Each fold of each view against a fold of its keys and its snapshot, after each step of random
    /// edits, new orders, new criteria, and new windows. Each seed gives the same sequence at each run.
    [<Test>]
    member _.``each ordered fold matches a fold of its keys after random edits``() =
        task {
            let results = [ for seed in 1..100 -> checkSeed seed ]

            do! Expect.Sequence([], results |> List.collect snd)
            do! Expect.True(List.sumBy fst results > 10_000, "the count of the checks")
        }
