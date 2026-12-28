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

    /// <summary>
    ///     A dispatcher made by hand. It runs the posted jobs one at a time, and a
    ///     dialog runs a message loop inside the job that opens it.
    /// </summary>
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
