module SodaFlow.FSharp.Tests.Internal.Cell

open System.Collections.Generic
open SodaFlow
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
