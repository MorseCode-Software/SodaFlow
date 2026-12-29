module SodaFlow.FSharp.Collections.Tests.DerivedCollectionTests

open System
open System.Collections.Generic
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Collections
open SodaFlow.FSharp.Collections
open SodaFlow.Tests
open TUnit.Core

type SaleIdentity = { Id: int; Product: string }

type Sale = { Region: string; Amount: int }

let private sale id product region amount =
    item { Id = id; Product = product } { Region = region; Amount = amount }

let private createSales editStreams =
    create
        (fun (identity: SaleIdentity) -> identity.Id)
        [ sale 3 "pen" "EU" 5; sale 1 "ink" "US" 7; sale 2 "pen" "EU" 9 ]
        editStreams

let private keysOf (collection: ReactiveCollection<'TKey, 'TIdentity, 'TState>) =
    List<'TKey>(collection |> keysCell |> sampleC)

type ``Derived Collection Tests``() =

    [<Test>]
    member _.``mapStates gives the same items with a new state, in the order of arrival``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, SaleIdentity, Sale>>()

            let labels =
                createSales [ editsStreamSink ]
                |> sortByDescending (fun _ sale -> sale.Amount)
                |> mapStates (fun identity sale -> $"{identity.Product} {sale.Amount}")

            use _listener = labels |> keysCell |> listenC ignore
            editsStreamSink |> sendS (updateEdit 1 (fun sale -> { sale with Amount = 70 }))
            editsStreamSink |> sendS (removeEdit [ 2 ])

            do! Expect.Sequence([ 3; 1 ], keysOf labels)
            do! Expect.Equal(Some "ink 70", labels |> stateCell 1 |> sampleC)
            do! Expect.Equal(None, labels |> stateCell 2 |> sampleC)
        }

    [<Test>]
    member _.``unorderedFoldGroups gives one item for each group that has a member``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, SaleIdentity, Sale>>()

            let totals =
                createSales [ editsStreamSink ]
                |> groupBy (fun _ sale -> sale.Region)
                |> unorderedFoldGroups (fun _ sale -> sale.Amount) 0 (+) (-)

            use _listener = totals |> keysCell |> listenC ignore
            do! Expect.Sequence([ "EU"; "US" ], keysOf totals)
            do! Expect.Equal(Some 14, totals |> stateCell "EU" |> sampleC)

            editsStreamSink
            |> sendS (updateEdit 1 (fun sale -> { sale with Region = "EU" }))

            do! Expect.Sequence([ "EU" ], keysOf totals)
            do! Expect.Equal(Some 21, totals |> stateCell "EU" |> sampleC)
        }

    [<Test>]
    member _.``groupByWith compares the groups with its comparer``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, SaleIdentity, Sale>>()

            let counts =
                createSales [ editsStreamSink ]
                |> groupByWith StringComparer.OrdinalIgnoreCase (fun _ sale -> sale.Region)
                |> unorderedFoldGroups (fun _ _ -> 1) 0 (+) (-)

            use _listener = counts |> keysCell |> listenC ignore

            editsStreamSink
            |> sendS (updateEdit 1 (fun sale -> { sale with Region = "eu" }))

            do! Expect.Sequence([ "EU" ], keysOf counts)
            do! Expect.Equal(Some 3, counts |> stateCell "eu" |> sampleC)
        }

    [<Test>]
    member _.``group and groupC give the members of a group as a view``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, SaleIdentity, Sale>>()
            let selectedCellSink = sinkC None

            let byRegion =
                createSales [ editsStreamSink ] |> groupBy (fun _ sale -> sale.Region)

            let european = byRegion |> group "EU"
            let selected = byRegion |> groupC selectedCellSink
            use _europeanListener = european |> keysCell |> listenC ignore
            use _selectedListener = selected |> keysCell |> listenC ignore

            do! Expect.Sequence([ 3; 2 ], keysOf european)
            do! Expect.Sequence([], keysOf selected)

            selectedCellSink |> sendC (Some "US")

            editsStreamSink
            |> sendS (updateEdit 2 (fun sale -> { sale with Region = "US" }))

            do! Expect.Sequence([ 3 ], keysOf european)
            do! Expect.Sequence([ 1; 2 ], keysOf selected)
        }

    [<Test>]
    member _.``leftJoin reads the item that an item names``() =
        task {
            let pricesStreamSink = sinkS<CollectionEdit<string, string, int>>()
            let prices = create id [ item "pen" 2 ] [ pricesStreamSink ]

            let values =
                createSales []
                |> leftJoin prices (fun identity _ -> identity.Product) (fun _ sale price ->
                    match price with
                    | Some price -> sale.Amount * price.State
                    | None -> 0)

            use _listener = values |> keysCell |> listenC ignore
            do! Expect.Equal(Some 10, values |> stateCell 3 |> sampleC)
            do! Expect.Equal(Some 0, values |> stateCell 1 |> sampleC)

            pricesStreamSink |> sendS (addEdit [ item "ink" 3 ])
            do! Expect.Equal(Some 21, values |> stateCell 1 |> sampleC)
        }

    [<Test>]
    member _.``leftJoinOption takes an item that names no key``() =
        task {
            let prices = create id [ item "pen" 2; item "ink" 3 ] []

            let priced =
                createSales []
                |> leftJoinOption
                    prices
                    (fun identity sale -> if sale.Region = "US" then None else Some identity.Product)
                    (fun _ _ price -> price |> Option.map _.State)

            do! Expect.Equal(Some(Some 2), priced |> stateCell 3 |> sampleC)
            do! Expect.Equal(Some None, priced |> stateCell 1 |> sampleC)
        }

    [<Test>]
    member _.``union gives the item of a key of the two sides from its function``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, SaleIdentity, Sale>>()

            let archived =
                create
                    (fun (identity: SaleIdentity) -> identity.Id)
                    [ sale 9 "cap" "EU" 1; sale 2 "pen" "EU" 100 ]
                    [ editsStreamSink ]

            let all =
                createSales []
                |> union
                    (fun first second ->
                        item
                            first.Identity
                            { first.State with
                                Amount = first.State.Amount + second.State.Amount })
                    archived

            use _listener = all |> keysCell |> listenC ignore
            do! Expect.Sequence([ 3; 1; 2; 9 ], keysOf all)
            do! Expect.Equal(Some 109, all |> stateCell 2 |> sampleC |> Option.map _.Amount)

            editsStreamSink |> sendS (removeEdit [ 2 ])
            do! Expect.Equal(Some 9, all |> stateCell 2 |> sampleC |> Option.map _.Amount)
        }

    [<Test>]
    member _.``a selection follows its requests and its collection``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, SaleIdentity, Sale>>()
            let selectionsStreamSink = sinkS<SelectionEdit<int>>()

            let sales =
                create
                    (fun (identity: SaleIdentity) -> identity.Id)
                    [ sale 1 "cap" "EU" 10; sale 2 "pen" "EU" 20; sale 3 "mug" "US" 30 ]
                    [ editsStreamSink ]

            let selection = sales |> createMultipleSelection [ 1; 9 ] [ selectionsStreamSink ]

            let total =
                sales
                |> selected selection
                |> unorderedFold (fun _ state -> state.Amount) 0 (+) (-)

            let isSelected = selection.IsSelectedCell 3
            use _totalListener = total |> listenC ignore
            use _isSelectedListener = isSelected |> listenC ignore
            do! Expect.Equal(10, total |> sampleC)

            selectionsStreamSink |> sendS (SelectionEdit<_>.Toggle(1, 3))
            do! Expect.Equal(30, total |> sampleC)
            do! Expect.Equal(true, isSelected |> sampleC)

            let keys = sales |> keysCell |> sampleC
            selectionsStreamSink |> sendS (SelectionEdit<_>.Replace(keys.Between(3, 2)))
            do! Expect.Equal(50, total |> sampleC)

            editsStreamSink |> sendS (removeEdit [ 3 ])
            do! Expect.Equal(20, total |> sampleC)
            do! Expect.Equal(false, isSelected |> sampleC)
            do! Expect.Sequence([ 2 ], List.ofSeq (selection.SelectedCell |> sampleC))
        }

    [<Test>]
    member _.``a selection of one key follows its collection and its callback``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, SaleIdentity, Sale>>()
            let selectionsStreamSink = sinkS<int option>()

            let sales =
                create
                    (fun (identity: SaleIdentity) -> identity.Id)
                    [ sale 1 "cap" "EU" 10; sale 2 "pen" "EU" 20; sale 3 "mug" "US" 30 ]
                    [ editsStreamSink ]
                |> sortByDescending (fun _ state -> state.Amount)

            let plain = sales |> createSingleSelection (Some 2) selectionsStreamSink

            let neighbor =
                sales
                |> createSingleSelectionWith
                    (fun fallback -> fallback.Items[max 0 (min fallback.LostIndex (fallback.Items.Count - 1))])
                    None
                    selectionsStreamSink

            do! Expect.Equal(Some 2, plain.SelectedCell |> sampleC)
            do! Expect.Equal(Some 3, neighbor.SelectedCell |> sampleC)

            selectionsStreamSink |> sendS (Some 2)
            editsStreamSink |> sendS (removeEdit [ 2 ])
            do! Expect.Equal(None, plain.SelectedCell |> sampleC)
            do! Expect.Equal(Some 1, neighbor.SelectedCell |> sampleC)
        }
