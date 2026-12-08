using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     A bindable listens to its cell only while its event has a handler. While no
///     handler is attached, it reads a sample of the cell.
/// </summary>
public sealed class BindableLinkTests
{
    [Test]
    public async Task AValueWithNoHandlerPostsNothingAndReadsTheCell()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);

        c.Send(1);

        await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("no update reaches a value with no handler");
        await Assert.That(b.Value).IsEqualTo(1);
    }

    [Test]
    public async Task AValueFollowsItsCellWhileSubscribedAndAgainAfterAResubscribe()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        List<int> seen = [];

        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);

        using (b.ListenForValueChanges(seen.Add))
        {
            c.Send(1);
            _ = scheduler.RunAll();
        }

        c.Send(2);

        await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("the last handler unlinked the value");
        await Assert.That(b.Value).IsEqualTo(2);

        using (b.ListenForValueChanges(seen.Add))
        {
            c.Send(3);
            _ = scheduler.RunAll();

            await Assert.That(b.Value).IsEqualTo(3);
        }

        await Assert.That(seen).IsEquivalentTo(expected: [1, 3], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AChangeWhileUnsubscribedIsTheValueOfTheNextSubscriber()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        List<int> seen = [];

        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);

        using (b.ListenForValueChanges(seen.Add))
        {
            await Assert.That(b.Value).IsEqualTo(0);
        }

        c.Send(5);

        using (b.ListenForValueChanges(seen.Add))
        {
            _ = scheduler.RunAll();

            await Assert.That(b.Value).IsEqualTo(5).Because("the link samples the cell");
        }

        await Assert.That(seen).IsEmpty().Because("a subscriber reads the value when it attaches");
    }

    [Test]
    public async Task TwoHandlersKeepTheLinkUntilTheSecondGoes()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        List<int> first = [];
        List<int> second = [];

        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);

        IDisposable firstListening = b.ListenForValueChanges(first.Add);
        IDisposable secondListening = b.ListenForValueChanges(second.Add);

        c.Send(1);
        _ = scheduler.RunAll();

        firstListening.Dispose();

        c.Send(2);

        await Assert.That(scheduler.RunAll()).IsEqualTo(1).Because("one handler is still attached");

        secondListening.Dispose();

        c.Send(3);

        await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("the second handler unlinked the value");
        await Assert.That(first).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
        await Assert.That(second).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
        await Assert.That(b.Value).IsEqualTo(3);
    }

    // A refresh from a previous link carries the value of an update that is older than the sample
    // of the newest link. It must not move the value back.
    [Test]
    public async Task ARefreshFromAPreviousLinkDoesNotMoveTheValueBack()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        List<int> seen = [];

        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);

        using (b.ListenForValueChanges(static _ => { }))
        {
            c.Send(1);
        }

        c.Send(2);

        using (b.ListenForValueChanges(seen.Add))
        {
            await Assert.That(scheduler.RunAll())
                .IsEqualTo(1)
                .Because("precondition: the refresh from the first link is still in the queue");

            await Assert.That(b.Value).IsEqualTo(2);
            await Assert.That(seen).IsEmpty();
        }
    }

    [Test]
    public async Task ADisposedValueWithNoHandlerKeepsTheLastValueThatItGave()
    {
        CellSink<int> c = Cell.CreateSink(0);
        IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: BindingScheduler.Immediate);

        c.Send(1);

        await Assert.That(b.Value).IsEqualTo(1);

        b.Dispose();
        c.Send(9);

        await Assert.That(b.Value).IsEqualTo(1).Because("a disposed bindable does not follow its cell");
    }

    [Test]
    public async Task ADisposedTwoWayValueWithNoHandlerKeepsTheLastValueThatItGave()
    {
        CellSink<int> c = Cell.CreateSink(0);
        ITwoWayBindableValue<int> b = c.ToTwoWayImpl(scheduler: BindingScheduler.Immediate);

        c.Send(1);

        await Assert.That(b.Value).IsEqualTo(1);

        b.Dispose();
        c.Send(9);

        await Assert.That(b.Value).IsEqualTo(1).Because("a disposed bindable does not follow its cell");
    }

    /// <summary>
    ///     A first handler waits for a transaction on a different thread, and that
    ///     transaction disposes the value. The handler then finds the disposal in its
    ///     own transaction, and does not link.
    /// </summary>
    [Test]
    public async Task AFirstHandlerThatWaitsForATransactionThatDisposesTheValueDoesNotLink()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);

        using ManualResetEventSlim entered = new();
        using ManualResetEventSlim release = new();

        Thread holder = new(() => Transaction.RunVoid(() =>
        {
            // ReSharper disable AccessToDisposedClosure - This test joins the thread before the disposal. A thread that does not end in time fails the test.
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            // ReSharper restore AccessToDisposedClosure
            b.Dispose();
        })) { IsBackground = true };

        holder.Start();
        entered.Wait(TimeSpan.FromSeconds(10));

        Thread bindingThread = new(() => b.PropertyChanged += static (_, _) => { }) { IsBackground = true };
        bindingThread.Start();

        bool bindingThreadWaited = SpinWait.SpinUntil(
            condition: () => (bindingThread.ThreadState & ThreadState.WaitSleepJoin) != 0,
            timeout: TimeSpan.FromSeconds(5));

        release.Set();

        bool holderClosed = holder.Join(TimeSpan.FromSeconds(10));
        bool bindingThreadFinished = bindingThread.Join(TimeSpan.FromSeconds(10));

        await Assert.That(bindingThreadWaited)
            .IsTrue()
            .Because("the binding thread must wait for the lock, or this test shows nothing");

        await Assert.That(holderClosed).IsTrue();
        await Assert.That(bindingThreadFinished).IsTrue();

        c.Send(1);

        await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("a link posts a refresh, and nothing linked");
        await Assert.That(b.Value).IsEqualTo(1).Because("the value never gave one, thus it samples");
    }

    [Test]
    public async Task ATwoWayValueWithNoHandlerWritesAndReadsTheCell()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        List<int> writes = [];

        using ITwoWayBindableValue<int> b = c.ToTwoWayImpl(scheduler: scheduler);
        using IListener records = c.Updates().Listen(writes.Add);

        b.Value = 4;
        b.Value = 4;

        await Assert.That(c.Sample()).IsEqualTo(4);
        await Assert.That(b.Value).IsEqualTo(4);
        await Assert.That(writes).IsEquivalentTo(expected: [4], ordering: CollectionOrdering.Matching);
        await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("no refresh is necessary with no handler");
    }

    [Test]
    public async Task ATwoWayValueFollowsItsCellAgainAfterAResubscribe()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        List<int> seen = [];

        using ITwoWayBindableValue<int> b = c.ToTwoWayImpl(scheduler: scheduler);

        using (b.ListenForValueChanges(seen.Add))
        {
            c.Send(1);
            _ = scheduler.RunAll();
        }

        c.Send(2);

        using (b.ListenForValueChanges(seen.Add))
        {
            await Assert.That(b.Value).IsEqualTo(2);

            c.Send(3);
            _ = scheduler.RunAll();

            await Assert.That(b.Value).IsEqualTo(3);
        }

        await Assert.That(seen).IsEquivalentTo(expected: [1, 3], ordering: CollectionOrdering.Matching);
    }

    // A refresh in the queue at the unlink still takes its sample. Thus, after the next link, a
    // write of the value that the cell has sends nothing.
    [Test]
    public async Task ATwoWayValueThatUnlinksWithARefreshInTheQueueDoesNotSendAnEqualValueAgain()
    {
        QueueingScheduler scheduler = new();
        StreamSink<int> edits = Stream.CreateSink<int>();
        Cell<int> c = edits.Hold(0);
        List<int> sent = [];

        using IListener records = edits.Listen(sent.Add);
        using ITwoWayBindableValue<int> b = c.ToTwoWayImpl(editsStreamSink: edits, scheduler: scheduler);

        PropertyChangedEventHandler handler = static (_, _) => { };

        b.PropertyChanged += handler;
        b.Value = 5;
        b.PropertyChanged -= handler;
        _ = scheduler.RunAll();

        b.PropertyChanged += handler;
        b.Value = 5;
        b.PropertyChanged -= handler;

        await Assert.That(sent)
            .IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching)
            .Because("the cell has 5 at the second write");
    }

    [Test]
    public async Task ACommandWithNoHandlerReadsItsCell()
    {
        QueueingScheduler scheduler = new();
        CellSink<bool> enabled = Cell.CreateSink(true);

        using IBindableAction<int> a =
            Stream.CreateSink<int>().ToBindableActionImpl(isEnabledCell: enabled, scheduler: scheduler);

        enabled.Send(false);

        await Assert.That(a.CanExecute(null)).IsFalse().Because("the sample reads the cell");
        await Assert.That(scheduler.RunAll()).IsEqualTo(0);
    }

    [Test]
    public async Task ACommandFollowsItsCellWhileSubscribedAndAgainAfterAResubscribe()
    {
        QueueingScheduler scheduler = new();
        CellSink<bool> enabled = Cell.CreateSink(true);
        int changes = 0;

        using IBindableAction<int> a =
            Stream.CreateSink<int>().ToBindableActionImpl(isEnabledCell: enabled, scheduler: scheduler);

        EventHandler handler = (_, _) => changes++;

        a.CanExecuteChanged += handler;
        await Assert.That(a.CanExecute(null)).IsTrue();

        enabled.Send(false);
        _ = scheduler.RunAll();

        a.CanExecuteChanged -= handler;

        enabled.Send(true);

        await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("the last handler unlinked the command");
        await Assert.That(a.CanExecute(null)).IsTrue();

        // A refresh from the previous link carries false, and the cell is true now. This queues
        // one, and the next link must ignore it.
        a.CanExecuteChanged += handler;
        enabled.Send(false);
        a.CanExecuteChanged -= handler;
        enabled.Send(true);
        a.CanExecuteChanged += handler;

        _ = scheduler.RunAll();

        await Assert.That(a.CanExecute(null)).IsTrue();

        enabled.Send(false);
        _ = scheduler.RunAll();

        await Assert.That(a.CanExecute(null)).IsFalse();
        await Assert.That(changes).IsEqualTo(2);

        a.CanExecuteChanged -= handler;
    }

    /// <summary>
    ///     A read with no handler samples the cell, and a sample takes the transaction lock
    ///     on the binding thread. A transaction on a different thread holds that lock and
    ///     posts to the binding thread. The post does not wait, thus the transaction closes,
    ///     and the read then gets its value.
    /// </summary>
    [Test]
    public async Task AReadWithNoHandlerWaitsForATransactionOnAnotherThreadAndGetsItsValue()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<int> linked = c.ToOneWayImpl(scheduler: scheduler).Linked();

        int read = await ReadWhileAnotherThreadHoldsTheLock(c: c, readOnTheBindingThread: () => b.Value);

        await Assert.That(read).IsEqualTo(7);
        await Assert.That(scheduler.RunAll()).IsEqualTo(1).Because("the transaction posted to the binding thread");
    }

    /// <summary>
    ///     The first handler links in a transaction. That transaction waits for a
    ///     transaction on a different thread, and then samples the value that it committed.
    /// </summary>
    [Test]
    public async Task AFirstHandlerWaitsForATransactionOnAnotherThreadAndLinksAfterIt()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<int> linked = c.ToOneWayImpl(scheduler: scheduler).Linked();

        int read = await ReadWhileAnotherThreadHoldsTheLock(
            c: c,
            readOnTheBindingThread: () =>
            {
                b.PropertyChanged += static (_, _) => { };

                return b.Value;
            });

        await Assert.That(read).IsEqualTo(7);

        c.Send(8);
        _ = scheduler.RunAll();

        await Assert.That(b.Value).IsEqualTo(8).Because("the value is linked");
    }

    [Test]
    public async Task ACanExecuteWithNoHandlerWaitsForATransactionOnAnotherThreadAndGetsItsValue()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        Cell<bool> enabled = c.Map(static value => value == 7);

        using IBindableAction<int> a =
            Stream.CreateSink<int>().ToBindableActionImpl(isEnabledCell: enabled, scheduler: scheduler);

        bool read = await ReadWhileAnotherThreadHoldsTheLock(c: c, readOnTheBindingThread: () => a.CanExecute(null));

        await Assert.That(read).IsTrue();
    }

    // The binding thread here is a thread of its own, and the scheduler queues. The thread that
    // holds the transaction sends 7 and waits until the binding thread waits for the lock. Then it
    // closes the transaction.
    private static async Task<T> ReadWhileAnotherThreadHoldsTheLock<T>(
        CellSink<int> c,
        Func<T> readOnTheBindingThread)
        where T : struct
    {
        using ManualResetEventSlim entered = new();
        using ManualResetEventSlim release = new();
        T read = default;

        Thread holder = new(() => Transaction.RunVoid(() =>
        {
            c.Send(7);

            // ReSharper disable AccessToDisposedClosure - This method joins the thread before the disposal. A thread that does not end in time fails the test.
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            // ReSharper restore AccessToDisposedClosure
        })) { IsBackground = true };

        holder.Start();
        entered.Wait(TimeSpan.FromSeconds(10));

        Thread bindingThread = new(() => read = readOnTheBindingThread()) { IsBackground = true };
        bindingThread.Start();

        bool bindingThreadWaited = SpinWait.SpinUntil(
            condition: () => (bindingThread.ThreadState & ThreadState.WaitSleepJoin) != 0,
            timeout: TimeSpan.FromSeconds(5));

        release.Set();

        bool holderClosed = holder.Join(TimeSpan.FromSeconds(10));
        bool bindingThreadFinished = bindingThread.Join(TimeSpan.FromSeconds(10));

        await Assert.That(bindingThreadWaited)
            .IsTrue()
            .Because("the binding thread must wait for the lock, or this test shows nothing");

        await Assert.That(holderClosed).IsTrue().Because("the transaction does not wait for the binding thread");
        await Assert.That(bindingThreadFinished).IsTrue().Because("the binding thread gets the lock after the close");

        return read;
    }
}
