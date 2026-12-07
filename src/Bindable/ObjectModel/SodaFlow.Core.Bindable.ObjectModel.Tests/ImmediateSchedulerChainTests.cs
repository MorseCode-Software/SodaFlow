using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Tests a chain of notifications on BindingScheduler.Immediate, where each
///     handler sends the value that causes the next notification. A chain of 32
///     ran before, and a chain of 33 threw DeferredChainLimitException.
/// </summary>
public sealed class ImmediateSchedulerChainTests
{
    [Test]
    [Arguments(33)]
    [Arguments(1000)]
    public async Task AChainOfOneWayNotificationsRunsToItsEnd(int hops)
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(0);
        int notifications = 0;

        using IOneWayBindableValue<int> b = sourceCellSink.ToOneWayImpl(scheduler: BindingScheduler.Immediate);

        using IDisposable _ =
            b.ListenForValueChanges(value =>
            {
                notifications++;

                if (value < hops)
                {
                    sourceCellSink.Send(value + 1);
                }
            });

        await Assert.That(() => sourceCellSink.Send(1)).ThrowsNothing();
        await Assert.That(b.Value).IsEqualTo(hops);
        await Assert.That(notifications).IsEqualTo(hops);
    }

    [Test]
    [Arguments(33)]
    [Arguments(1000)]
    public async Task AChainOfTwoWayWritesRunsToItsEnd(int hops)
    {
        CellSink<int> valueCellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = valueCellSink.ToTwoWayImpl(scheduler: BindingScheduler.Immediate);

        using IDisposable _ =
            b.ListenForValueChanges(value =>
            {
                if (value < hops)
                {
                    // ReSharper disable once AccessToDisposedClosure - The setter below runs this first.
                    b.Value = value + 1;
                }
            });

        // ReSharper disable once AccessToDisposedClosure - The assertion runs the setter before the disposal.
        await Assert.That(() => b.Value = 1).ThrowsNothing();
        await Assert.That(valueCellSink.Sample()).IsEqualTo(hops);
    }

    [Test]
    [Arguments(33)]
    [Arguments(1000)]
    public async Task AChainOfCommandsRunsToItsEnd(int hops)
    {
        StreamSink<int> firingsStreamSink = Stream.CreateSink<int>();

        using IBindableAction<int> action =
            firingsStreamSink.ToBindableActionImpl(isEnabledCell: null, scheduler: BindingScheduler.Immediate);

        using IOneWayBindableValue<int> last =
            firingsStreamSink.Hold(0).ToOneWayImpl(scheduler: BindingScheduler.Immediate);

        using IDisposable _ =
            last.ListenForValueChanges(value =>
            {
                if (value < hops)
                {
                    // ReSharper disable once AccessToDisposedClosure - Execute below runs this first.
                    action.Execute(value + 1);
                }
            });

        // ReSharper disable once AccessToDisposedClosure - The assertion runs Execute before the disposal.
        await Assert.That(() => action.Execute(1)).ThrowsNothing();
        await Assert.That(last.Value).IsEqualTo(hops);
    }

    // The notification of a send in a handler comes after that handler returns, as on a
    // dispatcher. Before, it came in the send.
    [Test]
    public async Task TheNotificationOfASendInAHandlerComesAfterThatHandler()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(0);
        List<string> log = [];

        using IOneWayBindableValue<int> b = sourceCellSink.ToOneWayImpl(scheduler: BindingScheduler.Immediate);

        using IDisposable _ =
            b.ListenForValueChanges(value =>
            {
                log.Add("start " + value);

                if (value == 1)
                {
                    sourceCellSink.Send(2);
                    log.Add("sent 2");
                }

                log.Add("end " + value);
            });

        sourceCellSink.Send(1);

        await Assert.That(log)
            .IsEquivalentTo(
                expected: ["start 1", "sent 2", "end 1", "start 2", "end 2"],
                ordering: CollectionOrdering.Matching);
    }

    // A post from an action waits for the end of that action. A throw from one of the posts stops
    // no post after it, and it comes out of the first post, after each post ran. The next post
    // then runs immediately, thus the queue is empty.
    [Test]
    public async Task AThrowFromAPostInTheQueueStopsNoPostAfterIt()
    {
        List<string> log = [];

        await Assert.That(() =>
                BindingScheduler.Immediate.Post(() =>
                {
                    BindingScheduler.Immediate.Post(static () => throw new InvalidOperationException("second"));
                    log.Add("first");
                    BindingScheduler.Immediate.Post(() => log.Add("third"));
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(log).IsEquivalentTo(expected: ["first", "third"], ordering: CollectionOrdering.Matching);

        bool ran = false;
        BindingScheduler.Immediate.Post(() => ran = true);

        await Assert.That(ran).IsTrue();
    }

    [Test]
    public async Task TwoThrowsFromPostsInTheQueueComeOutTogether()
    {
        AggregateException? thrown =
            await Assert.That(static () =>
                    BindingScheduler.Immediate.Post(static () =>
                    {
                        BindingScheduler.Immediate.Post(static () => throw new InvalidOperationException("second"));
                        BindingScheduler.Immediate.Post(static () => throw new InvalidOperationException("third"));
                    }))
                .ThrowsExactly<AggregateException>();

        await Assert.That(thrown?.InnerExceptions.Count).IsEqualTo(2);
    }
}
