using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Exceptions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Tests the bindable values. Each test runs with
///     <see cref="BindingScheduler.Immediate" />, which shows a notification with
///     no dispatcher. It gives the same sequence as a scheduler on a dispatcher,
///     because it defers to the end of the current transaction as that scheduler
///     does.
/// </summary>
public sealed class BindableValueTests
{
    private static IOneWayBindableValue<T> OneWay<T>(Cell<T> cell) =>
        cell.ToOneWayImpl(scheduler: BindingScheduler.Immediate);

    private static ITwoWayBindableValue<T> TwoWay<T>(CellSink<T> cellSink) =>
        cellSink.ToTwoWayImpl(scheduler: BindingScheduler.Immediate);

    private static List<string?> RecordNotifications(INotifyPropertyChanged source)
    {
        List<string?> names = [];
        source.PropertyChanged += (_, e) => names.Add(e.PropertyName);
        return names;
    }

    // With this scheduler, a post from a transaction that fails runs after the lock is free, as a
    // dispatcher runs it. The refresh then reads the cell, which holds the committed value. Thus,
    // the value sees nothing from such a transaction.
    [Test]
    public async Task OneWayShowsTheCommittedValueAfterATransactionThatFails()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        IOneWayBindableValue<int> oneWay = cellSink.ToOneWayImpl(scheduler: BindingScheduler.Immediate);
        int initial = oneWay.Value;
        int notifications = 0;
        oneWay.PropertyChanged += (_, _) => notifications++;

        IListener throwsListener =
            cellSink.Updates().Listen(static _ => throw new InvalidOperationException("from the graph"));

        try
        {
            cellSink.Send(5);
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            throwsListener.Dispose();
        }

        await Assert.That(initial).IsEqualTo(1);
        await Assert.That(oneWay.Value).IsEqualTo(1);
        await Assert.That(notifications).IsEqualTo(0);

        cellSink.Send(7);

