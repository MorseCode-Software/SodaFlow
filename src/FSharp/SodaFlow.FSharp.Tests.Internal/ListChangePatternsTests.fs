module SodaFlow.FSharp.Tests.Internal.ListChangePatterns

open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

// The constructors of a list change are internal, thus these tests are here. The result of map gives the
// changes to a user.
let private describe (operation: ListOperation<string>) =
    match operation with
    | ListInsert(item, index) -> sprintf "insert %s at %d" item index
    | ListRemove(item, index) -> sprintf "remove %s at %d" item index
    | ListMove(item, oldIndex, index) -> sprintf "move %s from %d to %d" item oldIndex index
    | ListReplace(oldItem, item, index) -> sprintf "replace %s with %s at %d" oldItem item index

type ``List Change Patterns Tests``() =

    [<Test>]
    member _.``Each Kind Of Operation Gives Its Case``() =
        task {
            let described =
                [ ListOperation<string>.Insert(1, "a")
                  ListOperation<string>.Remove(2, "b")
                  ListOperation<string>.Move(3, 4, "c")
                  ListOperation<string>.Replace(5, "d", "e") ]
                |> List.map describe

            do!
                Expect.Sequence(
                    [ "insert a at 1"
                      "remove b at 2"
                      "move c from 3 to 4"
                      "replace d with e at 5" ],
                    described
                )
        }

    [<Test>]
    member _.``A Reset Gives Its Items And A Change Gives Its Operations``() =
        task {
            let reset = ListChange<string>.Reset([| "x"; "y" |])

            let change =
                ListChange<string>.FromOperations([| ListOperation<string>.Insert(0, "a") |], 1)

            let readReset =
                match reset with
                | ListReset items -> List.ofSeq items
                | ListOperations _ -> []

            let readChange =
                match change with
                | ListReset _ -> []
                | ListOperations operations -> operations |> Seq.map describe |> List.ofSeq

            do! Expect.Sequence([ "x"; "y" ], readReset)
            do! Expect.Sequence([ "insert a at 0" ], readChange)
        }
