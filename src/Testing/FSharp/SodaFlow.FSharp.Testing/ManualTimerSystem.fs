namespace SodaFlow.FSharp.Testing

open System
open System.Collections.Generic
open System.Runtime.ExceptionServices
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.FSharp.Time

// One timer of the clock. A disposal has the same result as a cancel. A cancel after the timer fired
// does nothing.
[<Sealed>]
type internal ManualTimer<'T>(time: 'T, seq: int64, callback: unit -> unit, cancel: ManualTimer<'T> -> unit) =
    member _.Time = time
    member _.Seq = seq
    member _.Fire() = callback ()

    interface ITimerHandle with
        member this.Cancel() = cancel this

    interface IDisposable with
        member this.Dispose() = cancel this

// The clock and the timers below the timer system. Only AdvanceTo moves the clock. A transaction can
// start on any thread, and the timer system then calls RunTimersTo there. Thus, a lock guards the
// fields, and each callback runs out of the lock.
[<Sealed>]
type internal ManualClock<'T when 'T: comparison>(start: 'T) =
    // The comparer of TimerSystem. Thus, the clock and the timer system agree about the order.
    let comparer = LanguagePrimitives.FastGenericComparer<'T>
    let gate = obj ()

    // In the order of time, and in the order of arrival for one time.
    let timers =
        SortedSet<ManualTimer<'T>>(
            { new IComparer<ManualTimer<'T>> with
                member _.Compare(x, y) =
                    let timeComparison = comparer.Compare(x.Time, y.Time)

                    if timeComparison <> 0 then
                        timeComparison
                    else
                        compare x.Seq y.Seq }
        )

    let mutable now = start
    let mutable nextSeq = 0L
    let mutable isStopped = false

    let cancel (timer: ManualTimer<'T>) =
        lock gate (fun () -> timers.Remove timer |> ignore)

    // The first timer at or before time, removed from the set.
    let takeDue time =
        lock gate (fun () ->
            if timers.Count = 0 || comparer.Compare(timers.Min.Time, time) > 0 then
                None
            else
                let first = timers.Min
                timers.Remove first |> ignore
                Some first)

    member _.Now = lock gate (fun () -> now)

    // Moves the clock to the first timer at or before time, and gives true. It gives false when no
    // timer is due by then. A timer before the clock leaves the clock where it is.
    member _.MoveToFirstDue(time: 'T) =
        lock gate (fun () ->
            if timers.Count = 0 || comparer.Compare(timers.Min.Time, time) > 0 then
                false
            else
                if comparer.Compare(timers.Min.Time, now) > 0 then
                    now <- timers.Min.Time

                true)

    member _.MoveTo(time: 'T) = lock gate (fun () -> now <- time)

    // One timer at a time, removed before it fires. The callback opens a transaction, and the timer
    // system calls this method again at its start. Thus, each timer fires one time.
    member _.RunTimersTo(time: 'T) =
        let mutable due = takeDue time

        while due.IsSome do
            due.Value.Fire()
            due <- takeDue time

    interface ITimerSystemImplementation<'T> with
        member this.Now = this.Now

        // Nothing waits. The clock moves only in AdvanceTo.
        member _.Start _ = ()

        member _.Stop() =
            lock gate (fun () ->
                isStopped <- true
                timers.Clear())

        member _.SetTimer time callback =
            lock gate (fun () ->
                // A timer after the stop never fires. The contract of the interface asks for this
                // exception.
                if isStopped then
                    raise (ObjectDisposedException(typeof<ManualClock<'T>>.FullName))

                let timer = new ManualTimer<'T>(time, nextSeq, callback, cancel)
                nextSeq <- nextSeq + 1L
                timers.Add timer |> ignore
                timer :> ITimerHandle)

        member this.RunTimersTo time = this.RunTimersTo time

/// <summary>
///     A timer system for tests. Its clock moves only when the test calls <c>AdvanceTo</c>. Thus, a
///     test of code that uses time does not sleep, and its result does not change from one run to the
///     next.
/// </summary>
/// <typeparam name="'T">The type used to express a point in time, such as <c>int</c> or <c>float</c>.</typeparam>
/// <param name="start">The time of the clock at the start.</param>
/// <remarks>
///     Give this object to the code under test as its <c>ITimerSystem</c>. The alarms, <c>Time</c>,
///     and <c>Time.debounce</c> then operate as with a real clock. <c>At</c> takes a cell of
///     <c>'T option</c>, as each F# timer system does.
///
///     The construction installs a hook that runs at the start of each transaction in the process.
///     Dispose of each instance at the end of its test.
/// </remarks>
[<Sealed>]
type ManualTimerSystem<'T when 'T: comparison>(start: 'T) =
    let comparer = LanguagePrimitives.FastGenericComparer<'T>
    let clock = ManualClock<'T>(start)

    // The exceptions that the timer system gave to its handler. AdvanceTo throws them.
    let failures = List<exn>()

    // The handler of the timer system. It must not throw, because it runs in the hook at the start of
    // a transaction. Thus, it keeps the exception for AdvanceTo.
    let fail (e: exn) =
        lock failures (fun () -> failures.Add e)

    let timerSystem = new TimerSystem<'T>(clock, fail) :> ITimerSystem<'T>
    let mutable isDisposed = false

    // One exception comes out as it is, with its stack trace. Two or more come in one exception.
    let throwFailures () =
        let thrown =
            lock failures (fun () ->
                let thrown = failures.ToArray()
                failures.Clear()
                thrown)

        if thrown.Length = 1 then
            ExceptionDispatchInfo.Capture(thrown[0]).Throw()
        elif thrown.Length > 1 then
            raise (AggregateException(thrown))

    /// <summary>A behavior giving the time of the clock.</summary>
    /// <remarks>
    ///     This changes only in <c>AdvanceTo</c>, one time for each alarm on the way and one time at
    ///     the target. An advance to the time that the clock holds gives no update.
    /// </remarks>
    member _.Time = timerSystem.Time

    /// <summary>A stream which fires at the time held in a cell.</summary>
    /// <param name="deadline">The time of the alarm, or <c>None</c> for no alarm.</param>
    /// <returns>A stream that fires the time of the alarm when the clock gets to it.</returns>
    member _.At(deadline: Cell<'T option>) = timerSystem.At deadline

    /// <summary>Moves the clock to <paramref name="time" />, and fires each alarm on the way.</summary>
    /// <param name="time">The time to move to. It must not be before the time of the clock.</param>
    /// <remarks>
    ///     The clock stops at each alarm on the way, in the order of time. Each stop runs a
    ///     transaction of its own, in which <c>Time</c> is the time of the alarm. Thus, an alarm that
    ///     sets the next alarm, as a repeating timer does, fires each time on the way. Then the clock
    ///     moves to <paramref name="time" /> in one more transaction.
    ///
    ///     An exception from a listener goes to the handler of a real timer system. Here, it comes out
    ///     of this method, and the clock stays at the time of the transaction that failed. Thus, a
    ///     failed assertion in a listener fails the test. An exception from a transaction outside this
    ///     method comes out of the next call, before the clock moves. Two or more exceptions come in an
    ///     <c>AggregateException</c>.
    ///
    ///     This method throws <c>ArgumentOutOfRangeException</c> for a time before the time of the
    ///     clock, <c>InvalidOperationException</c> in a transaction, and <c>ObjectDisposedException</c>
    ///     after the disposal.
    /// </remarks>
    member _.AdvanceTo(time: 'T) =
        if isDisposed then
            raise (ObjectDisposedException(typeof<ManualTimerSystem<'T>>.FullName))

        if Transaction.isActive () then
            raise (
                InvalidOperationException("AdvanceTo runs transactions of its own. Call it with no transaction open.")
            )

        if comparer.Compare(time, clock.Now) < 0 then
            raise (
                ArgumentOutOfRangeException(
                    "time",
                    box time,
                    "The time is before the time of the clock, and a clock does not go back."
                )
            )

        throwFailures ()

        // The callback of each timer opens the transaction of its alarm. The timer system reads the
        // clock at the start of that transaction, thus Time is the time of the alarm in it.
        while clock.MoveToFirstDue time do
            clock.RunTimersTo clock.Now
            throwFailures ()

        clock.MoveTo time

        // The timer system reads the clock when a transaction starts.
        Transaction.run ignore
        throwFailures ()

    interface ITimerSystem<'T> with
        member this.Time = this.Time
        member this.At deadline = this.At deadline

    /// <summary>
    ///     Stops the timer system, and removes its hook from the transactions. After this, <c>Time</c>
    ///     does not move, and no alarm fires.
    /// </summary>
    /// <remarks>
    ///     A second disposal does nothing. This drops each exception that <c>AdvanceTo</c> did not
    ///     throw.
    /// </remarks>
    interface IDisposable with
        member _.Dispose() =
            if not isDisposed then
                isDisposed <- true
                timerSystem.Dispose()
