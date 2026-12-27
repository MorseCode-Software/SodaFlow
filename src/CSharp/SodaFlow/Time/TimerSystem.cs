using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow.Time;

// Alarms get to the graph through a Transaction.OnStart handler that the constructor installs.
// When a transaction starts, the handler reads the current time, runs each timer that is due,
// and sends the alarms.
/// <summary>
///     A timer system built on an <see cref="ITimerSystemImplementation{T}" />,
///     which supplies the clock and the wait mechanism. This class gives the FRP.
/// </summary>
/// <typeparam name="T">The type used to express a point in time.</typeparam>
/// <remarks>
///     Alarms get to the graph when a transaction starts. At that time, the timer
///     system reads the current time and sends each alarm that is due. It sends
///     the alarms that became due at the same time together, and alarms at
///     different times in different transactions.
///     Use <see cref="SystemClockTimerSystem" /> or
///     <see cref="SecondsTimerSystem" /> unless a different clock is
///     necessary, and then derive from
///     <see cref="TimerSystemImplementationBase{T}" /> and give it here.
/// </remarks>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public class TimerSystem<T> : ITimerSystem<T>
    where T : IComparable<T>
{
    // The timer system itself is in Core, and the F# package uses the same one. This class gives
    // its public surface, with Maybe as the optional type.
    private readonly TimerSystemInternal<T, ITimerHandle> timerSystem;

    /// <summary>
    ///     Initializes a new instance of the <see cref="TimerSystem{T}" /> class over
    ///     the given implementation, starting it immediately.
    /// </summary>
    /// <param name="implementation">The clock and waiting mechanism to build on.</param>
    /// <param name="handleException">
    ///     Called with each exception from a wait for a timer, and from a timer that
    ///     fires. Also called with an exception from
    ///     <see cref="ITimerHandle.Cancel" /> of a timer that a new deadline replaces.
    /// </param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="implementation" /> or <paramref name="handleException" />
    ///     is null.
    /// </exception>
    /// <remarks>
    ///     Construction starts the implementation. The timer system then operates at
    ///     the start of each transaction in the process until <see cref="Dispose" />.
    ///     Thus, make one timer system for the process, or dispose each one when its
    ///     work is complete.
    /// </remarks>
    public TimerSystem(ITimerSystemImplementation<T> implementation, Action<Exception> handleException)
    {
        ThrowHelper.ThrowIfNull(argument: implementation, paramName: nameof(implementation));
        ThrowHelper.ThrowIfNull(argument: handleException, paramName: nameof(handleException));

        this.timerSystem =
            new TimerSystemInternal<T, ITimerHandle>(
                implementation: new Implementation(implementation),
                comparer: Comparer<T>.Default,
                handleException: handleException);
    }

    /// <inheritdoc />
    public Behavior<T> Time => this.timerSystem.Time;

    /// <summary>
    ///     Stops the timer system and its implementation. After this,
    ///     <see cref="Time" /> does not move, and no alarm fires.
    /// </summary>
    /// <remarks>
    ///     This drops an event that is due and not sent. A second call does nothing.
    ///     A call from the listener of an alarm is safe.
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    public void Dispose()
    {
        // This removes the transaction handler. A call from the listener of an alarm is safe,
        // because the implementation does not wait for its own thread.
        this.timerSystem.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="deadline" /> is null.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     <paramref name="deadline" /> holds a time that is not in order with any
    ///     other time, such as NaN.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    ///     <paramref name="deadline" /> holds a time, and the timer system is
    ///     disposed.
    /// </exception>
    public Stream<T> At(Cell<Maybe<T>> deadline)
    {
        ThrowHelper.ThrowIfNull(argument: deadline, paramName: nameof(deadline));

        return this.timerSystem.At(
            deadlineCell: deadline,
            read: static m => m.Match(onSome: MaybeInternal.Some, onNone: static () => MaybeInternal<T>.None));
    }

    // Passes each member that the Core timer system uses to the public implementation.
    private sealed class Implementation(in ITimerSystemImplementation<T> implementation)
        : ITimerSystemImplementationInternal<T, ITimerHandle>
    {
        private readonly ITimerSystemImplementation<T> implementation = implementation;

        public T Now => this.implementation.Now;

        public void Start(Action<Exception> handleException) => this.implementation.Start(handleException);

        public void Stop() => this.implementation.Stop();

        public ITimerHandle SetTimer(T time, Action callback) =>
            this.implementation.SetTimer(time: time, callback: callback);

        public void Cancel(ITimerHandle timer) => timer.Cancel();

        public void RunTimersTo(T time) => this.implementation.RunTimersTo(time);
    }
}
