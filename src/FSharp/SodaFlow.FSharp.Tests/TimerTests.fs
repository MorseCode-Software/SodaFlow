module SodaFlow.FSharp.Tests.Timer

open System
open System.Collections.Concurrent
open System.Collections.Generic
open System.Diagnostics
open System.Threading
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open SodaFlow.FSharp.Time
open TUnit.Core

/// A clock that a test moves, with the timer system over it. A test of a wait on the true clock
/// measures the machine and not the graph.
type private ManualTimer(time: int, callback: unit -> unit) =
    let mutable canceled = false

    member _.Time = time
    member _.Canceled = canceled
    member _.Fire() = callback ()

    interface ITimerHandle with
        member _.Cancel() = canceled <- true
        member _.Dispose() = canceled <- true

/// fireLatestFirst makes RunTimersTo fire the due timers from the latest to the earliest, as two
/// threads that fire timers at the same time can. holdBack names the time of a timer that RunTimersTo
/// does not fire, as an implementation does between the removal of a timer and its callback.
type private ManualImplementation(fireLatestFirst: bool, holdBack: int option) =
    let timers = List<ManualTimer>()
    let mutable now = 0
    let mutable stopped = false

    new() = ManualImplementation(false, None)

    member _.AdvanceTo value = now <- value
    member _.Stopped = stopped

    /// Fires the timer that RunTimersTo kept back, out of any transaction.
    member _.FireHeldBackTimer() =
        let timer = timers |> Seq.find (fun timer -> Some timer.Time = holdBack)
        timers.Remove timer |> ignore
        timer.Fire()

    interface ITimerSystemImplementation<int> with
        member _.Now = now
        member _.Start _ = ()
        member _.Stop() = stopped <- true

        member _.SetTimer time callback =
            let timer = new ManualTimer(time, callback)
            timers.Add timer
            timer :> ITimerHandle

        member _.RunTimersTo value =
            // A copy, because a callback here can set a timer of its own.
            let due =
                timers
                |> Seq.filter (fun timer -> not timer.Canceled && timer.Time <= value && Some timer.Time <> holdBack)
                |> Seq.toList

            for timer in (if fireLatestFirst then List.rev due else due) do
                timers.Remove timer |> ignore
                timer.Fire()

/// A clock over a stopwatch, for the behavior of the base implementation itself after a stop.
type private StopwatchClock() =
    inherit TimerSystemImplementationBase<float>()
    let stopwatch = Stopwatch.StartNew()
    override _.SubtractTimes first second = TimeSpan.FromSeconds(first - second)
    override _.Now = stopwatch.Elapsed.TotalSeconds

/// Moves the clock, and opens a transaction. The timer system reads the clock at the start of a
/// transaction.
let private advanceTo (implementation: ManualImplementation) value =
    implementation.AdvanceTo value
    Transaction.run (fun () -> ())

// A clock in seconds that a test moves. The transaction hook fires each due timer.
type private HandSecondsClock() =
    inherit TimerSystemImplementationBase<float>()
    let mutable now = 0.0
    override _.SubtractTimes first second = TimeSpan.FromSeconds(first - second)
    override _.Now = Volatile.Read(&now)
    member _.MoveTo value = Volatile.Write(&now, value)

