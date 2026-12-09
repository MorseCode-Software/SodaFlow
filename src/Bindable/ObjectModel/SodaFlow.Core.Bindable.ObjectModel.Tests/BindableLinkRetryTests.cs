using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     The posted link takes the transaction lock only when it is free. When a
///     transaction on a different thread holds it, the link gives its post to that
///     thread and returns. The message loop can then run work that the listeners of
///     that transaction wait for. The thread posts the link again, one time, when it
///     frees the lock.
/// </summary>
public sealed class BindableLinkRetryTests
{
    /// <summary>
    ///     The shape of the deadlock that the WPF probe showed after the read was
    ///     fixed. A listener in a transaction on a different thread waits for the
    ///     binding thread, as Dispatcher.Invoke does. The binding thread attaches a
    ///     handler, reads, and runs its message loop. The link finds the lock taken
    ///     and returns. The loop runs the work of the listener, and the transaction
    ///     closes and posts the link again. The link then runs and announces the new
    ///     value. Before, the link waited for the lock, and the listener gave up at its
    ///     limit.
    /// </summary>
    [Test]
    public async Task ALinkWhileATransactionWaitsForTheBindingThreadDoesNotDeadlockAndRunsAfterIt()
    {
        CellSink<int> c = Cell.CreateSink(0);
        using MessageLoopScheduler loop = new();
        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: loop);
        int raised = 0;
        int read = -1;

        (bool listenerGotTheAnswer, bool linked) = await RunWhileATransactionWaitsForTheBindingThread(
            c: c,
            loop: loop,
            attach: () => b.PropertyChanged += (_, _) => raised++,
            read: () => read = b.Value,
            linked: () => raised > 0);

