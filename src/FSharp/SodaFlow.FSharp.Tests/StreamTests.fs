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
let private listenAndSend (s: StreamSink<int>) (out: List<int>) (values: int list) =
    let listener = s |> listenS out.Add
    values |> List.iter (fun v -> s |> sendS v)
    // Only this function holds the listener, and it must hold it until the sends are done.
    GC.KeepAlive listener

[<MethodImpl(MethodImplOptions.NoInlining)>]
let private listenAndSendMapped (s: StreamSink<int>) (s2: Stream<int>) (out: List<int>) (values: int list) =
    let listener = s2 |> listenS out.Add
    values |> List.iter (fun v -> s |> sendS v)
    // Only this function holds the listener, and it must hold it until the sends are done.
    GC.KeepAlive listener

[<MethodImpl(MethodImplOptions.NoInlining)>]
let private listenAndDrop () =
    let s = sinkS ()
    let out = List<_>()

    listenAndSend s out [ 1; 2 ]

    collect ()
    s |> sendS 3
    s |> sendS 4
    out

[<MethodImpl(MethodImplOptions.NoInlining)>]
let private listenAndDropInner (s: StreamSink<int>) (out: List<int>) =
    let s2 = s |> mapS ((+) 1)

    listenAndSend s out [ 1; 2 ]

    collect ()

    listenAndSendMapped s s2 out [ 3; 4; 5 ]

[<MethodImpl(MethodImplOptions.NoInlining)>]
let private listenAndDropWithMap () =
    let s = sinkS ()
    let out = List<_>()

    listenAndDropInner s out

    collect ()
    s |> sendS 6
    s |> sendS 7
    out

