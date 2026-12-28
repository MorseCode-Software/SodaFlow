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
///     Tests a handler of PropertyChanged that opens a modal dialog. The dialog
///     runs a message loop inside the handler. The jobs that wait run there, and
///     the user writes values there.
/// </summary>
public sealed class ModalDialogTests
{
    // B192: a handler of ListenOn gets its values in the sequence of the transactions, also where a
    // dialog opens before the first one.
    [Test]
    public async Task AHandlerBehindADialogRunsBeforeTheJobOfALaterTransaction()
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<bool> openCellSink = Cell.CreateSink(false);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<int> handled = [];

        using IOneWayBindableValue<bool> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);
        using IListener handlerListener = valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: handled.Add);

        openValue.PropertyChanged += (_, _) => context.ShowDialog(
            () => valueCellSink.Send(2),
            static () => { });

        Transaction.RunVoid(() =>
        {
            openCellSink.Send(true);
            valueCellSink.Send(1);
        });

        context.RunAll();

        await Assert.That(handled).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }

    // The rest of a job keeps its rule in the dialog: a read-only value shows its update before a
    // writable one. Each action runs one time.
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    public async Task TheRestOfAJobRunsOneTimeInItsSequenceInADialog(int opensAt)
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> order = [];

        using ITwoWayBindableValue<int> writableValue = valueCellSink.ToTwoWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<int> readOnlyValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using IDisposable writableListener = writableValue.ListenForValueChanges(v => Add($"writable {v}"));
        using IDisposable readOnlyListener = readOnlyValue.ListenForValueChanges(v => Add($"read-only {v}"));

        using IListener handlerListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => Add($"handler {v}"));

        valueCellSink.Send(1);
        context.RunAll();

        await Assert.That(order)
            .IsEquivalentTo(
                expected: ["read-only 1", "writable 1", "handler 1", "posted"],
                ordering: CollectionOrdering.Matching);

        return;

        void Add(string text)
        {
            order.Add(text);

            if (order.Count == opensAt)
            {
                context.ShowDialog(
                    () => scheduler.Post(() => order.Add("posted")),
                    static () => { });
            }
        }
    }

    // A handler of ListenOn that runs in the dialog is not a refresh. Its write is not the answer of a
    // control, although a refresh is on the stack.
    [Test]
    public async Task AWriteOfAHandlerOfListenOnInADialogReachesTheGraph()
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<bool> openCellSink = Cell.CreateSink(false);
        CellSink<string> textCellSink = Cell.CreateSink("old");
        StreamSink<string> commandStreamSink = Stream.CreateSink<string>();

        using IOneWayBindableValue<bool> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string> textValue = textCellSink.ToTwoWayImpl(scheduler: scheduler);

        // ReSharper disable once AccessToDisposedClosure - The context runs the handler before the disposal.
        using IListener commandListener =
            commandStreamSink.ListenOn(post: scheduler.Post, handler: v => textValue.Value = v);

        openValue.PropertyChanged += (_, _) => context.ShowDialog(
            () =>
            {
                commandStreamSink.Send("command");
                textCellSink.Send("new");
            },
            static () => { });

        openCellSink.Send(true);
        context.RunAll();

        await Assert.That(textCellSink.Sample()).IsEqualTo("command");
        await Assert.That(textValue.Value).IsEqualTo("command");
    }

    // B177: one transaction opens an editor. It sets the flag that opens the dialog, and the text. The
    // update of the text is behind the handler in the same job. The input also closes the dialog, thus
    // no job runs in the dialog after it.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ATextTypedInADialogReachesTheGraphWhenItsUpdateIsInTheSameJob(bool opensFromAWritableValue)
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<bool> openCellSink = Cell.CreateSink(false);
        CellSink<string> textCellSink = Cell.CreateSink("old");
        List<string> graph = [];
        string? shownBeforeTheInput = null;

        using IListener graphListener = textCellSink.Updates().Listen(graph.Add);

        using IReadableBindableValue<bool> openValue = opensFromAWritableValue
            ? openCellSink.ToTwoWayImpl(scheduler: scheduler)
            : openCellSink.ToOneWayImpl(scheduler: scheduler);

        using ITwoWayBindableValue<string> textValue = textCellSink.ToTwoWayImpl(scheduler: scheduler);

        openValue.PropertyChanged += (_, _) => context.ShowDialog(() =>
        {
            // ReSharper disable AccessToDisposedClosure - The context runs this before the disposal.
            shownBeforeTheInput = textValue.Value;
            textValue.Value = "t";
            textValue.Value = "typed";
            // ReSharper restore AccessToDisposedClosure
        });

        Transaction.RunVoid(() =>
        {
            openCellSink.Send(true);
            textCellSink.Send("new");
        });

        context.RunAll();

        await Assert.That(shownBeforeTheInput).IsEqualTo("new");
        await Assert.That(graph).IsEquivalentTo(expected: ["new", "t", "typed"], ordering: CollectionOrdering.Matching);
        await Assert.That(textValue.Value).IsEqualTo("typed");
    }

    // The update comes while the dialog is open, in a job of its own, and the user writes before that
    // job runs. The dialog opens in the handler of the same value, or of a different one.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task EachTextTypedInADialogReachesTheGraphWhenItsUpdateIsInAJobOfItsOwn(bool opensFromTheSameValue)
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<string> otherCellSink = Cell.CreateSink("closed");
        CellSink<string> textCellSink = Cell.CreateSink("old");
        List<string> graph = [];
        List<string> announced = [];
        bool opened = false;

        using ITwoWayBindableValue<string> textValue = textCellSink.ToTwoWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<string> otherValue = otherCellSink.ToOneWayImpl(scheduler: scheduler);

        IReadableBindableValue<string> openValue = opensFromTheSameValue ? textValue : otherValue;

        openValue.PropertyChanged += (_, _) =>
        {
            if (opened)
            {
                return;
            }

            opened = true;

            context.ShowDialog(
                () =>
                {
                    textCellSink.Send("new");

                    // ReSharper disable AccessToDisposedClosure - The context runs this before the disposal.
                    textValue.Value = "t";
                    textValue.Value = "ty";
                    // ReSharper restore AccessToDisposedClosure
                },
                static () => { });
        };

        (opensFromTheSameValue ? textCellSink : otherCellSink).Send("open");
        using IListener graphListener = textCellSink.Updates().Listen(graph.Add);
        using IDisposable textListener = textValue.ListenForValueChanges(announced.Add);
        context.RunAll();

        // The text of the user is newer than the update, thus the field never shows that update.
        await Assert.That(announced).DoesNotContain("new");
        await Assert.That(graph).IsEquivalentTo(expected: ["new", "t", "ty"], ordering: CollectionOrdering.Matching);
        await Assert.That(textValue.Value).IsEqualTo("ty");
    }

    // A job ran in the dialog, thus the scheduler knows of the dialog. The input then also closes it.
    // The job is a post, or the question that an older job with two actions posted.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ATextTypedAfterAJobRanInTheDialogGoesToTheGraphAtOnce(bool isAnOlderQuestion)
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<bool> openCellSink = Cell.CreateSink(false);
        CellSink<string> textCellSink = Cell.CreateSink("old");
        CellSink<string> otherCellSink = Cell.CreateSink("old");

        using IOneWayBindableValue<bool> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string> textValue = textCellSink.ToTwoWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<string> firstValue = otherCellSink.ToOneWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<string> secondValue = otherCellSink.ToOneWayImpl(scheduler: scheduler);

        openValue.PropertyChanged += (_, _) => context.ShowDialog(
            () =>
            {
                if (!isAnOlderQuestion)
                {
                    scheduler.Post(static () => { });
                }
            },
            () =>
            {
                textCellSink.Send("new");

                // ReSharper disable once AccessToDisposedClosure - The context runs this before the disposal.
                textValue.Value = "typed";
            });

        if (isAnOlderQuestion)
        {
            otherCellSink.Send("new");
        }

        openCellSink.Send(true);
        context.RunAll();

        await Assert.That(textCellSink.Sample()).IsEqualTo("typed");
        await Assert.That(textValue.Value).IsEqualTo("typed");
    }

    // A dialog opens a second dialog. The user writes there the text that waits behind each of the two.
    [Test]
    public async Task ATextTypedInADialogOfADialogReachesTheGraph()
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> openCellSink = Cell.CreateSink(0);
        CellSink<string> outerCellSink = Cell.CreateSink("old");
        CellSink<string> innerCellSink = Cell.CreateSink("old");
        List<string> graph = [];

        using IListener outerListener = outerCellSink.Updates().Listen(v => graph.Add($"outer {v}"));
        using IListener innerListener = innerCellSink.Updates().Listen(v => graph.Add($"inner {v}"));
        using IOneWayBindableValue<int> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string> outerValue = outerCellSink.ToTwoWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string> innerValue = innerCellSink.ToTwoWayImpl(scheduler: scheduler);

        openValue.PropertyChanged += (_, _) =>
        {
            // ReSharper disable AccessToDisposedClosure - The context runs the handler before the disposal.
            if (openValue.Value == 1)
            {
                context.ShowDialog(
                    () => Transaction.RunVoid(() =>
                    {
                        openCellSink.Send(2);
                        innerCellSink.Send("new");
                    }),
                    static () => { });
            }
            else
            {
                context.ShowDialog(() =>
                {
                    innerValue.Value = "typed";
                    outerValue.Value = "typed";
                });
            }
            // ReSharper restore AccessToDisposedClosure
        };

        Transaction.RunVoid(() =>
        {
            openCellSink.Send(1);
            outerCellSink.Send("new");
        });

        context.RunAll();

        await Assert.That(graph)
            .IsEquivalentTo(
                expected: ["outer new", "inner new", "inner typed", "outer typed"],
                ordering: CollectionOrdering.Matching);

        await Assert.That(innerValue.Value).IsEqualTo("typed");
        await Assert.That(outerValue.Value).IsEqualTo("typed");
    }

    // A control writes null while it applies its list. A dialog then opens in a second handler of the
    // same notification. The null came before the dialog, thus it is not a write of the user.
    [Test]
    public async Task AnAnswerOfAControlBeforeADialogOpensStaysOut()
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> listCellSink = Cell.CreateSink(0);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("old");
        string? shownInTheDialog = null;

        using IOneWayBindableValue<int> listValue = listCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        // ReSharper disable AccessToDisposedClosure - The context runs the handlers before the disposal.
        listValue.PropertyChanged += (_, _) => selectedValue.Value = null;
        listValue.PropertyChanged += (_, _) => context.ShowDialog(() => shownInTheDialog = selectedValue.Value);
        // ReSharper restore AccessToDisposedClosure

        Transaction.RunVoid(() =>
        {
            listCellSink.Send(1);
            selectedCellSink.Send("new");
        });

        context.RunAll();

        await Assert.That(selectedCellSink.Sample()).IsEqualTo("new");
        await Assert.That(shownInTheDialog).IsEqualTo("new");
        await Assert.That(selectedValue.Value).IsEqualTo("new");
    }

    // The new selection comes in a transaction after the refresh of the list. That refresh ends with no
    // dialog, and its end drops the null. The job between the two opens a dialog, or a dialog has the
    // two jobs. A write that the graph ignores posts a refresh with no transaction.
    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    public async Task AnAnswerOfAControlStaysOutWhenTheUpdateIsInALaterJob(
        bool postsWithNoTransaction,
        bool isInADialog)
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<bool> openCellSink = Cell.CreateSink(false);
        CellSink<int> listCellSink = Cell.CreateSink(0);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("old");
        List<string> graph = [];

        using IListener graphListener = selectedCellSink.Updates().Listen(v => graph.Add(v ?? "null"));

        using ITwoWayBindableValue<int> listValue =
            listCellSink.ToTwoWayImpl(editsStreamSink: Stream.CreateSink<int>(), scheduler: scheduler);

        using IOneWayBindableValue<bool> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        // ReSharper disable once AccessToDisposedClosure - The context runs the handler before the disposal.
        listValue.PropertyChanged += (_, _) => selectedValue.Value = null;

        openValue.PropertyChanged += (_, _) => context.ShowDialog(
            isInADialog ? Send : static () => { },
            static () => { });

        if (isInADialog)
        {
            openCellSink.Send(true);
        }
        else
        {
            Send();
        }

        context.RunAll();

        await Assert.That(graph).IsEquivalentTo(expected: ["new"], ordering: CollectionOrdering.Matching);
        await Assert.That(selectedValue.Value).IsEqualTo("new");

        return;

        void Send()
        {
            if (postsWithNoTransaction)
            {
                // ReSharper disable once AccessToDisposedClosure - This runs before the disposal.
                listValue.Value = 1;
            }
            else
            {
                listCellSink.Send(1);
            }

            if (!isInADialog)
            {
                openCellSink.Send(true);
            }

            selectedCellSink.Send("new");
        }
    }

    // The second write goes to the graph at once, because the control has the value of the graph then.
    // The first write must not come after it.
    [Test]
    public async Task AHeldWriteDoesNotReplaceANewerWriteOfTheSameValue()
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<bool> openCellSink = Cell.CreateSink(false);
        CellSink<string> textCellSink = Cell.CreateSink("old");

        using IOneWayBindableValue<bool> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string> textValue = textCellSink.ToTwoWayImpl(scheduler: scheduler);

        openValue.PropertyChanged += (_, _) => context.ShowDialog(
            () =>
            {
                textCellSink.Send("new");

                // ReSharper disable AccessToDisposedClosure - The context runs this before the disposal.
                textValue.Value = "new";
                textValue.Value = "newer";
                // ReSharper restore AccessToDisposedClosure
            },
            static () => { });

        openCellSink.Send(true);
        context.RunAll();

        await Assert.That(textCellSink.Sample()).IsEqualTo("newer");
        await Assert.That(textValue.Value).IsEqualTo("newer");
    }

    // A write that the graph ignores posts a refresh with no transaction, and its handler opens the
    // dialog. The user writes there, or a posted action does.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AWriteInADialogThatAnIgnoredWriteOpenedReachesTheGraph(bool isAPostedAction)
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        Cell<int> openCell = Cell.Constant(0);
        CellSink<string> textCellSink = Cell.CreateSink("old");

        using ITwoWayBindableValue<int> openValue =
            openCell.ToTwoWayImpl(editsStreamSink: Stream.CreateSink<int>(), scheduler: scheduler);

        using ITwoWayBindableValue<string> textValue = textCellSink.ToTwoWayImpl(scheduler: scheduler);

        openValue.PropertyChanged += (_, _) => context.ShowDialog(
            () =>
            {
                if (isAPostedAction)
                {
                    scheduler.Post(Write);
                    textCellSink.Send("new");
                }
                else
                {
                    textCellSink.Send("new");
                    Write();
                }
            },
            static () => { });

        openValue.Value = 1;
        context.RunAll();

        await Assert.That(textCellSink.Sample()).IsEqualTo("typed");
        await Assert.That(textValue.Value).IsEqualTo("typed");

        return;

        // ReSharper disable once AccessToDisposedClosure - The context runs this before the disposal.
        void Write() => textValue.Value = "typed";
    }

    // The value is gone when the scheduler sends its held write.
    [Test]
    public async Task AHeldWriteOfADisposedValueStaysOut()
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<bool> openCellSink = Cell.CreateSink(false);
        CellSink<string> textCellSink = Cell.CreateSink("old");

        using IOneWayBindableValue<bool> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);
        ITwoWayBindableValue<string> textValue = textCellSink.ToTwoWayImpl(scheduler: scheduler);

        openValue.PropertyChanged += (_, _) => context.ShowDialog(
            () =>
            {
                textCellSink.Send("new");
                textValue.Value = "typed";
                textValue.Dispose();
            },
            static () => { });

        openCellSink.Send(true);
        context.RunAll();

        await Assert.That(textCellSink.Sample()).IsEqualTo("new");
    }

    // The context can refuse the item that asks for a message loop. The batch then still runs.
    [Test]
    public async Task EachActionRunsWhenTheContextRefusesTheQuestion()
    {
        DialogContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> order = [];

        using IOneWayBindableValue<int> firstValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<int> secondValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using IDisposable firstListener = firstValue.ListenForValueChanges(v => order.Add($"first {v}"));
        using IDisposable secondListener = secondValue.ListenForValueChanges(v => order.Add($"second {v}"));

        valueCellSink.Send(1);
        context.Refuses = true;
        context.RunAll();
        context.Refuses = false;

        await Assert.That(order).IsEquivalentTo(["first 1", "second 1"]);
    }

    /// <summary>
    ///     A dispatcher made by hand. It runs the posted jobs one at a time, and a
    ///     dialog runs a message loop inside the job that opens it.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class DialogContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> jobs = new();

        /// <summary>While this is true, each post throws.</summary>
        internal bool Refuses { get; set; }

        public override void Post(SendOrPostCallback d, object? state)
        {
            if (this.Refuses)
            {
                throw new InvalidOperationException("post");
            }

            this.jobs.Enqueue((d, state));
        }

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

        /// <summary>
        ///     Gives each input when no job waits, as a dispatcher does. The last
        ///     input closes the dialog.
        /// </summary>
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
