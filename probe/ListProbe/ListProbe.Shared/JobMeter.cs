using System;
using System.Diagnostics;
using System.Threading;

namespace ListProbe;

/// <summary>
///     Wraps the context of the UI thread, and measures each item that a binding
///     scheduler posts through it: one item is one job of the binding thread.
/// </summary>
/// <remarks>
///     The wrapper allocates its closure at the post, which is in the transaction,
///     thus the bytes of a job do not include it.
/// </remarks>
public sealed class JobMeter(SynchronizationContext inner) : SynchronizationContext
{
    public int Jobs { get; private set; }

    public long Bytes { get; private set; }

    public TimeSpan Time { get; private set; }

    public TimeSpan LongestJob { get; private set; }

    public void Reset()
    {
        this.Jobs = 0;
        this.Bytes = 0;
        this.Time = TimeSpan.Zero;
        this.LongestJob = TimeSpan.Zero;
    }

    public override void Post(SendOrPostCallback d, object? state) => inner.Post(_ => this.Run(d, state), null);

    public override void Send(SendOrPostCallback d, object? state) => inner.Send(d, state);

    public override SynchronizationContext CreateCopy() => this;

    private void Run(SendOrPostCallback d, object? state)
    {
        SynchronizationContext? previous = Current;
        SetSynchronizationContext(this);
        long before = Allocation.Now();
        Stopwatch stopwatch = Stopwatch.StartNew();

        try
        {
            d(state);
        }
        finally
        {
            stopwatch.Stop();
            this.Bytes += Allocation.Now() - before;
            this.Time += stopwatch.Elapsed;
            this.LongestJob = stopwatch.Elapsed > this.LongestJob ? stopwatch.Elapsed : this.LongestJob;
            this.Jobs++;
            SetSynchronizationContext(previous);
        }
    }
}
