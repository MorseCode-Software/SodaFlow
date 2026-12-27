using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow.Time;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

/// <summary>
///     Debounce, on a clock that each test moves by hand. A test of a wait on the
///     true clock measures the machine and not the graph.
/// </summary>
public sealed class DebounceTests
{
    private readonly ManualClock clock = new();

    /// <summary>Disposes the timer system of the clock, which removes its transaction hook.</summary>
    [After(HookType.Test)]
    public void Cleanup() => this.clock.Dispose();

    [Test]
    public async Task ASequenceOfFiringsWithNoSpaceGivesTheLastValueOneTime()
    {
        ManualClock clock = this.clock;
        StreamSink<string> keysStreamSink = Stream.CreateSink<string>();
        List<string> seen = [];

        IListener listener =
            Transaction.Run(() => Debounced(keysStream: keysStreamSink, clock: clock).Listen(seen.Add));

        keysStreamSink.Send("a");
        clock.AdvanceTo(3);
        keysStreamSink.Send("ab");
        clock.AdvanceTo(6);
        keysStreamSink.Send("abc");

        await Assert.That(seen).IsEmpty().Because("each firing moves the alarm out");

        // The last firing was at 6, thus the alarm is at 16.
        clock.AdvanceTo(16);

        await Assert.That(seen)
            .IsEquivalentTo(expected: ["abc"], ordering: CollectionOrdering.Matching)
            .Because("the last value fires one time, after the quiet");

        listener.Dispose();
    }

    [Test]
    public async Task TheAlarmDoesNotFireASecondTime()
    {
        ManualClock clock = this.clock;
        StreamSink<string> keysStreamSink = Stream.CreateSink<string>();
        List<string> seen = [];

        IListener listener =
            Transaction.Run(() => Debounced(keysStream: keysStreamSink, clock: clock).Listen(seen.Add));

        keysStreamSink.Send("a");
        clock.AdvanceTo(10);

        await Assert.That(seen.Count).IsEqualTo(1);

        // The alarm clears its own deadline. Also, the timer system sets a timer at each change of
        // the deadline, thus a deadline that stays gives one alarm and not two.
        clock.AdvanceTo(1000);

        await Assert.That(seen)
            .IsEquivalentTo(expected: ["a"], ordering: CollectionOrdering.Matching)
            .Because("an alarm that fired holds no deadline");

        listener.Dispose();
    }

    [Test]
    public async Task AFiringAfterTheQuietArmsTheAlarmAgain()
    {
        ManualClock clock = this.clock;
        StreamSink<string> keysStreamSink = Stream.CreateSink<string>();
        List<string> seen = [];

        IListener listener =
            Transaction.Run(() => Debounced(keysStream: keysStreamSink, clock: clock).Listen(seen.Add));

        keysStreamSink.Send("a");
        clock.AdvanceTo(10);

        keysStreamSink.Send("b");
        clock.AdvanceTo(20);

        await Assert.That(seen)
            .IsEquivalentTo(expected: ["a", "b"], ordering: CollectionOrdering.Matching)
            .Because("the debounce works again after it fired");

        listener.Dispose();
    }

