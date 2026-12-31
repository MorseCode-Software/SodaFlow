using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow.Functional;
using SodaFlow.Time;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class TimerTests
{
    private IDisposable? timerSystem;

    /// <summary>Disposes the timer system of the test, which removes its transaction hook.</summary>
    [After(HookType.Test)]
    public void Cleanup() => this.timerSystem?.Dispose();

    [Test]
    public async Task SimultaneousTimerEvents()
    {
        TimerSystem<DateTime> ts =
            this.Keep(
                new SystemClockTimerSystem(static _ =>
                {
                }));

        Behavior<DateTime> timeBehavior = ts.Time;
        List<DateTime> l = [];

        // The listener holds the alarms. Thus, the test keeps it until the end.
        using IListener listener =
            Transaction.Run(() =>
            {
                DateTime now = timeBehavior.Sample();
                Stream<DateTime> firstAlarmStream = ts.At(Cell.Constant(Maybe.Some(now.AddMilliseconds(99))));
                Stream<DateTime> secondAlarmStream = ts.At(Cell.Constant(Maybe.Some(now.AddMilliseconds(100))));
                Stream<DateTime> thirdAlarmStream = ts.At(Cell.Constant(Maybe.Some(now.AddMilliseconds(100))));
                Stream<DateTime> stream = firstAlarmStream.OrElse(secondAlarmStream).OrElse(thirdAlarmStream);

                return stream.Listen(v =>
                {
                    lock (l)
                    {
                        l.Add(v);
                    }
                });
            });

        // This waits for the alarms, and does not use a constant window. The alarms are 99ms and
        // 100ms in the future. Thus, a constant sleep of 200ms left approximately 100ms of margin,
        // and a CI agent with a high load used more than that margin. The run then gave zero events,
        // and not an incorrect count. The cause was a late timer thread, and not an error in the
        // coalesce. A wait on the condition makes a slow machine use more time, and it does not
        // fail.
        //
        // The wait after this is what keeps the assertion useful. The count must be two. Thus, the
        // test sees a third firing when secondAlarmStream and thirdAlarmStream do not coalesce, and
        // does not run before it.
        //
        // The lock is necessary, because the timer thread writes l and this code reads it. The
        // initial test with a constant sleep had no lock.
        SpinWait.SpinUntil(
            condition: () =>
            {
                lock (l)
                {
                    return l.Count >= 2;
                }
            },
            timeout: TimeSpan.FromSeconds(10));

        Thread.Sleep(100);

        int count;

        // Read with the lock held, and asserted out of it. A lock body permits no await, and the lock
        // is here to make the read safe, and not the assertion.
        lock (l)
        {
            count = l.Count;
        }

        await Assert.That(count).IsEqualTo(2);
    }

    // The clock fires the due timers from the latest to the earliest. Two threads that fire timers at
    // the same time can give that sequence too.
    [Test]
    public async Task EventsGetToTheGraphInTheSequenceOfTheirTimes()
    {
        ScriptedClock clock = new() { FireLatestFirst = true };
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem());
        List<int> times = [];
        List<int> alarms = [];

        IListener listener =
            Transaction.Run(() =>
                Listener.CreateComposite(
                [
                    Operational.Updates(timers.Time).Listen(times.Add),
                    timers.At(Cell.Constant(Maybe.Some(10))).Listen(alarms.Add),
                    timers.At(Cell.Constant(Maybe.Some(11))).Listen(alarms.Add)
                ]));

        clock.AdvanceTo(12);
        listener.Dispose();

        await Assert.That(alarms).IsEquivalentTo(expected: [10, 11], ordering: CollectionOrdering.Matching);
        await Assert.That(times).IsEquivalentTo(expected: [10, 11, 12], ordering: CollectionOrdering.Matching);
    }

    // The clock keeps the timer back, as an implementation does between the removal of a timer and
    // its callback. A transaction then sends 12, and the event for 10 arrives after it. The
    // transaction that brings the event sends no time, because the clock reads 12, as before.
    [Test]
    public async Task AnEventThatArrivesLateFiresItsAlarmAndDoesNotMoveTimeBack()
    {
        ScriptedClock clock = new() { HoldBack = Maybe.Some(10) };
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem());
        List<int> times = [];
        List<int> alarms = [];

        IListener listener =
            Transaction.Run(() =>
                Listener.CreateComposite(
                [
                    Operational.Updates(timers.Time).Listen(times.Add),
                    timers.At(Cell.Constant(Maybe.Some(10))).Listen(alarms.Add)
                ]));

        clock.AdvanceTo(12);
        clock.FireHeldBackTimer();
        listener.Dispose();

        await Assert.That(alarms).IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching);
        await Assert.That(times).IsEquivalentTo(expected: [12], ordering: CollectionOrdering.Matching);
    }

    // The alarm comes due while a body that throws runs. The body made a switch of the alarm. The
    // selection after the failure runs no start hook, thus the alarm fires at the next transaction,
    // and the switch gets it.
    [Test]
    public async Task AnAlarmThatComesDueInABodyThatThrowsReachesASwitchThatTheBodyMade()
    {
        ScriptedClock clock = new();
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem());
        Stream<int> alarmStream = Transaction.Run(() => timers.At(Cell.Constant(Maybe.Some(10))));
        using IListener listener = alarmStream.Listen(static _ => { });
        List<Cell<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    clock.MoveTo(12);
                    made.Add(Cell.Constant(alarmStream.Map(static _ => 1)).SwitchS().Hold(-1));
                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        Transaction.RunVoid(static () => { });

        await Assert.That(made[0].Sample()).IsEqualTo(1);
    }

    // A disposed timer system removes its hook and stops its clock. Thus, Time keeps the last value
    // it had, and an alarm that comes due after the disposal does not fire.
    [Test]
    public async Task ADisposedTimerSystemStopsItsClockAndSendsNoAlarm()
    {
        ScriptedClock clock = new();
        TimerSystem<int> timers = clock.CreateTimerSystem();
        List<int> alarms = [];

        using IListener listener = timers.At(Cell.Constant(Maybe.Some(10))).Listen(alarms.Add);

        clock.AdvanceTo(5);
        timers.Dispose();
        clock.AdvanceTo(12);

        await Assert.That(clock.Stopped).IsTrue();
        await Assert.That(timers.Time.Sample()).IsEqualTo(5);
        await Assert.That(alarms).IsEmpty();

        // A second disposal does nothing.
        timers.Dispose();
    }

    // Stop ends the timer thread and waits for it. Thus, a timer set before the stop does not fire
    // after it: not on that thread, and not from RunTimersTo. A timer set after the stop never
    // fires, and a handle for it tells the caller nothing. Thus, SetTimer throws instead.
    [Test]
    public async Task AStoppedImplementationRefusesATimerAndFiresNone()
    {
        StopwatchClock clock = new();
        bool fired = false;

        clock.Start(static _ =>
        {
        });

        using ITimerHandle timer = clock.SetTimer(time: clock.Now + 1000, callback: () => fired = true);

        clock.Stop();

        await Assert.That(() => _ = clock.SetTimer(time: clock.Now - 1, callback: () => fired = true))
            .ThrowsExactly<ObjectDisposedException>();

        clock.RunTimersTo(clock.Now + 2000);
        await Task.Delay(200);

        await Assert.That(fired).IsFalse();

        // A second stop does nothing.
        clock.Stop();
    }

    // At sets its timer in the transaction that gives the cell a time. Thus, that transaction fails
    // with the exception of the stopped implementation. That is the construction when the cell
    // holds a time, and the later send that gives it one. A cell with no time sets nothing and
    // passes.
    [Test]
    public async Task ADisposedTimerSystemRefusesAnAlarm()
    {
        TimerSystem<double> timers =
            new(
                implementation: new StopwatchClock(),
                handleException: static _ =>
                {
                });

        timers.Dispose();

        await Assert.That(() => _ = timers.At(Cell.Constant(Maybe.Some(1.0)))).ThrowsExactly<ObjectDisposedException>();

        CellSink<Maybe<double>> alarmCellSink = Cell.CreateSink<Maybe<double>>(Maybe.None);
        Stream<double> alarmStream = timers.At(alarmCellSink);

        await Assert.That(() => alarmCellSink.Send(Maybe.Some(1.0))).ThrowsExactly<ObjectDisposedException>();
        await Assert.That(alarmStream).IsNotNull();
    }

    // The refusal comes in the transaction, thus the full transaction fails and the cell keeps the
    // deadline it had. With a timer that At set after the commit, the cell held the new deadline
    // after the refusal, with no timer for it.
    [Test]
    public async Task ARefusedAlarmLeavesTheDeadlineAsItWas()
    {
        TimerSystem<double> timers =
            new(
                implementation: new StopwatchClock(),
                handleException: static _ =>
                {
                });

        CellSink<Maybe<double>> deadlineCellSink = Cell.CreateSink<Maybe<double>>(Maybe.None);
        Stream<double> alarmStream = timers.At(deadlineCellSink);

        timers.Dispose();

        await Assert.That(() => deadlineCellSink.Send(Maybe.Some(1.0))).ThrowsExactly<ObjectDisposedException>();
        await Assert.That(deadlineCellSink.Sample()).IsEqualTo(Maybe<double>.None);
        await Assert.That(alarmStream).IsNotNull();
    }

    // A transaction that fails leaves the cell with the deadline it had. The timer has to stay
    // with it: the alarm fires at 10, and not at the 20 that did not commit.
    [Test]
    public async Task AFailedTransactionThatMovesADeadlineKeepsTheTimerOfTheCommittedDeadline()
    {
        ScriptedClock clock = new();
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem());
        CellSink<Maybe<int>> deadlineCellSink = Cell.CreateSink(Maybe.Some(10));
        List<int> alarms = [];
        IListener listener = timers.At(deadlineCellSink).Listen(alarms.Add);
        IListener throwerListener = ThrowAfterAt(deadlineCell: deadlineCellSink, refused: 20);

        await Assert.That(() => deadlineCellSink.Send(Maybe.Some(20))).ThrowsExactly<InvalidOperationException>();
        await Assert.That(deadlineCellSink.Sample()).IsEqualTo(Maybe.Some(10));

        clock.AdvanceTo(10);

        await Assert.That(alarms).IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching);

        clock.AdvanceTo(25);
        throwerListener.Dispose();
        listener.Dispose();

        await Assert.That(alarms).IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching);
    }

    // The deadline that did not commit is the earlier one here. No alarm fires at it, and the
    // alarm of the committed deadline fires.
    [Test]
    public async Task AFailedTransactionThatMovesADeadlineEarlierSendsNoAlarmAtThatDeadline()
    {
        ScriptedClock clock = new();
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem());
        CellSink<Maybe<int>> deadlineCellSink = Cell.CreateSink(Maybe.Some(20));
        List<int> alarms = [];
        IListener listener = timers.At(deadlineCellSink).Listen(alarms.Add);
        IListener throwerListener = ThrowAfterAt(deadlineCell: deadlineCellSink, refused: 10);

        await Assert.That(() => deadlineCellSink.Send(Maybe.Some(10))).ThrowsExactly<InvalidOperationException>();

        clock.AdvanceTo(15);

        await Assert.That(alarms).IsEmpty();

        clock.AdvanceTo(20);
        throwerListener.Dispose();
        listener.Dispose();

        await Assert.That(alarms).IsEquivalentTo(expected: [20], ordering: CollectionOrdering.Matching);
    }

    // The failure must not stop the next change. The next transaction moves the
    // deadline as usual: it cancels the timer at 10 and sets one at 30.
    [Test]
    public async Task ADeadlineMovesAfterAFailedTransactionThatMovedIt()
    {
        ScriptedClock clock = new();
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem());
        CellSink<Maybe<int>> deadlineCellSink = Cell.CreateSink(Maybe.Some(10));
        List<int> alarms = [];
        IListener listener = timers.At(deadlineCellSink).Listen(alarms.Add);
        IListener throwerListener = ThrowAfterAt(deadlineCell: deadlineCellSink, refused: 20);

        await Assert.That(() => deadlineCellSink.Send(Maybe.Some(20))).ThrowsExactly<InvalidOperationException>();

        deadlineCellSink.Send(Maybe.Some(30));
        clock.AdvanceTo(25);

        await Assert.That(alarms).IsEmpty();

        clock.AdvanceTo(30);
        throwerListener.Dispose();
        listener.Dispose();

        await Assert.That(alarms).IsEquivalentTo(expected: [30], ordering: CollectionOrdering.Matching);
    }

    // The timer thread can fire the new timer while the transaction that set it is open. The
    // event is then in the queue of the timer system when the transaction fails, and a cancel of
    // the timer is too late. The failure has to remove the event also.
    [Test]
    public async Task ATimerThatFiresInTheTransactionThatFailsSendsNoAlarm()
    {
        ScriptedClock clock = new() { HoldBack = Maybe.Some(15) };
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem());
        CellSink<Maybe<int>> deadlineCellSink = Cell.CreateSink(Maybe.Some(20));
        List<int> alarms = [];
        List<int> times = [];
        IListener listener = timers.At(deadlineCellSink).Listen(alarms.Add);
        IListener timeListener = Operational.Updates(timers.Time).Listen(times.Add);

        IListener throwerListener =
            ThrowAfterAt(deadlineCell: deadlineCellSink, refused: 15, beforeThrow: clock.FireHeldBackTimer);

        await Assert.That(() => deadlineCellSink.Send(Maybe.Some(15))).ThrowsExactly<InvalidOperationException>();

        clock.AdvanceTo(16);

        await Assert.That(alarms).IsEmpty();
        await Assert.That(times).IsEquivalentTo(expected: [16], ordering: CollectionOrdering.Matching);

        clock.AdvanceTo(20);
        throwerListener.Dispose();
        timeListener.Dispose();
        listener.Dispose();

        await Assert.That(alarms).IsEquivalentTo(expected: [20], ordering: CollectionOrdering.Matching);
    }

    // An implementation removes a timer and then runs its callback out of its lock. Thus, the
    // callback of the new timer can run after the failure of the transaction, which canceled the
    // timer. That callback must queue no event.
    [Test]
    public async Task ATimerThatFiresAfterTheTransactionThatFailedSendsNoAlarm()
    {
        ScriptedClock clock = new() { HoldBack = Maybe.Some(15) };
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem());
        CellSink<Maybe<int>> deadlineCellSink = Cell.CreateSink(Maybe.Some(20));
        List<int> alarms = [];
        IListener listener = timers.At(deadlineCellSink).Listen(alarms.Add);
        IListener throwerListener = ThrowAfterAt(deadlineCell: deadlineCellSink, refused: 15);

        await Assert.That(() => deadlineCellSink.Send(Maybe.Some(15))).ThrowsExactly<InvalidOperationException>();

        clock.FireHeldBackTimer();
        clock.AdvanceTo(16);

        await Assert.That(alarms).IsEmpty();

        clock.AdvanceTo(20);
        throwerListener.Dispose();
        listener.Dispose();

        await Assert.That(alarms).IsEquivalentTo(expected: [20], ordering: CollectionOrdering.Matching);
    }

    // A failure discards the sends of a transaction, and not the graph that it made. Thus, the At
    // and its listener stay. The cell gives its deadline in the transaction that the failure opens,
    // and the alarm fires at that deadline. Before, the failure discarded the first deadline, and the
    // alarm never fired.
    [Test]
    public async Task AnAtThatAFailedTransactionMadeFiresAtTheDeadlineOfItsCell()
    {
        ScriptedClock clock = new();
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem());
        CellSink<Maybe<int>> deadlineCellSink = Cell.CreateSink(Maybe.Some(10));
        List<int> alarms = [];
        List<IListener> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(timers.At(deadlineCellSink).Listen(alarms.Add));
                    throw new FormatException("body");
                }))
            .ThrowsExactly<FormatException>()
            .WithMessage("body");

        clock.AdvanceTo(12);
        made[0].Dispose();

        await Assert.That(alarms).IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching);
    }

    // The same, where the body moves the deadline before it throws. The failure discards the move,
    // thus the alarm fires at the deadline that the cell keeps, and not at the moved one.
    [Test]
    public async Task AnAtThatAFailedTransactionMadeIgnoresTheDeadlineThatTheBodyGave()
    {
        ScriptedClock clock = new();
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem());
        CellSink<Maybe<int>> deadlineCellSink = Cell.CreateSink(Maybe.Some(20));
        List<int> alarms = [];
        List<IListener> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(timers.At(deadlineCellSink).Listen(alarms.Add));
                    deadlineCellSink.Send(Maybe.Some(10));
                    throw new FormatException("body");
                }))
            .ThrowsExactly<FormatException>()
            .WithMessage("body");

        clock.AdvanceTo(15);

        await Assert.That(alarms).IsEmpty();

        clock.AdvanceTo(20);
        made[0].Dispose();

        await Assert.That(alarms).IsEquivalentTo(expected: [20], ordering: CollectionOrdering.Matching);
    }

    // The deadline is a loop, and the body throws before it defines the loop. After the failure,
    // the loop has no value, thus the timer has no deadline. The caller gets the exception of the
    // body and no other, the handler gets nothing, and no alarm fires.
    [Test]
    public async Task AnAtOverALoopThatAFailedBodyDidNotDefineSendsNoAlarm()
    {
        ScriptedClock clock = new();
        List<Exception> handled = [];
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem(handleException: handled.Add));
        List<int> alarms = [];
        List<IListener> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                    Cell.Loop<Maybe<int>>()
                        // ReSharper disable once ReturnValueOfPureMethodIsNotUsed - The body throws first.
                        .WithoutCaptures(loop =>
                        {
                            made.Add(timers.At(loop).Listen(alarms.Add));
                            throw new FormatException("body");
                        })))
            .ThrowsExactly<FormatException>()
            .WithMessage("body");

        clock.AdvanceTo(int.MaxValue);
        made[0].Dispose();

        await Assert.That(handled).IsEmpty();
        await Assert.That(alarms).IsEmpty();
    }

    // The deadline gets the same time again in a transaction that starts before that time, while
    // the timer of that time fires. The commit revokes the first timer and removes its event, thus
    // the alarm fires one time, from the new timer.
    [Test]
    public async Task TwoEventsOfOneAtAtOneTimeFireTheAlarmOneTime()
    {
        ScriptedClock clock = new();
        List<Exception> failures = [];
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem(failures.Add));
        CellSink<Maybe<int>> deadlineCellSink = Cell.CreateSink(Maybe.Some(10));
        List<int> alarms = [];
        IListener listener = timers.At(deadlineCellSink).Listen(alarms.Add);

        Transaction.RunVoid(() =>
        {
            deadlineCellSink.Send(Maybe.Some(10));

            // The timer of the committed deadline and the timer of the new one fire. The commit
            // of this transaction revokes the first timer after its event is in the queue.
            clock.MoveTo(10);
            clock.RunTimersTo(10);
        });

        clock.AdvanceTo(10);
        listener.Dispose();

        await Assert.That(failures).IsEmpty();
        await Assert.That(alarms).IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching);
    }

    // The same, where the transaction starts at 10 and the clock keeps the timers of 10 back. The
    // deadline of the commit came before that transaction, thus the commit keeps its timer. The
    // clock then runs the two callbacks in one transaction. Thus, the events of the two timers are
    // in the queue, at one time. One transaction sends the two, and the alarm fires one time.
    // Before, the second send threw, and the exception went to the handler with no alarm.
    [Test]
    public async Task TwoDueEventsOfOneAtAtOneTimeFireTheAlarmOneTime()
    {
        ScriptedClock clock = new() { HoldBack = Maybe.Some(10) };
        List<Exception> failures = [];
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem(failures.Add));
        CellSink<Maybe<int>> deadlineCellSink = Cell.CreateSink(Maybe.Some(10));
        List<int> alarms = [];

        using IListener listener = timers.At(deadlineCellSink).Listen(alarms.Add);

        clock.MoveTo(10);

        deadlineCellSink.Send(Maybe.Some(10));
        Transaction.RunVoid(clock.FireHeldBackTimers);

        clock.AdvanceTo(11);

        await Assert.That(failures).IsEmpty();
        await Assert.That(alarms).IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching);
    }

    // The clock fires a copy of its due timers. The callback of the first timer opens a transaction, whose start hook
    // calls RunTimersTo again, and that call fires the second timer. The first call then fires it a second time.
    [Test]
    [Arguments(3.0, 5.0)]
    [Arguments(5.0, 3.0)]
    public async Task ATimerThatItsClockFiresTwoTimesSendsOneAlarm(double first, double second)
    {
        CopyClock clock = new();
        List<Exception> failures = [];
        TimerSystem<double> timers = this.Keep(clock.CreateTimerSystem(failures.Add));
        CellSink<Maybe<double>> deadlineCellSink = Cell.CreateSink(Maybe.Some(first));
        List<double> firstAlarms = [];
        List<double> secondAlarms = [];

        using IListener firstListener = timers.At(deadlineCellSink).Listen(firstAlarms.Add);
        using IListener secondListener = timers.At(Cell.Constant(Maybe.Some(second))).Listen(secondAlarms.Add);

        clock.AdvanceTo(10.0);

        await Assert.That(clock.Fires).IsEqualTo(3).Because("the clock fires one of the two timers two times");
        await Assert.That(firstAlarms).IsEquivalentTo(expected: [first], ordering: CollectionOrdering.Matching);
        await Assert.That(secondAlarms).IsEquivalentTo(expected: [second], ordering: CollectionOrdering.Matching);

        // A new deadline sets a new timer, whose first call sends its alarm.
        deadlineCellSink.Send(Maybe.Some(12.0));
        clock.AdvanceTo(12.0);

        await Assert.That(firstAlarms).IsEquivalentTo(expected: [first, 12.0], ordering: CollectionOrdering.Matching);
        await Assert.That(failures).IsEmpty();
    }

    // The second cancel of the clock throws, at the commit of the move to 30. The commit gives the
    // exception to the handler, and does not throw. The At then follows each move after it, and a
    // failed move leaves no timer. Before, the send threw, and the At did not register for a commit
    // or a discard again. Thus, the failed move left its timer, and the alarm fired at 45.
    [Test]
    public async Task ACancelThatThrowsAtACommitGoesToTheHandler()
    {
        ScriptedClock clock = new() { ThrowingCancel = 2 };
        List<Exception> handled = [];
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem(handleException: handled.Add));
        CellSink<Maybe<int>> deadlineCellSink = Cell.CreateSink(Maybe.Some(10));
        List<int> alarms = [];
        List<Exception> thrown = [];

        using IListener listener = timers.At(deadlineCellSink).Listen(alarms.Add);

        foreach (int time in (int[]) [20, 30, 40])
        {
            try
            {
                deadlineCellSink.Send(Maybe.Some(time));
            }
            catch (Exception e)
            {
                thrown.Add(e);
            }
        }

        // A listener fails the move to 45 after the At reads it. The failure discards the timer of 45.
        using (deadlineCellSink.Updates()
                   .Filter(static value => value.Equals(Maybe.Some(45)))
                   .Listen(static _ => throw new FormatException("listener")))
        {
            await Assert.That(() => deadlineCellSink.Send(Maybe.Some(45)))
                .ThrowsExactly<FormatException>()
                .WithMessage("listener");
        }

        clock.AdvanceTo(50);

        await Assert.That(thrown).IsEmpty().Because("each move commits");

        await Assert.That(handled.Select(static e => e.Message))
            .IsEquivalentTo(expected: ["cancel 2"], ordering: CollectionOrdering.Matching);

        await Assert.That(alarms)
            .IsEquivalentTo(expected: [40], ordering: CollectionOrdering.Matching)
            .Because("40 is the last deadline that committed");
    }

    // The first cancel of the clock throws before it cancels the timer. Thus, the clock fires the
    // timer of 10 after the move to 20 commits. The timer system drops that arrival, and the alarm
    // fires only at 20. Before, the alarm fired at 10 too.
    [Test]
    public async Task ATimerThatACommitReplacedSendsNoAlarmWhenItsCancelThrows()
    {
        ScriptedClock clock = new() { ThrowingCancel = 1, ThrowBeforeCancel = true };
        List<Exception> handled = [];
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem(handleException: handled.Add));
        CellSink<Maybe<int>> deadlineCellSink = Cell.CreateSink(Maybe.Some(10));
        List<int> alarms = [];

        using IListener listener = timers.At(deadlineCellSink).Listen(alarms.Add);

        deadlineCellSink.Send(Maybe.Some(20));

        await Assert.That(handled.Select(static e => e.Message))
            .IsEquivalentTo(expected: ["cancel 1"], ordering: CollectionOrdering.Matching);

        clock.AdvanceTo(15);

        await Assert.That(alarms).IsEmpty().Because("the move to 20 replaced the deadline of 10");

        clock.AdvanceTo(20);

        await Assert.That(alarms).IsEquivalentTo(expected: [20], ordering: CollectionOrdering.Matching);
    }

    // The timer of 10 fires while a transaction that started at 0 moves the deadline to 20. That
    // transaction comes before 10, thus the alarm of 10 does not fire, also with its event in the
    // queue. Before, the commit kept that event, and the alarm fired at 10 while the cell held 20.
    [Test]
    public async Task ATimerThatFiresInTheTransactionThatReplacesItsDeadlineSendsNoAlarm()
    {
        ScriptedClock clock = new();
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem());
        CellSink<Maybe<int>> deadlineCellSink = Cell.CreateSink(Maybe.Some(10));
        List<string> alarms = [];

        using IListener listener =
            timers.At(deadlineCellSink)
                .Snapshot(cell: deadlineCellSink, f: static (time, deadline) => $"{time} at {deadline}")
                .Listen(alarms.Add);

        Transaction.RunVoid(() =>
        {
            deadlineCellSink.Send(Maybe.Some(20));
            clock.MoveTo(10);
            clock.RunTimersTo(10);
        });

        clock.AdvanceTo(10);

        await Assert.That(alarms).IsEmpty().Because("the move to 20 came before 10");

        clock.AdvanceTo(20);

        await Assert.That(alarms)
            .IsEquivalentTo(expected: [$"20 at {Maybe.Some(20)}"], ordering: CollectionOrdering.Matching);
    }

    // The same, where the transaction clears the deadline.
    [Test]
    public async Task ATimerThatFiresInTheTransactionThatClearsItsDeadlineSendsNoAlarm()
    {
        ScriptedClock clock = new();
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem());
        CellSink<Maybe<int>> deadlineCellSink = Cell.CreateSink(Maybe.Some(10));
        List<int> alarms = [];

        using IListener listener = timers.At(deadlineCellSink).Listen(alarms.Add);

        Transaction.RunVoid(() =>
        {
            deadlineCellSink.Send(Maybe<int>.None);
            clock.MoveTo(10);
            clock.RunTimersTo(10);
        });

        clock.AdvanceTo(11);

        await Assert.That(alarms).IsEmpty();
    }

    // The clock keeps the timer of 10 back, as an implementation does between the removal of a
    // timer and its callback. A transaction at 12 then moves or clears the deadline, and the callback
    // runs before or after its commit. The deadline of 10 came before that transaction. Thus, its
    // alarm fires in each of the four cases. Before, a callback after the commit sent no alarm.
    [Test]
    [Arguments(true, true)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(false, false)]
    public async Task ADeadlineThatCameBeforeTheTransactionThatReplacesItFires(bool callbackBeforeCommit, bool move)
    {
        ScriptedClock clock = new() { HoldBack = Maybe.Some(10) };
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem());
        CellSink<Maybe<int>> deadlineCellSink = Cell.CreateSink(Maybe.Some(10));
        List<int> alarms = [];

        using IListener listener = timers.At(deadlineCellSink).Listen(alarms.Add);

        clock.MoveTo(12);

        Transaction.RunVoid(() =>
        {
            deadlineCellSink.Send(move ? Maybe.Some(20) : Maybe<int>.None);

            if (callbackBeforeCommit)
            {
                clock.FireHeldBackTimer();
            }
        });

        if (!callbackBeforeCommit)
        {
            clock.FireHeldBackTimer();
        }

        clock.AdvanceTo(25);

        int[] expected = move ? [10, 20] : [10];

        await Assert.That(alarms).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    // The first cancel of the clock throws, in the discard of a move to 20 that a listener fails. The
    // caller gets the two exceptions. The At then follows each move after it. The move to 30 replaces
    // the deadline of 10, and a failed move to 45 sets no timer. Before, the throw left the At marked
    // as changed, and the At did not register for a commit or a discard again. Thus, the alarm fired
    // at 10, at 30, and at 45.
    [Test]
    public async Task ACancelThatThrowsAtADiscardLeavesTheAtFollowingItsCell()
    {
        ScriptedClock clock = new() { ThrowingCancel = 1 };
        List<Exception> handled = [];
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem(handleException: handled.Add));
        CellSink<Maybe<int>> deadlineCellSink = Cell.CreateSink(Maybe.Some(10));
        List<int> alarms = [];

        using IListener listener = timers.At(deadlineCellSink).Listen(alarms.Add);

        AggregateException? thrown;

        using (ThrowAfterAt(deadlineCell: deadlineCellSink, refused: 20))
        {
            thrown = await Assert.That(() => deadlineCellSink.Send(Maybe.Some(20))).ThrowsExactly<AggregateException>();
        }

        await Assert.That(thrown?.InnerExceptions.Select(static e => e.Message))
            .IsEquivalentTo(
                expected: ["The test fails this transaction.", "cancel 1"],
                ordering: CollectionOrdering.Matching);

        deadlineCellSink.Send(Maybe.Some(30));
        clock.AdvanceTo(25);

        await Assert.That(alarms).IsEmpty().Because("the move to 30 replaced the deadline of 10");

        clock.AdvanceTo(30);

        using (ThrowAfterAt(deadlineCell: deadlineCellSink, refused: 45))
        {
            await Assert.That(() => deadlineCellSink.Send(Maybe.Some(45))).ThrowsExactly<InvalidOperationException>();
        }

        clock.AdvanceTo(50);

        await Assert.That(handled).IsEmpty();

        await Assert.That(alarms)
            .IsEquivalentTo(expected: [30], ordering: CollectionOrdering.Matching)
            .Because("30 is the last deadline that committed");
    }

    // RunTimersTo fires a due timer on the calling thread, and it fires nothing after a cancel of
    // the timer. The flag that lets it skip the lock in a transaction with no timer set has to
    // follow the set through the two.
    [Test]
    public async Task RunTimersToFiresADueTimerAndNotACanceledOne()
    {
        StopwatchClock clock = new();
        int fired = 0;

        ITimerHandle first = clock.SetTimer(time: clock.Now - 1, callback: () => fired++);
        clock.RunTimersTo(clock.Now);

        await Assert.That(fired).IsEqualTo(1);

        ITimerHandle second = clock.SetTimer(time: clock.Now - 1, callback: () => fired++);
        second.Cancel();
        clock.RunTimersTo(clock.Now);

        await Assert.That(fired).IsEqualTo(1);

        first.Dispose();
        second.Dispose();
    }

    // The clock is the authority for the current time. Thus, Time follows a clock that goes back, for
    // example at the end of daylight saving time.
    [Test]
    public async Task TimeFollowsAClockThatGoesBack()
    {
        ScriptedClock clock = new();
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem());
        List<int> times = [];

        IListener listener = Operational.Updates(timers.Time).Listen(times.Add);
        clock.AdvanceTo(12);
        clock.AdvanceTo(5);
        listener.Dispose();

        await Assert.That(times).IsEquivalentTo(expected: [12, 5], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     The system clock timer system takes any clock. Time follows that clock, and
    ///     a transaction that starts after the clock passes a timer fires it, on the
    ///     thread of that transaction.
    /// </summary>
    [Test]
    public async Task TheSystemClockTimerSystemTakesItsClock()
    {
        HandClock clock =
            new()
            {
                Now = new DateTime(year: 2026, month: 3, day: 29, hour: 0, minute: 0, second: 0, kind: DateTimeKind.Utc)
            };

        DateTime start = clock.Now;

        SystemClockTimerSystem timers =
            this.Keep(
                new SystemClockTimerSystem(
                    now: () => clock.Now,
                    handleException: static _ =>
                    {
                    }));

        List<DateTime> alarms = [];

        IListener listener =
            timers.At(Cell.Constant(Maybe.Some(start.AddMinutes(5)))).Listen(alarms.Add);

        Transaction.RunVoid(static () =>
        {
        });

        await Assert.That(timers.Time.Sample()).IsEqualTo(start);
        await Assert.That(alarms).IsEmpty();

        clock.Now = start.AddMinutes(5);

        Transaction.RunVoid(static () =>
        {
        });

        listener.Dispose();

        await Assert.That(timers.Time.Sample()).IsEqualTo(start.AddMinutes(5));

        await Assert.That(alarms)
            .IsEquivalentTo(expected: [start.AddMinutes(5)], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     The UTC timer system measures time in UTC, and the default system clock
    ///     timer system in local time. Each value of Time says which.
    /// </summary>
    [Test]
    public async Task TheUtcClockTimerSystemCountsInUtcAndTheSystemClockOneInLocalTime()
    {
        using UtcClockTimerSystem utc = new(static _ =>
        {
        });

        using SystemClockTimerSystem local = new(static _ =>
        {
        });

        Transaction.RunVoid(static () =>
        {
        });

        await Assert.That(utc.Time.Sample().Kind).IsEqualTo(DateTimeKind.Utc);
        await Assert.That(local.Time.Sample().Kind).IsEqualTo(DateTimeKind.Local);
    }

    // The timer thread reads the clock, finds the deadline due, and fires the timer. Then the clock goes
    // back, before the start hook of that transaction reads it. The alarm does not fire before its time on
    // the moved clock. It fires when the clock gets to that time again, with no other transaction. Before,
    // the event stayed in the queue with no timer, and only a transaction of other code sent it.
    [Test]
    public async Task AnAlarmFiresWhenTheClockGetsToItsTimeAgainAfterTheClockWentBack()
    {
        DateTime start = new(year: 2026, month: 11, day: 1, hour: 1, minute: 0, second: 0, kind: DateTimeKind.Utc);
        DateTime deadline = start.AddMilliseconds(200);

        // An array, thus each lambda captures a reference that does not change.
        long[] ticks = [start.Ticks];
        int wentBack = 0;

        SystemClockTimerSystem timers =
            this.Keep(
                new SystemClockTimerSystem(
                    now: () =>
                    {
                        DateTime now = new(ticks: Interlocked.Read(ref ticks[0]), kind: DateTimeKind.Utc);

                        // The first read of the timer thread that shows the deadline due moves the clock back.
                        if (now >= deadline &&
                            Thread.CurrentThread.Name == "SodaFlow Timer Thread" &&
                            Interlocked.CompareExchange(location1: ref wentBack, value: 1, comparand: 0) == 0)
                        {
                            Interlocked.Exchange(location1: ref ticks[0], value: start.Ticks);
                        }

                        return now;
                    },
                    handleException: static _ =>
                    {
                    }));

        TaskCompletionSource<DateTime> alarm = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using IListener listener =
            timers.At(Cell.Constant(Maybe.Some(deadline))).Listen(time => alarm.TrySetResult(time));

        Interlocked.Exchange(location1: ref ticks[0], value: deadline.Ticks);

        bool clockWentBack =
            SpinWait.SpinUntil(condition: () => Volatile.Read(ref wentBack) == 1, millisecondsTimeout: 5_000);

        await Task.Delay(300);

        bool alarmBeforeItsTime = alarm.Task.IsCompleted;

        Interlocked.Exchange(location1: ref ticks[0], value: deadline.Ticks);

        // The delay ends when the alarm comes, thus no timer of the delay stays after the test.
        using CancellationTokenSource delayCancellation = new();

        Task first =
            await Task.WhenAny(
                tasks: [alarm.Task, Task.Delay(millisecondsDelay: 5_000, cancellationToken: delayCancellation.Token)]);

        // ReSharper disable once MethodHasAsyncOverload - CancelAsync arrived in .NET 8, and this compiles for net472.
        delayCancellation.Cancel();

        await Assert.That(clockWentBack).IsTrue();
        await Assert.That(alarmBeforeItsTime).IsFalse().Because("the moved clock was before the deadline");
        await Assert.That(first).IsSameReferenceAs(alarm.Task).Because("the clock got to the deadline again");
        await Assert.That(await alarm.Task).IsEqualTo(deadline);
    }

    // Three timers fire while a transaction is open, thus their events wait in the queue. Then the clock goes
    // back to a time between them. The next transaction sends the alarm that is due. Each of the others gets its
    // timer again, and its alarm fires one time, when the clock gets to its time.
    [Test]
    public async Task AClockThatGoesBackBetweenTheWaitingEventsSendsOnlyTheAlarmsThatAreDue()
    {
        ScriptedClock clock = new();
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem());
        List<int> alarms = [];
        List<int> times = [];
        IListener firstListener = timers.At(Cell.Constant(Maybe.Some(5))).Listen(alarms.Add);
        IListener secondListener = timers.At(Cell.Constant(Maybe.Some(20))).Listen(alarms.Add);
        IListener thirdListener = timers.At(Cell.Constant(Maybe.Some(30))).Listen(alarms.Add);
        IListener timeListener = Operational.Updates(timers.Time).Listen(times.Add);

        Transaction.RunVoid(() =>
        {
            clock.MoveTo(40);
            clock.RunTimersTo(40);
        });

        clock.AdvanceTo(10);
        int[] alarmsAt10 = [.. alarms];

        clock.AdvanceTo(19);
        int[] alarmsAt19 = [.. alarms];

        // Only the timer opens the transaction here, as the timer thread does. Thus, the alarm comes only
        // where the timer was set again.
        clock.MoveTo(25);
        clock.RunTimersTo(25);
        int[] alarmsAt25 = [.. alarms];

        clock.MoveTo(35);
        clock.RunTimersTo(35);
        clock.AdvanceTo(50);

        timeListener.Dispose();
        thirdListener.Dispose();
        secondListener.Dispose();
        firstListener.Dispose();

        await Assert.That(alarmsAt10).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
        await Assert.That(alarmsAt19).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
        await Assert.That(alarmsAt25).IsEquivalentTo(expected: [5, 20], ordering: CollectionOrdering.Matching);
        await Assert.That(alarms).IsEquivalentTo(expected: [5, 20, 30], ordering: CollectionOrdering.Matching);

        await Assert.That(times)
            .IsEquivalentTo(expected: [5, 10, 19, 20, 25, 30, 35, 50], ordering: CollectionOrdering.Matching);
    }

    // The clock jumps forward past a deadline while the timer thread waits, for example at the start of
    // daylight saving time. The alarm fires within the longest wait while a timer is set, 10 seconds, with no
    // other transaction. Before, the thread waited for the interval from before the jump, up to 1,000 seconds.
    [Test]
    public async Task AnAlarmFiresSoonAfterTheClockJumpsPastItsDeadline()
    {
        DateTime start = new(year: 2026, month: 3, day: 8, hour: 1, minute: 0, second: 0, kind: DateTimeKind.Utc);
        DateTime deadline = start.AddMinutes(45);

        // An array, thus each lambda captures a reference that does not change.
        long[] ticks = [start.Ticks];

        SystemClockTimerSystem timers =
            this.Keep(
                new SystemClockTimerSystem(
                    now: () => new DateTime(ticks: Interlocked.Read(ref ticks[0]), kind: DateTimeKind.Utc),
                    handleException: static _ =>
                    {
                    }));

        TaskCompletionSource<DateTime> alarm = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using IListener listener =
            timers.At(Cell.Constant(Maybe.Some(deadline))).Listen(time => alarm.TrySetResult(time));

        // The timer thread starts its wait for the deadline before the jump.
        await Task.Delay(200);

        Interlocked.Exchange(location1: ref ticks[0], value: start.AddHours(1).Ticks);

        // The delay ends when the alarm comes, thus no timer of the delay stays after the test.
        using CancellationTokenSource delayCancellation = new();

        Task first =
            await Task.WhenAny(
                tasks: [alarm.Task, Task.Delay(millisecondsDelay: 15_000, cancellationToken: delayCancellation.Token)]);

        // ReSharper disable once MethodHasAsyncOverload - CancelAsync arrived in .NET 8, and this compiles for net472.
        delayCancellation.Cancel();

        await Assert.That(first).IsSameReferenceAs(alarm.Task).Because("the jump made the deadline due");
        await Assert.That(await alarm.Task).IsEqualTo(deadline);
    }

    // A clock that throws at its first read makes the constructor throw. The caller then has no object to
    // dispose, thus the constructor stops the timer thread itself. Before, that thread read the clock
    // again with no wait for the life of the process.
    [Test]
    public async Task AConstructorThatThrowsLeavesNoThreadThatReadsTheClock()
    {
        // An array, thus each lambda captures a reference that does not change.
        int[] handled = [0];
        InvalidOperationException? thrown = null;

        try
        {
            using SystemClockTimerSystem timers =
                new(
                    now: static () => throw new InvalidOperationException("The clock cannot be read."),
                    handleException: _ => Interlocked.Increment(ref handled[0]));
        }
        catch (InvalidOperationException e)
        {
            thrown = e;
        }

        int handledAtTheThrow = Volatile.Read(ref handled[0]);

        await Task.Delay(300);

        await Assert.That(thrown).IsNotNull();

        await Assert.That(Volatile.Read(ref handled[0]))
            .IsEqualTo(handledAtTheThrow)
            .Because("no thread reads the clock");
    }

    // A clock that throws on the timer thread gives each throw to the handler. The thread then waits one
    // second before it reads the clock again. Before, it read the clock again with no wait, and the handler
    // got hundreds of thousands of calls each second.
    [Test]
    public async Task TheTimerThreadWaitsAfterAClockThatThrows()
    {
        DateTime start = new(year: 2026, month: 1, day: 1, hour: 0, minute: 0, second: 0, kind: DateTimeKind.Utc);

        // An array, thus each lambda captures a reference that does not change.
        int[] handled = [0];

        SystemClockTimerSystem timers =
            this.Keep(
                new SystemClockTimerSystem(
                    now: () => Thread.CurrentThread.Name == "SodaFlow Timer Thread"
                        ? throw new InvalidOperationException("The clock cannot be read on the timer thread.")
                        : start,
                    handleException: _ => Interlocked.Increment(ref handled[0])));

        // A timer wakes the timer thread, and the thread reads the clock.
        using IListener listener =
            timers.At(Cell.Constant(Maybe.Some(start.AddHours(1)))).Listen(static _ =>
            {
            });

        await Task.Delay(1_500);

        await Assert.That(Volatile.Read(ref handled[0])).IsGreaterThan(0);

        await Assert.That(Volatile.Read(ref handled[0]))
            .IsLessThanOrEqualTo(3)
            .Because("the thread waits one second after a throw");
    }

    /// <summary>Gives the timer system of this test to the cleanup hook, and returns it.</summary>
    private T Keep<T>(T timers)
        where T : IDisposable
    {
        this.timerSystem = timers;
        return timers;
    }

#if NET
    // The reference assemblies of net472 do not have the read of the bytes that a thread allocated.
    // Thus, this test is for the newer target only.
    //
    // The start hook of a timer system runs at the start of each transaction in the process. With
    // no event due and a clock that does not move, it must allocate nothing. Other tests can have a
    // timer system with an event due, and its hook can run in a transaction of this test. Thus, the
    // test takes the smallest count of each side over several tries.
    [Test]
    public async Task AnEmptyTransactionWithNoEventDueAllocatesNothingMoreWithATimerSystem()
    {
        const int tries = 10;
        long without = SmallestBytes(tries);

        HandClock clock = new()
        {
            Now = new DateTime(year: 2026, month: 11, day: 28, hour: 0, minute: 0, second: 0, kind: DateTimeKind.Utc)
        };

        this.Keep(
            new SystemClockTimerSystem(
                now: () => clock.Now,
                handleException: static _ =>
                {
                }));

        long with = SmallestBytes(tries);

        await Assert.That(with).IsEqualTo(without);

        return;

        static long SmallestBytes(int tries)
        {
            const int transactions = 100;
            long smallest = long.MaxValue;

            for (int i = 0; i < tries; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();

                for (int j = 0; j < transactions; j++)
                {
                    Transaction.RunVoid(static () =>
                    {
                    });
                }

                smallest = Math.Min(val1: smallest, val2: GC.GetAllocatedBytesForCurrentThread() - before);
            }

            return smallest;
        }
    }
#endif

    // A DateTime that a test moves by hand, for the clock constructor of SystemClockTimerSystem.
    // A clock with a resolution gives its value in steps. Time moves at the first transaction in
    // each step and holds its value through the others, so the updates of Time are one per step.
    [Test]
    public async Task AClockWithAResolutionMovesTimeOncePerStep()
    {
        DateTime start = new(year: 2026, month: 11, day: 6, hour: 0, minute: 0, second: 0, kind: DateTimeKind.Utc);
        HandClock clock = new() { Now = start };

        SystemClockTimerSystem timers =
            this.Keep(
                new SystemClockTimerSystem(
                    now: () => clock.Now,
                    resolution: TimeSpan.FromMilliseconds(1),
                    handleException: static _ =>
                    {
                    }));

        List<DateTime> times = [];
        IListener listener = Operational.Updates(timers.Time).Listen(times.Add);

        for (int step = 1; step <= 5; step++)
        {
            clock.Now = start.AddTicks(step * 4 * TimeSpan.TicksPerMillisecond / 10);

            Transaction.RunVoid(static () =>
            {
            });
        }

        listener.Dispose();

        await Assert.That(times)
            .IsEquivalentTo(
                expected: [start.AddMilliseconds(1), start.AddMilliseconds(2)],
                ordering: CollectionOrdering.Matching);

        await Assert.That(timers.Time.Sample()).IsEqualTo(start.AddMilliseconds(2));
    }

    // The value rounds down. Thus, an alarm in a step fires in the first transaction whose value
    // gets to the next step, with its own time. The step is an hour and the alarm is half an hour after
    // the start. Thus, the timer thread, which waits for the alarm on the same clock, sleeps
    // through the test, and the test's own transaction fires the alarm.
    [Test]
    public async Task AnAlarmUnderAResolutionFiresInTheFirstTransactionThatReachesIt()
    {
        DateTime start = new(year: 2026, month: 11, day: 6, hour: 0, minute: 0, second: 0, kind: DateTimeKind.Utc);
        HandClock clock = new() { Now = start };

        SystemClockTimerSystem timers =
            this.Keep(
                new SystemClockTimerSystem(
                    now: () => clock.Now,
                    resolution: TimeSpan.FromHours(1),
                    handleException: static _ =>
                    {
                    }));

        DateTime alarmTime = start.AddMinutes(30);
        List<DateTime> alarms = [];
        IListener listener = timers.At(Cell.Constant(Maybe.Some(alarmTime))).Listen(alarms.Add);

        clock.Now = start.AddMinutes(45);

        Transaction.RunVoid(static () =>
        {
        });

        await Assert.That(alarms).IsEmpty();

        clock.Now = start.AddMinutes(70);

        Transaction.RunVoid(static () =>
        {
        });

        listener.Dispose();

        await Assert.That(alarms).IsEquivalentTo(expected: [alarmTime], ordering: CollectionOrdering.Matching);
        await Assert.That(timers.Time.Sample()).IsEqualTo(start.AddHours(1));
    }

    // Zero is the value as it is, which is what the constructors without a resolution give.
    [Test]
    public async Task AZeroResolutionReadsTheClockAsItIs()
    {
        DateTime start = new(year: 2026, month: 11, day: 6, hour: 0, minute: 0, second: 0, kind: DateTimeKind.Utc);
        HandClock clock = new() { Now = start.AddTicks(7) };

        SystemClockTimerSystem timers =
            this.Keep(
                new SystemClockTimerSystem(
                    now: () => clock.Now,
                    resolution: TimeSpan.Zero,
                    handleException: static _ =>
                    {
                    }));

        await Assert.That(timers.Time.Sample()).IsEqualTo(start.AddTicks(7));
    }

    [Test]
    public async Task ANegativeResolutionIsRefused()
    {
        TimeSpan negative = TimeSpan.FromTicks(-1);

        await Assert.That(() => this.Keep(new SecondsTimerSystem(resolution: negative, handleException: Ignore)))
            .Throws<ArgumentOutOfRangeException>();

        await Assert.That(() => this.Keep(new SystemClockTimerSystem(resolution: negative, handleException: Ignore)))
            .Throws<ArgumentOutOfRangeException>();

        await Assert.That(() => this.Keep(new UtcClockTimerSystem(resolution: negative, handleException: Ignore)))
            .Throws<ArgumentOutOfRangeException>();
    }

    // The seconds clock rounds in the ticks of its stopwatch. A resolution of one hour holds zero
    // for the length of a test, and the value as it is moves in a few milliseconds.
    [Test]
    public async Task TheSecondsClockRoundsItsStopwatch()
    {
        SecondsTimerSystem hourly =
            this.Keep(new SecondsTimerSystem(resolution: TimeSpan.FromHours(1), handleException: Ignore));

        SecondsTimerSystem raw = this.Keep(new SecondsTimerSystem(Ignore));

        Thread.Sleep(5);

        Transaction.RunVoid(static () =>
        {
        });

        await Assert.That(hourly.Time.Sample()).IsEqualTo(0.0);
        await Assert.That(raw.Time.Sample()).IsGreaterThan(0.0);
    }

    // The constructor with a resolution and no clock reads the local time, which a test cannot
    // move. A step of one day rounds that time down to midnight. The time as it is falls on
    // midnight to the tick in almost no run.
    [Test]
    public async Task TheSystemClockWithAResolutionRoundsTheLocalTime()
    {
        SystemClockTimerSystem dailyTimerSystem =
            this.Keep(new SystemClockTimerSystem(resolution: TimeSpan.FromDays(1), handleException: Ignore));

        Transaction.RunVoid(static () =>
        {
        });

        DateTime time = dailyTimerSystem.Time.Sample();

        await Assert.That(time.TimeOfDay).IsEqualTo(TimeSpan.Zero);
        await Assert.That(time.Kind).IsEqualTo(DateTimeKind.Local);
    }

    // The start hook of each transaction runs the timers that are due. A deadline that is far
    // away, or at infinity, has no interval in a TimeSpan. A hook that asked for that interval
    // failed each transaction in the process, the one that clears the deadline included.
    [Test]
    [Arguments(double.PositiveInfinity)]
    [Arguments(double.MaxValue)]
    [Arguments(1e15)]
    public async Task AFarDeadlineLeavesEachTransactionWorking(double far)
    {
        SecondsTimerSystem timers = this.Keep(new SecondsTimerSystem(Ignore));
        CellSink<Maybe<double>> deadlineCellSink = Cell.CreateSink<Maybe<double>>(Maybe.None);
        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();
        Cell<int> heldCell = otherStreamSink.Hold(0);
        List<double> alarms = [];

        using IListener listener = timers.At(deadlineCellSink).Listen(alarms.Add);

        deadlineCellSink.Send(Maybe.Some(far));
        otherStreamSink.Send(1);
        deadlineCellSink.Send(Maybe.None);
        otherStreamSink.Send(2);

        await Assert.That(heldCell.Sample()).IsEqualTo(2);
        await Assert.That(deadlineCellSink.Sample()).IsEqualTo(Maybe<double>.None);
        await Assert.That(alarms).IsEmpty();
    }

    // A far deadline is a wait of the longest interval on the timer thread. Before, the interval
    // went to WaitOne as it was, and WaitOne threw above about 24.8 days. The thread gave each throw
    // to the handler and tried again at once.
    [Test]
    [Arguments(double.PositiveInfinity)]
    [Arguments(double.MaxValue)]
    [Arguments(30.0 * 24 * 60 * 60)]
    public async Task AFarDeadlineGivesTheHandlerNothing(double ahead)
    {
        int[] handled = [0];
        SecondsTimerSystem timers = this.Keep(new SecondsTimerSystem(_ => Interlocked.Increment(ref handled[0])));
        CellSink<Maybe<double>> deadlineCellSink = Cell.CreateSink<Maybe<double>>(Maybe.None);

        using IListener listener = timers.At(deadlineCellSink).Listen(static _ =>
        {
        });

        deadlineCellSink.Send(Maybe.Some(timers.Time.Sample() + ahead));
        Thread.Sleep(300);

        await Assert.That(Volatile.Read(ref handled[0])).IsEqualTo(0);
    }

    // NaN is not in order with other times: the comparer puts it first, thus it is always due.
    // The transaction that gives it fails, and only that one.
    [Test]
    public async Task ANaNDeadlineIsRefusedInTheTransactionThatGivesIt()
    {
        SecondsTimerSystem timers = this.Keep(new SecondsTimerSystem(Ignore));
        CellSink<Maybe<double>> deadlineCellSink = Cell.CreateSink<Maybe<double>>(Maybe.None);
        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();
        Cell<int> heldCell = otherStreamSink.Hold(0);

        using IListener listener = timers.At(deadlineCellSink).Listen(static _ =>
        {
        });

        await Assert.That(() => deadlineCellSink.Send(Maybe.Some(double.NaN)))
            .ThrowsExactly<ArgumentOutOfRangeException>();

        otherStreamSink.Send(1);

        await Assert.That(deadlineCellSink.Sample()).IsEqualTo(Maybe<double>.None);
        await Assert.That(heldCell.Sample()).IsEqualTo(1);
    }

    // The hook finds a due timer with the comparer. Thus, a clock whose subtraction throws still
    // fires its alarms in a transaction, and the other transactions work. Its timer thread gives
    // each throw to the handler.
    [Test]
    public async Task ADueTimerFiresInATransactionAlsoWhenTheSubtractionThrows()
    {
        HandSecondsClock clock = new();
        int handled = 0;

        TimerSystem<double> timers =
            this.Keep(
                new TimerSystem<double>(
                    implementation: clock,
                    handleException: _ => Interlocked.Increment(ref handled)));

        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();
        Cell<int> heldCell = otherStreamSink.Hold(0);
        List<double> alarms = [];

        using IListener listener = timers.At(Cell.Constant(Maybe.Some(5.0))).Listen(alarms.Add);

        clock.NowValue = 6;
        otherStreamSink.Send(1);

        await Assert.That(alarms).IsEquivalentTo(expected: [5.0], ordering: CollectionOrdering.Matching);
        await Assert.That(heldCell.Sample()).IsEqualTo(1);
    }

    // The start hook sends a due alarm in a transaction of its own, at the start of whichever
    // transaction comes first after the deadline. A listener of the alarm that throws fails the
    // transaction of the alarm, and the exception goes to the handler. The transaction that
    // started has no relation to the alarm, and it commits.
    [Test]
    public async Task AnAlarmListenerThatThrowsGoesToTheHandlerAndNotToTheNextTransaction()
    {
        ScriptedClock clock = new();
        List<Exception> handled = [];
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem(handled.Add));
        InvalidOperationException thrown = new("The alarm listener throws.");

        using IListener timersListener = timers.At(Cell.Constant(Maybe.Some(5))).Listen(_ => throw thrown);

        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();
        Cell<int> heldCell = otherStreamSink.Hold(0);
        List<int> seen = [];
        using IListener otherListener = otherStreamSink.Listen(seen.Add);

        clock.MoveTo(6);
        otherStreamSink.Send(42);

        await Assert.That(heldCell.Sample()).IsEqualTo(42);
        await Assert.That(seen).IsEquivalentTo(expected: [42], ordering: CollectionOrdering.Matching);
        await Assert.That(handled).HasSingleItem();
        await Assert.That(handled[0]).IsSameReferenceAs(thrown);
    }

    // The same for a listener of the updates of Time. Time keeps its value when that send fails,
    // and the next transaction sends the time again.
    [Test]
    public async Task ATimeListenerThatThrowsGoesToTheHandlerAndNotToTheNextTransaction()
    {
        ScriptedClock clock = new();
        List<Exception> handled = [];
        TimerSystem<int> timers = this.Keep(clock.CreateTimerSystem(handled.Add));
        bool throwNext = true;
        List<int> times = [];

        using IListener listener = Operational.Updates(timers.Time).Listen(t =>
        {
            if (throwNext)
            {
                throwNext = false;
                throw new InvalidOperationException("The listener of Time throws.");
            }

            times.Add(t);
        });

        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();
        Cell<int> heldCell = otherStreamSink.Hold(0);

        clock.MoveTo(3);
        otherStreamSink.Send(1);

        // Before any other transaction: a sample opens one, and its hook sends the time again.
        int[] timesAfterTheFailure = [.. times];
        int handledAfterTheFailure = handled.Count;
        int heldAfterTheFailure = heldCell.Sample();

        otherStreamSink.Send(2);

        await Assert.That(heldAfterTheFailure).IsEqualTo(1);
        await Assert.That(timesAfterTheFailure).IsEmpty();
        await Assert.That(handledAfterTheFailure).IsEqualTo(1);
        await Assert.That(heldCell.Sample()).IsEqualTo(2);
        await Assert.That(times).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
        await Assert.That(timers.Time.Sample()).IsEqualTo(3);
    }

    // A disposal waits for the timer thread to end, and an alarm on that thread opens a
    // transaction. A disposal in a transaction thus waited for a thread that waited for its lock.
    // The stop now waits for the release of the lock, and no alarm gets to the graph after the
    // call.
    //
    // The test moves the clock only after the worker opens its transaction. Thus, the timer thread
    // always fires the alarm while the worker holds the lock. With a real clock, a slow start of
    // the worker let the start hook of its transaction give the alarm before the disposal.
    [Test]
    public async Task ADisposalInATransactionWhileAnAlarmFiresEnds()
    {
        TaskCompletionSource<bool> firing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FiringHandClock clock = new(firing);

        // Not kept for a disposal at the end of the test. Without the fix, that disposal waits for
        // the timer thread of the deadlock, and the run does not end.
        TimerSystem<double> timers = new(implementation: clock, handleException: Ignore);
        CellSink<Maybe<double>> deadlineCellSink = Cell.CreateSink<Maybe<double>>(Maybe.None);
        List<double> alarms = [];
        IListener listener = timers.At(deadlineCellSink).Listen(alarms.Add);
        bool[] firedInTheTransaction = [false];

        deadlineCellSink.Send(Maybe.Some(10.0));

        Thread worker =
            new(() =>
                Transaction.RunVoid(() =>
                {
                    opened.SetResult(true);

                    // The timer thread fires the alarm, and then waits for the lock of this
                    // transaction.
                    firedInTheTransaction[0] = firing.Task.Wait(TimeSpan.FromSeconds(10));
                    timers.Dispose();
                })) { IsBackground = true };

        worker.Start();

        await Assert.That(opened.Task.Wait(TimeSpan.FromSeconds(10))).IsTrue();

        clock.MoveTo(10.0);

        // Before the disposal of the listener, which needs the lock that a stopped worker holds.
        await Assert.That(worker.Join(TimeSpan.FromSeconds(10))).IsTrue();

        listener.Dispose();

        await Assert.That(firedInTheTransaction[0]).IsTrue();
        await Assert.That(alarms).IsEmpty();
    }

    private static void Ignore(Exception e)
    {
    }

    // A listener that fails the transaction that sends refused to the deadline. The two maps put
    // it after the listener of At in that transaction, which has thus set its timer before the
    // throw. The sequence of listeners at one rank is not a contract, and a listener directly on
    // the cell ran first.
    private static IListener ThrowAfterAt(Cell<Maybe<int>> deadlineCell, int refused) =>
        ThrowAfterAt(
            deadlineCell: deadlineCell,
            refused: refused,
            beforeThrow: static () =>
            {
            });

    // The same, with an action that runs in the transaction before the throw.
    private static IListener ThrowAfterAt(Cell<Maybe<int>> deadlineCell, int refused, Action beforeThrow) =>
        deadlineCell.Updates()
            .Map(static d => d)
            .Map(static d => d)
            .Listen(d =>
            {
                if (!d.Equals(Maybe.Some(refused)))
                {
                    return;
                }

                beforeThrow();

                throw new InvalidOperationException("The test fails this transaction.");
            });

    private sealed class HandClock
    {
        internal DateTime Now { get; set; }
    }

    // A clock in seconds that a test moves, whose subtraction always throws.
    private sealed class HandSecondsClock : TimerSystemImplementationBase<double>
    {
        public override double Now => this.NowValue;

        internal double NowValue { get; set; }

        protected override TimeSpan SubtractTimes(double first, double second) =>
            throw new InvalidOperationException("The test clock gives no interval.");
    }

    // A clock in seconds that a test moves, on the timer thread of the base. While a timer waits,
    // the thread reads the clock again after one millisecond. Thus, a move fires a due timer on that
    // thread at once. The event is set when the callback of a timer starts.
    private sealed class FiringHandClock(in TaskCompletionSource<bool> firing) : ITimerSystemImplementation<double>
    {
        private readonly PollingClock clock = new();
        private readonly TaskCompletionSource<bool> firing = firing;

        public double Now => this.clock.Now;

        public void Start(Action<Exception> handleException) => this.clock.Start(handleException);

        public void Stop() => this.clock.Stop();

        public ITimerHandle SetTimer(double time, Action callback) =>
            this.clock.SetTimer(
                time: time,
                callback: () =>
                {
                    this.firing.TrySetResult(true);
                    callback();
                });

        public void RunTimersTo(double now) => this.clock.RunTimersTo(now);

        internal void MoveTo(double now) => this.clock.MoveTo(now);

        private sealed class PollingClock : TimerSystemImplementationBase<double>
        {
            private double now;

            public override double Now => Volatile.Read(ref this.now);

            internal void MoveTo(double now) => Volatile.Write(location: ref this.now, value: now);

            protected override TimeSpan SubtractTimes(double first, double second) =>
                first > second ? TimeSpan.FromMilliseconds(1) : TimeSpan.Zero;
        }
    }

    // A clock on the base, with the thread of the base, for the tests of that thread.
    private sealed class StopwatchClock : TimerSystemImplementationBase<double>
    {
        private readonly Stopwatch stopwatch = Stopwatch.StartNew();

        public override double Now => this.stopwatch.Elapsed.TotalSeconds;

        protected override TimeSpan SubtractTimes(double first, double second) => TimeSpan.FromSeconds(first - second);
    }

    // The clock that the Time page gave before 6.2.0, for code that copied it. It fires a timer two times where two are
    // due.
    private sealed class CopyClock : ITimerSystemImplementation<double>
    {
        private readonly List<CopyTimer> timers = [];

        public double Now { get; private set; }

        /// <summary>Gets the number of the calls of a callback.</summary>
        internal int Fires { get; private set; }

        public void Start(Action<Exception> handleException)
        {
        }

        public void Stop()
        {
        }

        public ITimerHandle SetTimer(double time, Action callback)
        {
            CopyTimer timer = new(time: time, callback: callback);
            this.timers.Add(timer);

            return timer;
        }

        public void RunTimersTo(double now)
        {
            CopyTimer[] due = [.. this.timers.Where(timer => !timer.IsCanceled && timer.Time <= now)];

            foreach (CopyTimer timer in due)
            {
                this.timers.Remove(timer);
                this.Fires++;
                timer.Fire();
            }
        }

        internal TimerSystem<double> CreateTimerSystem(Action<Exception> handleException) =>
            new(implementation: this, handleException: handleException);

        internal void AdvanceTo(double now)
        {
            this.Now = now;
            this.RunTimersTo(now);
        }

        private sealed class CopyTimer(in double time, in Action callback) : ITimerHandle
        {
            private readonly Action callback = callback;

            public double Time { get; } = time;

            public bool IsCanceled { get; private set; }

            public void Cancel() => this.IsCanceled = true;

            public void Dispose() => this.Cancel();

            internal void Fire() => this.callback();
        }
    }

    // A clock that a test moves, which fires its timers in a sequence that the test selects.
    private sealed class ScriptedClock : ITimerSystemImplementation<int>
    {
        private readonly List<ScriptedTimer> timers = [];

        public int Now { get; private set; }

        /// <summary>Gets a value that is true when RunTimersTo fires the latest timer first.</summary>
        internal bool FireLatestFirst { get; init; }

        /// <summary>Gets the time of a timer that RunTimersTo does not fire, or None.</summary>
        internal Maybe<int> HoldBack { get; init; } = Maybe.None;

        /// <summary>Gets a value that is true after Stop.</summary>
        internal bool Stopped { get; private set; }

        /// <summary>
        ///     Gets the number of the cancel that throws after it cancels its timer, or 0
        ///     where no cancel throws.
        /// </summary>
        internal int ThrowingCancel { get; init; }

        /// <summary>
        ///     Gets a value that is true when the cancel that throws does not cancel its
        ///     timer.
        /// </summary>
        internal bool ThrowBeforeCancel { get; init; }

        private int cancels;

        public void Start(Action<Exception> handleException)
        {
        }

        public void Stop() => this.Stopped = true;

        public ITimerHandle SetTimer(int time, Action callback)
        {
            ScriptedTimer timer = new(clock: this, time: time, callback: callback);
            this.timers.Add(timer);
            return timer;
        }

        public void RunTimersTo(int now)
        {
            ScriptedTimer[] due =
            [
                .. this.timers.Where(timer =>
                    !timer.Canceled && timer.Time <= now && !this.HoldBack.Equals(Maybe.Some(timer.Time)))
            ];

            if (this.FireLatestFirst)
            {
                Array.Reverse(due);
            }

            foreach (ScriptedTimer timer in due)
            {
                this.timers.Remove(timer);
                timer.Fire();
            }
        }

        internal TimerSystem<int> CreateTimerSystem() =>
            new(
                implementation: this,
                handleException: static _ =>
                {
                });

        internal TimerSystem<int> CreateTimerSystem(Action<Exception> handleException) =>
            new(implementation: this, handleException: handleException);

        /// <summary>Moves the clock and opens no transaction.</summary>
        internal void MoveTo(int now) => this.Now = now;

        /// <summary>
        ///     Moves the clock, and opens a transaction. The timer system reads the clock
        ///     at the start of a transaction.
        /// </summary>
        internal void AdvanceTo(int now)
        {
            this.Now = now;

            Transaction.RunVoid(static () =>
            {
            });
        }

        /// <summary>Fires the timer that RunTimersTo kept back, out of any transaction.</summary>
        internal void FireHeldBackTimer()
        {
            ScriptedTimer timer = this.timers.Single(t => this.HoldBack.Equals(Maybe.Some(t.Time)));
            this.timers.Remove(timer);
            timer.Fire();
        }

        /// <summary>
        ///     Fires each timer that RunTimersTo kept back, in the sequence of their sets.
        /// </summary>
        internal void FireHeldBackTimers()
        {
            ScriptedTimer[] heldBack = [.. this.timers.Where(t => this.HoldBack.Equals(Maybe.Some(t.Time)))];

            foreach (ScriptedTimer timer in heldBack)
            {
                this.timers.Remove(timer);
                timer.Fire();
            }
        }

        // The exception of this cancel, or null where it does not throw.
        private InvalidOperationException? CountCancel()
        {
            this.cancels++;

            return this.cancels == this.ThrowingCancel ? new InvalidOperationException($"cancel {this.cancels}") : null;
        }

        private sealed class ScriptedTimer(ScriptedClock clock, int time, Action callback) : ITimerHandle
        {
            // ReSharper disable once ReplaceWithPrimaryConstructorParameter - This field is needed
            // so callback is not captured into a mutable variable.
            private readonly Action callback = callback;

            // ReSharper disable once ReplaceWithPrimaryConstructorParameter - The same, for clock.
            private readonly ScriptedClock clock = clock;

            public int Time { get; } = time;

            public bool Canceled { get; private set; }

            public void Cancel()
            {
                InvalidOperationException? failure = this.clock.CountCancel();

                if (failure != null && this.clock.ThrowBeforeCancel)
                {
                    throw failure;
                }

                this.Canceled = true;

                if (failure != null)
                {
                    throw failure;
                }
            }

            public void Dispose() => this.Canceled = true;

            internal void Fire() => this.callback();
        }
    }
}
