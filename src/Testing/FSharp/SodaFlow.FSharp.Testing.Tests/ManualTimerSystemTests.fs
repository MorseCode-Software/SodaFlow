module SodaFlow.FSharp.Testing.Tests.ManualTimerSystemTests

open System
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.FSharp.Testing
open SodaFlow.FSharp.Time
open SodaFlow.Tests
open TUnit.Core

/// The repeating timer of the Time page, with a period of 5.
let private repeatingTimer (timers: ITimerSystem<float>) =
    Transaction.run (fun () ->
        let first = (timers.Time |> sampleB) + 5.0

        let struct (_, alarmStream) =
            Cell.loop (fun deadlineCellLoop ->
                let alarmStream = timers.At deadlineCellLoop

                struct (alarmStream |> Stream.map (fun t -> Some(t + 5.0)) |> Stream.hold (Some first), alarmStream))

        alarmStream)

/// The ticks of the repeating timer, each with the time that it reads.
let private ticksWithTime (timers: ITimerSystem<float>) =
    repeatingTimer timers
    |> Stream.snapshotB timers.Time (fun tick time -> (tick, time))

/// Each tick up to 60, at its own time.
let private twelveTicks = [ for tick in 5.0..5.0..60.0 -> (tick, tick) ]

/// The exception of the call, or a failure of the test when the call does not throw.
let private thrownBy (action: unit -> unit) =
    try
        action ()
        failwith "The call did not throw."
    with e ->
        e

