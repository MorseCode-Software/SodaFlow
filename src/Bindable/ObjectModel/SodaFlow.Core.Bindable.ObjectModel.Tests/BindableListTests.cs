using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using L = SodaFlow.Bindable.ObjectModel.Tests.TestReactiveList<string>;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Tests what a list control gets from a bindable list: one event for each
///     operation, in one job for each transaction or more, on the binding thread.
/// </summary>
public sealed class BindableListTests
{
    // The transaction that builds the list gives its first content, with each change of that
    // transaction. Thus, that change raises no event.
    [Test]
    public async Task TheFirstContentIsTheItemsAtTheCloseOfTheBuildingTransaction()
    {
        QueueingScheduler scheduler = new();
        L rowsList = new("a");

        using IBindableList<string> rows = Transaction.Run(() =>
        {
            IBindableList<string> built = rowsList.List.ToBindableListImpl(scheduler);
            rowsList.Send(L.Insert(index: 1, item: "b"));

            return built;
        });

        using ListMirror<string> mirror = new(rows);
        scheduler.RunAll();

        await Assert.That(rows).IsEquivalentTo(expected: ["a", "b"], ordering: CollectionOrdering.Matching);
        await Assert.That(mirror.Log).IsEmpty();
    }

    // BindingScheduler.Immediate raises the events after the transaction releases the lock and
    // before Send returns.
    [Test]
    public async Task EachOperationRaisesItsEventRightAfterTheSendWithTheImmediateScheduler()
    {
        L rowsList = new("a", "b", "c");
        using IBindableList<string> rows = rowsList.List.ToBindableListImpl(BindingScheduler.Immediate);
        using ListMirror<string> mirror = new(rows);

        rowsList.Send(L.Insert(index: 3, item: "d"));
        IReadOnlyList<string> afterTheInsert = mirror.TakeLog();
        rowsList.Send(L.Move(oldIndex: 0, index: 2, item: "a"));
        IReadOnlyList<string> afterTheMove = mirror.TakeLog();
        rowsList.Send(L.Remove(index: 0, item: "b"));
        IReadOnlyList<string> afterTheRemoval = mirror.TakeLog();
        rowsList.Send(L.Replace(index: 0, oldItem: "c", item: "e"));
        IReadOnlyList<string> afterTheReplacement = mirror.TakeLog();

        await Assert.That(afterTheInsert)
            .IsEquivalentTo(expected: ["Add 3 d", "Count", "Item[]"], ordering: CollectionOrdering.Matching);

        await Assert.That(afterTheMove)
            .IsEquivalentTo(expected: ["Move 0 2 a", "Item[]"], ordering: CollectionOrdering.Matching);

        await Assert.That(afterTheRemoval)
            .IsEquivalentTo(expected: ["Remove 0 b", "Count", "Item[]"], ordering: CollectionOrdering.Matching);

        await Assert.That(afterTheReplacement)
            .IsEquivalentTo(expected: ["Replace 0 c e", "Item[]"], ordering: CollectionOrdering.Matching);

        await Assert.That(rows).IsEquivalentTo(expected: ["e", "a", "d"], ordering: CollectionOrdering.Matching);
        await Assert.That(mirror.Disagreements).IsEqualTo(0);
        await Assert.That(mirror.IncorrectEvents).IsEqualTo(0);
    }

    // The list applies each operation before its event, as ObservableCollection does. Thus, a handler
    // that reads the list sees the state of that event.
    [Test]
    public async Task AHandlerReadsTheStateOfItsEvent()
    {
        L rowsList = new("a");
        using IBindableList<string> rows = rowsList.List.ToBindableListImpl(BindingScheduler.Immediate);
        List<int> counts = [];

        // ReSharper disable once AccessToDisposedClosure - The handler runs only in the send, before the dispose.
        rows.CollectionChanged += (_, _) => counts.Add(rows.Count);

        rowsList.Send(
            L.Insert(index: 0, item: "b"),
            L.Insert(index: 0, item: "c"),
            L.Remove(index: 2, item: "a"));

        await Assert.That(counts).IsEquivalentTo(expected: [2, 3, 2], ordering: CollectionOrdering.Matching);
    }

