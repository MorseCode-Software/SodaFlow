module SodaFlow.FSharp.Tests.MultipleSelection

open System
open System.Collections.Generic
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

let private list (items: string list) : IReadOnlyList<string> = List<string>(items) :> IReadOnlyList<_>

let private itemsOf (selection: MultipleSelection<string>) =
    selection.SelectedCell |> sampleC |> List.ofSeq |> List.sort

type ``Multiple Selection Tests``() =

    [<Test>]
    member _.``a selection of several items follows its requests and its list``() =
        task {
            let itemsCellSink = sinkC (list [ "a"; "b"; "c" ])
            let selectionsStreamSink = sinkS<SelectionEdit<string>>()

            let selection =
                MultipleSelection.Create(itemsCellSink, [ "a"; "z" ], [ selectionsStreamSink ])

            let isSelected = selection.IsSelectedCell "c"
            use _listener = isSelected |> listenC ignore
            do! Expect.Sequence([ "a" ], itemsOf selection)

            selectionsStreamSink |> sendS (SelectionEdit<_>.Toggle("a", "c"))
            do! Expect.Sequence([ "c" ], itemsOf selection)
            do! Expect.Equal(true, isSelected |> sampleC)

            // A request and a new list in one transaction are judged against the new list.
            Transaction.run (fun () ->
                selectionsStreamSink |> sendS (SelectionEdit<_>.Select("d", "b"))
                itemsCellSink |> sendC (list [ "c"; "d" ]))

            do! Expect.Sequence([ "c"; "d" ], itemsOf selection)
        }

    [<Test>]
    member _.``a comparer tells which items are the same``() =
        task {
            let itemsCellSink = sinkC (list [ "a"; "b" ])

            let selection =
                MultipleSelection.Create(itemsCellSink, [ "A" ], [], comparer = StringComparer.OrdinalIgnoreCase)

            use _listener = selection.SelectedCell |> listenC ignore
            do! Expect.Sequence([ "a" ], itemsOf selection)
            itemsCellSink |> sendC (list [ "A"; "b" ])
            do! Expect.Sequence([ "A" ], itemsOf selection)
        }