    // A failure discards the sends of a transaction, and not the graph that it made. Thus, the
    // debounce and its listener stay, and a firing after the failure arms the alarm.
    [Test]
    public async Task ADebounceThatAFailedTransactionMadeArmsItsAlarm()
    {
        ManualClock clock = this.clock;
        StreamSink<string> keysStreamSink = Stream.CreateSink<string>();
        List<string> seen = [];
        List<IListener> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(Debounced(keysStream: keysStreamSink, clock: clock).Listen(seen.Add));
                    throw new FormatException("body");
                }))
            .ThrowsExactly<FormatException>()
            .WithMessage("body");

        keysStreamSink.Send("a");
        clock.AdvanceTo(10);

        await Assert.That(seen)
            .IsEquivalentTo(expected: ["a"], ordering: CollectionOrdering.Matching)
            .Because("the debounce that the failed transaction made stays in the graph");

        made[0].Dispose();
    }

    [Test]
    public async Task ASpaceBelowTheQuietTimeGivesOneValueAndNotTwo()
    {
        ManualClock clock = this.clock;
        StreamSink<string> keysStreamSink = Stream.CreateSink<string>();
        List<string> seen = [];

        IListener listener =
            Transaction.Run(() => Debounced(keysStream: keysStreamSink, clock: clock).Listen(seen.Add));

        keysStreamSink.Send("a");

        // A step of the clock with no firing, and below the quiet time. The alarm is at 10, thus
        // this step comes to no alarm.
        clock.AdvanceTo(9);
        await Assert.That(seen).IsEmpty();

        // This firing moves the alarm from 10 to 19.
        keysStreamSink.Send("b");
        clock.AdvanceTo(10);

        await Assert.That(seen).IsEmpty().Because("the firing at 9 moved the alarm from 10 to 19");

        clock.AdvanceTo(19);

        await Assert.That(seen)
            .IsEquivalentTo(expected: ["b"], ordering: CollectionOrdering.Matching)
            .Because("the value of the last firing fires, and the value before it never fires");

        listener.Dispose();
    }

    // The same, where the timer of 10 fires while the transaction of the firing at 9 is open. The
    // thread of a clock can do this. That firing moved the alarm to 19 before 10. Before, the alarm
    // of 10 fired, and the debounce gave its value at 10.
    [Test]
    public async Task ATimerThatFiresInTheTransactionOfAFiringGivesNoValueBeforeTheQuietTime()
    {
        ManualClock clock = this.clock;
        StreamSink<string> keysStreamSink = Stream.CreateSink<string>();
        List<string> seen = [];

        IListener listener =
            Transaction.Run(() =>
                Debounced(keysStream: keysStreamSink, clock: clock)
                    .Snapshot(behavior: clock.Timers.Time, f: static (value, time) => $"{value}@{time}")
                    .Listen(seen.Add));

        keysStreamSink.Send("a");
        clock.MoveTo(9);

        Transaction.RunVoid(() =>
        {
            keysStreamSink.Send("b");
            clock.MoveTo(10);
            clock.RunTimersTo(10);
        });

        clock.AdvanceTo(10);

        await Assert.That(seen).IsEmpty().Because("the firing at 9 moved the alarm from 10 to 19");

        clock.AdvanceTo(19);

        await Assert.That(seen)
            .IsEquivalentTo(expected: ["b@19"], ordering: CollectionOrdering.Matching)
            .Because("the value of the last firing fires one time, after the quiet");

        listener.Dispose();
    }

    [Test]
    public async Task TheResultIsNotInTheTransactionOfAFiring()
    {
        ManualClock clock = this.clock;
        StreamSink<string> keysStreamSink = Stream.CreateSink<string>();
        List<string> seen = [];

        Stream<string> debouncedStream = Transaction.Run(() => Debounced(keysStream: keysStreamSink, clock: clock));

        // A listener that reads the source in the transaction of the result. A result in the
        // transaction of a firing reads the value of that same firing.
        Cell<string> lastKeyCell = Transaction.Run(() => keysStreamSink.Hold(string.Empty));

        IListener listener =
            Transaction.Run(() =>
                debouncedStream
                    .Snapshot(cell: lastKeyCell, f: static (value, held) => value + " after " + held)
                    .Listen(seen.Add));

        keysStreamSink.Send("a");
        clock.AdvanceTo(10);

        await Assert.That(seen)
            .IsEquivalentTo(expected: ["a after a"], ordering: CollectionOrdering.Matching)
            .Because("the cell of the source has the value of the firing before the alarm fires");

        listener.Dispose();
    }

    [Test]
    public async Task AFiringInTheTransactionOfTheAlarmArmsTheAlarmAgain()
    {
        ManualClock clock = this.clock;
        StreamSink<string> keysStreamSink = Stream.CreateSink<string>();
        List<string> seen = [];

        // The source of the debounce is the sink of this test and an echo of the result. Thus, the
        // value "a" that the alarm sends makes a firing of "b" in the transaction of that alarm.
        // That transaction is the one position where the two sides of the deadline are together.
        Stream<string> debouncedStream =
            Transaction.Run(() =>
                Stream.Loop<string>()
                    .WithCaptures(source =>
                    {
                        Stream<string> resultStream =
                            source.AsStream()
                                .Debounce(timers: clock.Timers, deadline: static now => now + 10);

                        Stream<string> echoStream = resultStream.Filter(static value => value == "a").MapTo("b");

                        return (Stream: keysStreamSink.OrElse(echoStream), Captures: resultStream);
                    })
                    .Captures);

        IListener listener = Transaction.Run(() => debouncedStream.Listen(seen.Add));

        keysStreamSink.Send("a");
        clock.AdvanceTo(10);

        await Assert.That(seen)
            .IsEquivalentTo(expected: ["a"], ordering: CollectionOrdering.Matching)
            .Because("the first value fires after its quiet time");

        // The echo of "a" armed the alarm again, at 10 + 10. A deadline that the alarm cleared in
        // that same transaction loses "b", because nothing arms it after that.
        clock.AdvanceTo(20);

        await Assert.That(seen)
            .IsEquivalentTo(expected: ["a", "b"], ordering: CollectionOrdering.Matching)
            .Because("a firing that shares the transaction of the alarm arms the alarm again");

        listener.Dispose();
    }

    // A quiet time of a TimeSpan, on a clock of DateTime that the test moves. The transaction hook fires
    // each due timer on the thread of the transaction, thus each step is deterministic.
    [Test]
    public async Task AQuietTimeOfATimeSpanFiresTheLastValueAfterThatTime()
    {
        DateTime start = new(year: 2026, month: 1, day: 1, hour: 0, minute: 0, second: 0, kind: DateTimeKind.Utc);

        // An array, thus the lambda captures a reference that does not change.
        long[] ticks = [start.Ticks];

        using SystemClockTimerSystem timers =
            new(
                now: () => new DateTime(ticks: Interlocked.Read(ref ticks[0]), kind: DateTimeKind.Utc),
                handleException: static _ =>
                {
                });

        StreamSink<string> keysStreamSink = Stream.CreateSink<string>();
        List<string> seen = [];

        using IListener listener =
            Transaction.Run(() => keysStreamSink.Debounce(timers: timers, quietTime: TimeSpan.FromMilliseconds(300))
                .Listen(seen.Add));

        keysStreamSink.Send("a");
        MoveTo(200);
        keysStreamSink.Send("ab");
        MoveTo(400);

        List<string> seenBeforeTheQuietTime = [.. seen];

        MoveTo(500);

        await Assert.That(seenBeforeTheQuietTime).IsEmpty().Because("the second firing moved the alarm to 500 ms");
        await Assert.That(seen).IsEquivalentTo(expected: ["ab"], ordering: CollectionOrdering.Matching);

        return;

        void MoveTo(int milliseconds)
        {
            Interlocked.Exchange(location1: ref ticks[0], value: start.AddMilliseconds(milliseconds).Ticks);

            Transaction.RunVoid(static () =>
            {
            });
        }
    }

    [Test]
    public async Task AQuietTimeInSecondsFiresTheLastValueAfterThatTime()
    {
        HandSeconds implementation = new();

        using TimerSystem<double> timers =
            new(
                implementation: implementation,
                handleException: static _ =>
                {
                });

        StreamSink<string> keysStreamSink = Stream.CreateSink<string>();
        List<string> seen = [];

        using IListener listener =
            Transaction.Run(() => keysStreamSink.Debounce(timers: timers, seconds: 0.3).Listen(seen.Add));

        keysStreamSink.Send("a");
        MoveTo(0.2);
        keysStreamSink.Send("ab");
        MoveTo(0.4);

        List<string> seenBeforeTheQuietTime = [.. seen];

        MoveTo(0.5);

        await Assert.That(seenBeforeTheQuietTime).IsEmpty().Because("the second firing moved the alarm to 0.5 s");
        await Assert.That(seen).IsEquivalentTo(expected: ["ab"], ordering: CollectionOrdering.Matching);

        return;

        void MoveTo(double seconds)
        {
            implementation.MoveTo(seconds);

            Transaction.RunVoid(static () =>
            {
            });
        }
    }

    [Test]
    public async Task ANegativeQuietTimeIsRefused()
    {
        StreamSink<string> keysStreamSink = Stream.CreateSink<string>();

        using SystemClockTimerSystem dateTimeTimers =
            new(static _ =>
            {
            });

        using SecondsTimerSystem secondsTimers =
            new(static _ =>
            {
            });

        // Copies, thus the lambdas do not capture the variables that the using statements dispose.
        ITimerSystem<DateTime> dateTimeSystem = dateTimeTimers;
        ITimerSystem<double> secondsSystem = secondsTimers;

        ArgumentOutOfRangeException? timeSpan =
            await Assert.That(() => keysStreamSink.Debounce(timers: dateTimeSystem, quietTime: TimeSpan.FromTicks(-1)))
                .ThrowsExactly<ArgumentOutOfRangeException>();

        await Assert.That(timeSpan?.ParamName).IsEqualTo("quietTime");

        foreach (double seconds in new[] { -0.1, double.NaN, double.PositiveInfinity })
        {
            ArgumentOutOfRangeException? refused =
                await Assert.That(() => keysStreamSink.Debounce(timers: secondsSystem, seconds: seconds))
                    .ThrowsExactly<ArgumentOutOfRangeException>();

            await Assert.That(refused?.ParamName).IsEqualTo("seconds");
        }
    }

    private static Stream<string> Debounced(Stream<string> keysStream, ManualClock clock) =>
        keysStream.Debounce(timers: clock.Timers, deadline: static now => now + 10);

    /// <summary>A clock in seconds that a test moves.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this test clock is.
    private sealed class HandSeconds : TimerSystemImplementationBase<double>
    {
        private long bits;

        public override double Now => BitConverter.Int64BitsToDouble(Interlocked.Read(ref this.bits));

        internal void MoveTo(double seconds) =>
            Interlocked.Exchange(location1: ref this.bits, value: BitConverter.DoubleToInt64Bits(seconds));

        protected override TimeSpan SubtractTimes(double first, double second) =>
            TimeSpan.FromSeconds(first - second);
    }

    /// <summary>A clock that a test moves, with the timer system over it.</summary>
    // Disposable, so that a test removes its timer system's transaction hook at its end.
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class ManualClock : IDisposable
    {
        private readonly Implementation implementation;

        internal ManualClock()
        {
            this.implementation = new Implementation();

            this.Timers =
                new TimerSystem<int>(
                    implementation: this.implementation,
                    handleException: static _ =>
                    {
                    });
        }

        internal TimerSystem<int> Timers { get; }

        public void Dispose() => this.Timers.Dispose();

        /// <summary>
        ///     Moves the clock, and opens a transaction. The timer system reads the clock
        ///     at the start of a transaction, thus a step with no transaction sends no
        ///     alarm.
        /// </summary>
        internal void AdvanceTo(int now)
        {
            this.implementation.AdvanceTo(now);

            Transaction.RunVoid(static () =>
            {
            });
        }

        /// <summary>Moves the clock, and opens no transaction.</summary>
        internal void MoveTo(int now) => this.implementation.AdvanceTo(now);

        /// <summary>
        ///     Fires the due timers on the calling thread, as the thread of a clock
        ///     does.
        /// </summary>
        internal void RunTimersTo(int now) => this.implementation.RunTimersTo(now);

        private sealed class Implementation : ITimerSystemImplementation<int>
        {
            private readonly List<ManualTimer> timers = [];

            public int Now { get; private set; }

            public void Start(Action<Exception> handleException)
            {
            }

            public void Stop()
            {
            }

            public ITimerHandle SetTimer(int time, Action callback)
            {
                ManualTimer timer = new(time: time, callback: callback);
                this.timers.Add(timer);

                return timer;
            }

            public void RunTimersTo(int now)
            {
                // A copy, because a callback here can set a timer of its own.
                ManualTimer[] due = [.. this.timers.Where(timer => !timer.Canceled && timer.Time <= now)];

                foreach (ManualTimer timer in due)
                {
                    this.timers.Remove(timer);
                    timer.Fire();
                }
            }

            internal void AdvanceTo(int now) => this.Now = now;

            private sealed class ManualTimer(int time, Action callback) : ITimerHandle
            {
                // ReSharper disable once ReplaceWithPrimaryConstructorParameter - This field is needed
                // so callback is not captured into a mutable variable.
                private readonly Action callback = callback;

                public int Time { get; } = time;

                public bool Canceled { get; private set; }

                public void Cancel() => this.Canceled = true;

                public void Dispose() => this.Canceled = true;

                internal void Fire() => this.callback();
            }
        }
    }
}
