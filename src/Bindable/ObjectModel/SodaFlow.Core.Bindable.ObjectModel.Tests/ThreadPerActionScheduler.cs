using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SodaFlow.Bindable.ObjectModel.Tests;

// Gives each action to a thread of its own, which runs it immediately. The contract on
// IBindingScheduler.Post permits this, and the thread can run the action while the
// transaction propagates.
internal sealed class ThreadPerActionScheduler : IBindingScheduler
{
    private TaskCompletionSource<bool> started = new();
    private TaskCompletionSource<bool> finished = new();
    private readonly List<Thread> threads = [];

    /// <summary>Completes when a thread is about to run its action.</summary>
    internal Task AnActionStarted => this.started.Task;

    /// <summary>Completes when a thread ran its action.</summary>
    internal Task AnActionFinished => this.finished.Task;

    /// <inheritdoc />
    public bool CheckAccess() => true;

    /// <inheritdoc />
    public void Post(Action action)
    {
        TaskCompletionSource<bool> startedOfThisAction = this.started;
        TaskCompletionSource<bool> finishedOfThisAction = this.finished;

        Thread thread = new(() =>
        {
            startedOfThisAction.TrySetResult(true);
            action();
            finishedOfThisAction.TrySetResult(true);
        });

        this.threads.Add(thread);
        thread.Start();
    }

    internal void Join()
    {
        foreach (Thread thread in this.threads)
        {
            thread.Join();
        }

        this.threads.Clear();
    }

    /// <summary>
    ///     Waits for each action, and then forgets that any action started or
    ///     finished. A test calls this after the posted link of a bindable, thus
    ///     <see cref="AnActionStarted" /> tells of the action that comes after it.
    /// </summary>
    internal void JoinAndForget()
    {
        this.Join();
        this.started = new TaskCompletionSource<bool>();
        this.finished = new TaskCompletionSource<bool>();
    }
}
