using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Tests that <see cref="SynchronizationContextBindingScheduler" /> gives the
///     posts of one transaction to its context as one item. A control that gets
///     two related values, such as a list and the selected item, then gets the two
///     in one turn of the dispatcher.
/// </summary>
public sealed class SynchronizationContextBindingSchedulerTests
{
    [Test]
    public async Task ThePostsOfOneTransactionRunAsOneItemOfTheContext()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        List<int> order = [];

        Transaction.RunVoid(() =>
        {
            scheduler.Post(() => order.Add(1));
            scheduler.Post(() => order.Add(2));
            scheduler.Post(() => order.Add(3));
        });

        int items = context.Count;
        int ranBeforeTheItem = order.Count;
        context.RunNext();

        await Assert.That(items).IsEqualTo(1);
        await Assert.That(ranBeforeTheItem).IsEqualTo(0).Because("the context runs the actions, not the transaction");
        await Assert.That(order).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
    }

    // Capture reads the context of the thread that calls it. The test sets that context and puts
    // back the previous one before its first await, because an await can continue on a different
    // thread.
    [Test]
    public async Task CaptureTakesTheContextOfTheCurrentThread()
    {
        QueueingContext context = new();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContextBindingScheduler scheduler;
        SynchronizationContext.SetSynchronizationContext(context);

        try
        {
            scheduler = SynchronizationContextBindingScheduler.Capture();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        List<int> order = [];
        Transaction.RunVoid(() => scheduler.Post(() => order.Add(1)));
        int items = context.Count;
        context.RunNext();

        await Assert.That(items).IsEqualTo(1);
        await Assert.That(order).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task CaptureOnAThreadWithNoContextThrows()
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        Exception? thrown = null;
        SynchronizationContext.SetSynchronizationContext(null);

        try
        {
            SynchronizationContextBindingScheduler.Capture();
        }
        catch (InvalidOperationException e)
        {
            thrown = e;
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        await Assert.That(thrown).IsNotNull();
    }

    [Test]
    public async Task EachTransactionGetsItsOwnItem()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        List<int> order = [];

        Transaction.RunVoid(() =>
        {
            scheduler.Post(() => order.Add(1));
            scheduler.Post(() => order.Add(2));
        });

        Transaction.RunVoid(() => scheduler.Post(() => order.Add(3)));

        int items = context.Count;
        context.RunNext();
        List<int> afterTheFirstItem = [.. order];
        context.RunNext();

        await Assert.That(items).IsEqualTo(2);

        await Assert.That(afterTheFirstItem)
            .IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);

        await Assert.That(order).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task APostWithNoTransactionOpenIsAnItemOfItsOwn()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        List<int> order = [];

        scheduler.Post(() => order.Add(1));
        scheduler.Post(() => order.Add(2));

        int items = context.Count;
        context.RunAll();

        await Assert.That(items).IsEqualTo(2);
        await Assert.That(order).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ThePostsOfATransactionComeBeforeTheWorkThatItPosts()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        List<int> order = [];

        Transaction.RunVoid(() =>
        {
            Transaction.Post(() => scheduler.Post(() => order.Add(2)));
            scheduler.Post(() => order.Add(1));
        });

        int items = context.Count;
        context.RunAll();

        await Assert.That(items).IsEqualTo(2).Because("the posted work runs in a transaction of its own");
        await Assert.That(order).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }

    // The one-way value posts while the transaction propagates, and the batch goes to the context
    // also when the transaction fails. Thus, the posted action must not put the value it carried on
    // the screen. The transaction discarded the update of the cell, and the cell holds 1.
    [Test]
    public async Task AOneWayValueShowsTheCommittedValueAfterATransactionThatFails()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        IOneWayBindableValue<int> oneWay = sourceCellSink.ToOneWayImpl(scheduler);
        int initial = oneWay.Value;
        int notifications = 0;
        oneWay.PropertyChanged += (_, _) => notifications++;

        // A listener added after the listener of the value, thus it runs after that listener and
        // after the post.
        IListener throwsListener =
            sourceCellSink.Updates().Listen(static _ => throw new InvalidOperationException("from the graph"));

        try
        {
            sourceCellSink.Send(5);
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            throwsListener.Dispose();
        }

        int items = context.Count;
        context.RunAll();

        await Assert.That(initial).IsEqualTo(1);
        await Assert.That(items).IsEqualTo(1).Because("the batch still goes to the context on a failure");
        await Assert.That(oneWay.Value).IsEqualTo(1);
        await Assert.That(notifications).IsEqualTo(0);

        sourceCellSink.Send(7);
        context.RunAll();

        await Assert.That(oneWay.Value).IsEqualTo(7);
        await Assert.That(notifications).IsEqualTo(1);
        oneWay.Dispose();
    }

    // The same for the copy of the enablement that CanExecute answers from.
    [Test]
    public async Task ACommandReportsTheCommittedEnablementAfterATransactionThatFails()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<bool> enabledCellSink = Cell.CreateSink(false);
        StreamSink<int> firingsStreamSink = Stream.CreateSink<int>();

        IBindableAction<int> action =
            firingsStreamSink.ToBindableActionImpl(scheduler: scheduler, isEnabledCell: enabledCellSink);

        bool initial = action.CanExecute(null);
        int notifications = 0;
        action.CanExecuteChanged += (_, _) => notifications++;

        IListener throwsListener =
            enabledCellSink.Updates().Listen(static _ => throw new InvalidOperationException("from the graph"));

        try
        {
            enabledCellSink.Send(true);
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            throwsListener.Dispose();
        }

        context.RunAll();

        await Assert.That(initial).IsFalse();
        await Assert.That(action.CanExecute(null)).IsFalse();
        await Assert.That(notifications).IsEqualTo(0);

        enabledCellSink.Send(true);
        context.RunAll();

        await Assert.That(action.CanExecute(null)).IsTrue();
        await Assert.That(notifications).IsEqualTo(1);
        action.Dispose();
    }

    [Test]
    public async Task ATransactionThatThrowsStillGivesItsPostsToTheContext()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> sourceCellSink = Cell.CreateSink(0);
        bool ran = false;

        IListener postsListener = sourceCellSink.Updates().Listen(_ => scheduler.Post(() => ran = true));

        // Each map ranks the node one step lower. Thus, the post above runs first, and then this
        // listener stops the transaction.
        IListener throwsListener =
            sourceCellSink.Updates()
                .Map(static value => value)
                .Map(static value => value)
                .Listen(static _ => throw new InvalidOperationException("from the graph"));

        Exception? thrown = null;

        try
        {
            sourceCellSink.Send(1);
        }
        catch (Exception e)
        {
            thrown = e;
        }
        finally
        {
            postsListener.Dispose();
            throwsListener.Dispose();
        }

        context.RunAll();

        await Assert.That(thrown).IsNotNull();
        await Assert.That(ran).IsTrue().Because("a post that a failed transaction made still reaches the context");
    }

    // A context can throw from Post, as a WinForms control does after its handle is gone. A
    // transaction that fails then sends each other batch, and the caller gets the cause first.
    [Test]
    public async Task AContextThatThrowsFromPostDoesNotStopTheBatchOfADifferentScheduler()
    {
        SynchronizationContextBindingScheduler first = new(new ThrowingContext());
        QueueingContext context = new();
        SynchronizationContextBindingScheduler second = new(context);
        CellSink<int> sourceCellSink = Cell.CreateSink(0);

        IListener postsListener =
            sourceCellSink.Updates()
                .Listen(_ =>
                {
                    first.Post(static () => { });
                    second.Post(static () => { });
                });

        // Each map ranks the node one step lower. Thus, the posts above run first, and then this
        // listener stops the transaction.
        IListener throwsListener =
            sourceCellSink.Updates()
                .Map(static value => value)
                .Map(static value => value)
                .Listen(static _ => throw new InvalidOperationException("from the graph"));

        Exception? thrown = null;

        try
        {
            sourceCellSink.Send(1);
        }
        catch (Exception e)
        {
            thrown = e;
        }
        finally
        {
            postsListener.Dispose();
            throwsListener.Dispose();
        }

        List<string> messages =
            thrown is AggregateException aggregate
                ? [.. aggregate.InnerExceptions.Select(static e => e.Message)]
                : [thrown?.Message ?? "none"];

        await Assert.That(messages)
            .IsEquivalentTo(expected: ["from the graph", "post"], ordering: CollectionOrdering.Matching);

        await Assert.That(context.Count).IsEqualTo(1);
    }

    // A context can throw from Post after the transaction committed. The batch then does not run,
    // and the caller gets the exception of the Post. Each bindable of that batch must post again at its
    // next update, also when the context works again.
    [Test]
    public async Task EachBindableOfABatchThatTheContextRefusesUpdatesAgain()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        CellSink<bool> enabledCellSink = Cell.CreateSink(false);
        StreamSink<int> firingsStreamSink = Stream.CreateSink<int>();

        using IOneWayBindableValue<int> oneWay = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<int> twoWay = valueCellSink.ToTwoWayImpl(scheduler: scheduler);

        using IBindableAction<int> action =
            firingsStreamSink.ToBindableActionImpl(scheduler: scheduler, isEnabledCell: enabledCellSink);

        List<string> notified = [];

        using IDisposable oneWayListener = oneWay.ListenForValueChanges(value => notified.Add($"one-way {value}"));
        using IDisposable twoWayListener = twoWay.ListenForValueChanges(value => notified.Add($"two-way {value}"));
        action.CanExecuteChanged += (_, _) => notified.Add("command");
        _ = oneWay.Value;
        _ = twoWay.Value;
        _ = action.CanExecute(null);

        context.RefuseNextPosts(1);
        Exception? thrown = null;

        try
        {
            Transaction.RunVoid(() =>
            {
                valueCellSink.Send(1);
                enabledCellSink.Send(true);
            });
        }
        catch (Exception e)
        {
            thrown = e;
        }

        int itemsAfterTheRefusal = context.Count;

        Transaction.RunVoid(() =>
        {
            valueCellSink.Send(2);
            enabledCellSink.Send(false);
        });

        context.RunAll();

        Transaction.RunVoid(() =>
        {
            valueCellSink.Send(3);
            enabledCellSink.Send(true);
        });

        context.RunAll();

        await Assert.That(thrown?.Message).IsEqualTo("post");
        await Assert.That(itemsAfterTheRefusal).IsEqualTo(0);
        await Assert.That(oneWay.Value).IsEqualTo(3);
        await Assert.That(twoWay.Value).IsEqualTo(3);
        await Assert.That(action.CanExecute(null)).IsTrue();

        await Assert.That(notified)
            .IsEquivalentTo(
                expected: ["one-way 2", "two-way 2", "one-way 3", "two-way 3", "command"],
                ordering: CollectionOrdering.Any);
    }

    // The setter of a two-way value writes with no transaction open. The context refuses the batch
    // of the transaction of that write. The value must show the cell again after the refresh that
    // the setter posts, and after each update that follows.
    [Test]
    public async Task ATwoWayValueUpdatesAgainAfterTheContextRefusesTheBatchOfItsWrite()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<BindableWriteFailure> failures = [];

        using ITwoWayBindableValue<int> twoWay =
            valueCellSink.ToTwoWayImpl(scheduler: scheduler, handleWriteFailure: failures.Add);

        List<int> notified = [];

        using IDisposable listener = twoWay.ListenForValueChanges(notified.Add);
        _ = twoWay.Value;

        context.RefuseNextPosts(1);
        twoWay.Value = 5;
        context.RunAll();
        valueCellSink.Send(6);
        context.RunAll();

        await Assert.That(failures.Select(static failure => failure.Exception.Message))
            .IsEquivalentTo(expected: ["post"], ordering: CollectionOrdering.Matching);

        await Assert.That(twoWay.Value).IsEqualTo(6);
        await Assert.That(notified).IsEquivalentTo(expected: [5, 6], ordering: CollectionOrdering.Matching);
    }

    // The same when the context refuses the refresh that the setter posts with no transaction
    // open. The write changes no cell, thus that refresh is the only post.
    [Test]
    public async Task ATwoWayValueUpdatesAgainAfterTheContextRefusesTheRefreshOfItsSetter()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        StreamSink<int> editsStreamSink = Stream.CreateSink<int>();

        using ITwoWayBindableValue<int> twoWay =
            valueCellSink.ToTwoWayImpl(editsStreamSink: editsStreamSink, scheduler: scheduler);

        _ = twoWay.Value;

        context.RefuseNextPosts(1);
        Exception? thrown = null;

        try
        {
            twoWay.Value = 5;
        }
        catch (Exception e)
        {
            thrown = e;
        }

        valueCellSink.Send(6);
        context.RunAll();

        await Assert.That(thrown?.Message).IsEqualTo("post");
        await Assert.That(twoWay.Value).IsEqualTo(6);
    }

    // A nested message loop runs a batch in the transaction of a newer update. Each refresh then
    // posts again after that transaction, with no transaction open. The context refuses these
    // posts. Each bindable must post again at its next update.
    [Test]
    public async Task EachBindableUpdatesAgainAfterTheContextRefusesARefreshThatWaitedForATransaction()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        CellSink<bool> enabledCellSink = Cell.CreateSink(false);
        StreamSink<int> firingsStreamSink = Stream.CreateSink<int>();

        using IOneWayBindableValue<int> oneWay = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<int> twoWay = valueCellSink.ToTwoWayImpl(scheduler: scheduler);

        using IBindableAction<int> action =
            firingsStreamSink.ToBindableActionImpl(scheduler: scheduler, isEnabledCell: enabledCellSink);

        _ = oneWay.Value;
        _ = twoWay.Value;
        _ = action.CanExecute(null);

        Transaction.RunVoid(() =>
        {
            valueCellSink.Send(1);
            enabledCellSink.Send(true);
        });

        int ranInside = 0;

        // Each map ranks the node one step lower. Thus, this listener runs after the listeners of
        // the three bindables, and the newest update of each one is in the open transaction.
        IListener pumpListener =
            enabledCellSink.Updates()
                .Map(static value => value)
                .Map(static value => value)
                .Listen(_ => ranInside += context.RunAll());

        context.RefuseNextPosts(3);
        Exception? thrown = null;

        try
        {
            Transaction.RunVoid(() =>
            {
                valueCellSink.Send(2);
                enabledCellSink.Send(false);
            });
        }
        catch (Exception e)
        {
            thrown = e;
        }
        finally
        {
            pumpListener.Dispose();
        }

        int itemsAfterTheRefusal = context.Count;

        Transaction.RunVoid(() =>
        {
            valueCellSink.Send(3);
            enabledCellSink.Send(true);
        });

        context.RunAll();

        await Assert.That(ranInside).IsEqualTo(1).Because("the batch of the first transaction ran in the second");
        await Assert.That(thrown).IsNotNull();
        await Assert.That(itemsAfterTheRefusal).IsEqualTo(0);
        await Assert.That(oneWay.Value).IsEqualTo(3);
        await Assert.That(twoWay.Value).IsEqualTo(3);
        await Assert.That(action.CanExecute(null)).IsTrue();
    }

    // The scheduler must not open a transaction of its own for a transaction that posts. Each
    // transaction runs the start hooks, and a timer system reads its clock and sends its time in one.
    [Test]
    public async Task ATransactionThatPostsRunsTheStartHooksOneTime()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        int thread = Environment.CurrentManagedThreadId;
        int runs = 0;

        // A start hook stays for the life of the process, and other tests open transactions on
        // other threads. Thus, the hook counts only the transactions of this thread.
        Transaction.OnStart(() =>
        {
            if (Environment.CurrentManagedThreadId == thread)
            {
                runs++;
            }
        });

        Transaction.RunVoid(() => scheduler.Post(static () => { }));
        int runsOfThisTransaction = runs;
        context.RunAll();

        await Assert.That(runsOfThisTransaction).IsEqualTo(1);
    }

    [Test]
    public async Task AThrowFromOneActionDoesNotStopTheOthersInTheItem()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        List<int> order = [];

        Transaction.RunVoid(() =>
        {
            scheduler.Post(() => order.Add(1));
            scheduler.Post(static () => throw new InvalidOperationException("posted"));
            scheduler.Post(() => order.Add(3));
        });

        await Assert.That(context.RunNext)
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("posted");

        await Assert.That(order).IsEquivalentTo(expected: [1, 3], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TwoThrowsInOneItemLeaveItAsOneAggregateException()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);

        Transaction.RunVoid(() =>
        {
            scheduler.Post(static () => throw new InvalidOperationException("first"));
            scheduler.Post(static () => throw new ArgumentException("second"));
        });

        AggregateException? thrown = null;

        try
        {
            context.RunNext();
        }
        catch (AggregateException e)
        {
            thrown = e;
        }

        await Assert.That(thrown).IsNotNull();

        // ReSharper disable once NullableWarningSuppressionIsUsed - The assertion above checks it.
        await Assert.That(thrown!.InnerExceptions.Select(static e => e.Message))
            .IsEquivalentTo(expected: ["first", "second"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task BindablesThatOneTransactionUpdatesNotifyInOneItem()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> itemsCellSink = Cell.CreateSink(0);
        CellSink<string> selectedCellSink = Cell.CreateSink("none");

        using IOneWayBindableValue<int> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        List<string> notified = [];

        using IDisposable itemsListener = itemsValue.ListenForValueChanges(value => notified.Add($"items {value}"));

        using IDisposable selectedListener =
            selectedValue.ListenForValueChanges(value => notified.Add($"selected {value}"));

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(3);
            selectedCellSink.Send("b");
        });

        int contextItems = context.Count;
        context.RunNext();

        await Assert.That(contextItems).IsEqualTo(1);
        await Assert.That(context.Count).IsEqualTo(0).Because("the one item gave both changes");

        await Assert.That(notified)
            .IsEquivalentTo(expected: ["items 3", "selected b"], ordering: CollectionOrdering.Any);
    }

    // B163: a selector that gets a new list writes null where the list does not hold its selected
    // item. A selector of Avalonia also writes null where it gets an item that its list does not
    // hold. The null went into the graph, and the graph lost the selection of the same transaction.
    [Test]
    [Arguments(true, true)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(false, false)]
    public async Task AListAndItsSelectionOfOneTransactionBothArriveAtASelector(
        bool sendsTheListFirst,
        bool refusesAnUnknownItem)
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");
        List<string> selections = [];

        using IListener selectionsListener = selectedCellSink.Updates().Listen(v => selections.Add(v ?? "null"));
        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        Selector selector = new(
            itemsValue: itemsValue,
            selectedValue: selectedValue,
            refusesAnUnknownItem: refusesAnUnknownItem);

        Transaction.RunVoid(() =>
        {
            if (sendsTheListFirst)
            {
                itemsCellSink.Send(["d", "a"]);
            }

            selectedCellSink.Send("d");

            if (!sendsTheListFirst)
            {
                itemsCellSink.Send(["d", "a"]);
            }
        });

        int items = context.RunAll();

        await Assert.That(items).IsEqualTo(1);
        await Assert.That(selector.Selected).IsEqualTo("d");
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("d");
        await Assert.That(selections).IsEquivalentTo(expected: ["d"], ordering: CollectionOrdering.Matching);

        selector.Pick("a");
        context.RunAll();

        await Assert.That(selectedCellSink.Sample()).IsEqualTo("a");
    }

    // B176: the graph sends the selection that it has, with a new list that holds it at a different
    // position. A cell that is a map of a larger state does this at each change of that state. The
    // selector clears and selects again, and the graph gets the two writes.
    [Test]
    public async Task ASelectorThatClearsAndSelectsAgainKeepsItsItemWhenTheGraphSendsItAgain()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");
        List<string> selections = [];

        using IListener selectionsListener = selectedCellSink.Updates().Listen(v => selections.Add(v ?? "null"));
        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        Selector selector = new(itemsValue: itemsValue, selectedValue: selectedValue, refusesAnUnknownItem: false)
        {
            SelectsAgainAtEachList = true
        };

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(["b", "c"]);
            selectedCellSink.Send("b");
        });

        context.RunAll();

        await Assert.That(selector.Selected).IsEqualTo("b");
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("b");

        await Assert.That(selections)
            .IsEquivalentTo(expected: ["b", "null", "b"], ordering: CollectionOrdering.Matching);
    }

    // B176: the graph sends the selection that it has, with a new list that does not hold it. The
    // control shows no selection, thus the graph must not keep an item that the list does not hold.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASelectionThatTheGraphSendsAgainDoesNotStayWhenItLeavesTheList(bool refusesAnUnknownItem)
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        Selector selector = new(
            itemsValue: itemsValue,
            selectedValue: selectedValue,
            refusesAnUnknownItem: refusesAnUnknownItem);

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(["a", "c"]);
            selectedCellSink.Send("b");
        });

        context.RunAll();

        await Assert.That(selector.Selected).IsNull();
        await Assert.That(selectedCellSink.Sample()).IsNull();
    }

    // B176: the user picks an item while a new list that does not hold it waits in the queue. The
    // refresh in the queue for this value is only the one of that pick. The null of the control is
    // the answer to the list, and the graph gets it.
    [Test]
    public async Task APickBeforeTheItemOfAListThatDoesNotHoldItClearsTheSelectionOfTheGraph()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b", "c"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("a");

        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);
        Selector selector = new(itemsValue: itemsValue, selectedValue: selectedValue, refusesAnUnknownItem: false);

        itemsCellSink.Send(["a", "b"]);
        selector.Pick("c");
        context.RunAll();

        await Assert.That(selector.Selected).IsNull();
        await Assert.That(selectedCellSink.Sample()).IsNull();
    }

    // B176: the graph changes the first write of the selector, and the refresh in the queue is the
    // one of that write. The second write of the selector does not answer a value that came from a
    // different place. Thus, the graph gets it.
    [Test]
    public async Task ASecondWriteAfterTheGraphChangedTheFirstWriteGoesToTheGraph()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        StreamSink<string?> picksStreamSink = Stream.CreateSink<string?>();

        // The graph never has no selection: it takes the first item of the list in place of null.
        Cell<string?> selectedCell =
            picksStreamSink.Snapshot(cell: itemsCellSink, f: static string? (pick, items) => pick ?? items[0])
                .Hold("b");

        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);

        using ITwoWayBindableValue<string?> selectedValue =
            selectedCell.ToTwoWayImpl(editsStreamSink: picksStreamSink, scheduler: scheduler);

        Selector selector = new(itemsValue: itemsValue, selectedValue: selectedValue, refusesAnUnknownItem: false)
        {
            SelectsAgainAtEachList = true
        };

        itemsCellSink.Send(["x", "b", "y"]);
        context.RunAll();

        await Assert.That(selector.Selected).IsEqualTo("b");
        await Assert.That(selectedCell.Sample()).IsEqualTo("b");
    }

    // With no update of the selection in the transaction, the null is the correct answer of the
    // control, and the graph gets it.
    [Test]
    public async Task ASelectorWhoseSelectionLeavesTheListClearsTheSelectionOfTheGraph()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);
        Selector selector = new(itemsValue: itemsValue, selectedValue: selectedValue, refusesAnUnknownItem: false);

        itemsCellSink.Send(["a", "c"]);
        context.RunAll();

        await Assert.That(selector.Selected).IsNull();
        await Assert.That(selectedCellSink.Sample()).IsNull();
    }

    // B176: a selector of Avalonia that gets a new list writes null, and then writes its item again
    // where the new list holds it. The first write posted a refresh. That refresh made the second
    // write look like an answer to an update of the graph, and the graph kept the null.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASelectorThatClearsAndSelectsAgainKeepsItsItemInANewList(bool selectsTheFirstItemBetween)
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");
        List<string> selections = [];

        using IListener selectionsListener = selectedCellSink.Updates().Listen(v => selections.Add(v ?? "null"));
        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        Selector selector = new(itemsValue: itemsValue, selectedValue: selectedValue, refusesAnUnknownItem: false)
        {
            SelectsAgainAtEachList = true,
            SelectsTheFirstItemBetween = selectsTheFirstItemBetween
        };

        itemsCellSink.Send(["x", "b", "y"]);
        context.RunAll();

        await Assert.That(selector.Selected).IsEqualTo("b");
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("b");

        await Assert.That(selections).IsEquivalentTo(
            expected: [selectsTheFirstItemBetween ? "x" : "null", "b"],
            ordering: CollectionOrdering.Matching);

        selector.Pick("y");
        context.RunAll();

        await Assert.That(selectedCellSink.Sample()).IsEqualTo("y");
    }

    // The same selector, where the transaction of the list also gives a new selection. Neither
    // write of the selector is an answer to that selection, thus the graph gets neither.
    [Test]
    public async Task ASelectorThatClearsAndSelectsAgainGetsTheNewSelectionOfTheGraph()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");
        List<string> selections = [];

        using IListener selectionsListener = selectedCellSink.Updates().Listen(v => selections.Add(v ?? "null"));
        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        Selector selector = new(itemsValue: itemsValue, selectedValue: selectedValue, refusesAnUnknownItem: false)
        {
            SelectsAgainAtEachList = true
        };

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(["x", "b", "y"]);
            selectedCellSink.Send("x");
        });

        context.RunAll();

        await Assert.That(selector.Selected).IsEqualTo("x");
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("x");
        await Assert.That(selections).IsEquivalentTo(expected: ["x"], ordering: CollectionOrdering.Matching);
    }

    // An update from a different transaction arrives after the first write of the selector and
    // before its second one. The selector did not see that update, thus its second write does not
    // go to the graph.
    [Test]
    public async Task AWriteAfterAnUpdateOfTheGraphThatCameAfterTheFirstWriteStaysOut()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        Selector selector = new(itemsValue: itemsValue, selectedValue: selectedValue, refusesAnUnknownItem: false)
        {
            SelectsAgainAtEachList = true,
            BetweenTheTwoWrites = () => selectedCellSink.Send("y")
        };

        itemsCellSink.Send(["x", "b", "y"]);
        context.RunAll();

        await Assert.That(selector.Selected).IsEqualTo("y");
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("y");
    }

    // The graph sends a selection, and the first write of the selector stays out. Then the graph
    // sends null, which is the value that the selector shows. The second write of the selector
    // answers no value that it did not see, thus the graph gets it.
    [Test]
    public async Task AWriteAfterAnUpdateThatGivesTheValueOfTheControlGoesToTheGraph()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        Selector selector = new(itemsValue: itemsValue, selectedValue: selectedValue, refusesAnUnknownItem: false)
        {
            SelectsAgainAtEachList = true,
            BetweenTheTwoWrites = () => selectedCellSink.Send(null)
        };

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(["x", "b", "y"]);
            selectedCellSink.Send("y");
        });

        context.RunAll();

        await Assert.That(selector.Selected).IsEqualTo("b");
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("b");
    }

    // The write of the selector stays out, because the graph has a new selection on its way. Then
    // the graph sends one more selection. The refresh gives the newest one to the selector.
    [Test]
    public async Task ARefreshAfterAWriteThatStayedOutGivesTheNewestValueOfTheGraph()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        Selector selector = new(itemsValue: itemsValue, selectedValue: selectedValue, refusesAnUnknownItem: false)
        {
            SelectsAgainAtEachList = true,
            BetweenTheTwoWrites = () => selectedCellSink.Send("x")
        };

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(["x", "y"]);
            selectedCellSink.Send("y");
        });

        context.RunAll();

        await Assert.That(selector.Selected).IsEqualTo("x");
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("x");
    }

    // The comparer throws while the setter compares the value of the graph. That throw is not a
    // write that the graph refused. Thus, the code that wrote gets it, and the handler of failed
    // writes does not.
    [Test]
    public async Task AThrowOfTheComparerBeforeTheSendGoesToTheCodeThatWrote()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");
        List<BindableWriteFailure> failures = [];

        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);

        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(
            scheduler: scheduler,
            comparer: new ThrowsOneTimeComparer(trigger: "c"),
            handleWriteFailure: failures.Add);

        Selector selector = new(itemsValue: itemsValue, selectedValue: selectedValue, refusesAnUnknownItem: false)
        {
            CatchesAThrowOfAWrite = true
        };

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(["c"]);
            selectedCellSink.Send("c");
        });

        context.RunAll();

        await Assert.That(selector.ThrownByAWrite).IsNotNull();
        await Assert.That(failures).IsEmpty();
        await Assert.That(selectedValue.Value).IsEqualTo("c");
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("c");
    }

    // The graph sends the selection that it has again, thus the write of the control goes to the
    // graph, and the graph throws. That throw is a write that failed, as for each other write.
    [Test]
    public async Task AThrowOfTheGraphInAWriteThatSamplesGoesToTheHandlerOfFailedWrites()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");
        List<BindableWriteFailure> failures = [];

        using IListener throwsAtNullListener = selectedCellSink.Updates()
            .Filter(static v => v == null)
            .Listen(static _ => throw new InvalidOperationException("from the graph"));

        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);

        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(
            scheduler: scheduler,
            handleWriteFailure: failures.Add);

        Selector selector = new(itemsValue: itemsValue, selectedValue: selectedValue, refusesAnUnknownItem: false)
        {
            CatchesAThrowOfAWrite = true
        };

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(["x"]);
            selectedCellSink.Send("b");
        });

        context.RunAll();

        await Assert.That(selector.ThrownByAWrite).IsNull();
        await Assert.That(failures.Count).IsEqualTo(1);
        await Assert.That(failures[0].Exception.Message).IsEqualTo("from the graph");
        await Assert.That(selectedValue.Value).IsEqualTo("b");
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("b");
    }

    // The item of the list and the selection runs while a transaction is open on the binding
    // thread. The write of the selector stays out there too, and the selection of the graph stays.
    [Test]
    public async Task AWriteInsideATransactionStaysOutWhileTheGraphHasANewSelection()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        Selector selector = new(itemsValue: itemsValue, selectedValue: selectedValue, refusesAnUnknownItem: false);

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(["x", "y"]);
            selectedCellSink.Send("y");
        });

        Transaction.RunVoid(() => context.RunAll());
        context.RunAll();

        await Assert.That(selector.Selected).IsEqualTo("y");
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("y");
    }

    // The item of the list runs while a transaction is open on the binding thread, as a nested
    // message loop in a callback runs it. Each write of the selector then waits for the release of
    // the lock, and the graph gets the two in their sequence.
    [Test]
    public async Task ASelectorThatClearsAndSelectsAgainInsideATransactionKeepsItsItem()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");
        List<string> selections = [];

        using IListener selectionsListener = selectedCellSink.Updates().Listen(v => selections.Add(v ?? "null"));
        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        Selector selector = new(itemsValue: itemsValue, selectedValue: selectedValue, refusesAnUnknownItem: false)
        {
            SelectsAgainAtEachList = true
        };

        itemsCellSink.Send(["x", "b", "y"]);
        Transaction.RunVoid(() => context.RunAll());
        context.RunAll();

        await Assert.That(selector.Selected).IsEqualTo("b");
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("b");
        await Assert.That(selections).IsEquivalentTo(expected: ["null", "b"], ordering: CollectionOrdering.Matching);
    }

    // The refresh of a value that a view can only read comes before the first refresh of a value
    // that a view can write. An action that came before the two still runs first.
    [Test]
    public async Task AReadOnlyValueRefreshesBeforeAWritableValueOfTheSameItem()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> firstCellSink = Cell.CreateSink(0);
        CellSink<int> secondCellSink = Cell.CreateSink(0);
        CellSink<int> writableCellSink = Cell.CreateSink(0);
        List<string> order = [];

        using IOneWayBindableValue<int> firstValue = firstCellSink.ToOneWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<int> secondValue = secondCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<int> writableValue = writableCellSink.ToTwoWayImpl(scheduler: scheduler);
        using IDisposable firstListener = firstValue.ListenForValueChanges(_ => order.Add("first"));
        using IDisposable secondListener = secondValue.ListenForValueChanges(_ => order.Add("second"));
        using IDisposable writableListener = writableValue.ListenForValueChanges(_ => order.Add("writable"));

        Transaction.RunVoid(() =>
        {
            scheduler.Post(() => order.Add("action 1"));
            firstCellSink.Send(1);
            writableCellSink.Send(1);
            secondCellSink.Send(1);
        });

        context.RunAll();

        await Assert.That(order)
            .IsEquivalentTo(
                expected: ["action 1", "first", "second", "writable"],
                ordering: CollectionOrdering.Matching);
    }

    // B141: a handler of ListenOn posts in an after-last action. The batch of the bindables went to
    // the context before it, and the handler came in an item of its own.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ABindableAndAHandlerOfListenOnRunInOneItem(bool listensFirst)
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> order = [];
        IListener? handlerListener = listensFirst ? Listen() : null;

        using IOneWayBindableValue<int> bindableValue = valueCellSink.ToOneWayImpl(scheduler: scheduler);
        using IDisposable bindableListener = bindableValue.ListenForValueChanges(v => order.Add($"bindable {v}"));

        handlerListener ??= Listen();

        valueCellSink.Send(1);
        int items = context.Count;
        context.RunAll();
        handlerListener.Dispose();

        await Assert.That(items).IsEqualTo(1);

        await Assert.That(order)
            .IsEquivalentTo(expected: ["bindable 1", "handler 1"], ordering: CollectionOrdering.Matching);

        return;

        IListener Listen() =>
            valueCellSink.Updates().ListenOn(post: scheduler.Post, handler: v => order.Add($"handler {v}"));
    }

    // A handler can open a dialog, and the user writes values in it while the job of the handler is
    // on the stack. Such a write goes into the graph, also where the value has a refresh on its way.
    [Test]
    public async Task AWriteInAHandlerOfListenOnGoesIntoTheGraph()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> openedCellSink = Cell.CreateSink(0);
        CellSink<string> textCellSink = Cell.CreateSink(string.Empty);

        using ITwoWayBindableValue<string> textValue = textCellSink.ToTwoWayImpl(scheduler: scheduler);

        using IListener handlerListener = openedCellSink.Updates()
            .ListenOn(
                post: scheduler.Post,
                handler: _ =>
                {
                    // ReSharper disable AccessToDisposedClosure - The context runs the handler before the disposal.
                    textValue.Value = "a";
                    textValue.Value = "ab";
                    // ReSharper restore AccessToDisposedClosure
                });

        openedCellSink.Send(1);
        context.RunAll();

        await Assert.That(textCellSink.Sample()).IsEqualTo("ab");
        await Assert.That(textValue.Value).IsEqualTo("ab");
    }

    // A scheduler from outside this package can post each action alone. The list then comes first
    // where the transaction sends it first, and the answer of the control still does not replace the
    // selection.
    [Test]
    public async Task ASchedulerThatPostsEachActionAloneKeepsTheSelection()
    {
        QueueingScheduler scheduler = new();
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);
        Selector selector = new(itemsValue: itemsValue, selectedValue: selectedValue, refusesAnUnknownItem: true);

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(["d", "a"]);
            selectedCellSink.Send("d");
        });

        scheduler.RunAll();

        await Assert.That(selector.Selected).IsEqualTo("d");
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("d");
    }

    // The user picks "a". A listener of the selection posts work, which runs after the write on the
    // thread of the write: a new list without "a", and the selection "y". The setter marks that
    // update as the answer to its write, because it comes on the thread of the write. The refresh
    // of the write comes first, thus the selector shows "y" before it gets the list.
    [Test]
    public async Task AnUpdateThatAPostOfTheWriteMakesKeepsItsSelection()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);
        Selector selector = new(itemsValue: itemsValue, selectedValue: selectedValue, refusesAnUnknownItem: false);
        bool posted = false;

        using IListener selectedListener = selectedCellSink.Updates()
            .Listen(selected =>
            {
                if (selected != "a" || posted)
                {
                    return;
                }

                posted = true;

                Transaction.Post(() =>
                {
                    itemsCellSink.Send(["x", "y"]);
                    selectedCellSink.Send("y");
                });
            });

        selector.Pick("a");
        context.RunAll();

        await Assert.That(posted).IsTrue();
        await Assert.That(selector.Selected).IsEqualTo("y");
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("y");
    }

    // The same update as above, from a different thread. The setter marks it as an update of the
    // graph.
    [Test]
    public async Task AnUpdateFromADifferentThreadKeepsItsSelection()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using IOneWayBindableValue<IReadOnlyList<string>> itemsValue = itemsCellSink.ToOneWayImpl(scheduler: scheduler);
        using ITwoWayBindableValue<string?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);
        Selector selector = new(itemsValue: itemsValue, selectedValue: selectedValue, refusesAnUnknownItem: false);

        selector.Pick("a");

        Thread updateThread = new(() => Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(["x", "y"]);
            selectedCellSink.Send("y");
        }));

        updateThread.Start();
        updateThread.Join();
        context.RunAll();

        await Assert.That(selector.Selected).IsEqualTo("y");
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("y");
    }

    // One transaction gives a new text and a new count. The handler of the count writes a text that
    // it makes from the count, in the item that applies the two. The graph gets that write, in each
    // order of the two values.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AWriteFromTheHandlerOfADifferentValueGoesToTheGraph(bool textFirst)
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<string> textCellSink = Cell.CreateSink("t0");
        CellSink<int> countCellSink = Cell.CreateSink(0);
        ITwoWayBindableValue<string> textValue;
        ITwoWayBindableValue<int> countValue;

        if (textFirst)
        {
            textValue = textCellSink.ToTwoWayImpl(scheduler: scheduler);
            countValue = countCellSink.ToTwoWayImpl(scheduler: scheduler);
        }
        else
        {
            countValue = countCellSink.ToTwoWayImpl(scheduler: scheduler);
            textValue = textCellSink.ToTwoWayImpl(scheduler: scheduler);
        }

        using (textValue)
        using (countValue)
        {
            string shownText = textValue.Value;

            // ReSharper disable AccessToDisposedClosure - The context runs the handlers before the disposals.
            textValue.PropertyChanged += (_, _) => shownText = textValue.Value;
            countValue.PropertyChanged += (_, _) => textValue.Value = $"count {countValue.Value}";
            // ReSharper restore AccessToDisposedClosure

            Transaction.RunVoid(() =>
            {
                textCellSink.Send("t1");
                countCellSink.Send(2);
            });

            context.RunAll();

            await Assert.That(textCellSink.Sample()).IsEqualTo("count 2");
            await Assert.That(shownText).IsEqualTo("count 2");
        }
    }

    /// <summary>A list control with one selected item, as a list box is.</summary>
    private sealed class Selector
    {
        private readonly IOneWayBindableValue<IReadOnlyList<string>> itemsValue;
        private readonly ITwoWayBindableValue<string?> selectedValue;

        internal Selector(
            IOneWayBindableValue<IReadOnlyList<string>> itemsValue,
            ITwoWayBindableValue<string?> selectedValue,
            bool refusesAnUnknownItem)
        {
            this.itemsValue = itemsValue;
            this.selectedValue = selectedValue;
            this.Selected = selectedValue.Value;

            itemsValue.PropertyChanged += (_, _) =>
            {
                if (this.SelectsAgainAtEachList)
                {
                    this.ClearAndSelectAgain();

                    return;
                }

                if (!this.Holds(this.Selected))
                {
                    this.Pick(null);
                }
            };

            selectedValue.PropertyChanged += (_, _) =>
            {
                string? selected = this.selectedValue.Value;

                if (refusesAnUnknownItem && !this.Holds(selected))
                {
                    this.Pick(null);
                }
                else
                {
                    this.Selected = selected;
                }
            };
        }

        /// <summary>
        ///     A new list makes this control clear its selection. Then the control
        ///     selects its item again where the new list holds it, as a selector of
        ///     Avalonia does.
        /// </summary>
        internal bool SelectsAgainAtEachList { get; init; }

        /// <summary>
        ///     The first write is the first item of the new list and not null, as for
        ///     a tab control, which always has a selection.
        /// </summary>
        internal bool SelectsTheFirstItemBetween { get; init; }

        /// <summary>Runs between the two writes of <see cref="SelectsAgainAtEachList" />.</summary>
        internal Action? BetweenTheTwoWrites { get; init; }

        /// <summary>
        ///     The control catches a throw of a write, as a binding engine does, and
        ///     keeps it in <see cref="ThrownByAWrite" />.
        /// </summary>
        internal bool CatchesAThrowOfAWrite { get; init; }

        internal string? Selected { get; private set; }

        internal InvalidOperationException? ThrownByAWrite { get; private set; }

        internal void Pick(string? item)
        {
            this.Selected = item;

            if (!this.CatchesAThrowOfAWrite)
            {
                this.selectedValue.Value = item;

                return;
            }

            try
            {
                this.selectedValue.Value = item;
            }
            catch (InvalidOperationException e)
            {
                this.ThrownByAWrite = e;
            }
        }

        private void ClearAndSelectAgain()
        {
            string? before = this.Selected;
            IReadOnlyList<string> items = this.itemsValue.Value;

            this.Pick(this.SelectsTheFirstItemBetween ? items[0] : null);
            this.BetweenTheTwoWrites?.Invoke();

            if (before != null && items.Contains(before))
            {
                this.Pick(before);
            }
        }

        private bool Holds(string? item) => item == null || this.itemsValue.Value.Contains(item);
    }

    // A comparer that throws at its first comparison with one value.
    private sealed class ThrowsOneTimeComparer : IEqualityComparer<string?>
    {
        private readonly string trigger;
        private bool threw;

        internal ThrowsOneTimeComparer(string trigger) => this.trigger = trigger;

        public bool Equals(string? x, string? y)
        {
            if (!this.threw && (x == this.trigger || y == this.trigger))
            {
                this.threw = true;

                throw new InvalidOperationException("The comparer threw.");
            }

            return string.Equals(a: x, b: y, comparisonType: StringComparison.Ordinal);
        }

        public int GetHashCode(string? obj) => obj == null ? 0 : StringComparer.Ordinal.GetHashCode(obj);
    }

    /// <summary>
    ///     A synchronization context that keeps each item until the test runs it, as
    ///     a dispatcher keeps it until its thread is free.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class QueueingContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> items = new();

        // The number of the next posts that throw.
        private int refusedPosts;

        /// <summary>Gets the number of items that did not run.</summary>
        public int Count => this.items.Count;

        /// <summary>
        ///     Makes the next posts throw, as a WinForms control does after its handle
        ///     is gone. The posts after them go into the queue again.
        /// </summary>
        public void RefuseNextPosts(int count) => this.refusedPosts = count;

        /// <inheritdoc />
        public override void Post(SendOrPostCallback d, object? state)
        {
            if (this.refusedPosts > 0)
            {
                this.refusedPosts--;

                throw new InvalidOperationException("post");
            }

            this.items.Enqueue((d, state));
        }

        /// <inheritdoc />
        public override void Send(SendOrPostCallback d, object? state) =>
            throw new NotSupportedException("The scheduler must post and never send.");

        /// <summary>Runs the first item.</summary>
        public void RunNext()
        {
            (SendOrPostCallback callback, object? state) = this.items.Dequeue();
            callback(state);
        }

        /// <summary>
        ///     Runs each item, and also an item that an item adds. Gives the number of
        ///     items that ran.
        /// </summary>
        public int RunAll()
        {
            int ran = 0;

            while (this.items.Count > 0)
            {
                this.RunNext();
                ran++;
            }

            return ran;
        }
    }

    /// <summary>
    ///     A synchronization context that throws from Post, as a WinForms control does
    ///     after its handle is gone.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class ThrowingContext : SynchronizationContext
    {
        /// <inheritdoc />
        public override void Post(SendOrPostCallback d, object? state) =>
            throw new InvalidOperationException("post");

        /// <inheritdoc />
        public override void Send(SendOrPostCallback d, object? state) =>
            throw new NotSupportedException("The scheduler must post and never send.");
    }
}
