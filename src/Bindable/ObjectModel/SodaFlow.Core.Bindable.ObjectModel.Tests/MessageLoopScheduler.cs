using System;
using System.Collections.Concurrent;
using System.Threading;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     This takes the place of a dispatcher whose thread runs a message loop. Any
///     thread can post to it, and <see cref="Invoke" /> waits for the loop to run
///     the action, as Dispatcher.Invoke does.
/// </summary>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class MessageLoopScheduler : IBindingScheduler, IDisposable
{
    private readonly BlockingCollection<Action> queue = new();

    /// <inheritdoc />
    public bool CheckAccess() => true;

    /// <inheritdoc />
    public void Post(Action action) => this.queue.Add(action);

    /// <inheritdoc />
    public void Dispose() => this.queue.Dispose();

    /// <summary>
    ///     Posts the action and waits until the loop runs it, or until the limit.
    /// </summary>
    /// <param name="action">The action to run on the thread of the loop.</param>
    /// <param name="limit">The longest wait.</param>
    /// <returns>True when the loop ran the action within the limit.</returns>
    internal bool Invoke(Action action, TimeSpan limit)
    {
        using ManualResetEventSlim ran = new();

        // ReSharper disable once AccessToDisposedClosure - A late run finds the event disposed only after the wait gave up, and the test then fails.
        this.queue.Add(() =>
        {
            action();

            // ReSharper disable once AccessToDisposedClosure - See above.
            ran.Set();
        });

        return ran.Wait(limit);
    }

    /// <summary>
    ///     Runs the loop on the calling thread until the condition is true after an
    ///     action, or until the limit.
    /// </summary>
    /// <param name="done">The condition that ends the loop.</param>
    /// <param name="limit">The longest run.</param>
    /// <returns>True when the condition became true within the limit.</returns>
    internal bool RunUntil(Func<bool> done, TimeSpan limit)
    {
        DateTime end = DateTime.UtcNow + limit;

        while (!done())
        {
            TimeSpan left = end - DateTime.UtcNow;

            if (left <= TimeSpan.Zero || !this.queue.TryTake(item: out Action? action, timeout: left))
            {
                return false;
            }

            action();
        }

        return true;
    }
}
