module SodaFlow.FSharp.Tests.Internal.Transaction

open System
open System.Threading
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

type ``Transaction Tests``() =

    [<Test>]
    member _.``Post See Outside``() =
        task {
            use re = new AutoResetEvent false

            let! actual =
                async {
                    use cts = new CancellationTokenSource()

                    let! a =
                        async {
                            Transaction.post (fun () ->
                                re.Set() |> ignore
                                // The posted action waits for the cancel, and not for a fixed time. The
                                // timeout only ends a test that is defective.
                                cts.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds 30.0) |> ignore
                                cts.Token.ThrowIfCancellationRequested())
                        }
                        |> Async.StartChild

                    re.WaitOne() |> ignore
                    cts.Cancel()

                    try
                        do! a
                        return None
                    with :? OperationCanceledException as e ->
                        return Some e
                }

            do! Expect.True(Option.isSome actual)
        }
