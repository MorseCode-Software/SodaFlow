module SodaFlow.FSharp.Tests.Transaction

open System
open System.Collections.Generic
open System.Threading
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

type ``Transaction Tests``() =

    [<Test>]
    member _.``A disposed start hook does not run``() =
        task {
            // A start hook belongs to the process, and a transaction of a different test can start on
            // a different thread. Thus, the hook counts only the transactions of this thread.
            let thread = Environment.CurrentManagedThreadId
            let mutable runs = 0

            let hook =
                Transaction.onStart (fun () ->
                    if Environment.CurrentManagedThreadId = thread then
                        runs <- runs + 1)

            runT ignore
            hook.Dispose()
            runT ignore

            // A second disposal does nothing.
            hook.Dispose()
            runT ignore

            do! Expect.Equal(1, runs)
        }

    [<Test>]
    member _.``postWithFailureHandler runs the release where the transaction fails``() =
        task {
            let mutable ran = false
            let mutable cause: exn option = None

            let streamSink = sinkS<int>()

            let listener =
                streamSink |> listenS (fun _ -> raise (InvalidOperationException "listener"))

            let thrown =
                try
                    runT (fun () ->
                        Transaction.postWithFailureHandler (fun e -> cause <- Some e) (fun () -> ran <- true)
                        streamSink |> sendS 1)

                    None
                with e ->
                    Some e

            listener |> unlistenL

            do! Expect.False ran
            do! Expect.True thrown.IsSome
            do! Expect.True cause.IsSome
            do! Expect.Same(thrown.Value, cause.Value)
        }

    [<Test>]
    member _.``postWithFailureHandler runs no release where the action completes``() =
        task {
            let mutable ran = false
            let mutable released = false

            runT (fun () -> Transaction.postWithFailureHandler (fun _ -> released <- true) (fun () -> ran <- true))

            do! Expect.True ran
            do! Expect.False released
        }

    /// A posted action runs in a transaction of its own. A throw from it fails that transaction, as a
    /// throw from the body of a transaction does.
    [<Test>]
    member _.``A posted action that throws delivers none of its sends``() =
        task {
            let cellSink = sinkC 0

            let thrown =
                try
                    runT (fun () ->
                        Transaction.post (fun () ->
                            cellSink |> sendC 9
                            raise (InvalidOperationException "post")))

                    false
                with :? InvalidOperationException ->
                    true

            do! Expect.True thrown
            do! Expect.Equal(0, cellSink |> sampleC)
        }

    /// A transaction that fails drops the actions that it posted, and a posted action runs in a
    /// transaction of its own. Thus, a posted action that throws runs none of its posts.
    [<Test>]
    member _.``A posted action that throws runs none of its posts``() =
        task {
            let mutable ran = false

            let thrown =
                try
                    runT (fun () ->
                        Transaction.post (fun () ->
                            Transaction.post (fun () -> ran <- true)
                            raise (InvalidOperationException "post")))

                    false
                with :? InvalidOperationException ->
                    true

            do! Expect.True thrown
            do! Expect.False ran
        }

    [<Test>]
    member _.Post() =
        task {
            let cell =
                runT (fun () ->
                    let streamSink = sinkS ()
                    streamSink |> sendS 2
                    streamSink |> holdS 1)

            let mutable value = 0
            Transaction.post (fun () -> value <- cell |> sampleC)
            do! Expect.Equal(2, value)
        }

    [<Test>]
    member _.``Nested Post``() =
        task {
            let cell =
                runT (fun () ->
                    let streamSink = sinkS ()
                    streamSink |> sendS 2

                    Transaction.post (fun () ->
                        streamSink |> sendS 3
                        Transaction.post (fun () -> streamSink |> sendS 5))

                    Transaction.post (fun () -> streamSink |> sendS 4)
                    streamSink |> holdS 1)

            do! Expect.Equal(5, cell |> sampleC)
        }

    [<Test>]
    member _.``Post In Transaction``() =
        task {
            let mutable value = 0
            let mutable valueInsideTransaction = -1

            runT (fun () ->
                let streamSink = sinkS ()
                streamSink |> sendS 2
                let cell = streamSink |> holdS 1
                Transaction.post (fun () -> value <- cell |> sampleC)
                valueInsideTransaction <- value)

            do! Expect.Equal(0, valueInsideTransaction)
            do! Expect.Equal(2, value)
        }

    [<Test>]
    member _.``Post In Nested Transaction``() =
        task {
            let mutable value = 0
            let mutable valueInsideTransaction = -1

            runT (fun () ->
                let streamSink = sinkS ()
                streamSink |> sendS 2

                runT (fun () ->
                    let cell = streamSink |> holdS 1
                    Transaction.post (fun () -> value <- cell |> sampleC))

                valueInsideTransaction <- value)

            do! Expect.Equal(0, valueInsideTransaction)
            do! Expect.Equal(2, value)
        }

    [<Test>]
    member _.``Is Active``() =
        task {
            let isActive = runT Transaction.isActive
            do! Expect.True(isActive)
        }

    [<Test>]
    member _.``Is Not Active``() =
        task {
            let isActive = Transaction.isActive ()
            do! Expect.False(isActive)
        }

    [<Test>]
    member _.``Is Not Active Separate Thread``() =
        task {
            let mutable threadIsActive1 = None
            let mutable threadIsActive2 = None
            let mutable threadIsActive3 = None
            let mutable threadIsActive4 = None
            let mutable threadIsActive5 = None

            Thread(fun () ->
                threadIsActive1 <- Some(Transaction.isActive ())
                Thread.Sleep 500
                threadIsActive2 <- Some(Transaction.isActive ())

                runT (fun () ->
                    threadIsActive3 <- Some(Transaction.isActive ())
                    Thread.Sleep 500
                    threadIsActive4 <- Some(Transaction.isActive ()))

                threadIsActive5 <- Some(Transaction.isActive ()))
                .Start()

            Thread.Sleep 250
            let isActive1 = Transaction.isActive ()
            Thread.Sleep 500
            let isActive2 = Transaction.isActive ()
            Thread.Sleep 500
            let isActive3 = Transaction.isActive ()

            do! Expect.False(isActive1)
            do! Expect.False(isActive2)
            do! Expect.False(isActive3)

            let getAssertIsFalseValue =
                function
                | Some v -> v
                | None -> true

            let getAssertIsTrueValue =
                function
                | Some v -> v
                | None -> false

            do! Expect.False(getAssertIsFalseValue threadIsActive1)
            do! Expect.False(getAssertIsFalseValue threadIsActive2)
            do! Expect.True(getAssertIsTrueValue threadIsActive3)
            do! Expect.True(getAssertIsTrueValue threadIsActive4)
            do! Expect.False(getAssertIsFalseValue threadIsActive5)
        }

    // A throw from the body of a transaction fails it, as a throw from a listener does. The sends
    // before the throw do not reach the graph, and the next transaction works.
    [<Test>]
    member _.``a throw from the body discards the sends before it``() =
        task {
            let streamSink = sinkS ()
            let heldCell = streamSink |> holdS 0
            let out = List<int>()
            let listener = streamSink |> listenS out.Add

            let thrown =
                try
                    runT (fun () ->
                        streamSink |> sendS 1
                        raise (InvalidOperationException "body"))

                    None
                with :? InvalidOperationException as e ->
                    Some e

            do! Expect.Equal(Some "body", thrown |> Option.map (fun e -> e.Message))
            do! Expect.Equal(0, out.Count)
            do! Expect.Equal(0, heldCell |> sampleC)

            streamSink |> sendS 2
            listener |> unlistenL

            do! Expect.Sequence([ 2 ], out)
            do! Expect.Equal(2, heldCell |> sampleC)
        }

    // A failed transaction discards its sends, but not the graph that it built. A stream that the
    // body of a failed transaction made must fire in a later transaction.
    [<Test>]
    member _.``a stream that a body that throws made fires in a later transaction``() =
        task {
            let streamSink = sinkS ()
            let made = List<Stream<int>>()

            let thrown =
                try
                    runT (fun () ->
                        made.Add(streamSink |> mapS (fun x -> x + 100))
                        raise (InvalidOperationException "body"))

                    None
                with :? InvalidOperationException as e ->
                    Some e

            do! Expect.Equal(Some "body", thrown |> Option.map (fun e -> e.Message))

            let out = List<int>()
            let listener = made[0] |> listenS out.Add
            streamSink |> sendS 5
            listener |> unlistenL

            do! Expect.Sequence([ 105 ], out)
        }
