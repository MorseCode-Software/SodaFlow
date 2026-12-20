using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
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
            ManualTimer timer = new(time: time, callback: callback);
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

        private sealed class ManualTimer(int time, Action callback) : ITimerHandle
        {
            // ReSharper disable once ReplaceWithPrimaryConstructorParameter - This field is needed
            // so callback is not captured into a mutable variable.
            private readonly Action callback = callback;

            public int Time { get; } = time;

            public bool Canceled { get; private set; }

            public void Cancel() => this.Canceled = true;

            public void Dispose() => this.Cancel();

            public void Fire() => this.callback();
        }
    }
}