#if NET
// The bytes that one send allocates, after the first sends make the spare queues of the
// transaction and compile the code. The reference assemblies of net472 do not have the read of
// the bytes that a thread allocated.
let private bytesForEachSend (build: Stream<'TIn> -> Stream<'TOut>) (value: 'TIn) =
    let sends = 1000
    let s = sinkS ()
    let l = build s |> listenS ignore

    for _ in 1..sends do
        s |> sendS value

    let before = GC.GetAllocatedBytesForCurrentThread()

    for _ in 1..sends do
        s |> sendS value

    let bytes = GC.GetAllocatedBytesForCurrentThread() - before
    l |> unlistenL
    bytes / int64 sends
#endif

// The map counts each value that gets to it. A listener that stays on the sink keeps the map alive,
// thus a send after a collection shows that listener as a count.
[<MethodImpl(MethodImplOptions.NoInlining)>]
let private listenOnceAsyncOnACountedMap (s: StreamSink<int>) (count: int ref) (start: Stream<int> -> Task<int>) =
    let mapped =
        s
        |> mapS (fun x ->
            count.Value <- count.Value + 1
            x)

    start mapped

// The async that this makes never runs. The send fails the transaction after the stream fired. The
// async is out of scope when this returns, thus a GC can finalize its task. The check of each test
// for an unobserved task exception then finds a fault that no code observed.
[<MethodImpl(MethodImplOptions.NoInlining)>]
let private failATransactionForAnAsyncThatNeverRuns (s: StreamSink<int>) (token: CancellationToken option) =
    let never = s |> listenOnceAsyncS

    match token with
    | Some canceled ->
        let t = Async.StartAsTask(never, cancellationToken = canceled)
        (t :> IAsyncResult).AsyncWaitHandle.WaitOne() |> ignore
    | None -> ()

    let failed =
        try
            s |> sendS 1
            false
        with :? InvalidOperationException ->
            true

    GC.KeepAlive never
    failed

type ``Stream Tests``() =

    [<Test>]
    member _.``Test Stream Send``() =
        task {
            let s = sinkS ()
            let out = List<_>()
            let l = s |> listenS out.Add
            s |> sendS 5
            l |> unlistenL
            do! Expect.Sequence([ 5 ], out)
            s |> sendS 6
            do! Expect.Sequence([ 5 ], out)
        }

    [<Test>]
    member _.``Test Stream Send In Callback Throws Exception``() =
        task {
            let s = sinkS ()
            let s2 = sinkS ()

            let actual =
                (use _let = s |> listenS (s2 |> flip sendS)

                 try
                     s |> sendS 5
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
            let s = sinkS ()
            let s2 = sinkS ()

            let actual =
                (use _let = s |> mapS (s2 |> flip sendS) |> listenS id

                 try
                     s |> sendS 5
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
            let c = constantC 5
            let s2 = sinkS ()

            let actual =
                (try
                    use _let = c |> mapC (s2 |> flip sendS) |> listenC id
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
            let c = constantC 5
            let c2 = constantC 7
            let s2 = sinkS ()

            let actual =
                (try
                    use _let = (c, c2) |> lift2C (fun _ _ -> s2 |> sendS 5) |> listenC id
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
            let c = constantC 5
            let s2 = sinkS ()
            let c2 = constantC (fun _ -> s2 |> sendS 5)

            let actual =
                (try
                    use _let = c |> applyC c2 |> listenC id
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
            let s = sinkS ()
            let m = s |> mapS ((+) 2 >> string)
            let out = List<_>()
            let l = m |> listenS out.Add
            s |> sendS 5
            s |> sendS 3
            l |> unlistenL
            do! Expect.Sequence([ "7"; "5" ], out)
        }

    [<Test>]
    member _.``Test OrElse Non-Simultaneous``() =
        task {
            let s1 = sinkS ()
            let s2 = sinkS ()
            let out = List<_>()
            let l = (s1, s2) |> orElseS |> listenS out.Add
            s1 |> sendS 7
            s1 |> sendS 9
            s1 |> sendS 8
            l |> unlistenL
            do! Expect.Sequence([ 7; 9; 8 ], out)
        }

    [<Test>]
    member _.``Test OrElse Simultaneous 1``() =
        task {
            let s1 = sinkWithCoalesceS (fun _ r -> r)
            let s2 = sinkWithCoalesceS (fun _ r -> r)
            let out = List<_>()
            let l = (s2, s1) |> orElseS |> listenS out.Add

            runT (fun () ->
                s1 |> sendS 7
                s2 |> sendS 60)

            runT (fun () -> s1 |> sendS 9)

            runT (fun () ->
                s1 |> sendS 7
                s1 |> sendS 60
                s2 |> sendS 8
                s2 |> sendS 90)

            runT (fun () ->
                s2 |> sendS 8
                s2 |> sendS 90
                s1 |> sendS 7
                s1 |> sendS 60)

            runT (fun () ->
                s2 |> sendS 8
                s1 |> sendS 7
                s2 |> sendS 90
                s1 |> sendS 60)

            l |> unlistenL
            do! Expect.Sequence([ 60; 9; 90; 90; 90 ], out)
        }

    [<Test>]
    member _.``Test OrElse Simultaneous 2``() =
        task {
            let s = sinkS ()
            let s2 = s |> mapS ((*) 2)
            let out = List<_>()
            let l = (s, s2) |> orElseS |> listenS out.Add
            s |> sendS 7
            s |> sendS 9
            l |> unlistenL
            do! Expect.Sequence([ 7; 9 ], out)
        }

    [<Test>]
    member _.``Test OrElse Left Bias``() =
        task {
            let s = sinkS ()
            let s2 = s |> mapS ((*) 2)
            let out = List<_>()
            let l = (s2, s) |> orElseS |> listenS out.Add
            s |> sendS 7
            s |> sendS 9
            l |> unlistenL
            do! Expect.Sequence([ 14; 18 ], out)
        }

    [<Test>]
    member _.``Test Merge Non-Simultaneous``() =
        task {
            let s1 = sinkS ()
            let s2 = sinkS ()
            let out = List<_>()
            let l = (s1, s2) |> mergeS (+) |> listenS out.Add
            s1 |> sendS 7
            s1 |> sendS 9
            s1 |> sendS 8
            l |> unlistenL
            do! Expect.Sequence([ 7; 9; 8 ], out)
        }

    [<Test>]
    member _.``Test Merge Simultaneous``() =
        task {
            let s = sinkS ()
            let s2 = s |> mapS ((*) 2)
            let out = List<_>()
            let l = (s, s2) |> mergeS (+) |> listenS out.Add
            s |> sendS 7
            s |> sendS 9
            l |> unlistenL
            do! Expect.Sequence([ 21; 27 ], out)
        }

    // A merge of a list folds the simultaneous values from the first stream in the list, whatever
    // the sequence of the sends. A function that is not associative shows the sequence.
    [<Test>]
    member _.``Test Merge All Folds In List Order``() =
        task {
            let a = sinkS ()
            let b = sinkS ()
            let c = sinkS ()
            let out = List<_>()

            let l =
                [ a; b; c ]
                |> mergeAllS (fun left right -> left + "," + right)
                |> listenS out.Add

            runT (fun () ->
                c |> sendS "c"
                a |> sendS "a"
                b |> sendS "b")

            runT (fun () ->
                c |> sendS "c"
                a |> sendS "a")

            b |> sendS "b"
            l |> unlistenL
            do! Expect.Sequence([ "a,b,c"; "a,c"; "b" ], out)
        }

    [<Test>]
    member _.``Test Coalesce``() =
        task {
            let s = sinkWithCoalesceS (+)
            let out = List<_>()
            let l = s |> listenS out.Add
            runT (fun () -> s |> sendS 2)

            runT (fun () ->
                s |> sendS 8
                s |> sendS 40)

            l |> unlistenL
            do! Expect.Sequence([ 2; 48 ], out)
        }

    [<Test>]
    member _.``Test Coalesce 2``() =
        task {
            let s = sinkWithCoalesceS (+)
            let out = List<_>()
            let l = s |> listenS out.Add
            runT (fun () -> Seq.init 5 ((+) 1) |> Seq.iter (s |> flip sendS))
            runT (fun () -> Seq.init 5 ((+) 6) |> Seq.iter (s |> flip sendS))
            l |> unlistenL
            do! Expect.Sequence([ 15; 40 ], out)
        }

    [<Test>]
    member _.``Test Filter``() =
        task {
            let s = sinkS ()
            let out = List<_>()
            let l = s |> filterS Char.IsUpper |> listenS out.Add
            s |> sendS 'H'
            s |> sendS 'o'
            s |> sendS 'I'
            l |> unlistenL
            do! Expect.Sequence([ 'H'; 'I' ], out)
        }

    [<Test>]
    member _.``Test Filter Some``() =
        task {
            let s = sinkS ()
            let out = List<_>()
            let l = s |> filterSomeS |> listenS out.Add
            s |> sendS (Some "tomato")
            s |> sendS None
            s |> sendS (Some "peach")
            s |> sendS None
            s |> sendS (Some "pear")
            l |> unlistenL
            do! Expect.Sequence([ "tomato"; "peach"; "pear" ], out)
        }

    [<Test>]
    member _.``Test Choose``() =
        task {
            let s = sinkS ()
            let out = List<_>()

            let l =
                s
                |> chooseS (fun (v: string) -> if v.Length > 4 then Some v.Length else None)
                |> listenS out.Add

            s |> sendS "tomato"
            s |> sendS "fig"
            s |> sendS "peach"
            s |> sendS "yam"
            s |> sendS "pear"
            l |> unlistenL
            do! Expect.Sequence([ 6; 5 ], out)
        }

    [<Test>]
    member _.``Test Choose Matches Map Then Filter Some``() =
        task {
            let s = sinkS ()
            let chosen = List<_>()
            let mapped = List<_>()

            let f (v: string) =
                if v.Length > 4 then Some v.Length else None

            let l1 = s |> chooseS f |> listenS chosen.Add
            let l2 = s |> mapS f |> filterSomeS |> listenS mapped.Add
            s |> sendS "tomato"
            s |> sendS "fig"
            s |> sendS "peach"
            l1 |> unlistenL
            l2 |> unlistenL
            do! Expect.Sequence(mapped, chosen)
            do! Expect.Sequence([ 6; 5 ], chosen)
        }

    [<Test>]
    member _.``Test Choose None Fires Nothing``() =
        task {
            let s = sinkS ()
            let out = List<_>()
            let l = s |> chooseS (fun (_: string) -> Option<int>.None) |> listenS out.Add
            s |> sendS "tomato"
            s |> sendS "peach"
            l |> unlistenL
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
            let sa = sinkS ()

            let struct (sb, sc) =
                loopS (fun sb ->
                    let sc = (sa |> mapS (flip (%) 10), sb) |> mergeS (*)
                    let sb = sa |> mapS (flip (/) 10) |> filterS ((<>) 0)
                    struct (sb, sc))

            let out = List<_>()
            let out2 = List<_>()
            let l = sb |> listenS out.Add
            let l2 = sc |> listenS out2.Add
            sa |> sendS 2
            sa |> sendS 52
            l2 |> unlistenL
            l |> unlistenL
            do! Expect.Sequence([ 5 ], out)
            do! Expect.Sequence([ 2; 10 ], out2)
        }

    [<Test>]
    member _.``Test Loop Cell``() =
        task {
            let ca = sinkC 22

            let struct (cb, cc) =
                loopC (fun cb ->
                    let cc = (ca |> mapC (flip (%) 10), cb) |> lift2C (*)
                    let cb = ca |> mapC (flip (/) 10)
                    struct (cb, cc))

            let out = List<_>()
            let out2 = List<_>()
            let l = cb |> listenC out.Add
            let l2 = cc |> listenC out2.Add
            ca |> sendC 2
            ca |> sendC 52
            l2 |> unlistenL
            l |> unlistenL
            do! Expect.Sequence([ 2; 0; 5 ], out)
            do! Expect.Sequence([ 4; 0; 10 ], out2)
        }

    [<Test>]
    member _.``Test Gate``() =
        task {
            let sc = sinkS ()
            let cGate = sinkB true
            let out = List<_>()
            let l = sc |> gateB cGate |> listenS out.Add
            sc |> sendS 'H'
            cGate |> sendB false
            sc |> sendS 'O'
            cGate |> sendB true
            sc |> sendS 'I'
            l |> unlistenL
            do! Expect.Sequence([ 'H'; 'I' ], out)
        }

    [<Test>]
    member _.``Test Calm``() =
        task {
            let s = sinkS ()
            let out = List<_>()
            let l = s |> calmS |> listenS out.Add
            s |> sendS 2
            s |> sendS 2
            s |> sendS 2
            s |> sendS 4
            s |> sendS 2
            s |> sendS 4
            s |> sendS 4
            s |> sendS 2
            s |> sendS 2
            s |> sendS 2
            s |> sendS 2
            s |> sendS 2
            s |> sendS 4
            s |> sendS 2
            s |> sendS 4
            s |> sendS 4
            s |> sendS 2
            s |> sendS 2
            s |> sendS 2
            s |> sendS 2
            s |> sendS 2
            s |> sendS 4
            s |> sendS 2
            s |> sendS 4
            s |> sendS 4
            s |> sendS 2
            s |> sendS 2
            s |> sendS 2
            s |> sendS 2
            s |> sendS 2
            s |> sendS 4
            s |> sendS 2
            s |> sendS 4
            s |> sendS 4
            s |> sendS 2
            s |> sendS 2
            s |> sendS 2
            s |> sendS 2
            s |> sendS 2
            s |> sendS 4
            s |> sendS 2
            s |> sendS 4
            s |> sendS 4
            s |> sendS 2
            s |> sendS 2
            l |> unlistenL
            do! Expect.Sequence([ 2; 4; 2; 4; 2; 4; 2; 4; 2; 4; 2; 4; 2; 4; 2; 4; 2; 4; 2; 4; 2 ], out)
        }

    [<Test>]
    member _.``Test Calm 2``() =
        task {
            let s = sinkS ()
            let out = List<_>()
            let l = s |> calmS |> listenS out.Add
            s |> sendS 2
            s |> sendS 4
            s |> sendS 2
            s |> sendS 4
            s |> sendS 4
            s |> sendS 2
            s |> sendS 2
            l |> unlistenL
            do! Expect.Sequence([ 2; 4; 2; 4; 2 ], out)
        }

    [<Test>]
    member _.``Test Collect``() =
        task {
            let sa = sinkS ()
            let out = List<_>()

            let sum =
                sa
                |> collectS struct (100, true) (fun a struct (value, test) ->
                    let outputValue = value + if test then a * 3 else a
                    struct (outputValue, struct (outputValue, outputValue % 2 = 0)))

            let l = sum |> listenS out.Add
            sa |> sendS 5
            sa |> sendS 7
            sa |> sendS 1
            sa |> sendS 2
            sa |> sendS 3
            l |> unlistenL
            do! Expect.Sequence([ 115; 122; 125; 127; 130 ], out)
        }

    [<Test>]
    member _.``Test Accum``() =
        task {
            let sa = sinkS ()
            let out = List<_>()
            let sum = sa |> accumS 100 (+)
            let l = sum |> listenC out.Add
            sa |> sendS 5
            sa |> sendS 7
            sa |> sendS 1
            sa |> sendS 2
            sa |> sendS 3
            l |> unlistenL
            do! Expect.Sequence([ 100; 105; 112; 113; 115; 118 ], out)
        }

    [<Test>]
    member _.``Test Once``() =
        task {
            let s = sinkS ()
            let out = List<_>()
            let l = s |> onceS |> listenS out.Add
            s |> sendS 'A'
            s |> sendS 'B'
            s |> sendS 'C'
            l |> unlistenL
            do! Expect.Sequence([ 'A' ], out)
        }

    [<Test>]
    member _.``Test Hold``() =
        task {
            let s = sinkS ()
            let c = s |> holdS ' '
            let out = List<_>()
            let l = c |> listenC out.Add
            s |> sendS 'C'
            s |> sendS 'B'
            s |> sendS 'A'
            l |> unlistenL
            do! Expect.Sequence([ ' '; 'C'; 'B'; 'A' ], out)
        }

    [<Test>]
    member _.``Test Hold Implicit Delay``() =
        task {
            let s = sinkS ()
            let c = s |> holdS ' '
            let out = List<_>()
            let l = s |> snapshotAndTakeC c |> listenS out.Add
            s |> sendS 'C'
            s |> sendS 'B'
            s |> sendS 'A'
            l |> unlistenL
            do! Expect.Sequence([ ' '; 'C'; 'B' ], out)
        }

    [<Test>]
    member _.``Test Defer``() =
        task {
            let s = sinkS ()
            let c = s |> holdS ' '
            let out = List<_>()
            let l = s |> Operational.defer |> snapshotAndTakeC c |> listenS out.Add
            s |> sendS 'C'
            s |> sendS 'B'
            s |> sendS 'A'
            l |> unlistenL
            do! Expect.Sequence([ 'C'; 'B'; 'A' ], out)
        }

    [<Test>]
    member _.``Test SnapshotLatest No Implicit Delay``() =
        task {
            let s = sinkS ()
            let c = s |> holdS ' '
            let out = List<_>()
            let l = s |> snapshotLatestAndTakeC c |> listenS out.Add
            s |> sendS 'C'
            s |> sendS 'B'
            s |> sendS 'A'
            l |> unlistenL
            do! Expect.Sequence([ 'C'; 'B'; 'A' ], out)
        }

    [<Test>]
    member _.``Test SnapshotLatest Simultaneous Update``() =
        task {
            let c1 = sinkC 1
            let c2 = sinkC 10
            let snapshot = List<_>()
            let latest = List<_>()

            let l1 =
                c1 |> updatesC |> snapshotC c2 (fun a b -> $"{a},{b}") |> listenS snapshot.Add

            let l2 =
                c1
                |> updatesC
                |> snapshotLatestC c2 (fun a b -> $"{a},{b}")
                |> listenS latest.Add

            // The cell updates after the stream fires.
            runT (fun () ->
                c1 |> sendC 2
                c2 |> sendC 20)

            // The cell updates before the stream fires.
            runT (fun () ->
                c2 |> sendC 30
                c1 |> sendC 3)

            // Only the cell updates. This gives no firing.
            c2 |> sendC 40

            // Only the stream fires. This gives the current value of the cell.
            c1 |> sendC 4

            l1 |> unlistenL
            l2 |> unlistenL
            do! Expect.Sequence([ "2,10"; "3,20"; "4,40" ], snapshot)
            do! Expect.Sequence([ "2,20"; "3,30"; "4,40" ], latest)
        }

    [<Test>]
    member _.``Test SnapshotLatest Many``() =
        task {
            let s = sinkS ()
            let c1 = sinkC 1
            let c2 = sinkC 2
            let c3 = sinkC 3
            let c4 = sinkC 4
            let c5 = sinkC 5
            let c6 = sinkC 6
            let c7 = sinkC 7
            let c8 = sinkC 8
            let b1 = c1 |> asBehaviorC
            let b2 = c2 |> asBehaviorC
            let b3 = c3 |> asBehaviorC
            let b4 = c4 |> asBehaviorC
            let b5 = c5 |> asBehaviorC
            let b6 = c6 |> asBehaviorC
            let b7 = c7 |> asBehaviorC
            let b8 = c8 |> asBehaviorC
            let out = List<_>()

            let listeners =
                [ s |> snapshotLatest2C c1 c2 (fun a v1 v2 -> [ a; v1; v2 ])
                  s |> snapshotLatest2B b1 b2 (fun a v1 v2 -> [ a; v1; v2 ])
                  s |> snapshotLatest3C c1 c2 c3 (fun a v1 v2 v3 -> [ a; v1; v2; v3 ])
                  s |> snapshotLatest3B b1 b2 b3 (fun a v1 v2 v3 -> [ a; v1; v2; v3 ])
                  s |> snapshotLatest4C c1 c2 c3 c4 (fun a v1 v2 v3 v4 -> [ a; v1; v2; v3; v4 ])
                  s |> snapshotLatest4B b1 b2 b3 b4 (fun a v1 v2 v3 v4 -> [ a; v1; v2; v3; v4 ])
                  s
                  |> snapshotLatest5C c1 c2 c3 c4 c5 (fun a v1 v2 v3 v4 v5 -> [ a; v1; v2; v3; v4; v5 ])
                  s
                  |> snapshotLatest5B b1 b2 b3 b4 b5 (fun a v1 v2 v3 v4 v5 -> [ a; v1; v2; v3; v4; v5 ])
                  s
                  |> snapshotLatest6C c1 c2 c3 c4 c5 c6 (fun a v1 v2 v3 v4 v5 v6 -> [ a; v1; v2; v3; v4; v5; v6 ])
                  s
                  |> snapshotLatest6B b1 b2 b3 b4 b5 b6 (fun a v1 v2 v3 v4 v5 v6 -> [ a; v1; v2; v3; v4; v5; v6 ])
                  s
                  |> snapshotLatest7C c1 c2 c3 c4 c5 c6 c7 (fun a v1 v2 v3 v4 v5 v6 v7 ->
                      [ a; v1; v2; v3; v4; v5; v6; v7 ])
                  s
                  |> snapshotLatest7B b1 b2 b3 b4 b5 b6 b7 (fun a v1 v2 v3 v4 v5 v6 v7 ->
                      [ a; v1; v2; v3; v4; v5; v6; v7 ])
                  s
                  |> snapshotLatest8C c1 c2 c3 c4 c5 c6 c7 c8 (fun a v1 v2 v3 v4 v5 v6 v7 v8 ->
                      [ a; v1; v2; v3; v4; v5; v6; v7; v8 ])
                  s
                  |> snapshotLatest8B b1 b2 b3 b4 b5 b6 b7 b8 (fun a v1 v2 v3 v4 v5 v6 v7 v8 ->
                      [ a; v1; v2; v3; v4; v5; v6; v7; v8 ]) ]
                |> List.map (listenS out.Add)

            // The stream fires between the updates of the cells. Each result must see the new value of
            // each cell that this transaction updates, and the current value of the others.
            runT (fun () ->
                c1 |> sendC 10
                c3 |> sendC 30
                s |> sendS 0
                c5 |> sendC 50
                c7 |> sendC 70)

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
            let s = sinkS ()
            let c1 = sinkC 1
            let c2 = sinkC 2
            let c3 = sinkC 3
            let c4 = sinkC 4
            let c5 = sinkC 5
            let c6 = sinkC 6
            let c7 = sinkC 7
            let c8 = sinkC 8
            let cells = [ c1; c2; c3; c4; c5; c6; c7; c8 ]
            let b1 = c1 |> asBehaviorC
            let b2 = c2 |> asBehaviorC
            let b3 = c3 |> asBehaviorC
            let b4 = c4 |> asBehaviorC
            let b5 = c5 |> asBehaviorC
            let b6 = c6 |> asBehaviorC
            let b7 = c7 |> asBehaviorC
            let b8 = c8 |> asBehaviorC
            let behaviors = [ b1; b2; b3; b4; b5; b6; b7; b8 ]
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

            let check name actual expected =
                checks.Add((name, listenTo actual, listenTo expected))

            // Each reference is the lift of a list of the first cells or behaviors. That lift has one
            // form for each count, thus the references do not use the functions that this test
            // examines. Snapshot on s reads the initial value of a lifted cell until an input updates,
            // and each input starts with a different value.
            let lift7 =
                (c1, c2, c3, c4, c5, c6, c7)
                |> lift7C (fun v1 v2 v3 v4 v5 v6 v7 -> join [ v1; v2; v3; v4; v5; v6; v7 ])

            let lift8 =
                (c1, c2, c3, c4, c5, c6, c7, c8)
                |> lift8C (fun v1 v2 v3 v4 v5 v6 v7 v8 -> join [ v1; v2; v3; v4; v5; v6; v7; v8 ])

            check "updates of lift7C" (lift7 |> updatesC) (liftCells 7 |> updatesC)
            check "snapshot of lift7C" (s |> snapshotAndTakeC lift7) (s |> snapshotAndTakeC (liftCells 7))
            check "updates of lift8C" (lift8 |> updatesC) (liftCells 8 |> updatesC)
            check "snapshot of lift8C" (s |> snapshotAndTakeC lift8) (s |> snapshotAndTakeC (liftCells 8))

            check
                "lift7B"
                (s
                 |> snapshotLatestAndTakeB (
                     (b1, b2, b3, b4, b5, b6, b7)
                     |> lift7B (fun v1 v2 v3 v4 v5 v6 v7 -> join [ v1; v2; v3; v4; v5; v6; v7 ])
                 ))
                (s |> snapshotLatestAndTakeB (liftBehaviors 7))

            check
                "lift8B"
                (s
                 |> snapshotLatestAndTakeB (
                     (b1, b2, b3, b4, b5, b6, b7, b8)
                     |> lift8B (fun v1 v2 v3 v4 v5 v6 v7 v8 -> join [ v1; v2; v3; v4; v5; v6; v7; v8 ])
                 ))
                (s |> snapshotLatestAndTakeB (liftBehaviors 8))

            let expectedSnapshot count =
                s |> snapshotC (liftCells count) (fun a v -> $"{a}:{v}")

            check
                "snapshot5C"
                (s
                 |> snapshot5C c1 c2 c3 c4 c5 (fun a v1 v2 v3 v4 v5 -> $"{a}:{join [ v1; v2; v3; v4; v5 ]}"))
                (expectedSnapshot 5)

            check
                "snapshot5B"
                (s
                 |> snapshot5B b1 b2 b3 b4 b5 (fun a v1 v2 v3 v4 v5 -> $"{a}:{join [ v1; v2; v3; v4; v5 ]}"))
                (expectedSnapshot 5)

            check
                "snapshot6C"
                (s
                 |> snapshot6C c1 c2 c3 c4 c5 c6 (fun a v1 v2 v3 v4 v5 v6 -> $"{a}:{join [ v1; v2; v3; v4; v5; v6 ]}"))
                (expectedSnapshot 6)

            check
                "snapshot6B"
                (s
                 |> snapshot6B b1 b2 b3 b4 b5 b6 (fun a v1 v2 v3 v4 v5 v6 -> $"{a}:{join [ v1; v2; v3; v4; v5; v6 ]}"))
                (expectedSnapshot 6)

            check
                "snapshot7C"
                (s
                 |> snapshot7C c1 c2 c3 c4 c5 c6 c7 (fun a v1 v2 v3 v4 v5 v6 v7 ->
                     $"{a}:{join [ v1; v2; v3; v4; v5; v6; v7 ]}"))
                (expectedSnapshot 7)

            check
                "snapshot7B"
                (s
                 |> snapshot7B b1 b2 b3 b4 b5 b6 b7 (fun a v1 v2 v3 v4 v5 v6 v7 ->
                     $"{a}:{join [ v1; v2; v3; v4; v5; v6; v7 ]}"))
                (expectedSnapshot 7)

            check
                "snapshot8C"
                (s
                 |> snapshot8C c1 c2 c3 c4 c5 c6 c7 c8 (fun a v1 v2 v3 v4 v5 v6 v7 v8 ->
                     $"{a}:{join [ v1; v2; v3; v4; v5; v6; v7; v8 ]}"))
                (expectedSnapshot 8)

            check
                "snapshot8B"
                (s
                 |> snapshot8B b1 b2 b3 b4 b5 b6 b7 b8 (fun a v1 v2 v3 v4 v5 v6 v7 v8 ->
                     $"{a}:{join [ v1; v2; v3; v4; v5; v6; v7; v8 ]}"))
                (expectedSnapshot 8)

            let sends: (int -> unit) list =
                (fun v -> s |> sendS v) :: [ for c in cells -> fun v -> c |> sendC v ]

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
            let s1 = sinkS ()
            let s2 = sinkS ()
            let s3 = sinkS ()
            let s4 = sinkS ()
            let s5 = sinkS ()
            let s6 = sinkS ()
            let s7 = sinkS ()
            let s8 = sinkS ()
            let out2 = List<_>()
            let out3 = List<_>()
            let out4 = List<_>()
            let out5 = List<_>()
            let out6 = List<_>()
            let out7 = List<_>()
            let out8 = List<_>()

            let listeners =
                [ (s1, s2) |> mergeOptions2S |> listenS out2.Add
                  (s1, s2, s3) |> mergeOptions3S |> listenS out3.Add
                  (s1, s2, s3, s4) |> mergeOptions4S |> listenS out4.Add
                  (s1, s2, s3, s4, s5) |> mergeOptions5S |> listenS out5.Add
                  (s1, s2, s3, s4, s5, s6) |> mergeOptions6S |> listenS out6.Add
                  (s1, s2, s3, s4, s5, s6, s7) |> mergeOptions7S |> listenS out7.Add
                  (s1, s2, s3, s4, s5, s6, s7, s8) |> mergeOptions8S |> listenS out8.Add ]

            s1 |> sendS 1
            s3 |> sendS 'c'
            s5 |> sendS true

            runT (fun () ->
                s4 |> sendS 4L
                s8 |> sendS 8u
                s2 |> sendS "b"
                s6 |> sendS 6s
                s1 |> sendS 2)

            s7 |> sendS 7uy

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
            let s = sinkS ()
            let b = sinkB 0
            let out = List<_>()
            let l = s |> snapshotLatestB b (+) |> listenS out.Add

            runT (fun () ->
                s |> sendS 1
                b |> sendB 100)

            s |> sendS 2
            l |> unlistenL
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
            let s = sinkS ()
            let out = List<_>()

            let a () =
                let l = s |> listenS out.Add
                s |> sendS 1
                l |> unlistenL
                s |> sendS 2

            a ()
            s |> sendS 3
            s |> sendS 4
            do! Expect.Equal(1, out.Count)
        }

    [<Test>]
    member _.``Test Unlisten Weak``() =
        task {
            let s = sinkS ()
            let out = List<_>()

            let a () =
                let l = s |> listenS out.Add
                s |> sendS 1
                l |> unlistenL
                s |> sendS 2

            a ()
            s |> sendS 3
            s |> sendS 4
            do! Expect.Equal(1, out.Count)
        }

    [<Test>]
    member _.``Test Multiple Unlisten``() =
        task {
            let s = sinkS ()
            let out = List<_>()

            let a () =
                let l = s |> listenS out.Add
                s |> sendS 1
                l |> unlistenL
                l |> unlistenL
                s |> sendS 2
                l |> unlistenL

            a ()
            s |> sendS 3
            s |> sendS 4
            do! Expect.Equal(1, out.Count)
        }

    [<Test>]
    member _.``Test Multiple Unlisten Weak``() =
        task {
            let s = sinkS ()
            let out = List<_>()

            let a () =
                let l = s |> listenS out.Add
                s |> sendS 1
                l |> unlistenL
                l |> unlistenL
                s |> sendS 2
                l |> unlistenL

            a ()
            s |> sendS 3
            s |> sendS 4
            do! Expect.Equal(1, out.Count)
        }

    [<Test>]
    member _.``Test ListenOnce``() =
        task {
            let s = sinkS ()
            let out = List<_>()
            let l = s |> listenOnceS out.Add
            s |> sendS 'A'
            s |> sendS 'B'
            s |> sendS 'C'
            l |> unlistenL
            do! Expect.Sequence([ 'A' ], out)
        }

    [<Test>]
    member _.``Test ListenOnce Unlisten Before The First Firing``() =
        task {
            let s = sinkS ()
            let out = List<_>()
            let l = s |> listenOnceS out.Add
            l |> unlistenL
            s |> sendS 'A'
            do! Expect.Sequence([], out)
        }

    [<Test>]
    member _.``Test ListenOnceAsync``() =
        task {
            let s = sinkS ()

            Thread(fun () ->
                Thread.Sleep 250
                s |> sendS 'A'
                s |> sendS 'B'
                s |> sendS 'C')
                .Start()

            let! r = s |> listenOnceAsyncS
            do! Expect.Equal('A', r)
        }

    [<Test>]
    member _.``Test ListenOnceAsync Same Thread``() =
        task {
            let s = sinkS ()
            let r' = s |> listenOnceAsyncS
            s |> sendS 'A'
            s |> sendS 'B'
            s |> sendS 'C'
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
            let s = sinkS<int>()
            let fromListener = InvalidOperationException "The test fails this transaction."
            let t = Async.StartImmediateAsTask(s |> listenOnceAsyncS)

            use _thrower =
                s |> mapS id |> mapS id |> listenS (fun (_: int) -> raise fromListener)

            do! Expect.Throws<InvalidOperationException>(fun () -> s |> sendS 1)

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
            let s = sinkS<int>()
            let fromOperator = InvalidOperationException "An operator throws."
            let t = Async.StartImmediateAsTask(s |> listenOnceAsyncS)

            use _other =
                s |> mapS (fun (_: int) -> raise fromOperator) |> listenS (fun (_: int) -> ())

            do! Expect.Throws<InvalidOperationException>(fun () -> s |> sendS 1)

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
            let s = sinkS<int>()

            use _thrower =
                s
                |> mapS id
                |> listenS (fun (_: int) -> raise (InvalidOperationException "The listener throws."))

            do! Expect.True(failATransactionForAnAsyncThatNeverRuns s None)
        }

    /// The same, with the async started with a canceled token. The async does not run. The
    /// listener stays on the stream while code holds the async.
    [<Test>]
    member _.``listenOnceAsync started with a canceled token leaves no unobserved exception after a transaction that fails``
        ()
        =
        task {
            let s = sinkS<int>()
            use cts = new CancellationTokenSource()
            cts.Cancel()

            use _thrower =
                s
                |> mapS id
                |> listenS (fun (_: int) -> raise (InvalidOperationException "The listener throws."))

            do! Expect.True(failATransactionForAnAsyncThatNeverRuns s (Some cts.Token))
        }

    /// A transaction that fails before the stream fires gives the stream no firing. The body of a
    /// transaction comes before each firing. Thus, the async waits, and the next firing gives its
    /// value.
    [<Test>]
    member _.``listenOnceAsync waits for the next firing after a transaction whose body throws``() =
        task {
            let s = sinkS<int>()
            let t = Async.StartImmediateAsTask(s |> listenOnceAsyncS)

            do!
                Expect.Throws<InvalidOperationException>(fun () ->
                    runT (fun () ->
                        s |> sendS 1
                        raise (InvalidOperationException "The body of the transaction throws.")))

            do! Expect.False(t.IsCompleted)

            s |> sendS 2
            let! r = t
            do! Expect.Equal(2, r)
        }

    [<Test>]
    member _.``Test ListenOnceAsync Cancelled Before The First Firing``() =
        task {
            let s = sinkS ()
            use cts = new CancellationTokenSource()

            // The async runs on this thread until it waits, thus it registers for the cancellation
            // before Cancel.
            let t = Async.StartImmediateAsTask(s |> listenOnceAsyncS, cts.Token)
            cts.Cancel()
            s |> sendS 'A'
            let! _ = Task.WhenAny [| t :> Task |]
            do! Expect.Equal(TaskStatus.Canceled, t.Status)
        }

    [<Test>]
    member _.``Test ListenOnceAsync Started With A Canceled Token Leaves No Listener``() =
        task {
            let s = sinkS ()
            let count = ref 0
            use cts = new CancellationTokenSource()
            cts.Cancel()

            let t =
                listenOnceAsyncOnACountedMap s count (fun mapped ->
                    Async.StartImmediateAsTask(mapped |> listenOnceAsyncS, cts.Token))

            collect ()
            s |> sendS 1
            do! Expect.Equal(TaskStatus.Canceled, t.Status)
            do! Expect.Equal(0, count.Value)
        }

    [<Test>]
    member _.``Test ListenOnceAsync In An Async Canceled Before It Runs Leaves No Listener``() =
        task {
            let s = sinkS ()
            let count = ref 0
            use cts = new CancellationTokenSource()

            // The call attaches the listener. The let! then sees the cancellation and does not
            // run the async that the call gave.
            let t =
                listenOnceAsyncOnACountedMap s count (fun mapped ->
                    Async.StartImmediateAsTask(
                        async {
                            cts.Cancel()
                            let! x = mapped |> listenOnceAsyncS
                            return x
                        },
                        cts.Token
                    ))

            collect ()
            s |> sendS 1
            do! Expect.Equal(TaskStatus.Canceled, t.Status)
            do! Expect.Equal(0, count.Value)
        }

    [<Test>]
    member _.``Test ListenOnceAsync That Waits Is Not Collected``() =
        task {
            let s = sinkS ()
            let count = ref 0

            // A token that a caller can cancel holds the listener through its registration. No
            // caller can cancel this token, thus only the root that the async makes holds the listener.
            let t =
                listenOnceAsyncOnACountedMap s count (fun mapped ->
                    Async.StartImmediateAsTask(mapped |> listenOnceAsyncS, CancellationToken.None))

            collect ()
            s |> sendS 5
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
            let a = sinkC 1
            let a1 = a |> mapC ((+) 1)
            let a2 = a |> mapC ((*) 2)
            let results = List<_>()
            let decrements = List<Task>()

            let struct (called, l) =
                loopC (fun calledLoop ->
                    let result = (a1, a2) |> lift2C (+)
                    let incrementStream = result |> valuesC |> mapToS ()
                    let decrementStream = sinkS ()

                    let called =
                        (incrementStream |> mapToS 1, decrementStream |> mapToS -1)
                        |> mergeS (+)
                        |> snapshotC calledLoop (+)
                        |> holdS 0

                    let l =
                        result
                        |> listenC (fun v ->
                            results.Add v
                            decrements.Add(async { decrementStream |> sendS () } |> Async.StartAsVoidTask))

                    struct (called, l))

            do! Task.WhenAll decrements

            let calledResults = List<_>()
            let l2 = called |> listenC calledResults.Add
            a |> sendC 2
            do! Task.WhenAll decrements
            a |> sendC 3
            do! Task.WhenAll decrements
            l2 |> unlistenL
            l |> unlistenL
            do! Expect.Sequence([ 4; 7; 10 ], results)
            do! Expect.Sequence([ 0; 1; 0; 1; 0 ], calledResults)
        }

    [<Test>]
    member _.``Test Stream Loop``() =
        task {
            let streamSink = sinkS ()

            let s =
                loopWithNoCapturesS (fun sl ->
                    let c = sl |> mapS ((+) 2) |> holdS 0
                    streamSink |> snapshotC c (+))

            let out = List<_>()
            let l = s |> listenS out.Add
            streamSink |> sendS 3
            streamSink |> sendS 4
            streamSink |> sendS 7
            streamSink |> sendS 8
            l |> unlistenL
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
            let l = stream |> listenS out.Add
            streamSink |> sendS 2
            l |> unlistenL
            do! Expect.Sequence([ 3; 4; 5 ], out)
        }

    // A stream that fires queues one firing for each of its listeners. The listener on the map is
    // a rank above the listener on the sink. Thus, its firing waits in the queue when the first
    // listener stops it. A stopped listener gets nothing.
    [<Test>]
    member _.``a listener that an earlier listener stops gets nothing``() =
        task {
            let s = sinkS ()
            let calls = List<string>()
            let mutable late = None

            let early =
                s
                |> listenS (fun v ->
                    calls.Add(sprintf "early%d" v)

                    match late with
                    | Some l ->
                        l |> unlistenL
                        late <- None
                    | None -> ())

            late <- Some(s |> mapS ((*) 10) |> listenS (fun v -> calls.Add(sprintf "late%d" v)))

            s |> sendS 1
            s |> sendS 2
            early |> unlistenL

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
