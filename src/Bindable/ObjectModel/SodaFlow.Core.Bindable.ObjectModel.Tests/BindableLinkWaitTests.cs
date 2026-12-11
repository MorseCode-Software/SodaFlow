using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     The posted link opens a transaction on the binding thread. When a transaction
///     on a different thread holds the lock, the link waits for its release, as the
///     construction of a bindable does. The batch reads the handlers when it runs,
///     thus a change of the handlers during that wait is not lost.
/// </summary>
public sealed class BindableLinkWaitTests
{
    /// <summary>
    ///     The batch waits for the release of a transaction on a different thread. It
    ///     then links the value, and announces the value of that transaction.
    /// </summary>
    [Test]
    public async Task ALinkWaitsForATransactionOnADifferentThreadAndLinksAfterIt()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);
        int raised = 0;

        b.PropertyChanged += (_, _) => raised++;

        await Assert.That(b.Value).IsEqualTo(0);

        using (LockHolder holder = LockHolder.Start(() => c.Send(5)))
        {
            Thread batch = RunOnAThreadOfItsOwn(scheduler.Take());

            await Assert.That(WaitsForTheLock(batch)).IsTrue().Because("the batch waits for the lock");
            await Assert.That(raised).IsEqualTo(0);
            await Assert.That(holder.Release()).IsTrue();
            await Assert.That(batch.Join(TimeSpan.FromSeconds(10))).IsTrue().Because("the batch runs after the release");
        }

        await Assert.That(raised).IsEqualTo(1);
        await Assert.That(b.Value).IsEqualTo(5);

        c.Send(6);
        _ = scheduler.RunAll();

        await Assert.That(raised).IsEqualTo(2).Because("the value is linked");
        await Assert.That(b.Value).IsEqualTo(6);
    }

    /// <summary>
    ///     The last handler goes while the batch waits for the lock. The unlink joins
    ///     that batch, thus it posts nothing. The batch reads the handlers when it
    ///     runs, and nothing links.
    /// </summary>
    [Test]
    public async Task AnUnlinkWhileTheBatchWaitsForTheLockWins()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);
        int raised = 0;
        PropertyChangedEventHandler handler = (_, _) => raised++;

        b.PropertyChanged += handler;

        using (LockHolder holder = LockHolder.Start(() => c.Send(5)))
        {
            Thread batch = RunOnAThreadOfItsOwn(scheduler.Take());

            await Assert.That(WaitsForTheLock(batch)).IsTrue().Because("the batch waits for the lock");

            b.PropertyChanged -= handler;

            await Assert.That(scheduler.Count).IsEqualTo(0).Because("the unlink joins the batch that waits");
            await Assert.That(holder.Release()).IsTrue();
            await Assert.That(batch.Join(TimeSpan.FromSeconds(10))).IsTrue().Because("the batch runs after the release");
        }

        c.Send(9);

        await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("nothing linked, thus no update posts a refresh");
        await Assert.That(raised).IsEqualTo(0);
        await Assert.That(b.Value).IsEqualTo(9).Because("with no handler, a read samples the cell");
    }

    /// <summary>
    ///     A disposal while the batch waits for the lock. The batch then does nothing
    ///     for that value, and nothing links.
    /// </summary>
    [Test]
    public async Task ADisposeWhileTheBatchWaitsForTheLockLeavesNothingLinked()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);
        int raised = 0;

        b.PropertyChanged += (_, _) => raised++;

        using (LockHolder holder = LockHolder.Start(() => c.Send(5)))
        {
            Thread batch = RunOnAThreadOfItsOwn(scheduler.Take());

            await Assert.That(WaitsForTheLock(batch)).IsTrue().Because("the batch waits for the lock");

            b.Dispose();

            await Assert.That(holder.Release()).IsTrue();
            await Assert.That(batch.Join(TimeSpan.FromSeconds(10))).IsTrue().Because("the batch runs after the release");
        }

        c.Send(9);

        await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("nothing linked, thus no update posts a refresh");
        await Assert.That(raised).IsEqualTo(0);
        await Assert.That(b.Value).IsEqualTo(0).Because("a disposed value keeps the last value it gave");
    }

    /// <summary>
    ///     A listener in a transaction on a different thread posts its work to the
    ///     binding thread and does not wait for it, as one that calls
    ///     <c>Dispatcher.InvokeAsync</c> does. The binding thread reads with no handler,
    ///     attaches a handler, and runs the link. The read waits for the transaction,
    ///     the transaction closes, and the read, the attach, and the link all finish.
    /// </summary>
    [Test]
    public async Task ABindingWhileAListenerPostsToTheBindingThreadWithoutWaitingFinishes()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);
        ConcurrentQueue<Action> postedToTheBindingThread = new();
        int raised = 0;
        int read = -1;
        bool listenerSawTheWait = false;

        using ManualResetEventSlim asked = new();

        Thread bindingThread = new(() =>
        {
            // ReSharper disable AccessToDisposedClosure - This test joins the thread before the disposal. A thread that does not end in time fails the test.
            _ = asked.Wait(TimeSpan.FromSeconds(10));
            read = b.Value;
            b.PropertyChanged += (_, _) => raised++;
            // ReSharper restore AccessToDisposedClosure
            _ = scheduler.RunAll();
        }) { IsBackground = true };

        using IListener postsToTheBindingThread = c.Updates().Listen(_ =>
        {
            // ReSharper disable once AccessToDisposedClosure - This test joins the threads before the disposal. A thread that does not end in time fails the test.
            asked.Set();
            listenerSawTheWait = WaitsForTheLock(bindingThread);
            postedToTheBindingThread.Enqueue(static () => { });
        });

        Thread transaction = new(() => Transaction.RunVoid(() => c.Send(7))) { IsBackground = true };

        bindingThread.Start();
        transaction.Start();

        bool transactionFinished = transaction.Join(TimeSpan.FromSeconds(10));
        bool bindingThreadFinished = bindingThread.Join(TimeSpan.FromSeconds(10));

        await Assert.That(listenerSawTheWait).IsTrue().Because("the read with no handler waits for the transaction, or this test shows nothing");
        await Assert.That(transactionFinished).IsTrue().Because("the listener does not wait for the binding thread");
        await Assert.That(bindingThreadFinished).IsTrue().Because("the read, the attach, and the link end after the close");
        await Assert.That(read).IsEqualTo(7);
        await Assert.That(raised).IsEqualTo(0).Because("the link finds the value that the read gave");
        await Assert.That(postedToTheBindingThread.Count).IsEqualTo(1);

        c.Send(8);
        _ = scheduler.RunAll();

        await Assert.That(raised).IsEqualTo(1).Because("the value is linked");
        await Assert.That(b.Value).IsEqualTo(8);
    }

    // Starts a thread that runs the action. The thread takes the place of the binding thread.
    internal static Thread RunOnAThreadOfItsOwn(Action action)
    {
        Thread thread = new(() => action()) { IsBackground = true };
        thread.Start();

        return thread;
    }

    // Answers true when the thread waits, within 5 seconds. A thread that waits for the
    // transaction lock is an example.
    internal static bool WaitsForTheLock(Thread thread) =>
        SpinWait.SpinUntil(
            condition: () => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0,
            timeout: TimeSpan.FromSeconds(5));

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
