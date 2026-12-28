module SodaFlow.FSharp.Async.Tests.ExecuteWithATokenTests

open System.Collections.Generic
open System.Threading
open System.Threading.Tasks
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Async
open SodaFlow.FSharp.Async
open SodaFlow.FSharp.Async.Tests.TestUtil
open SodaFlow.Tests
open TUnit.Core

/// An operation that ends only at its cancellation, and that counts its starts.
type private Never() =
    let mutable started = 0
    member _.Started = Volatile.Read &started

    member _.Run<'TResult>(token: CancellationToken) : Task<'TResult> =
        Interlocked.Increment &started |> ignore
        let gate = TaskCompletionSource<'TResult>()
        token.Register(fun () -> gate.TrySetCanceled token |> ignore) |> ignore
        gate.Task

/// The Execute that this package adds, for a cell that can hold None, on each of its three types.
type ExecuteWithATokenTests() =

    let call (kind: string) (never: Never) : (Cell<int option> -> CancellationToken -> Task) * Cell<int> =
        match kind with
        | "status" ->
            let status =
                neverS<int>()
                |> mapAsync
                    (sinkS<int>())
                    (sinkS<exn>())
                    unexpected
                    (fun _ _ token -> never.Run token)
                    (parallelStrategy ())
                    None
                    None
                    true

            (fun cell token -> status.Execute(cell, token)), (status.ItemsCell |> mapC (fun items -> items.Count))
        | "pipeline" ->
            let pipeline =
                neverS<int>()
                |> mapAsyncS unexpected (fun _ token -> never.Run<int> token) (parallelStrategy ())

            (fun cell token -> pipeline.Execute(cell, token)), (pipeline.ItemsCell |> mapC (fun items -> items.Count))
        | _ ->
            let listening =
                neverS<int>()
                |> listenAsync unexpected (fun _ token -> never.Run<int> token) (parallelStrategy ()) None None true

            (fun cell token -> listening.Execute(cell, token)), (listening.ItemsCell |> mapC (fun items -> items.Count))

    [<Test>]
    [<Arguments("status")>]
    [<Arguments("pipeline")>]
    [<Arguments("listen")>]
    member _.``a token cancels the value that it came with``(kind: string) =
        task {
            let never = Never()
            let execute, countCell = call kind never
            use source = new CancellationTokenSource()

            let canceled = execute (constantC (Some 1)) source.Token
            let other = execute (constantC (Some 2)) CancellationToken.None
            do! Expect.Equal(2, never.Started)

            source.Cancel()
            waitUntil (fun () -> canceled.IsCompleted && countCell |> sampleC = 1)
            do! Expect.True canceled.IsCanceled
            do! Expect.False other.IsCompleted
        }

    [<Test>]
    [<Arguments("status")>]
    [<Arguments("pipeline")>]
    [<Arguments("listen")>]
    member _.``a token that is canceled before the call admits nothing``(kind: string) =
        task {
            let never = Never()
            let execute, countCell = call kind never
            let updates = List<int>()
            use _listener = countCell |> updatesC |> listenS updates.Add
            let task = execute (constantC (Some 1)) (CancellationToken(true))

            do! Expect.True task.IsCanceled
            do! Expect.Sequence([], updates)
            do! Expect.Equal(0, never.Started)
        }
