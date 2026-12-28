using System;
using System.Collections.Generic;
using System.Threading;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     A synchronization context that keeps each item until the test runs it, as
///     a dispatcher keeps it until its thread is free. A handler can run the queue
///     again from inside an item, as a dialog runs a nested message loop.
/// </summary>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class QueueingContext : SynchronizationContext
{
    private readonly Queue<(SendOrPostCallback Callback, object? State)> items = new();

    /// <summary>Gets the number of items that did not run.</summary>
    internal int Count => this.items.Count;

    /// <inheritdoc />
    public override void Post(SendOrPostCallback d, object? state) => this.items.Enqueue((d, state));

    /// <inheritdoc />
    public override void Send(SendOrPostCallback d, object? state) =>
        throw new NotSupportedException("The scheduler must post and never send.");

    /// <summary>
    ///     Runs each item, and also an item that an item adds. Gives the number of
    ///     items that ran.
    /// </summary>
    internal int RunAll()
    {
        int ran = 0;

        while (this.items.Count > 0)
        {
            (SendOrPostCallback callback, object? state) = this.items.Dequeue();
            callback(state);
            ran++;
        }

        return ran;
    }
}
