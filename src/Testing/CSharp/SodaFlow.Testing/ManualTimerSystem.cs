using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using JetBrains.Annotations;
using SodaFlow.Functional;
using SodaFlow.Time;

namespace SodaFlow.Testing;

/// <summary>
///     A timer system for tests. Its clock moves only when the test calls
///     <see cref="AdvanceTo" />. Thus, a test of code that uses time does not
///     sleep, and its result does not change from one run to the next.
/// </summary>
/// <typeparam name="T">
///     The type used to express a point in time, such as <c>int</c>,
///     <c>double</c>, or <see cref="DateTime" />.
/// </typeparam>
/// <remarks>
///     <para>
///         Give this object to the code under test as its
///         <see cref="ITimerSystem{T}" />. The alarms, <see cref="Time" />, and
///         <c>Debounce</c> then operate as with a real clock.
///     </para>
///     <para>
///         The construction installs a hook that runs at the start of each
///         transaction in the process. Dispose of each instance at the end of its
///         test.
///     </para>
/// </remarks>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public sealed class ManualTimerSystem<T> : ITimerSystem<T>
    where T : IComparable<T>
{
    private readonly ManualClock clock;

    // The exceptions that the timer system gave to its handler. AdvanceTo throws them. Code that holds
    // the lock on this list uses it.
    private readonly List<Exception> failures = [];

    private readonly TimerSystem<T> timerSystem;

    private bool isDisposed;

    /// <summary>
    ///     Initializes a new instance of the <see cref="ManualTimerSystem{T}" />
    ///     class, with its clock at <paramref name="start" />.
    /// </summary>
    /// <param name="start">The time of the clock at the start.</param>
    public ManualTimerSystem(T start)
    {
        this.clock = new ManualClock(start);
        this.timerSystem = new TimerSystem<T>(implementation: this.clock, handleException: this.Fail);
    }

    /// <inheritdoc />
    /// <remarks>
    ///     <see cref="Time" /> changes only in <see cref="AdvanceTo" />, one time
    ///     for each alarm on the way and one time at the target. An advance to the
    ///     time that the clock holds gives no update.
    /// </remarks>
    public Behavior<T> Time => this.timerSystem.Time;

    /// <summary>
    ///     Moves the clock to <paramref name="time" />, and fires each alarm on the
    ///     way.
    /// </summary>
    /// <param name="time">
    ///     The time to move to. It must not be before the time of the clock.
    /// </param>
    /// <remarks>
    ///     <para>
    ///         The clock stops at each alarm on the way, in the order of time. Each
    ///         stop runs a transaction of its own, in which <see cref="Time" /> is
    ///         the time of the alarm. Thus, an alarm that sets the next alarm, as a
    ///         repeating timer does, fires each time on the way. Then the clock
    ///         moves to <paramref name="time" /> in one more transaction.
    ///     </para>
    ///     <para>
    ///         An exception from a listener goes to the handler of a real timer
    ///         system. Here, it comes out of this method, and the clock stays at the
    ///         time of the transaction that failed. Thus, a failed assertion in a
    ///         listener fails the test. An exception from a transaction outside
    ///         this method comes out of the next call, before the clock moves. Two
    ///         or more exceptions come in an <see cref="AggregateException" />.
    ///     </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     <paramref name="time" /> is before the time of the clock.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    ///     A transaction is open. This method runs transactions of its own.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    ///     The timer system is disposed.
    /// </exception>
    public void AdvanceTo(T time)
    {
        if (this.isDisposed)
        {
            throw new ObjectDisposedException(this.GetType().FullName);
        }

        if (Transaction.IsActive())
        {
            throw new InvalidOperationException(
                "AdvanceTo runs transactions of its own. Call it with no transaction open.");
        }

        if (Comparer<T>.Default.Compare(x: time, y: this.clock.Now) < 0)
        {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(time),
                actualValue: time,
                message: "The time is before the time of the clock, and a clock does not go back.");
        }

        this.ThrowFailures();

        // The callback of each timer opens the transaction of its alarm. The timer system reads the
        // clock at the start of that transaction, thus Time is the time of the alarm in it.
        while (this.clock.MoveToFirstDue(time))
        {
            this.clock.RunTimersTo(this.clock.Now);
            this.ThrowFailures();
        }

        this.clock.MoveTo(time);

        // The timer system reads the clock when a transaction starts.
        Transaction.RunVoid(static () =>
        {
        });

        this.ThrowFailures();
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="deadline" /> is null.
    /// </exception>
    public Stream<T> At(Cell<Maybe<T>> deadline)
    {
        ThrowHelper.ThrowIfNull(argument: deadline, paramName: nameof(deadline));

        return this.timerSystem.At(deadline);
    }

    /// <summary>
    ///     Stops the timer system, and removes its hook from the transactions.
    ///     After this, <see cref="Time" /> does not move, and no alarm fires.
    /// </summary>
    /// <remarks>
    ///     A second call does nothing. This drops each exception that
    ///     <see cref="AdvanceTo" /> did not throw.
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    public void Dispose()
    {
        if (this.isDisposed)
        {
            return;
        }

        this.isDisposed = true;
        this.timerSystem.Dispose();
    }

    // The handler of the timer system. It must not throw, because it runs in the hook at the start of a
    // transaction. Thus, it keeps the exception for AdvanceTo.
    private void Fail(Exception exception)
    {
        lock (this.failures)
        {
            this.failures.Add(exception);
        }
    }

    // One exception comes out as it is, with its stack trace. Two or more come in one exception.
    private void ThrowFailures()
    {
        Exception[] thrown;

        lock (this.failures)
        {
            if (this.failures.Count == 0)
            {
                return;
            }

            thrown = [.. this.failures];
            this.failures.Clear();
        }

        if (thrown.Length == 1)
        {
            ExceptionDispatchInfo.Capture(thrown[0]).Throw();
        }

        throw new AggregateException(thrown);
    }

    // The clock and the timers below the timer system. Only AdvanceTo moves the clock. A transaction
    // can start on any thread, and the timer system then calls RunTimersTo there. Thus, a lock guards
    // the fields, and each callback runs out of the lock.
    private sealed class ManualClock(in T start) : ITimerSystemImplementation<T>
    {
        private readonly object gate = new();

        // In the order of time, and in the order of arrival for one time.
        private readonly SortedSet<ManualTimer> timers = new(new TimerComparer());

        private long nextSeq;

        private T now = start;

        private bool isStopped;

        public T Now
        {
            get
            {
                lock (this.gate)
                {
                    return this.now;
                }
            }
        }

        // Nothing waits. The clock moves only in AdvanceTo.
        public void Start(Action<Exception> handleException)
        {
        }

        public void Stop()
        {
            lock (this.gate)
            {
                this.isStopped = true;
                this.timers.Clear();
            }
        }

        public ITimerHandle SetTimer(T time, Action callback)
        {
            lock (this.gate)
            {
                // A timer after the stop never fires. The contract of the interface asks for this
                // exception.
                if (this.isStopped)
                {
                    throw new ObjectDisposedException(typeof(ManualTimerSystem<T>).FullName);
                }

                ManualTimer timer = new(clock: this, time: time, seq: this.nextSeq++, callback: callback);
                this.timers.Add(timer);

                return timer;
            }
        }

        // One timer at a time, removed before it fires. The callback opens a transaction, and the
        // timer system calls this method again at its start. Thus, each timer fires one time.
        public void RunTimersTo(T time)
        {
            while (this.TakeDue(time) is { } timer)
            {
                timer.Fire();
            }
        }

        // Moves the clock to the first timer at or before time, and gives true. It gives false when no
        // timer is due by then. A timer before the clock leaves the clock where it is.
        internal bool MoveToFirstDue(T time)
        {
            lock (this.gate)
            {
                if (this.timers.Count == 0)
                {
                    return false;
                }

                // ReSharper disable once NullableWarningSuppressionIsUsed - The set holds at least one timer.
                ManualTimer first = this.timers.Min!;

                if (Comparer<T>.Default.Compare(x: first.Time, y: time) > 0)
                {
                    return false;
                }

                if (Comparer<T>.Default.Compare(x: first.Time, y: this.now) > 0)
                {
                    this.now = first.Time;
                }

                return true;
            }
        }

        internal void MoveTo(T time)
        {
            lock (this.gate)
            {
                this.now = time;
            }
        }

        private ManualTimer? TakeDue(T time)
        {
            lock (this.gate)
            {
                if (this.timers.Count == 0)
                {
                    return null;
                }

                // ReSharper disable once NullableWarningSuppressionIsUsed - The set holds at least one timer.
                ManualTimer first = this.timers.Min!;

                if (Comparer<T>.Default.Compare(x: first.Time, y: time) > 0)
                {
                    return null;
                }

                this.timers.Remove(first);

                return first;
            }
        }

        private void Cancel(ManualTimer timer)
        {
            lock (this.gate)
            {
                this.timers.Remove(timer);
            }
        }

        // A disposal has the same result as a cancel. A cancel after the timer fired does nothing.
        private sealed class ManualTimer(in ManualClock clock, in T time, in long seq, in Action callback)
            : ITimerHandle
        {
            private readonly Action callback = callback;
            private readonly ManualClock clock = clock;

            internal T Time { get; } = time;

            internal long Seq { get; } = seq;

            public void Cancel() => this.clock.Cancel(this);

            public void Dispose() => this.Cancel();

            internal void Fire() => this.callback();
        }

        private sealed class TimerComparer : IComparer<ManualTimer>
        {
            public int Compare(ManualTimer? x, ManualTimer? y)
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

                int timeComparison = Comparer<T>.Default.Compare(x: x.Time, y: y.Time);
                return timeComparison != 0 ? timeComparison : x.Seq.CompareTo(value: y.Seq);
            }
        }
    }
}