        await Assert.That(oneWay.Value).IsEqualTo(7);
        await Assert.That(notifications).IsEqualTo(1);
        oneWay.Dispose();
    }

    // The root commits before it runs its posted actions. A posted action that throws stopped the
    // others, and the refresh of the value was one of them. Its flag stayed set, because the last
    // actions committed first, and the value did not refresh again.
    [Test]
    public async Task OneWayKeepsRefreshingAfterAPostedActionThrows()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        IOneWayBindableValue<int> oneWay = OneWay(cellSink);
        _ = oneWay.Value;

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    Transaction.Post(static () => throw new InvalidOperationException("posted"));
                    cellSink.Send(1);
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(oneWay.Value).IsEqualTo(1).Because("the refresh runs although the posted action threw");

        cellSink.Send(2);
        cellSink.Send(3);

        await Assert.That(oneWay.Value).IsEqualTo(3).Because("the refresh flag is clear");
        oneWay.Dispose();
    }

    // The same strand as above, for a two-way value.
    [Test]
    public async Task TwoWayKeepsRefreshingAfterAPostedActionThrows()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        ITwoWayBindableValue<int> twoWay = TwoWay(cellSink);
        _ = twoWay.Value;

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    Transaction.Post(static () => throw new InvalidOperationException("posted"));
                    cellSink.Send(1);
                }))
            .ThrowsExactly<InvalidOperationException>();

        cellSink.Send(5);

        await Assert.That(twoWay.Value).IsEqualTo(5);
        twoWay.Dispose();
    }

    // A failure discarded the refresh with the queue of the transaction, and no code decreased the
    // count of pending refreshes. The setter then skipped its equality test permanently, and sent
    // each write to the graph.
    [Test]
    public async Task TwoWayKeepsItsEqualityTestAfterATransactionThatFails()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        ITwoWayBindableValue<int> twoWay = TwoWay(cellSink);
        _ = twoWay.Value;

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

        List<int> writes = [];
        IListener recordsListener = cellSink.Updates().Listen(writes.Add);

        twoWay.Value = twoWay.Value;
        twoWay.Value = twoWay.Value;

        await Assert.That(writes).IsEmpty().Because("a write equal to the shown value is not sent");

        recordsListener.Dispose();
        twoWay.Dispose();
    }

    [Test]
    public async Task OneWayShowsTheCommittedValueWithASchedulerThatRunsDuringPropagation()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        ThreadPerActionScheduler scheduler = new();
        IOneWayBindableValue<int> oneWay = cellSink.ToOneWayImpl(scheduler: scheduler);
        bool finishedWhileTheTransactionWasOpen = false;

        // This listener runs after the listener of the value. The value posted, the thread runs
        // the action, and this transaction then fails. The action reads the cell, because the
        // outcome is not known, and that read waits for the transaction. Thus, the wait here must
        // time out.
        IListener throwsListener = cellSink.Updates().Listen(_ =>
        {
            scheduler.AnActionStarted.Wait();
            finishedWhileTheTransactionWasOpen = scheduler.AnActionFinished.Wait(TimeSpan.FromMilliseconds(500));
            throw new InvalidOperationException("from the graph");
        });

        try
        {
            cellSink.Send(5);
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            throwsListener.Dispose();
        }

        scheduler.Join();

        await Assert.That(finishedWhileTheTransactionWasOpen).IsFalse();
        await Assert.That(oneWay.Value).IsEqualTo(1);

        cellSink.Send(7);
        scheduler.Join();

        await Assert.That(oneWay.Value).IsEqualTo(7);
        oneWay.Dispose();
    }

    // A bindable made in a transaction takes its first value at the end of that transaction.
    // The transaction can fail after the sample phase took that value, when a lazy initial value
    // throws in that phase. The bindable must then read its cell, and not show the value from the
    // transaction that failed.
    [Test]
    public async Task OneWayMadeInATransactionThatFailsStartsFromTheCommittedValue()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        IOneWayBindableValue<int>? oneWay = null;

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    oneWay = cellSink.ToOneWayImpl(scheduler: BindingScheduler.Immediate);
                    cellSink.Send(5);

                    Stream.Never<int>()
                        .HoldLazy(
                            LazySample.Defer<int>(
                                static () => throw new InvalidOperationException("from the sample phase")));
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(oneWay?.Value).IsEqualTo(1);
        oneWay?.Dispose();
    }

    [Test]
    public async Task OneWayStartsAtTheCellsCurrentValue()
    {
        CellSink<int> cellSink = Cell.CreateSink(7);

        using IOneWayBindableValue<int> b = OneWay(cellSink);

        await Assert.That(b.Value).IsEqualTo(7).Because("the constructor samples rather than waiting for an update");
    }

    [Test]
    public async Task OneWayFollowsTheCellAndNotifiesOnce()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b = OneWay(cellSink);

        List<string?> names = RecordNotifications(b);

        cellSink.Send(1);
        cellSink.Send(2);

        await Assert.That(b.Value).IsEqualTo(2);
        string?[] expected = ["Value", "Value"];

        await Assert.That(names).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    // The name of the property is necessary. The documented binding path is
    // {Binding Foo.Value}. Thus, a notification with a different name does not update the view,
    // and it gives no warning.
    [Test]
    public async Task OneWayRaisesForTheValueProperty()
    {
        CellSink<string> cellSink = Cell.CreateSink("a");

        using IOneWayBindableValue<string> b = OneWay(cellSink);

        List<string?> names = RecordNotifications(b);

        cellSink.Send("b");

        string?[] expected = ["Value"];

        await Assert.That(names).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task OneWayDoesNotNotifyWhenTheValueIsUnchanged()
    {
        CellSink<int> cellSink = Cell.CreateSink(3);

        using IOneWayBindableValue<int> b = OneWay(cellSink);

        List<string?> names = RecordNotifications(b);

        cellSink.Send(3);

        await Assert.That(names).IsEmpty().Because("an update carrying the same value is not a change");
    }

    [Test]
    public async Task OneWayStopsFollowingOnceDisposed()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        IOneWayBindableValue<int> b = OneWay(cellSink);

        b.Dispose();
        cellSink.Send(9);

        await Assert.That(b.Value).IsEqualTo(0).Because("a disposed bindable is detached from its cell");
    }

    [Test]
    public async Task TwoWayPushesWritesIntoTheGraph()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = TwoWay(cellSink);

        b.Value = 5;

        await Assert.That(cellSink.Sample()).IsEqualTo(5).Because("the write reached the sink");
        await Assert.That(b.Value).IsEqualTo(5);
    }

    [Test]
    public async Task TwoWayFollowsTheCellWhenTheGraphIsTheWriter()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = TwoWay(cellSink);

        List<string?> names = RecordNotifications(b);

        cellSink.Send(4);

        await Assert.That(b.Value).IsEqualTo(4);
        string?[] expected = ["Value"];

        await Assert.That(names).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    // More than one control usually binds to a two-way value. A checkbox writes it, and the same
    // answer makes other controls available or visible. Only the control that wrote knows the
    // value. Thus, a write that the graph accepts with no change is a change to each other
    // binding, and this class must announce it or those bindings do not change.
    [Test]
    public async Task TwoWayNotifiesWhenTheViewIsTheWriter()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = TwoWay(cellSink);

        List<string?> names = RecordNotifications(b);

        b.Value = 5;

        string?[] expected = ["Value"];

        await Assert.That(names)
            .IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching)
            .Because("a second binding to this property has no other way to learn of the write");

        await Assert.That(b.Value).IsEqualTo(5);
    }

    // The opposite test. A notification for a write that changed nothing makes each binding read
    // the value again for no cause. The equality test prevents that.
    [Test]
    public async Task TwoWayDoesNotNotifyForAWriteThatChangesNothing()
    {
        CellSink<int> cellSink = Cell.CreateSink(5);

        using ITwoWayBindableValue<int> b = TwoWay(cellSink);

        List<string?> names = RecordNotifications(b);

        b.Value = 5;

        await Assert.That(names).IsEmpty().Because("nothing changed, so there is nothing to announce");
    }

    // A second write of the same value announces nothing. Thus, a control that writes at each
    // keystroke does not make the other controls read the value at each keystroke.
    [Test]
    public async Task TwoWayNotifiesOncePerActualChange()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = TwoWay(cellSink);

        List<string?> names = RecordNotifications(b);

        b.Value = 1;
        b.Value = 1;
        b.Value = 2;
        b.Value = 2;

        string?[] expected = ["Value", "Value"];

        await Assert.That(names).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    // A value that the comparer calls equal is equal to each part of this class. A value of the
    // cell that differs only in a part that the comparer ignores must not replace the value that
    // the view shows. There is no notification for such a value. Thus, the replacement stays with
    // no correction, and the property reports a value that the view never showed.
    [Test]
    public async Task TwoWayKeepsItsValueWhenTheComparerCallsTheCellsEquivalent()
    {
        CellSink<string> cellSink = Cell.CreateSink("abc");

        using ITwoWayBindableValue<string> b =
            cellSink.ToTwoWayImpl(scheduler: BindingScheduler.Immediate, comparer: StringComparer.OrdinalIgnoreCase);

        List<string?> names = RecordNotifications(b);

        cellSink.Send("ABC");

        await Assert.That(names).IsEmpty().Because("the comparer says nothing changed");

        await Assert.That(b.Value)
            .IsEqualTo("abc")
            .Because("an unannounced change would leave the property disagreeing with the view");
    }

    // The graph is the authority. A write that the graph changes must come back corrected, or
    // the view continues to show a value that the graph did not accept.
    [Test]
    public async Task TwoWayReconcilesAWriteTheGraphNormalizes()
    {
        StreamSink<string> editsStreamSink = Stream.CreateSink<string>();
        Cell<string> upperCasedCell = editsStreamSink.Map(static v => v.ToUpperInvariant()).Hold(string.Empty);

        using ITwoWayBindableValue<string> b =
            upperCasedCell.ToTwoWayImpl(editsStreamSink: editsStreamSink, scheduler: BindingScheduler.Immediate);

        List<string?> names = RecordNotifications(b);

        b.Value = "abc";

        await Assert.That(b.Value).IsEqualTo("ABC").Because("the cell's value wins over the optimistic one");

        string?[] expected = ["Value"];

        await Assert.That(names)
            .IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching)
            .Because("announced once, carrying what the graph settled on rather than what was written");
    }

    // A throw from the graph stops the transaction of the write. A refresh that waits in that
    // transaction stops with it. Thus, the property continues to report the value that the graph
    // did not accept, and no binding gets the value of the cell.
    [Test]
    public async Task TwoWayReconcilesAWriteTheGraphThrowsOn()
    {
        InvalidOperationException defect = new("The graph refused the value.");
        StreamSink<string> editsStreamSink = Stream.CreateSink<string>();
        Cell<string> acceptedCell = editsStreamSink.Map(v => v == "refused" ? throw defect : v).Hold("kept");

        using ITwoWayBindableValue<string> b =
            acceptedCell.ToTwoWayImpl(editsStreamSink: editsStreamSink, scheduler: BindingScheduler.Immediate);

        List<string?> names = RecordNotifications(b);

        // The assertion runs the lambda before it returns, thus the lambda cannot have a longer life
        // than the using block.
        // ReSharper disable AccessToDisposedClosure
        Exception? thrown = await Assert.That(() => b.Value = "refused").ThrowsExactly<InvalidOperationException>();

        // ReSharper restore AccessToDisposedClosure

        await Assert.That(thrown).IsSameReferenceAs(defect);
        await Assert.That(b.Value).IsEqualTo("kept").Because("the cell's value replaces the refused one");

        string?[] expected = ["Value"];

        await Assert.That(names)
            .IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching)
            .Because("the view that wrote the refused value gets the cell's value back");
    }

    // With a handler of writes that failed, BindingScheduler.Immediate runs the handler before the
    // setter returns, and the setter does not throw. A test then sees the failure as an application does.
    [Test]
    public async Task TwoWayGivesAWriteTheGraphThrowsOnToTheHandler()
    {
        InvalidOperationException defect = new("The graph refused the value.");
        StreamSink<string> editsStreamSink = Stream.CreateSink<string>();
        Cell<string> acceptedCell = editsStreamSink.Map(v => v == "refused" ? throw defect : v).Hold("kept");
        List<BindableWriteFailure> failures = [];

        using ITwoWayBindableValue<string> b = acceptedCell.ToTwoWayImpl(
            editsStreamSink: editsStreamSink,
            scheduler: BindingScheduler.Immediate,
            handleWriteFailure: failures.Add);

        b.Value = "refused";

        await Assert.That(failures).Count().IsEqualTo(1);
        await Assert.That(failures[0].Exception).IsSameReferenceAs(defect);
        await Assert.That(failures[0].Value).IsEqualTo("refused");
        await Assert.That(b.Value).IsEqualTo("kept").Because("the cell's value replaces the refused one");
    }

    [Test]
    public async Task AWriteFailureRejectsANullException() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(static () => new BindableWriteFailure(exception: null!, value: 1))
            .ThrowsExactly<ArgumentNullException>();

    [Test]
    public async Task TwoWayThrowsOnceDisposed()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        ITwoWayBindableValue<int> b = TwoWay(cellSink);

        b.Dispose();

        await Assert.That(() => b.Value = 1).ThrowsExactly<ObjectDisposedException>();
    }

    // In an open transaction the write waits until that transaction releases the lock. A Dispose
    // in that interval comes before the write, thus the write must not reach the graph.
    [Test]
    public async Task TwoWayDisposedInTheTransactionOfAWriteSendsNothing()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        ITwoWayBindableValue<int> b = TwoWay(cellSink);

        _ = b.Value;

        Transaction.RunVoid(() =>
        {
            b.Value = 9;
            b.Dispose();
        });

        await Assert.That(cellSink.Sample()).IsEqualTo(0).Because("the bindable was disposed before the write ran");
    }

    // A view model builds its bindable objects on the thread where it runs, and it does not have
    // to know which thread the binding engine uses. These tests build on a different thread,
    // with no SynchronizationContext, and then test that the sampled value is
    // correct.
    //
    // A defect in memory visibility does not always fail this test, because such a defect is
    // not repeatable. But a box behind a volatile reference holds the value, and that makes the
    // move between threads correct. A change that needs one thread again fails here
    // immediately.
    private static async Task<TResult> OnAnotherThread<TResult>(Func<TResult> f)
    {
        TResult? result = default;
        Exception? failure = null;
        SynchronizationContext? contextOnTheOtherThread = null;

        Thread thread =
            new(() =>
            {
                try
                {
                    // This code keeps the result and does not assert it here, because no code in
                    // a thread body can await.
                    contextOnTheOtherThread = SynchronizationContext.Current;

                    result = f();
                }
                catch (Exception e)
                {
                    failure = e;
                }
            });

        thread.Start();
        bool finished = thread.Join(TimeSpan.FromSeconds(10));

        await Assert.That(finished).IsTrue().Because("construction should not block");

        await Assert.That(contextOnTheOtherThread)
            .IsNull()
            .Because("the point is a thread with no context of its own");

        return failure != null
            ? throw new AssertionException(
                message: "construction threw on the other thread",
                innerException: failure)
            // ReSharper disable once NullableWarningSuppressionIsUsed - This will be non-null if failure is null.
            : result!;
    }

    [Test]
    public async Task OneWayCanBeConstructedOffTheBindingThread()
    {
        CellSink<int> cellSink = Cell.CreateSink(11);

        using IOneWayBindableValue<int> b = await OnAnotherThread(() => OneWay(cellSink));

        await Assert.That(b.Value).IsEqualTo(11).Because("the sample survived the handover");

        cellSink.Send(12);

        await Assert.That(b.Value).IsEqualTo(12).Because("and it keeps following afterward");
    }

    [Test]
    public async Task TwoWayCanBeConstructedOffTheBindingThread()
    {
        CellSink<int> cellSink = Cell.CreateSink(11);

        using ITwoWayBindableValue<int> b = await OnAnotherThread(() => TwoWay(cellSink));

        await Assert.That(b.Value).IsEqualTo(11);

        b.Value = 13;

        await Assert.That(cellSink.Sample()).IsEqualTo(13);
    }

    [Test]
    public async Task ACommandCanBeConstructedOffTheBindingThread()
    {
        CellSink<bool> enabledCellSink = Cell.CreateSink(true);

        using IBindableAction<int> a =
            await OnAnotherThread(() =>
                Stream.CreateSink<int>()
                    .ToBindableActionImpl(
                        isEnabledCell: enabledCellSink,
                        scheduler: BindingScheduler.Immediate));

        await Assert.That(a.CanExecute(null)).IsTrue().Because("the sampled enablement survived the handover");

        enabledCellSink.Send(false);

        await Assert.That(a.CanExecute(null)).IsFalse();
    }

    // Each bindable has the one interface that makes it disposable. Thus, a view model can
    // keep all of them in one collection and dispose all of them together.
    [Test]
    public async Task EveryBindableIsAnIBindable()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        StreamSink<int> editsStreamSink = Stream.CreateSink<int>();

        List<IBindable> all =
        [
            OneWay(cellSink),
            TwoWay(cellSink),
            editsStreamSink.ToBindableActionImpl(scheduler: BindingScheduler.Immediate)
        ];

        foreach (IBindable bindable in all)
        {
            bindable.Dispose();
        }

        await Assert.That(all.Count).IsEqualTo(3);
    }

    // No bindable selects a scheduler for itself. Without one, a bindable built on a thread with
    // no SynchronizationContext raised its notifications on whichever thread sent the value, and
    // the binding engine failed later and far from the cause. Each construction now fails at once.
    [Test]
    public async Task EachBindableRejectsANullScheduler()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        StreamSink<int> editsStreamSink = Stream.CreateSink<int>();

        // ReSharper disable NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(() => cellSink.ToOneWayImpl(scheduler: null!)).ThrowsExactly<ArgumentNullException>();
        await Assert.That(() => cellSink.ToTwoWayImpl(scheduler: null!)).ThrowsExactly<ArgumentNullException>();

        await Assert.That(() => cellSink.ToTwoWayImpl(editsStreamSink: editsStreamSink, scheduler: null!))
            .ThrowsExactly<ArgumentNullException>();

        await Assert.That(() => editsStreamSink.ToBindableActionImpl(scheduler: null!))
            .ThrowsExactly<ArgumentNullException>();
        // ReSharper restore NullableWarningSuppressionIsUsed
    }

    // A one-way value is one that no binding writes. A two-way value is not one, and the two are
    // each a readable value.
    [Test]
    public async Task ATwoWayValueIsReadableButNotOneWay()
    {
        await Assert.That(typeof(IOneWayBindableValue<int>).IsAssignableFrom(typeof(ITwoWayBindableValue<int>)))
            .IsFalse();

        await Assert.That(typeof(IReadableBindableValue<int>).IsAssignableFrom(typeof(ITwoWayBindableValue<int>)))
            .IsTrue();

        await Assert.That(typeof(IReadableBindableValue<int>).IsAssignableFrom(typeof(IOneWayBindableValue<int>)))
            .IsTrue();
    }
}
