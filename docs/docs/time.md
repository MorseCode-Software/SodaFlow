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
| `SystemClockTimerSystem` | `DateTime`, from `DateTime.Now` or your own clock | A screen's time; a test's clock. |

Local time moves with the machine's clock. Across the autumn daylight saving change a timer set
five minutes ahead on `SystemClockTimerSystem` waits sixty-five, and across the spring change it
fires an hour early, because the time it was given is on the wall clock that just moved. UTC does
not move, so `UtcClockTimerSystem` is the one to wait on; convert a value from its `Time` with
`ToLocalTime` when a screen shows it. `SystemClockTimerSystem` also has a constructor that takes a
`Func<DateTime>`, which is the shortest way to put a clock a test moves by hand under a real
`TimerSystem<DateTime>`.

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
Stream<string> searches = query.Updates().Debounce(timers, TimeSpan.FromMilliseconds(300));
```

# [F#](#tab/fsharp)

```fsharp
// One search per 300ms of quiet, rather than one per keystroke.
let searches = query |> updatesC |> Time.debounceFor timers (TimeSpan.FromMilliseconds 300.0)
```

---

The quiet time is a `TimeSpan` for a timer system of `DateTime`, such as `UtcClockTimerSystem`, and
a number of seconds for `SecondsTimerSystem` (`Debounce(timers, 0.3)` in C#, `Time.debounceForSeconds
timers 0.3` in F#). A quiet time cannot be negative.

For any other time type, or for a deadline that is not a fixed time after the firing, give a
function instead: given the time of a firing, it returns the time to fire at, as in
`Debounce(timers, static now => now + 10)` or `Time.debounce timers (fun now -> now + 10)`. It must
return a time *after* the one it is given; an earlier time is a time the clock has already passed,
and the alarm fires at the next transaction.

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

`TimerSystem<T>` is built on `ITimerSystemImplementation<T>`, whose entire contract is `Now`,
`Start`, `Stop`, `SetTimer`, and `RunTimersTo`. That is the reason to prefer a timer system over
`DateTime.Now` scattered through your logic: supply your own implementation and time becomes a
value the test controls.

Implement the interface directly for a test. `TimerSystemImplementationBase<T>` is the base for
a *real* clock: its `Start` starts a background thread, which a deterministic test must not have.
This is the whole job:

```csharp
internal sealed class ManualClock : ITimerSystemImplementation<double>
{
    private readonly List<ManualTimer> timers = [];

    public double Now { get; private set; }

    // Nothing to start, and nothing to stop: this clock only moves when the test moves it.
    public void Start(Action<Exception> handleException)
    {
    }

    public void Stop()
    {
    }

    public ITimerHandle SetTimer(double time, Action callback)
    {
        ManualTimer timer = new ManualTimer(time, callback);
        this.timers.Add(timer);
        return timer;
    }

    public void RunTimersTo(double now)
    {
        // One at a time, and removed before it fires: a callback opens a transaction, which calls
        // this method again, and each timer must fire once.
        while (this.FirstDue(now) is { } timer)
        {
            this.timers.Remove(timer);
            timer.Fire();
        }
    }

    public void AdvanceTo(double time)
    {
        // Stop at each alarm on the way, so that it fires at its own time and can set the next one.
        while (this.FirstDue(time) is { } timer)
        {
            this.Now = Math.Max(this.Now, timer.Time);
            this.RunTimersTo(this.Now);
        }

        this.Now = time;

        // The timer system reads the clock when a transaction starts.
        Transaction.RunVoid(static () => { });
    }

    private ManualTimer? FirstDue(double time) =>
        this.timers.Where(t => !t.Canceled && t.Time <= time).OrderBy(static t => t.Time).FirstOrDefault();

    // ITimerHandle is an IDisposable, and disposing one cancels it.
    private sealed class ManualTimer(double time, Action callback) : ITimerHandle
    {
        public double Time { get; } = time;

        public bool Canceled { get; private set; }

        public void Cancel() => this.Canceled = true;

        public void Dispose() => this.Cancel();

        public void Fire() => callback();
    }
}
```

The test then reads as a sequence of instants rather than a sequence of sleeps:

```csharp
ManualClock clock = new ManualClock();
ITimerSystem<double> timers = new TimerSystem<double>(clock, static ex => throw ex);

CellSink<Maybe<double>> alarm = Cell.CreateSink(Maybe.Some(5.0));
List<double> fired = [];

using (timers.At(alarm).Listen(fired.Add))
{
    clock.AdvanceTo(4.9);
    // fired is still empty.

    clock.AdvanceTo(5.0);
    // fired now holds one value, and nothing slept to get it there.
}
```

Nothing in that test depends on wall-clock timing, so it cannot be flaky.

A clock of your own must fire each timer once. The callback of a timer opens a transaction, and the
timer system calls `RunTimersTo` at the start of every transaction, so that call comes again from
inside the callback.

The F# package has all of this in `SodaFlow.FSharp.Time` — `TimerSystem<'T>`,
`SecondsTimerSystem`, `SystemClockTimerSystem`, `UtcClockTimerSystem`, and the same interfaces.
Both packages run the same timer system underneath, so what this page says about one holds for
the other.