type ``Timer Tests``() =

    [<Test>]
    member _.``Events get to the graph in the sequence of their times``() =
        task {
            let implementation = ManualImplementation(true, None)
            use timerSystem = new TimerSystem<int>(implementation, (fun _ -> ()))
            let timers = timerSystem :> ITimerSystem<int>
            let times = List<int>()
            let alarms = List<int>()

            let listener =
                Transaction.run (fun () ->
                    Listener.fromList
                        [ timers.Time |> Operational.updates |> Stream.listen times.Add
                          timers.At(Cell.constant (Some 10)) |> Stream.listen alarms.Add
                          timers.At(Cell.constant (Some 11)) |> Stream.listen alarms.Add ])

            advanceTo implementation 12
            listener |> Listener.unlisten

            do! Expect.Sequence([ 10; 11 ], alarms)
            do! Expect.Sequence([ 10; 11; 12 ], times)
        }

    [<Test>]
    member _.``An event that arrives late fires its alarm and does not move Time back``() =
        task {
            let implementation = ManualImplementation(false, Some 10)
            use timerSystem = new TimerSystem<int>(implementation, (fun _ -> ()))
            let timers = timerSystem :> ITimerSystem<int>
            let times = List<int>()
            let alarms = List<int>()

            let listener =
                Transaction.run (fun () ->
                    Listener.fromList
                        [ timers.Time |> Operational.updates |> Stream.listen times.Add
                          timers.At(Cell.constant (Some 10)) |> Stream.listen alarms.Add ])

            advanceTo implementation 12
            implementation.FireHeldBackTimer()
            listener |> Listener.unlisten

            do! Expect.Sequence([ 10 ], alarms)
            // The transaction that brings the event sends no time, because the clock reads 12, as before.
            do! Expect.Sequence([ 12 ], times)
        }

    /// A transaction that fails leaves the cell with the deadline it had. The timer has to stay with
    /// it: the alarm fires at 10, and not at the 20 that did not commit. The two maps put the
    /// listener that throws after the listener of At, which has thus set its timer before the throw.
    [<Test>]
    member _.``A failed transaction that moves a deadline keeps the timer of the committed deadline``() =
        task {
            let implementation = ManualImplementation()
            use timerSystem = new TimerSystem<int>(implementation, (fun _ -> ()))
            let timers = timerSystem :> ITimerSystem<int>
            let deadlineCellSink = sinkC (Some 10)
            let alarms = List<int>()
            let listener = timers.At deadlineCellSink |> Stream.listen alarms.Add

            let throwerListener =
                deadlineCellSink
                |> updatesC
                |> Stream.map id
                |> Stream.map id
                |> Stream.listen (fun d ->
                    if d = Some 20 then
                        raise (InvalidOperationException "The test fails this transaction."))

            do! Expect.Throws<InvalidOperationException>(fun () -> deadlineCellSink |> sendC (Some 20))
            do! Expect.Equal(Some 10, deadlineCellSink |> Cell.sample)

            advanceTo implementation 10

            do! Expect.Sequence([ 10 ], alarms)

            advanceTo implementation 25
            throwerListener |> Listener.unlisten
            listener |> Listener.unlisten

            do! Expect.Sequence([ 10 ], alarms)
        }

    /// A disposed timer system removes its hook and stops its clock. Thus, Time keeps the last value
    /// it had, and an alarm that comes due after the disposal does not fire.
    [<Test>]
    member _.``A disposed timer system stops its clock and sends no alarm``() =
        task {
            let implementation = ManualImplementation()
            use timerSystem = new TimerSystem<int>(implementation, (fun _ -> ()))
            let timers = timerSystem :> ITimerSystem<int>
            let alarms = List<int>()

            let listener =
                Transaction.run (fun () -> timers.At(Cell.constant (Some 10)) |> Stream.listen alarms.Add)

            advanceTo implementation 5
            timers.Dispose()
            advanceTo implementation 12
            listener |> Listener.unlisten

            do! Expect.True implementation.Stopped
            do! Expect.Equal(5, timers.Time |> Behavior.sample)
            do! Expect.Equal(0, alarms.Count)

            // A second disposal does nothing.
            timers.Dispose()
        }

    [<Test>]
    member _.``A clock with a resolution moves Time once per step``() =
        task {
            let start = DateTime(2026, 11, 6, 0, 0, 0, DateTimeKind.Utc)
            let mutable now = start

            use timerSystem =
                new SystemClockTimerSystem((fun () -> now), TimeSpan.FromMilliseconds 1.0, (fun _ -> ()))

            let timers = timerSystem :> ITimerSystem<DateTime>
            let times = List<DateTime>()
            let listener = timers.Time |> Operational.updates |> Stream.listen times.Add

            for step in 1..5 do
                now <- start.AddTicks(int64 step * 4L * TimeSpan.TicksPerMillisecond / 10L)
                Transaction.run (fun () -> ())

            listener |> Listener.unlisten

            do! Expect.Sequence([ start.AddMilliseconds 1.0; start.AddMilliseconds 2.0 ], times)
            do! Expect.Equal(start.AddMilliseconds 2.0, timers.Time |> Behavior.sample)
        }

    [<Test>]
    member _.``A negative resolution is refused``() =
        task {
            let negative = TimeSpan.FromTicks -1L

            do!
                Expect.Throws<ArgumentOutOfRangeException>(fun () ->
                    new SecondsTimerSystem(negative, (fun _ -> ())) |> ignore)

            do!
                Expect.Throws<ArgumentOutOfRangeException>(fun () ->
                    new SystemClockTimerSystem(negative, (fun _ -> ())) |> ignore)

            do!
                Expect.Throws<ArgumentOutOfRangeException>(fun () ->
                    new UtcClockTimerSystem(negative, (fun _ -> ())) |> ignore)
        }

    /// The start hook of each transaction runs the timers that are due. A deadline at infinity has
    /// no interval. A hook that asked for one failed each transaction in the process, the one that
    /// clears the deadline included. The transaction that gives NaN fails, and only that one.
    [<Test>]
    member _.``A deadline at infinity leaves each transaction working, and NaN is refused``() =
        task {
            use timerSystem = new SecondsTimerSystem(fun _ -> ())
            let timers = timerSystem :> ITimerSystem<float>
            let deadlineCellSink = sinkC None
            let otherStreamSink = sinkS ()
            let heldCell = otherStreamSink |> holdS 0
            let listener = timers.At deadlineCellSink |> Stream.listen ignore

            deadlineCellSink |> sendC (Some Double.PositiveInfinity)
            otherStreamSink |> sendS 1
            deadlineCellSink |> sendC None
            otherStreamSink |> sendS 2

            do! Expect.Equal(2, heldCell |> Cell.sample)
            do! Expect.Throws<ArgumentOutOfRangeException>(fun () -> deadlineCellSink |> sendC (Some Double.NaN))

            otherStreamSink |> sendS 3
            listener |> Listener.unlisten

            do! Expect.Equal(None, deadlineCellSink |> Cell.sample)
            do! Expect.Equal(3, heldCell |> Cell.sample)
        }

    /// The timer system itself has the two members of the interface, thus F# code needs no upcast. The
    /// derived types get them from it.
    [<Test>]
    member _.``A timer system has Time and At with no upcast``() =
        task {
            let implementation = ManualImplementation()
            use timers = new TimerSystem<int>(implementation, (fun _ -> ()))
            use secondsTimers = new SecondsTimerSystem(fun _ -> ())
            let deadlineCellSink = sinkC (Some 10)
            let alarms = List<int>()
            use _listener = timers.At deadlineCellSink |> listenS alarms.Add

            advanceTo implementation 9
            do! Expect.Equal(0, alarms.Count)

            advanceTo implementation 10
            do! Expect.Sequence([ 10 ], alarms)
            do! Expect.Equal(10, timers.Time |> sampleB)
            do! Expect.True((secondsTimers.Time |> sampleB) >= 0.0)
        }

    [<Test>]
    member _.``Time follows a clock that goes back``() =
        task {
            let implementation = ManualImplementation()
            use timerSystem = new TimerSystem<int>(implementation, (fun _ -> ()))
            let timers = timerSystem :> ITimerSystem<int>
            let times = List<int>()

            let listener = timers.Time |> Operational.updates |> Stream.listen times.Add
            advanceTo implementation 12
            advanceTo implementation 5
            listener |> Listener.unlisten

            do! Expect.Sequence([ 12; 5 ], times)
        }

    [<Test>]
    member _.``Simultaneous Timer Events``() =
        task {
            use timerSystem = new SystemClockTimerSystem(fun _ -> ())
            let ts = timerSystem :> ITimerSystem<DateTime>
            let timeBehavior = ts.Time
            let l = List<DateTime>()

            // The listener holds the alarms. Thus, the test keeps it until the end.
            use _listener =
                Transaction.run (fun () ->
                    let now = timeBehavior |> Behavior.sample
                    let firstAlarmStream = ts.At(Cell.constant (Some(now.AddMilliseconds(99.0))))
                    let secondAlarmStream = ts.At(Cell.constant (Some(now.AddMilliseconds(100.0))))
                    let thirdAlarmStream = ts.At(Cell.constant (Some(now.AddMilliseconds(100.0))))

                    let stream =
                        Stream.orElseAll [ firstAlarmStream; secondAlarmStream; thirdAlarmStream ]

                    stream |> Stream.listen (fun v -> lock l (fun () -> l.Add v)))

            // This waits for the alarms, and does not use a constant window. The alarms are 99ms and 100ms
            // in the future. Thus, a constant sleep of 200ms left approximately 100ms of margin, and a CI
            // agent with a high load used more than that margin. The test then gave zero events, and not
            // an incorrect count. The cause was a late timer thread, and not an error in the coalesce. A
            // wait on the condition makes a slow machine use more time, and does not fail.
            //
            // The wait after this keeps the assertion useful. The count must stay at two. Thus, the test
            // sees a third firing when secondAlarmStream and thirdAlarmStream do not coalesce, and does
            // not complete before that firing.
            //
            // The lock is necessary, because the timer thread writes l and this code reads it. The initial
            // test with a constant sleep had no lock.
            SpinWait.SpinUntil((fun () -> lock l (fun () -> l.Count >= 2)), TimeSpan.FromSeconds(10.0))
            |> ignore

            Thread.Sleep 100

            let count = lock l (fun () -> l.Count)

            do! Expect.Equal(2, count)
        }

    [<Test>]
    member _.``debounce fires the last value after a quiet time``() =
        task {
            let implementation = ManualImplementation()
            use timerSystem = new TimerSystem<int>(implementation, (fun _ -> ()))
            let timers = timerSystem :> ITimerSystem<int>
            let keysStreamSink = StreamSink.create<string>()
            let seen = List<string>()

            let advanceTo value =
                implementation.AdvanceTo value
                // The timer system reads the clock at the start of a transaction.
                Transaction.run (fun () -> ())

            let listener =
                Transaction.run (fun () ->
                    keysStreamSink
                    |> Time.debounce timers (fun now -> now + 10)
                    |> Stream.listen seen.Add)

            keysStreamSink |> StreamSink.send "a"
            advanceTo 3
            keysStreamSink |> StreamSink.send "ab"
            advanceTo 6
            keysStreamSink |> StreamSink.send "abc"

            do! Expect.Equal(0, seen.Count)

            // The last firing was at 6, thus the alarm is at 16.
            advanceTo 16
            do! Expect.Sequence([ "abc" ], seen)

            // The debounce works again after it fired.
            keysStreamSink |> StreamSink.send "z"
            advanceTo 26
            do! Expect.Sequence([ "abc"; "z" ], seen)

            listener |> Listener.unlisten
        }

    [<Test>]
    member _.``debounceFor fires the last value after a quiet time of a TimeSpan``() =
        task {
            let start = DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            let mutable now = start
            use timerSystem = new SystemClockTimerSystem((fun () -> now), (fun _ -> ()))
            let timers = timerSystem :> ITimerSystem<DateTime>
            let keysStreamSink = StreamSink.create<string>()
            let seen = List<string>()

            let moveTo (milliseconds: float) =
                now <- start.AddMilliseconds milliseconds
                Transaction.run (fun () -> ())

            let listener =
                Transaction.run (fun () ->
                    keysStreamSink
                    |> Time.debounceFor timers (TimeSpan.FromMilliseconds 300.0)
                    |> Stream.listen seen.Add)

            keysStreamSink |> StreamSink.send "a"
            moveTo 200.0
            keysStreamSink |> StreamSink.send "ab"
            moveTo 400.0
            do! Expect.Equal(0, seen.Count)

            moveTo 500.0
            do! Expect.Sequence([ "ab" ], seen)

            listener |> Listener.unlisten
        }

    [<Test>]
    member _.``debounceForSeconds fires the last value after a quiet time in seconds``() =
        task {
            let clock = HandSecondsClock()
            use timerSystem = new TimerSystem<float>(clock, (fun _ -> ()))
            let timers = timerSystem :> ITimerSystem<float>
            let keysStreamSink = StreamSink.create<string>()
            let seen = List<string>()

            let moveTo seconds =
                clock.MoveTo seconds
                Transaction.run (fun () -> ())

            let listener =
                Transaction.run (fun () ->
                    keysStreamSink |> Time.debounceForSeconds timers 0.3 |> Stream.listen seen.Add)

            keysStreamSink |> StreamSink.send "a"
            moveTo 0.2
            keysStreamSink |> StreamSink.send "ab"
            moveTo 0.4
            do! Expect.Equal(0, seen.Count)

            moveTo 0.5
            do! Expect.Sequence([ "ab" ], seen)

            listener |> Listener.unlisten
        }

    [<Test>]
    member _.``a negative quiet time is refused``() =
        task {
            use dateTimeSystem = new SystemClockTimerSystem(fun _ -> ())
            use secondsSystem = new SecondsTimerSystem(fun _ -> ())
            let keysStreamSink = StreamSink.create<string>()

            do!
                Expect.Throws<ArgumentOutOfRangeException>(fun () ->
                    keysStreamSink
                    |> Time.debounceFor (dateTimeSystem :> ITimerSystem<DateTime>) (TimeSpan.FromTicks -1L)
                    |> ignore)

            for seconds in [ -0.1; Double.NaN; Double.PositiveInfinity ] do
                do!
                    Expect.Throws<ArgumentOutOfRangeException>(fun () ->
                        keysStreamSink
                        |> Time.debounceForSeconds (secondsSystem :> ITimerSystem<float>) seconds
                        |> ignore)
        }

