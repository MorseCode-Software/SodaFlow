using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Review tests for a handler of PropertyChanged that opens a modal dialog.
/// </summary>
public sealed class ModalDialogReviewTests
{
    // R1: a control answers a new list with null in a job with one action. The selection of the graph
    // comes in a later job. A second handler of the same notification then opens a dialog. The null
    // came before the dialog, thus it is the answer of a control and must stay out.
    [Test]
    public async Task AnAnswerOfAControlInAJobWithOneActionStaysOutWhenALaterHandlerOpensADialog()
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> listCellSink = Cell.CreateSink(0);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("old");
        List<string> graph = [];

        using IListener graphListener = selectedCellSink.Updates().Listen(v => graph.Add(v ?? "null"));
        using IOneWayBindableValue<int> listValue = listCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        // ReSharper disable AccessToDisposedClosure - The context runs the handlers before the disposal.
        listValue.PropertyChanged += (_, _) => selectedValue.Value = null;
        listValue.PropertyChanged += (_, _) => context.ShowDialog(static () => { });
        // ReSharper restore AccessToDisposedClosure

        listCellSink.Send(1);
        selectedCellSink.Send("new");
        context.RunAll();

        await Assert.That(graph).IsEquivalentTo(expected: ["new"], ordering: CollectionOrdering.Matching);
        await Assert.That(selectedValue.Value).IsEqualTo("new");
    }

    // R2: a handler of the list opens a dialog, and it comes before the binding of the selector. The
    // rest of the job then gives the selector the new selection before its new list. A selector of
    // Avalonia refuses an item that its list does not hold, and writes null.
    [Test]
    public async Task ASelectorAfterAHandlerThatOpensADialogKeepsTheSelectionOfTheTransaction()
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");
        List<string> graph = [];

        using IListener graphListener = selectedCellSink.Updates().Listen(v => graph.Add(v ?? "null"));
        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        itemsValue.PropertyChanged += (_, _) => context.ShowDialog(static () => { });

        OwnListSelector selector = new(itemsValue: itemsValue, selectedValue: selectedValue);

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(["d", "a"]);
            selectedCellSink.Send("d");
        });

        context.RunAll();

        await Assert.That(selector.Selected).IsEqualTo("d");
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("d");
        await Assert.That(graph).IsEquivalentTo(expected: ["d"], ordering: CollectionOrdering.Matching);
    }

    // R3: a context whose Post runs the item at once. The constructor says that such a context makes
    // the scheduler re-entrant. Each action must still run one time.
    [Test]
    public async Task EachActionRunsOneTimeWithAContextThatRunsAPostAtOnce()
    {
        InlineContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> handled = [];

        using IListener firstListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => handled.Add($"first {v}"));

        using IListener secondListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => handled.Add($"second {v}"));

        valueCellSink.Send(1);

        await Assert.That(handled)
            .IsEquivalentTo(expected: ["first 1", "second 1"], ordering: CollectionOrdering.Matching);

        await Assert.That(context.DeepestNesting).IsLessThan(InlineContext.Limit);
    }

    // R3, after a job with one action: the question then finds an index of the job before, and the
    // actions run two and three times, with no deep nesting.
    [Test]
    public async Task EachActionRunsOneTimeWithAContextThatRunsAPostAtOnceAfterAJobWithOneAction()
    {
        InlineContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> firstCellSink = Cell.CreateSink(0);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> handled = [];

        // A batch with one refresh. Its loop leaves the index at one.
        using IOneWayBindableValue<int> firstValue = firstCellSink.ToOneWayImpl(scheduler: scheduler);

        using IListener aListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => handled.Add($"a {v}"));

        using IListener bListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => handled.Add($"b {v}"));

        using IListener cListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => handled.Add($"c {v}"));

        firstCellSink.Send(1);
        valueCellSink.Send(1);

        await Assert.That(handled)
            .IsEquivalentTo(expected: ["a 1", "b 1", "c 1"], ordering: CollectionOrdering.Matching);

        await Assert.That(context.DeepestNesting).IsLessThan(InlineContext.Limit);
    }

    // Item 9: two dialogs. The job of a later transaction runs in the first dialog, and an action of it
    // opens the second dialog while the two jobs have a rest. Each action runs one time, and the
    // handlers get their values in the sequence of the transactions.
    [Test]
    public async Task TwoNestedDialogsRunEachActionOneTimeInTheSequenceOfTheTransactions()
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<bool> firstOpenCellSink = Cell.CreateSink(false);
        CellSink<bool> secondOpenCellSink = Cell.CreateSink(false);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> handled = [];

        using IOneWayBindableValue<bool> firstOpenValue = firstOpenCellSink.ToOneWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<bool> secondOpenValue = secondOpenCellSink.ToOneWayImpl(scheduler: scheduler);

        using IListener firstListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => handled.Add($"a {v}"));

        using IListener secondListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => handled.Add($"b {v}"));

        firstOpenValue.PropertyChanged += (_, _) =>
        {
            handled.Add("dialog 1");
            context.ShowDialog(static () => { });
        };

        secondOpenValue.PropertyChanged += (_, _) =>
        {
            handled.Add("dialog 2");
            context.ShowDialog(() => valueCellSink.Send(3), static () => { });
        };

        Transaction.RunVoid(() =>
        {
            firstOpenCellSink.Send(true);
            valueCellSink.Send(1);
        });

        Transaction.RunVoid(() =>
        {
            secondOpenCellSink.Send(true);
            valueCellSink.Send(2);
        });

        context.RunAll();

        await Assert.That(handled)
            .IsEquivalentTo(
                expected: ["dialog 1", "a 1", "b 1", "dialog 2", "a 2", "b 2", "a 3", "b 3"],
                ordering: CollectionOrdering.Matching);
    }

    // Item 5: an action of the rest throws while the rest runs in the dialog. The others run one time,
    // the exception comes out one time, and the scheduler works after it.
    [Test]
    public async Task AThrowInTheRestOfAJobInADialogComesOutOneTimeAndLeavesTheSchedulerWorking()
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<bool> openCellSink = Cell.CreateSink(false);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> handled = [];
        int opened = 0;

        using IOneWayBindableValue<bool> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);

        using IListener throwingListener = valueCellSink.Updates()
            .ListenOn(
                post: scheduler.Post,
                handler: v =>
                {
                    handled.Add($"throws {v}");

                    if (v == 1)
                    {
                        throw new InvalidOperationException("handler");
                    }
                });

        using IListener afterListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => handled.Add($"after {v}"));

        openValue.PropertyChanged += (_, _) =>
        {
            opened++;
            handled.Add("dialog");
            context.ShowDialog(static () => { });
            handled.Add("closed");
        };

        Transaction.RunVoid(() =>
        {
            openCellSink.Send(true);
            valueCellSink.Send(1);
        });

        Exception? thrown = null;

        try
        {
            context.RunAll();
        }
        catch (Exception e)
        {
            thrown = e;
        }

        await Assert.That(thrown).IsTypeOf<InvalidOperationException>();
        await Assert.That(opened).IsEqualTo(1);

        valueCellSink.Send(2);
        context.RunAll();

        // The dialog closes with the throw, as a dispatcher with no handler of the exception does.
        await Assert.That(handled)
            .IsEquivalentTo(
                expected: ["dialog", "throws 1", "after 1", "throws 2", "after 2"],
                ordering: CollectionOrdering.Matching);
    }

    // Item 6: a value is gone before its refresh in the rest of the job runs in the dialog.
    [Test]
    public async Task AValueDisposedInADialogBeforeItsRefreshInTheRestDoesNotNotify()
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<bool> openCellSink = Cell.CreateSink(false);
        CellSink<string> textCellSink = Cell.CreateSink("old");
        List<string> announced = [];

        using IOneWayBindableValue<bool> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);
        ITwoWayBindableValue<string> textValue = textCellSink.ToTwoWayImpl(scheduler: scheduler);
        using IDisposable textListener = textValue.ListenForValueChanges(announced.Add);

        openValue.PropertyChanged += (_, _) =>
        {
            textValue.Dispose();
            context.ShowDialog(static () => { });
        };

        Transaction.RunVoid(() =>
        {
            openCellSink.Send(true);
            textCellSink.Send("new");
        });

        context.RunAll();

        await Assert.That(announced).IsEmpty();
    }

    // Item 8: two schedulers on one context. The handler of the second gets its values in the
    // sequence of the transactions.
    [Test]
    public async Task AHandlerOfASecondSchedulerGetsItsValuesInSequenceInADialog()
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler firstScheduler = new(context);
        SynchronizationContextBindingScheduler secondScheduler = new(context);
        CellSink<bool> openCellSink = Cell.CreateSink(false);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> handled = [];

        using IOneWayBindableValue<bool> openValue = openCellSink.ToOneWayImpl(scheduler: firstScheduler);

        using IListener firstListener =
            valueCellSink.Updates().ListenOn(post: firstScheduler.Post, handler: v => handled.Add($"first {v}"));

        using IListener secondListener =
            valueCellSink.Updates().ListenOn(post: secondScheduler.Post, handler: v => handled.Add($"second {v}"));

        openValue.PropertyChanged += (_, _) => context.ShowDialog(() => valueCellSink.Send(2), static () => { });

        Transaction.RunVoid(() =>
        {
            openCellSink.Send(true);
            valueCellSink.Send(1);
        });

        context.RunAll();

        await Assert.That(handled)
            .IsEquivalentTo(
                expected: ["first 1", "second 1", "first 2", "second 2"],
                ordering: CollectionOrdering.Any);

        await Assert.That(handled.IndexOf("first 1")).IsLessThan(handled.IndexOf("first 2"));
        await Assert.That(handled.IndexOf("second 1")).IsLessThan(handled.IndexOf("second 2"));
    }

    /// <summary>
    ///     A list control that keeps its own list, as a control does: it gets a
    ///     new list only from the notification of the list. It refuses a selected
    ///     item that its list does not hold, and writes null, as a selector of
    ///     Avalonia does.
    /// </summary>
    private sealed class OwnListSelector
    {
        private readonly ITwoWayBindableValue<string?> selectedValue;
        private IReadOnlyList<string> items;

        internal OwnListSelector(
            IOneWayBindableValue<IReadOnlyList<string>> itemsValue,
            ITwoWayBindableValue<string?> selectedValue)
        {
            this.selectedValue = selectedValue;
            this.items = itemsValue.Value;
            this.Selected = selectedValue.Value;

            itemsValue.PropertyChanged += (_, _) =>
            {
                this.items = itemsValue.Value;

                if (!this.Holds(this.Selected))
                {
                    this.Pick(null);
                }
            };

            selectedValue.PropertyChanged += (_, _) =>
            {
                string? selected = this.selectedValue.Value;

                if (this.Holds(selected))
                {
                    this.Selected = selected;
                }
                else
                {
                    this.Pick(null);
                }
            };
        }

        internal string? Selected { get; private set; }

        private void Pick(string? item)
        {
            this.Selected = item;
            this.selectedValue.Value = item;
        }

        private bool Holds(string? item)
        {
            if (item == null)
            {
                return true;
            }

            foreach (string held in this.items)
            {
                if (held == item)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    ///     A context whose Post runs the item at once. It stops at a depth, thus a
    ///     post that nests without end throws and does not end the process.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class InlineContext : SynchronizationContext
    {
        internal const int Limit = 8;

        private int depth;

        internal int DeepestNesting { get; private set; }

        public override void Post(SendOrPostCallback d, object? state)
        {
            if (this.depth >= Limit)
            {
                this.DeepestNesting = Limit;

                throw new InvalidOperationException("The posts nest without end.");
            }

            this.depth++;
            this.DeepestNesting = Math.Max(val1: this.DeepestNesting, val2: this.depth);

            try
            {
                d(state);
            }
            finally
            {
                this.depth--;
            }
        }

        public override void Send(SendOrPostCallback d, object? state) =>
            throw new NotSupportedException("The scheduler must post and never send.");
    }

    /// <summary>The dispatcher of <see cref="ModalDialogTests" />.</summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class DialogContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> jobs = new();

        public override void Post(SendOrPostCallback d, object? state) => this.jobs.Enqueue((d, state));

        public override void Send(SendOrPostCallback d, object? state) =>
            throw new NotSupportedException("The scheduler must post and never send.");

        internal void RunAll()
        {
            while (this.jobs.Count > 0)
            {
                (SendOrPostCallback callback, object? state) = this.jobs.Dequeue();
                callback(state);
            }
        }

        internal void ShowDialog(params Action[] inputs)
        {
            foreach (Action input in inputs)
            {
                this.RunAll();
                input();
            }
        }
    }
}
