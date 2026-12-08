using System;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     A bindable listens to its cell only while its event has a handler. The first
///     handler posts the link, and the last posts the unlink. While no handler is
///     attached, and until the link runs, it reads a sample of the cell.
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
            await Assert.That(scheduler.RunAll()).IsEqualTo(1).Because("the first handler posts the link");

            c.Send(1);
            _ = scheduler.RunAll();
        }

        await Assert.That(scheduler.RunAll()).IsEqualTo(1).Because("the last handler posts the unlink");

        c.Send(2);

        await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("the last handler unlinked the value");
        await Assert.That(b.Value).IsEqualTo(2);

        using (b.ListenForValueChanges(seen.Add))
        {
            c.Send(3);
            _ = scheduler.RunAll();

            await Assert.That(b.Value).IsEqualTo(3);
        }

        await Assert.That(seen)
            .IsEquivalentTo(expected: [1, 3], ordering: CollectionOrdering.Matching)
            .Because("the link announces the 3, which differs from the 2 that the value gave before it");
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
            _ = scheduler.RunAll();

            await Assert.That(b.Value).IsEqualTo(0);
        }

        _ = scheduler.RunAll();
        c.Send(5);

        using (b.ListenForValueChanges(seen.Add))
        {
            await Assert.That(b.Value).IsEqualTo(5).Because("before the link runs, the value samples the cell");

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

        await Assert.That(scheduler.RunAll()).IsEqualTo(1).Because("only the first handler posts the link");

        c.Send(1);
        _ = scheduler.RunAll();

        firstListening.Dispose();

        c.Send(2);

        await Assert.That(scheduler.RunAll()).IsEqualTo(1).Because("one handler is still attached");

        secondListening.Dispose();

        await Assert.That(scheduler.RunAll()).IsEqualTo(1).Because("the second handler posts the unlink");

        c.Send(3);

        await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("the second handler unlinked the value");
        await Assert.That(first).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
        await Assert.That(second).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
        await Assert.That(b.Value).IsEqualTo(3);
    }

    // A refresh from a previous link carries the value of an update that is older than the sample
    // of the newest link. It must not move the value back. A queue runs the refresh before the
    // unlink and the link that come after it, thus this test runs those two out of sequence, as
    // a scheduler that does not keep the sequence of its posts can.
    [Test]
    public async Task ARefreshFromAPreviousLinkDoesNotMoveTheValueBack()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        List<int> seen = [];

        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);

        using (b.ListenForValueChanges(static _ => { }))
        {
            _ = scheduler.RunAll();
            c.Send(1);
        }

        // The queue holds the refresh of the first link, and then the unlink.
        scheduler.RunAt(1);
        c.Send(2);

        using (b.ListenForValueChanges(seen.Add))
        {
            // The link of the second handler, after the refresh of the first link.
            scheduler.RunAt(1);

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
    ///     A first handler does not wait for a transaction on a different thread. That
    ///     transaction disposes the value, and the posted link then finds the disposal
    ///     and does not link.
    /// </summary>
    [Test]
    public async Task AFirstHandlerDoesNotWaitForATransactionThatDisposesTheValueAndTheLinkDoesNothing()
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

        bool bindingThreadFinishedFirst = bindingThread.Join(TimeSpan.FromSeconds(5));

        release.Set();

        bool holderClosed = holder.Join(TimeSpan.FromSeconds(10));

        await Assert.That(bindingThreadFinishedFirst)
            .IsTrue()
            .Because("the accessor takes no lock, thus it does not wait for the transaction");

        await Assert.That(holderClosed).IsTrue();
        await Assert.That(scheduler.RunAll()).IsEqualTo(1).Because("the first handler posted the link");

        c.Send(1);

        await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("a link posts a refresh, and nothing linked");
        await Assert.That(b.Value).IsEqualTo(1).Because("the value never gave one, thus it samples");
    }

    /// <summary>
    ///     The last handler does not wait for a transaction on a different thread. It
    ///     posts the unlink, which runs after that transaction.
    /// </summary>
    [Test]
    public async Task TheLastHandlerDoesNotWaitForATransactionOnAnotherThread()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        PropertyChangedEventHandler handler = static (_, _) => { };

        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);

        b.PropertyChanged += handler;
        _ = scheduler.RunAll();

        using ManualResetEventSlim entered = new();
        using ManualResetEventSlim release = new();

        Thread holder = new(() => Transaction.RunVoid(() =>
        {
            // ReSharper disable AccessToDisposedClosure - This test joins the thread before the disposal. A thread that does not end in time fails the test.
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            // ReSharper restore AccessToDisposedClosure
        })) { IsBackground = true };

        holder.Start();
        entered.Wait(TimeSpan.FromSeconds(10));

        // ReSharper disable once AccessToDisposedClosure - This test joins the thread before the disposal. A thread that does not end in time fails the test.
        Thread bindingThread = new(() => b.PropertyChanged -= handler) { IsBackground = true };
        bindingThread.Start();

        bool bindingThreadFinishedFirst = bindingThread.Join(TimeSpan.FromSeconds(5));

        release.Set();

        bool holderClosed = holder.Join(TimeSpan.FromSeconds(10));

        await Assert.That(bindingThreadFinishedFirst)
            .IsTrue()
            .Because("the accessor takes no lock, thus it does not wait for the transaction");

        await Assert.That(holderClosed).IsTrue();
        await Assert.That(scheduler.RunAll()).IsEqualTo(1).Because("the last handler posted the unlink");

        c.Send(1);

        await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("the unlink ran");
    }

    /// <summary>
    ///     The shape of the deadlock that WPF showed, with a lock of the test in place
    ///     of the table of its weak events. One thread holds that lock and attaches a
    ///     handler. A transaction on a different thread waits for that lock in a
    ///     listener. The accessor takes no lock, thus the first thread releases its lock
    ///     and the transaction closes. Before, the accessor waited for the transaction
    ///     lock, and each thread waited for the other.
    /// </summary>
    [Test]
    public async Task AHandlerThatAThreadAttachesWhileATransactionWaitsForItsLockDoesNotDeadlock()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        CellSink<int> other = Cell.CreateSink(0);
        object tableLock = new();

        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);

        using ManualResetEventSlim tableHeld = new();
        using ManualResetEventSlim attach = new();

        using IListener waitsForTheTable = other.Updates().Listen(_ =>
        {
            lock (tableLock)
            {
            }
        });

        Thread engine = new(() =>
        {
            lock (tableLock)
            {
                // ReSharper disable AccessToDisposedClosure - This test joins the thread before the disposal. A thread that does not end in time fails the test.
                tableHeld.Set();
                attach.Wait(TimeSpan.FromSeconds(10));
                b.PropertyChanged += static (_, _) => { };
                // ReSharper restore AccessToDisposedClosure
            }
        }) { IsBackground = true };

        engine.Start();
        tableHeld.Wait(TimeSpan.FromSeconds(10));

        Thread transaction = new(() => Transaction.RunVoid(() =>
        {
            // ReSharper disable once AccessToDisposedClosure - This test joins the thread before the disposal. A thread that does not end in time fails the test.
            attach.Set();
            other.Send(1);
        })) { IsBackground = true };

        transaction.Start();

        bool engineFinished = engine.Join(TimeSpan.FromSeconds(10));
        bool transactionFinished = transaction.Join(TimeSpan.FromSeconds(10));

        await Assert.That(engineFinished).IsTrue().Because("the accessor does not wait for the transaction");
        await Assert.That(transactionFinished).IsTrue().Because("the engine released its lock");
        await Assert.That(scheduler.RunAll()).IsEqualTo(1).Because("the handler posted the link");

        c.Send(2);
        _ = scheduler.RunAll();

        await Assert.That(b.Value).IsEqualTo(2).Because("the value is linked");
    }

    /// <summary>
    ///     A binding that reads before it attaches its handler gets an update that
    ///     lands between the read and the link. The link finds a sample that differs
    ///     from the read, and announces it.
    /// </summary>
    [Test]
    public async Task AnUpdateBetweenAReadAndTheFirstHandlerIsAnnouncedAtTheLink()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        List<int> seen = [];

        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<int> twoWay = c.ToTwoWayImpl(scheduler: scheduler);

        int shown = b.Value;
        int twoWayShown = twoWay.Value;

        c.Send(1);

        using IDisposable listening = b.ListenForValueChanges(seen.Add);
        using IDisposable twoWayListening = twoWay.ListenForValueChanges(seen.Add);

        _ = scheduler.RunAll();

        await Assert.That(shown).IsEqualTo(0);
        await Assert.That(twoWayShown).IsEqualTo(0);
        await Assert.That(seen).IsEquivalentTo(expected: [1, 1], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A binding that asks a command before it attaches its handler gets a change
    ///     of the availability between the two.
    /// </summary>
    [Test]
    public async Task AChangeOfTheAvailabilityBetweenAReadAndTheFirstHandlerIsAnnouncedAtTheLink()
    {
        QueueingScheduler scheduler = new();
        CellSink<bool> enabled = Cell.CreateSink(false);
        int changes = 0;

        using IBindableAction<int> a =
            Stream.CreateSink<int>().ToBindableActionImpl(isEnabledCell: enabled, scheduler: scheduler);

        bool shown = a.CanExecute(null);

        enabled.Send(true);

        EventHandler handler = (_, _) => changes++;
        a.CanExecuteChanged += handler;
        _ = scheduler.RunAll();

        await Assert.That(shown).IsFalse();
        await Assert.That(changes).IsEqualTo(1);
        await Assert.That(a.CanExecute(null)).IsTrue();

        a.CanExecuteChanged -= handler;
    }

    /// <summary>
    ///     Threads attach handlers at the same time, and then remove them at the same
    ///     time. Each change is an atomic exchange, thus no handler is lost, and the
    ///     link agrees with the handlers at the end.
    /// </summary>
    [Test]
    public async Task HandlersThatThreadsAttachAndRemoveTogetherAreNotLost()
    {
        CellSink<int> c = Cell.CreateSink(0);
        int raised = 0;
        const int threads = 4;
        const int perThread = 500;

        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: BindingScheduler.Immediate);

        PropertyChangedEventHandler[][] handlers =
        [
            .. Enumerable.Range(start: 0, count: threads)
                .Select(_ => Enumerable.Range(start: 0, count: perThread)
                    .Select(_ => new PropertyChangedEventHandler((_, _) => Interlocked.Increment(ref raised)))
                    .ToArray())
        ];

        // ReSharper disable AccessToDisposedClosure - RunTogether joins each thread before the disposal. A thread that does not end in time fails the test.
        bool attached = RunTogether(handlers: handlers, change: each => b.PropertyChanged += each);

        c.Send(1);
        int raisedWhileAttached = raised;

        bool removed = RunTogether(handlers: handlers, change: each => b.PropertyChanged -= each);
        // ReSharper restore AccessToDisposedClosure

        c.Send(2);

        await Assert.That(attached).IsTrue();
        await Assert.That(removed).IsTrue();
        await Assert.That(raisedWhileAttached).IsEqualTo(threads * perThread).Because("no attach is lost");
        await Assert.That(raised).IsEqualTo(threads * perThread).Because("no removal is lost");
        await Assert.That(b.Value).IsEqualTo(2);
    }

    /// <summary>
    ///     After the last handler goes, and before the unlink runs, a read samples the
    ///     cell. The value can still hold a delivery in the queue, and no handler is
    ///     there to announce it.
    /// </summary>
    [Test]
    public async Task AReadAfterTheLastHandlerSamplesBeforeTheUnlinkRuns()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);

        using (b.ListenForValueChanges(static _ => { }))
        {
            _ = scheduler.RunAll();

            await Assert.That(b.Value).IsEqualTo(0);
        }

        c.Send(7);

        await Assert.That(b.Value).IsEqualTo(7).Because("with no handler, a read samples the cell");
        await Assert.That(scheduler.RunAll()).IsEqualTo(2).Because("the unlink and the refresh were in the queue");
    }

    /// <summary>
    ///     A nested message loop runs the posted link in a transaction on the binding
    ///     thread. The sample of the link is not known before that transaction closes,
    ///     thus the link waits for the close. It then announces the value that the
    ///     transaction committed, with no transaction open, as a refresh does.
    /// </summary>
    [Test]
    public async Task ALinkThatANestedLoopRunsInATransactionWaitsForItsClose()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        List<(int Value, bool InATransaction)> seen = [];

        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);

        int shown = b.Value;

        // ReSharper disable once AccessToDisposedClosure - The queue runs before the disposal, and nothing runs it after.
        b.PropertyChanged += (_, _) => seen.Add((b.Value, Transaction.IsActive()));

        // The link is in the queue, thus this update reaches no listener.
        c.Send(3);

        Transaction.RunVoid(() =>
        {
            c.Send(5);
            _ = scheduler.RunAll();
        });

        _ = scheduler.RunAll();

        await Assert.That(shown).IsEqualTo(0);
        await Assert.That(seen).IsEquivalentTo(expected: [(5, false)], ordering: CollectionOrdering.Matching);
        await Assert.That(b.Value).IsEqualTo(5);

        c.Send(6);
        _ = scheduler.RunAll();

        await Assert.That(b.Value).IsEqualTo(6).Because("the value is linked");
    }

    // Runs one thread for each list, and each thread gives each handler of its list to the
    // change. Answers true when each thread ends in time.
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the array, which the one caller gives.
    private static bool RunTogether(
        PropertyChangedEventHandler[][] handlers,
        Action<PropertyChangedEventHandler> change)
    {
        using Barrier start = new(handlers.Length);

        Thread[] workers =
        [
            .. handlers.Select(list => new Thread(() =>
            {
                // ReSharper disable once AccessToDisposedClosure - This method joins each thread before the disposal. A thread that does not end in time fails the test.
                start.SignalAndWait(TimeSpan.FromSeconds(10));

                foreach (PropertyChangedEventHandler each in list)
                {
                    change(each);
                }
            }) { IsBackground = true })
        ];

        foreach (Thread worker in workers)
        {
            worker.Start();
        }

        return workers.All(static worker => worker.Join(TimeSpan.FromSeconds(30)));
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
            _ = scheduler.RunAll();
            c.Send(1);
            _ = scheduler.RunAll();
        }

        _ = scheduler.RunAll();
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
        await Assert.That(scheduler.RunAll()).IsEqualTo(1).Because("the first handler posts the link");
        await Assert.That(a.CanExecute(null)).IsTrue();

        enabled.Send(false);
        _ = scheduler.RunAll();

        a.CanExecuteChanged -= handler;
        await Assert.That(scheduler.RunAll()).IsEqualTo(1).Because("the last handler posts the unlink");

        enabled.Send(true);

        await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("the last handler unlinked the command");
        await Assert.That(a.CanExecute(null)).IsTrue();

        a.CanExecuteChanged += handler;
        _ = scheduler.RunAll();

        // A refresh from the previous link carries false, and the cell is true now. The unlink and
        // the next link run before it, out of sequence, and that link must ignore it.
        enabled.Send(false);
        a.CanExecuteChanged -= handler;
        scheduler.RunAt(1);
        enabled.Send(true);
        a.CanExecuteChanged += handler;
        scheduler.RunAt(1);

        await Assert.That(scheduler.RunAll())
            .IsEqualTo(1)
            .Because("precondition: the refresh from the previous link is still in the queue");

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
    ///     The first handler posts its link and returns. The read after it samples, thus
    ///     it waits for a transaction on a different thread and gets the value that it
    ///     committed. The posted link then follows the cell.
    /// </summary>
    [Test]
    public async Task AReadAfterTheFirstHandlerWaitsForATransactionOnAnotherThreadAndTheLinkFollows()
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
