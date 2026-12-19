module SodaFlow.FSharp.Async.Tests.AsyncStrategyTestingTests

open System.Collections.Generic
open SodaFlow.Async
open SodaFlow.FSharp
open SodaFlow.FSharp.Async
open SodaFlow.FSharp.Async.Tests.TestUtil
open SodaFlow.Tests
open TUnit.Core

/// Starts each item at its admission, and counts the admissions in its state. The first state is
/// 5, and not the default value of int. Thus, a test can see that createState calls CreateState.
type private CountingStrategy() =
    inherit AsyncConcurrencyStrategy<int>()

    override _.CreateState() = 5

    override _.Admit(state, incoming, _tracked) =
        AsyncStrategyStep(state + 1, [| AsyncToStart<unit>(incoming) |])

    override _.OnCompleted(state, _item, _completion, _tracked) =
        AsyncStrategyResult(state, true, AsyncToStart<unit>.None)

    override _.OnCanceled(state, canceled, _tracked) =
        AsyncStrategyStep(state - canceled.Count, AsyncToStart<unit>.None)

type ``Async Strategy Testing Tests``() =

    [<Test>]
    member _.``createItem gives a new item with the value``() =
        task {
            let first = AsyncStrategyTesting.createItem "a"
            let second = AsyncStrategyTesting.createItem "a"

            do! Expect.Equal("a", first.Value)
            do! Expect.False((first.Id = second.Id))
            do! Expect.False(first.IsCancelRequested)

            first.Cancel()

            do! Expect.True(first.IsCancelRequested)
            do! Expect.False(second.IsCancelRequested)
        }

    [<Test>]
    member _.``track, running, and queued give the item with its status``() =
        task {
            let item = AsyncStrategyTesting.createItem 1
            let tracked = AsyncStrategyTesting.track AsyncItemStatus.Running item
            let runningItem = AsyncStrategyTesting.running item
            let queuedItem = AsyncStrategyTesting.queued item

            do! Expect.Same(item, tracked.Item)
            do! Expect.Equal(AsyncItemStatus.Running, tracked.Status)
            do! Expect.Same(item, runningItem.Item)
            do! Expect.Equal(AsyncItemStatus.Running, runningItem.Status)
            do! Expect.Same(item, queuedItem.Item)
            do! Expect.Equal(AsyncItemStatus.Queued, queuedItem.Status)
        }

    // Each function takes a strategy of a derived type, and a test can apply it to the strategy
    // one time.
    [<Test>]
    member _.``each function calls the strategy and gives what it returns``() =
        task {
            let strategy = CountingStrategy()
            let admit = AsyncStrategyTesting.admit strategy
            let first = AsyncStrategyTesting.createItem ()
            let second = AsyncStrategyTesting.createItem ()

            let state = AsyncStrategyTesting.createState strategy

            do! Expect.Equal(5, state)

            let firstStep = admit state first []
            let secondStep = admit firstStep.State second [ AsyncStrategyTesting.running first ]

            do! Expect.Equal(7, secondStep.State)
            do! Expect.Sequence([ first ], firstStep.Start |> Seq.map _.Item)

            let result =
                AsyncStrategyTesting.onCompleted
                    strategy
                    secondStep.State
                    first
                    (AsyncCompletion.Succeeded())
                    [ AsyncStrategyTesting.running second ]

            do! Expect.Equal(7, result.State)
            do! Expect.True(result.Publish)

            let canceledStep =
                AsyncStrategyTesting.onCanceled strategy result.State [ second ] []

            do! Expect.Equal(6, canceledStep.State)
            do! Expect.Equal(0, canceledStep.Start.Count)
        }

    // queueStrategy: a starts, and b and c wait. The end of a starts b. The functions of the module
    // and a pipeline start the same values at each step.
    [<Test>]
    member _.``queueStrategy through the module starts as a pipeline does``() =
        task {
            // The module.
            let strategy = queueStrategy () :?> AsyncConcurrencyStrategy<unit, obj>

            let items =
                [ "a", AsyncStrategyTesting.createItem ()
                  "b", AsyncStrategyTesting.createItem ()
                  "c", AsyncStrategyTesting.createItem () ]

            let item name =
                items |> List.find (fun (n, _) -> n = name) |> snd

            let names (start: IReadOnlyList<AsyncToStart<unit>>) =
                [ for s in start -> items |> List.find (fun (_, i) -> obj.ReferenceEquals(i, s.Item)) |> fst ]

            let afterA =
                AsyncStrategyTesting.admit strategy (AsyncStrategyTesting.createState strategy) (item "a") []

            let afterB =
                AsyncStrategyTesting.admit strategy afterA.State (item "b") [ AsyncStrategyTesting.running (item "a") ]

            let afterC =
                AsyncStrategyTesting.admit
                    strategy
                    afterB.State
                    (item "c")
                    [ AsyncStrategyTesting.running (item "a")
                      AsyncStrategyTesting.queued (item "b") ]

            let afterEnd =
                AsyncStrategyTesting.onCompleted
                    strategy
                    afterC.State
                    (item "a")
                    (AsyncCompletion.Succeeded())
                    [ AsyncStrategyTesting.queued (item "b")
                      AsyncStrategyTesting.queued (item "c") ]

            let moduleStarts =
                [ names afterA.Start
                  names afterB.Start
                  names afterC.Start
                  names afterEnd.Next ]

            // The pipeline.
            let sourceStreamSink = sinkS<string>()
            let resultsStreamSink = sinkS<string>()
            let errorsStreamSink = sinkS<exn>()
            let op = ControlledOperation<string, string>()
            let seen = HashSet<string>()

            let step () =
                [ for name in [ "a"; "b"; "c" ] do
                      if op.HasStarted name && seen.Add name then
                          yield name ]

            let status =
                sourceStreamSink
                |> mapAsync resultsStreamSink errorsStreamSink unexpected op.Operation (queueStrategy ()) None None true

            sourceStreamSink |> sendS "a"
            let startsOfA = step ()
            sourceStreamSink |> sendS "b"
            let startsOfB = step ()
            sourceStreamSink |> sendS "c"
            let startsOfC = step ()
            op.Release("a", "A")
            waitUntil (fun () -> op.HasStarted "b")
            let startsOfTheEnd = step ()

            status.Dispose()

            do! Expect.Sequence(moduleStarts, [ startsOfA; startsOfB; startsOfC; startsOfTheEnd ])
            do! Expect.True(afterEnd.Publish)
        }
