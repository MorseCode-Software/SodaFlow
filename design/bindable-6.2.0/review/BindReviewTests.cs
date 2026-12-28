using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Tests of the review of the 6.2.0 design. Each one passes with 6.1.1 and
///     fails with the prototype.
/// </summary>
public sealed class BindReviewTests
{
    // F1: the text box gives its text when it loses the focus. A refresh of the same transaction takes the
    // focus from it. No message loop runs, and the user typed the text.
    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task ATextThatTheUserTypedReachesTheGraphWhenARefreshTakesTheFocus(bool copies, bool laterJob)
    {
        ReviewContext context = new(copies);
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<bool> enabledCellSink = Cell.CreateSink(true);
        CellSink<string> textCellSink = Cell.CreateSink("old");
        List<string> graph = [];

        using IListener graphListener = textCellSink.Updates().Listen(graph.Add);
        using IOneWayBindableValue<bool> enabledValue = enabledCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string> textValue = textCellSink.ToTwoWayImpl(scheduler: scheduler);

        // The control commits its text when it loses the focus.
        enabledValue.PropertyChanged += (_, _) => textValue.Value = "typed";

        if (laterJob)
        {
            enabledCellSink.Send(false);
            textCellSink.Send("graph");
        }
        else
        {
            Transaction.RunVoid(() =>
            {
                enabledCellSink.Send(false);
                textCellSink.Send("graph");
            });
        }

        context.RunAll();

        await Assert.That(graph).Contains("typed");
    }

    // F2: a waiting handler opens a second dialog while the job of a selection and its list starts. A job that
    // runs in the second dialog reads the order of the first one, and that order is not made.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AJobInASecondDialogDoesNotReadAnOrderThatIsNotMade(bool copies)
    {
        ReviewContext context = new(copies);
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> openCellSink = Cell.CreateSink(0);
        CellSink<string> selectedCellSink = Cell.CreateSink("b");
        CellSink<string> itemsCellSink = Cell.CreateSink("a b");
        StreamSink<int> eventStreamSink = Stream.CreateSink<int>();
        CellSink<int> laterCellSink = Cell.CreateSink(0);

        using IOneWayBindableValue<int> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<string> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<int> laterValue = laterCellSink.ToOneWayImpl(scheduler: scheduler);

        using IListener eventListener = eventStreamSink.ListenOn(
            post: scheduler.Post,
            handler: v =>
            {
                if (v == 1)
                {
                    context.ShowDialog();
                }
            });

        openValue.PropertyChanged += (_, _) => context.ShowDialog();

        Transaction.RunVoid(() =>
        {
            openCellSink.Send(1);
            eventStreamSink.Send(1);
        });

        Transaction.RunVoid(() =>
        {
            selectedCellSink.Send("d");
            itemsCellSink.Send("a d");
            eventStreamSink.Send(2);
        });

        laterCellSink.Send(1);

        Exception? thrown = null;

        try
        {
            context.RunAll();
        }
        catch (Exception e)
        {
            thrown = e;
        }

        context.RunAll();

        await Assert.That(thrown).IsNull();
        await Assert.That(laterValue.Value).IsEqualTo(1);

        laterCellSink.Send(2);
        context.RunAll();

        await Assert.That(laterValue.Value).IsEqualTo(2);
    }

    // F4: an item of the application that waits behind the job writes the value in a dialog. It runs before the
    // question, and before the refresh of the later job.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AWriteOfAnItemThatWaitedBeforeTheDialogReachesTheGraph(bool laterJob)
    {
        ReviewContext context = new(copies: false);
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> openCellSink = Cell.CreateSink(0);
        CellSink<string> textCellSink = Cell.CreateSink("old");
        List<string> graph = [];

        using IListener graphListener = textCellSink.Updates().Listen(graph.Add);
        using IOneWayBindableValue<int> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string> textValue = textCellSink.ToTwoWayImpl(scheduler: scheduler);

        openValue.PropertyChanged += (_, _) => context.ShowDialog();

        Transaction.RunVoid(() =>
        {
            openCellSink.Send(1);

            if (!laterJob)
            {
                textCellSink.Send("graph");
            }
        });

        // ReSharper disable once AccessToDisposedClosure - The context runs the item before the disposal.
        context.Post(d: _ => textValue.Value = "loaded", state: null);

        if (laterJob)
        {
            textCellSink.Send("graph");
        }

        context.RunAll();

        await Assert.That(graph).Contains("loaded");
    }

    // F5: a handler that left the event stays in the kept invocation list.
    [Test]
    public async Task ABindableDoesNotKeepAHandlerThatLeftTheEvent()
    {
        ReviewContext context = new(copies: false);
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);

        using IOneWayBindableValue<int> value = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using IListener listener = valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: static _ => { });

        WeakReference window = RaiseWithAWindow(
            value: value,
            raise: () =>
            {
                valueCellSink.Send(1);
                context.RunAll();
            });

        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        await Assert.That(window.IsAlive).IsFalse();
        GC.KeepAlive(value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference RaiseWithAWindow(INotifyPropertyChanged value, Action raise)
    {
        Window window = new();
        value.PropertyChanged += window.OnChanged;
        raise();
        value.PropertyChanged -= window.OnChanged;

        return new WeakReference(window);
    }

    private sealed class Window
    {
        internal int Changes { get; private set; }

        internal void OnChanged(object? sender, PropertyChangedEventArgs e) => this.Changes++;
    }

    /// <summary>A queue. A dialog runs the items that wait. With copies, each item and each dialog gets a copy.</summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class ReviewContext(in bool copies, in ReviewContext? root = null) : SynchronizationContext
    {
        private readonly bool copies = copies;
        private readonly ReviewContext? root = root;
        private readonly Queue<(SendOrPostCallback Callback, object? State)> jobs = new();

        public override void Post(SendOrPostCallback d, object? state) => (this.root ?? this).jobs.Enqueue((d, state));

        internal void RunAll()
        {
            while (this.jobs.Count > 0)
            {
                (SendOrPostCallback callback, object? state) = this.jobs.Dequeue();
                this.Within(() => callback(state));
            }
        }

        internal void ShowDialog() => this.Within(this.RunAll);

        private void Within(Action action)
        {
            SynchronizationContext? before = Current;
            SetSynchronizationContext(this.copies ? new ReviewContext(copies: true, root: this) : this);

            try
            {
                action();
            }
            finally
            {
                SetSynchronizationContext(before);
            }
        }
    }
}
