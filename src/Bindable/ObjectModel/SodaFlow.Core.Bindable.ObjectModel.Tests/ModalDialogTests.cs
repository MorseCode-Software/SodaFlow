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
///     runs a message loop inside the handler. Jobs run there, and the user writes
///     values there. The argument tells which current context a job and a dialog
///     have.
/// </summary>
public sealed class ModalDialogTests
{
    /// <summary>The copies that a context makes of itself.</summary>
    public enum ContextCopies
    {
        /// <summary>Each job and each dialog has the captured context, as with WinForms.</summary>
        None,

        /// <summary>All have one copy, as with WPF where an application asks for that.</summary>
        OneForAll,

        /// <summary>Each one has a copy of its own, as with WPF.</summary>
        OneForEach
    }

    // B192: a handler of ListenOn gets its values in the sequence of the transactions, also where a
    // dialog opens before the first one.
    [Test]
    [Arguments(ContextCopies.None)]
    [Arguments(ContextCopies.OneForAll)]
    [Arguments(ContextCopies.OneForEach)]
    public async Task AHandlerBehindADialogRunsBeforeTheJobOfALaterTransaction(ContextCopies copies)
    {
        DialogContext context = new(copies);
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<bool> openCellSink = Cell.CreateSink(false);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> order = [];

        using IOneWayBindableValue<bool> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);

