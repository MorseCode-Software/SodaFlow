using System;
using System.Collections.Generic;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     This takes the place of a dispatcher. It queues work, which is the
///     important part. A real scheduler gives work to the message loop of a
///     different thread and returns. Thus, work that a write posts is in the queue
///     when the setter returns.
/// </summary>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class QueueingScheduler : IBindingScheduler
{
    private readonly List<Action> queue = [];

    /// <inheritdoc />
    public bool CheckAccess() => true;

    /// <summary>The number of actions in the queue.</summary>
    internal int Count => this.queue.Count;

    /// <inheritdoc />
    public void Post(Action action) => this.queue.Add(action);

    /// <summary>
    ///     Runs each action in the queue, and also an action that another action adds
    ///     while this method runs.
    /// </summary>
    /// <returns>The number of actions that ran.</returns>
    internal int RunAll()
    {
        int ran = 0;

        while (this.queue.Count > 0)
        {
            Action action = this.queue[0];
            this.queue.RemoveAt(0);
            action();
            ran++;
        }

        return ran;
    }

    /// <summary>
    ///     Takes the first action out of the queue and does not run it. A test then
    ///     runs it on a different thread.
    /// </summary>
    /// <returns>The first action of the queue.</returns>
    internal Action Take()
    {
        Action action = this.queue[0];
        this.queue.RemoveAt(0);

        return action;
    }

    /// <summary>
    ///     Runs the action at a position of the queue, out of sequence. A dispatcher
    ///     does not do this. A test does it to put a refresh after a link that a real
    ///     queue puts first.
    /// </summary>
    /// <param name="position">The position of the action, from zero.</param>
    internal void RunAt(int position)
    {
        Action action = this.queue[position];
        this.queue.RemoveAt(position);
        action();
    }
}
