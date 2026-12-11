using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     The links and unlinks that wait on one scheduler go in one batch. The first
///     one posts the batch, and one transaction runs all of them.
/// </summary>
public sealed class BindableLinkBatchTests
{
    /// <summary>
    ///     Three changes of the handlers give one post. An attach and a detach of one
    ///     value in that batch leave it unlinked, and raise nothing. The value of the
    ///     batch that keeps its handler links.
    /// </summary>
    [Test]
    public async Task AnAttachAndADetachInOneBatchLeaveTheValueUnlinkedAndRaiseNothing()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        using IOneWayBindableValue<int> detached = c.ToOneWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<int> kept = c.ToOneWayImpl(scheduler: scheduler);
        int detachedRaised = 0;
        int keptRaised = 0;
        PropertyChangedEventHandler handler = (_, _) => detachedRaised++;

        detached.PropertyChanged += handler;
        kept.PropertyChanged += (_, _) => keptRaised++;
        detached.PropertyChanged -= handler;

        await Assert.That(scheduler.Count).IsEqualTo(1).Because("the first change posts the batch");
        await Assert.That(scheduler.RunAll()).IsEqualTo(1);

        c.Send(3);

        await Assert.That(scheduler.RunAll()).IsEqualTo(1).Because("only the kept value refreshes");
        await Assert.That(detachedRaised).IsEqualTo(0);
        await Assert.That(keptRaised).IsEqualTo(1);
        await Assert.That(detached.Value).IsEqualTo(3).Because("with no handler, a read samples the cell");
        await Assert.That(kept.Value).IsEqualTo(3);
    }

    /// <summary>
    ///     A handler of the first value disposes the second. The batch linked both,
    ///     and raises the event of the first after its transaction. The disposal
    ///     removes the link of the second, thus an update reaches only the first.
    /// </summary>
    [Test]
    public async Task ADisposeDuringABatchLeavesNothingLinked()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        using IOneWayBindableValue<int> first = c.ToOneWayImpl(scheduler: scheduler);
        IOneWayBindableValue<int> second = c.ToOneWayImpl(scheduler: scheduler);
        int firstRaised = 0;
        int secondRaised = 0;

        await Assert.That(first.Value).IsEqualTo(0);

        first.PropertyChanged += (_, _) =>
        {
            firstRaised++;
            second.Dispose();
        };

        second.PropertyChanged += (_, _) => secondRaised++;

        // The batch then gives a sample that differs from the read, and raises the event of the
        // first value.
        c.Send(1);

        await Assert.That(scheduler.RunAll()).IsEqualTo(1);
        await Assert.That(firstRaised).IsEqualTo(1);

        c.Send(2);

        await Assert.That(scheduler.RunAll()).IsEqualTo(1).Because("only the first value refreshes");
        await Assert.That(firstRaised).IsEqualTo(2);
        await Assert.That(secondRaised).IsEqualTo(0);
    }

    /// <summary>
    ///     A disposal while the link waits in the batch. The batch then does nothing
    ///     for that value, and links the others.
    /// </summary>
    [Test]
    public async Task ADisposeWhileTheLinkWaitsInTheBatchLeavesNothingLinked()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        using IOneWayBindableValue<int> kept = c.ToOneWayImpl(scheduler: scheduler);
        IOneWayBindableValue<int> disposed = c.ToOneWayImpl(scheduler: scheduler);
        int keptRaised = 0;
        int disposedRaised = 0;

        kept.PropertyChanged += (_, _) => keptRaised++;
        disposed.PropertyChanged += (_, _) => disposedRaised++;
        disposed.Dispose();

        await Assert.That(scheduler.RunAll()).IsEqualTo(1);

        c.Send(2);

        await Assert.That(scheduler.RunAll()).IsEqualTo(1).Because("only the kept value refreshes");
        await Assert.That(keptRaised).IsEqualTo(1);
        await Assert.That(disposedRaised).IsEqualTo(0);
    }

    /// <summary>
    ///     The batch waits for the lock. A link that comes then joins the batch, and
    ///     posts nothing. After the release, the batch links each value one time, and
    ///     raises the event of each value whose sample differs from the value that it
    ///     gave.
    /// </summary>
    [Test]
    public async Task ALinkWhileTheBatchWaitsForTheLockJoinsItAndEachValueLinksOnce()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        using IOneWayBindableValue<int> read = c.ToOneWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<int> alsoRead = c.ToOneWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<int> joined = c.Map(static value => value * 10).ToOneWayImpl(scheduler: scheduler);
        int readRaised = 0;
        int alsoReadRaised = 0;
        int joinedRaised = 0;

        await Assert.That(read.Value).IsEqualTo(0);
        await Assert.That(alsoRead.Value).IsEqualTo(0);

        read.PropertyChanged += (_, _) => readRaised++;
        alsoRead.PropertyChanged += (_, _) => alsoReadRaised++;

        using (BindableLinkWaitTests.LockHolder holder = BindableLinkWaitTests.LockHolder.Start(() => c.Send(5)))
        {
            Thread batch = BindableLinkWaitTests.RunOnAThreadOfItsOwn(scheduler.Take());

            await Assert.That(BindableLinkWaitTests.WaitsForTheLock(batch)).IsTrue().Because("the batch waits for the lock");

            // This joins the batch that waits for the lock.
            joined.PropertyChanged += (_, _) => joinedRaised++;

            await Assert.That(scheduler.Count).IsEqualTo(0).Because("the link joins the batch that waits");
            await Assert.That(holder.Release()).IsTrue();
            await Assert.That(batch.Join(TimeSpan.FromSeconds(10))).IsTrue().Because("the batch runs after the release");
        }

        await Assert.That(scheduler.Count).IsEqualTo(0).Because("the batch took each link");
        await Assert.That(readRaised).IsEqualTo(1);
        await Assert.That(alsoReadRaised).IsEqualTo(1);
        await Assert.That(joinedRaised).IsEqualTo(1);
        await Assert.That(read.Value).IsEqualTo(5);
        await Assert.That(joined.Value).IsEqualTo(50);

        c.Send(6);
        _ = scheduler.RunAll();

        await Assert.That(readRaised).IsEqualTo(2).Because("each value is linked one time");
        await Assert.That(alsoReadRaised).IsEqualTo(2);
        await Assert.That(joinedRaised).IsEqualTo(2);
        await Assert.That(joined.Value).IsEqualTo(60);
    }

    /// <summary>
    ///     A batch of more links than the largest block of its list. The batch links
    ///     each value one time, and raises the events in the sequence of the adds.
    ///     A detach of all of them then unlinks each value.
    /// </summary>
    [Test]
    public async Task ABatchOfMoreLinksThanABlockLinksEachValueOnceInTheSequenceOfTheAdds()
    {
        const int count = 2500;
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        IOneWayBindableValue<int>[] values = new IOneWayBindableValue<int>[count];
        PropertyChangedEventHandler[] handlers = new PropertyChangedEventHandler[count];
        List<int> raised = [];

        for (int i = 0; i < count; i++)
        {
            int index = i;
            values[i] = c.ToOneWayImpl(scheduler: scheduler);
            handlers[i] = (_, _) => raised.Add(index);

            await Assert.That(values[i].Value).IsEqualTo(0);
        }

        try
        {
            for (int i = 0; i < count; i++)
            {
                values[i].PropertyChanged += handlers[i];
            }

            c.Send(1);

            await Assert.That(scheduler.RunAll()).IsEqualTo(1).Because("the first link posts the batch");
            await Assert.That(raised).IsEquivalentTo(expected: Enumerable.Range(start: 0, count: count), ordering: CollectionOrdering.Matching);

            raised.Clear();
            c.Send(2);
            _ = scheduler.RunAll();

            await Assert.That(raised.Count).IsEqualTo(count).Because("each value is linked one time");

            for (int i = 0; i < count; i++)
            {
                values[i].PropertyChanged -= handlers[i];
            }

            await Assert.That(scheduler.RunAll()).IsEqualTo(1);

            raised.Clear();
            c.Send(3);

            await Assert.That(scheduler.RunAll()).IsEqualTo(0).Because("no value is linked");
            await Assert.That(raised).IsEmpty();
        }
        finally
        {
            foreach (IOneWayBindableValue<int> value in values)
            {
                value.Dispose();
            }
        }
    }

    /// <summary>
    ///     The values of two schedulers go in two batches. Each scheduler gets one
    ///     post, and its batch links only its own values.
    /// </summary>
    [Test]
    public async Task ValuesOnTwoSchedulersGoInTheBatchOfTheirOwnScheduler()
    {
        QueueingScheduler first = new();
        QueueingScheduler second = new();
        CellSink<int> c = Cell.CreateSink(0);
        using IOneWayBindableValue<int> onFirst = c.ToOneWayImpl(scheduler: first);
        using IOneWayBindableValue<int> alsoOnFirst = c.ToOneWayImpl(scheduler: first);
        using IOneWayBindableValue<int> onSecond = c.ToOneWayImpl(scheduler: second);
        int onSecondRaised = 0;

        onFirst.PropertyChanged += static (_, _) => { };
        onSecond.PropertyChanged += (_, _) => onSecondRaised++;
        alsoOnFirst.PropertyChanged += static (_, _) => { };

        await Assert.That(first.Count).IsEqualTo(1);
        await Assert.That(second.Count).IsEqualTo(1);
        await Assert.That(first.RunAll()).IsEqualTo(1);

        c.Send(4);

        await Assert.That(first.RunAll()).IsEqualTo(2).Because("the two values of the first scheduler are linked");
        await Assert.That(second.Count).IsEqualTo(1).Because("the batch of the second scheduler did not run");
        await Assert.That(second.RunAll()).IsEqualTo(1);

        c.Send(5);

        await Assert.That(second.RunAll()).IsEqualTo(1);
        await Assert.That(onSecondRaised).IsEqualTo(2).Because("the link announced 4, and the refresh gave 5");
        await Assert.That(onSecond.Value).IsEqualTo(5);
    }

    /// <summary>
    ///     A throw fails the transaction of the batch. Each link then runs in a
    ///     transaction of its own, thus each value links. The throw comes out of the
    ///     batch. A start hook that throws one time causes the throw here.
    /// </summary>
    [Test]
    public async Task AThrowInTheTransactionOfABatchLinksEachValueAloneAndComesOut()
    {
        QueueingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);
        using IOneWayBindableValue<int> first = c.ToOneWayImpl(scheduler: scheduler);
        using IOneWayBindableValue<int> second = c.ToOneWayImpl(scheduler: scheduler);
        int firstRaised = 0;
        int secondRaised = 0;
        bool thrown = false;

        first.PropertyChanged += (_, _) => firstRaised++;
        second.PropertyChanged += (_, _) => secondRaised++;
        c.Send(1);

        using (Transaction.OnStart(() =>
               {
                   if (thrown)
                   {
                       return;
                   }

                   thrown = true;

                   throw new InvalidOperationException("the start hook fails");
               }))
        {
            await Assert.That(scheduler.RunAll).Throws<InvalidOperationException>();
        }

        await Assert.That(firstRaised).IsEqualTo(1).Because("the link of the value alone announced 1");
        await Assert.That(secondRaised).IsEqualTo(1);

        c.Send(2);

        await Assert.That(scheduler.RunAll()).IsEqualTo(2).Because("each value is linked");
        await Assert.That(firstRaised).IsEqualTo(2);
        await Assert.That(secondRaised).IsEqualTo(2);
    }
}
