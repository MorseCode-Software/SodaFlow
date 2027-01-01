using System;
using System.Collections.Generic;
using System.Threading;

namespace SodaFlow;

/// <summary>
///     The scheduling of the timer system implementations: it puts the timers in
///     order, waits on a thread of its own, and fires them.
/// </summary>
/// <remarks>
///     The <c>TimerSystemImplementationBase</c> of each language package gives
///     this object its clock, and passes each member of the implementation to it.
///     Before, each package had a copy of this code.
/// </remarks>
/// <typeparam name="T">The type used to express a point in time.</typeparam>
internal sealed class TimerScheduler<T>
{
    // The longest wait of the timer thread, 1,000 seconds. A wait ends at a change of the timers,
    // thus a longer wait gains nothing. A constant, because a static field of a generic type is one
    // field for each type argument.
    private const int LongestWaitMilliseconds = 1_000_000;

    // The longest wait while a timer is set, 10 seconds. A clock can jump forward during a wait, for
    // example at the start of daylight saving time. The interval of the wait comes from the clock before
    // the jump. Thus, a timer that the jump made due waits for the rest of that interval. Before, that
    // was up to 1,000 seconds. The cost is one wake each 10 seconds, only while a timer is set.
    private const int LongestWaitWithATimerMilliseconds = 10_000;

    // The wait after a throw on the timer thread, one second. A clock that throws at each read then
    // does not use a core.
    private const int WaitAfterAThrowMilliseconds = 1_000;

    private readonly IComparer<T> comparer;
    private readonly object lockObject = new();
    private readonly Func<T> now;
    private readonly Func<T, T, TimeSpan> subtractTimes;
    private readonly SortedSet<ScheduledTimer<T>> timers;

    // A change to the timer set signals this, to wake the timer thread. The thread then calculates
    // the new wait. This is an AutoResetEvent, and not a CancellationTokenSource. A signal latches
    // after the thread calculates its wait and before that wait starts. Thus, the next wait
    // returns immediately, and does not sleep through the change. The previous code allocated a
    // new CancellationTokenSource at each step, and disposed of none of them.
    private readonly AutoResetEvent timersChanged = new(false);

    private long nextSeq;

    // Set by Stop, with the lock. The timer thread reads it at each step, out of the lock, thus
    // it is volatile.
    private volatile bool stopped;

    // The thread that Start made, for Stop to wait for. Null before Start.
    private Thread? timerThread;

    // True while the set holds a timer. The flag is a copy of the set's count for the one reader
    // out of the lock. Code in the lock reads the set, not the flag. Each change of the set
    // writes the flag in the same lock: TryAdd, TimeUntilNext when a timer fires, and Remove.
    // RunTimersTo reads the flag out of the lock, and skips the lock in a transaction with no
    // timer set, which is most of them. A timer that a different thread adds at that moment
    // fires from the timer thread, or at the next transaction.
    private volatile bool hasTimers;

    /// <summary>Makes a scheduler over a clock.</summary>
    /// <param name="comparer">Puts two times in order.</param>
    /// <param name="now">Gives the current time. The timer thread reads it at each step.</param>
    /// <param name="subtractTimes">Gives the interval from its second time to its first.</param>
    internal TimerScheduler(IComparer<T> comparer, Func<T> now, Func<T, T, TimeSpan> subtractTimes)
    {
        this.comparer = comparer;
        this.now = now;
        this.subtractTimes = subtractTimes;
        this.timers = new SortedSet<ScheduledTimer<T>>(new TimerComparer(comparer));
    }

    /// <summary>Gives the number of the next timer.</summary>
    internal long NextSeq()
    {
        using (InnerLock.Enter(this.lockObject))
        {
            // The number breaks a tie between two timers of one time. A wrap puts a new timer before
            // each older timer, thus the increment checks for an overflow.
            return checked(this.nextSeq++);
        }
    }

    /// <summary>
    ///     Adds <paramref name="timer" />, and wakes the timer thread. Gives false,
    ///     and adds nothing, after <see cref="Stop" />.
    /// </summary>
    internal bool TryAdd(ScheduledTimer<T> timer)
    {
        // A time that is not a number is not in order with the other times. The comparer puts it
        // before each of them, thus it is always the first timer and never stops being due. The
        // refusal fails only the transaction that set it.
        if (timer.Time is double.NaN or float.NaN)
        {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(timer),
                message: "The time of a timer cannot be NaN.");
        }

