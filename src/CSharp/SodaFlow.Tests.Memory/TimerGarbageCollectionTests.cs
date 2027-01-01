using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow.Functional;
using SodaFlow.Time;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Memory;

/// <summary>
///     A lifetime test over the timer system.
/// </summary>
/// <remarks>
///     <para>
///         TimerSystem.At builds a stream that no caller connects. It makes an
///         alarm sink, listens to the cell it gets, and gives the caller that sink
///         alone. No other code can get to the parts that make the sink fire.
///         Thus, a collection is the event that can break it.
///     </para>
///     <para>
///         The listener that At makes over the cell is weak, and the alarm holds
///         it because At attaches it. The tests measure the two directions of
///         that. The alarm keeps its listener while the caller keeps the alarm,
///         and the cell releases the alarm when the caller drops it. A strong
///         listener gives the first of those and not the second.
///         The graph of the cell then holds a listener. That listener holds an
///         alarm which no code can use.
///     </para>
/// </remarks>
public sealed class TimerGarbageCollectionTests
{
    private readonly ManualImplementation implementation = new();
    private readonly TimerSystem<int> timers;

    public TimerGarbageCollectionTests() =>
        this.timers =
            new TimerSystem<int>(
                implementation: this.implementation,
                handleException: static _ =>
                {
                });

    /// <summary>Disposes the timer system, which removes its transaction hook.</summary>
    [After(HookType.Test)]
    public void Cleanup() => this.timers.Dispose();

