using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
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
///     attached, it reads a sample of the cell.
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

    // The last handler goes, the cell changes, and a handler comes again. While its link is in
    // the queue, a read gives the last value that the bindable gave, and the link announces the
    // change.
    [Test]
    public async Task AChangeWhileUnsubscribedIsAnnouncedAtTheNextLink()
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
            await Assert.That(b.Value)
                .IsEqualTo(0)
                .Because("while the link is in the queue, the read gives the last value given");

            _ = scheduler.RunAll();

            await Assert.That(b.Value).IsEqualTo(5).Because("the link samples the cell");
        }

        await Assert.That(seen)
            .IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching)
            .Because("the link announces the change");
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

            await Assert.That(seen)
                .IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching)
                .Because("the link announces 2, which differs from the value at the build, and the refresh adds nothing");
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
        await Assert.That(b.Value).IsEqualTo(0).Because("a disposed value gives its value at the build when it gave none");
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

    // The two-way version of ARefreshFromAPreviousLinkDoesNotMoveTheValueBack. A two-way value
    // keeps no count of its links. Its refresh ignores the value of the update and samples the
    // cell, thus a refresh from a previous link gives the newest value. A queue runs the refresh
    // before the unlink and the link that come after it. Thus, this test runs those two out of
    // sequence. A scheduler that does not keep the sequence of its posts can do this.
    [Test]
    public async Task ATwoWayRefreshFromAPreviousLinkDoesNotMoveTheValueBack()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        List<int> seen = [];

        using ITwoWayBindableValue<int> b = c.ToTwoWayImpl(scheduler: scheduler);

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

            await Assert.That(b.Value).IsEqualTo(2).Because("the refresh samples the cell, which holds 2");

            await Assert.That(seen)
                .IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching)
                .Because("the link announces 2, which differs from the build value, and the refresh adds nothing");
        }
    }

    // The refresh of the first link is still in the queue when the cell changes to 3. Thus, the
    // change posts no new refresh, and the old refresh samples 3 when it runs. The unlink and the
    // link run out of sequence, as in the test before this one.
    [Test]
    public async Task ATwoWayRefreshFromAPreviousLinkThatRunsAfterANewerChangeKeepsTheNewerValue()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        List<int> seen = [];

        using ITwoWayBindableValue<int> b = c.ToTwoWayImpl(scheduler: scheduler);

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
            c.Send(3);

            _ = scheduler.RunAll();

            await Assert.That(b.Value).IsEqualTo(3).Because("the old refresh samples the cell after the change to 3");

            await Assert.That(seen)
                .IsEquivalentTo(expected: [2, 3], ordering: CollectionOrdering.Matching)
                .Because("the link announces 2, and the old refresh gives 3");
        }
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
            await Assert.That(b.Value)
                .IsEqualTo(1)
                .Because("while the link is in the queue, the read gives the last value given");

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
    ///     The shape of the deadlock that WPF showed after the first redesign, with a
    ///     wait of the test in place of <c>Dispatcher.Invoke</c>. A listener in a
    ///     transaction on a different thread waits for the binding thread. The binding
    ///     thread attaches a handler and reads at once, as <c>SetBinding</c> does. The
    ///     link is in the queue, thus the read gives the value at the build and does not
    ///     wait for the transaction lock. The binding thread then answers the listener,
    ///     the transaction closes, and the link announces the value that it committed.
    ///     Before, the read sampled the cell, and each thread waited for the other.
    /// </summary>
    [Test]
    public async Task AReadAfterTheFirstHandlerDoesNotWaitForATransactionThatWaitsForTheBindingThread()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        int raised = 0;

        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);

        int read = await ReadAfterTheFirstHandlerWhileATransactionWaitsForTheBindingThread(
            c: c,
            // ReSharper disable once AccessToDisposedClosure - The helper joins the binding thread before the disposal.
            attach: () => b.PropertyChanged += (_, _) => raised++,
            // ReSharper disable once AccessToDisposedClosure - The helper joins the binding thread before the disposal.
            read: () => b.Value);

        await Assert.That(read).IsEqualTo(0).Because("the link is in the queue, thus the read gives the value at the build");

        _ = scheduler.RunAll();

        await Assert.That(raised).IsEqualTo(1).Because("the link announces the value that the transaction committed");
        await Assert.That(b.Value).IsEqualTo(7);
    }

    /// <summary>The same with a two-way value.</summary>
    [Test]
    public async Task ATwoWayReadAfterTheFirstHandlerDoesNotWaitForATransactionThatWaitsForTheBindingThread()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        int raised = 0;

        using ITwoWayBindableValue<int> b = c.ToTwoWayImpl(scheduler: scheduler);

        int read = await ReadAfterTheFirstHandlerWhileATransactionWaitsForTheBindingThread(
            c: c,
            // ReSharper disable once AccessToDisposedClosure - The helper joins the binding thread before the disposal.
            attach: () => b.PropertyChanged += (_, _) => raised++,
            // ReSharper disable once AccessToDisposedClosure - The helper joins the binding thread before the disposal.
            read: () => b.Value);

        await Assert.That(read).IsEqualTo(0).Because("the link is in the queue, thus the read gives the value at the build");

        _ = scheduler.RunAll();

        await Assert.That(raised).IsEqualTo(1).Because("the link announces the value that the transaction committed");
        await Assert.That(b.Value).IsEqualTo(7);
    }

    /// <summary>
    ///     The same with a command: <c>CanExecute</c> after the first handler of
    ///     <c>CanExecuteChanged</c> gives the availability at the build and does not
    ///     wait.
    /// </summary>
    [Test]
    public async Task ACanExecuteAfterTheFirstHandlerDoesNotWaitForATransactionThatWaitsForTheBindingThread()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        Cell<bool> enabledCell = c.Map(static value => value == 7);
        int raised = 0;

        using IBindableAction<int> a =
            Stream.CreateSink<int>().ToBindableActionImpl(isEnabledCell: enabledCell, scheduler: scheduler);

        bool read = await ReadAfterTheFirstHandlerWhileATransactionWaitsForTheBindingThread(
            c: c,
            // ReSharper disable once AccessToDisposedClosure - The helper joins the binding thread before the disposal.
            attach: () => a.CanExecuteChanged += (_, _) => raised++,
            // ReSharper disable once AccessToDisposedClosure - The helper joins the binding thread before the disposal.
            read: () => a.CanExecute(null));

        await Assert.That(read).IsFalse().Because("the link is in the queue, thus the read gives the availability at the build");

        _ = scheduler.RunAll();

        await Assert.That(raised).IsEqualTo(1).Because("the link announces the availability that the transaction committed");
        await Assert.That(a.CanExecute(null)).IsTrue();
    }

    /// <summary>
    ///     A binding that attaches late, with a scheduler that holds its posts: it reads
    ///     the value at the build, a send before the queue runs does not change the read,
    ///     the link announces the send, and the value then follows the cell.
    /// </summary>
    [Test]
    public async Task ALateBindingReadsTheValueAtTheBuildUntilTheLinkRuns()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        List<int> seen = [];

        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);
        using IDisposable listening = b.ListenForValueChanges(seen.Add);

        int bound = b.Value;
        c.Send(5);
        int beforeTheQueueRuns = b.Value;
        _ = scheduler.RunAll();
        int afterTheLink = b.Value;
        c.Send(6);
        _ = scheduler.RunAll();

        await Assert.That(bound).IsEqualTo(0);
        await Assert.That(beforeTheQueueRuns).IsEqualTo(0).Because("the link is in the queue, and nothing corrects the read before it");
        await Assert.That(afterTheLink).IsEqualTo(5);
        await Assert.That(b.Value).IsEqualTo(6);
        await Assert.That(seen).IsEquivalentTo(expected: [5, 6], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     The value at the build counts as given. The cell changes with no handler and
    ///     no read, a handler comes, and the read before the link gives the value at the
    ///     build. The link announces the change one time.
    /// </summary>
    [Test]
    public async Task AChangeAfterTheBuildWithNoHandlerIsAnnouncedAtTheLink()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        int raised = 0;

        using IOneWayBindableValue<int> b = c.ToOneWayImpl(scheduler: scheduler);

        c.Send(5);
        b.PropertyChanged += (_, _) => raised++;

        await Assert.That(b.Value).IsEqualTo(0).Because("the link is in the queue, thus the read gives the value at the build");

        _ = scheduler.RunAll();

        await Assert.That(raised).IsEqualTo(1);
        await Assert.That(b.Value).IsEqualTo(5);
    }

    /// <summary>
    ///     A bindable that a loop block builds over the cell loop: the cell has no value
    ///     there. The value at the build comes at the close of the transaction, after the
    ///     loop closes. A read while the link is in the queue gives it.
    /// </summary>
    [Test]
    public async Task ABindableOverACellLoopTakesTheLoopedValueAtTheBuild()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(3);
        int raised = 0;

        (Cell<int> _, IOneWayBindableValue<int> b) =
            Cell.Loop<int>()
                .WithCaptures(loop => (Cell: c.Map(static value => value * 2), Captures: loop.ToOneWayImpl(scheduler: scheduler)));

        using (b)
        {
            b.PropertyChanged += (_, _) => raised++;

            await Assert.That(b.Value).IsEqualTo(6).Because("the value at the build is the looped value");

            _ = scheduler.RunAll();
            c.Send(4);
            _ = scheduler.RunAll();

            await Assert.That(b.Value).IsEqualTo(8);
            await Assert.That(raised).IsEqualTo(1);
        }
    }

    /// <summary>
    ///     Outside a transaction, the build takes a sample of the cell. A read while the
    ///     link is in the queue gives it, also after the cell changes.
    /// </summary>
    [Test]
    public async Task AReadWhileTheLinkIsInTheQueueGivesTheSampleAtTheBuild()
    {
        QueueingScheduler scheduler = new();
        CellSink<string> c = Cell.CreateSink("built");
        Cell<bool> enabled = c.Map(static value => value == "built");

        using IOneWayBindableValue<string> oneWay = c.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string> twoWay = c.ToTwoWayImpl(scheduler: scheduler);

        using IBindableAction<int> action =
            Stream.CreateSink<int>().ToBindableActionImpl(isEnabledCell: enabled, scheduler: scheduler);

        c.Send("sent");

        oneWay.PropertyChanged += static (_, _) => { };
        twoWay.PropertyChanged += static (_, _) => { };
        action.CanExecuteChanged += static (_, _) => { };

        await Assert.That(oneWay.Value).IsEqualTo("built");
        await Assert.That(twoWay.Value).IsEqualTo("built");
        await Assert.That(action.CanExecute(null)).IsTrue();

        _ = scheduler.RunAll();

        await Assert.That(oneWay.Value).IsEqualTo("sent");
        await Assert.That(twoWay.Value).IsEqualTo("sent");
        await Assert.That(action.CanExecute(null)).IsFalse();
    }

    /// <summary>
    ///     A binding attaches, reads the availability at the build while the link is in
    ///     the queue, and the command is disposed before the link runs. The binding gets
    ///     the last notification, and the command is then not executable.
    /// </summary>
    [Test]
    public async Task ADisposeWhileTheLinkIsInTheQueueNotifiesABindingThatReadTheAvailabilityAtTheBuild()
    {
        QueueingScheduler scheduler = new();

        IBindableAction<int> action =
            Stream.CreateSink<int>().ToBindableActionImpl(isEnabledCell: Cell.Constant(true), scheduler: scheduler);

        int raised = 0;

        action.CanExecuteChanged += (_, _) => raised++;

        await Assert.That(action.CanExecute(null)).IsTrue();

        action.Dispose();
        _ = scheduler.RunAll();

        await Assert.That(raised).IsEqualTo(1);
        await Assert.That(action.CanExecute(null)).IsFalse();
    }

    /// <summary>
    ///     A read with no handler gives a sample, which is newer than the value at a
    ///     build in a transaction. A read while the link is in the queue then gives the
    ///     sample, and not the value at the build. The link has nothing to announce.
    /// </summary>
    [Test]
    public async Task AReadWithNoHandlerAfterABuildInATransactionIsNotTakenBackByTheValueAtTheBuild()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(3);
        int raised = 0;

        (IOneWayBindableValue<int> oneWayBuilt, ITwoWayBindableValue<int> twoWayBuilt) =
            Transaction.Run(() => (c.ToOneWayImpl(scheduler: scheduler), c.ToTwoWayImpl(scheduler: scheduler)));

        using IOneWayBindableValue<int> oneWay = oneWayBuilt;
        using ITwoWayBindableValue<int> twoWay = twoWayBuilt;

        c.Send(5);

        await Assert.That(oneWay.Value).IsEqualTo(5);
        await Assert.That(twoWay.Value).IsEqualTo(5);

        oneWay.PropertyChanged += (_, _) => raised++;
        twoWay.PropertyChanged += (_, _) => raised++;

        await Assert.That(oneWay.Value).IsEqualTo(5).Because("the read with no handler gave 5 after the build gave 3");
        await Assert.That(twoWay.Value).IsEqualTo(5).Because("the read with no handler gave 5 after the build gave 3");

        _ = scheduler.RunAll();

        await Assert.That(raised).IsEqualTo(0);
        await Assert.That(oneWay.Value).IsEqualTo(5);
        await Assert.That(twoWay.Value).IsEqualTo(5);
    }

    /// <summary>
    ///     A bindable built in a transaction whose body then throws. The failure runs no
    ///     last action, thus the value at the build has no sample, and the first read
    ///     samples the cell. The bindable then works as any other.
    /// </summary>
    [Test]
    public async Task ABindableBuiltInATransactionThatFailsWorks()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(3);
        IOneWayBindableValue<int>? built = null;
        int raised = 0;

        await Assert.That(() => Transaction.RunVoid(() =>
            {
                built = c.ToOneWayImpl(scheduler: scheduler);

                throw new InvalidOperationException("the body fails");
            }))
            .Throws<InvalidOperationException>();

        // ReSharper disable once NullableWarningSuppressionIsUsed - The body ran up to the throw, thus it built the value.
        using IOneWayBindableValue<int> b = built!;

        b.PropertyChanged += (_, _) => raised++;

        await Assert.That(b.Value).IsEqualTo(3);

        _ = scheduler.RunAll();
        c.Send(4);
        _ = scheduler.RunAll();

        await Assert.That(b.Value).IsEqualTo(4);
        await Assert.That(raised).IsEqualTo(1);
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

    // The binding thread here is a thread of its own, and the scheduler queues. A listener in a
    // transaction on a different thread waits for the binding thread, as Dispatcher.Invoke does,
    // with a limit of 5 seconds. The binding thread attaches the first handler and reads, and then
    // answers the listener, as a dispatcher does after SetBinding returns. A read that waits for
    // the transaction lock makes the listener give up at the limit, and the test then fails.
    private static async Task<T> ReadAfterTheFirstHandlerWhileATransactionWaitsForTheBindingThread<T>(
        CellSink<int> c,
        Action attach,
        Func<T> read)
        where T : struct
    {
        using ManualResetEventSlim asked = new();
        using ManualResetEventSlim answered = new();
        StrongBox<bool> listenerGotTheAnswer = new();
        T value = default;

        using IListener waitsForTheBindingThread = c.Updates().Listen(_ =>
        {
            // ReSharper disable AccessToDisposedClosure - This method joins both threads before the disposal. A thread that does not end in time fails the test.
            asked.Set();
            listenerGotTheAnswer.Value = answered.Wait(TimeSpan.FromSeconds(5));
            // ReSharper restore AccessToDisposedClosure
        });

        Thread bindingThread = new(() =>
        {
            // ReSharper disable AccessToDisposedClosure - This method joins the thread before the disposal. A thread that does not end in time fails the test.
            _ = asked.Wait(TimeSpan.FromSeconds(10));
            attach();
            value = read();
            answered.Set();
            // ReSharper restore AccessToDisposedClosure
        }) { IsBackground = true };

        Thread transaction = new(() => Transaction.RunVoid(() => c.Send(7))) { IsBackground = true };

        bindingThread.Start();
        transaction.Start();

        bool bindingThreadFinished = bindingThread.Join(TimeSpan.FromSeconds(15));
        bool transactionFinished = transaction.Join(TimeSpan.FromSeconds(15));

        await Assert.That(listenerGotTheAnswer.Value)
            .IsTrue()
            .Because("the read does not wait for the transaction, thus the binding thread answers the listener");

        await Assert.That(bindingThreadFinished).IsTrue();
        await Assert.That(transactionFinished).IsTrue();

        return value;
    }
}