        using (InnerLock.Enter(this.lockObject))
        {
            // In the lock, because Stop sets the flag in it.
            if (this.stopped)
            {
                return false;
            }

            this.timers.Add(timer);
            this.hasTimers = true;

            // Signaled in the lock, because the timer thread disposes the event in the lock when
            // it ends, and a signal after that throws. The initial code signaled out of the lock,
            // because its CancellationTokenSource ran its callbacks synchronously. An
            // AutoResetEvent runs nothing, thus the lock is safe here.
            this.timersChanged.Set();
        }

        return true;
    }

    /// <summary>Removes <paramref name="timer" />, so that it does not fire.</summary>
    internal void Remove(ScheduledTimer<T> timer)
    {
        // This does not signal the timer thread, on purpose. A signal to calculate a deadline that
        // moved forward gains nothing, and with an AutoResetEvent it has a cost. The signal of the
        // TryAdd that replaces this timer latches for the next wait. Thus, one replacement causes
        // the thread to calculate one time, and not two times.
        using (InnerLock.Enter(this.lockObject))
        {
            this.timers.Remove(timer);
            this.hasTimers = this.timers.Count > 0;
        }
    }

    /// <summary>
    ///     Fires each timer at or before <paramref name="time" />, on the calling
    ///     thread.
    /// </summary>
    internal void RunTimersTo(T time)
    {
        // The start hook of each transaction calls this. Thus, it compares the times and does not
        // subtract them, because only the timer thread needs an interval. A subtraction can throw,
        // for example for a deadline at infinity. A throw here fails each transaction in the
        // process, the transaction that removes that deadline included.
        if (!this.hasTimers)
        {
            return;
        }

        while (true)
        {
            ScheduledTimer<T> fired;

            using (InnerLock.Enter(this.lockObject))
            {
                // A stopped implementation fires nothing.
                if (this.stopped || this.timers.Count < 1)
                {
                    return;
                }

                // ReSharper disable once NullableWarningSuppressionIsUsed - The set holds at least one timer, thus
                // Min is not null.
                fired = this.timers.Min!;

                if (this.comparer.Compare(x: fired.Time, y: time) > 0)
                {
                    return;
                }

                this.timers.Remove(fired);
                this.hasTimers = this.timers.Count > 0;
            }

            fired.Callback();
        }
    }

    /// <summary>Starts the timer thread.</summary>
    /// <param name="handleException">
    ///     Called with each exception from a wait for a timer, and from a timer that
    ///     fires.
    /// </param>
    internal void Start(Action<Exception> handleException)
    {
        // A dedicated thread, and not the thread pool.
        //
        // No other code fires alarms. The transaction hook calls RunTimersTo, but only when a
        // transaction starts. Thus, code that only waits is dependent on this loop. A run on the
        // pool made that dependency dangerous for liveness. Each step needed a pool thread: one
        // time to start, and again for each Task.Delay continuation. A cancellation only put that
        // continuation in the queue. With a full pool the loop never ran, and no alarm fired.
        //
        // To reproduce it, fill the pool with blocking work. Eight of eight runs then sent zero
        // events after a wait of two seconds, for alarms one hundred milliseconds in the future.
        // With a pool that was not full, zero of eight runs did that. CI gave the same result:
        // always zero events, and not an incorrect count. That is the signature of timers that
        // never fire, and not of a miscount.
        //
        // Pool work cannot starve a background thread, and WaitOne is the timed wait and the
        // wake. StreamListenerManager takes this approach for its sweeper.
        Thread thread =
            new(() =>
            {
                while (!this.stopped)
                {
                    try
                    {
                        TimeSpan waitTime = this.TimeUntilNext(this.now());

                        if (waitTime > TimeSpan.Zero)
                        {
                            this.timersChanged.WaitOne(WaitMilliseconds(waitTime));
                        }
                    }
                    catch (Exception e)
                    {
                        handleException(e);

                        // Before, the thread tried again with no wait. A clock that threw at each
                        // read then gave the handler hundreds of thousands of calls each second. Stop
                        // signals the event, thus this wait does not delay a stop.
                        this.timersChanged.WaitOne(WaitAfterAThrowMilliseconds);
                    }
                }

                // The thread ends the event. TryAdd signals it only in the lock and only before
                // the stop, thus nothing signals it after this.
                using (InnerLock.Enter(this.lockObject))
                {
                    this.timersChanged.Dispose();
                }
            }) { Name = "SodaFlow Timer Thread", IsBackground = true };

        this.timerThread = thread;
        thread.Start();
    }

    /// <summary>
    ///     Stops the timer thread. After this, no timer fires, and a second call does
    ///     nothing.
    /// </summary>
    internal void Stop()
    {
        using (InnerLock.Enter(this.lockObject))
        {
            if (this.stopped)
            {
                return;
            }

            this.stopped = true;
            this.timersChanged.Set();
        }

        // A wait for the thread, so that no timer fires after this returns. Not from the thread
        // itself: the listener of an alarm runs on it, and a disposal there must not wait for it.
        if (this.timerThread is { } thread && thread != Thread.CurrentThread)
        {
            thread.Join();
        }
    }

    /// <summary>
    ///     Gives the milliseconds that the timer thread waits for
    ///     <paramref name="interval" />: at least one, at most the longest wait,
    ///     and rounded up.
    /// </summary>
    /// <remarks>
    ///     WaitOne throws above <see cref="int.MaxValue" /> milliseconds, about
    ///     24.8 days. Before, the thread then gave each throw to the handler and
    ///     tried again at once, which used one core. WaitOne also cuts an interval
    ///     to whole milliseconds. Thus, an interval of less than one millisecond
    ///     waited for no time. Under a clock resolution, the thread then did the
    ///     same until the clock got to its next step.
    /// </remarks>
    internal static int WaitMilliseconds(TimeSpan interval) =>
        interval.TotalMilliseconds >= LongestWaitMilliseconds
            ? LongestWaitMilliseconds
            : (int)Math.Max(val1: 1.0, val2: Math.Ceiling(interval.TotalMilliseconds));

    private TimeSpan TimeUntilNext(T time)
    {
        while (true)
        {
            ScheduledTimer<T>? fired = null;
            TimeSpan waitTime;

            using (InnerLock.Enter(this.lockObject))
            {
                // A stopped implementation fires nothing.
                if (this.stopped || this.timers.Count < 1)
                {
                    waitTime = TimeSpan.FromMilliseconds(LongestWaitMilliseconds);
                }
                else
                {
                    // Min is a property of the set. First is the LINQ method, which allocates an
                    // enumerator at each call, and this runs at each wake of the timer thread.
                    // ReSharper disable once NullableWarningSuppressionIsUsed - The set holds at least one timer, thus
                    // Min is not null.
                    ScheduledTimer<T> timer = this.timers.Min!;
                    waitTime = this.subtractTimes(arg1: timer.Time, arg2: time);

                    if (waitTime > TimeSpan.FromMilliseconds(LongestWaitWithATimerMilliseconds))
                    {
                        waitTime = TimeSpan.FromMilliseconds(LongestWaitWithATimerMilliseconds);
                    }
                    else if (waitTime <= TimeSpan.Zero)
                    {
                        waitTime = TimeSpan.Zero;
                        fired = timer;
                        this.timers.Remove(fired);
                        this.hasTimers = this.timers.Count > 0;
                    }
                }
            }

            if (fired != null)
            {
                fired.Callback();
            }
            else
            {
                return waitTime;
            }
        }
    }

    // In the sequence of time, and in the sequence of construction for one time.
    private sealed class TimerComparer(in IComparer<T> comparer) : IComparer<ScheduledTimer<T>>
    {
        private readonly IComparer<T> comparer = comparer;

        public int Compare(ScheduledTimer<T>? x, ScheduledTimer<T>? y)
        {
            if (ReferenceEquals(objA: x, objB: y))
            {
                return 0;
            }

            if (x is null)
            {
                return -1;
            }

            if (y is null)
            {
                return 1;
            }

            int timeComparison = this.comparer.Compare(x: x.Time, y: y.Time);
            return timeComparison != 0 ? timeComparison : x.Seq.CompareTo(value: y.Seq);
        }
    }
}
