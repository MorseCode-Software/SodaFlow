using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     The behavior of the bindable values with the scheduler and the transaction
///     lock.
/// </summary>
/// <remarks>
///     <para>
///         These tests are not in <see cref="BindableValueTests" />, because they
///         need a scheduler that queues and not one that runs at the close of the
///         current transaction.
///         The two give the same sequence for one write, which is why the other
///         test class uses the immediate scheduler. The two are different when a
///         second write arrives before SodaFlow delivers the notifications of the
///         first write. These tests cover that difference.
///     </para>
///     <para>
///         The last two tests failed when someone wrote them. They are the cause
///         of two changes in the two-way value: it now samples the cell in its
///         update handler, and it counts the refresh operations in its queue. The
///         two tests show the same error from different directions. That error is
///         to read the cached value as a fact about the graph, when it is only a
///         fact about the last test of the two.
///     </para>
/// </remarks>
public sealed class BindableValueConcurrencyTests
{
    // This is the contract of ImmediateBindingScheduler. It defers, but only to the end of the
    // open transaction. Thus, a test does not have to run a message loop to see the
    // notification.
    [Test]
    public async Task TheImmediateSchedulerHasNotifiedByTheTimeTheSendReturns()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b = cellSink.ToOneWayImpl(scheduler: BindingScheduler.Immediate);

        List<int> observed = [];

        using IDisposable _ = b.ListenForValueChanges(observed.Add);

        cellSink.Send(1);

