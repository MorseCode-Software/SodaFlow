using System;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Tests that the refresh of a two-way value shows the value of its cell. The
///     refresh uses the value of the newest update where its transaction committed,
///     and samples the cell in each other condition.
/// </summary>
public sealed class TwoWayNewestUpdateTests
{
    // A cell with a lazy initial value gets no update before its first change. The graph refuses the
    // write of the view, thus the refresh must sample the cell to put the lazy value back.
    [Test]
    public async Task ARefreshBeforeTheFirstUpdateShowsTheLazyInitialValue()
    {
        QueueingScheduler scheduler = new();
        StreamSink<string> valuesStreamSink = Stream.CreateSink<string>();
        StreamSink<string> editsStreamSink = Stream.CreateSink<string>();
        Cell<string> cell = valuesStreamSink.HoldLazy(LazySample.Defer(static () => "lazy"));

        using ITwoWayBindableValue<string> value =
            cell.ToTwoWayImpl(editsStreamSink: editsStreamSink, scheduler: scheduler);

        value.Value = "typed";
        scheduler.RunAll();

        await Assert.That(value.Value).IsEqualTo("lazy");
    }

    // The building transaction updates the cell, and a second update comes before the refresh of the
    // first one runs. That refresh must show the second update, which is the value of the cell. Then
    // the graph refuses a write of the view, and the refresh puts the same value back.
    [Test]
    public async Task AValueBuiltInTheTransactionOfAnUpdateShowsTheNewestUpdate()
    {
        QueueingScheduler scheduler = new();
        CellSink<string> cellSink = Cell.CreateSink("old");
        StreamSink<string> editsStreamSink = Stream.CreateSink<string>();
        ITwoWayBindableValue<string>? built = null;

        Transaction.RunVoid(() =>
        {
            cellSink.Send("new");
            built = cellSink.ToTwoWayImpl(editsStreamSink: editsStreamSink, scheduler: scheduler);
        });

        // ReSharper disable once NullableWarningSuppressionIsUsed - The transaction above set it.
        using ITwoWayBindableValue<string> value = built!;

        cellSink.Send("newer");
        scheduler.RunAll();
        string shownAfterTheUpdates = value.Value;
        value.Value = "typed";
        scheduler.RunAll();

        await Assert.That(shownAfterTheUpdates).IsEqualTo("newer");
        await Assert.That(value.Value).IsEqualTo("newer");
    }

    // The update came in a transaction that failed after the value got the update. The cell keeps its
    // value from before, thus the refresh must sample it and not use the value of the update.
    [Test]
    public async Task ARefreshAfterAFailedTransactionShowsTheValueFromBefore()
    {
        QueueingScheduler scheduler = new();
        CellSink<string> cellSink = Cell.CreateSink("old");

        using ITwoWayBindableValue<string> value = cellSink.ToTwoWayImpl(scheduler: scheduler);

        _ = value.Value;

        // This listener comes after the listener of the value, thus it fires after it.
        using (cellSink.Updates().Listen(static _ => throw new InvalidOperationException("from the graph")))
        {
            try
            {
                cellSink.Send("new");
            }
            catch (InvalidOperationException)
            {
            }
        }

        scheduler.RunAll();

        await Assert.That(cellSink.Sample()).IsEqualTo("old");
        await Assert.That(value.Value).IsEqualTo("old");
    }

    // A refresh runs while the transaction of the newest update is open on a different thread. That
    // transaction then fails. The refresh must not use the value of the update. Its sample waits for
    // the transaction, and gives the value after the failure.
    [Test]
    public async Task ARefreshWhileAnUpdateOfADifferentThreadIsOpenWaitsForItsOutcome()
    {
        QueueingScheduler scheduler = new();
        CellSink<string> cellSink = Cell.CreateSink("old");

        using ITwoWayBindableValue<string> value = cellSink.ToTwoWayImpl(scheduler: scheduler);

        _ = value.Value;

        using ManualResetEventSlim updated = new();
        using ManualResetEventSlim refreshing = new();

        // This listener comes after the listener of the value, thus the value has the update when the
        // listener holds the transaction open.
        using IListener holdsListener = cellSink.Updates()
            .Listen(_ =>
            {
                // ReSharper disable AccessToDisposedClosure - The listener goes first, and the test joins its thread.
                updated.Set();
                refreshing.Wait();
                // ReSharper restore AccessToDisposedClosure

                // The refresh on the test thread now reads the value of the cell. A sample waits for
                // this transaction. A read of the update does not.
                Thread.Sleep(millisecondsTimeout: 200);

                throw new InvalidOperationException("from the graph");
            });

        Thread updater = new(() =>
        {
            try
            {
                cellSink.Send("in flight");
            }
            catch (InvalidOperationException)
            {
            }
        });

        updater.Start();
        updated.Wait();
        refreshing.Set();
        scheduler.RunAll();
        updater.Join();
        scheduler.RunAll();

        await Assert.That(cellSink.Sample()).IsEqualTo("old");
        await Assert.That(value.Value).IsEqualTo("old");
    }

    // The cell fires with a value that the comparer finds equal to the value of the update before.
    // The refresh must show the newest instance, which is the value of the cell.
    [Test]
    public async Task ARefreshShowsANewestUpdateThatTheComparerFindsEqualToTheOneBefore()
    {
        QueueingScheduler scheduler = new();
        StreamSink<string> editsStreamSink = Stream.CreateSink<string>();

        // The graph changes the write "XYZ" into "ABC", which the comparer finds equal to "abc".
        Cell<string> cell = editsStreamSink.Map(static edit => edit == "XYZ" ? "ABC" : edit).Hold("start");

        using ITwoWayBindableValue<string> value = cell.ToTwoWayImpl(
            editsStreamSink: editsStreamSink,
            scheduler: scheduler,
            comparer: StringComparer.OrdinalIgnoreCase);

        editsStreamSink.Send("abc");
        scheduler.RunAll();
        value.Value = "XYZ";
        scheduler.RunAll();

        await Assert.That(cell.Sample()).IsEqualTo("ABC");
        await Assert.That(value.Value).IsEqualTo("ABC");
    }
}
