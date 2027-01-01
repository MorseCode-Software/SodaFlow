module SodaFlow.FSharp.Tests.SingleSelection

open System
open System.Collections.Generic
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

let private list (items: string list) : IReadOnlyList<string> = List<string>(items) :> IReadOnlyList<_>

type ``Single Selection Tests``() =

    [<Test>]
    member _.``a list without the selection gives no selection``() =
        task {
            let itemsCellSink = sinkC (list [ "a"; "b" ])
            let selection = SingleSelection.Create(itemsCellSink, Some "b")
            itemsCellSink |> sendC (list [ "a"; "c" ])
            do! Expect.Equal(None, selection.SelectedCell |> sampleC)
        }

    [<Test>]
    member _.``a request and a new list in one transaction are judged against the new list``() =
        task {
            let itemsCellSink = sinkC (list [ "a"; "b" ])
            let requestsStreamSink = sinkS<string option>()

            let selection =
                SingleSelection.Create(itemsCellSink, Some "b", selectionsStream = requestsStreamSink)

            Transaction.run (fun () ->
                requestsStreamSink |> sendS (Some "d")
                itemsCellSink |> sendC (list [ "c"; "d" ]))

            do! Expect.Equal(Some "d", selection.SelectedCell |> sampleC)
        }

    [<Test>]
    member _.``the callback gets the neighbor of the row that left and never runs for an empty list``() =
        task {
            let itemsCellSink = sinkC (list [ "a"; "b"; "c" ])
            let calls = List<SelectionFallback<string>>()

            let selection =
                SingleSelection.Create(
                    itemsCellSink,
                    Some "b",
                    chooseSelection =
                        (fun fallback ->
                            calls.Add fallback
                            fallback.Items[max 0 (min fallback.LostIndex (fallback.Items.Count - 1))])
                )

            itemsCellSink |> sendC (list [ "a"; "c" ])
            do! Expect.Equal(Some "c", selection.SelectedCell |> sampleC)
            do! Expect.Equal(Some "b", calls[0].LostSelection)
            do! Expect.Equal(1, calls[0].LostIndex)
            itemsCellSink |> sendC (list [])
            do! Expect.Equal(None, selection.SelectedCell |> sampleC)
            do! Expect.Equal(1, calls.Count)
        }

    [<Test>]
    member _.``an int works as the item``() =
        task {
            let itemsCellSink = sinkC (List<int>([ 1; 2 ]) :> IReadOnlyList<_>)
            let selection = SingleSelection.Create(itemsCellSink, Some 2)
            itemsCellSink |> sendC (List<int>([ 1; 3 ]) :> IReadOnlyList<_>)
            do! Expect.Equal(None, selection.SelectedCell |> sampleC)
        }

    [<Test>]
    member _.``Create rejects a null cell of the list by its name``() =
        task {
            let paramName =
                try
                    SingleSelection.Create(Unchecked.defaultof<Cell<IReadOnlyList<string>>>, None)
                    |> ignore

                    None
                with :? ArgumentNullException as e ->
                    Some e.ParamName

            do! Expect.Equal(Some "itemsCell", paramName)
        }