        await Assert.That(observed)
            .IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching)
            .Because("the notification is delivered before Send returns, not left queued");
    }

    // SodaFlow runs one transaction at a time across the process, and that guarantee reaches
    // the binding thread. A two-way setter opens a transaction to send its write, thus it waits
    // for each open transaction. This test holds that behavior. It is the cause of two results: a
    // transaction that runs for a long time on a background thread stops the UI, and a scheduler
    // that waits causes a deadlock.
    [Test]
    public async Task ASetterWaitsWhileAnotherThreadHoldsATransactionOpen()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);

        ITwoWayBindableValue<int> b = cellSink.ToTwoWayImpl(scheduler: BindingScheduler.Immediate);

        // This uses a TaskCompletionSource and not an event, because no object here needs a call
        // to Dispose. Thus, the threads below capture no object with a life shorter than their
        // own.
        TaskCompletionSource<bool> holding = new();
        TaskCompletionSource<bool> release = new();

        Thread holder =
            new(() =>
                Transaction.RunVoid(() =>
                {
                    holding.TrySetResult(true);
                    release.Task.Wait();
                })) { IsBackground = true, Name = "transaction holder" };

        Thread setter =
            new(static state =>
            {
                if (state is ITwoWayBindableValue<int> target)
                {
                    target.Value = 5;
                }
            }) { IsBackground = true, Name = "setter" };

        try
        {
            holder.Start();
            holding.Task.Wait();

            setter.Start(b);

            await Assert.That(setter.Join(200))
                .IsFalse()
                .Because("the setter cannot complete while another thread holds the transaction open");

            release.TrySetResult(true);

            await Assert.That(setter.Join(TimeSpan.FromSeconds(30)))
                .IsTrue()
                .Because("and completes once that transaction closes");

            await Assert.That(cellSink.Sample()).IsEqualTo(5).Because("the write reached the graph");
        }
        finally
        {
            release.TrySetResult(true);
            holder.Join();
            setter.Join();
            b.Dispose();
        }
    }

    // An update carries the value that SodaFlow captured at the firing. When it arrives late,
    // after a second write moved the cached value, it puts the previous value back. The view then
    // shows a value that the user replaced, until the second step corrects it. A sample of the
    // cell in the handler, which is what the second step does, makes a late notification safe.
    [Test]
    public async Task AStaleUpdateDoesNotRevertANewerValue()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> cellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = cellSink.ToTwoWayImpl(scheduler: scheduler);

        List<int> observed = [];

        using IDisposable _ = b.ListenForValueChanges(observed.Add);

        b.Value = 1;
        b.Value = 2;

        scheduler.RunAll();

        await Assert.That(observed)
            .DoesNotContain(1)
            .Because("the view is never told to go back to a value the caller has already replaced");

        await Assert.That(b.Value).IsEqualTo(2);
        await Assert.That(cellSink.Sample()).IsEqualTo(2);
    }

    // The same two writes on the other path. A setter usually sends immediately, because with no
    // open transaction PostWrite runs the write there. Thus, the first write reaches the
    // cell before the code calls the second setter, and no refresh can sample between the two.
    // From inside a transaction the write defers, and the two wait until that transaction releases
    // the lock. In that arrangement a refresh that samples before that point gives the view the
    // previous value. This test holds the correct behavior: the two writes drain before a refresh
    // runs, and each refresh samples and carries no value, thus neither one can do that.
    [Test]
    public async Task TwoWritesInsideOneTransactionDoNotRevert()
    {
        QueueingScheduler scheduler = new();
        StreamSink<string> editsStreamSink = Stream.CreateSink<string>();

        // This changes the value, thus the value of the cell is different from the value that the
        // test wrote. A change back to the previous value then shows, and an equality test
        // does not hide it.
        Cell<string> upperCasedCell = editsStreamSink.Map(static v => v.ToUpperInvariant()).Hold(string.Empty);

        using ITwoWayBindableValue<string> b =
            upperCasedCell.ToTwoWayImpl(editsStreamSink: editsStreamSink, scheduler: scheduler);

        List<string> observed = [];

        using IDisposable _ = b.ListenForValueChanges(observed.Add);

        // The lambda runs immediately in RunVoid, thus it cannot have a longer life than the
        // using block.
        // ReSharper disable AccessToDisposedClosure
        Transaction.RunVoid(() =>
        {
            b.Value = "a";
            b.Value = "b";
        });

        // ReSharper restore AccessToDisposedClosure

        scheduler.RunAll();

        await Assert.That(observed)
            .DoesNotContain("A")
            .Because("the deferred first write never reaches the view after the second has replaced it");

        await Assert.That(b.Value).IsEqualTo("B");
        await Assert.That(upperCasedCell.Sample()).IsEqualTo("B");
    }

    // The cached value is a record of the cell at the last sample, and not of the cell now.
    // Between an update and the refresh that it queues, the two disagree. A write with a value
    // equal to the stale cache then looks the same as a write that changes nothing, thus the
    // equality test discards it. The caller asked for a value that the graph does not hold, and
    // no code carries that request.
    [Test]
    public async Task ASetterIsNotDiscardedWhileARefreshIsInFlight()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> cellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = cellSink.ToTwoWayImpl(scheduler: scheduler);

        // The graph changes without a write. The refresh that this queues did not run, thus the
        // cached value is 0. That was correct before this point and is not correct now.
        cellSink.Send(1);

        // This is an assertion and not an assumption. The scheduler queues and does not run,
        // thus this condition is sure. A test that no longer meets its own precondition must
        // report that.
        await Assert.That(b.Value)
            .IsEqualTo(0)
            .Because("precondition: the refresh has not been delivered yet");

        // Some code asks for the value that the property reports. The graph does not hold it.
        b.Value = 0;

        scheduler.RunAll();

        await Assert.That(cellSink.Sample())
            .IsEqualTo(0)
            .Because("a write is not dropped for matching a cached value the graph had already left behind");
    }

    // The constructor samples the cell and attaches its listener in one transaction, and it
    // keeps the sample before it attaches the listener. A build in a transaction that then
    // updates the same cell is the condition where the listener can fire before the constructor
    // returns. Thus, this test holds that behavior. The update must win, because it is newer than
    // the sample. A lost update means that an update went through the interval between the sample
    // and the subscription. A report of the sample after the update means that the constructor
    // wrote over the update.
    [Test]
    public async Task OneWayConstructedInsideATransactionWhichThenFires()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b =
            Transaction.Run(() =>
            {
                IOneWayBindableValue<int> created = cellSink.ToOneWayImpl(scheduler: BindingScheduler.Immediate);

                cellSink.Send(5);

                return created;
            });

        await Assert.That(b.Value)
            .IsEqualTo(5)
            .Because("the update fired after the listener was attached and is newer than the sample");
    }

    [Test]
    public async Task TwoWayConstructedInsideATransactionWhichThenFires()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b =
            Transaction.Run(() =>
            {
                ITwoWayBindableValue<int> created = cellSink.ToTwoWayImpl(scheduler: BindingScheduler.Immediate);

                cellSink.Send(5);

                return created;
            });

        await Assert.That(b.Value).IsEqualTo(5);
    }

    // This is the same condition as the two tests above, for the availability of a command.
    // There is one test for each direction. A command that keeps its first availability and
    // ignores the update fails only one of the two, and the first availability selects which.
    [Test]
    public async Task ActionConstructedInsideATransactionWhichThenEnablesIt()
    {
        CellSink<bool> enabledCellSink = Cell.CreateSink(false);

        using IBindableAction<int> a =
            Transaction.Run(() =>
            {
                IBindableAction<int> created =
                    Stream.CreateSink<int>()
                        .ToBindableActionImpl(isEnabledCell: enabledCellSink, scheduler: BindingScheduler.Immediate);

                enabledCellSink.Send(true);

                return created;
            });

        await Assert.That(a.CanExecute(null))
            .IsTrue()
            .Because("the update fired after the listener was attached and is newer than the sample");
    }

    [Test]
    public async Task ActionConstructedInsideATransactionWhichThenDisablesIt()
    {
        CellSink<bool> enabledCellSink = Cell.CreateSink(true);

        using IBindableAction<int> a =
            Transaction.Run(() =>
            {
                IBindableAction<int> created =
                    Stream.CreateSink<int>()
                        .ToBindableActionImpl(isEnabledCell: enabledCellSink, scheduler: BindingScheduler.Immediate);

                enabledCellSink.Send(false);

                return created;
            });

        await Assert.That(a.CanExecute(null))
            .IsFalse()
            .Because("the update fired after the listener was attached and is newer than the sample");
    }

    // A caller can build a bindable in a loop, where the cell has no value until the loop
    // closes. The building transaction samples the cell when it closes, and the first read
    // gets that value. These tests use the scheduler that queues. Thus, they show that the value
    // is there before any post runs, and that the build posts nothing.
    [Test]
    public async Task OneWayConstructedInsideALoopHasItsValueBeforeTheSchedulerRuns()
    {
        QueueingScheduler scheduler = new();

        (_, IOneWayBindableValue<string> b) =
            Cell.Loop<string>()
                .WithCaptures(cellLoop =>
                    (Cell: Cell.Constant("looped"), Captures: cellLoop.ToOneWayImpl(scheduler: scheduler)));

        using (b)
        {
            await Assert.That(b.Value).IsEqualTo("looped");
            await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("the build posts nothing");
        }
    }

    [Test]
    public async Task TwoWayConstructedInsideALoopHasItsValueBeforeTheSchedulerRuns()
    {
        QueueingScheduler scheduler = new();
        StreamSink<string> editsStreamSink = Stream.CreateSink<string>();

        (_, ITwoWayBindableValue<string> b) =
            Cell.Loop<string>()
                .WithCaptures(cellLoop =>
                    (Cell: Cell.Constant("looped"),
                        Captures: cellLoop.ToTwoWayImpl(editsStreamSink: editsStreamSink, scheduler: scheduler)));

        using (b)
        {
            await Assert.That(b.Value).IsEqualTo("looped");
            await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("the build posts nothing");
        }
    }

    [Test]
    public async Task ActionConstructedInsideALoopHasItsAvailabilityBeforeTheSchedulerRuns()
    {
        QueueingScheduler scheduler = new();

        (_, IBindableAction<int> a) =
            Cell.Loop<bool>()
                .WithCaptures(cellLoop =>
                    (Cell: Cell.Constant(true),
                        Captures: Stream.CreateSink<int>()
                            .ToBindableActionImpl(isEnabledCell: cellLoop, scheduler: scheduler)));

        using (a)
        {
            await Assert.That(a.CanExecute(null)).IsTrue();
            await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("the build posts nothing");
        }
    }

    // These are the tests of a build in a transaction that then updates the cell, with the
    // build in a loop.
    [Test]
    public async Task OneWayConstructedInsideALoopAndATransactionWhichThenFires()
    {
        CellSink<int> cellSink = Cell.CreateSink(2);

        (_, IOneWayBindableValue<int> b) =
            Cell.Loop<int>()
                .WithCaptures(cellLoop =>
                {
                    IOneWayBindableValue<int> created =
                        Transaction.Run(() =>
                        {
                            IOneWayBindableValue<int> inner =
                                cellLoop.ToOneWayImpl(scheduler: BindingScheduler.Immediate);

                            cellSink.Send(5);

                            return inner;
                        });

                    return (Cell: cellSink, Captures: created);
                });

        using (b)
        {
            await Assert.That(b.Value)
                .IsEqualTo(5)
                .Because("the update fired after the listener was attached and is newer than the sample");
        }
    }

    [Test]
    public async Task TwoWayConstructedInsideALoopAndATransactionWhichThenFires()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        (_, ITwoWayBindableValue<int> b) =
            Cell.Loop<int>()
                .WithCaptures(cellLoop =>
                {
                    ITwoWayBindableValue<int> created =
                        Transaction.Run(() =>
                        {
                            ITwoWayBindableValue<int> inner =
                                cellLoop.ToTwoWayImpl(
                                    editsStreamSink: streamSink,
                                    scheduler: BindingScheduler.Immediate);

                            streamSink.Send(5);

                            return inner;
                        });

                    return (Cell: streamSink.Hold(2), Captures: created);
                });

        using (b)
        {
            await Assert.That(b.Value)
                .IsEqualTo(5)
                .Because("the update fired after the listener was attached and is newer than the sample");
        }
    }

    [Test]
    public async Task ActionConstructedInsideALoopAndATransactionWhichThenEnablesIt()
    {
        CellSink<bool> enabledCellSink = Cell.CreateSink(false);

        (_, IBindableAction<int> a) =
            Cell.Loop<bool>()
                .WithCaptures(cellLoop =>
                {
                    IBindableAction<int> created =
                        Transaction.Run(() =>
                        {
                            IBindableAction<int> inner =
                                Stream.CreateSink<int>()
                                    .ToBindableActionImpl(
                                        isEnabledCell: cellLoop,
                                        scheduler: BindingScheduler.Immediate);

                            enabledCellSink.Send(true);

                            return inner;
                        });

                    return (Cell: enabledCellSink, Captures: created);
                });

        using (a)
        {
            await Assert.That(a.CanExecute(null))
                .IsTrue()
                .Because("the update fired after the listener was attached and is newer than the sample");
        }
    }

    [Test]
    public async Task ActionConstructedInsideALoopAndATransactionWhichThenDisablesIt()
    {
        CellSink<bool> enabledCellSink = Cell.CreateSink(true);

        (_, IBindableAction<int> a) =
            Cell.Loop<bool>()
                .WithCaptures(cellLoop =>
                {
                    IBindableAction<int> created =
                        Transaction.Run(() =>
                        {
                            IBindableAction<int> inner =
                                Stream.CreateSink<int>()
                                    .ToBindableActionImpl(
                                        isEnabledCell: cellLoop,
                                        scheduler: BindingScheduler.Immediate);

                            enabledCellSink.Send(false);

                            return inner;
                        });

                    return (Cell: enabledCellSink, Captures: created);
                });

        using (a)
        {
            await Assert.That(a.CanExecute(null))
                .IsFalse()
                .Because("the update fired after the listener was attached and is newer than the sample");
        }
    }

    // The sample stays lazy until the first use of the cached value, and an update can arrive
    // before that use. Each path that writes the cached value must read the sample first.
    // Otherwise, a subsequent read writes the sample over the newer value.
    [Test]
    public async Task OneWayUpdateBeforeTheFirstReadIsNotReplacedByTheSample()
    {
        QueueingScheduler scheduler = new();
        CellSink<string> cellSink = Cell.CreateSink("sampled");

        using IOneWayBindableValue<string> b = cellSink.ToOneWayImpl(scheduler: scheduler);

        cellSink.Send("updated");
        _ = scheduler.RunAll();

        await Assert.That(b.Value).IsEqualTo("updated");
    }

    [Test]
    public async Task TwoWayUpdateBeforeTheFirstReadIsNotReplacedByTheSample()
    {
        QueueingScheduler scheduler = new();
        CellSink<string> cellSink = Cell.CreateSink("sampled");

        using ITwoWayBindableValue<string> b = cellSink.ToTwoWayImpl(scheduler: scheduler);

        cellSink.Send("updated");
        _ = scheduler.RunAll();

        await Assert.That(b.Value).IsEqualTo("updated");
    }

    // The setter does not run its equality test while the queue holds a refresh. Thus, this is
    // the one path where the setter writes the cached value with no read before it.
    [Test]
    public async Task TwoWayWriteBeforeTheFirstReadIsNotReplacedByTheSample()
    {
        QueueingScheduler scheduler = new();
        CellSink<string> cellSink = Cell.CreateSink("sampled");

        using ITwoWayBindableValue<string> b = cellSink.ToTwoWayImpl(scheduler: scheduler);

        cellSink.Send("updated");

        b.Value = "written";

        await Assert.That(b.Value)
            .IsEqualTo("written")
            .Because("the setter writes the cached value optimistically");

        _ = scheduler.RunAll();

        await Assert.That(b.Value).IsEqualTo("written");
        await Assert.That(cellSink.Sample()).IsEqualTo("written");
    }

    // The sample is the value at the build, and not the value at the first read. A read before
    // the drain shows the state at the publication of the bindable, and the drain then
    // announces the newest value one time.
    [Test]
    public async Task OneWayFirstReadAfterQueuedUpdatesGetsTheValueAtTheBuild()
    {
        QueueingScheduler scheduler = new();
        CellSink<string> cellSink = Cell.CreateSink("built");

        using IOneWayBindableValue<string> b = cellSink.ToOneWayImpl(scheduler: scheduler);

        cellSink.Send("first");
        cellSink.Send("second");

        List<string> seen = [b.Value];

        using IDisposable listening = b.ListenForValueChanges(seen.Add);

        _ = scheduler.RunAll();

        await Assert.That(seen)
            .IsEquivalentTo(expected: ["built", "second"], ordering: CollectionOrdering.Matching);
    }

    // A read in the loop block, before the block returns, asks for a value that does not exist
    // yet. Thus, it throws, as Sample on the looped cell throws there. The throw must not stay
    // with the bindable. After the loop closes, a read gets the value of the cell.
    [Test]
    public async Task OneWayReadInsideTheLoopBlockThrowsOnlyThere()
    {
        (_, (IOneWayBindableValue<string> b, Exception? caught)) =
            Cell.Loop<string>()
                .WithCaptures(static cellLoop =>
                {
                    IOneWayBindableValue<string> created =
                        cellLoop.ToOneWayImpl(scheduler: BindingScheduler.Immediate);

#pragma warning disable SF1001 // The read before the close is the subject of this test.
                    return (Cell: Cell.Constant("looped"), Captures: (created, Caught(() => _ = created.Value)));
#pragma warning restore SF1001 // The read before the close is the subject of this test.
                });

        using (b)
        {
            await Assert.That(caught).IsTypeOf<InvalidOperationException>();
            await Assert.That(b.Value).IsEqualTo("looped");
        }
    }

    [Test]
    public async Task TwoWayReadInsideTheLoopBlockThrowsOnlyThere()
    {
        StreamSink<string> editsStreamSink = Stream.CreateSink<string>();

        (_, (ITwoWayBindableValue<string> b, Exception? caught)) =
            Cell.Loop<string>()
                .WithCaptures(cellLoop =>
                {
                    ITwoWayBindableValue<string> created =
                        cellLoop.ToTwoWayImpl(editsStreamSink: editsStreamSink, scheduler: BindingScheduler.Immediate);

#pragma warning disable SF1001 // The read before the close is the subject of this test.
                    return (Cell: Cell.Constant("looped"), Captures: (created, Caught(() => _ = created.Value)));
#pragma warning restore SF1001 // The read before the close is the subject of this test.
                });

        using (b)
        {
            await Assert.That(caught).IsTypeOf<InvalidOperationException>();
            await Assert.That(b.Value).IsEqualTo("looped");
        }
    }

    [Test]
    public async Task ActionReadInsideTheLoopBlockThrowsOnlyThere()
    {
        (_, (IBindableAction<int> a, Exception? caught)) =
            Cell.Loop<bool>()
                .WithCaptures(static cellLoop =>
                {
                    IBindableAction<int> created =
                        Stream.CreateSink<int>()
                            .ToBindableActionImpl(isEnabledCell: cellLoop, scheduler: BindingScheduler.Immediate);

#pragma warning disable SF1001 // The read before the close is the subject of this test.
                    return (Cell: Cell.Constant(true), Captures: (created, Caught(() => _ = created.CanExecute(null))));
#pragma warning restore SF1001 // The read before the close is the subject of this test.
                });

        using (a)
        {
            await Assert.That(caught).IsTypeOf<InvalidOperationException>();
            await Assert.That(a.CanExecute(null)).IsTrue();
        }
    }

    // The code that publishes a bindable must do so after the transaction that builds it
    // closes. This test publishes it before that, to a thread that reads it immediately. That
    // read needs the transaction lock, which the building thread holds until the close. Thus,
    // the read waits, and then gets the value after the update.
    [Test]
    public async Task AReadOnAnotherThreadBeforeTheBuildingTransactionClosesWaitsForTheClose()
    {
        CellSink<int> cellSink = Cell.CreateSink(2);
        QueueingScheduler scheduler = new();
        StrongBox<int> read = new();

        (IOneWayBindableValue<int> b, Thread reader, bool readerBlocked) =
            Transaction.Run(() =>
            {
                IOneWayBindableValue<int> created = cellSink.ToOneWayImpl(scheduler: scheduler);

                Thread thread = new(() => read.Value = created.Value) { IsBackground = true };
                thread.Start();

                bool blocked =
                    SpinWait.SpinUntil(
                        condition: () => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0,
                        timeout: TimeSpan.FromSeconds(5));

                cellSink.Send(5);

                return (created, thread, blocked);
            });

        reader.Join();

        using (b)
        {
            await Assert.That(readerBlocked)
                .IsTrue()
                .Because("the reader must wait before the close, or this test shows nothing");

            await Assert.That(read.Value).IsEqualTo(5);
        }
    }

    // This is the test above, with one more update after the close and before the reader gets
    // the lock. The post runs in that interval, because the building transaction runs its posts
    // before it releases the lock. The reader must get the value at the close, and not the
    // value after the post. The value after the post is newer than the delivery of the update in
    // the building transaction, which is still in the queue. Thus, that delivery moves the value
    // back to an earlier value.
    [Test]
    public async Task AReadOnAnotherThreadThatAnUpdateAfterTheCloseOvertakesGetsTheValueAtTheClose()
    {
        CellSink<int> cellSink = Cell.CreateSink(2);
        QueueingScheduler scheduler = new();
        StrongBox<int> read = new();

        (IOneWayBindableValue<int> b, Thread reader, bool readerBlocked) =
            Transaction.Run(() =>
            {
                IOneWayBindableValue<int> created = cellSink.ToOneWayImpl(scheduler: scheduler);

                Thread thread = new(() => read.Value = created.Value) { IsBackground = true };
                thread.Start();

                bool blocked =
                    SpinWait.SpinUntil(
                        condition: () => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0,
                        timeout: TimeSpan.FromSeconds(5));

                cellSink.Send(5);
                Transaction.Post(() => cellSink.Send(9));

                return (created, thread, blocked);
            });

        reader.Join();

        using (b)
        {
            await Assert.That(readerBlocked)
                .IsTrue()
                .Because("the reader must wait before the close, or this test shows nothing");

            List<int> seen = [read.Value];

            using IDisposable listening = b.ListenForValueChanges(seen.Add);

            _ = scheduler.RunAll();

            await Assert.That(seen)
                .IsEquivalentTo(expected: [5, 9], ordering: CollectionOrdering.Matching)
                .Because("the value moves forward only");
        }
    }

    /// <summary>
    ///     Runs <paramref name="body" /> and gives the exception that it threw.
    /// </summary>
    private static Exception? Caught(Action body)
    {
        try
        {
            body();

            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    /// <summary>
    ///     Runs <paramref name="body" /> on a different thread and gives the exception
    ///     that it threw.
    /// </summary>
    private static Exception? CaughtOffTheBindingThread<TState>(TState state, Action<TState> body)
    {
        Exception? caught = null;

        Thread thread =
            new(s =>
            {
                try
                {
                    // ReSharper disable once NullableWarningSuppressionIsUsed - s is the state
                    // passed to Start below, of type TState.
                    body((TState)s!);
                }
                catch (Exception e)
                {
                    caught = e;
                }
            }) { IsBackground = true, Name = "off the binding thread" };

        thread.Start(state);
        thread.Join();

        return caught;
    }

    // A context is sufficient to identify the thread. It does not have to be the Current
    // context, because the scheduler captures the building thread with it.
    private static SynchronizationContextBindingScheduler AffineScheduler() => new(new SynchronizationContext());

    [Test]
    public async Task ReadingOneWayOffTheBindingThreadThrows()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b = cellSink.ToOneWayImpl(scheduler: AffineScheduler());

        await Assert.That(b.Value)
            .IsEqualTo(0)
            .Because("the constructing thread is the binding thread for this scheduler");

        Exception? caught = CaughtOffTheBindingThread(state: b, body: static target => _ = target.Value);

        await Assert.That(caught)
            .IsTypeOf<InvalidOperationException>()
            .Because("reading from another thread is caught rather than left to return a stale value");
    }

    [Test]
    public async Task ReadingTwoWayOffTheBindingThreadThrows()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = cellSink.ToTwoWayImpl(scheduler: AffineScheduler());

        await Assert.That(b.Value)
            .IsEqualTo(0)
            .Because("the constructing thread is the binding thread for this scheduler");

        Exception? caught = CaughtOffTheBindingThread(state: b, body: static target => _ = target.Value);

        await Assert.That(caught)
            .IsTypeOf<InvalidOperationException>()
            .Because("reading from another thread is caught rather than left to return a stale value");
    }

    [Test]
    public async Task WritingTwoWayOffTheBindingThreadThrows()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = cellSink.ToTwoWayImpl(scheduler: AffineScheduler());

        Exception? caught = CaughtOffTheBindingThread(state: b, body: static target => target.Value = 5);

        await Assert.That(caught).IsTypeOf<InvalidOperationException>();
        await Assert.That(cellSink.Sample()).IsEqualTo(0).Because("and the write never reached the graph");
    }

    // A binding engine catches a throw from a setter. Avalonia discards it, or shows it as a
    // validation error that the refresh then removes. A throw from the graph is a defect. Thus, the
    // setter gives it to the scheduler, which throws it outside the binding engine. The refresh
    // comes first, thus the property agrees with the cell at the throw.
    [Test]
    public async Task TwoWayReportsAThrowFromTheGraphOnTheBindingThread()
    {
        InvalidOperationException defect = new("The graph refused the value.");
        QueueingScheduler scheduler = new();
        StreamSink<string> editsStreamSink = Stream.CreateSink<string>();
        Cell<string> acceptedCell = editsStreamSink.Map(v => v == "refused" ? throw defect : v).Hold("kept");

        using ITwoWayBindableValue<string> b =
            acceptedCell.ToTwoWayImpl(editsStreamSink: editsStreamSink, scheduler: scheduler);

        List<string> observed = [];

        using IDisposable _ = b.ListenForValueChanges(observed.Add);

        // Caught runs the lambda before it returns, thus the lambda cannot have a longer life than
        // the using block.
        // ReSharper disable AccessToDisposedClosure
        Exception? caught = Caught(() => b.Value = "refused");

        // ReSharper restore AccessToDisposedClosure

        Exception? thrown = await Assert.That(scheduler.RunAll).ThrowsExactly<InvalidOperationException>();

        await Assert.That(caught).IsNull().Because("the binding engine is not the place to report a defect");
        await Assert.That(thrown).IsSameReferenceAs(defect);

        await Assert.That(observed)
            .IsEquivalentTo(expected: ["kept"], ordering: CollectionOrdering.Matching)
            .Because("the refresh ran before the throw");

        await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("the throw comes one time");
    }

    // A handler of writes that failed gets the failure in place of the throw. It runs on the binding
    // thread, after the refresh, thus the property agrees with the cell when the handler runs.
    [Test]
    public async Task TwoWayGivesAThrowFromTheGraphToTheHandlerOnTheBindingThread()
    {
        InvalidOperationException defect = new("The graph refused the value.");
        QueueingScheduler scheduler = new();
        StreamSink<string> editsStreamSink = Stream.CreateSink<string>();
        Cell<string> acceptedCell = editsStreamSink.Map(v => v == "refused" ? throw defect : v).Hold("kept");
        List<string> events = [];
        List<BindableWriteFailure> failures = [];

        using ITwoWayBindableValue<string> b = acceptedCell.ToTwoWayImpl(
            editsStreamSink: editsStreamSink,
            scheduler: scheduler,
            handleWriteFailure: failure =>
            {
                failures.Add(failure);
                events.Add("failure of " + failure.Value);
            });

        using IDisposable _ = b.ListenForValueChanges(v => events.Add("value " + v));

        // Caught runs the lambda before it returns, thus the lambda cannot have a longer life than
        // the using block.
        // ReSharper disable AccessToDisposedClosure
        Exception? caught = Caught(() => b.Value = "refused");

        // ReSharper restore AccessToDisposedClosure

        await Assert.That(caught).IsNull().Because("the binding engine is not the place to report a defect");
        await Assert.That(events).IsEmpty().Because("the handler runs on the binding thread");

        Exception? thrown = Caught(() => scheduler.RunAll());

        await Assert.That(thrown).IsNull().Because("the handler took the failure");

        await Assert.That(events)
            .IsEquivalentTo(expected: ["value kept", "failure of refused"], ordering: CollectionOrdering.Matching)
            .Because("the refresh ran before the handler");

        await Assert.That(failures[0].Exception).IsSameReferenceAs(defect);
        await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("the handler runs one time");
    }

    // A handler that throws gives the failure back to the binding thread, as with no handler.
    [Test]
    public async Task AThrowFromTheHandlerOfFailedWritesGoesToTheBindingThread()
    {
        InvalidOperationException defect = new("The graph refused the value.");
        InvalidOperationException fromHandler = new("The handler cannot continue.");
        QueueingScheduler scheduler = new();
        StreamSink<string> editsStreamSink = Stream.CreateSink<string>();
        Cell<string> acceptedCell = editsStreamSink.Map(v => v == "refused" ? throw defect : v).Hold("kept");

        using ITwoWayBindableValue<string> b = acceptedCell.ToTwoWayImpl(
            editsStreamSink: editsStreamSink,
            scheduler: scheduler,
            handleWriteFailure: _ => throw fromHandler);

        b.Value = "refused";

        Exception? thrown = await Assert.That(scheduler.RunAll).ThrowsExactly<InvalidOperationException>();

        await Assert.That(thrown).IsSameReferenceAs(fromHandler);
        await Assert.That(b.Value).IsEqualTo("kept");
    }

    // A write in an open transaction has a caller that can catch its throw, the code that opened
    // the transaction. Thus, the handler of writes that failed does not get it.
    [Test]
    public async Task AWriteInAnOpenTransactionDoesNotGoToTheHandlerOfFailedWrites()
    {
        InvalidOperationException defect = new("The graph refused the value.");
        QueueingScheduler scheduler = new();
        StreamSink<string> editsStreamSink = Stream.CreateSink<string>();
        Cell<string> acceptedCell = editsStreamSink.Map(v => v == "refused" ? throw defect : v).Hold("kept");
        List<BindableWriteFailure> failures = [];

        using ITwoWayBindableValue<string> b = acceptedCell.ToTwoWayImpl(
            editsStreamSink: editsStreamSink,
            scheduler: scheduler,
            handleWriteFailure: failures.Add);

        // The lambda runs immediately in RunVoid, thus it cannot have a longer life than the
        // using block.
        // ReSharper disable AccessToDisposedClosure
        Exception? thrown =
            await Assert.That(() => Transaction.RunVoid(() => b.Value = "refused"))
                .ThrowsExactly<InvalidOperationException>();

        // ReSharper restore AccessToDisposedClosure

        await Assert.That(thrown).IsSameReferenceAs(defect);

        scheduler.RunAll();

        await Assert.That(failures).IsEmpty();
        await Assert.That(b.Value).IsEqualTo("kept");
    }

    // A write in an open transaction waits until that transaction releases the lock. Thus, a throw
    // from the graph comes out of the code that opened the transaction. A binding
    // engine opens no transaction, thus that code is not a binding engine. The scheduler does not
    // throw it a second time.
    [Test]
    public async Task AWriteInAnOpenTransactionLeavesItsThrowToThatTransaction()
    {
        InvalidOperationException defect = new("The graph refused the value.");
        QueueingScheduler scheduler = new();
        StreamSink<string> editsStreamSink = Stream.CreateSink<string>();
        Cell<string> acceptedCell = editsStreamSink.Map(v => v == "refused" ? throw defect : v).Hold("kept");

        using ITwoWayBindableValue<string> b =
            acceptedCell.ToTwoWayImpl(editsStreamSink: editsStreamSink, scheduler: scheduler);

        // The lambda runs immediately in RunVoid, thus it cannot have a longer life than the
        // using block.
        // ReSharper disable AccessToDisposedClosure
        Exception? thrown =
            await Assert.That(() => Transaction.RunVoid(() => b.Value = "refused"))
                .ThrowsExactly<InvalidOperationException>();

        // ReSharper restore AccessToDisposedClosure

        await Assert.That(thrown).IsSameReferenceAs(defect);

        scheduler.RunAll();

        await Assert.That(b.Value).IsEqualTo("kept");
    }

    // A nested message loop can deliver a write into a transaction that then fails for a cause
    // that has no connection to the write. The write must reach the graph also then. Before, it
    // waited in the post queue of that transaction, and the failure discarded it.
    [Test]
    public async Task AWriteInAnOpenTransactionThatFailsReachesTheGraph()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> cellSink = Cell.CreateSink(0);
        CellSink<int> otherCellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = cellSink.ToTwoWayImpl(scheduler: scheduler);

        _ = b.Value;

        // The listener runs immediately in the Send below, thus it cannot have a longer life than
        // the using block.
        // ReSharper disable AccessToDisposedClosure
        IListener nestedListener = otherCellSink.Updates().Listen(_ =>
        {
            b.Value = 5;

            throw new InvalidOperationException("from the graph");
        });

        // ReSharper restore AccessToDisposedClosure

        try
        {
            await Assert.That(() => otherCellSink.Send(1)).ThrowsExactly<InvalidOperationException>();
        }
        finally
        {
            nestedListener.Dispose();
        }

        int cellAfterTheFailure = cellSink.Sample();

        scheduler.RunAll();

        await Assert.That(cellAfterTheFailure).IsEqualTo(5).Because("the write ran after the transaction failed");
        await Assert.That(b.Value).IsEqualTo(5).Because("and the value agrees with the cell");
    }

    // Nothing changes for a scheduler with no thread of its own. Thus, each test that exists,
    // and each host with no UI, continues to operate.
    [Test]
    public async Task TheImmediateSchedulerNeverRejectsAThread()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = cellSink.ToTwoWayImpl(scheduler: BindingScheduler.Immediate);

        Exception? caught = CaughtOffTheBindingThread(state: b, body: static target => target.Value = 5);

        await Assert.That(caught).IsNull().Because("the immediate scheduler runs work wherever it is called");
        await Assert.That(cellSink.Sample()).IsEqualTo(5);
    }

    // The cost and the result of a group of updates. One refresh is in the queue at a time, and
    // it samples the cell after each update of the group. Before, each update posted a refresh,
    // the first did the work, and the others found no change.
    [Test]
    public async Task ABurstOfUpdatesQueuesARefreshEachButNotifiesOnce()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> cellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = cellSink.ToTwoWayImpl(scheduler: scheduler);

        List<int> observed = [];

        using IDisposable _ = b.ListenForValueChanges(observed.Add);

        cellSink.Send(1);
        cellSink.Send(2);
        cellSink.Send(3);

        int ran = scheduler.RunAll();

        await Assert.That(ran).IsEqualTo(1).Because("the second and third updates find a refresh in the queue");

        await Assert.That(observed)
            .IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching)
            .Because("and that refresh samples the settled cell");

        await Assert.That(b.Value).IsEqualTo(3);
    }

    // This is the same as the two-way value above, and it was different before. A one-way value
    // carried the value of each update, and a drain announced each value in sequence. It now
    // keeps the newest update in a slot, and each refresh reads that. Thus, three refreshes
    // announce one time, with the last value. Nothing samples: the value comes with the outcome
    // of its transaction, as before.
    [Test]
    public async Task ABurstOfUpdatesReachesAOneWayValueAsItsLastValue()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> cellSink = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b = cellSink.ToOneWayImpl(scheduler: scheduler);

        List<int> observed = [];

        using IDisposable _ = b.ListenForValueChanges(observed.Add);

        cellSink.Send(1);
        cellSink.Send(2);
        cellSink.Send(3);

        int ran = scheduler.RunAll();

        await Assert.That(ran).IsEqualTo(1).Because("the second and third updates find a refresh in the queue");

        await Assert.That(observed)
            .IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching)
            .Because("and that refresh reads the newest update");

        await Assert.That(b.Value).IsEqualTo(3).Because("and the value delivered agrees with the cell");
    }

    // The slot holds the newest update with the outcome of its own transaction. The first
    // refresh finds that the transaction of the newest update did not commit, thus it reads the
    // cell. That shows the value that the earlier update committed. The second refresh finds no
    // change.
    [Test]
    public async Task AOneWayRefreshReadsTheCellWhenTheNewerUpdateComesFromATransactionThatFailed()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> cellSink = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b = cellSink.ToOneWayImpl(scheduler: scheduler);

        List<int> observed = [];

        using IDisposable _ = b.ListenForValueChanges(observed.Add);

        cellSink.Send(1);

        IListener throwsListener =
            cellSink.Updates().Listen(static _ => throw new InvalidOperationException("from the graph"));

        try
        {
            cellSink.Send(2);
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            throwsListener.Dispose();
        }

        scheduler.RunAll();

        await Assert.That(observed)
            .IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching)
            .Because("the cell holds 1, and the refresh does not show the 2 that the failed transaction discarded");

        await Assert.That(b.Value).IsEqualTo(1);
    }

    // A nested message loop can run the queue from a callback, while the transaction that
    // updated the cell is open on the binding thread. The update found a refresh in the queue
    // and posted nothing. That refresh reads the newest update, whose transaction did not end.
    // A read of the cell in that transaction gives the value before the update. Thus, the
    // refresh posts itself again and runs after the transaction.
    [Test]
    public async Task AOneWayRefreshThatRunsInTheUpdatingTransactionWaitsForIt()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> cellSink = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b = cellSink.ToOneWayImpl(scheduler: scheduler);

        List<int> observed = [];

        using IDisposable _ = b.ListenForValueChanges(observed.Add);

        cellSink.Send(1);

        int ranInside = 0;

        // This listener is newer than the listener of the bindable, thus it runs after it. The
        // update of 2 found the refresh of 1 in the queue before this runs the queue.
        IListener pumpListener = cellSink.Updates().Listen(v =>
        {
            if (v == 2)
            {
                ranInside = scheduler.RunAll();
            }
        });

        cellSink.Send(2);
        pumpListener.Dispose();

        int ranAfter = scheduler.RunAll();

        await Assert.That(ranInside).IsEqualTo(1).Because("the refresh of 1 ran in the transaction of 2");
        await Assert.That(ranAfter).IsEqualTo(1).Because("and posted itself again for after that transaction");

        await Assert.That(observed)
            .IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching)
            .Because("the refresh in the transaction announced nothing, and the one after it announced 2");

        await Assert.That(b.Value).IsEqualTo(2);
    }

    // The same for a two-way value, whose refresh samples. A sample in the open transaction gives
    // the value before the update.
    [Test]
    public async Task ATwoWayRefreshThatRunsInTheUpdatingTransactionWaitsForIt()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> cellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = cellSink.ToTwoWayImpl(scheduler: scheduler);

        List<int> observed = [];

        using IDisposable _ = b.ListenForValueChanges(observed.Add);

        cellSink.Send(1);

        int ranInside = 0;

        IListener pumpListener = cellSink.Updates().Listen(v =>
        {
            if (v == 2)
            {
                ranInside = scheduler.RunAll();
            }
        });

        cellSink.Send(2);
        pumpListener.Dispose();

        int ranAfter = scheduler.RunAll();

        await Assert.That(ranInside).IsEqualTo(1).Because("the refresh of 1 ran in the transaction of 2");
        await Assert.That(ranAfter).IsEqualTo(1).Because("and posted itself again for after that transaction");

        await Assert.That(observed)
            .IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching)
            .Because("the refresh in the transaction announced nothing, and the one after it announced 2");

        await Assert.That(b.Value).IsEqualTo(2);
    }

    // The same nested drain, in a transaction that then fails. The refresh that waits must post
    // again also then. Before, it waited in the post queue of the transaction, which the failure
    // discarded. The refresh cleared its flag before that. The update found the flag set and
    // registered no discard. Thus, nothing posted again, and the value stayed at 0 until the next
    // update, although the cell held 1.
    [Test]
    public async Task AOneWayRefreshThatWaitsForAnUpdatingTransactionThatFailsPostsAgain()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> cellSink = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b = cellSink.ToOneWayImpl(scheduler: scheduler);

        List<int> observed = [];

        using IDisposable _ = b.ListenForValueChanges(observed.Add);

        cellSink.Send(1);

        int ranInside = 0;

        // This listener is newer than the listener of the bindable, thus it runs after it.
        IListener pumpListener = cellSink.Updates().Listen(v =>
        {
            if (v == 2)
            {
                ranInside = scheduler.RunAll();

                throw new InvalidOperationException("from the graph");
            }
        });

        try
        {
            await Assert.That(() => cellSink.Send(2)).ThrowsExactly<InvalidOperationException>();
        }
        finally
        {
            pumpListener.Dispose();
        }

        int ranAfter = scheduler.RunAll();

        await Assert.That(ranInside).IsEqualTo(1).Because("the refresh of 1 ran in the transaction of 2");
        await Assert.That(ranAfter).IsEqualTo(1).Because("and posted itself again, although that transaction failed");

        await Assert.That(observed)
            .IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching)
            .Because("the refresh after the failure read the cell, which holds 1");

        await Assert.That(b.Value).IsEqualTo(1);
    }

    // The same for a two-way value. A lost refresh also left the count of posts above the count
    // at the last sample. Thus, the setter sent each write, also a write equal to the shown value.
    [Test]
    public async Task ATwoWayRefreshThatWaitsForAnUpdatingTransactionThatFailsPostsAgain()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> cellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = cellSink.ToTwoWayImpl(scheduler: scheduler);

        List<int> observed = [];

        using IDisposable _ = b.ListenForValueChanges(observed.Add);

        cellSink.Send(1);

        int ranInside = 0;

        IListener pumpListener = cellSink.Updates().Listen(v =>
        {
            if (v == 2)
            {
                ranInside = scheduler.RunAll();

                throw new InvalidOperationException("from the graph");
            }
        });

        try
        {
            await Assert.That(() => cellSink.Send(2)).ThrowsExactly<InvalidOperationException>();
        }
        finally
        {
            pumpListener.Dispose();
        }

        int ranAfter = scheduler.RunAll();

        List<int> writes = [];
        IListener recordsListener = cellSink.Updates().Listen(writes.Add);

        b.Value = b.Value;
        scheduler.RunAll();

        recordsListener.Dispose();

        await Assert.That(ranInside).IsEqualTo(1).Because("the refresh of 1 ran in the transaction of 2");
        await Assert.That(ranAfter).IsEqualTo(1).Because("and posted itself again, although that transaction failed");

        await Assert.That(observed)
            .IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching)
            .Because("the refresh after the failure sampled the cell, which holds 1");

        await Assert.That(b.Value).IsEqualTo(1);
        await Assert.That(writes).IsEmpty().Because("a write equal to the shown value is not sent");
    }

    // A scheduler that drops the posts of a transaction that fails breaks the contract on
    // IBindingScheduler.Post. The value must lose nothing that its next refresh does not bring
    // back. Before, the two-way value counted each refresh in the queue, and only the refresh took
    // the count back. A dropped refresh kept the count above zero. The setter then sent each write
    // to the graph, also a write equal to the value on the screen.
    [Test]
    public async Task ATwoWayValueRecoversFromARefreshThatTheSchedulerDropped()
    {
        DroppingScheduler scheduler = new();
        CellSink<int> cellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = cellSink.ToTwoWayImpl(scheduler: scheduler);

        _ = b.Value;

        IListener throwsListener =
            cellSink.Updates().Listen(static _ => throw new InvalidOperationException("from the graph"));

        try
        {
            await Assert.That(() => cellSink.Send(7)).ThrowsExactly<InvalidOperationException>();
        }
        finally
        {
            throwsListener.Dispose();
        }

        int ranAfterTheFailure = scheduler.RunAll();

        cellSink.Send(5);
        scheduler.RunAll();

        List<int> writes = [];
        IListener recordsListener = cellSink.Updates().Listen(writes.Add);

        b.Value = b.Value;
        b.Value = b.Value;
        scheduler.RunAll();

        recordsListener.Dispose();

        await Assert.That(ranAfterTheFailure).IsEqualTo(0).Because("precondition: the scheduler dropped the refresh");
        await Assert.That(b.Value).IsEqualTo(5).Because("the next update posts a refresh again");
        await Assert.That(writes).IsEmpty().Because("a write equal to the shown value is not sent");
    }

    // The same for a one-way value, which holds no count. This held before also.
    [Test]
    public async Task AOneWayValueRecoversFromARefreshThatTheSchedulerDropped()
    {
        DroppingScheduler scheduler = new();
        CellSink<int> cellSink = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b = cellSink.ToOneWayImpl(scheduler: scheduler);

        _ = b.Value;

        IListener throwsListener =
            cellSink.Updates().Listen(static _ => throw new InvalidOperationException("from the graph"));

        try
        {
            await Assert.That(() => cellSink.Send(7)).ThrowsExactly<InvalidOperationException>();
        }
        finally
        {
            throwsListener.Dispose();
        }

        int ranAfterTheFailure = scheduler.RunAll();

        cellSink.Send(5);
        scheduler.RunAll();

        await Assert.That(ranAfterTheFailure).IsEqualTo(0).Because("precondition: the scheduler dropped the refresh");
        await Assert.That(b.Value).IsEqualTo(5);
    }

    // After an update whose transaction failed, that transaction is over. Thus, a refresh of a
    // one-way value that runs in a different transaction reads the cell there. Before, the refresh
    // waited also after the failure, and a drain in a transaction made no progress.
    [Test]
    public async Task AOneWayRefreshInATransactionAfterAFailedUpdateReadsTheCell()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> cellSink = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b = cellSink.ToOneWayImpl(scheduler: scheduler);

        List<int> observed = [];

        using IDisposable _ = b.ListenForValueChanges(observed.Add);

        cellSink.Send(1);

        IListener throwsListener =
            cellSink.Updates().Listen(static _ => throw new InvalidOperationException("from the graph"));

        try
        {
            cellSink.Send(2);
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            throwsListener.Dispose();
        }

        // A drain in a transaction, as a nested message loop runs it from a callback.
        int ranInside = 0;
        Transaction.RunVoid(() => ranInside = scheduler.RunAll());
        int shownAfterTheDrain = b.Value;
        List<int> observedAfterTheDrain = [.. observed];
        int ranAfter = scheduler.RunAll();

        await Assert.That(ranInside).IsEqualTo(1).Because("the refresh of 1 ran in the transaction");
        await Assert.That(shownAfterTheDrain).IsEqualTo(1).Because("it read the cell, which holds 1");

        await Assert.That(observedAfterTheDrain)
            .IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);

        await Assert.That(ranAfter).IsEqualTo(0).Because("and it did not post itself again");
    }

    // The same for a two-way value.
    [Test]
    public async Task ATwoWayRefreshInATransactionAfterAFailedUpdateReadsTheCell()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> cellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = cellSink.ToTwoWayImpl(scheduler: scheduler);

        List<int> observed = [];

        using IDisposable _ = b.ListenForValueChanges(observed.Add);

        cellSink.Send(1);

        IListener throwsListener =
            cellSink.Updates().Listen(static _ => throw new InvalidOperationException("from the graph"));

        try
        {
            cellSink.Send(2);
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            throwsListener.Dispose();
        }

        // A drain in a transaction, as a nested message loop runs it from a callback.
        int ranInside = 0;
        Transaction.RunVoid(() => ranInside = scheduler.RunAll());
        int shownAfterTheDrain = b.Value;
        List<int> observedAfterTheDrain = [.. observed];
        int ranAfter = scheduler.RunAll();

        await Assert.That(ranInside).IsEqualTo(1).Because("the refresh of 1 ran in the transaction");
        await Assert.That(shownAfterTheDrain).IsEqualTo(1).Because("it read the cell, which holds 1");

        await Assert.That(observedAfterTheDrain)
            .IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);

        await Assert.That(ranAfter).IsEqualTo(0).Because("and it did not post itself again");
    }

    /// <summary>
    ///     Queues as <see cref="QueueingScheduler" /> does, but drops the posts of a
    ///     transaction that fails. A transaction discards its posted actions when it
    ///     fails, and this scheduler puts each post in the queue with one.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this scheduler breaks, which the
    // interface cannot.
    private sealed class DroppingScheduler : IBindingScheduler
    {
        private readonly Queue<Action> queue = new();

        /// <inheritdoc />
        public bool CheckAccess() => true;

        /// <inheritdoc />
        public void Post(Action action) => Transaction.Post(() => this.queue.Enqueue(action));

        internal int RunAll()
        {
            int ran = 0;

            while (this.queue.Count > 0)
            {
                this.queue.Dequeue()();
                ran++;
            }

            return ran;
        }
    }
}
