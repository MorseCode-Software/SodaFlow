module SodaFlow.FSharp.Tests.Stream

open System
open System.Collections.Generic
open System.Runtime.CompilerServices
open System.Threading
open System.Threading.Tasks
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

// These two run out of the tests that assert on them, and not by preference. Each one is correct
// only if a GC collects a weak listener when the local that holds it goes out of scope. A task
// block does not give that local a frame that ends, and an internal `let f () = ...` does not give
// it one. The state machine holds each local for the life of the method, and F# puts a local
// function with one use inline. Thus, the part that must go out of scope is its own function, out
// of its caller, as the C# tests also do.

// Each generation, not only generation 0, as the C# tests do. These tests are correct only if
// a GC reclaims a listener when no code roots it. A generation-0 collection reclaims only what
// stays in generation 0. A full suite in one process allocates a sufficient quantity, thus the
// GC usually moves the listener to a higher generation before the test asks. The listener then
// stays in memory and continues to fire.
//
// The finalizer step and the second collection are for the sweep mechanism of
// StreamListenerManager, which asks for a sweep when a GC finalizes it. No code here waits on
// that sweep, because Send removes the dead targets itself.
let private collect () =
    GC.Collect()
    GC.WaitForPendingFinalizers()
    GC.Collect()

[<MethodImpl(MethodImplOptions.NoInlining)>]
let private listenAndSend (streamSink: StreamSink<int>) (out: List<int>) (values: int list) =
    let listener = streamSink |> listenS out.Add
    values |> List.iter (fun v -> streamSink |> sendS v)
    // Only this function holds the listener, and it must hold it until the sends are done.
    GC.KeepAlive listener

[<MethodImpl(MethodImplOptions.NoInlining)>]
let private listenAndSendMapped
    (streamSink: StreamSink<int>)
    (secondStream: Stream<int>)
    (out: List<int>)
    (values: int list)
    =
    let listener = secondStream |> listenS out.Add
    values |> List.iter (fun v -> streamSink |> sendS v)
    // Only this function holds the listener, and it must hold it until the sends are done.
    GC.KeepAlive listener

[<MethodImpl(MethodImplOptions.NoInlining)>]
let private listenAndDrop () =
    let streamSink = sinkS ()
    let out = List<_>()

    listenAndSend streamSink out [ 1; 2 ]

    collect ()
    streamSink |> sendS 3
    streamSink |> sendS 4
    out

[<MethodImpl(MethodImplOptions.NoInlining)>]
let private listenAndDropInner (streamSink: StreamSink<int>) (out: List<int>) =
    let secondStream = streamSink |> mapS ((+) 1)

    listenAndSend streamSink out [ 1; 2 ]

    collect ()

    listenAndSendMapped streamSink secondStream out [ 3; 4; 5 ]

[<MethodImpl(MethodImplOptions.NoInlining)>]
let private listenAndDropWithMap () =
    let streamSink = sinkS ()
    let out = List<_>()

    listenAndDropInner streamSink out

    collect ()
    streamSink |> sendS 6
    streamSink |> sendS 7
    out

