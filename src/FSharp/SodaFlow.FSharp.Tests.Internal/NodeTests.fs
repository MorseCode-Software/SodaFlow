module SodaFlow.FSharp.Tests.Internal.Node

open SodaFlow
open SodaFlow.Tests
open TUnit.Core

type ``Node Tests``() =

    [<Test>]
    member _.``Test Node``() =
        task {
            let a = Node<int>()
            let b = Node<int>()

            TransactionInternal.Apply(fun transaction _ ->
                a.Link(transaction, (fun _ _ -> ()), b) |> ignore
                transaction.Prioritized(a, (fun _ -> ())))

            do! Expect.LessThan(b.Rank, a.Rank)
        }