    // A job raises each operation up to the limit. Above it, the job applies them with no event and
    // raises one reset. The operations of two transactions in one job count together.
    [Test]
    [Arguments(1, 256)]
    [Arguments(1, 257)]
    [Arguments(2, 128)]
    [Arguments(2, 129)]
    public async Task AJobAboveTheLimitRaisesOneReset(int transactions, int operationsOfEach)
    {
        QueueingScheduler scheduler = new();
        L rowsList = new();
        using IBindableList<string> rows = rowsList.List.ToBindableListImpl(scheduler);
        using ListMirror<string> mirror = new(rows);
        int added = 0;

        for (int transaction = 0; transaction < transactions; transaction++)
        {
            rowsList.Send([.. Enumerable.Range(start: 0, count: operationsOfEach).Select(_ => Add())]);
        }

        int jobs = scheduler.RunAll();
        IReadOnlyList<string> log = mirror.Log;
        bool aboveTheLimit = transactions * operationsOfEach > BindableCoreExtensionMethods.MaxOperationsOfAJob;

        await Assert.That(jobs).IsEqualTo(1);
        await Assert.That(log.Count(static entry => entry == "Reset")).IsEqualTo(aboveTheLimit ? 1 : 0);

        await Assert.That(log.Count(static entry => entry.StartsWith(value: "Add", comparisonType: StringComparison.Ordinal)))
            .IsEqualTo(aboveTheLimit ? 0 : transactions * operationsOfEach);

        await Assert.That(log.Skip(log.Count - 2))
            .IsEquivalentTo(expected: ["Count", "Item[]"], ordering: CollectionOrdering.Matching);

        await Assert.That(rows.Count).IsEqualTo(transactions * operationsOfEach);
        await Assert.That(mirror.Disagreements).IsEqualTo(0);

        return;

        ListOperation<string> Add() => L.Insert(index: 0, item: "item " + added++);
    }

    [Test]
    public async Task AResetOfTheListRaisesOneReset()
    {
        L rowsList = new("a", "b");
        using IBindableList<string> rows = rowsList.List.ToBindableListImpl(BindingScheduler.Immediate);
        using ListMirror<string> mirror = new(rows);

        rowsList.SendReset("c", "d", "e");

        await Assert.That(mirror.Log)
            .IsEquivalentTo(expected: ["Reset", "Count", "Item[]"], ordering: CollectionOrdering.Matching);

        await Assert.That(rows).IsEquivalentTo(expected: ["c", "d", "e"], ordering: CollectionOrdering.Matching);
    }

    // The change of a transaction that fails stays out of the list. The posted refresh runs, as the
    // schedulers promise, and applies only the committed change after it.
    [Test]
    public async Task AFailedTransactionRaisesNothing()
    {
        QueueingScheduler scheduler = new();
        L rowsList = new("a");
        using IBindableList<string> rows = rowsList.List.ToBindableListImpl(scheduler);
        using ListMirror<string> mirror = new(rows);
        Exception? thrown = null;

        // This listener runs after the listener of the list, thus the list has the change when the
        // transaction fails.
        IListener throwsListener =
            rowsList.ListChangesStream.Listen(static _ => throw new InvalidOperationException("fails"));

        try
        {
            rowsList.Send(L.Insert(index: 0, item: "x"));
        }
        catch (InvalidOperationException e)
        {
            thrown = e;
        }
        finally
        {
            throwsListener.Dispose();
        }

        rowsList.Send(L.Insert(index: 1, item: "b"));
        scheduler.RunAll();

        await Assert.That(thrown).IsNotNull();

        await Assert.That(mirror.Log)
            .IsEquivalentTo(expected: ["Add 1 b", "Count", "Item[]"], ordering: CollectionOrdering.Matching);

        await Assert.That(rows).IsEquivalentTo(expected: ["a", "b"], ordering: CollectionOrdering.Matching);
    }

