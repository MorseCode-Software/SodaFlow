---
title: Time and timers
---

# Time and timers

Wall-clock time is the classic case where `Behavior<T>` earns its keep over `Cell<T>`. Time is
not a sequence of discrete steps — it is defined at every instant — so a behavior is the honest
model for it.

A timer system provides that behavior, plus a way to get a stream that fires at a chosen
moment.

## Choosing a timer system

These implementations ship in `SodaFlow`:

| Type | Time is | Use when |
| --- | --- | --- |
| `SecondsTimerSystem` | `double`, seconds since the system was created | Simulations, animation, anything relative. |
| `UtcClockTimerSystem` | `DateTime`, from `DateTime.UtcNow` | Waits and deadlines against real calendar times. |
| `SystemClockTimerSystem` | `DateTime`, from `DateTime.Now` or your own clock | A screen's time. |

Local time moves with the machine's clock. Across the autumn daylight saving change a timer set
five minutes ahead on `SystemClockTimerSystem` waits sixty-five, and across the spring change it
fires an hour early, because the time it was given is on the wall clock that just moved. UTC does
not move, so `UtcClockTimerSystem` is the one to wait on; convert a value from its `Time` with
`ToLocalTime` when a screen shows it. For a test, take `ManualTimerSystem<T>` from the
`SodaFlow.Testing` package, whose clock moves only when the test moves it; see [Testing](#testing).

All of them take an exception handler, because timer callbacks run outside your call stack and an
exception there has nowhere else to go. That includes a listener of an alarm or of `Time` that
throws: the alarm is delivered at the start of whichever transaction comes first after its time, and
a throw there goes to the handler rather than failing that unrelated transaction.

```csharp
SecondsTimerSystem timers = new SecondsTimerSystem(ex => Log.Error(ex));
```

A timer system reads its clock at the start of every transaction in the process, and a real clock
also starts a thread. A timer system is `IDisposable`: disposing it stops both, and after that
`Time` stops moving and no alarm fires. Make one for the process, or dispose each one when its
work is done. For performance, a test that makes one per test should dispose it.

A timer system moves `Time` only when the reading differs from the last one. A clock that has not
moved leaves `Time` as it is, so `Operational.Updates(timers.Time)` fires once per change of the
clock, not once per transaction. With a clock that a test moves by hand, `Time` updates in the
first transaction after the clock moves, and in no other.

A real clock moves between any two transactions. Each timer system has a constructor that takes a
`TimeSpan` resolution, and the clock then rounds every reading down to a multiple of it:

```csharp
SecondsTimerSystem timers = new SecondsTimerSystem(TimeSpan.FromMilliseconds(1), ex => Log.Error(ex));
```

With a millisecond resolution, `Time` holds its value through every transaction inside one
millisecond, and only the first transaction of each millisecond updates it and runs the listeners
on it. An alarm fires in the first transaction whose rounded reading reaches it, so up to one
resolution late, and `At` still fires with the alarm's own time. A resolution of zero, which the
constructors without one use, reads the clock as it is. For performance, pick the coarsest
resolution the consumers of `Time` can take: a binding or a frame cares about a millisecond, not a
tick.

A disposed timer system also refuses a new alarm. `At` throws `ObjectDisposedException` from the
transaction that gives it a time, whether that is the construction or a later send, and `SetTimer`
on a stopped `TimerSystemImplementationBase` throws the same, so a timer that could never come is
an error at the call rather than silence. A cell with no time sets nothing and passes. A custom
implementation should do the same after its `Stop`. A time of NaN is refused the same way, with
`ArgumentOutOfRangeException`, because it is not in order with any other time.

A disposal inside a transaction, from a listener or a `Transaction.Run` block, stops alarms from
reaching the graph at once, but it ends the timer thread, and calls the `Stop` of a custom
implementation, only when that transaction ends.

## `Time`

`Time` is a `Behavior<T>` giving the current time:

```csharp
Behavior<double> now = timers.Time;
```

Being a behavior, it has no `Listen` and no `Updates`: there is no discrete sequence of moments
to subscribe to. You use it by sampling it when something else happens, and `Snapshot` has
behavior overloads for precisely this:

```csharp
// Timestamp each click.
Stream<double> clickTimes = clicks.Snapshot(now, (_, t) => t);
```

This is the normal way to work with time in FRP: time does not push events at you, it is a
value you read at the moments that matter.

## `At`

`At` turns a cell of *target times* into a stream that fires when each target is reached:

```csharp
Stream<T> At(Cell<Maybe<T>> t)
```

The `Maybe` is what makes it useful. `Maybe.Some(t)` arms the alarm for time `t`;
`Maybe.None` disarms it. Because the argument is a cell, the target can change over time, and
rescheduling is just sending a new value.

# [C#](#tab/csharp)

```csharp
using SodaFlow;
using SodaFlow.Functional;
using SodaFlow.Time;

SecondsTimerSystem timers = new SecondsTimerSystem(ex => Log.Error(ex));

// Fire five seconds from now.
double target = timers.Time.Sample() + 5.0;
CellSink<Maybe<double>> alarm = Cell.CreateSink(Maybe.Some(target));

using IListener l = timers.At(alarm).Listen(t => Console.WriteLine($"fired at {t}"));

// Cancel it before it fires.
alarm.Send(Maybe.None);
```

# [F#](#tab/fsharp)

```fsharp
open SodaFlow.FSharp
open SodaFlow.FSharp.Time

let timers = new SecondsTimerSystem(fun ex -> Log.Error ex) :> ITimerSystem<float>

// Fire five seconds from now.
let target = (timers.Time |> sampleB) + 5.0
let alarm = sinkC (Some target)

let l = timers.At alarm |> listenS (printfn "fired at %f")

// Cancel it before it fires.
alarm |> sendC None
```

Note that the F# side takes an `option`, not a `Maybe` — `Some target` to arm, `None` to
disarm — and that `SodaFlow.FSharp.Time` needs its own `open`.

---

## A repeating timer

`At` plus a cell loop, and nothing else — no sink, and no `Transaction.Post`. The alarm computes the
next target, and the cell holding that target is what the alarm reads:

# [C#](#tab/csharp)

```csharp
Stream<double> ticksStream =
    Transaction.Run(() =>
    {
        // The first tick is one period from now.
        double first = timers.Time.Sample() + 5.0;

        return Cell.Loop<Maybe<double>>()
            .WithCaptures(deadlineCellLoop =>
            {
                Stream<double> alarmStream = timers.At(deadlineCellLoop.AsCell());

                return (
                    Cell: alarmStream.Map(static t => Maybe.Some(t + 5.0)).Hold(Maybe.Some(first)),
                    Captures: alarmStream);
            })
            .Captures;
    });
```

# [F#](#tab/fsharp)

```fsharp
let ticksStream =
    Transaction.run (fun () ->
        // The first tick is one period from now.
        let first = (timers.Time |> sampleB) + 5.0

        let struct (_, alarmStream) =
            Cell.loop (fun deadlineCellLoop ->
                let alarmStream = timers.At deadlineCellLoop

                struct (alarmStream |> Stream.map (fun t -> Some(t + 5.0)) |> Stream.hold (Some first),
                        alarmStream))

        alarmStream)
```

---

The deadline cell is defined in terms of the alarm that reads it, which is what the loop is for.
See [Loops](loops.md).

Start from the current time, as above, and not from a fixed one. A first target that has already
passed counts as a missed tick, and so does each one after it up to now.

**Missed ticks are made up, one per transaction.** The next target is the alarm's own time plus the
period, so the period stays exact; if the process is suspended across a minute of them, the stream
fires once per missed interval, each in its own transaction, one after another.

Use the value the alarm fires with where the exact time matters, rather than reading the clock.
Inside the transaction of an alarm that is on time, `timers.Time` is that alarm's time. An alarm that
comes late still fires with its own time, but `Time` may already have moved past it, and it does not
go back. Missed ticks are such a case: the first one can read its own time from `Time`, while each
one after it reads the current time.

A repeating timer built on `At` is fixed-rate with catch-up, and dropping stale ticks is a decision
outside the graph: compare a firing's time against a clock read in a later transaction.

The library has no `Periodic`; use the loop above.

Consider whether you need a tick stream at all. Bounce animates without one: a ball's position is a
`Behavior` — a function of time — and the view samples it when it paints, at whatever frequency it
likes. A stream of ticks invites code that adds a delta per tick, which is the state the graph is
there to remove.

## `Debounce`

`Debounce` fires the last value of a stream once a quiet time has passed with no other value. Each
firing pushes the alarm out, so a burst of firings produces one value:

# [C#](#tab/csharp)

```csharp
// One search per 300ms of quiet, rather than one per keystroke.
Stream<string> searches = query.Updates().Debounce(timers, static now => now.AddMilliseconds(300));
```

# [F#](#tab/fsharp)

```fsharp
// One search per 300ms of quiet, rather than one per keystroke.
let searches = query |> updatesC |> Time.debounce timers (fun now -> now.AddMilliseconds 300.0)
```

---

The second argument is the deadline: given the time of a firing, return the time to fire at. It is
a function rather than a duration because the time type is yours — `DateTime` for
`SystemClockTimerSystem`, `double` seconds for `SecondsTimerSystem`, whatever your own
implementation uses. It must return a time *after* the one it is given; an earlier time is a time
the clock has already passed, and the alarm fires at the next transaction.

Three things are worth knowing:

- **The result is in the alarm's transaction**, never in the transaction of a firing. A graph that
  reads both sees two instants, which is correct — they happen at two times.
- **It does not cancel work already started.** Debouncing and `SwitchLatest` solve different halves
  of the same problem: debouncing stops requests that should never have been made, and a canceling
  `MapAsync` strategy stops the ones already in flight whose results nobody wants. A search box
  usually wants both. See [Asynchronous work](async.md).
- **A firing that lands in the alarm's own transaction re-arms it** rather than being swallowed,
  which is what makes a debounce safe to put in a loop.

## Testing

Supply a timer system rather than reading `DateTime.Now` in your logic, and a test can control
time. Install `SodaFlow.Testing` in a C# test project, or `SodaFlow.FSharp.Testing` in an F# one.
Its `ManualTimerSystem<T>` is a timer system whose clock moves only when the test calls
`AdvanceTo`. Give it to the code under test as its `ITimerSystem<T>`:

# [C#](#tab/csharp)

```csharp
using SodaFlow;
using SodaFlow.Functional;
using SodaFlow.Testing;

using ManualTimerSystem<double> timers = new ManualTimerSystem<double>(start: 0.0);

CellSink<Maybe<double>> alarm = Cell.CreateSink(Maybe.Some(5.0));
using Recording<double> fired = timers.At(alarm).Record();

timers.AdvanceTo(4.9);
// fired is still empty.

timers.AdvanceTo(5.0);
// fired now holds 5.0, and nothing slept to get it there.
```

# [F#](#tab/fsharp)

```fsharp
open SodaFlow.FSharp
open SodaFlow.FSharp.Testing

use timers = new ManualTimerSystem<float>(0.0)

let alarm = sinkC (Some 5.0)
use fired = timers.At alarm |> Stream.record

timers.AdvanceTo 4.9
// fired is still empty.

timers.AdvanceTo 5.0
// fired now holds 5.0, and nothing slept to get it there.
```

---

The test reads as a sequence of instants rather than a sequence of sleeps. Nothing in it depends on
wall-clock timing, so it cannot be flaky.

What `AdvanceTo` does:

- **It stops at each alarm on the way**, in order of time, and fires it in a transaction of its
  own, in which `Time` is the alarm's time. So the repeating timer above, on a clock that starts
  at 0, gives the same twelve ticks for one `AdvanceTo(60)` as for twelve steps of 5, each tick at
  its own time.
- **It then moves to the target in one more transaction.** `Time` updates once there, and an
  advance to the time the clock already holds gives no update.
- **An exception from a listener comes out of `AdvanceTo`**, where a real timer system gives it to
  its handler. So a failed assertion in a listener of an alarm or of `Time` fails the test. The
  clock then stays at the time of the transaction that failed.
- **It refuses what a clock cannot do.** It throws `InvalidOperationException` inside a
  transaction, because it runs transactions of its own, and `ArgumentOutOfRangeException` for a
  time before the clock.

Dispose of each `ManualTimerSystem` at the end of its test. Like every timer system, it runs at
the start of each transaction in the process until then.

`Record`, in C#, and `Stream.record` and `Cell.record`, in F#, keep each value of a stream or a
cell in a `Recording<T>`, which is a read-only list. The recording holds its listener, so the test
has no listener to keep alive. A recording of a cell starts with the current value, as `Listen`
does. `TakeAll` gives the values so far and removes them, for a test that checks in steps.
Disposing the recording stops it, and keeps the values it has.

To write a clock of your own, implement `ITimerSystemImplementation<T>`, whose contract is `Now`,
`Start`, `Stop`, `SetTimer`, and `RunTimersTo`, and give it to `TimerSystem<T>`.
`TimerSystemImplementationBase<T>` is the base for a *real* clock: its `Start` starts a background
thread, which a deterministic test must not have. A clock of your own must fire each timer once:
the callback of a timer opens a transaction, and the timer system calls `RunTimersTo` again at its
start. To move it, stop at the time of each timer on the way and fire it there, then move to the
target and run a transaction, because the timer system reads the clock only when a transaction
starts.

The F# package has all of this in `SodaFlow.FSharp.Time` — `TimerSystem<'T>`,
`SecondsTimerSystem`, `SystemClockTimerSystem`, `UtcClockTimerSystem`, and the same interfaces.
Both packages run the same timer system underneath, so what this page says about one holds for
the other.
