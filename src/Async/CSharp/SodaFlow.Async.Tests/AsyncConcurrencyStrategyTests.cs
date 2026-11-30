using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

public sealed class AsyncConcurrencyStrategyTests
{
    [Test]
    public async Task Parallel_BothStartImmediatelyAndPublishInCompletionOrder()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener l = results.Listen(received.Add);

        AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        source.Send("a");
        source.Send("b");

        TestUtil.WaitUntil(() => op.HasStarted("a") && op.HasStarted("b"));

        // The pipeline admits and starts the two items before a release of one of them. This
        // shows that Parallel never waits.
        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => received.Count == 1);
        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => received.Count == 2);

        // This is the sequence of the ends, and not the sequence of the inputs.
        await Assert.That(received).IsEquivalentTo(expected: ["B", "A"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        l.Dispose();
    }

    [Test]
    public async Task Parallel_BothStartImmediatelyAndPublishInCompletionOrderWithFailures()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<object> received = [];
        IListener l = results.Listen(received.Add);
        IListener l2 = errors.Listen(received.Add);

        AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        source.Send("a");
        source.Send("b");
        source.Send("c");
        source.Send("d");

        TestUtil.WaitUntil(() => op.HasStarted("a") && op.HasStarted("b"));

        Exception b = new("D");
        Exception d = new("D");

        // The pipeline admits and starts the two items before a release of one of them. This
        // shows that Parallel never waits.
        op.Fail(input: "d", error: d);
        TestUtil.WaitUntil(() => received.Count == 1);
        op.Release(input: "c", result: "C");
        TestUtil.WaitUntil(() => received.Count == 2);
        op.Fail(input: "b", error: b);
        TestUtil.WaitUntil(() => received.Count == 3);
        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => received.Count == 4);

        // This is the sequence of the ends, and not the sequence of the inputs.
        await Assert.That(received)
            .IsEquivalentTo(expected: new object[] { d, "C", b, "A" }, ordering: CollectionOrdering.Matching);

        status.Dispose();
        l.Dispose();
        l2.Dispose();
    }

    [Test]
    public async Task Queue_SecondDoesNotStartUntilFirstCompletes()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener l = results.Listen(received.Add);

        AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Queue());

        source.Send("a");
        source.Send("b");

        TestUtil.WaitUntil(() => op.HasStarted("a"));
        await Assert.That(op.HasStarted("b")).IsFalse();

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => op.HasStarted("b"));
        op.Release(input: "b", result: "B");

        TestUtil.WaitUntil(() => received.Count == 2);
        await Assert.That(received).IsEquivalentTo(expected: ["A", "B"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        l.Dispose();
    }

    [Test]
    public async Task QueuePerGroup_DifferentGroupsRunConcurrentlyButSameGroupSerializes()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener l = results.Listen(received.Add);

        AsyncConcurrencyStrategyBase<string> strategy =
            AsyncConcurrencyStrategy.QueuePerGroup<string>().Create(static v => v.Split('-')[0]);

        AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: strategy);

        source.Send("g1-a");
        source.Send("g1-b");
        source.Send("g2-a");

        TestUtil.WaitUntil(() => op.HasStarted("g1-a") && op.HasStarted("g2-a"));
        await Assert.That(op.HasStarted("g1-b")).IsFalse();

        op.Release(input: "g1-a", result: "A1");
        TestUtil.WaitUntil(() => op.HasStarted("g1-b"));

        op.Release(input: "g1-b", result: "B1");
        op.Release(input: "g2-a", result: "A2");
        TestUtil.WaitUntil(() => received.Count == 3);

        await Assert.That(received).IsEquivalentTo(["A1", "B1", "A2"]);

        status.Dispose();
        l.Dispose();
    }

    [Test]
    public async Task QueuePerGroup_ACancellationStartsTheNextItemOfThatGroupAlone()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        StreamSink<IReadOnlyCollection<string>> cancelMatching = Stream.CreateSink<IReadOnlyCollection<string>>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener l = results.Listen(received.Add);

        AsyncConcurrencyStrategyBase<string> strategy =
            AsyncConcurrencyStrategy.QueuePerGroup<string>().Create(static v => v.Split('-')[0]);

        AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: strategy,
                cancelMatching: cancelMatching);

        source.Send("g1-a");
        source.Send("g1-b");
        source.Send("g2-a");

        TestUtil.WaitUntil(() => op.HasStarted("g1-a") && op.HasStarted("g2-a"));
        await Assert.That(op.HasStarted("g1-b")).IsFalse().Because("one item of a group runs at a time");

        // No operation ends here, thus OnCanceled is the one method that can start "g1-b".
        cancelMatching.Send(["g1-a"]);
        TestUtil.WaitUntil(() => op.HasStarted("g1-b"));

        op.Release(input: "g1-b", result: "B1");
        op.Release(input: "g2-a", result: "A2");
        TestUtil.WaitUntil(() => received.Count == 2);

        await Assert.That(received)
            .IsEquivalentTo(["B1", "A2"])
            .Because("a canceled item publishes nothing, and the group of it goes on");

        status.Dispose();
        l.Dispose();
    }

    // One cancel in many groups. Group 0 loses its running item and the item after it, thus its
    // third item starts. Group 1 loses an item that waits, and its running item stays, thus
    // nothing starts there. Each other group loses its running item, thus its second item starts.
    [Test]
    public async Task QueuePerGroup_ACancellationInManyGroupsStartsTheNextItemOfEachFreeGroup()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        StreamSink<IReadOnlyCollection<string>> cancelMatching = Stream.CreateSink<IReadOnlyCollection<string>>();
        ControlledOperation<string, string> op = new();

        AsyncConcurrencyStrategyBase<string> strategy =
            AsyncConcurrencyStrategy.QueuePerGroup<string>().Create(static v => v.Split('-')[0]);

        using AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: strategy,
                cancelMatching: cancelMatching);

        string[] groups = ["g0", "g1", "g2", "g3"];
        string[] suffixes = ["a", "b", "c"];

        // The items of the groups alternate in the queue: each first item, then each second
        // item, and then each third item.
        foreach (string suffix in suffixes)
        {
            foreach (string group in groups)
            {
                source.Send(group + "-" + suffix);
            }
        }

        TestUtil.WaitUntil(() => groups.All(g => op.HasStarted(g + "-a")));

        cancelMatching.Send(["g0-a", "g0-b", "g1-b", "g2-a", "g3-a"]);

        TestUtil.WaitUntil(() => op.HasStarted("g0-c") && op.HasStarted("g2-b") && op.HasStarted("g3-b"));

        await Assert.That(op.HasStarted("g0-b")).IsFalse().Because("a canceled item does not start");
        await Assert.That(op.HasStarted("g1-c")).IsFalse().Because("the running item of group 1 stays");

        await Assert.That(op.HasStarted("g2-c") || op.HasStarted("g3-c"))
            .IsFalse()
            .Because("one item starts in each free group");
    }

    // The engine gives the canceled items that wait to OnCanceled in one call. Each group of
    // them still runs an item, thus nothing starts. The call reads the group of each canceled
    // item one time, and of each running item at most one time. Before, each canceled item
    // walked the queue again. With 3 groups the strategy finds them with a linear search, and
    // with 12 through a dictionary.
    [Test]
    [Arguments(3)]
    [Arguments(12)]
    public async Task QueuePerGroup_ACancelOfTheWaitingItemOfEachGroupReadsEachGroupOnce(int groupCount)
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        StreamSink<IReadOnlyCollection<string>> cancelMatching = Stream.CreateSink<IReadOnlyCollection<string>>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        using IListener l = results.Listen(received.Add);
        StrongBox<int> groupReads = new(0);

        AsyncConcurrencyStrategyBase<string> strategy =
            AsyncConcurrencyStrategy.QueuePerGroup<string>()
                .Create(v =>
                {
                    Interlocked.Increment(ref groupReads.Value);
                    return v.Split('-')[0];
                });

        using AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: strategy,
                cancelMatching: cancelMatching);

        string[] groups = [..Enumerable.Range(start: 0, count: groupCount).Select(static g => "g" + g)];
        string[] suffixes = ["a", "b"];

        foreach (string suffix in suffixes)
        {
            foreach (string group in groups)
            {
                source.Send(group + "-" + suffix);
            }
        }

        TestUtil.WaitUntil(() => groups.All(g => op.HasStarted(g + "-a")));

        Volatile.Write(location: ref groupReads.Value, value: 0);
        cancelMatching.Send([..groups.Select(static g => g + "-b")]);
        int readsInTheCancel = Volatile.Read(ref groupReads.Value);

        await Assert.That(readsInTheCancel).IsLessThanOrEqualTo(groupCount * 2);

        foreach (string group in groups)
        {
            op.Release(input: group + "-a", result: group);
        }

        TestUtil.WaitUntil(() => received.Count == groupCount);

        await Assert.That(groups.Any(g => op.HasStarted(g + "-b")))
            .IsFalse()
            .Because("each item that waited was canceled");
    }

    [Test]
    public async Task SwitchLatest_SupersededRunIsNeverPublished()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener l = results.Listen(received.Add);

        AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.SwitchLatest());

        source.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));
        source.Send("b");
        TestUtil.WaitUntil(() => op.HasStarted("b"));

        op.Release(input: "a", result: "A");
        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => received.Count == 1);

        Thread.Sleep(100);
        await Assert.That(received).IsEquivalentTo(expected: ["B"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        l.Dispose();
    }

    [Test]
    public async Task SwitchLatest_LeavesNoItemQueued()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        StreamSink<Unit> cancelAll = Stream.CreateSink<Unit>();
        ControlledOperation<string, string> op = new();
        List<string> statuses = [];

        AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.SwitchLatest(),
                cancelAll: cancelAll);

        // Each value of the cell, and not a sample at one moment. OnCanceled must start a Queued
        // item at any instant. The Admit of this strategy promotes each item that it admits, thus
        // no value here holds such an item, and a cancellation starts nothing.
        // The closure below reads this cell and not `status`. A closure over `status` reads it after
        // the disposal at the end of this method.
        Cell<AsyncItemsSnapshot<string>> tracked = status.Items;

        IListener probe =
            Transaction.Run(() =>
                tracked.Listen(items =>
                {
                    lock (statuses)
                    {
                        statuses.AddRange(items.Select(static item => item.Value + ":" + item.Status));
                    }
                }));

        source.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        // A new send cancels "a" and starts "b" in the same transaction.
        source.Send("b");
        TestUtil.WaitUntil(() => op.HasStarted("b"));

        // A cancellation with one item in flight, which is the case that OnCanceled answers.
        cancelAll.Send(Unit.Value);
        TestUtil.WaitUntil(() => Transaction.Run(tracked.Sample).Count == 0);

        source.Send("c");
        TestUtil.WaitUntil(() => op.HasStarted("c"));
        op.Release(input: "c", result: "C");
        TestUtil.WaitUntil(() => Transaction.Run(tracked.Sample).Count == 0);

        List<string> seen;

        lock (statuses)
        {
            seen = [.. statuses];
        }

        List<string> queued =
            seen.FindAll(static s => s.EndsWith(value: ":Queued", comparisonType: StringComparison.Ordinal));

        await Assert.That(queued)
            .IsEmpty()
            .Because("SwitchLatest promotes each item at its admission, thus none waits");

        await Assert.That(seen)
            .Contains("b:Running")
            .Because("the probe reads the cell and would see a Queued item where one existed");

        probe.Dispose();
        status.Dispose();
    }

    // SwitchLatest cancels the run in flight for each new value, and records the new value as its
    // current run. The cancel is an effect out of the graph, and the record is state out of the
    // graph. A transaction that fails must leave the two as they were. Before, the run in flight
    // lost its token. Where its operation ignored the token, the strategy did not publish its
    // result, because the strategy held a value that the pipeline did not admit.
    [Test]
    public async Task SwitchLatest_ASendThatFails_KeepsTheRunInFlightAndPublishesItsResult()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener l = results.Listen(received.Add);

        AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.SwitchLatest());

        Cell<AsyncItemsSnapshot<string>> tracked = status.Items;

        source.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        IListener thrower = TestUtil.ThrowAfterThePipeline(source);

        await Assert.That(() => source.Send("b")).ThrowsExactly<InvalidOperationException>();

        thrower.Dispose();

        await Assert.That(op.IsCanceled("a")).IsFalse().Because("the transaction that replaced the run failed");
        await Assert.That(op.HasStarted("b")).IsFalse();

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => Transaction.Run(tracked.Sample).Count == 0);

        await Assert.That(received)
            .IsEquivalentTo(expected: ["A"], ordering: CollectionOrdering.Matching)
            .Because("the run in flight is still the current run of the strategy");

        status.Dispose();
        l.Dispose();
    }

    // The strategy must hold the run in flight as its current run after a send that fails, and
    // not the value of that send. Thus, the next send cancels the run in flight.
    [Test]
    public async Task SwitchLatest_AfterASendThatFails_TheNextSendReplacesTheRunInFlight()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener l = results.Listen(received.Add);

        AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.SwitchLatest());

        Cell<AsyncItemsSnapshot<string>> tracked = status.Items;

        source.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        IListener thrower = TestUtil.ThrowAfterThePipeline(source);

        await Assert.That(() => source.Send("b")).ThrowsExactly<InvalidOperationException>();

        thrower.Dispose();

        source.Send("c");
        TestUtil.WaitUntil(() => op.HasStarted("c"));
        TestUtil.WaitUntil(() => op.IsCanceled("a"));

        op.Release(input: "c", result: "C");
        TestUtil.WaitUntil(() => Transaction.Run(tracked.Sample).Count == 0);

        await Assert.That(received).IsEquivalentTo(expected: ["C"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        l.Dispose();
    }

    // A callback on the token of the run that a new value replaces can throw. Before, the cancel
    // ran in the Admit of the strategy, thus the throw failed the transaction of the new value.
    // The cancel now runs after the commit. There the throw has no caller, and it goes to
    // handleException.
    [Test]
    public async Task SwitchLatest_WhenACallbackOfTheReplacedRunThrows_AdmitsTheValueAndGivesTheThrowToHandleException()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        ConcurrentQueue<Exception> handled = new();
        InvalidOperationException fromCallback = new("The callback of the token throws.");

        AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: handled.Enqueue,
                operation: (input, resultFactory, token) =>
                {
                    if (input == "a")
                    {
                        // The registration lives as long as the token, which the pipeline owns.
                        _ = token.Register(() => throw fromCallback);
                    }

                    return op.Operation(input: input, resultFactory: resultFactory, token: token);
                },
                strategy: AsyncConcurrencyStrategy.SwitchLatest());

        source.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        source.Send("b");

        TestUtil.WaitUntil(() => op.HasStarted("b"));
        TestUtil.WaitUntil(() => handled.Count == 1);

        await Assert.That(op.IsCanceled("a")).IsTrue();

        // The strategy gives no token, thus the operation gets the token of the item. The throw
        // comes in one AggregateException, from the source of the item. Before, a linked source
        // wrapped it in a second one.
        Exception only = handled.Single();

        await Assert.That(only).IsTypeOf<AggregateException>();

        await Assert.That(((AggregateException)only).InnerExceptions.Single())
            .IsSameReferenceAs(fromCallback);

        status.Dispose();
    }

    // A custom strategy cancels through the same call as SwitchLatest. This one keeps no state: it
    // cancels each item that the pipeline tracks. A transaction that fails cancels nothing, and
    // the same strategy in a transaction that commits cancels as before.
    [Test]
    public async Task CustomStrategy_ACancelInAnAdmitWhoseTransactionFails_CancelsNothing()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: new ReplaceEachRunStrategy());

        source.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        IListener thrower = TestUtil.ThrowAfterThePipeline(source);

        await Assert.That(() => source.Send("b")).ThrowsExactly<InvalidOperationException>();

        thrower.Dispose();

        await Assert.That(op.IsCanceled("a")).IsFalse().Because("the transaction that asked for the cancel failed");
        await Assert.That(op.HasStarted("b")).IsFalse();

        source.Send("c");
        TestUtil.WaitUntil(() => op.HasStarted("c"));
        TestUtil.WaitUntil(() => op.IsCanceled("a"));

        status.Dispose();
    }

    // A strategy can cancel a value and start it in one call. The cancel waits for the commit,
    // thus the promotion does not find it. The start of the operation does, and the pipeline ends
    // the item and does not call the operation.
    [Test]
    public async Task CustomStrategy_AValueThatItCancelsAndStarts_RunsNoOperationAndEnds()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: new CancelAndStartStrategy());

        Cell<AsyncItemsSnapshot<string>> tracked = status.Items;

        Task<string> task = status.Execute("a");

        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(task.IsCanceled).IsTrue();
        await Assert.That(op.HasStarted("a")).IsFalse().Because("a canceled item runs no operation");
        await Assert.That(Transaction.Run(tracked.Sample)).IsEmpty();

        status.Dispose();
    }

    // The documentation tells a strategy to keep an item in its state. This assembly is not a friend
    // of SodaFlow.Core.Async, as the assembly of a user is not. The state type of the strategy below
    // names AsyncQueuedItem in its base clause and in a record. Thus, this file compiles only where
    // the item type is public.
    [Test]
    public async Task CustomStrategy_AStrategyThatKeepsAnItemInItsState_StartsItLater()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener l = results.Listen(received.Add);

        AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: new LatestWaitingStrategy());

        source.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        // b waits in the state, and c takes its place.
        source.Send("b");
        source.Send("c");

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => op.HasStarted("c"));
        op.Release(input: "c", result: "C");

        TestUtil.WaitUntil(() => received.Count == 2);
        await Assert.That(received).IsEquivalentTo(expected: ["A", "C"], ordering: CollectionOrdering.Matching);
        await Assert.That(op.HasStarted("b")).IsFalse().Because("c took the place of b before b started");

        status.Dispose();
        l.Dispose();
    }

    [Test]
    public async Task Parallel_Queue_SwitchLatest_EachReturnTheSameCachedInstanceEveryCall()
    {
        // The documentation gives these as strategies with no state that more than one call can
        // use. The wrapper keeps one instance of each strategy in a cache, and does not allocate a
        // new instance at each call.
        await Assert.That(AsyncConcurrencyStrategy.Parallel()).IsSameReferenceAs(AsyncConcurrencyStrategy.Parallel());
        await Assert.That(AsyncConcurrencyStrategy.Queue()).IsSameReferenceAs(AsyncConcurrencyStrategy.Queue());

        await Assert.That(AsyncConcurrencyStrategy.SwitchLatest())
            .IsSameReferenceAs(AsyncConcurrencyStrategy.SwitchLatest());
    }

    [Test]
    public async Task CustomStrategy_ViaUnitShorthandBase_Works()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<Unit> results = Stream.CreateSink<Unit>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        List<Unit> received = [];
        IListener l = results.Listen(received.Add);

        CountingStrategy strategy = new();

        AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: static (_, factory, _) => Task.FromResult(factory.FromValue(Unit.Value)),
                strategy: strategy);

        source.Send("a");
        source.Send("b");

        TestUtil.WaitUntil(() => received.Count == 2);

        int admissions =
            strategy.Calls.Count(static call =>
                call.StartsWith(value: "admit:", comparisonType: StringComparison.Ordinal));

        await Assert.That(admissions).IsEqualTo(2);

        status.Dispose();
        l.Dispose();
    }

    // A strategy returns its next state, and the pipeline gives that state to the next call. The
    // strategy here adds 1 for an admission, 10 for an end, and 100 for a cancellation.
    [Test]
    public async Task CustomStrategy_EachCallGetsTheStateThatTheCallBeforeItReturned()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        StreamSink<Unit> cancelAll = Stream.CreateSink<Unit>();
        ControlledOperation<string, string> op = new();
        CountingStrategy strategy = new();
        List<string> received = [];
        IListener l = results.Listen(received.Add);

        AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: strategy,
                cancelAll: cancelAll);

        Cell<AsyncItemsSnapshot<string>> tracked = status.Items;

        source.Send("a");
        source.Send("b");
        TestUtil.WaitUntil(() => op.HasStarted("a") && op.HasStarted("b"));

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => received.Count == 1);

        cancelAll.Send(Unit.Value);
        TestUtil.WaitUntil(() => Transaction.Run(tracked.Sample).Count == 0);

        source.Send("c");
        TestUtil.WaitUntil(() => op.HasStarted("c"));

        await Assert.That(strategy.Calls)
            .IsEquivalentTo(
                expected: ["admit:0", "admit:1", "completed:2", "canceled:12", "admit:112"],
                ordering: CollectionOrdering.Matching);

        status.Dispose();
        l.Dispose();
    }

    // The state of a strategy follows the transaction. A listener fails the transaction of the
    // second admission, thus the pipeline discards the state that the call returned, and the third
    // admission gets the state that the second one got.
    [Test]
    public async Task CustomStrategy_AnAdmitWhoseTransactionFails_LeavesTheStateAsItWas()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        CountingStrategy strategy = new();

        AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: strategy);

        source.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        IListener thrower = TestUtil.ThrowAfterThePipeline(source);

        await Assert.That(() => source.Send("b")).ThrowsExactly<InvalidOperationException>();

        thrower.Dispose();

        source.Send("c");
        TestUtil.WaitUntil(() => op.HasStarted("c"));

        await Assert.That(strategy.Calls)
            .IsEquivalentTo(expected: ["admit:0", "admit:1", "admit:1"], ordering: CollectionOrdering.Matching);

        status.Dispose();
    }

    // A listener on the results throws, thus the transaction that ends "a" fails, and the pipeline
    // ends "a" again in a new transaction. The second call gets the state that the first call
    // got, and the state that the second call returns is the one that stays.
    [Test]
    public async Task CustomStrategy_AnEndWhoseTransactionFails_GetsTheSameStateInItsSecondCall()
    {
        StreamSink<string> source = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        CountingStrategy strategy = new();
        List<Exception> failures = [];

        using IListener r =
            results.Listen(static _ => throw new InvalidOperationException("results listener"));

        using IListener e = errors.Listen(failures.Add);

        AsyncMapStatus<string> status =
            source.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: strategy);

        source.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => failures.Count == 1);

        source.Send("b");
        TestUtil.WaitUntil(() => op.HasStarted("b"));

        await Assert.That(strategy.Calls)
            .IsEquivalentTo(
                expected: ["admit:0", "completed:1", "completed:1", "admit:11"],
                ordering: CollectionOrdering.Matching);

        status.Dispose();
    }

    // The input depends on the result, thus the end of "a" and the admission of "ax" are in one
    // transaction. The second call of that transaction must get the state that the first call
    // returned, and not the state from the start of the transaction.
    [Test]
    public async Task CustomStrategy_TwoCallsInOneTransaction_TheSecondGetsTheStateOfTheFirst()
    {
        StreamSink<string> trigger = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        CountingStrategy strategy = new();

        Stream<string> input = trigger.OrElse(results.Filter(static r => r.Length < 2).Map(static r => r + "x"));

        AsyncMapStatus<string> status =
            input.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: strategy);

        trigger.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        op.Release(input: "a", result: "a");
        TestUtil.WaitUntil(() => op.HasStarted("ax"));

        await Assert.That(strategy.Calls)
            .IsEquivalentTo(expected: ["admit:0", "completed:1", "admit:11"], ordering: CollectionOrdering.Matching);

        status.Dispose();
    }

    // The two calls of one transaction, and then a listener fails that transaction. The pipeline
    // discards the state of the two calls together. The second end of "a" gets the state from
    // before the transaction, and the admission after it gets the state of that second end.
    [Test]
    public async Task CustomStrategy_TwoCallsInOneTransactionThatFails_PutsTheStateBackOneTime()
    {
        StreamSink<string> trigger = Stream.CreateSink<string>();
        StreamSink<string> results = Stream.CreateSink<string>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        CountingStrategy strategy = new();
        List<Exception> failures = [];

        using IListener r =
            results.Listen(static _ => throw new InvalidOperationException("results listener"));

        using IListener e = errors.Listen(failures.Add);

        Stream<string> input = trigger.OrElse(results.Filter(static r => r.Length < 2).Map(static r => r + "x"));

        AsyncMapStatus<string> status =
            input.MapAsync(
                results: results,
                errors: errors,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: strategy);

        trigger.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        op.Release(input: "a", result: "a");
        TestUtil.WaitUntil(() => failures.Count == 1);

        await Assert.That(op.HasStarted("ax")).IsFalse().Because("the transaction that admitted it failed");

        trigger.Send("b");
        TestUtil.WaitUntil(() => op.HasStarted("b"));

        await Assert.That(strategy.Calls)
            .IsEquivalentTo(
                expected: ["admit:0", "completed:1", "admit:11", "completed:1", "admit:11"],
                ordering: CollectionOrdering.Matching);

        status.Dispose();
    }

    /// <summary>
    ///     A small custom strategy on the short
    ///     <see cref="AsyncConcurrencyStrategy{TState}" /> shape, where the input type
    ///     is <see cref="Unit" />. Each value starts immediately, as Parallel does.
    ///     The state is a count: an admission adds 1, an end adds 10, and a
    ///     cancellation adds 100. The strategy records the state that each call gets,
    ///     thus a test can read which state the pipeline gave it.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class CountingStrategy : AsyncConcurrencyStrategy<int>
    {
        private readonly ConcurrentQueue<string> calls = new();

        public string[] Calls => [.. this.calls];

        protected override int CreateState() => 0;

        protected override AsyncStrategyStep<Unit, int> Admit(
            int state,
            AsyncQueuedItem<Unit> incoming,
            IReadOnlyList<AsyncTrackedItem<Unit>> tracked)
        {
            this.calls.Enqueue("admit:" + state);

            return new AsyncStrategyStep<Unit, int>(state: state + 1, start: [new AsyncToStart<Unit>(incoming)]);
        }

        protected override AsyncStrategyResult<Unit, int> OnCompleted(
            int state,
            AsyncQueuedItem<Unit> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<Unit>> tracked)
        {
            this.calls.Enqueue("completed:" + state);

            return new AsyncStrategyResult<Unit, int>(state: state + 10, publish: true, next: AsyncToStart<Unit>.None);
        }

        protected override AsyncStrategyStep<Unit, int> OnCanceled(
            int state,
            IReadOnlyList<AsyncQueuedItem<Unit>> canceled,
            IReadOnlyList<AsyncTrackedItem<Unit>> tracked)
        {
            this.calls.Enqueue("canceled:" + state);

            return new AsyncStrategyStep<Unit, int>(state: state + 100, start: AsyncToStart<Unit>.None);
        }
    }

    /// <summary>
    ///     Starts each value immediately and cancels each other item that the
    ///     pipeline tracks, as SwitchLatest does, with no state of its own.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class ReplaceEachRunStrategy : AsyncConcurrencyStrategy<Unit>
    {
        protected override Unit CreateState() => Unit.Value;

        protected override AsyncStrategyStep<Unit, Unit> Admit(
            Unit state,
            AsyncQueuedItem<Unit> incoming,
            IReadOnlyList<AsyncTrackedItem<Unit>> tracked)
        {
            foreach (AsyncTrackedItem<Unit> other in tracked)
            {
                other.Item.Cancel();
            }

            return new AsyncStrategyStep<Unit, Unit>(state: state, start: [new AsyncToStart<Unit>(incoming)]);
        }

        protected override AsyncStrategyResult<Unit, Unit> OnCompleted(
            Unit state,
            AsyncQueuedItem<Unit> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<Unit>> tracked) =>
            new(state: state, publish: true, next: AsyncToStart<Unit>.None);

        protected override AsyncStrategyStep<Unit, Unit> OnCanceled(
            Unit state,
            IReadOnlyList<AsyncQueuedItem<Unit>> canceled,
            IReadOnlyList<AsyncTrackedItem<Unit>> tracked) =>
            new(state: state, start: AsyncToStart<Unit>.None);
    }

    /// <summary>The state of <see cref="LatestWaitingStrategy" />.</summary>
    /// <param name="Running">True while an item runs.</param>
    /// <param name="Waiting">The item that starts when the running item ends.</param>
    private sealed record LatestWaitingState(bool Running, Maybe<AsyncQueuedItem<Unit>> Waiting);

    /// <summary>
    ///     Runs one item at a time and keeps one item to start next, the latest.
    ///     A new value cancels the item that waits and takes its place.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class LatestWaitingStrategy : AsyncConcurrencyStrategy<LatestWaitingState>
    {
        protected override LatestWaitingState CreateState() =>
            new(Running: false, Waiting: Maybe<AsyncQueuedItem<Unit>>.None);

        protected override AsyncStrategyStep<Unit, LatestWaitingState> Admit(
            LatestWaitingState state,
            AsyncQueuedItem<Unit> incoming,
            IReadOnlyList<AsyncTrackedItem<Unit>> tracked)
        {
            if (!state.Running)
            {
                return new AsyncStrategyStep<Unit, LatestWaitingState>(
                    state: state with { Running = true },
                    start: [new AsyncToStart<Unit>(incoming)]);
            }

            state.Waiting.MatchSome(static waiting => waiting.Cancel());

            return new AsyncStrategyStep<Unit, LatestWaitingState>(
                state: state with { Waiting = Maybe.Some(incoming) },
                start: AsyncToStart<Unit>.None);
        }

        protected override AsyncStrategyResult<Unit, LatestWaitingState> OnCompleted(
            LatestWaitingState state,
            AsyncQueuedItem<Unit> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<Unit>> tracked) =>
            state.Waiting.Match(
                onSome: static waiting => new AsyncStrategyResult<Unit, LatestWaitingState>(
                    state: new LatestWaitingState(Running: true, Waiting: Maybe<AsyncQueuedItem<Unit>>.None),
                    publish: true,
                    next: [new AsyncToStart<Unit>(waiting)]),
                onNone: () => new AsyncStrategyResult<Unit, LatestWaitingState>(
                    state: state with { Running = false },
                    publish: true,
                    next: AsyncToStart<Unit>.None));

        // An item that waits and that a new value canceled is no longer in the state. Thus, a
        // cancellation changes nothing here.
        protected override AsyncStrategyStep<Unit, LatestWaitingState> OnCanceled(
            LatestWaitingState state,
            IReadOnlyList<AsyncQueuedItem<Unit>> canceled,
            IReadOnlyList<AsyncTrackedItem<Unit>> tracked) =>
            new(state: state, start: AsyncToStart<Unit>.None);
    }

    /// <summary>Cancels each value and starts it in the same call.</summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class CancelAndStartStrategy : AsyncConcurrencyStrategy<Unit>
    {
        protected override Unit CreateState() => Unit.Value;

        protected override AsyncStrategyStep<Unit, Unit> Admit(
            Unit state,
            AsyncQueuedItem<Unit> incoming,
            IReadOnlyList<AsyncTrackedItem<Unit>> tracked)
        {
            incoming.Cancel();

            return new AsyncStrategyStep<Unit, Unit>(state: state, start: [new AsyncToStart<Unit>(incoming)]);
        }

        protected override AsyncStrategyResult<Unit, Unit> OnCompleted(
            Unit state,
            AsyncQueuedItem<Unit> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<Unit>> tracked) =>
            new(state: state, publish: true, next: AsyncToStart<Unit>.None);

        protected override AsyncStrategyStep<Unit, Unit> OnCanceled(
            Unit state,
            IReadOnlyList<AsyncQueuedItem<Unit>> canceled,
            IReadOnlyList<AsyncTrackedItem<Unit>> tracked) =>
            new(state: state, start: AsyncToStart<Unit>.None);
    }
}