#if NET
// The bytes that one send allocates, after the first sends make the spare queues of the
// transaction and compile the code. The reference assemblies of net472 do not have the read of
// the bytes that a thread allocated.
let private bytesForEachSend (build: Stream<'TIn> -> Stream<'TOut>) (value: 'TIn) =
    let sends = 1000
    let streamSink = sinkS ()
    let listener = build streamSink |> listenS ignore

    for _ in 1..sends do
        streamSink |> sendS value

    let before = GC.GetAllocatedBytesForCurrentThread()

    for _ in 1..sends do
        streamSink |> sendS value

    let bytes = GC.GetAllocatedBytesForCurrentThread() - before
    listener |> unlistenL
    bytes / int64 sends
#endif

// The map counts each value that gets to it. A listener that stays on the sink keeps the map alive,
// thus a send after a collection shows that listener as a count.
[<MethodImpl(MethodImplOptions.NoInlining)>]
let private listenOnceAsyncOnACountedMap
    (streamSink: StreamSink<int>)
    (count: int ref)
    (start: Stream<int> -> Task<int>)
    =
    let mappedStream =
        streamSink
        |> mapS (fun x ->
            count.Value <- count.Value + 1
            x)

    start mappedStream

// The async that this makes never runs. The send fails the transaction after the stream fired. The
// async is out of scope when this returns, thus a GC can finalize its task. The check of each test
// for an unobserved task exception then finds a fault that no code observed.
[<MethodImpl(MethodImplOptions.NoInlining)>]
let private failATransactionForAnAsyncThatNeverRuns (streamSink: StreamSink<int>) (token: CancellationToken option) =
    let never = streamSink |> listenOnceAsyncS

    match token with
    | Some canceled ->
        let t = Async.StartAsTask(never, cancellationToken = canceled)
        (t :> IAsyncResult).AsyncWaitHandle.WaitOne() |> ignore
    | None -> ()

    let failed =
        try
            streamSink |> sendS 1
            false
        with :? InvalidOperationException ->
            true

    GC.KeepAlive never
    failed

type ``Stream Tests``() =

    [<Test>]
    member _.``Test Stream Send``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()
            let listener = streamSink |> listenS out.Add
            streamSink |> sendS 5
            listener |> unlistenL
            do! Expect.Sequence([ 5 ], out)
            streamSink |> sendS 6
            do! Expect.Sequence([ 5 ], out)
        }

    [<Test>]
    member _.``Test Stream Send In Callback Throws Exception``() =
        task {
            let streamSink = sinkS ()
            let secondStreamSink = sinkS ()

            let actual =
                (use _let = streamSink |> listenS (secondStreamSink |> flip sendS)

                 try
                     streamSink |> sendS 5
                     None
                 with :? InvalidOperationException as e ->
                     Some e)

            do!
                actual
                |> assertExceptionExists (fun e ->
                    Expect.Equal(
                        "Send may not be called inside a callback, such as a listener or the function of Map. To send from there, call Transaction.Post (Transaction.post in F#), which sends after this transaction, or compute the value in the graph.",
                        e.Message
                    ))
        }

    [<Test>]
    member _.``Test Stream Send In Map Throws Exception``() =
        task {
            let streamSink = sinkS ()
            let secondStreamSink = sinkS ()

            let actual =
                (use _let = streamSink |> mapS (secondStreamSink |> flip sendS) |> listenS id

                 try
                     streamSink |> sendS 5
                     None
                 with :? InvalidOperationException as e ->
                     Some e)

            do!
                actual
                |> assertExceptionExists (fun e ->
                    Expect.Equal(
                        "Send may not be called inside a callback, such as a listener or the function of Map. To send from there, call Transaction.Post (Transaction.post in F#), which sends after this transaction, or compute the value in the graph.",
                        e.Message
                    ))
        }

    [<Test>]
    member _.``Test Stream Send In Cell Map Throws Exception``() =
        task {
            let cell = constantC 5
            let secondStreamSink = sinkS ()

            let actual =
                (try
                    use _let = cell |> mapC (secondStreamSink |> flip sendS) |> listenC id
                    None
                 with :? InvalidOperationException as e ->
                     Some e)

            do!
                actual
                |> assertExceptionExists (fun e ->
                    Expect.Equal(
                        "Send may not be called inside a callback, such as a listener or the function of Map. To send from there, call Transaction.Post (Transaction.post in F#), which sends after this transaction, or compute the value in the graph.",
                        e.Message
                    ))
        }

    [<Test>]
    member _.``Test Stream Send In Cell Lift Throws Exception``() =
        task {
            let cell = constantC 5
            let secondCell = constantC 7
            let secondStreamSink = sinkS ()

            let actual =
                (try
                    use _let =
                        (cell, secondCell)
                        |> lift2C (fun _ _ -> secondStreamSink |> sendS 5)
                        |> listenC id

                    None
                 with :? InvalidOperationException as e ->
                     Some e)

            do!
                actual
                |> assertExceptionExists (fun e ->
                    Expect.Equal(
                        "Send may not be called inside a callback, such as a listener or the function of Map. To send from there, call Transaction.Post (Transaction.post in F#), which sends after this transaction, or compute the value in the graph.",
                        e.Message
                    ))
        }

    [<Test>]
    member _.``Test Stream Send In Cell Apply Throws Exception``() =
        task {
            let cell = constantC 5
            let secondStreamSink = sinkS ()
            let secondCell = constantC (fun _ -> secondStreamSink |> sendS 5)

            let actual =
                (try
                    use _let = cell |> applyC secondCell |> listenC id
                    None
                 with :? InvalidOperationException as e ->
                     Some e)

            do!
                actual
                |> assertExceptionExists (fun e ->
                    Expect.Equal(
                        "Send may not be called inside a callback, such as a listener or the function of Map. To send from there, call Transaction.Post (Transaction.post in F#), which sends after this transaction, or compute the value in the graph.",
                        e.Message
                    ))
        }

    [<Test>]
    member _.``Test Map``() =
        task {
            let streamSink = sinkS ()
            let stream = streamSink |> mapS ((+) 2 >> string)
            let out = List<_>()
            let listener = stream |> listenS out.Add
            streamSink |> sendS 5
            streamSink |> sendS 3
            listener |> unlistenL
            do! Expect.Sequence([ "7"; "5" ], out)
        }

    [<Test>]
    member _.``Test OrElse Non-Simultaneous``() =
        task {
            let firstStreamSink = sinkS ()
            let secondStreamSink = sinkS ()
            let out = List<_>()
            let listener = (firstStreamSink, secondStreamSink) |> orElseS |> listenS out.Add
            firstStreamSink |> sendS 7
            firstStreamSink |> sendS 9
            firstStreamSink |> sendS 8
            listener |> unlistenL
            do! Expect.Sequence([ 7; 9; 8 ], out)
        }

    [<Test>]
    member _.``Test OrElse Simultaneous 1``() =
        task {
            let firstStreamSink = sinkWithCoalesceS (fun _ r -> r)
            let secondStreamSink = sinkWithCoalesceS (fun _ r -> r)
            let out = List<_>()
            let listener = (secondStreamSink, firstStreamSink) |> orElseS |> listenS out.Add

            runT (fun () ->
                firstStreamSink |> sendS 7
                secondStreamSink |> sendS 60)

            runT (fun () -> firstStreamSink |> sendS 9)

            runT (fun () ->
                firstStreamSink |> sendS 7
                firstStreamSink |> sendS 60
                secondStreamSink |> sendS 8
                secondStreamSink |> sendS 90)

            runT (fun () ->
                secondStreamSink |> sendS 8
                secondStreamSink |> sendS 90
                firstStreamSink |> sendS 7
                firstStreamSink |> sendS 60)

            runT (fun () ->
                secondStreamSink |> sendS 8
                firstStreamSink |> sendS 7
                secondStreamSink |> sendS 90
                firstStreamSink |> sendS 60)

            listener |> unlistenL
            do! Expect.Sequence([ 60; 9; 90; 90; 90 ], out)
        }

    [<Test>]
    member _.``Test OrElse Simultaneous 2``() =
        task {
            let streamSink = sinkS ()
            let secondStream = streamSink |> mapS ((*) 2)
            let out = List<_>()
            let listener = (streamSink, secondStream) |> orElseS |> listenS out.Add
            streamSink |> sendS 7
            streamSink |> sendS 9
            listener |> unlistenL
            do! Expect.Sequence([ 7; 9 ], out)
        }

    [<Test>]
    member _.``Test OrElse Left Bias``() =
        task {
            let streamSink = sinkS ()
            let secondStream = streamSink |> mapS ((*) 2)
            let out = List<_>()
            let listener = (secondStream, streamSink) |> orElseS |> listenS out.Add
            streamSink |> sendS 7
            streamSink |> sendS 9
            listener |> unlistenL
            do! Expect.Sequence([ 14; 18 ], out)
        }

    [<Test>]
    member _.``Test Merge Non-Simultaneous``() =
        task {
            let firstStreamSink = sinkS ()
            let secondStreamSink = sinkS ()
            let out = List<_>()
            let listener = (firstStreamSink, secondStreamSink) |> mergeS (+) |> listenS out.Add
            firstStreamSink |> sendS 7
            firstStreamSink |> sendS 9
            firstStreamSink |> sendS 8
            listener |> unlistenL
            do! Expect.Sequence([ 7; 9; 8 ], out)
        }

    [<Test>]
    member _.``Test Merge Simultaneous``() =
        task {
            let streamSink = sinkS ()
            let secondStream = streamSink |> mapS ((*) 2)
            let out = List<_>()
            let listener = (streamSink, secondStream) |> mergeS (+) |> listenS out.Add
            streamSink |> sendS 7
            streamSink |> sendS 9
            listener |> unlistenL
            do! Expect.Sequence([ 21; 27 ], out)
        }

    [<Test>]
    member _.``AccumAll Applies Each Event Of A Transaction In List Order``() =
        task {
            let addedStreamSink = sinkS ()
            let factorsStreamSink = sinkS<string>()
            let resetsStreamSink = sinkS<unit>()
            let out = List<_>()

            use _listener =
                accumAllS
                    1
                    [ addedStreamSink |> onS (fun added total -> total + added)
                      factorsStreamSink |> onS (fun factor total -> total * factor.Length)
                      resetsStreamSink |> onS (fun () _ -> 0) ]
                |> listenC out.Add

            runT (fun () ->
                factorsStreamSink |> sendS "0123456789"
                addedStreamSink |> sendS 2)

            addedStreamSink |> sendS 1
            resetsStreamSink |> sendS ()
            do! Expect.Sequence([ 1; 30; 31; 0 ], out)
        }

    [<Test>]
    member _.``AccumAllLazy Starts From A Loop``() =
        task {
            let streamSink = sinkS ()

            let struct (_, totalCell) =
                loopC (fun startCell ->
                    let totalCell =
                        accumAllLazyS
                            (startCell |> sampleLazyC)
                            [ streamSink |> onS (fun value total -> total + value) ]

                    struct (constantC 5, totalCell))

            streamSink |> sendS 2
            do! Expect.Equal(7, totalCell |> sampleC)
        }

    // A merge of a list folds the simultaneous values from the first stream in the list, whatever
    // the sequence of the sends. A function that is not associative shows the sequence.
    [<Test>]
    member _.``Test Merge All Folds In List Order``() =
        task {
            let firstStreamSink = sinkS ()
            let secondStreamSink = sinkS ()
            let thirdStreamSink = sinkS ()
            let out = List<_>()

            let listener =
                [ firstStreamSink; secondStreamSink; thirdStreamSink ]
                |> mergeAllS (fun left right -> left + "," + right)
                |> listenS out.Add

            runT (fun () ->
                thirdStreamSink |> sendS "c"
                firstStreamSink |> sendS "a"
                secondStreamSink |> sendS "b")

            runT (fun () ->
                thirdStreamSink |> sendS "c"
                firstStreamSink |> sendS "a")

            secondStreamSink |> sendS "b"
            listener |> unlistenL
            do! Expect.Sequence([ "a,b,c"; "a,c"; "b" ], out)
        }

    [<Test>]
    member _.``MergeToList Keeps Each Value In List Order``() =
        task {
            let firstStreamSink = sinkS ()
            let secondStreamSink = sinkS ()
            let thirdStreamSink = sinkS ()
            let out = List<_>()

            use _listener =
                [ firstStreamSink; secondStreamSink; thirdStreamSink ]
                |> mergeToListS
                |> listenS out.Add

            runT (fun () ->
                thirdStreamSink |> sendS "c"
                firstStreamSink |> sendS "a"
                secondStreamSink |> sendS "b")

            secondStreamSink |> sendS "d"
            do! Expect.Sequence([ [ "a"; "b"; "c" ]; [ "d" ] ], out)
        }

    [<Test>]
    member _.``Now Fires One Time In The Transaction That Makes It``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()
            use _listener = runT (fun () -> orElseS (nowS 1, streamSink) |> listenS out.Add)
            streamSink |> sendS 2
            do! Expect.Sequence([ 1; 2 ], out)
        }

    [<Test>]
    member _.``Now With No Transaction Throws``() =
        task { do! Expect.Throws<InvalidOperationException>(fun () -> nowS 1 |> ignore) }

    [<Test>]
    member _.``Test Coalesce``() =
        task {
            let streamSink = sinkWithCoalesceS (+)
            let out = List<_>()
            let listener = streamSink |> listenS out.Add
            runT (fun () -> streamSink |> sendS 2)

            runT (fun () ->
                streamSink |> sendS 8
                streamSink |> sendS 40)

            listener |> unlistenL
            do! Expect.Sequence([ 2; 48 ], out)
        }

    [<Test>]
    member _.``Test Coalesce 2``() =
        task {
            let streamSink = sinkWithCoalesceS (+)
            let out = List<_>()
            let listener = streamSink |> listenS out.Add
            runT (fun () -> Seq.init 5 ((+) 1) |> Seq.iter (streamSink |> flip sendS))
            runT (fun () -> Seq.init 5 ((+) 6) |> Seq.iter (streamSink |> flip sendS))
            listener |> unlistenL
            do! Expect.Sequence([ 15; 40 ], out)
        }

    [<Test>]
    member _.``Test Filter``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()
            let listener = streamSink |> filterS Char.IsUpper |> listenS out.Add
            streamSink |> sendS 'H'
            streamSink |> sendS 'o'
            streamSink |> sendS 'I'
            listener |> unlistenL
            do! Expect.Sequence([ 'H'; 'I' ], out)
        }

    [<Test>]
    member _.``Test Filter Some``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()
            let listener = streamSink |> filterSomeS |> listenS out.Add
            streamSink |> sendS (Some "tomato")
            streamSink |> sendS None
            streamSink |> sendS (Some "peach")
            streamSink |> sendS None
            streamSink |> sendS (Some "pear")
            listener |> unlistenL
            do! Expect.Sequence([ "tomato"; "peach"; "pear" ], out)
        }

    [<Test>]
    member _.``Test Choose``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()

            let listener =
                streamSink
                |> chooseS (fun (v: string) -> if v.Length > 4 then Some v.Length else None)
                |> listenS out.Add

            streamSink |> sendS "tomato"
            streamSink |> sendS "fig"
            streamSink |> sendS "peach"
            streamSink |> sendS "yam"
            streamSink |> sendS "pear"
            listener |> unlistenL
            do! Expect.Sequence([ 6; 5 ], out)
        }

    [<Test>]
    member _.``Test Choose Matches Map Then Filter Some``() =
        task {
            let streamSink = sinkS ()
            let chosen = List<_>()
            let mapped = List<_>()

            let f (v: string) =
                if v.Length > 4 then Some v.Length else None

            let firstListener = streamSink |> chooseS f |> listenS chosen.Add
            let secondListener = streamSink |> mapS f |> filterSomeS |> listenS mapped.Add
            streamSink |> sendS "tomato"
            streamSink |> sendS "fig"
            streamSink |> sendS "peach"
            firstListener |> unlistenL
            secondListener |> unlistenL
            do! Expect.Sequence(mapped, chosen)
            do! Expect.Sequence([ 6; 5 ], chosen)
        }

    [<Test>]
    member _.``Test Choose None Fires Nothing``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()

            let listener =
                streamSink |> chooseS (fun (_: string) -> Option<int>.None) |> listenS out.Add

            streamSink |> sendS "tomato"
            streamSink |> sendS "peach"
            listener |> unlistenL
            do! Expect.Sequence(List<int>(), out)
        }

