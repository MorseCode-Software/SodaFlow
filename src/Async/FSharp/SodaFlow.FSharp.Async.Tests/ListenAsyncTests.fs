module SodaFlow.FSharp.Async.Tests.ListenAsyncTests

open System
open System.Collections.Concurrent
open System.Collections.Generic
open System.Threading
open System.Threading.Tasks
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.FSharp.Async
open SodaFlow.FSharp.Async.Tests.TestUtil
open SodaFlow.Tests
open TUnit.Core

type ``ListenAsync Tests``() =

    // A send in a callback throws. Thus, the send in the handler shows that the handler does not
    // run in the transaction of the source.
    [<Test>]
    member _.``listenAsync runs the handler for each send after the transaction``() =
        task {
            let source = sinkS<int> ()
            let echo = sinkS<int> ()
            let echoed = ConcurrentQueue<int>()
            let l = echo |> listenS echoed.Enqueue

            let handler (v: int) (_: CancellationToken) : Task =
                echo |> sendS (v * 10)
                Task.CompletedTask

            let status =
                source |> listenAsync unexpected handler (parallelStrategy ()) None None true

            source |> sendS 1
            source |> sendS 2

            waitUntil (fun () -> echoed.Count = 2)

            do! Expect.SameItems([ 10; 20 ], echoed)

            status.Dispose()
            l |> unlistenL
        }

    // A send in a callback throws. Thus, the send in handleException shows that it does not run in
    // the transaction that records the fault.
    [<Test>]
    member _.``listenAsync gives a fault to handleException after the transaction``() =
        task {
            let source = sinkS<int> ()
            let faults = sinkS<exn> ()
            let reported = ConcurrentQueue<exn>()
            let l = faults |> listenS reported.Enqueue
            let error = InvalidOperationException "handler"

            let handler (_: int) (_: CancellationToken) : Task =
                task {
                    do! Task.Yield()
                    raise error
                }

            let status =
                source
                |> listenAsync (fun e -> faults |> sendS e) handler (parallelStrategy ()) None None true

            source |> sendS 1

            waitUntil (fun () -> reported.Count = 1)

            let mutable first = null
            do! Expect.True(reported.TryPeek(&first))
            do! Expect.Same(error, first)

            status.Dispose()
            l |> unlistenL
        }

    [<Test>]
    member _.``Execute ends when the handler ends``() =
        task {
            let source = sinkS<int> ()
            let gate = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)

            let handler (_: int) (_: CancellationToken) : Task = gate.Task

            let status =
                source |> listenAsync unexpected handler (parallelStrategy ()) None None true

            let result = status.Execute 1
            waitUntil (fun () -> (status.IsRunning |> sampleC))
            do! Expect.False(result.IsCompleted)

            gate.SetResult true
            do! result
            do! Expect.Equal(TaskStatus.RanToCompletion, result.Status)

            status.Dispose()
        }

    [<Test>]
    member _.``Execute of a cell that holds Some runs the handler and gives true``() =
        task {
            let source = sinkS<int> ()
            let handled = ConcurrentQueue<int>()

            let handler (v: int) (_: CancellationToken) : Task =
                handled.Enqueue v
                Task.CompletedTask

            let status =
                source |> listenAsync unexpected handler (parallelStrategy ()) None None true

            let! admitted = status.Execute(constantC (Some 5))
            do! Expect.True(admitted)
            do! Expect.Equal(5, handled |> Seq.exactlyOne)

            status.Dispose()
        }

    [<Test>]
    member _.``Execute of a cell that holds None runs nothing and gives false``() =
        task {
            let source = sinkS<int> ()
            let handled = ConcurrentQueue<int>()

            let handler (v: int) (_: CancellationToken) : Task =
                handled.Enqueue v
                Task.CompletedTask

            let status =
                source |> listenAsync unexpected handler (parallelStrategy ()) None None true

            let! admitted = status.Execute(constantC (None: int option))
            do! Expect.False(admitted)
            do! Expect.True(handled.IsEmpty)

            status.Dispose()
        }

    // The converter puts each int in a group by its parity. One group waits behind its first call,
    // and the other group does not wait for it.
    [<Test>]
    member _.``listenAsyncWithInputConverter gives the strategy its input``() =
        task {
            let source = sinkS<int> ()
            let gate = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
            let started = ConcurrentQueue<int>()

            let handler (v: int) (_: CancellationToken) : Task =
                started.Enqueue v
                if v = 1 then gate.Task :> Task else Task.CompletedTask

            let parity (v: int) = if v % 2 = 0 then "even" else "odd"

            let status =
                source
                |> listenAsyncWithInputConverter
                    unexpected
                    handler
                    (queuePerGroupStrategy id)
                    parity
                    None
                    None
                    true

            source |> sendS 1
            source |> sendS 3
            source |> sendS 2

            waitUntil (fun () -> started.Count = 2)
            do! Task.Delay 50
            do! Expect.Sequence([ 1; 2 ], started)

            gate.SetResult true
            waitUntil (fun () -> started.Count = 3 && (status.Items |> sampleC).Count = 0)

            status.Dispose()
        }

    // A cancellation is not a fault. Thus, handleException throws if the pipeline gives it one.
    [<Test>]
    member _.``listenAsyncWithCancelMatchingComparer cancels with the comparer``() =
        task {
            let source = sinkS<string> ()
            let cancelMatching = sinkS<IReadOnlyCollection<string>> ()
            let canceled = ConcurrentQueue<string>()

            let handler (v: string) (token: CancellationToken) : Task =
                task {
                    try
                        do! Task.Delay(Timeout.Infinite, token)
                    finally
                        canceled.Enqueue v
                }

            let status =
                source
                |> listenAsyncWithCancelMatchingComparer
                    StringComparer.OrdinalIgnoreCase
                    unexpected
                    handler
                    (parallelStrategy ())
                    None
                    (Some cancelMatching)
                    true

            source |> sendS "a"
            source |> sendS "b"
            waitUntil (fun () -> (status.Items |> sampleC).Count = 2 && (status.IsRunning |> sampleC))

            cancelMatching |> sendS ([| "A" |] :> IReadOnlyCollection<string>)

            waitUntil (fun () -> canceled.Count = 1 && (status.Items |> sampleC).Count = 1)
            do! Expect.Sequence([ "a" ], canceled)

            status.Dispose()
            waitUntil (fun () -> canceled.Count = 2)
        }
