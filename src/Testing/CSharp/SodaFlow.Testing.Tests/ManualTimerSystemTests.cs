using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Testing.Tests;

public sealed class ManualTimerSystemTests
{
    // The times of the ticks of the repeating timer of the Time page, with a period of 5, up to 60.
    private static readonly (double Tick, double Time)[] TwelveTicks = [.. Ticks()];

    // The repeating timer of the Time page gives one tick for each period, also in one advance.
    [Test]
    public async Task OneAdvanceGivesEachTickOfARepeatingTimerAtItsOwnTime()
    {
        using ManualTimerSystem<double> timers = new(start: 0);
        using Recording<(double Tick, double Time)> ticks = TicksWithTime(timers).Record();

        timers.AdvanceTo(60);

        await Assert.That(ticks).IsEquivalentTo(expected: TwelveTicks, ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task StepsOfTheTimerPeriodGiveEachTick()
    {
        using ManualTimerSystem<double> timers = new(start: 0);
        using Recording<(double Tick, double Time)> ticks = TicksWithTime(timers).Record();

        for (double time = 5; time <= 60; time += 5)
        {
            timers.AdvanceTo(time);
        }

        await Assert.That(ticks).IsEquivalentTo(expected: TwelveTicks, ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task StepsOfAnotherLengthGiveEachTick()
    {
        using ManualTimerSystem<double> timers = new(start: 0);
        using Recording<(double Tick, double Time)> ticks = TicksWithTime(timers).Record();

        for (double time = 7; time < 60; time += 7)
        {
            timers.AdvanceTo(time);
        }

        timers.AdvanceTo(60);

        await Assert.That(ticks).IsEquivalentTo(expected: TwelveTicks, ordering: CollectionOrdering.Matching);
    }

    // The later alarm is set first. Thus, the order of the alarms is the order of their times.
    [Test]
    public async Task TwoAlarmsOnTheWayComeInTheOrderOfTime()
    {
        using ManualTimerSystem<int> timers = new(start: 0);
        Stream<string> laterStream = timers.At(Cell.Constant(Maybe.Some(8))).Map(static t => $"later {t}");
        Stream<string> earlierStream = timers.At(Cell.Constant(Maybe.Some(3))).Map(static t => $"earlier {t}");

        using Recording<(string Alarm, int Time)> alarms =
            laterStream.OrElse(earlierStream).Snapshot(behavior: timers.Time, f: static (a, t) => (a, t)).Record();

        timers.AdvanceTo(10);

        await Assert.That(alarms)
            .IsEquivalentTo(expected: [("earlier 3", 3), ("later 8", 8)], ordering: CollectionOrdering.Matching);
    }

    // The alarm at 5 sets the alarm at 10, which comes before the alarm at 12. A clock that went to
    // the alarm at 12 first gave 10 after 12, and at the time 12.
    [Test]
    public async Task AnAlarmThatAnAlarmSetsOnTheWayComesInTheOrderOfTime()
    {
        using ManualTimerSystem<double> timers = new(start: 0);
        Stream<string> ticksStream = RepeatingTimer(timers).Map(static t => $"tick {t}");
        Stream<string> alarmStream = timers.At(Cell.Constant(Maybe.Some(12.0))).Map(static t => $"alarm {t}");

        using Recording<(string Alarm, double Time)> alarms =
            ticksStream.OrElse(alarmStream).Snapshot(behavior: timers.Time, f: static (a, t) => (a, t)).Record();

        timers.AdvanceTo(20);

        await Assert.That(alarms)
            .IsEquivalentTo(
                expected: [("tick 5", 5.0), ("tick 10", 10.0), ("alarm 12", 12.0), ("tick 15", 15.0), ("tick 20", 20.0)],
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ACanceledAlarmDoesNotFire()
    {
        using ManualTimerSystem<int> timers = new(start: 0);
        CellSink<Maybe<int>> deadlineCellSink = CellSink.Create(Maybe.Some(5));
        using Recording<int> alarms = timers.At(deadlineCellSink).Record();

        deadlineCellSink.Send(Maybe<int>.None);
        timers.AdvanceTo(10);

        await Assert.That(alarms).IsEmpty();
    }

    [Test]
    public async Task DebounceFiresTheLastValueAfterTheQuietTime()
    {
        using ManualTimerSystem<int> timers = new(start: 0);
        StreamSink<string> keysStreamSink = StreamSink.Create<string>();

        using Recording<string> searches =
            keysStreamSink.Debounce(timers: timers, deadline: static now => now + 10).Record();

        keysStreamSink.Send("a");
        timers.AdvanceTo(5);
        keysStreamSink.Send("ab");
        timers.AdvanceTo(14);

        await Assert.That(searches).IsEmpty();

        timers.AdvanceTo(15);

        await Assert.That(searches.TakeAll()).IsEquivalentTo(expected: ["ab"], ordering: CollectionOrdering.Matching);

        timers.AdvanceTo(100);

        await Assert.That(searches).IsEmpty();
    }

    [Test]
    public async Task OneAdvanceGivesOneUpdateOfTime()
    {
        using ManualTimerSystem<int> timers = new(start: 0);
        using Recording<int> updates = Operational.Updates(timers.Time).Record();

        timers.AdvanceTo(6);

        await Assert.That(updates.TakeAll()).IsEquivalentTo(expected: [6], ordering: CollectionOrdering.Matching);
        await Assert.That(timers.Time.Sample()).IsEqualTo(6);
    }

    [Test]
    public async Task AnAdvanceToTheSameTimeGivesNoUpdateOfTime()
    {
        using ManualTimerSystem<int> timers = new(start: 0);
        timers.AdvanceTo(6);
        using Recording<int> updates = Operational.Updates(timers.Time).Record();

        timers.AdvanceTo(6);

        await Assert.That(updates).IsEmpty();
    }

    // Time moves to each alarm on the way, and then to the target.
    [Test]
    public async Task TimeUpdatesAtEachAlarmOnTheWayAndAtTheTarget()
    {
        using ManualTimerSystem<int> timers = new(start: 0);
        using Recording<int> alarms = timers.At(Cell.Constant(Maybe.Some(4))).Record();
        using Recording<int> updates = Operational.Updates(timers.Time).Record();

        timers.AdvanceTo(9);

        await Assert.That(alarms).IsEquivalentTo(expected: [4], ordering: CollectionOrdering.Matching);
        await Assert.That(updates).IsEquivalentTo(expected: [4, 9], ordering: CollectionOrdering.Matching);
    }

    // A real timer system gives the exception to its handler. Here, the test gets it, and the clock
    // stays at the time of the alarm.
    [Test]
    public async Task AThrowOfAListenerOfAnAlarmComesOutOfAdvanceTo()
    {
        using ManualTimerSystem<int> timers = new(start: 0);

        using IListener listener =
            timers.At(Cell.Constant(Maybe.Some(5)))
                .Listen(static _ => throw new FormatException("The listener of the alarm failed."));

        // ReSharper disable once AccessToDisposedClosure - The assertion runs the lambda before the disposal.
        await Assert.That(() => timers.AdvanceTo(10))
            .ThrowsExactly<FormatException>()
            .WithMessage("The listener of the alarm failed.");

        await Assert.That(timers.Time.Sample()).IsEqualTo(5);

        timers.AdvanceTo(10);

        await Assert.That(timers.Time.Sample()).IsEqualTo(10);
    }

    [Test]
    public async Task AThrowOfAListenerOfTimeComesOutOfAdvanceTo()
    {
        using ManualTimerSystem<int> timers = new(start: 0);

        using IListener listener =
            Operational.Updates(timers.Time).Listen(static _ => throw new FormatException("The listener of Time failed."));

        // ReSharper disable once AccessToDisposedClosure - The assertion runs the lambda before the disposal.
        await Assert.That(() => timers.AdvanceTo(10))
            .ThrowsExactly<FormatException>()
            .WithMessage("The listener of Time failed.");
    }

    [Test]
    public async Task AdvanceToThrowsInATransaction()
    {
        using ManualTimerSystem<int> timers = new(start: 0);

        // ReSharper disable once AccessToDisposedClosure - The assertion runs the lambda before the disposal.
        await Assert.That(() => Transaction.RunVoid(() => timers.AdvanceTo(5)))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(timers.Time.Sample()).IsEqualTo(0);
    }

    [Test]
    public async Task AdvanceToThrowsForATimeInThePast()
    {
        using ManualTimerSystem<int> timers = new(start: 10);

        ArgumentOutOfRangeException? e =
            // ReSharper disable once AccessToDisposedClosure - The assertion runs the lambda before the disposal.
            await Assert.That(() => timers.AdvanceTo(9)).ThrowsExactly<ArgumentOutOfRangeException>();

        await Assert.That(e?.ParamName).IsEqualTo("time");
        await Assert.That(timers.Time.Sample()).IsEqualTo(10);
    }

    [Test]
    public async Task AfterTheDisposalAdvanceToThrowsAndAtRefusesANewAlarm()
    {
        ManualTimerSystem<int> timers = new(start: 0);
        timers.Dispose();

        await Assert.That(() => timers.AdvanceTo(5)).ThrowsExactly<ObjectDisposedException>();
        await Assert.That(() => timers.At(Cell.Constant(Maybe.Some(5)))).ThrowsExactly<ObjectDisposedException>();
    }

    [Test]
    public async Task ADateTimeClockMovesByHand()
    {
        DateTime start = new(year: 2026, month: 1, day: 1, hour: 0, minute: 0, second: 0, kind: DateTimeKind.Utc);
        using ManualTimerSystem<DateTime> timers = new(start: start);
        using Recording<DateTime> alarms = timers.At(Cell.Constant(Maybe.Some(start.AddMinutes(5)))).Record();

        timers.AdvanceTo(start.AddHours(1));

        await Assert.That(alarms).IsEquivalentTo(expected: [start.AddMinutes(5)], ordering: CollectionOrdering.Matching);
        await Assert.That(timers.Time.Sample()).IsEqualTo(start.AddHours(1));
    }

    // The repeating timer of the Time page, with a period of 5, and the time that each tick reads.
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the class, which each caller gives.
    private static Stream<(double Tick, double Time)> TicksWithTime(ManualTimerSystem<double> timers) =>
        RepeatingTimer(timers).Snapshot(behavior: timers.Time, f: static (tick, time) => (tick, time));

    // The repeating timer of the Time page, with a period of 5.
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the class, which each caller gives.
    private static Stream<double> RepeatingTimer(ManualTimerSystem<double> timers) =>
        Transaction.Run(() =>
        {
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

    private static IEnumerable<(double Tick, double Time)> Ticks()
    {
        for (double tick = 5; tick <= 60; tick += 5)
        {
            yield return (tick, tick);
        }
    }
}
