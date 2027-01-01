module SodaFlow.FSharp.Tests.Internal.Cell

open System.Collections.Generic
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

type ``Cell Tests``() =

    [<Test>]
    member _.``Test Transaction``() =
        task {
            let mutable calledBack = false

            TransactionInternal.Apply(fun transaction _ ->
                transaction.Prioritized(Node<unit>.Null, fun transaction -> calledBack <- true))

            do! Expect.True calledBack
        }

    [<Test>]
    member _.``Test Regen``() =
        task {
            let out = List<_>()

            TransactionInternal.Apply(fun transaction _ ->
                let setNeedsRegeneratingAndPrioritized a =
                    transaction.Prioritized(Node<unit>(), (fun _ -> a ()))

                setNeedsRegeneratingAndPrioritized (fun () -> out.Add 1)
                setNeedsRegeneratingAndPrioritized (fun () -> setNeedsRegeneratingAndPrioritized (fun () -> out.Add 4))
                setNeedsRegeneratingAndPrioritized (fun () -> out.Add 2)

                setNeedsRegeneratingAndPrioritized (fun () ->
                    setNeedsRegeneratingAndPrioritized (fun () ->
                        setNeedsRegeneratingAndPrioritized (fun () -> out.Add 6)))

                setNeedsRegeneratingAndPrioritized (fun () -> setNeedsRegeneratingAndPrioritized (fun () -> out.Add 5))
                transaction.Prioritized(Node<unit>(), fun _ -> out.Add 3))

            do! Expect.Sequence([ 1; 2; 3; 4; 5; 6 ], out)
        }

    // An expression with one lift for each two cells has the same values, and a rank that is higher.
    [<Test>]
    member _.``a cell expression has the rank of one lift``() =
        task {
            let at i = constantC 0 |> updatesC |> holdS i

            let rankOf (cell: Cell<int>) =
                use _ = cell |> listenC ignore
                cell.UpdatesImpl.Node.Rank

            let expression3 =
                cell {
                    let! first = at 1
                    and! second = at 2
                    and! third = at 3
                    return first + second + third
                }

            let expression8 =
                cell {
                    let! first = at 1
                    and! second = at 2
                    and! third = at 3
                    and! fourth = at 4
                    and! fifth = at 5
                    and! sixth = at 6
                    and! seventh = at 7
                    and! eighth = at 8
                    return first + second + third + fourth + fifth + sixth + seventh + eighth
                }

            let lifted = (at 1, at 2) |> lift2C (+)

            do! Expect.Equal(rankOf lifted, rankOf expression3)
            do! Expect.Equal(rankOf lifted, rankOf expression8)
        }
