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
///     Tests that one <see cref="SynchronizationContextBindingScheduler" /> runs
///     its bindables and its handlers of ListenOn in one job for each
///     transaction. Each handler gets its values in sequence, also while a
///     handler has a modal dialog open. The dialog runs a message loop in the
///     handler, and other jobs run in that loop.
/// </summary>
public sealed class TransactionJobTests
{
    // B141: a handler of ListenOn posts in an after-last action. The batch of the bindables was
    // complete before that, and the handler came in a second job.
    [Test]
    [Arguments(true, "bindable 1, a 1, b 1")]
    [Arguments(false, "bindable 1, b 1, a 1")]
    public async Task ABindableAndTheHandlersOfListenOnRunInOneJob(bool listensFirst, string expected)
    {
        LoopContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> order = [];
        IListener? firstListener = listensFirst ? Listen("a") : null;

        using IOneWayBindableValue<int> bindableValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using IDisposable bindableListener = bindableValue.ListenForValueChanges(v => order.Add($"bindable {v}"));
        using IListener secondListener = Listen("b");

        firstListener ??= Listen("a");

        valueCellSink.Send(1);
        context.RunNext();
        firstListener.Dispose();

        await Assert.That(string.Join(separator: ", ", values: order)).IsEqualTo(expected);

        return;

        IListener Listen(string name) =>
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"{name} {v}"));
    }

    // A post function that is not the scheduler posts between the bindable and the handler. Its work
    // stays behind the bindable, and it does not run between the two.
    [Test]
    public async Task WorkOfADifferentPostFunctionRunsAfterTheJob()
    {
        LoopContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> order = [];

        using IOneWayBindableValue<int> bindableValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using IDisposable bindableListener = bindableValue.ListenForValueChanges(v => order.Add($"bindable {v}"));

        using IListener otherListener = valueCellSink.Updates()
            .ListenOn(
                post: action => context.Post(d: _ => action(), state: null),
                handler: v => order.Add($"other {v}"));

        using IListener handlerListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"handler {v}"));

        valueCellSink.Send(1);
        context.RunAll();

        await Assert.That(order)
            .IsEquivalentTo(
                expected: ["bindable 1", "handler 1", "other 1"],
                ordering: CollectionOrdering.Matching);
    }

    // The queue of the after-last actions keeps its first 2,048 entries in an array. The handler is the
    // first entry after them, and the bindable is the last one in the array.
    [Test]
    public async Task ABindableAndAHandlerBehindManyListenersRunInOneJob()
    {
        const int otherListenerCount = 2047;

        LoopContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> order = [];
        List<IListener> otherListeners = [];

        for (int i = 0; i < otherListenerCount; i++)
        {
            otherListeners.Add(
                valueCellSink.Updates().ListenOn(post: static _ => { }, handler: static _ => { }));
        }

        using IOneWayBindableValue<int> bindableValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using IDisposable bindableListener = bindableValue.ListenForValueChanges(v => order.Add($"bindable {v}"));

        using IListener handlerListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"handler {v}"));

        valueCellSink.Send(1);
        context.RunNext();

        foreach (IListener otherListener in otherListeners)
        {
            otherListener.Dispose();
        }

        await Assert.That(order)
            .IsEquivalentTo(expected: ["bindable 1", "handler 1"], ordering: CollectionOrdering.Matching);
    }

    // The context can start the job before the transaction added each action. Here, an after-last
    // action of the transaction runs the queue.
    [Test]
    public async Task AJobThatStartsBeforeItIsCompleteRunsLaterAndOneTime()
    {
        LoopContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> order = [];

        using IOneWayBindableValue<int> bindableValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using IDisposable bindableListener = bindableValue.ListenForValueChanges(v => order.Add($"bindable {v}"));

        using IListener drainingListener = valueCellSink.Updates()
            .ListenOn(
                post: _ =>
                {
                    context.RunAll();
                    order.Add("drained");
                },
                handler: static _ => { });

        using IListener handlerListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"handler {v}"));

        for (int i = 1; i <= 2; i++)
        {
            valueCellSink.Send(i);
            context.RunNext();
        }

        int left = context.Count;

        await Assert.That(order)
            .IsEquivalentTo(
                expected: ["drained", "bindable 1", "handler 1", "drained", "bindable 2", "handler 2"],
                ordering: CollectionOrdering.Matching);

        await Assert.That(left).IsEqualTo(0);
    }

    // The same with a real second thread, which can start the job at each moment.
    [Test]
    public async Task EachTransactionOfADifferentThreadIsOneJob()
    {
        const int transactions = 5000;

        ThreadContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        int job = -1;
        List<int> handled = [];
        List<int> apart = [];

        using IOneWayBindableValue<int> bindableValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using IDisposable bindableListener = bindableValue.ListenForValueChanges(_ => job = context.Jobs);

        // It gives the other thread time to start the job before the last after-last action.
        using IListener slowListener = valueCellSink.Updates()
            .ListenOn(post: static _ => Thread.SpinWait(200), handler: static _ => { });

        using IListener handlerListener = valueCellSink.Updates()
            .ListenOn(
                post: scheduler.Post,
                handler: v =>
                {
                    handled.Add(v);

                    if (job != context.Jobs)
                    {
                        apart.Add(v);
                    }
                });

        for (int i = 1; i <= transactions; i++)
        {
            valueCellSink.Send(i);

            // Thus, the bindable announces each value, and the thread is ready for the next job.
            context.WaitUntilEmpty();
        }

        context.Stop();

        await Assert.That(handled.Count).IsEqualTo(transactions);
        await Assert.That(handled).IsInOrder();
        await Assert.That(apart).IsEmpty();
    }

    // B91: a value of a transaction that fails does not reach a handler of ListenOn. The bindable
    // still gets its refresh.
    [Test]
    public async Task ATransactionThatFailsGivesNoValueToAHandler()
    {
        LoopContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> order = [];

        using IOneWayBindableValue<int> bindableValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using IDisposable bindableListener = bindableValue.ListenForValueChanges(v => order.Add($"bindable {v}"));

        using IListener handlerListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"handler {v}"));

        using IListener failingListener = valueCellSink.Updates()
            .Filter(static v => v == 1)
            .Listen(static _ => throw new InvalidOperationException("listener"));

        await Assert.That(() => valueCellSink.Send(1))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("listener");

        int jobsOfTheFailure = context.Count;
        context.RunAll();
        List<string> afterTheFailure = [.. order];
        valueCellSink.Send(2);
        context.RunNext();

        await Assert.That(jobsOfTheFailure).IsEqualTo(1);
        await Assert.That(afterTheFailure).IsEmpty();

        await Assert.That(order)
            .IsEquivalentTo(expected: ["bindable 2", "handler 2"], ordering: CollectionOrdering.Matching);
    }

    // A post function that throws does not stop the actions behind it. They stay in the one job.
    [Test]
    public async Task APostFunctionThatThrowsDoesNotStopTheJob()
    {
        LoopContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> order = [];

        using IOneWayBindableValue<int> bindableValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using IDisposable bindableListener = bindableValue.ListenForValueChanges(v => order.Add($"bindable {v}"));

        using IListener throwingListener = valueCellSink.Updates()
            .ListenOn(post: static _ => throw new InvalidOperationException("post"), handler: static _ => { });

        using IListener handlerListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"handler {v}"));

        await Assert.That(() => valueCellSink.Send(1))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("post");

        context.RunNext();

        await Assert.That(order)
            .IsEquivalentTo(expected: ["bindable 1", "handler 1"], ordering: CollectionOrdering.Matching);
    }

    // The context refuses the first post, or the second one, which only helps an open dialog. Each
    // later transaction arrives.
    [Test]
    [Arguments(1, "handler 1, ran, bindable 2, handler 2, ran")]
    [Arguments(2, "bindable 1, handler 1, ran, bindable 2, handler 2, ran")]
    public async Task ATransactionAfterARefusedPostArrives(int refusedPost, string expected)
    {
        LoopContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> order = [];
        List<string> thrown = [];

        using IOneWayBindableValue<int> bindableValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using IDisposable bindableListener = bindableValue.ListenForValueChanges(v => order.Add($"bindable {v}"));

        using IListener handlerListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"handler {v}"));

        context.RefusePost(refusedPost);

        for (int i = 1; i <= 2; i++)
        {
            try
            {
                valueCellSink.Send(i);
            }
            catch (InvalidOperationException e)
            {
                thrown.Add($"{e.Message} {i}");
            }

            context.RunAll();
            order.Add("ran");
        }

        await Assert.That(string.Join(separator: ", ", values: order)).IsEqualTo(expected);

        // The caller gets the exception only where an action did not get into the queue.
        await Assert.That(string.Join(separator: ", ", values: thrown))
            .IsEqualTo(refusedPost == 1 ? "refused 1" : string.Empty);
    }

    // The context started the job too early, and then refuses it. The bindable must update again.
    [Test]
    public async Task ABindableUpdatesAgainAfterTheContextRefusesAJobThatStartedTooEarly()
    {
        LoopContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);

        using IOneWayBindableValue<int> bindableValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);

        using IListener drainingListener = valueCellSink.Updates()
            .ListenOn(post: _ => context.RunAll(), handler: static _ => { });

        context.RefusePost(2);

        await Assert.That(() => valueCellSink.Send(1))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("refused");

        valueCellSink.Send(2);
        context.RunAll();

        await Assert.That(bindableValue.Value).IsEqualTo(2);
    }

    // B192: the dialog opens before the first value came to the handler. The first value comes in the
    // dialog, also where no later transaction runs a job there.
    [Test]
    public async Task AHandlerBehindADialogGetsItsValuesInSequenceInTheDialog()
    {
        LoopContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<bool> openCellSink = Cell.CreateSink(false);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> order = [];

        using IOneWayBindableValue<bool> openValue = openCellSink.ToOneWayImpl(scheduler: scheduler);

        using IListener handlerListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"handler {v}"));

        openValue.PropertyChanged += (_, _) =>
        {
            context.ShowDialog(
                () => order.Add("input"),
                () => valueCellSink.Send(2),
                () => valueCellSink.Send(3),
                static () => { });

            order.Add("closed");
        };

        SendBoth(openCellSink: openCellSink, valueCellSink: valueCellSink);
        context.RunAll();

        await Assert.That(order)
            .IsEquivalentTo(
                expected: ["handler 1", "input", "handler 2", "handler 3", "closed"],
                ordering: CollectionOrdering.Matching);
    }

    // The handler is in the job from the start, because its listener came before the bindable. No
    // second post comes, and the job of the next transaction runs the first value.
    [Test]
    public async Task AHandlerThatListensFirstGetsItsValuesInSequenceInADialog()
    {
        LoopContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> order = [];

        using IListener handlerListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"handler {v}"));

        using IOneWayBindableValue<int> bindableValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);

        using IDisposable bindableListener = bindableValue.ListenForValueChanges(v =>
        {
            order.Add($"bindable {v}");

            if (v == 1)
            {
                context.ShowDialog(
                    () => valueCellSink.Send(2),
                    () => valueCellSink.Send(3),
                    static () => { });
            }
        });

        valueCellSink.Send(1);
        context.RunAll();

        await Assert.That(order)
            .IsEquivalentTo(
                expected: ["bindable 1", "handler 1", "bindable 2", "handler 2", "bindable 3", "handler 3"],
                ordering: CollectionOrdering.Matching);
    }

    // The first handler of ListenOn opens the dialog. The second one is behind it in the same job.
    [Test]
    public async Task ADialogInAHandlerOfListenOnKeepsTheSequenceOfTheNextHandler()
    {
        LoopContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> order = [];

        using IListener openingListener = valueCellSink.Updates()
            .ListenOn(
                post: scheduler.Post,
                handler: v =>
                {
                    if (v == 1)
                    {
                        context.ShowDialog(() => valueCellSink.Send(2), static () => { });
                    }
                });

        using IListener handlerListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"handler {v}"));

        valueCellSink.Send(1);
        context.RunAll();

        await Assert.That(order)
            .IsEquivalentTo(expected: ["handler 1", "handler 2"], ordering: CollectionOrdering.Matching);
    }

    // The job of a later transaction runs in the first dialog, and opens the second one. Each of the two
    // jobs then has an action that waits.
    [Test]
    public async Task HandlersGetTheirValuesInSequenceInADialogOfADialog()
    {
        LoopContext context = new();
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

    // The second action of its job opens a dialog, and the only action of a later job opens one more. No
    // action waits, thus the job in the second dialog runs only its own action.
    [Test]
    public async Task AnActionThatOpenedADialogDoesNotRunAgain()
    {
        LoopContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        List<string> order = [];

        Transaction.RunVoid(() =>
        {
            scheduler.Post(() => order.Add("first"));

            scheduler.Post(() =>
            {
                order.Add("opening");
                context.ShowDialog(() => Transaction.RunVoid(() => scheduler.Post(OpenAgain)), static () => { });
            });
        });

        context.RunAll();

        await Assert.That(order)
            .IsEquivalentTo(
                expected: ["first", "opening", "opening again", "last"],
                ordering: CollectionOrdering.Matching);

        return;

        void OpenAgain()
        {
            order.Add("opening again");

            context.ShowDialog(
                () => Transaction.RunVoid(() => scheduler.Post(() => order.Add("last"))),
                static () => { });
        }
    }

    // A transaction uses the batch of the first job again. A job of a different scheduler comes before
    // that transaction, and it must not take an action of it.
    [Test]
    public async Task AJobTakesNoActionOfAJobThatDidNotStart()
    {
        LoopContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        SynchronizationContextBindingScheduler otherScheduler = new(context);
        List<string> order = [];

        Transaction.RunVoid(() =>
        {
            scheduler.Post(static () => { });
            scheduler.Post(static () => { });
        });

        context.RunAll();
        Transaction.RunVoid(() => otherScheduler.Post(() => order.Add("other")));

        Transaction.RunVoid(() =>
        {
            scheduler.Post(() => order.Add("a"));
            scheduler.Post(() => order.Add("b"));
            scheduler.Post(() => order.Add("c"));
        });

        context.RunAll();

        await Assert.That(order)
            .IsEquivalentTo(expected: ["other", "a", "b", "c"], ordering: CollectionOrdering.Matching);
    }

    // The exception of an action that waited comes out of the job in the dialog. The others still run,
    // and the exception of the job below comes out of that job.
    [Test]
    public async Task AThrowOfAnActionThatWaitedComesOutOneTime()
    {
        LoopContext context = new();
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

            throw new InvalidOperationException("bindable");
        };

        SendBoth(openCellSink: openCellSink, valueCellSink: valueCellSink);

        await Assert.That(context.RunAll).ThrowsExactly<InvalidOperationException>().WithMessage("bindable");

        // The job that threw left no state behind.
        openCellSink.Send(false);

        await Assert.That(context.RunAll).ThrowsExactly<InvalidOperationException>().WithMessage("bindable");

        await Assert.That(thrown).IsEquivalentTo(["handler"]);
        await Assert.That(handled).IsEquivalentTo(["after 1"]);
    }

    // A handler of the list opens a dialog before the control got the list. The selected item must not
    // come to the control in the dialog, because the control does not have its new list there.
    [Test]
    public async Task ABindableBehindADialogShowsItsUpdateAfterTheDialogClosed()
    {
        LoopContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> listCellSink = Cell.CreateSink(0);
        CellSink<int> selectedCellSink = Cell.CreateSink(0);
        List<string> order = [];

        using IOneWayBindableValue<int> listValue = listCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<int> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        listValue.PropertyChanged += (_, _) =>
            context.ShowDialog(() => scheduler.Post(() => order.Add("posted")), static () => { });

        using IDisposable listListener = listValue.ListenForValueChanges(v => order.Add($"list {v}"));
        using IDisposable selectedListener = selectedValue.ListenForValueChanges(v => order.Add($"selected {v}"));

        using IListener handlerListener =
            selectedCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"handler {v}"));

        Transaction.RunVoid(() =>
        {
            listCellSink.Send(1);
            selectedCellSink.Send(1);
        });

        context.RunAll();

        await Assert.That(order)
            .IsEquivalentTo(
                expected: ["handler 1", "posted", "list 1", "selected 1"],
                ordering: CollectionOrdering.Matching);
    }

    // The bindables of a dialog get each update in sequence, and the handlers of a value that the
    // dialog changes too.
    [Test]
    public async Task ABindableGetsItsUpdatesInSequenceInADialog()
    {
        LoopContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> order = [];

        using IOneWayBindableValue<int> openingValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<int> bindableValue = valueCellSink.ToTwoWayImpl(scheduler: scheduler);
        using IDisposable bindableListener = bindableValue.ListenForValueChanges(v => order.Add($"bindable {v}"));

        using IListener handlerListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"handler {v}"));

        using IDisposable openingListener = openingValue.ListenForValueChanges(v =>
        {
            order.Add($"opening {v}");

            if (v == 1)
            {
                context.ShowDialog(
                    () => valueCellSink.Send(2),
                    () => valueCellSink.Send(3),
                    static () => { });
            }
        });

        valueCellSink.Send(1);
        context.RunAll();
        valueCellSink.Send(4);
        context.RunAll();

        // The refresh of the second bindable waits behind the dialog, and then shows the newest value.
        await Assert.That(order)
            .IsEquivalentTo(
                expected:
                [
                    "opening 1", "handler 1", "opening 2", "handler 2", "opening 3", "handler 3", "bindable 3",
                    "opening 4", "bindable 4", "handler 4"
                ],
                ordering: CollectionOrdering.Matching);
    }

    // A context can run each post immediately. Its scheduler is then re-entrant, but each action runs
    // one time.
    [Test]
    public async Task EachActionRunsOneTimeWithAContextThatRunsAPostImmediately()
    {
        InlineContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> order = [];

        using IOneWayBindableValue<int> bindableValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using IDisposable bindableListener = bindableValue.ListenForValueChanges(v => order.Add($"bindable {v}"));

        using IListener firstListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"a {v}"));

        using IListener secondListener =
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"b {v}"));

        valueCellSink.Send(1);
        valueCellSink.Send(2);

        await Assert.That(order)
            .IsEquivalentTo(
                expected: ["bindable 1", "a 1", "b 1", "bindable 2", "a 2", "b 2"],
                ordering: CollectionOrdering.Matching);
    }

    // The documentation does not permit a context that runs its items in parallel. Each action still
    // runs one time there.
    [Test]
    public async Task EachActionRunsOneTimeWithAContextOfManyThreads()
    {
        const int transactions = 2000;
        const int posts = 5;

        SynchronizationContextBindingScheduler scheduler = new(new SynchronizationContext());
        int ran = 0;

        for (int i = 0; i < transactions; i++)
        {
            Transaction.RunVoid(() =>
            {
                for (int j = 0; j < posts; j++)
                {
                    scheduler.Post(() => Interlocked.Increment(ref ran));
                }
            });
        }

        bool isComplete = SpinWait.SpinUntil(
            condition: () => Volatile.Read(ref ran) >= transactions * posts,
            timeout: TimeSpan.FromSeconds(30));

        await Assert.That(isComplete).IsTrue();
        await Assert.That(ran).IsEqualTo(transactions * posts);
    }

    private static void SendBoth(CellSink<bool> openCellSink, CellSink<int> valueCellSink) =>
        Transaction.RunVoid(() =>
        {
            openCellSink.Send(true);
            valueCellSink.Send(1);
        });

    /// <summary>A dispatcher made by hand. It runs the posted jobs one at a time.</summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class LoopContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> jobs = new();

        // The number of posts up to the one that this context refuses. Zero refuses none.
        private int postsUntilRefusal;

        /// <summary>The number of jobs that wait.</summary>
        internal int Count => this.jobs.Count;

        /// <summary>
        ///     Refuses one post, as a WinForms control does after its handle is gone.
        ///     One is the next post.
        /// </summary>
        internal void RefusePost(int number) => this.postsUntilRefusal = number;

        public override void Post(SendOrPostCallback d, object? state)
        {
            if (this.postsUntilRefusal > 0)
            {
                this.postsUntilRefusal--;

                if (this.postsUntilRefusal == 0)
                {
                    throw new InvalidOperationException("refused");
                }
            }

            this.jobs.Enqueue((d, state));
        }

        public override void Send(SendOrPostCallback d, object? state) =>
            throw new NotSupportedException("The scheduler must post and never send.");

        internal void RunNext()
        {
            (SendOrPostCallback callback, object? state) = this.jobs.Dequeue();
            callback(state);
        }

        internal void RunAll()
        {
            while (this.jobs.Count > 0)
            {
                this.RunNext();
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
                this.RunAll();
                input();
            }
        }
    }

    /// <summary>A dispatcher on a thread of its own.</summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class ThreadContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> jobs = new();
        private readonly Thread thread;
        private bool isStopped;
        private bool runsAJob;

        internal ThreadContext()
        {
            this.thread = new Thread(this.Run) { IsBackground = true };
            this.thread.Start();
        }

        /// <summary>The number of jobs that started. Read this in a job.</summary>
        internal int Jobs { get; private set; }

        internal void Stop()
        {
            lock (this.jobs)
            {
                this.isStopped = true;
                Monitor.PulseAll(this.jobs);
            }

            this.thread.Join();
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (this.jobs)
            {
                this.jobs.Enqueue((d, state));
                Monitor.PulseAll(this.jobs);
            }
        }

        public override void Send(SendOrPostCallback d, object? state) =>
            throw new NotSupportedException("The scheduler must post and never send.");

        internal void WaitUntilEmpty()
        {
            lock (this.jobs)
            {
                while (this.jobs.Count > 0 || this.runsAJob)
                {
                    Monitor.Wait(this.jobs);
                }
            }
        }

        private void Run()
        {
            SetSynchronizationContext(this);

            while (true)
            {
                (SendOrPostCallback Callback, object? State) job;

                lock (this.jobs)
                {
                    this.runsAJob = false;
                    Monitor.PulseAll(this.jobs);

                    while (this.jobs.Count == 0)
                    {
                        if (this.isStopped)
                        {
                            return;
                        }

                        Monitor.Wait(this.jobs);
                    }

                    job = this.jobs.Dequeue();
                    this.runsAJob = true;
                }

                this.Jobs++;
                job.Callback(job.State);
            }
        }
    }

    /// <summary>A context whose Post runs the item immediately.</summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class InlineContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);

        public override void Send(SendOrPostCallback d, object? state) =>
            throw new NotSupportedException("The scheduler must post and never send.");
    }
}