        using IListener handlerListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"handler {v}"));

        openValue.PropertyChanged += (_, _) =>
        {
            context.ShowDialog(() => order.Add("input"), () => valueCellSink.Send(2), static () => { });
            order.Add("closed");
        };

        Transaction.RunVoid(() =>
        {
            openCellSink.Send(true);
            valueCellSink.Send(1);
        });

        context.RunAll();

        // The first value comes with no other job in the dialog.
        await Assert.That(order)
            .IsEquivalentTo(
                expected: ["handler 1", "input", "handler 2", "closed"],
                ordering: CollectionOrdering.Matching);
    }

    // The posted actions of a job run in the dialog, and its refreshes run after it. Each one runs one
    // time.
    [Test]
    [Arguments(1, "read-only 1, handler 1, posted, writable 1")]
    [Arguments(2, "read-only 1, writable 1, handler 1, posted")]
    [Arguments(3, "read-only 1, writable 1, handler 1, posted")]
    public async Task EachActionOfAJobRunsOneTimeWhenADialogOpensInIt(int opensAt, string expected)
    {
        DialogContext context = new(ContextCopies.None);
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

        await Assert.That(string.Join(separator: ", ", values: order)).IsEqualTo(expected);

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

    // The job of a later transaction runs in the first dialog, and opens the second one while each of
    // the two jobs has an action that waits.
    [Test]
    public async Task HandlersGetTheirValuesInSequenceInADialogOfADialog()
    {
        DialogContext context = new(ContextCopies.None);
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> openCellSink = Cell.CreateSink(0);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> handled = [];

        using IOneWayBindableValue<int> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);

        // The first handler opens a dialog too, while an action of its own job waits behind it.
        using IListener firstListener = valueCellSink.Updates()
            .ListenOn(
                post: scheduler.Post,
                handler: v =>
                {
                    handled.Add($"a {v}");

                    if (v == 1)
                    {
                        context.ShowDialog(static () => { });
                    }
                });

        using IListener secondListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => handled.Add($"b {v}"));

        // ReSharper disable once AccessToDisposedClosure - The context runs the handler before the disposal.
        openValue.PropertyChanged += (_, _) => context.ShowDialog(
            openValue.Value == 1 ? static () => { } : () => valueCellSink.Send(3),
            static () => { });

        for (int i = 1; i <= 2; i++)
        {
            int value = i;

            Transaction.RunVoid(() =>
            {
                openCellSink.Send(value);
                valueCellSink.Send(value);
            });
        }

        context.RunAll();

        await Assert.That(handled)
            .IsEquivalentTo(
                expected: ["a 1", "b 1", "a 2", "b 2", "a 3", "b 3"],
                ordering: CollectionOrdering.Matching);
    }

    // The exception of an action that waited comes out of the job in the dialog. The others still run.
    [Test]
    public async Task AThrowOfAnActionThatWaitedComesOutOneTime()
    {
        DialogContext context = new(ContextCopies.None);
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<bool> openCellSink = Cell.CreateSink(false);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> handled = [];
        List<string> thrown = [];

        using IOneWayBindableValue<bool> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);

        using IListener throwingListener = valueCellSink.Updates()
            .ListenOn(post: scheduler.Post, handler: static _ => throw new InvalidOperationException("handler"));

        using IListener afterListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => handled.Add($"after {v}"));

        openValue.PropertyChanged += (_, _) =>
        {
            try
            {
                context.ShowDialog(static () => { });
            }
            catch (InvalidOperationException e)
            {
                thrown.Add(e.Message);
            }
        };

        Transaction.RunVoid(() =>
        {
            openCellSink.Send(true);
            valueCellSink.Send(1);
        });

        context.RunAll();

        await Assert.That(thrown).IsEquivalentTo(["handler"]);
        await Assert.That(handled).IsEquivalentTo(["after 1"]);
    }

    // B177: one transaction opens an editor. It sets the flag that opens the dialog, and the text. The
    // update of the text is behind the handler in the same job. The first input also closes the dialog.
    [Test]
    [Arguments(ContextCopies.None, true)]
    [Arguments(ContextCopies.None, false)]
    [Arguments(ContextCopies.OneForAll, false)]
    [Arguments(ContextCopies.OneForEach, true)]
    [Arguments(ContextCopies.OneForEach, false)]
    public async Task ATextTypedInADialogReachesTheGraphWhenItsUpdateIsInTheSameJob(
        ContextCopies copies,
        bool opensFromAWritableValue)
    {
        DialogContext context = new(copies);
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<bool> openCellSink = Cell.CreateSink(false);
        CellSink<string> textCellSink = Cell.CreateSink("old");
        List<string> graph = [];

        using IListener graphListener = textCellSink.Updates().Listen(graph.Add);

        using IReadableBindableValue<bool> openValue = opensFromAWritableValue
            ? openCellSink.ToTwoWayImpl(scheduler: scheduler)
            : openCellSink.ToOneWayImpl(scheduler: scheduler);

        using ITwoWayBindableValue<string> textValue = textCellSink.ToTwoWayImpl(scheduler: scheduler);

        RunOneJob(context: context, scheduler: scheduler);

        openValue.PropertyChanged += (_, _) => context.ShowDialog(() =>
        {
            // ReSharper disable AccessToDisposedClosure - The context runs this before the disposal.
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

        await Assert.That(graph).IsEquivalentTo(expected: ["new", "t", "typed"], ordering: CollectionOrdering.Matching);
        await Assert.That(textValue.Value).IsEqualTo("typed");
    }

    // The update comes in the first input, which also writes the text and closes the dialog. The job of
    // the handler has one action or two. A scheduler of the application posts each action alone.
    [Test]
    [Arguments(ContextCopies.None, false, false)]
    [Arguments(ContextCopies.None, true, false)]
    [Arguments(ContextCopies.OneForAll, false, false)]
    [Arguments(ContextCopies.OneForEach, false, false)]
    [Arguments(ContextCopies.OneForEach, true, false)]
    [Arguments(ContextCopies.None, false, true)]
    public async Task ATextTypedInADialogReachesTheGraphWhenItsUpdateIsInTheSameInput(
        ContextCopies copies,
        bool hasTwoActions,
        bool isAnOutsideScheduler)
    {
        DialogContext context = new(copies);

        IBindingScheduler scheduler =
            isAnOutsideScheduler ? new OutsideScheduler(context) : new SynchronizationContextBindingScheduler(context);

        CellSink<bool> openCellSink = Cell.CreateSink(false);
        CellSink<int> otherCellSink = Cell.CreateSink(0);
        CellSink<string> textCellSink = Cell.CreateSink("old");
        List<string> graph = [];

        using IListener graphListener = textCellSink.Updates().Listen(graph.Add);
        using IOneWayBindableValue<bool> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<int> otherValue = otherCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string> textValue = textCellSink.ToTwoWayImpl(scheduler: scheduler);

        RunOneJob(context: context, scheduler: scheduler);

        openValue.PropertyChanged += (_, _) => context.ShowDialog(() =>
        {
            textCellSink.Send("new");

            // ReSharper disable once AccessToDisposedClosure - The context runs this before the disposal.
            textValue.Value = "typed";
        });

        Transaction.RunVoid(() =>
        {
            openCellSink.Send(true);

            if (hasTwoActions)
            {
                otherCellSink.Send(1);
            }
        });

        context.RunAll();

        await Assert.That(graph).IsEquivalentTo(expected: ["new", "typed"], ordering: CollectionOrdering.Matching);
        await Assert.That(textValue.Value).IsEqualTo("typed");
    }

    // An application can capture a context whose priority is below that of the input. An input can then
    // come before the question of the job. The context of WPF still tells.
    [Test]
    public async Task ATextTypedBeforeTheQuestionRunsReachesTheGraphWhenTheContextMakesCopies()
    {
        DialogContext context = new(ContextCopies.OneForEach) { InputsComeFirst = true };
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<bool> openCellSink = Cell.CreateSink(false);
        CellSink<string> textCellSink = Cell.CreateSink("old");

        using IOneWayBindableValue<bool> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string> textValue = textCellSink.ToTwoWayImpl(scheduler: scheduler);

        // The job then asks a question, also with a context that makes copies.
        using IListener handlerListener =
            textCellSink.Updates().ListenOn(post: scheduler.Post, handler: static _ => { });

        // ReSharper disable once AccessToDisposedClosure - The context runs the handler before the disposal.
        openValue.PropertyChanged += (_, _) => context.ShowDialog(() => textValue.Value = "typed");

        Transaction.RunVoid(() =>
        {
            openCellSink.Send(true);
            textCellSink.Send("new");
        });

        context.RunAll();

        await Assert.That(textCellSink.Sample()).IsEqualTo("typed");
        await Assert.That(textValue.Value).IsEqualTo("typed");
    }

    // Two schedulers on one thread, each with its own context. The context of a job is then not that of
    // the job before it, but it is no copy that WPF made for the job.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ATextTypedInADialogReachesTheGraphWhenTheSchedulersOfAThreadHaveDifferentContexts(
        bool jobsHaveAForeignContext)
    {
        DialogContext context = new(ContextCopies.None)
        {
            ContextOfJobs = jobsHaveAForeignContext ? new SynchronizationContext() : null
        };

        SynchronizationContextBindingScheduler scheduler = new(context);
        DialogContext otherContext = new(ContextCopies.None);
        SynchronizationContextBindingScheduler otherScheduler = new(otherContext);

        await Assert.That(TypesInADialog(context: context, scheduler: scheduler, runBefore: RunAnOtherJob))
            .IsEqualTo("typed");

        return;

        void RunAnOtherJob() => RunOneJob(context: otherContext, scheduler: otherScheduler);
    }

    // An application can make WPF use one copy for all jobs. The first job of the thread cannot know that.
    [Test]
    public async Task ATextTypedInADialogOfTheFirstJobOfAThreadReachesTheGraph()
    {
        string? text = null;

        Thread thread = new(() =>
        {
            DialogContext context = new(ContextCopies.OneForAll);

            text = TypesInADialog(
                context: context,
                scheduler: new SynchronizationContextBindingScheduler(context),
                runBefore: static () => { });
        });

        thread.Start();
        thread.Join();

        await Assert.That(text).IsEqualTo("typed");
    }

    // The refresh before the posted action in the same job ended. The write of the action is not an answer
    // to it, although the update of the text is behind the action.
    [Test]
    public async Task AWriteOfAPostedActionBehindARefreshReachesTheGraph()
    {
        DialogContext context = new(ContextCopies.OneForEach);
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        StreamSink<string> editsStreamSink = Stream.CreateSink<string>();
        List<string> edits = [];

        using IListener editsListener = editsStreamSink.Listen(edits.Add);
        using IOneWayBindableValue<int> value = valueCellSink.ToOneWayImpl(scheduler: scheduler);

        // Each map ranks the update one step lower, thus the refresh of the text comes last in the job.
        using ITwoWayBindableValue<string> textValue = valueCellSink.Map(static v => v + 1)
            .Map(static v => $"text {v}")
            .ToTwoWayImpl(editsStreamSink: editsStreamSink, scheduler: scheduler);

        // ReSharper disable once AccessToDisposedClosure - The context runs the action before the disposal.
        using IListener postingListener =
            valueCellSink.Updates().Listen(_ => scheduler.Post(() => textValue.Value = "action"));

        RunOneJob(context: context, scheduler: scheduler);
        valueCellSink.Send(1);
        context.RunAll();

        await Assert.That(edits).IsEquivalentTo(["action"]);
    }

    // A handler of ListenOn that runs in the dialog is not a refresh, although one is on the stack.
    [Test]
    [Arguments(ContextCopies.None)]
    [Arguments(ContextCopies.OneForAll)]
    [Arguments(ContextCopies.OneForEach)]
    public async Task AWriteOfAHandlerOfListenOnInADialogReachesTheGraph(ContextCopies copies)
    {
        DialogContext context = new(copies);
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

    // A control writes null while it applies its list, and the new selection is on its way. The null
    // stays out, also where a handler of the same notification opens a dialog after it or before it.
    [Test]
    [Arguments(ContextCopies.None, false)]
    [Arguments(ContextCopies.OneForAll, false)]
    [Arguments(ContextCopies.OneForEach, false)]
    [Arguments(ContextCopies.None, true)]
    [Arguments(ContextCopies.OneForEach, true)]
    public async Task AnAnswerOfAControlStaysOutWhenADialogOpens(ContextCopies copies, bool opensBeforeTheControl)
    {
        DialogContext context = new(copies);
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<string> listCellSink = Cell.CreateSink("old");
        CellSink<int> otherCellSink = Cell.CreateSink(0);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("old");
        string list = "old";

        using IOneWayBindableValue<string> listValue = listCellSink.ToOneWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<int> otherValue = otherCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        // ReSharper disable AccessToDisposedClosure - The context runs the handlers before the disposal.
        if (opensBeforeTheControl)
        {
            listValue.PropertyChanged += (_, _) => ShowDialog();
        }

        listValue.PropertyChanged += (_, _) =>
        {
            list = listValue.Value;

            if (!opensBeforeTheControl)
            {
                selectedValue.Value = null;
                ShowDialog();
            }
        };

        // The control refuses a selection that its list does not hold.
        selectedValue.PropertyChanged += (_, _) =>
        {
            if (selectedValue.Value != list)
            {
                selectedValue.Value = null;
            }
        };
        // ReSharper restore AccessToDisposedClosure

        Transaction.RunVoid(() =>
        {
            listCellSink.Send("new");
            selectedCellSink.Send("new");
        });

        context.RunAll();

        await Assert.That(selectedCellSink.Sample()).IsEqualTo("new");
        await Assert.That(selectedValue.Value).IsEqualTo("new");

        return;

        void ShowDialog() => context.ShowDialog(() => otherCellSink.Send(1), static () => { });
    }

    // With a copy for each job, the context tells without a question: in a job with one action, before a
    // dialog, and after the dialog closed.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AnAnswerOfAControlStaysOutInAJobWithOneActionWhenTheContextMakesCopies(bool comesAfterTheDialog)
    {
        DialogContext context = new(ContextCopies.OneForEach);
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> listCellSink = Cell.CreateSink(0);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("old");

        using IOneWayBindableValue<int> listValue = listCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        RunOneJob(context: context, scheduler: scheduler);

        listValue.PropertyChanged += (_, _) =>
        {
            if (comesAfterTheDialog)
            {
                context.ShowDialog(() => scheduler.Post(static () => { }), () => selectedCellSink.Send("new"));
            }

            // ReSharper disable once AccessToDisposedClosure - The context runs the handler before the disposal.
            selectedValue.Value = null;

            if (!comesAfterTheDialog)
            {
                context.ShowDialog(static () => { });
            }
        };

        listCellSink.Send(1);

        if (!comesAfterTheDialog)
        {
            selectedCellSink.Send("new");
        }

        context.RunAll();

        await Assert.That(selectedCellSink.Sample()).IsEqualTo("new");
        await Assert.That(selectedValue.Value).IsEqualTo("new");
    }

    // A job of refreshes posts no question where the context makes copies.
    [Test]
    [Arguments(ContextCopies.None, false, 2)]
    [Arguments(ContextCopies.OneForEach, false, 1)]
    [Arguments(ContextCopies.OneForEach, true, 2)]
    public async Task AJobPostsAQuestionOnlyWhereItNeedsOne(ContextCopies copies, bool hasAHandler, int posts)
    {
        DialogContext context = new(copies);
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);

        using IOneWayBindableValue<int> firstValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<int> secondValue = valueCellSink.ToTwoWayImpl(scheduler: scheduler);

        using IListener? handlerListener = hasAHandler
            ? valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: static _ => { })
            : null;

        RunOneJob(context: context, scheduler: scheduler);
        int postsBefore = context.Posts;

        valueCellSink.Send(1);
        context.RunAll();

        await Assert.That(context.Posts - postsBefore).IsEqualTo(posts);
    }

    // A context can run each post at once. Its scheduler is then re-entrant, but each action runs one
    // time.
    [Test]
    public async Task EachActionRunsOneTimeWithAContextThatRunsAPostAtOnce()
    {
        InlineContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> firstCellSink = Cell.CreateSink(0);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> order = [];

        using IOneWayBindableValue<int> firstValue = firstCellSink.ToOneWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<int> secondValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using IDisposable secondListener = secondValue.ListenForValueChanges(v => order.Add($"value {v}"));

        using IListener aListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"a {v}"));

        using IListener bListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"b {v}"));

        firstCellSink.Send(1);
        valueCellSink.Send(1);
        valueCellSink.Send(2);

        await Assert.That(order)
            .IsEquivalentTo(
                expected: ["value 1", "a 1", "b 1", "value 2", "a 2", "b 2"],
                ordering: CollectionOrdering.Matching);
    }

    // The context can refuse the question. The job then still runs.
    [Test]
    public async Task EachActionRunsWhenTheContextRefusesTheQuestion()
    {
        DialogContext context = new(ContextCopies.None);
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

    // The update comes in the only input, which also writes the text and closes the dialog. Gives the text
    // of the graph.
    private static string TypesInADialog(DialogContext context, IBindingScheduler scheduler, Action runBefore)
    {
        CellSink<bool> openCellSink = Cell.CreateSink(false);
        CellSink<string> textCellSink = Cell.CreateSink("old");

        using IOneWayBindableValue<bool> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string> textValue = textCellSink.ToTwoWayImpl(scheduler: scheduler);

        openValue.PropertyChanged += (_, _) => context.ShowDialog(() =>
        {
            textCellSink.Send("new");

            // ReSharper disable once AccessToDisposedClosure - The context runs this before the disposal.
            textValue.Value = "typed";
        });

        runBefore();
        openCellSink.Send(true);
        context.RunAll();

        return textCellSink.Sample();
    }

    // The scheduler compares the context of a job with that of the job before it.
    private static void RunOneJob(DialogContext context, IBindingScheduler scheduler)
    {
        scheduler.Post(static () => { });
        context.RunAll();
    }

    /// <summary>A dispatcher made by hand. It runs the posted jobs one at a time.</summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class DialogContext : SynchronizationContext
    {
        private readonly ContextCopies copies;
        private readonly Queue<(SendOrPostCallback Callback, object? State)> jobs;
        private readonly DialogContext? oneCopy;

        internal DialogContext(ContextCopies copies)
        {
            this.copies = copies;
            this.jobs = new Queue<(SendOrPostCallback, object?)>();
            this.oneCopy = copies == ContextCopies.OneForAll ? new DialogContext(this) : null;
        }

        private DialogContext(DialogContext original)
        {
            this.copies = original.copies;
            this.jobs = original.jobs;
        }

        /// <summary>The number of posts.</summary>
        internal int Posts { get; private set; }

        /// <summary>While this is true, each post throws.</summary>
        internal bool Refuses { get; set; }

        /// <summary>The current context of each job and dialog, where it is not a copy.</summary>
        internal SynchronizationContext? ContextOfJobs { get; init; }

        /// <summary>The first input of a dialog comes before each job that waits.</summary>
        internal bool InputsComeFirst { get; init; }

        public override void Post(SendOrPostCallback d, object? state)
        {
            if (this.Refuses)
            {
                throw new InvalidOperationException("post");
            }

            this.Posts++;
            this.jobs.Enqueue((d, state));
        }

        public override void Send(SendOrPostCallback d, object? state) =>
            throw new NotSupportedException("The scheduler must post and never send.");

        internal void RunAll()
        {
            while (this.jobs.Count > 0)
            {
                (SendOrPostCallback callback, object? state) = this.jobs.Dequeue();
                this.RunWithItsContext(() => callback(state));
            }
        }

        /// <summary>
        ///     Runs a message loop that gives each input when no job waits. The last
        ///     input closes the dialog.
        /// </summary>
        internal void ShowDialog(params Action[] inputs)
        {
            foreach (Action input in inputs)
            {
                if (!this.InputsComeFirst)
                {
                    this.RunAll();
                }

                this.RunWithItsContext(input);
            }
        }

        private void RunWithItsContext(Action action)
        {
            SynchronizationContext? outer = Current;

            SetSynchronizationContext(
                this.copies == ContextCopies.OneForEach
                    ? new DialogContext(this)
                    : this.oneCopy ?? this.ContextOfJobs ?? this);

            try
            {
                action();
            }
            finally
            {
                SetSynchronizationContext(outer);
            }
        }
    }

    /// <summary>A context whose Post runs the item at once.</summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class InlineContext : SynchronizationContext
    {
        private int depth;

        public override void Post(SendOrPostCallback d, object? state)
        {
            if (this.depth > 20)
            {
                throw new InvalidOperationException("The posts nest without end.");
            }

            this.depth++;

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

    /// <summary>A scheduler that an application wrote. It posts each action alone.</summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class OutsideScheduler(in DialogContext context) : IBindingScheduler
    {
        private readonly DialogContext context = context;

        public bool CheckAccess() => true;

        public void Post(Action action) => this.context.Post(d: _ => action(), state: null);
    }
}