type ``Manual Timer System Tests``() =

    [<Test>]
    member _.``One advance gives each tick of a repeating timer at its own time``() =
        task {
            use timers = new ManualTimerSystem<float>(0.0)
            use ticks = ticksWithTime timers |> Stream.record

            timers.AdvanceTo 60.0

            do! Expect.Sequence(twelveTicks, ticks)
        }

    [<Test>]
    member _.``Steps of the timer period give each tick``() =
        task {
            use timers = new ManualTimerSystem<float>(0.0)
            use ticks = ticksWithTime timers |> Stream.record

            for time in 5.0..5.0..60.0 do
                timers.AdvanceTo time

            do! Expect.Sequence(twelveTicks, ticks)
        }

    [<Test>]
    member _.``Steps of another length give each tick``() =
        task {
            use timers = new ManualTimerSystem<float>(0.0)
            use ticks = ticksWithTime timers |> Stream.record

            for time in 7.0..7.0..59.0 do
                timers.AdvanceTo time

            timers.AdvanceTo 60.0

            do! Expect.Sequence(twelveTicks, ticks)
        }

    // The later alarm is set first. Thus, the order of the alarms is the order of their times.
    [<Test>]
    member _.``Two alarms on the way come in the order of time``() =
        task {
            use timers = new ManualTimerSystem<int>(0)

            let laterStream =
                timers.At(Cell.constant (Some 8)) |> Stream.map (sprintf "later %d")

            let earlierStream =
                timers.At(Cell.constant (Some 3)) |> Stream.map (sprintf "earlier %d")

            use alarms =
                Stream.orElse (laterStream, earlierStream)
                |> Stream.snapshotB timers.Time (fun alarm time -> (alarm, time))
                |> Stream.record

            timers.AdvanceTo 10

            do! Expect.Sequence([ ("earlier 3", 3); ("later 8", 8) ], alarms)
        }

    // The alarm at 5 sets the alarm at 10, which comes before the alarm at 12.
    [<Test>]
    member _.``An alarm that an alarm sets on the way comes in the order of time``() =
        task {
            use timers = new ManualTimerSystem<float>(0.0)
            let ticksStream = repeatingTimer timers |> Stream.map (sprintf "tick %g")

            let alarmStream =
                timers.At(Cell.constant (Some 12.0)) |> Stream.map (sprintf "alarm %g")

            use alarms =
                Stream.orElse (ticksStream, alarmStream)
                |> Stream.snapshotB timers.Time (fun alarm time -> (alarm, time))
                |> Stream.record

            timers.AdvanceTo 20.0

            do!
                Expect.Sequence(
                    [ ("tick 5", 5.0)
                      ("tick 10", 10.0)
                      ("alarm 12", 12.0)
                      ("tick 15", 15.0)
                      ("tick 20", 20.0) ],
                    alarms
                )
        }

    [<Test>]
    member _.``A canceled alarm does not fire``() =
        task {
            use timers = new ManualTimerSystem<int>(0)
            let deadlineCellSink = sinkC (Some 5)
            use alarms = timers.At deadlineCellSink |> Stream.record

            deadlineCellSink |> sendC None
            timers.AdvanceTo 10

            do! Expect.Equal(0, alarms.Count)
        }

    [<Test>]
    member _.``debounce fires the last value after the quiet time``() =
        task {
            use timers = new ManualTimerSystem<int>(0)
            let keysStreamSink = sinkS<string>()

            use searches =
                keysStreamSink |> Time.debounce timers (fun now -> now + 10) |> Stream.record

            keysStreamSink |> sendS "a"
            timers.AdvanceTo 5
            keysStreamSink |> sendS "ab"
            timers.AdvanceTo 14

            do! Expect.Equal(0, searches.Count)

            timers.AdvanceTo 15

            do! Expect.Sequence([ "ab" ], searches.TakeAll())

            timers.AdvanceTo 100

            do! Expect.Equal(0, searches.Count)
        }

    [<Test>]
    member _.``One advance gives one update of Time``() =
        task {
            use timers = new ManualTimerSystem<int>(0)
            use updates = Operational.updates timers.Time |> Stream.record

            timers.AdvanceTo 6

            do! Expect.Sequence([ 6 ], updates.TakeAll())
            do! Expect.Equal(6, timers.Time |> sampleB)
        }

    [<Test>]
    member _.``An advance to the same time gives no update of Time``() =
        task {
            use timers = new ManualTimerSystem<int>(0)
            timers.AdvanceTo 6
            use updates = Operational.updates timers.Time |> Stream.record

            timers.AdvanceTo 6

            do! Expect.Equal(0, updates.Count)
        }

    [<Test>]
    member _.``A throw of a listener of an alarm comes out of AdvanceTo``() =
        task {
            use timers = new ManualTimerSystem<int>(0)

            use _listener =
                timers.At(Cell.constant (Some 5))
                |> Stream.listen (fun _ -> raise (FormatException "The listener of the alarm failed."))

            let e = thrownBy (fun () -> timers.AdvanceTo 10)

            do! Expect.True((e :? FormatException), string e)
            do! Expect.Equal("The listener of the alarm failed.", e.Message)
            do! Expect.Equal(5, timers.Time |> sampleB)

            timers.AdvanceTo 10

            do! Expect.Equal(10, timers.Time |> sampleB)
        }

    [<Test>]
    member _.``AdvanceTo throws in a transaction``() =
        task {
            use timers = new ManualTimerSystem<int>(0)

            do! Expect.Throws<InvalidOperationException>(fun () -> Transaction.run (fun () -> timers.AdvanceTo 5))
            do! Expect.Equal(0, timers.Time |> sampleB)
        }

    [<Test>]
    member _.``AdvanceTo throws for a time in the past``() =
        task {
            use timers = new ManualTimerSystem<int>(10)

            let e = thrownBy (fun () -> timers.AdvanceTo 9)

            do! Expect.True((e :? ArgumentOutOfRangeException), string e)
            do! Expect.Equal("time", (e :?> ArgumentOutOfRangeException).ParamName)
            do! Expect.Equal(10, timers.Time |> sampleB)
        }

    [<Test>]
    member _.``After the disposal AdvanceTo throws``() =
        task {
            let timers = new ManualTimerSystem<int>(0)
            (timers :> IDisposable).Dispose()

            do! Expect.Throws<ObjectDisposedException>(fun () -> timers.AdvanceTo 5)
        }
