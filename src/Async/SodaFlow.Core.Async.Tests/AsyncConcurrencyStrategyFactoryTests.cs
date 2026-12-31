using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using QueuedItem = SodaFlow.Async.AsyncQueuedItem<int>;
using TrackedItem = SodaFlow.Async.AsyncTrackedItem<int>;

namespace SodaFlow.Async.Tests;

public sealed class AsyncConcurrencyStrategyFactoryTests
{
    [Test]
    public async Task Parallel_BothStartImmediatelyAndPublishInCompletionOrder()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                inputConverter: static v => v);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");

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
        listener.Dispose();
    }

    [Test]
    public async Task Parallel_BothStartImmediatelyAndPublishInCompletionOrderWithFailures()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<object> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);
        IListener secondListener = errorsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                inputConverter: static v => v);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        sourceStreamSink.Send("c");
        sourceStreamSink.Send("d");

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
        listener.Dispose();
        secondListener.Dispose();
    }

    [Test]
    public async Task Queue_SecondDoesNotStartUntilFirstCompletes()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategyFactory.Queue<string>(),
                inputConverter: static v => v);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        sourceStreamSink.Send("c");

        TestUtil.WaitUntil(() => op.HasStarted("a"));
        await Assert.That(op.HasStarted("b")).IsFalse().Because("b must stay queued while a is running.");
        await Assert.That(op.HasStarted("c")).IsFalse().Because("c must stay queued while a is running.");

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => op.HasStarted("b"));
        await Assert.That(op.HasStarted("c")).IsFalse().Because("c must stay queued while b is running.");

        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => op.HasStarted("c"));

        op.Release(input: "c", result: "C");
        TestUtil.WaitUntil(() => received.Count == 3);

        await Assert.That(received).IsEquivalentTo(expected: ["A", "B", "C"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task ParallelWithLimit_AThirdSendWaitsForAnEndAndTheQueueStartsInSequence()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategyFactory.ParallelWithLimit<string>(2),
                inputConverter: static v => v);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        sourceStreamSink.Send("c");
        sourceStreamSink.Send("d");

        TestUtil.WaitUntil(() => op.HasStarted("a") && op.HasStarted("b"));
        await Assert.That(op.HasStarted("c")).IsFalse().Because("c must wait while two values run.");

        // The end of b frees one slot, and the first value of the queue takes it.
        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => op.HasStarted("c"));
        await Assert.That(op.HasStarted("d")).IsFalse().Because("d must wait while a and c run.");

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => op.HasStarted("d"));
        op.Release(input: "d", result: "D");
        TestUtil.WaitUntil(() => received.Count == 3);
        op.Release(input: "c", result: "C");
        TestUtil.WaitUntil(() => received.Count == 4);

        await Assert.That(received)
            .IsEquivalentTo(expected: ["B", "A", "D", "C"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        listener.Dispose();
    }

    // In the pipeline, the end of each Running item comes in an OnCanceled call of its own. Thus, the
    // pipeline does not free two slots in one call, and this test calls the strategy directly.
    [Test]
    public async Task ParallelWithLimit_ACancellationThatFreesTwoSlotsStartsTheFirstTwoWaitingItems()
    {
        using AsyncItemCancellationSource cancellation = new();
        int serial = 0;

        IStateManager<int> manager = AsyncConcurrencyStrategyFactory.ParallelWithLimit<int>(3).CreateStateManager();

        QueuedItem running = NewItem();
        QueuedItem[] canceled = [NewItem(), NewItem()];
        QueuedItem[] waiting = [NewItem(), NewItem(), NewItem()];

        List<TrackedItem> tracked =
        [
            new(item: running, status: AsyncItemStatus.Running),
            .. waiting.Select(static w => new TrackedItem(item: w, status: AsyncItemStatus.Queued))
        ];

        IReadOnlyList<AsyncToStart<int>> starts =
            Transaction.Run(() => manager.OnCanceled(canceled: canceled, tracked: tracked));

        await Assert.That(starts.Select(static s => s.Item.Value))
            .IsEquivalentTo(
                expected: waiting.Take(2).Select(static w => w.Value),
                ordering: CollectionOrdering.Matching);

        return;

        QueuedItem NewItem() =>
            new(
                id: Guid.NewGuid(),
                sequence: 0,
                indexKey: null,
                value: serial++,
                cancellation: cancellation,
                reportCancelFailure: static e => throw e,
                endIfQueued: static _ => { });
    }

    [Test]
    [Arguments(0)]
    [Arguments(-1)]
    public async Task ParallelWithLimit_ALimitBelowOneThrows(int maxConcurrency) =>
        await Assert.That(() => AsyncConcurrencyStrategyFactory.ParallelWithLimit<string>(maxConcurrency))
            .Throws<ArgumentOutOfRangeException>();

    [Test]
    public async Task DropWhileRunning_ASendWhileOneRunsEndsAsCanceledAndASendAfterTheEndStarts()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategyFactory.DropWhileRunning<string>(),
                inputConverter: static v => v);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        Task<string> dropped = status.Execute("b");

        await Assert.That(dropped.IsCanceled).IsTrue().Because("b came while a ran.");
        await Assert.That(status.Items.Sample().Select(static i => i.Value)).IsEquivalentTo(["a"]);

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => received.Count == 1);

        sourceStreamSink.Send("c");
        TestUtil.WaitUntil(() => op.HasStarted("c"));
        op.Release(input: "c", result: "C");
        TestUtil.WaitUntil(() => received.Count == 2);

        await Assert.That(op.HasStarted("b")).IsFalse();
        await Assert.That(received).IsEquivalentTo(expected: ["A", "C"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task QueueLatest_EachNewSendReplacesTheSendThatWaitsAndTheNewestStartsAtTheEnd()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategyFactory.QueueLatest<string>(),
                inputConverter: static v => v);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        Task<string> b = status.Execute("b");
        Task<string> c = status.Execute("c");
        sourceStreamSink.Send("d");

        await Assert.That(b.IsCanceled).IsTrue().Because("c replaced b.");
        await Assert.That(c.IsCanceled).IsTrue().Because("d replaced c.");

        await Assert.That(status.Items.Sample().Select(static i => i.Value + ":" + i.Status))
            .IsEquivalentTo(["a:Running", "d:Queued"]);

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => op.HasStarted("d"));
        op.Release(input: "d", result: "D");
        TestUtil.WaitUntil(() => received.Count == 2);

        await Assert.That(op.HasStarted("b") || op.HasStarted("c")).IsFalse();
        await Assert.That(received).IsEquivalentTo(expected: ["A", "D"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        listener.Dispose();
    }

    // A send cancels the older item that waits, and the end of that item comes after the transaction
    // of the cancel. Thus, an end on a different thread can see the queue with that item. The strategy
    // starts the newest item that no cancel holds, and starts nothing where a cancel holds each item.
    [Test]
    public async Task QueueLatest_AnEndStartsNoWaitingItemThatACancelHolds()
    {
        List<AsyncItemCancellationSource> sources = [];
        IStateManager<int> manager = AsyncConcurrencyStrategyFactory.QueueLatest<int>().CreateStateManager();

        QueuedItem older = NewItem(1);
        QueuedItem newest = NewItem(2);
        QueuedItem ended = NewItem(0);
        older.Cancel();

        IReadOnlyList<AsyncToStart<int>> oneHeld = Completed([older, newest]);

        newest.Cancel();

        IReadOnlyList<AsyncToStart<int>> eachHeld = Completed([older, newest]);

        foreach (AsyncItemCancellationSource source in sources)
        {
            source.Dispose();
        }

        await Assert.That(oneHeld.Select(static s => s.Item.Value)).IsEquivalentTo([2]);
        await Assert.That(eachHeld).IsEmpty();

        return;

        IReadOnlyList<AsyncToStart<int>> Completed(IEnumerable<QueuedItem> waiting)
        {
            List<TrackedItem> tracked =
                [.. waiting.Select(static w => new TrackedItem(item: w, status: AsyncItemStatus.Queued))];

            return Transaction.Run(() =>
                manager.OnCompleted(item: ended, completion: AsyncCompletion.Succeeded(), tracked: tracked).Next);
        }

        QueuedItem NewItem(int value)
        {
            AsyncItemCancellationSource source = new();
            sources.Add(source);

            return new QueuedItem(
                id: Guid.NewGuid(),
                sequence: value,
                indexKey: null,
                value: value,
                cancellation: source,
                reportCancelFailure: static e => throw e,
                endIfQueued: static _ => { });
        }
    }

    [Test]
    public async Task QueuePerGroup_DifferentGroupsRunConcurrentlyButSameGroupSerializes()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategyFactory.QueuePerGroup<string, string, string>(GetGroup),
                inputConverter: static v => v);

        sourceStreamSink.Send("g1-a");
        sourceStreamSink.Send("g1-b");
        sourceStreamSink.Send("g2-a");

        // g1-a and g2-a are in different groups, thus the two start. g1-b waits behind g1-a.
        TestUtil.WaitUntil(() => op.HasStarted("g1-a") && op.HasStarted("g2-a"));
        await Assert.That(op.HasStarted("g1-b")).IsFalse().Because("g1-b shares a group with g1-a and must wait.");

        op.Release(input: "g1-a", result: "A1");
        TestUtil.WaitUntil(() => op.HasStarted("g1-b"));

        op.Release(input: "g1-b", result: "B1");
        op.Release(input: "g2-a", result: "A2");
        TestUtil.WaitUntil(() => received.Count == 3);

        await Assert.That(received).IsEquivalentTo(["A1", "B1", "A2"]);

        status.Dispose();
        listener.Dispose();
        return;

        // The group is the text before the hyphen. Thus, "g1-a" and "g1-b" have one group, and
        // "g2-a" has a different group.
        static string GetGroup(string v) => v.Split('-')[0];
    }

    // OnCanceled against its rule, over random queues. The rule takes the groups of the canceled
    // items in their sequence. Each group starts its first item that waits, if no item of the
    // group runs.
    // The random queues do not keep the rules of the pipeline. Thus, a call can
    // start items, and more than eight groups in one call make the strategy use its dictionary.
    // A call also reads the group of each canceled item and of each item of the queue at most
    // one time.
    [Test]
    public async Task QueuePerGroup_OnCanceledStartsTheFirstWaitingItemOfEachFreeGroup()
    {
        Random random = new(Seed: 7);
        StrongBox<int> reads = new(0);
        int serial = 0;
        int wrongStarts = 0;
        int mostExtraReads = int.MinValue;
        int dictionaryCalls = 0;
        using AsyncItemCancellationSource cancellation = new();

        IStateManager<int> manager =
            AsyncConcurrencyStrategyFactory.QueuePerGroup<object, int, int>(
                    getGroup: v =>
                    {
                        reads.Value++;
                        return v / 1000;
                    },
                    groupComparer: EqualityComparer<int>.Default)
                .CreateStateManager();

        for (int run = 0; run < 2000; run++)
        {
            int groupCount = random.Next(minValue: 1, maxValue: 20);

            List<TrackedItem> tracked = [];

            for (int i = random.Next(minValue: 0, maxValue: 30); i > 0; i--)
            {
                tracked.Add(
                    new TrackedItem(
                        item: NewItem(random.Next(groupCount)),
                        status: random.Next(3) == 0 ? AsyncItemStatus.Running : AsyncItemStatus.Queued));
            }

            List<QueuedItem> canceled = [];

            for (int i = random.Next(minValue: 0, maxValue: 15); i > 0; i--)
            {
                canceled.Add(NewItem(random.Next(groupCount)));
            }

            if (canceled.Select(static c => c.Value / 1000).Distinct().Count() > 8)
            {
                dictionaryCalls++;
            }

            reads.Value = 0;

            IReadOnlyList<AsyncToStart<int>> starts =
                Transaction.Run(() => manager.OnCanceled(canceled: canceled, tracked: tracked));

            if (!starts.Select(static s => s.Item).SequenceEqual(Expected(canceled: canceled, tracked: tracked)))
            {
                wrongStarts++;
            }

            mostExtraReads = Math.Max(val1: mostExtraReads, val2: reads.Value - canceled.Count - tracked.Count);
        }

        await Assert.That(dictionaryCalls).IsGreaterThan(100).Because("the dictionary needs a test also");
        await Assert.That(wrongStarts).IsEqualTo(0);
        await Assert.That(mostExtraReads).IsLessThanOrEqualTo(0);

        return;

        QueuedItem NewItem(int group) =>
            new(
                id: Guid.NewGuid(),
                sequence: 0,
                indexKey: null,
                value: group * 1000 + serial++,
                cancellation: cancellation,
                reportCancelFailure: static e => throw e,
                endIfQueued: static _ => { });

        static IEnumerable<QueuedItem> Expected(IEnumerable<QueuedItem> canceled, IReadOnlyCollection<TrackedItem> tracked) =>
            canceled
                .Select(static c => c.Value / 1000)
                .Distinct()
                .Where(g => !tracked.Any(t => t.Status == AsyncItemStatus.Running && t.Item.Value / 1000 == g))
                .SelectMany(g => tracked.Where(t => t.Status == AsyncItemStatus.Queued && t.Item.Value / 1000 == g).Take(1))
                .Select(static t => t.Item);
    }

    [Test]
    public async Task SwitchLatest_SupersededRunIsNeverPublished()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategyFactory.SwitchLatest<string>(),
                inputConverter: static v => v);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => op.HasStarted("b"));

        // Object "a" runs when a new value replaces it. A release of it must publish nothing.
        op.Release(input: "a", result: "A");
        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => received.Count == 1);

        // This gives object "a" sufficient time to publish, to find a defect in the code that
        // replaces a run.
        Thread.Sleep(100);

        await Assert.That(received).IsEquivalentTo(expected: ["B"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public void Queue_SameStrategyInstanceSharedAcrossTwoPipelinesDoesNotCrossSerialize()
    {
        AsyncConcurrencyStrategyBase<string> sharedQueue = AsyncConcurrencyStrategyFactory.Queue<string>();

        StreamSink<string> firstSourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> firstResultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> firstErrorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op1 = new();
        List<string> received1 = [];
        IListener firstListener = firstResultsStreamSink.Listen(received1.Add);

        StreamSink<string> secondSourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> secondResultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> secondErrorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op2 = new();
        List<string> received2 = [];
        IListener secondListener = secondResultsStreamSink.Listen(received2.Add);

        AsyncMapStatus<string> status1 =
            firstSourceStreamSink.MapAsyncImpl(
                results: firstResultsStreamSink,
                errors: firstErrorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op1.Operation,
                strategy: sharedQueue,
                inputConverter: static v => v);

        AsyncMapStatus<string> status2 =
            secondSourceStreamSink.MapAsyncImpl(
                results: secondResultsStreamSink,
                errors: secondErrorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op2.Operation,
                strategy: sharedQueue,
                inputConverter: static v => v);

        firstSourceStreamSink.Send("x");

        // Pipeline 2 must start immediately while the queue of pipeline 1 is busy. This shows
        // that each call gets its own scheduling state, as the contract of CreateState gives.
        TestUtil.WaitUntil(() => op1.HasStarted("x"));
        secondSourceStreamSink.Send("y");
        TestUtil.WaitUntil(() => op2.HasStarted("y"));

        op1.Release(input: "x", result: "X");
        op2.Release(input: "y", result: "Y");
        TestUtil.WaitUntil(() => received1.Count == 1 && received2.Count == 1);

        status1.Dispose();
        status2.Dispose();
        firstListener.Dispose();
        secondListener.Dispose();
    }

    // A custom strategy derives from AsyncConcurrencyStrategy<TInput, TState>, and the engine reads
    // the state manager that only that type makes. The strategy base has no other base class, and
    // an internal constructor alone. Thus, a type out of this assembly cannot derive from the base
    // directly.
    [Test]
    public async Task OnlyThisAssemblyCanDeriveFromTheStrategyBaseDirectly()
    {
        Type strategyBase = typeof(AsyncConcurrencyStrategyBase<int>);

        ConstructorInfo[] constructors =
            strategyBase.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        await Assert.That(strategyBase.BaseType).IsEqualTo(typeof(object));
        await Assert.That(constructors.Length).IsGreaterThan(0);
        await Assert.That(constructors.All(static c => c.IsAssembly)).IsTrue();
    }
}