        await Assert.That(listenerGotTheAnswer).IsTrue().Because("the link does not wait for the lock");
        await Assert.That(read).IsEqualTo(0).Because("the read before the link gives the value at the build");
        await Assert.That(linked).IsTrue().Because("the link runs after the transaction closes");
        await Assert.That(raised).IsEqualTo(1);
        await Assert.That(b.Value).IsEqualTo(7);
    }

    /// <summary>The same as the value, for the availability of a command.</summary>
    [Test]
    public async Task ACommandLinkWhileATransactionWaitsForTheBindingThreadDoesNotDeadlockAndRunsAfterIt()
    {
        CellSink<int> c = Cell.CreateSink(0);
        Cell<bool> enabled = c.Map(static value => value == 7);
        using MessageLoopScheduler loop = new();

        using IBindableAction<int> a =
            Stream.CreateSink<int>().ToBindableActionImpl(isEnabledCell: enabled, scheduler: loop);

        int raised = 0;
        bool read = true;

        (bool listenerGotTheAnswer, bool linked) = await RunWhileATransactionWaitsForTheBindingThread(
            c: c,
            loop: loop,
            attach: () => a.CanExecuteChanged += (_, _) => raised++,
            read: () => read = a.CanExecute(null),
            linked: () => raised > 0);

        await Assert.That(listenerGotTheAnswer).IsTrue().Because("the link does not wait for the lock");
        await Assert.That(read).IsFalse().Because("the read before the link gives the availability at the build");
        await Assert.That(linked).IsTrue().Because("the link runs after the transaction closes");
        await Assert.That(raised).IsEqualTo(1);
        await Assert.That(a.CanExecute(null)).IsTrue();
    }

    /// <summary>
    ///     A link that finds the lock taken posts nothing while the lock is held. The
    ///     thread that frees the lock posts it one time. It then runs, and announces
    ///     the change one time.
    /// </summary>
    [Test]
    public async Task ALinkThatFindsTheLockTakenIsPostedOneTimeWhenTheLockIsFree()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);
        int raised = 0;

        b.PropertyChanged += (_, _) => raised++;

        await Assert.That(b.Value).IsEqualTo(0);

        using (LockHolder holder = LockHolder.Start(() => c.Send(5)))
        {
            scheduler.RunAt(0);

            await Assert.That(scheduler.Count).IsEqualTo(0).Because("the link posts nothing while the lock is held");
            await Assert.That(raised).IsEqualTo(0);
            await Assert.That(holder.Release()).IsTrue();
        }

        await Assert.That(scheduler.Count).IsEqualTo(1).Because("the release posted the link one time");
        await Assert.That(scheduler.RunAll()).IsEqualTo(1);
        await Assert.That(raised).IsEqualTo(1);
        await Assert.That(b.Value).IsEqualTo(5);

        c.Send(6);
        _ = scheduler.RunAll();

        await Assert.That(raised).IsEqualTo(2).Because("the value is linked");
        await Assert.That(b.Value).IsEqualTo(6);
    }

    /// <summary>
    ///     The last handler goes after the link found the lock taken, and before the
    ///     release posts the link again. The unlink joins the batch that waits, thus
    ///     it posts nothing. The batch reads the handlers when it runs, and nothing
    ///     links.
    /// </summary>
    [Test]
    public async Task AnUnlinkBeforeTheReleasePostsTheLinkAgainWins()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);
        int raised = 0;
        PropertyChangedEventHandler handler = (_, _) => raised++;

        b.PropertyChanged += handler;

        using (LockHolder holder = LockHolder.Start(() => c.Send(5)))
        {
            scheduler.RunAt(0);
            b.PropertyChanged -= handler;

            await Assert.That(scheduler.Count).IsEqualTo(0).Because("the unlink joins the batch that waits");
            await Assert.That(holder.Release()).IsTrue();
        }

        await Assert.That(scheduler.Count).IsEqualTo(1).Because("the release posted the batch again");

        _ = scheduler.RunAll();
        c.Send(9);

        await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("nothing linked, thus no update posts a refresh");
        await Assert.That(raised).IsEqualTo(0);
        await Assert.That(b.Value).IsEqualTo(9).Because("with no handler, a read samples the cell");
    }

    /// <summary>
    ///     A disposal after the link found the lock taken, and before the release
    ///     posts the link again. The link then does nothing, and nothing links.
    /// </summary>
    [Test]
    public async Task ADisposeBeforeTheReleasePostsTheLinkAgainLeavesNothingLinked()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);
        int raised = 0;

        b.PropertyChanged += (_, _) => raised++;

        using (LockHolder holder = LockHolder.Start(() => c.Send(5)))
        {
            scheduler.RunAt(0);
            b.Dispose();

            await Assert.That(holder.Release()).IsTrue();
        }

        await Assert.That(scheduler.Count).IsEqualTo(1).Because("the release posted the link again");

        _ = scheduler.RunAll();
        c.Send(9);

        await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("nothing linked, thus no update posts a refresh");
        await Assert.That(raised).IsEqualTo(0);
        await Assert.That(b.Value).IsEqualTo(0).Because("a disposed value keeps the last value it gave");
    }

    /// <summary>
    ///     A scheduler can run a post in the call when no transaction is open. The
    ///     attach then runs the link. While a different thread holds the lock, the
    ///     attach does not wait. The release posts the link again, and that post runs
    ///     the link on the thread that freed the lock.
    /// </summary>
    [Test]
    public async Task AnAttachWithASchedulerThatRunsAPostInTheCallDoesNotWait()
    {
        CellSink<int> c = Cell.CreateSink(0);
        InlineScheduler scheduler = new();
        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);
        int raised = 0;

        using (LockHolder holder = LockHolder.Start(() => c.Send(5)))
        {
            // ReSharper disable once AccessToDisposedClosure - The attach ends within the limit, or the test fails.
            await Assert.That(RunsWithin(action: () => b.PropertyChanged += (_, _) => raised++, limit: TimeSpan.FromSeconds(5)))
                .IsTrue()
                .Because("the attach does not wait for the lock");

            await Assert.That(scheduler.Posts).IsEqualTo(1);
            await Assert.That(raised).IsEqualTo(0);
            await Assert.That(holder.Release()).IsTrue();
        }

        await Assert.That(scheduler.Posts).IsEqualTo(2).Because("the release posted the link one time");
        await Assert.That(raised).IsEqualTo(1);
        await Assert.That(b.Value).IsEqualTo(5);
    }

    /// <summary>The same with <see cref="BindingScheduler.Immediate" />.</summary>
    [Test]
    public async Task AnAttachWithTheImmediateSchedulerDoesNotWait()
    {
        CellSink<int> c = Cell.CreateSink(0);
        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: BindingScheduler.Immediate);
        int raised = 0;

        using (LockHolder holder = LockHolder.Start(() => c.Send(5)))
        {
            // ReSharper disable once AccessToDisposedClosure - The attach ends within the limit, or the test fails.
            await Assert.That(RunsWithin(action: () => b.PropertyChanged += (_, _) => raised++, limit: TimeSpan.FromSeconds(5)))
                .IsTrue()
                .Because("the attach does not wait for the lock");

            await Assert.That(raised).IsEqualTo(0);
            await Assert.That(holder.Release()).IsTrue();
        }

        await Assert.That(raised).IsEqualTo(1);
        await Assert.That(b.Value).IsEqualTo(5);
    }

    // Runs the action on a different thread, and answers true when it ends within the limit.
    private static bool RunsWithin(Action action, TimeSpan limit)
    {
        Thread thread = new(() => action()) { IsBackground = true };
        thread.Start();

        return thread.Join(limit);
    }

    // A transaction on a different thread sends 7 into the cell. Its listener waits for the
    // binding thread, as Dispatcher.Invoke does, with a limit of 5 seconds. The binding thread
    // attaches the first handler while that transaction holds the lock, and reads. It then runs
    // its message loop until the link is done, or for 10 seconds. The listener posts its work after
    // the attach. Thus, the link is first in the queue. That is the order on WPF, where the binding
    // attaches a turn of the loop before the listener calls Invoke.
    private static async Task<(bool ListenerGotTheAnswer, bool Linked)> RunWhileATransactionWaitsForTheBindingThread(
        CellSink<int> c,
        MessageLoopScheduler loop,
        Action attach,
        Action read,
        Func<bool> linked)
    {
        using ManualResetEventSlim asked = new();
        using ManualResetEventSlim attached = new();
        StrongBox<bool> listenerGotTheAnswer = new();
        StrongBox<bool> linkDone = new();

        using IListener waitsForTheBindingThread = c.Updates().Listen(_ =>
        {
            // ReSharper disable AccessToDisposedClosure - This method joins both threads before the disposal. A thread that does not end in time fails the test.
            asked.Set();

            // With no attach in time, the listener gets no answer, and the test fails.
            if (!attached.Wait(TimeSpan.FromSeconds(10)))
            {
                return;
            }

            // ReSharper restore AccessToDisposedClosure
            listenerGotTheAnswer.Value = loop.Invoke(action: static () => { }, limit: TimeSpan.FromSeconds(5));
        });

        Thread bindingThread = new(() =>
        {
            // ReSharper disable AccessToDisposedClosure - This method joins the thread before the disposal. A thread that does not end in time fails the test.
            _ = asked.Wait(TimeSpan.FromSeconds(10));
            attach();
            read();
            attached.Set();
            // ReSharper restore AccessToDisposedClosure
            linkDone.Value = loop.RunUntil(done: linked, limit: TimeSpan.FromSeconds(10));
        }) { IsBackground = true };

        Thread transaction = new(() => Transaction.RunVoid(() => c.Send(7))) { IsBackground = true };

        bindingThread.Start();
        transaction.Start();

        bool bindingThreadFinished = bindingThread.Join(TimeSpan.FromSeconds(20));
        bool transactionFinished = transaction.Join(TimeSpan.FromSeconds(20));

        await Assert.That(bindingThreadFinished).IsTrue();
        await Assert.That(transactionFinished).IsTrue();

        return (listenerGotTheAnswer.Value, linkDone.Value);
    }

    // Runs each post in the call, as the contract of IBindingScheduler allows with no transaction
    // open.
    private sealed class InlineScheduler : IBindingScheduler
    {
        internal int Posts { get; private set; }

        public bool CheckAccess() => true;

        public void Post(Action action)
        {
            this.Posts++;
            action();
        }
    }

    // A thread that holds the transaction lock in a transaction until the test releases it. The
    // transaction runs its body first.
    internal sealed class LockHolder : IDisposable
    {
        private readonly ManualResetEventSlim entered = new();
        private readonly ManualResetEventSlim release = new();
        private readonly Thread thread;

        private LockHolder(Action body) =>
            this.thread = new Thread(() => Transaction.RunVoid(() =>
            {
                body();
                this.entered.Set();
                this.release.Wait(TimeSpan.FromSeconds(10));
            })) { IsBackground = true };

        public void Dispose()
        {
            this.release.Set();
            _ = this.thread.Join(TimeSpan.FromSeconds(10));
            this.entered.Dispose();
            this.release.Dispose();
        }

        internal static LockHolder Start(Action body)
        {
            LockHolder holder = new(body);
            holder.thread.Start();
            _ = holder.entered.Wait(TimeSpan.FromSeconds(10));

            return holder;
        }

        // Ends the transaction, and answers true when it closed in time.
        internal bool Release()
        {
            this.release.Set();

            return this.thread.Join(TimeSpan.FromSeconds(10));
        }
    }
}