type ``System Clock Timer System Tests``() =

    /// A clock of its own derives from TimerSystemImplementationBase and goes to TimerSystem, thus no
    /// code derives from these two. SystemClockTimerSystem stays open, because UtcClockTimerSystem
    /// derives from it.
    [<Test>]
    member _.``the seconds and the UTC clock timer systems are sealed and the system clock one is not``() =
        task {
            do! Expect.True typeof<SecondsTimerSystem>.IsSealed
            do! Expect.True typeof<UtcClockTimerSystem>.IsSealed
            do! Expect.False typeof<SystemClockTimerSystem>.IsSealed
        }

    /// The system clock timer system takes any clock. Time follows that clock, and a transaction
    /// that starts after the clock passes a timer fires it.
    [<Test>]
    member _.``the system clock timer system takes its clock``() =
        task {
            let mutable now = DateTime(2026, 3, 29, 0, 0, 0, DateTimeKind.Utc)
            use timerSystem = new SystemClockTimerSystem((fun () -> now), (fun _ -> ()))
            let timers = timerSystem :> ITimerSystem<DateTime>
            let alarms = ConcurrentQueue<DateTime>()

            let listener =
                timers.At(Cell.constant (Some(now.AddMinutes 5.0)))
                |> Stream.listen alarms.Enqueue

            Transaction.run (fun () -> ())

            do! Expect.Equal(now, Behavior.sample timers.Time)
            do! Expect.Equal(0, alarms.Count)

            now <- now.AddMinutes 5.0
            Transaction.run (fun () -> ())

            // The timer thread can take the timer just before the transaction starts, and then the alarm comes a
            // moment after the transaction. The wait is short, because the timer thread alone also gets to the
            // alarm later.
            SpinWait.SpinUntil((fun () -> not alarms.IsEmpty), TimeSpan.FromSeconds 5.0)
            |> ignore

            listener.Dispose()

            do! Expect.Equal(now, Behavior.sample timers.Time)
            do! Expect.Sequence([ now ], alarms)
        }

    /// The UTC timer system measures time in UTC, and the default system clock timer system in
    /// local time. Each value of Time says which.
    [<Test>]
    member _.``the UTC clock timer system counts in UTC and the system clock one in local time``() =
        task {
            use utcSystem = new UtcClockTimerSystem(fun _ -> ())
            use localSystem = new SystemClockTimerSystem(fun _ -> ())
            let utc = utcSystem :> ITimerSystem<DateTime>
            let local = localSystem :> ITimerSystem<DateTime>
            Transaction.run (fun () -> ())

            do! Expect.Equal(DateTimeKind.Utc, (Behavior.sample utc.Time).Kind)
            do! Expect.Equal(DateTimeKind.Local, (Behavior.sample local.Time).Kind)
        }

    // Stop ends the timer thread and waits for it. Thus, a timer set before the stop does not fire
    // after it. A timer set after the stop never fires, and a handle for it tells the caller
    // nothing. Thus, SetTimer throws instead.
    [<Test>]
    member _.``A stopped implementation refuses a timer and fires none``() =
        task {
            let clock = StopwatchClock() :> ITimerSystemImplementation<float>
            let fired = ref false
            clock.Start(fun _ -> ())
            use _timer = clock.SetTimer (clock.Now + 1000.0) (fun () -> fired.Value <- true)
            clock.Stop()

            do!
                Expect.Throws<ObjectDisposedException>(fun () ->
                    clock.SetTimer (clock.Now - 1.0) (fun () -> fired.Value <- true) |> ignore)

            clock.RunTimersTo(clock.Now + 2000.0)
            do! Expect.False fired.Value

            // A second stop does nothing.
            clock.Stop()
        }

    // At sets its timer in the transaction that gives the cell a time. Thus, that transaction fails
    // with the exception of the stopped implementation. That is the construction when the cell
    // holds a time, and the later send that gives it one.
    [<Test>]
    member _.``A disposed timer system refuses an alarm``() =
        task {
            let timerSystem = new TimerSystem<float>(StopwatchClock(), (fun _ -> ()))
            let timers = timerSystem :> ITimerSystem<float>
            timers.Dispose()

            do! Expect.Throws<ObjectDisposedException>(fun () -> timers.At(Cell.constant (Some 1.0)) |> ignore)

            let alarmCellSink = sinkC None
            let alarmStream = timers.At alarmCellSink
            do! Expect.Throws<ObjectDisposedException>(fun () -> alarmCellSink |> sendC (Some 1.0))
            // Only this test holds the stream of the alarm, which is the graph that refuses the send.
            GC.KeepAlive alarmStream
        }