    [Test]
    public async Task AnAlarmStillFiresAfterACollectionTakesEverythingButTheStream()
    {
        List<int> @out = [];

        // Keeps what a caller keeps and no more: the stream At returns. No code here can get to
        // the cell, or to the listener that At made over it.
        Stream<int> alarmStream = this.CreateAlarmAndDropTheCell(10);

        using (alarmStream.Listen(@out.Add))
        {
            // This is a test only if an alarm was set. Without this line it also succeeds
            // where At does nothing at all.
            await Assert.That(this.implementation.SetTimerCount)
                .IsEqualTo(1)
                .Because("At should set one timer for the time the cell holds");

            Collect();

            // The negative half: no alarm comes before the clock gets to it.
            Transaction.RunVoid(static () =>
            {
            });

            await Assert.That(@out).IsEmpty().Because("the clock did not get to the alarm yet");

            this.implementation.AdvanceTo(10);

            Transaction.RunVoid(static () =>
            {
            });

            await Assert.That(@out)
                .IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching)
                .Because("the alarm should fire when a collection takes all but the stream");
        }
    }

    [Test]
    public async Task AnAlarmIsCollectedWhenTheCallerDropsItAlthoughItsCellLives()
    {
        // No alarm time, so the clock holds nothing: the only question is what the listener
        // holds. The cell stays reachable from here, as a long-lived sink in a program does.
        CellSink<Maybe<int>> cellSink = Cell.CreateSink<Maybe<int>>(Maybe.None);

        WeakReference alarm = this.CreateAlarmAndDropIt(cellSink);

        Collect();

        await Assert.That(this.implementation.SetTimerCount).IsEqualTo(0);

        await Assert.That(alarm.IsAlive)
            .IsFalse()
            .Because("an alarm the caller dropped should not be held by the cell it reads");

        GC.KeepAlive(cellSink);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference CreateAlarmAndDropIt(Cell<Maybe<int>> cell) =>
        new(Transaction.Run(() => this.timers.At(cell)));

    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the type that the one caller gives.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateAlarmAndDropItOn(TimerSystem<int> timerSystem, Cell<Maybe<int>> cell) =>
        new(Transaction.Run(() => timerSystem.At(cell)));

    // The same with a time in the cell, thus the clock holds a timer of the alarm. Before, the timer
    // held the alarm until its time. Each move of the deadline then set a new timer, thus an alarm
    // whose deadline stays after the time of the clock lived for good.
    [Test]
    public async Task AnAlarmWithATimerIsCollectedWhenTheCallerDropsIt()
    {
        CellSink<Maybe<int>> cellSink = Cell.CreateSink(Maybe.Some(10));

        WeakReference alarm = this.CreateAlarmAndDropIt(cellSink);

        await Assert.That(this.implementation.SetTimerCount).IsEqualTo(1);

        Collect();

        await Assert.That(alarm.IsAlive)
            .IsFalse()
            .Because("a timer of an alarm that the caller dropped should not hold the alarm");

        cellSink.Send(Maybe.Some(20));

        await Assert.That(this.implementation.SetTimerCount)
            .IsEqualTo(1)
            .Because("an alarm that the caller dropped should set no timer for a new deadline");

        GC.KeepAlive(cellSink);
    }

    // The caller drops an alarm whose deadline is far ahead. The sweep after the collection releases the
    // node of the alarm sink, and that release revokes the timer. Before, the implementation held the
    // timer, its callback, and the reference of the alarm until the deadline.
    [Test]
    public async Task TheSweepRevokesTheTimerOfAnAlarmThatTheCallerDropped()
    {
        CellSink<Maybe<int>> cellSink = Cell.CreateSink(Maybe.Some(1_000_000));

        WeakReference alarm = this.CreateAlarmAndDropIt(cellSink);

        await Assert.That(this.implementation.LiveTimerCount).IsEqualTo(1);

        Collect();
        StreamListenerManager.Sweep();

        await Assert.That(alarm.IsAlive).IsFalse();

        // The cleanup thread can take the dead alarm before the sweep above, and release it after. Thus,
        // the check waits for that release, as the tests of GarbageCollectionTests do. A timer that stays
        // makes the check fail.
        SpinWait.SpinUntil(condition: () => this.implementation.LiveTimerCount == 0, timeout: TimeSpan.FromSeconds(10));

        await Assert.That(this.implementation.LiveTimerCount)
            .IsEqualTo(0)
            .Because("the release of a dropped alarm revokes its timer");

        GC.KeepAlive(cellSink);
    }

    // The release of a dropped alarm runs on the cleanup thread, where no caller waits. Thus, a cancel of
    // the implementation that throws there goes to the handler of the timer system.
    [Test]
    public async Task ACancelThatThrowsAtTheReleaseOfADroppedAlarmGoesToTheHandler()
    {
        InvalidOperationException failure = new("The cancel failed.");
        ManualImplementation implementation = new() { CancelFailure = failure };
        ConcurrentQueue<Exception> handled = new();

        using TimerSystem<int> timerSystem = new(implementation: implementation, handleException: handled.Enqueue);

        CellSink<Maybe<int>> cellSink = Cell.CreateSink(Maybe.Some(1_000_000));

        WeakReference alarm = CreateAlarmAndDropItOn(timerSystem: timerSystem, cell: cellSink);

        Collect();
        StreamListenerManager.Sweep();

        // The cleanup thread can release the dead alarm after the sweep above. See the test above.
        SpinWait.SpinUntil(condition: () => !handled.IsEmpty, timeout: TimeSpan.FromSeconds(10));

        await Assert.That(alarm.IsAlive).IsFalse();
        await Assert.That(handled.Count).IsEqualTo(1);
        await Assert.That(handled.TryPeek(out Exception? first) ? first : null).IsSameReferenceAs(failure);

        // The failure stops only that release. An alarm of the same timer system fires after it.
        List<int> fired = [];

        using IListener listener = timerSystem.At(Cell.Constant(Maybe.Some(10))).Listen(fired.Add);

        implementation.AdvanceTo(10);

        Transaction.RunVoid(static () =>
        {
        });

        await Assert.That(fired).IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching);
        await Assert.That(handled.Count).IsEqualTo(1);

        GC.KeepAlive(cellSink);
    }

    // The same for a debounce, whose stream set a timer before the caller dropped it.
    [Test]
    public async Task TheSweepRevokesTheTimerOfADebounceThatTheCallerDropped()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        WeakReference debounced = CreateDebounceAndDropIt(stream: streamSink, timers: this.timers);

        streamSink.Send(1);

        await Assert.That(this.implementation.LiveTimerCount).IsEqualTo(1);

        Collect();
        StreamListenerManager.Sweep();

        await Assert.That(debounced.IsAlive).IsFalse();

        // The cleanup thread can take the dead alarm before the sweep above, and release it after. Thus,
        // the check waits for that release, as the tests of GarbageCollectionTests do. A timer that stays
        // makes the check fail.
        SpinWait.SpinUntil(condition: () => this.implementation.LiveTimerCount == 0, timeout: TimeSpan.FromSeconds(10));

        await Assert.That(this.implementation.LiveTimerCount)
            .IsEqualTo(0)
            .Because("the release of a dropped debounce revokes its timer");

        GC.KeepAlive(streamSink);
    }

    // An alarm that the caller keeps keeps its timer through the sweep.
    [Test]
    public async Task TheSweepKeepsTheTimerOfAnAlarmThatTheCallerKeeps()
    {
        List<int> fired = [];
        Stream<int> alarmStream = this.CreateAlarmAndDropTheCell(10);

        using IListener listener = alarmStream.Listen(fired.Add);

        Collect();
        StreamListenerManager.Sweep();

        await Assert.That(this.implementation.LiveTimerCount).IsEqualTo(1);

        this.GoTo(10);

        await Assert.That(fired).IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching);
    }

    // A debounce whose stream fires before each quiet time ends moves its deadline at each firing.
    // Before, the timer of the deadline held the alarm, and the alarm held the graph that moves the
    // deadline. Thus, a debounce that the caller dropped set a timer at each firing for good.
    [Test]
    public async Task ADebounceIsCollectedWhenTheCallerDropsItAlthoughItsStreamDoesNotGoQuiet()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        WeakReference debounced = CreateDebounceAndDropIt(stream: streamSink, timers: this.timers);

        streamSink.Send(1);

        await Assert.That(this.implementation.SetTimerCount).IsEqualTo(1);

        Collect();

        await Assert.That(debounced.IsAlive).IsFalse();

        this.implementation.AdvanceTo(5);
        streamSink.Send(2);

        await Assert.That(this.implementation.SetTimerCount)
            .IsEqualTo(1)
            .Because("a debounce that the caller dropped should set no timer when its stream fires");

        GC.KeepAlive(streamSink);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateDebounceAndDropIt(Stream<int> stream, ITimerSystem<int> timers) =>
        new(Transaction.Run(() => stream.Debounce(timers: timers, deadline: static now => now + 10)));

    // A wait on an alarm gives the caller nothing to hold. The timer that the clock holds can fire the
    // alarm, thus that timer must hold the wait. Before, a collection took the wait, and the task did
    // not complete.
    [Test]
    public async Task AWaitOnAnAlarmLivesWhileItsTimerIsSet()
    {
        Task<int> next = this.WaitOnAnAlarmAndDropTheCell(10);

        await Assert.That(this.implementation.SetTimerCount).IsEqualTo(1);

        Collect();
        this.GoTo(10);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("the timer of an alarm should hold a wait on that alarm");

        await Assert.That(await next).IsEqualTo(10);
    }

    // The cell has no time yet, thus no timer holds the wait. The sink of the cell can give a time,
    // thus the sink holds it.
    [Test]
    public async Task AWaitOnAnAlarmLivesWhileItsCellCanGiveATime()
    {
        CellSink<Maybe<int>> cellSink = Cell.CreateSink<Maybe<int>>(Maybe.None);
        Task<int> next = this.WaitOnAnAlarm(cellSink);

        Collect();
        cellSink.Send(Maybe.Some(10));
        Collect();
        this.GoTo(10);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("the sink of the deadline should hold a wait on the alarm");

        await Assert.That(await next).IsEqualTo(10);

        GC.KeepAlive(cellSink);
    }

    [Test]
    public async Task AWaitOnADebounceLivesBeforeAndAfterItsStreamFires()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Task<int> next = WaitOnADebounce(stream: streamSink, timers: this.timers);

        // No timer is set here. The stream can fire, thus the stream holds the wait.
        Collect();
        streamSink.Send(1);

        await Assert.That(this.implementation.SetTimerCount).IsEqualTo(1);

        Collect();
        this.GoTo(10);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("the stream and the timer of a debounce should hold a wait on it");

        await Assert.That(await next).IsEqualTo(1);

        GC.KeepAlive(streamSink);
    }

    // The timer holds the waits and not the alarm. Thus, a wait that ends releases the alarm, also
    // while the timer is set and the cell lives.
    [Test]
    public async Task ACanceledWaitOnAnAlarmReleasesTheAlarm()
    {
        CellSink<Maybe<int>> cellSink = Cell.CreateSink(Maybe.Some(10));

        WeakReference alarm = this.WaitOnAnAlarmAndCancel(cellSink);

        await Assert.That(this.implementation.SetTimerCount).IsEqualTo(1);

        // The registration of the token goes on the thread pool, after the cancellation.
        await Assert.That(await GarbageCollectionTests.IsCollectedSoon(alarm))
            .IsTrue()
            .Because("a wait that ended should not hold the alarm");

        GC.KeepAlive(cellSink);
    }

    // Nothing can fire this alarm: its cell has no time, and no code can send to the cell.
    [Test]
    public async Task AWaitOnAnAlarmGoesWhenNothingCanFireTheAlarm()
    {
        WeakReference alarm = this.WaitOnAnAlarmThatNothingCanFire();

        Collect();

        await Assert.That(alarm.IsAlive).IsFalse();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private Task<int> WaitOnAnAlarmAndDropTheCell(int time) => this.WaitOnAnAlarm(Cell.Constant(Maybe.Some(time)));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private Task<int> WaitOnAnAlarm(Cell<Maybe<int>> cell) => this.timers.At(cell).ListenOnceAsync();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> WaitOnADebounce(Stream<int> stream, ITimerSystem<int> timers) =>
        stream.Debounce(timers: timers, deadline: static now => now + 10).ListenOnceAsync();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference WaitOnAnAlarmAndCancel(Cell<Maybe<int>> cell)
    {
        using CancellationTokenSource cts = new();
        Stream<int> alarmStream = this.timers.At(cell);
        _ = alarmStream.ListenOnceAsync(cts.Token);
        cts.Cancel();

        return new WeakReference(alarmStream);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference WaitOnAnAlarmThatNothingCanFire()
    {
        Stream<int> alarmStream = this.timers.At(Cell.CreateSink<Maybe<int>>(Maybe.None));
        _ = alarmStream.ListenOnceAsync();

        return new WeakReference(alarmStream);
    }

    // The clock gets to the time, and the start of a transaction sends each alarm that is due.
    private void GoTo(int time)
    {
        this.implementation.AdvanceTo(time);

        Transaction.RunVoid(static () =>
        {
        });
    }

    [Test]
    public async Task AnAlarmStillFollowsItsCellAfterACollection()
    {
        CellSink<Maybe<int>> cellSink = Cell.CreateSink<Maybe<int>>(Maybe.None);
        List<int> @out = [];

        Stream<int> alarmStream = Transaction.Run(() => this.timers.At(cellSink));

        using (alarmStream.Listen(@out.Add))
        {
            // No code but At holds the listener it made. The alarm holds it, because At
            // attaches it, and the caller holds the alarm. Remove the attached listener and this
            // collection ends the alarm with no message.
            Collect();

            Transaction.RunVoid(() => cellSink.Send(Maybe.Some(10)));

            await Assert.That(this.implementation.SetTimerCount)
                .IsEqualTo(1)
                .Because("the alarm should still read its cell after a collection");

            this.implementation.AdvanceTo(10);

            Transaction.RunVoid(static () =>
            {
            });

            await Assert.That(@out)
                .IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching)
                .Because("the timer the cell set after the collection should fire");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private Stream<int> CreateAlarmAndDropTheCell(int time)
    {
        Cell<Maybe<int>> cell = Cell.Constant(Maybe.Some(time));
        return Transaction.Run(() => this.timers.At(cell));
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    // A clock the test moves by hand, so an alarm is a step and not a wait. The other test over
    // the timer system runs on the system clock and waits for milliseconds. A collection cannot
    // mix with that, because this measures what a reference holds at one moment.
    private sealed class ManualImplementation : ITimerSystemImplementation<int>
    {
        private readonly List<ManualTimer> timers = [];

        public int SetTimerCount { get; private set; }

        // The timers that the implementation holds and that no cancel stopped.
        public int LiveTimerCount => this.timers.Count(static timer => !timer.Canceled);

        // The exception that each cancel throws after it stops its timer, or null for a cancel that does not throw.
        public Exception? CancelFailure { get; init; }

        public int Now { get; private set; }

        public void Start(Action<Exception> handleException)
        {
        }

        public void Stop()
        {
        }

        public ITimerHandle SetTimer(int time, Action callback)
        {
            this.SetTimerCount++;
            ManualTimer timer = new(owner: this, time: time, callback: callback);
            this.timers.Add(timer);
            return timer;
        }

        public void RunTimersTo(int now)
        {
            // A copy, because a function that runs here can set a timer of its own.
            ManualTimer[] due = [.. this.timers.Where(timer => !timer.Canceled && timer.Time <= now)];

            foreach (ManualTimer timer in due)
            {
                this.timers.Remove(timer);
                timer.Fire();
            }
        }

        public void AdvanceTo(int now) => this.Now = now;

        private sealed class ManualTimer(ManualImplementation owner, int time, Action callback) : ITimerHandle
        {
            // ReSharper disable once ReplaceWithPrimaryConstructorParameter - The same, for owner.
            private readonly ManualImplementation owner = owner;

            // ReSharper disable once ReplaceWithPrimaryConstructorParameter - This field is needed
            // so callback is not captured into a mutable variable.
            private readonly Action callback = callback;

            public int Time { get; } = time;

            public bool Canceled { get; private set; }

            public void Cancel()
            {
                this.Canceled = true;

                if (this.owner.CancelFailure is { } failure)
                {
                    throw failure;
                }
            }

            public void Dispose() => this.Cancel();

            public void Fire() => this.callback();
        }
    }
}