#if NET
    // Each pair is two graphs of one node that fire the same values to one listener, as in the C#
    // test of the same name. The two costs are equal unless one node allocates at each firing.
    [<Test>]
    member _.``FilterSome And Choose Allocate What A Filter And A Map Allocate``() =
        task {
            do! Expect.Equal(bytesForEachSend (filterS Option.isSome) (Some 1), bytesForEachSend filterSomeS (Some 1))

            do!
                Expect.Equal(
                    bytesForEachSend (filterS Option.isSome) Option<int>.None,
                    bytesForEachSend filterSomeS Option<int>.None
                )

            // The function of each graph makes one option at each firing.
            do! Expect.Equal(bytesForEachSend (mapS Some) 1, bytesForEachSend (chooseS Some) 1)

            do!
                Expect.Equal(
                    bytesForEachSend (filterS (fun (_: int) -> false)) 1,
                    bytesForEachSend (chooseS (fun (_: int) -> Option<int>.None)) 1
                )
        }
#endif

    [<Test>]
    member _.``Test Loop Stream``() =
        task {
            let streamSink = sinkS ()

            let struct (outStream, mergedStream) =
                loopS (fun sb ->
                    let mergedStream = (streamSink |> mapS (flip (%) 10), sb) |> mergeS (*)
                    let outStream = streamSink |> mapS (flip (/) 10) |> filterS ((<>) 0)
                    struct (outStream, mergedStream))

            let out = List<_>()
            let out2 = List<_>()
            let listener = outStream |> listenS out.Add
            let secondListener = mergedStream |> listenS out2.Add
            streamSink |> sendS 2
            streamSink |> sendS 52
            secondListener |> unlistenL
            listener |> unlistenL
            do! Expect.Sequence([ 5 ], out)
            do! Expect.Sequence([ 2; 10 ], out2)
        }

    [<Test>]
    member _.``Test Loop Cell``() =
        task {
            let cellSink = sinkC 22

            let struct (outCell, liftedCell) =
                loopC (fun cb ->
                    let liftedCell = (cellSink |> mapC (flip (%) 10), cb) |> lift2C (*)
                    let outCell = cellSink |> mapC (flip (/) 10)
                    struct (outCell, liftedCell))

            let out = List<_>()
            let out2 = List<_>()
            let listener = outCell |> listenC out.Add
            let secondListener = liftedCell |> listenC out2.Add
            cellSink |> sendC 2
            cellSink |> sendC 52
            secondListener |> unlistenL
            listener |> unlistenL
            do! Expect.Sequence([ 2; 0; 5 ], out)
            do! Expect.Sequence([ 4; 0; 10 ], out2)
        }

    [<Test>]
    member _.``Test Gate``() =
        task {
            let streamSink = sinkS ()
            let cGateBehaviorSink = sinkB true
            let out = List<_>()
            let listener = streamSink |> gateB cGateBehaviorSink |> listenS out.Add
            streamSink |> sendS 'H'
            cGateBehaviorSink |> sendB false
            streamSink |> sendS 'O'
            cGateBehaviorSink |> sendB true
            streamSink |> sendS 'I'
            listener |> unlistenL
            do! Expect.Sequence([ 'H'; 'I' ], out)
        }

    // The gate reads the value that the cell holds at the start of the transaction of the firing.
    // Thus, a send to the cell in that transaction does not change what the gate keeps.
    [<Test>]
    member _.``A gate of a cell keeps only the firings while the cell holds true``() =
        task {
            let streamSink = sinkS ()
            let gateCellSink = sinkC true
            let out = List<_>()
            let listener = streamSink |> gateC gateCellSink |> listenS out.Add
            streamSink |> sendS 'H'
            gateCellSink |> sendC false
            streamSink |> sendS 'O'
            gateCellSink |> sendC true
            streamSink |> sendS 'I'

            runT (fun () ->
                gateCellSink |> sendC false
                streamSink |> sendS '!')

            streamSink |> sendS '?'
            listener |> unlistenL
            do! Expect.Sequence([ 'H'; 'I'; '!' ], out)
        }

    [<Test>]
    member _.``Test Calm``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()
            let listener = streamSink |> calmS |> listenS out.Add
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 4
            streamSink |> sendS 2
            streamSink |> sendS 4
            streamSink |> sendS 4
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 4
            streamSink |> sendS 2
            streamSink |> sendS 4
            streamSink |> sendS 4
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 4
            streamSink |> sendS 2
            streamSink |> sendS 4
            streamSink |> sendS 4
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 4
            streamSink |> sendS 2
            streamSink |> sendS 4
            streamSink |> sendS 4
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 2
            streamSink |> sendS 4
            streamSink |> sendS 2
            streamSink |> sendS 4
            streamSink |> sendS 4
            streamSink |> sendS 2
            streamSink |> sendS 2
            listener |> unlistenL
            do! Expect.Sequence([ 2; 4; 2; 4; 2; 4; 2; 4; 2; 4; 2; 4; 2; 4; 2; 4; 2; 4; 2; 4; 2 ], out)
        }

    [<Test>]
    member _.``Test Calm 2``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()
            let listener = streamSink |> calmS |> listenS out.Add
            streamSink |> sendS 2
            streamSink |> sendS 4
            streamSink |> sendS 2
            streamSink |> sendS 4
            streamSink |> sendS 4
            streamSink |> sendS 2
            streamSink |> sendS 2
            listener |> unlistenL
            do! Expect.Sequence([ 2; 4; 2; 4; 2 ], out)
        }

    [<Test>]
    member _.``Test Collect``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()

            let sumStream =
                streamSink
                |> collectS struct (100, true) (fun a struct (value, test) ->
                    let outputValue = value + if test then a * 3 else a
                    struct (outputValue, struct (outputValue, outputValue % 2 = 0)))

            let listener = sumStream |> listenS out.Add
            streamSink |> sendS 5
            streamSink |> sendS 7
            streamSink |> sendS 1
            streamSink |> sendS 2
            streamSink |> sendS 3
            listener |> unlistenL
            do! Expect.Sequence([ 115; 122; 125; 127; 130 ], out)
        }

    [<Test>]
    member _.``Test Accum``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()
            let sumCell = streamSink |> accumS 100 (+)
            let listener = sumCell |> listenC out.Add
            streamSink |> sendS 5
            streamSink |> sendS 7
            streamSink |> sendS 1
            streamSink |> sendS 2
            streamSink |> sendS 3
            listener |> unlistenL
            do! Expect.Sequence([ 100; 105; 112; 113; 115; 118 ], out)
        }

    [<Test>]
    member _.``Test Once``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()
            let listener = streamSink |> onceS |> listenS out.Add
            streamSink |> sendS 'A'
            streamSink |> sendS 'B'
            streamSink |> sendS 'C'
            listener |> unlistenL
            do! Expect.Sequence([ 'A' ], out)
        }

    [<Test>]
    member _.``Test Hold``() =
        task {
            let streamSink = sinkS ()
            let cell = streamSink |> holdS ' '
            let out = List<_>()
            let listener = cell |> listenC out.Add
            streamSink |> sendS 'C'
            streamSink |> sendS 'B'
            streamSink |> sendS 'A'
            listener |> unlistenL
            do! Expect.Sequence([ ' '; 'C'; 'B'; 'A' ], out)
        }

    [<Test>]
    member _.``Test Hold Implicit Delay``() =
        task {
            let streamSink = sinkS ()
            let cell = streamSink |> holdS ' '
            let out = List<_>()
            let listener = streamSink |> snapshotAndTakeC cell |> listenS out.Add
            streamSink |> sendS 'C'
            streamSink |> sendS 'B'
            streamSink |> sendS 'A'
            listener |> unlistenL
            do! Expect.Sequence([ ' '; 'C'; 'B' ], out)
        }

    [<Test>]
    member _.``Test Defer``() =
        task {
            let streamSink = sinkS ()
            let cell = streamSink |> holdS ' '
            let out = List<_>()

            let listener =
                streamSink |> Operational.defer |> snapshotAndTakeC cell |> listenS out.Add

            streamSink |> sendS 'C'
            streamSink |> sendS 'B'
            streamSink |> sendS 'A'
            listener |> unlistenL
            do! Expect.Sequence([ 'C'; 'B'; 'A' ], out)
        }

    [<Test>]
    member _.``Test SnapshotLatest No Implicit Delay``() =
        task {
            let streamSink = sinkS ()
            let cell = streamSink |> holdS ' '
            let out = List<_>()
            let listener = streamSink |> snapshotLatestAndTakeC cell |> listenS out.Add
            streamSink |> sendS 'C'
            streamSink |> sendS 'B'
            streamSink |> sendS 'A'
            listener |> unlistenL
            do! Expect.Sequence([ 'C'; 'B'; 'A' ], out)
        }

    [<Test>]
    member _.``Test SnapshotLatest Simultaneous Update``() =
        task {
            let firstCellSink = sinkC 1
            let secondCellSink = sinkC 10
            let snapshot = List<_>()
            let latest = List<_>()

            let firstListener =
                firstCellSink
                |> updatesC
                |> snapshotC secondCellSink (fun a b -> $"{a},{b}")
                |> listenS snapshot.Add

            let secondListener =
                firstCellSink
                |> updatesC
                |> snapshotLatestC secondCellSink (fun a b -> $"{a},{b}")
                |> listenS latest.Add

            // The cell updates after the stream fires.
            runT (fun () ->
                firstCellSink |> sendC 2
                secondCellSink |> sendC 20)

            // The cell updates before the stream fires.
            runT (fun () ->
                secondCellSink |> sendC 30
                firstCellSink |> sendC 3)

            // Only the cell updates. This gives no firing.
            secondCellSink |> sendC 40

            // Only the stream fires. This gives the current value of the cell.
            firstCellSink |> sendC 4

            firstListener |> unlistenL
            secondListener |> unlistenL
            do! Expect.Sequence([ "2,10"; "3,20"; "4,40" ], snapshot)
            do! Expect.Sequence([ "2,20"; "3,30"; "4,40" ], latest)
        }

    [<Test>]
    member _.``Test SnapshotLatest Many``() =
        task {
            let streamSink = sinkS ()
            let firstCellSink = sinkC 1
            let secondCellSink = sinkC 2
            let thirdCellSink = sinkC 3
            let fourthCellSink = sinkC 4
            let fifthCellSink = sinkC 5
            let sixthCellSink = sinkC 6
            let seventhCellSink = sinkC 7
            let eighthCellSink = sinkC 8
            let firstBehavior = firstCellSink |> asBehaviorC
            let secondBehavior = secondCellSink |> asBehaviorC
            let thirdBehavior = thirdCellSink |> asBehaviorC
            let fourthBehavior = fourthCellSink |> asBehaviorC
            let fifthBehavior = fifthCellSink |> asBehaviorC
            let sixthBehavior = sixthCellSink |> asBehaviorC
            let seventhBehavior = seventhCellSink |> asBehaviorC
            let eighthBehavior = eighthCellSink |> asBehaviorC
            let out = List<_>()

            let listeners =
                [ streamSink
                  |> snapshotLatest2C firstCellSink secondCellSink (fun a v1 v2 -> [ a; v1; v2 ])
                  streamSink
                  |> snapshotLatest2B firstBehavior secondBehavior (fun a v1 v2 -> [ a; v1; v2 ])
                  streamSink
                  |> snapshotLatest3C firstCellSink secondCellSink thirdCellSink (fun a v1 v2 v3 -> [ a; v1; v2; v3 ])
                  streamSink
                  |> snapshotLatest3B firstBehavior secondBehavior thirdBehavior (fun a v1 v2 v3 -> [ a; v1; v2; v3 ])
                  streamSink
                  |> snapshotLatest4C firstCellSink secondCellSink thirdCellSink fourthCellSink (fun a v1 v2 v3 v4 ->
                      [ a; v1; v2; v3; v4 ])
                  streamSink
                  |> snapshotLatest4B firstBehavior secondBehavior thirdBehavior fourthBehavior (fun a v1 v2 v3 v4 ->
                      [ a; v1; v2; v3; v4 ])
                  streamSink
                  |> snapshotLatest5C
                      firstCellSink
                      secondCellSink
                      thirdCellSink
                      fourthCellSink
                      fifthCellSink
                      (fun a v1 v2 v3 v4 v5 -> [ a; v1; v2; v3; v4; v5 ])
                  streamSink
                  |> snapshotLatest5B
                      firstBehavior
                      secondBehavior
                      thirdBehavior
                      fourthBehavior
                      fifthBehavior
                      (fun a v1 v2 v3 v4 v5 -> [ a; v1; v2; v3; v4; v5 ])
                  streamSink
                  |> snapshotLatest6C
                      firstCellSink
                      secondCellSink
                      thirdCellSink
                      fourthCellSink
                      fifthCellSink
                      sixthCellSink
                      (fun a v1 v2 v3 v4 v5 v6 -> [ a; v1; v2; v3; v4; v5; v6 ])
                  streamSink
                  |> snapshotLatest6B
                      firstBehavior
                      secondBehavior
                      thirdBehavior
                      fourthBehavior
                      fifthBehavior
                      sixthBehavior
                      (fun a v1 v2 v3 v4 v5 v6 -> [ a; v1; v2; v3; v4; v5; v6 ])
                  streamSink
                  |> snapshotLatest7C
                      firstCellSink
                      secondCellSink
                      thirdCellSink
                      fourthCellSink
                      fifthCellSink
                      sixthCellSink
                      seventhCellSink
                      (fun a v1 v2 v3 v4 v5 v6 v7 -> [ a; v1; v2; v3; v4; v5; v6; v7 ])
                  streamSink
                  |> snapshotLatest7B
                      firstBehavior
                      secondBehavior
                      thirdBehavior
                      fourthBehavior
                      fifthBehavior
                      sixthBehavior
                      seventhBehavior
                      (fun a v1 v2 v3 v4 v5 v6 v7 -> [ a; v1; v2; v3; v4; v5; v6; v7 ])
                  streamSink
                  |> snapshotLatest8C
                      firstCellSink
                      secondCellSink
                      thirdCellSink
                      fourthCellSink
                      fifthCellSink
                      sixthCellSink
                      seventhCellSink
                      eighthCellSink
                      (fun a v1 v2 v3 v4 v5 v6 v7 v8 -> [ a; v1; v2; v3; v4; v5; v6; v7; v8 ])
                  streamSink
                  |> snapshotLatest8B
                      firstBehavior
                      secondBehavior
                      thirdBehavior
                      fourthBehavior
                      fifthBehavior
                      sixthBehavior
                      seventhBehavior
                      eighthBehavior
                      (fun a v1 v2 v3 v4 v5 v6 v7 v8 -> [ a; v1; v2; v3; v4; v5; v6; v7; v8 ]) ]
                |> List.map (listenS out.Add)

            // The stream fires between the updates of the cells. Each result must see the new value of
            // each cell that this transaction updates, and the current value of the others.
            runT (fun () ->
                firstCellSink |> sendC 10
                thirdCellSink |> sendC 30
                streamSink |> sendS 0
                fifthCellSink |> sendC 50
                seventhCellSink |> sendC 70)

            listeners |> List.iter unlistenL

            // The results fire in the sequence of their ranks, which is not part of the contract.
            do!
                Expect.SameItems(
                    [ [ 0; 10; 2 ]
                      [ 0; 10; 2 ]
                      [ 0; 10; 2; 30 ]
                      [ 0; 10; 2; 30 ]
                      [ 0; 10; 2; 30; 4 ]
                      [ 0; 10; 2; 30; 4 ]
                      [ 0; 10; 2; 30; 4; 50 ]
                      [ 0; 10; 2; 30; 4; 50 ]
                      [ 0; 10; 2; 30; 4; 50; 6 ]
                      [ 0; 10; 2; 30; 4; 50; 6 ]
                      [ 0; 10; 2; 30; 4; 50; 6; 70 ]
                      [ 0; 10; 2; 30; 4; 50; 6; 70 ]
                      [ 0; 10; 2; 30; 4; 50; 6; 70; 8 ]
                      [ 0; 10; 2; 30; 4; 50; 6; 70; 8 ] ],
                    out
                )
        }

    [<Test>]
    member _.``Test Wide Forms Match A Lift Of A List``() =
        task {
            let streamSink = sinkS ()
            let firstCellSink = sinkC 1
            let secondCellSink = sinkC 2
            let thirdCellSink = sinkC 3
            let fourthCellSink = sinkC 4
            let fifthCellSink = sinkC 5
            let sixthCellSink = sinkC 6
            let seventhCellSink = sinkC 7
            let eighthCellSink = sinkC 8

            let cells =
                [ firstCellSink
                  secondCellSink
                  thirdCellSink
                  fourthCellSink
                  fifthCellSink
                  sixthCellSink
                  seventhCellSink
                  eighthCellSink ]

            let firstBehavior = firstCellSink |> asBehaviorC
            let secondBehavior = secondCellSink |> asBehaviorC
            let thirdBehavior = thirdCellSink |> asBehaviorC
            let fourthBehavior = fourthCellSink |> asBehaviorC
            let fifthBehavior = fifthCellSink |> asBehaviorC
            let sixthBehavior = sixthCellSink |> asBehaviorC
            let seventhBehavior = seventhCellSink |> asBehaviorC
            let eighthBehavior = eighthCellSink |> asBehaviorC

            let behaviors =
                [ firstBehavior
                  secondBehavior
                  thirdBehavior
                  fourthBehavior
                  fifthBehavior
                  sixthBehavior
                  seventhBehavior
                  eighthBehavior ]

            let join (values: seq<int>) = String.Join(",", values)

            let liftCells count =
                cells |> List.take count |> liftAllC (fun values -> join values)

            let liftBehaviors count =
                behaviors |> List.take count |> liftAllB (fun values -> join values)

            let listeners = List<_>()
            let checks = List<_>()

            let listenTo stream =
                let out = List<string>()
                listeners.Add(stream |> listenS out.Add)
                out

            let check name actualStream expectedStream =
                checks.Add((name, listenTo actualStream, listenTo expectedStream))

            // Each reference is the lift of a list of the first cells or behaviors. That lift has one
            // form for each count, thus the references do not use the functions that this test
            // examines. Snapshot on s reads the initial value of a lifted cell until an input updates,
            // and each input starts with a different value.
            let lift7Cell =
                (firstCellSink,
                 secondCellSink,
                 thirdCellSink,
                 fourthCellSink,
                 fifthCellSink,
                 sixthCellSink,
                 seventhCellSink)
                |> lift7C (fun v1 v2 v3 v4 v5 v6 v7 -> join [ v1; v2; v3; v4; v5; v6; v7 ])

            let lift8Cell =
                (firstCellSink,
                 secondCellSink,
                 thirdCellSink,
                 fourthCellSink,
                 fifthCellSink,
                 sixthCellSink,
                 seventhCellSink,
                 eighthCellSink)
                |> lift8C (fun v1 v2 v3 v4 v5 v6 v7 v8 -> join [ v1; v2; v3; v4; v5; v6; v7; v8 ])

            check "updates of lift7C" (lift7Cell |> updatesC) (liftCells 7 |> updatesC)

            check
                "snapshot of lift7C"
                (streamSink |> snapshotAndTakeC lift7Cell)
                (streamSink |> snapshotAndTakeC (liftCells 7))

            check "updates of lift8C" (lift8Cell |> updatesC) (liftCells 8 |> updatesC)

            check
                "snapshot of lift8C"
                (streamSink |> snapshotAndTakeC lift8Cell)
                (streamSink |> snapshotAndTakeC (liftCells 8))

            check
                "lift7B"
                (streamSink
                 |> snapshotLatestAndTakeB (
                     (firstBehavior,
                      secondBehavior,
                      thirdBehavior,
                      fourthBehavior,
                      fifthBehavior,
                      sixthBehavior,
                      seventhBehavior)
                     |> lift7B (fun v1 v2 v3 v4 v5 v6 v7 -> join [ v1; v2; v3; v4; v5; v6; v7 ])
                 ))
                (streamSink |> snapshotLatestAndTakeB (liftBehaviors 7))

            check
                "lift8B"
                (streamSink
                 |> snapshotLatestAndTakeB (
                     (firstBehavior,
                      secondBehavior,
                      thirdBehavior,
                      fourthBehavior,
                      fifthBehavior,
                      sixthBehavior,
                      seventhBehavior,
                      eighthBehavior)
                     |> lift8B (fun v1 v2 v3 v4 v5 v6 v7 v8 -> join [ v1; v2; v3; v4; v5; v6; v7; v8 ])
                 ))
                (streamSink |> snapshotLatestAndTakeB (liftBehaviors 8))

            let expectedSnapshot count =
                streamSink |> snapshotC (liftCells count) (fun a v -> $"{a}:{v}")

            check
                "snapshot5C"
                (streamSink
                 |> snapshot5C
                     firstCellSink
                     secondCellSink
                     thirdCellSink
                     fourthCellSink
                     fifthCellSink
                     (fun a v1 v2 v3 v4 v5 -> $"{a}:{join [ v1; v2; v3; v4; v5 ]}"))
                (expectedSnapshot 5)

            check
                "snapshot5B"
                (streamSink
                 |> snapshot5B
                     firstBehavior
                     secondBehavior
                     thirdBehavior
                     fourthBehavior
                     fifthBehavior
                     (fun a v1 v2 v3 v4 v5 -> $"{a}:{join [ v1; v2; v3; v4; v5 ]}"))
                (expectedSnapshot 5)

            check
                "snapshot6C"
                (streamSink
                 |> snapshot6C
                     firstCellSink
                     secondCellSink
                     thirdCellSink
                     fourthCellSink
                     fifthCellSink
                     sixthCellSink
                     (fun a v1 v2 v3 v4 v5 v6 -> $"{a}:{join [ v1; v2; v3; v4; v5; v6 ]}"))
                (expectedSnapshot 6)

            check
                "snapshot6B"
                (streamSink
                 |> snapshot6B
                     firstBehavior
                     secondBehavior
                     thirdBehavior
                     fourthBehavior
                     fifthBehavior
                     sixthBehavior
                     (fun a v1 v2 v3 v4 v5 v6 -> $"{a}:{join [ v1; v2; v3; v4; v5; v6 ]}"))
                (expectedSnapshot 6)

            check
                "snapshot7C"
                (streamSink
                 |> snapshot7C
                     firstCellSink
                     secondCellSink
                     thirdCellSink
                     fourthCellSink
                     fifthCellSink
                     sixthCellSink
                     seventhCellSink
                     (fun a v1 v2 v3 v4 v5 v6 v7 -> $"{a}:{join [ v1; v2; v3; v4; v5; v6; v7 ]}"))
                (expectedSnapshot 7)

            check
                "snapshot7B"
                (streamSink
                 |> snapshot7B
                     firstBehavior
                     secondBehavior
                     thirdBehavior
                     fourthBehavior
                     fifthBehavior
                     sixthBehavior
                     seventhBehavior
                     (fun a v1 v2 v3 v4 v5 v6 v7 -> $"{a}:{join [ v1; v2; v3; v4; v5; v6; v7 ]}"))
                (expectedSnapshot 7)

            check
                "snapshot8C"
                (streamSink
                 |> snapshot8C
                     firstCellSink
                     secondCellSink
                     thirdCellSink
                     fourthCellSink
                     fifthCellSink
                     sixthCellSink
                     seventhCellSink
                     eighthCellSink
                     (fun a v1 v2 v3 v4 v5 v6 v7 v8 -> $"{a}:{join [ v1; v2; v3; v4; v5; v6; v7; v8 ]}"))
                (expectedSnapshot 8)

            check
                "snapshot8B"
                (streamSink
                 |> snapshot8B
                     firstBehavior
                     secondBehavior
                     thirdBehavior
                     fourthBehavior
                     fifthBehavior
                     sixthBehavior
                     seventhBehavior
                     eighthBehavior
                     (fun a v1 v2 v3 v4 v5 v6 v7 v8 -> $"{a}:{join [ v1; v2; v3; v4; v5; v6; v7; v8 ]}"))
                (expectedSnapshot 8)

            let sends: (int -> unit) list =
                (fun v -> streamSink |> sendS v)
                :: [ for cellSink in cells -> fun v -> cellSink |> sendC v ]

            let random = Random(8765)

            for i in 1..500 do
                // Each input gets a value in this transaction if random.Next(2) gives 0, in a random
                // sequence. Each value is different. Thus, a value in an incorrect position gives a
                // different string.
                let order = [ 0 .. sends.Length - 1 ] |> List.sortBy (fun _ -> random.Next())
                let send = order |> List.map (fun _ -> random.Next(2) = 0)

                runT (fun () ->
                    List.zip order send
                    |> List.iter (fun (k, go) ->
                        if go then
                            sends[k](i * 10 + k)))

            listeners |> Seq.iter unlistenL

            for name, actual, expected in checks do
                do! Expect.True(expected.Count > 0, name)
                do! Expect.Sequence(expected, actual, name)
        }

    [<Test>]
    member _.``Test MergeOptions``() =
        task {
            let firstStreamSink = sinkS ()
            let secondStreamSink = sinkS ()
            let thirdStreamSink = sinkS ()
            let fourthStreamSink = sinkS ()
            let fifthStreamSink = sinkS ()
            let sixthStreamSink = sinkS ()
            let seventhStreamSink = sinkS ()
            let eighthStreamSink = sinkS ()
            let out2 = List<_>()
            let out3 = List<_>()
            let out4 = List<_>()
            let out5 = List<_>()
            let out6 = List<_>()
            let out7 = List<_>()
            let out8 = List<_>()

            let listeners =
                [ (firstStreamSink, secondStreamSink) |> mergeOptions2S |> listenS out2.Add
                  (firstStreamSink, secondStreamSink, thirdStreamSink)
                  |> mergeOptions3S
                  |> listenS out3.Add
                  (firstStreamSink, secondStreamSink, thirdStreamSink, fourthStreamSink)
                  |> mergeOptions4S
                  |> listenS out4.Add
                  (firstStreamSink, secondStreamSink, thirdStreamSink, fourthStreamSink, fifthStreamSink)
                  |> mergeOptions5S
                  |> listenS out5.Add
                  (firstStreamSink,
                   secondStreamSink,
                   thirdStreamSink,
                   fourthStreamSink,
                   fifthStreamSink,
                   sixthStreamSink)
                  |> mergeOptions6S
                  |> listenS out6.Add
                  (firstStreamSink,
                   secondStreamSink,
                   thirdStreamSink,
                   fourthStreamSink,
                   fifthStreamSink,
                   sixthStreamSink,
                   seventhStreamSink)
                  |> mergeOptions7S
                  |> listenS out7.Add
                  (firstStreamSink,
                   secondStreamSink,
                   thirdStreamSink,
                   fourthStreamSink,
                   fifthStreamSink,
                   sixthStreamSink,
                   seventhStreamSink,
                   eighthStreamSink)
                  |> mergeOptions8S
                  |> listenS out8.Add ]

            firstStreamSink |> sendS 1
            thirdStreamSink |> sendS 'c'
            fifthStreamSink |> sendS true

            runT (fun () ->
                fourthStreamSink |> sendS 4L
                eighthStreamSink |> sendS 8u
                secondStreamSink |> sendS "b"
                sixthStreamSink |> sendS 6s
                firstStreamSink |> sendS 2)

            seventhStreamSink |> sendS 7uy

            // A transaction in which no input fires gives no firing.
            runT ignore

            listeners |> List.iter unlistenL

            do! Expect.Sequence([ struct (Some 1, None); struct (Some 2, Some "b") ], out2)

            do!
                Expect.Sequence(
                    [ struct (Some 1, None, None)
                      struct (None, None, Some 'c')
                      struct (Some 2, Some "b", None) ],
                    out3
                )

            do!
                Expect.Sequence(
                    [ struct (Some 1, None, None, None)
                      struct (None, None, Some 'c', None)
                      struct (Some 2, Some "b", None, Some 4L) ],
                    out4
                )

            do!
                Expect.Sequence(
                    [ struct (Some 1, None, None, None, None)
                      struct (None, None, Some 'c', None, None)
                      struct (None, None, None, None, Some true)
                      struct (Some 2, Some "b", None, Some 4L, None) ],
                    out5
                )

            do!
                Expect.Sequence(
                    [ struct (Some 1, None, None, None, None, None)
                      struct (None, None, Some 'c', None, None, None)
                      struct (None, None, None, None, Some true, None)
                      struct (Some 2, Some "b", None, Some 4L, None, Some 6s) ],
                    out6
                )

            do!
                Expect.Sequence(
                    [ struct (Some 1, None, None, None, None, None, None)
                      struct (None, None, Some 'c', None, None, None, None)
                      struct (None, None, None, None, Some true, None, None)
                      struct (Some 2, Some "b", None, Some 4L, None, Some 6s, None)
                      struct (None, None, None, None, None, None, Some 7uy) ],
                    out7
                )

            do!
                Expect.Sequence(
                    [ struct (Some 1, None, None, None, None, None, None, None)
                      struct (None, None, Some 'c', None, None, None, None, None)
                      struct (None, None, None, None, Some true, None, None, None)
                      struct (Some 2, Some "b", None, Some 4L, None, Some 6s, None, Some 8u)
                      struct (None, None, None, None, None, None, Some 7uy, None) ],
                    out8
                )
        }

    [<Test>]
    member _.``Test SnapshotLatest Behavior``() =
        task {
            let streamSink = sinkS ()
            let behaviorSink = sinkB 0
            let out = List<_>()
            let listener = streamSink |> snapshotLatestB behaviorSink (+) |> listenS out.Add

            runT (fun () ->
                streamSink |> sendS 1
                behaviorSink |> sendB 100)

            streamSink |> sendS 2
            listener |> unlistenL
            do! Expect.Sequence([ 101; 102 ], out)
        }

    [<Test>]
    member _.``Test Listen``() =
        task {
            let out = listenAndDrop ()
            do! Expect.Equal(2, out.Count)
        }

    [<Test>]
    member _.``Test Listen With Map``() =
        task {
            let out = listenAndDropWithMap ()
            do! Expect.Equal(5, out.Count)
        }

    [<Test>]
    member _.``Test Unlisten``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()

            let a () =
                let listener = streamSink |> listenS out.Add
                streamSink |> sendS 1
                listener |> unlistenL
                streamSink |> sendS 2

            a ()
            streamSink |> sendS 3
            streamSink |> sendS 4
            do! Expect.Equal(1, out.Count)
        }

    [<Test>]
    member _.``Test Unlisten Weak``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()

            let a () =
                let listener = streamSink |> listenS out.Add
                streamSink |> sendS 1
                listener |> unlistenL
                streamSink |> sendS 2

            a ()
            streamSink |> sendS 3
            streamSink |> sendS 4
            do! Expect.Equal(1, out.Count)
        }

    [<Test>]
    member _.``Test Multiple Unlisten``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()

            let a () =
                let listener = streamSink |> listenS out.Add
                streamSink |> sendS 1
                listener |> unlistenL
                listener |> unlistenL
                streamSink |> sendS 2
                listener |> unlistenL

            a ()
            streamSink |> sendS 3
            streamSink |> sendS 4
            do! Expect.Equal(1, out.Count)
        }

    [<Test>]
    member _.``Test Multiple Unlisten Weak``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()

            let a () =
                let listener = streamSink |> listenS out.Add
                streamSink |> sendS 1
                listener |> unlistenL
                listener |> unlistenL
                streamSink |> sendS 2
                listener |> unlistenL

            a ()
            streamSink |> sendS 3
            streamSink |> sendS 4
            do! Expect.Equal(1, out.Count)
        }

    // The listener from append stops the two listeners that it puts together.
    [<Test>]
    member _.``Test Listener Append Stops The Two Listeners``() =
        task {
            let streamSink = sinkS ()
            let firstOut = List<_>()
            let secondOut = List<_>()
            let firstListener = streamSink |> listenS firstOut.Add
            let secondListener = streamSink |> listenS secondOut.Add
            let appendedListener = Listener.append firstListener secondListener
            streamSink |> sendS 1
            appendedListener |> unlistenL
            streamSink |> sendS 2
            do! Expect.Sequence([ 1 ], firstOut)
            do! Expect.Sequence([ 1 ], secondOut)
        }

    [<Test>]
    member _.``Test ListenOnce``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()
            let listener = streamSink |> listenOnceS out.Add
            streamSink |> sendS 'A'
            streamSink |> sendS 'B'
            streamSink |> sendS 'C'
            listener |> unlistenL
            do! Expect.Sequence([ 'A' ], out)
        }

    [<Test>]
    member _.``Test ListenOnce Unlisten Before The First Firing``() =
        task {
            let streamSink = sinkS ()
            let out = List<_>()
            let listener = streamSink |> listenOnceS out.Add
            listener |> unlistenL
            streamSink |> sendS 'A'
            do! Expect.Sequence([], out)
        }

    [<Test>]
    member _.``Test ListenOnceAsync``() =
        task {
            let streamSink = sinkS ()
            let r' = streamSink |> listenOnceAsyncS

            Thread(fun () ->
                streamSink |> sendS 'A'
                streamSink |> sendS 'B'
                streamSink |> sendS 'C')
                .Start()

            let! r = r'
            do! Expect.Equal('A', r)
        }

    [<Test>]
    member _.``Test ListenOnceAsync Same Thread``() =
        task {
            let streamSink = sinkS ()
            let r' = streamSink |> listenOnceAsyncS
            streamSink |> sendS 'A'
            streamSink |> sendS 'B'
            streamSink |> sendS 'C'
            let! r = r'
            do! Expect.Equal('A', r)
        }

    /// The async gives the value of the stream, thus only a transaction that committed can give
    /// that value. A second listener throws after the listener of the async ran, and the
    /// transaction fails. The async must raise the exception of that transaction. The two maps put
    /// the listener that throws after the listener of the async.
    [<Test>]
    member _.``listenOnceAsync raises the exception of a transaction that fails after its listener ran``() =
        task {
            let streamSink = sinkS<int>()
            let fromListener = InvalidOperationException "The test fails this transaction."
            let t = Async.StartImmediateAsTask(streamSink |> listenOnceAsyncS)

            use _thrower =
                streamSink |> mapS id |> mapS id |> listenS (fun (_: int) -> raise fromListener)

            do! Expect.Throws<InvalidOperationException>(fun () -> streamSink |> sendS 1)

            // The delay stops the wait where the task does not end, thus the test fails and does
            // not hang.
            let! _ = Task.WhenAny [| t :> Task; Task.Delay 5000 |]
            do! Expect.Equal(TaskStatus.Faulted, t.Status)
            do! Expect.Same(fromListener, t.Exception.InnerException)
        }

    /// The stream fired, and an operator below it threw before the listener of the async ran. The
    /// value is not from a transaction that committed, thus the async raises that exception.
    [<Test>]
    member _.``listenOnceAsync raises the exception of a transaction that fails after the stream fired``() =
        task {
            let streamSink = sinkS<int>()
            let fromOperator = InvalidOperationException "An operator throws."
            let t = Async.StartImmediateAsTask(streamSink |> listenOnceAsyncS)

            use _other =
                streamSink
                |> mapS (fun (_: int) -> raise fromOperator)
                |> listenS (fun (_: int) -> ())

            do! Expect.Throws<InvalidOperationException>(fun () -> streamSink |> sendS 1)

            let! _ = Task.WhenAny [| t :> Task; Task.Delay 5000 |]
            do! Expect.Equal(TaskStatus.Faulted, t.Status)
            do! Expect.Same(fromOperator, t.Exception.InnerException)
        }

    /// An async that never runs does not observe the exception that its listener gets. The check
    /// for an unobserved task exception after each test fails this test if the task keeps that
    /// fault unobserved.
    [<Test>]
    member _.``listenOnceAsync that never runs leaves no unobserved exception after a transaction that fails``() =
        task {
            let streamSink = sinkS<int>()

            use _thrower =
                streamSink
                |> mapS id
                |> listenS (fun (_: int) -> raise (InvalidOperationException "The listener throws."))

            do! Expect.True(failATransactionForAnAsyncThatNeverRuns streamSink None)
        }

    /// The same, with the async started with a canceled token. The async does not run. The
    /// listener stays on the stream while code holds the async.
    [<Test>]
    member _.``listenOnceAsync started with a canceled token leaves no unobserved exception after a transaction that fails``
        ()
        =
        task {
            let streamSink = sinkS<int>()
            use cts = new CancellationTokenSource()
            cts.Cancel()

            use _thrower =
                streamSink
                |> mapS id
                |> listenS (fun (_: int) -> raise (InvalidOperationException "The listener throws."))

            do! Expect.True(failATransactionForAnAsyncThatNeverRuns streamSink (Some cts.Token))
        }

    /// A transaction that fails before the stream fires gives the stream no firing. The body of a
    /// transaction comes before each firing. Thus, the async waits, and the next firing gives its
    /// value.
    [<Test>]
    member _.``listenOnceAsync waits for the next firing after a transaction whose body throws``() =
        task {
            let streamSink = sinkS<int>()
            let t = Async.StartImmediateAsTask(streamSink |> listenOnceAsyncS)

            do!
                Expect.Throws<InvalidOperationException>(fun () ->
                    runT (fun () ->
                        streamSink |> sendS 1
                        raise (InvalidOperationException "The body of the transaction throws.")))

            do! Expect.False(t.IsCompleted)

            streamSink |> sendS 2
            let! r = t
            do! Expect.Equal(2, r)
        }

    [<Test>]
    member _.``Test ListenOnceAsync Cancelled Before The First Firing``() =
        task {
            let streamSink = sinkS ()
            use cts = new CancellationTokenSource()

            // The async runs on this thread until it waits, thus it registers for the cancellation
            // before Cancel.
            let t = Async.StartImmediateAsTask(streamSink |> listenOnceAsyncS, cts.Token)
            cts.Cancel()
            streamSink |> sendS 'A'
            let! _ = Task.WhenAny [| t :> Task |]
            do! Expect.Equal(TaskStatus.Canceled, t.Status)
        }

    [<Test>]
    member _.``Test ListenOnceAsync Started With A Canceled Token Leaves No Listener``() =
        task {
            let streamSink = sinkS ()
            let count = ref 0
            use cts = new CancellationTokenSource()
            cts.Cancel()

            let t =
                listenOnceAsyncOnACountedMap streamSink count (fun mappedStream ->
                    Async.StartImmediateAsTask(mappedStream |> listenOnceAsyncS, cts.Token))

            collect ()
            streamSink |> sendS 1
            do! Expect.Equal(TaskStatus.Canceled, t.Status)
            do! Expect.Equal(0, count.Value)
        }

    [<Test>]
    member _.``Test ListenOnceAsync In An Async Canceled Before It Runs Leaves No Listener``() =
        task {
            let streamSink = sinkS ()
            let count = ref 0
            use cts = new CancellationTokenSource()

            // The call attaches the listener. The let! then sees the cancellation and does not
            // run the async that the call gave.
            let t =
                listenOnceAsyncOnACountedMap streamSink count (fun mappedStream ->
                    Async.StartImmediateAsTask(
                        async {
                            cts.Cancel()
                            let! x = mappedStream |> listenOnceAsyncS
                            return x
                        },
                        cts.Token
                    ))

            collect ()
            streamSink |> sendS 1
            do! Expect.Equal(TaskStatus.Canceled, t.Status)
            do! Expect.Equal(0, count.Value)
        }

    [<Test>]
    member _.``Test ListenOnceAsync That Waits Is Not Collected``() =
        task {
            let streamSink = sinkS ()
            let count = ref 0

            // A token that a caller can cancel holds the listener through its registration. No
            // caller can cancel this token, thus only the root that the async makes holds the listener.
            let t =
                listenOnceAsyncOnACountedMap streamSink count (fun mappedStream ->
                    Async.StartImmediateAsTask(mappedStream |> listenOnceAsyncS, CancellationToken.None))

            collect ()
            streamSink |> sendS 5
            let! _ = Task.WhenAny [| t :> Task; Task.Delay(TimeSpan.FromSeconds 10.0) |]
            do! Expect.Equal(TaskStatus.RanToCompletion, t.Status)
            do! Expect.Equal(5, t.Result)
            do! Expect.Equal(1, count.Value)
        }

    // The listener sends each decrement on a different thread. The test waits for each send before
    // the next step, thus the counter goes up and down in a known sequence, with no delay.
    [<Test>]
    member _.``Test Listen Async``() =
        task {
            let cellSink = sinkC 1
            let firstCell = cellSink |> mapC ((+) 1)
            let secondCell = cellSink |> mapC ((*) 2)
            let results = List<_>()
            let decrements = List<Task>()

            let struct (calledCell, listener) =
                loopC (fun calledLoop ->
                    let resultCell = (firstCell, secondCell) |> lift2C (+)
                    let incrementStream = resultCell |> valuesC |> mapToS ()
                    let decrementStreamSink = sinkS ()

                    let calledCell =
                        (incrementStream |> mapToS 1, decrementStreamSink |> mapToS -1)
                        |> mergeS (+)
                        |> snapshotC calledLoop (+)
                        |> holdS 0

                    let listener =
                        resultCell
                        |> listenC (fun v ->
                            results.Add v
                            decrements.Add(async { decrementStreamSink |> sendS () } |> Async.StartAsVoidTask))

                    struct (calledCell, listener))

            do! Task.WhenAll decrements

            let calledResults = List<_>()
            let secondListener = calledCell |> listenC calledResults.Add
            cellSink |> sendC 2
            do! Task.WhenAll decrements
            cellSink |> sendC 3
            do! Task.WhenAll decrements
            secondListener |> unlistenL
            listener |> unlistenL
            do! Expect.Sequence([ 4; 7; 10 ], results)
            do! Expect.Sequence([ 0; 1; 0; 1; 0 ], calledResults)
        }

    [<Test>]
    member _.``Test Stream Loop``() =
        task {
            let streamSink = sinkS ()

            let stream =
                loopWithNoCapturesS (fun sl ->
                    let cell = sl |> mapS ((+) 2) |> holdS 0
                    streamSink |> snapshotC cell (+))

            let out = List<_>()
            let listener = stream |> listenS out.Add
            streamSink |> sendS 3
            streamSink |> sendS 4
            streamSink |> sendS 7
            streamSink |> sendS 8
            listener |> unlistenL
            do! Expect.Sequence([ 3; 9; 18; 28 ], out)
        }

    [<Test>]
    member _.``Test Stream Loop Defer``() =
        task {
            let streamSink = sinkS ()

            let stream =
                loopWithNoCapturesS (fun streamLoop ->
                    (streamSink, streamLoop)
                    |> orElseS
                    |> filterS (flip (<) 5)
                    |> mapS ((+) 1)
                    |> Operational.defer)

            let out = List<_>()
            let listener = stream |> listenS out.Add
            streamSink |> sendS 2
            listener |> unlistenL
            do! Expect.Sequence([ 3; 4; 5 ], out)
        }

    // A stream that fires queues one firing for each of its listeners. The listener on the map is
    // a rank above the listener on the sink. Thus, its firing waits in the queue when the first
    // listener stops it. A stopped listener gets nothing.
    [<Test>]
    member _.``a listener that an earlier listener stops gets nothing``() =
        task {
            let streamSink = sinkS ()
            let calls = List<string>()
            let mutable late = None

            let earlyListener =
                streamSink
                |> listenS (fun v ->
                    calls.Add(sprintf "early%d" v)

                    match late with
                    | Some listener ->
                        listener |> unlistenL
                        late <- None
                    | None -> ())

            late <- Some(streamSink |> mapS ((*) 10) |> listenS (fun v -> calls.Add(sprintf "late%d" v)))

            streamSink |> sendS 1
            streamSink |> sendS 2
            earlyListener |> unlistenL

            do! Expect.Sequence([ "early1"; "early2" ], calls)
        }

    // A list with a null element throws ArgumentException at the call. The exception names the
    // argument and the index of the null. On 6.0.0, a list whose only element was null gave null.
    [<Test>]
    member _.``mergeAll and orElseAll of a list with a null throw at the call``() =
        task {
            let stream = neverS<int>()
            let withNullAt1: Stream<int>[] = [| stream; null |]
            let onlyNull: Stream<int>[] = [| null |]

            let thrownBy (call: unit -> Stream<int>) =
                try
                    call () |> ignore
                    null
                with :? ArgumentException as e ->
                    e

            for streams, index in [ withNullAt1, 1; onlyNull, 0 ] do
                let calls =
                    [ (fun () -> streams |> mergeAllS (+)); (fun () -> streams |> orElseAllS) ]

                for call in calls do
                    do! Expect.Throws<ArgumentException>(fun () -> call () |> ignore)

                    let e = thrownBy call
                    do! Expect.Equal("streams", e.ParamName)
                    do! Expect.True(e.Message.Contains $"index {index} ")
        }