    // The list posts only when no refresh of it is in the queue. Thus, one job applies the changes of
    // each transaction that committed before it, in sequence, and raises the properties one time.
    [Test]
    public async Task OneJobAppliesEachTransactionThatCommittedBeforeIt()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        L rowsList = new("a");
        using IBindableList<string> rows = rowsList.List.ToBindableListImpl(scheduler);
        using ListMirror<string> mirror = new(rows);

        rowsList.Send(L.Insert(index: 1, item: "b"));
        rowsList.Send(L.Move(oldIndex: 1, index: 0, item: "b"));
        int items = context.Count;
        context.RunAll();

        await Assert.That(items).IsEqualTo(1);

        await Assert.That(mirror.Log)
            .IsEquivalentTo(
                expected: ["Add 1 b", "Move 1 0 b", "Count", "Item[]"],
                ordering: CollectionOrdering.Matching);
    }

    // A scheduler can run the refresh on a different thread while the transaction propagates. The job
    // then waits for that transaction, and applies its change in full after the commit.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AJobWaitsForATransactionThatIsOpenOnADifferentThread(bool fails)
    {
        ThreadPerActionScheduler scheduler = new();
        L rowsList = new("a");
        IBindableList<string> rows = rowsList.List.ToBindableListImpl(scheduler);
        ListMirror<string> mirror = new(rows);
        bool finishedWhileTheTransactionWasOpen = false;

        // This listener runs after the listener of the list. The list posted, and the thread runs
        // the job while this transaction is open.
        IListener waitsListener = rowsList.ListChangesStream.Listen(_ =>
        {
            scheduler.AnActionStarted.Wait();
            finishedWhileTheTransactionWasOpen = scheduler.AnActionFinished.Wait(TimeSpan.FromMilliseconds(300));

            if (fails)
            {
                throw new InvalidOperationException("fails");
            }
        });

        try
        {
            rowsList.Send(L.Insert(index: 1, item: "b"), L.Insert(index: 2, item: "c"));
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            waitsListener.Dispose();
        }

        scheduler.Join();

        await Assert.That(finishedWhileTheTransactionWasOpen).IsFalse();

        string[] expectedLog = fails ? [] : ["Add 1 b", "Add 2 c", "Count", "Item[]"];
        await Assert.That(mirror.Log).IsEquivalentTo(expected: expectedLog, ordering: CollectionOrdering.Matching);

        rowsList.Send(L.Insert(index: 0, item: "d"));
        scheduler.Join();

        string[] expectedRows = fails ? ["d", "a"] : ["d", "a", "b", "c"];
        await Assert.That(rows).IsEquivalentTo(expected: expectedRows, ordering: CollectionOrdering.Matching);

        await Assert.That(mirror.Disagreements).IsEqualTo(0);
        mirror.Dispose();
        rows.Dispose();
    }

    // A nested message loop can run a job in the transaction of a newer change, on the same thread.
    // The job applies each change that committed, and posts again after that transaction.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AJobInTheTransactionOfANewerChangePostsAgainAfterIt(bool fails)
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        L rowsList = new("a");
        using IBindableList<string> rows = rowsList.List.ToBindableListImpl(scheduler);
        using ListMirror<string> mirror = new(rows);

        rowsList.Send(L.Insert(index: 1, item: "b"));
        int ranInside = 0;

        // This listener runs after the listener of the list, thus the newer change is the change of
        // the open transaction.
        IReadOnlyList<string> insideTheTransaction = [];

        IListener pumpListener = rowsList.ListChangesStream.Listen(_ =>
        {
            ranInside += context.RunAll();

            // ReSharper disable once AccessToDisposedClosure - The finally block stops the listener before the
            // dispose.
            insideTheTransaction = mirror.TakeLog();

            if (fails)
            {
                throw new InvalidOperationException("fails");
            }
        });

        try
        {
            rowsList.Send(L.Insert(index: 0, item: "c"));
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            pumpListener.Dispose();
        }

        context.RunAll();
        List<string> content = [.. rows];

        await Assert.That(ranInside).IsEqualTo(1);

        await Assert.That(insideTheTransaction)
            .IsEquivalentTo(expected: ["Add 1 b", "Count", "Item[]"], ordering: CollectionOrdering.Matching);

        string[] expectedLog = fails ? [] : ["Add 0 c", "Count", "Item[]"];
        string[] expectedRows = fails ? ["a", "b"] : ["c", "a", "b"];
        await Assert.That(mirror.Log).IsEquivalentTo(expected: expectedLog, ordering: CollectionOrdering.Matching);
        await Assert.That(content).IsEquivalentTo(expected: expectedRows, ordering: CollectionOrdering.Matching);
    }

    // Each read checks the thread, as Value does.
    [Test]
    public async Task AReadOnADifferentThreadThrows()
    {
        SynchronizationContextBindingScheduler scheduler = new(new QueueingContext());
        L rowsList = new("a");
        using IBindableList<string> rows = rowsList.List.ToBindableListImpl(scheduler);
        Exception? thrown = null;

        Thread reader = new(() =>
        {
            try
            {
                // ReSharper disable once AccessToDisposedClosure - The thread ends at Join, before the dispose.
                _ = rows.Count;
            }
            catch (InvalidOperationException e)
            {
                thrown = e;
            }
        });

        reader.Start();
        reader.Join();
        int countOnTheBindingThread = rows.Count;

        await Assert.That(thrown).IsNotNull();
        await Assert.That(countOnTheBindingThread).IsEqualTo(1);
    }

    // After Dispose, the list raises nothing, and a job in the queue does nothing. The list keeps its
    // content for a control that reads it while it unbinds. The source stays.
    [Test]
    public async Task DisposeStopsTheEventsAndKeepsTheContent()
    {
        QueueingScheduler scheduler = new();
        L rowsList = new("a");
        IBindableList<string> rows = rowsList.List.ToBindableListImpl(scheduler);
        int notifications = 0;
        rows.CollectionChanged += (_, _) => notifications++;
        rows.PropertyChanged += (_, _) => notifications++;

        rowsList.Send(L.Insert(index: 1, item: "b"));
        scheduler.RunAll();
        int beforeTheDisposal = notifications;

        rowsList.Send(L.Insert(index: 2, item: "c"));
        rows.Dispose();
        scheduler.RunAll();
        rowsList.Send(L.Insert(index: 3, item: "d"));
        int jobsAfterTheDisposal = scheduler.RunAll();

        await Assert.That(beforeTheDisposal).IsEqualTo(3);
        await Assert.That(notifications).IsEqualTo(beforeTheDisposal);
        await Assert.That(jobsAfterTheDisposal).IsEqualTo(0);
        await Assert.That(rows).IsEquivalentTo(expected: ["a", "b"], ordering: CollectionOrdering.Matching);

        await Assert.That(rowsList.ItemsCell.Sample())
            .IsEquivalentTo(expected: ["a", "b", "c", "d"], ordering: CollectionOrdering.Matching);
    }

    // A dispose in a handler stops the rest of the job.
    [Test]
    public async Task ADisposeInAHandlerStopsTheRestOfTheJob()
    {
        L rowsList = new();
        IBindableList<string> rows = rowsList.List.ToBindableListImpl(BindingScheduler.Immediate);
        int notifications = 0;

        rows.CollectionChanged += (_, _) =>
        {
            notifications++;
            rows.Dispose();
        };

        rows.PropertyChanged += (_, _) => notifications++;

        rowsList.Send(L.Insert(index: 0, item: "a"), L.Insert(index: 1, item: "b"));

        await Assert.That(notifications).IsEqualTo(1);
        await Assert.That(rows).IsEquivalentTo(expected: ["a"], ordering: CollectionOrdering.Matching);
    }

    // The list is a read-only IList, thus WPF, Avalonia, and WinUI read it by index and do not copy it.
    [Test]
    public async Task TheListIsAReadOnlyIList()
    {
        L rowsList = new("a", "b");
        using IBindableList<string> rows = rowsList.List.ToBindableListImpl(BindingScheduler.Immediate);
        IList list = (IList)rows;
        string[] copy = new string[3];
        list.CopyTo(array: copy, index: 1);

        await Assert.That(list.IsReadOnly).IsTrue();
        await Assert.That(list.IsFixedSize).IsTrue();
        await Assert.That(list.Count).IsEqualTo(2);
        await Assert.That(list[1]).IsEqualTo("b");
        await Assert.That(list.Contains("b")).IsTrue();
        await Assert.That(list.Contains(1)).IsFalse();
        await Assert.That(list.IndexOf("b")).IsEqualTo(1);
        await Assert.That(list.IndexOf("c")).IsEqualTo(-1);
        await Assert.That(copy).IsEquivalentTo(expected: [null, "a", "b"], ordering: CollectionOrdering.Matching);
        await Assert.That(() => list.Add("c")).ThrowsExactly<NotSupportedException>();
        await Assert.That(() => list.Insert(index: 0, value: "c")).ThrowsExactly<NotSupportedException>();
        await Assert.That(() => list.Remove("a")).ThrowsExactly<NotSupportedException>();
        await Assert.That(() => list.RemoveAt(0)).ThrowsExactly<NotSupportedException>();
        await Assert.That(list.Clear).ThrowsExactly<NotSupportedException>();
        await Assert.That(() => list[0] = "c").ThrowsExactly<NotSupportedException>();
        await Assert.That(rows).IsEquivalentTo(expected: ["a", "b"], ordering: CollectionOrdering.Matching);
    }

    // The interface has no Cell member, thus a list of a type is a list of each base of that type.
    [Test]
    public async Task TheListIsCovariant()
    {
        L rowsList = new("a");
        using IBindableList<string> rows = rowsList.List.ToBindableListImpl(BindingScheduler.Immediate);
        IBindableList<object> objects = rows;

        await Assert.That(objects[0]).IsEqualTo("a");
    }

    // A building transaction that fails publishes no first content. The list then samples the cell
    // and clears the changes that the sample holds, in one transaction. Thus, it applies no change two
    // times.
    [Test]
    public async Task AListFromAFailedTransactionAppliesEachChangeOneTime()
    {
        QueueingScheduler scheduler = new();
        L rowsList = new("a");
        IBindableList<string>? built = null;

        try
        {
            Transaction.RunVoid(() =>
            {
                built = rowsList.List.ToBindableListImpl(scheduler);

                throw new InvalidOperationException("fails");
            });
        }
        catch (InvalidOperationException)
        {
        }

        // ReSharper disable once NullableWarningSuppressionIsUsed - The transaction set it before it threw.
        using IBindableList<string> rows = built!;
        rowsList.Send(L.Insert(index: 0, item: "b"));
        scheduler.RunAll();
        List<string> first = [.. rows];
        using ListMirror<string> mirror = new(rows);
        rowsList.Send(L.Insert(index: 2, item: "c"));
        scheduler.RunAll();

        await Assert.That(first).IsEquivalentTo(expected: ["b", "a"], ordering: CollectionOrdering.Matching);

        await Assert.That(mirror.Log)
            .IsEquivalentTo(expected: ["Add 2 c", "Count", "Item[]"], ordering: CollectionOrdering.Matching);

        await Assert.That(rows).IsEquivalentTo(expected: ["b", "a", "c"], ordering: CollectionOrdering.Matching);
    }
}
