using System;
using System.Collections.Generic;
using System.Linq;
using SodaFlow.Time;

namespace SodaFlow.Samples.Bounce.ViewModels.Tests;

/// <summary>
///     A clock that moves only when a test moves it. Thus, no test waits, and a
///     test always gives the same result.
/// </summary>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class ManualClock : ITimerSystemImplementation<double>
{
    private readonly List<ManualTimer> timers = [];

    /// <inheritdoc />
    public double Now { get; private set; }

    /// <inheritdoc />
    public void Start(Action<Exception> handleException)
    {
    }

    /// <inheritdoc />
    public void Stop()
    {
    }

    /// <inheritdoc />
    public ITimerHandle SetTimer(double time, Action callback)
    {
        ManualTimer timer = new(time: time, callback: callback);
        this.timers.Add(timer);

        return timer;
    }

    /// <inheritdoc />
    public void RunTimersTo(double now)
    {
        // This is a copy, because a callback can set a timer.
        ManualTimer[] due =
            [.. this.timers.Where(timer => !timer.IsCanceled && timer.Time <= now).OrderBy(static timer => timer.Time)];

        foreach (ManualTimer timer in due)
        {
            this.timers.Remove(timer);
            timer.Fire();
        }
    }

    /// <summary>
    ///     Moves the clock forward. It stops at the time of each timer, thus each
    ///     alarm gets to the graph at the moment that the graph calculated.
    /// </summary>
    internal void Advance(double seconds)
    {
        double end = this.Now + seconds;

        while (this.NextTimer(end) is { } timer)
        {
            this.MoveTo(Math.Max(val1: timer.Time, val2: this.Now));
        }

        this.MoveTo(end);
    }

    private ManualTimer? NextTimer(double end) =>
        this.timers.Where(timer => !timer.IsCanceled && timer.Time <= end).MinBy(static timer => timer.Time);

    // The timer system reads the clock at the start of a transaction, thus this opens one.
    private void MoveTo(double time)
    {
        this.Now = time;

        Transaction.RunVoid(static () =>
        {
        });
    }

    // ReSharper disable once InheritdocConsiderUsage
    private sealed class ManualTimer(double time, Action callback) : ITimerHandle
    {
        // ReSharper disable once ReplaceWithPrimaryConstructorParameter - This field is needed so
        // callback is not captured into a mutable variable.
        private readonly Action callback = callback;

        public double Time { get; } = time;

        public bool IsCanceled { get; private set; }

        public void Cancel() => this.IsCanceled = true;

        public void Dispose() => this.Cancel();

        internal void Fire() => this.callback();
    }
}
