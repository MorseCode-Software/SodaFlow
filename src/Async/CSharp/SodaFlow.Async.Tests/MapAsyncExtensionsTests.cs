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

public sealed class MapAsyncExtensionsTests
{
    [Test]
    public async Task MapAsync_UnitErasedStrategy_Overload()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v.ToUpperInvariant())),
                strategy: AsyncConcurrencyStrategy.Parallel());

        sourceStreamSink.Send("hello");
        TestUtil.WaitUntil(() => received.Count == 1);
        await Assert.That(received[0]).IsEqualTo("HELLO");

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task MapAsync_ListenerStopsAResult_SendsADeliveryExceptionWithNoUndeliveredError()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        InvalidOperationException listenerError = new("results listener");
        List<Exception> failures = [];

        using IListener resultsListener = resultsStreamSink.Listen(_ => throw listenerError);
        using IListener errorsListener = errorsStreamSink.Listen(failures.Add);

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                strategy: AsyncConcurrencyStrategy.Parallel());

        sourceStreamSink.Send(1);

        TestUtil.WaitUntil(() => failures.Count == 1);

        await Assert.That(failures[0]).IsTypeOf<MapAsyncDeliveryException>();
        MapAsyncDeliveryException report = (MapAsyncDeliveryException)failures[0];
        await Assert.That(report.InnerException).IsSameReferenceAs(listenerError);
        await Assert.That(report.UndeliveredError).IsEqualTo(Maybe<Exception>.None);

        status.Dispose();
    }

    // A listener on ItemsCell throws while the item leaves ItemsCell. Thus, the two transactions of the end fail,
    // and the item stays in ItemsCell.
    [Test]
    public async Task Execute_BothTransactionsOfTheEndFail_FailsWithAMapAsyncEndNotRecordedException()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<int, int> operation = new();
        ConcurrentQueue<Exception> reported = new();
        ConcurrentQueue<Exception> unhandled = new();
        StrongBox<bool> failing = new(false);

        AsyncMapStatus<int, int> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: unhandled.Enqueue,
                operation: operation.Operation,
                strategy: AsyncConcurrencyStrategy.Queue());

        using IListener errorsListener = errorsStreamSink.Listen(reported.Enqueue);

        using IListener itemsListener =
            status.ItemsCell.Updates()
                .Listen(items =>
                {
                    if (Volatile.Read(ref failing.Value) && items.Count == 0)
                    {
                        throw new InvalidOperationException("items listener");
                    }
                });

        Task<int> task = status.Execute(1);
        TestUtil.WaitUntil(() => operation.HasStarted(1));

        Volatile.Write(location: ref failing.Value, value: true);
        operation.Release(input: 1, result: 10);

        // The pipeline fails the task before it sends the report to the errors.
        TestUtil.WaitUntil(() => task.IsCompleted && !reported.IsEmpty);

        await Assert.That(task.Exception?.InnerException).IsTypeOf<MapAsyncEndNotRecordedException>();

        MapAsyncEndNotRecordedException notRecorded =
            task.Exception?.InnerException as MapAsyncEndNotRecordedException ??
            throw new InvalidOperationException("The task has no MapAsyncEndNotRecordedException.");

        await Assert.That(notRecorded.Report).IsSameReferenceAs(reported.Single());
        await Assert.That(notRecorded.InnerException).IsSameReferenceAs(notRecorded.Report);
        await Assert.That(Transaction.Run(status.ItemsCell.Sample).Count).IsEqualTo(1);

        Volatile.Write(location: ref failing.Value, value: false);
        status.Dispose();
    }

    [Test]
    public async Task MapAsync_ListenerStopsAnError_SendsThatErrorAsSomeInTheReport()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        InvalidOperationException operationError = new("operation");
        InvalidOperationException listenerError = new("errors listener");
        List<Exception> reported = [];

        using IListener listener = errorsStreamSink.Listen(error =>
        {
            if (ReferenceEquals(objA: error, objB: operationError))
            {
                throw listenerError;
            }

            reported.Add(error);
        });

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: (_, _, _) => Task.FromException<MapAsyncResult<int>>(operationError),
                strategy: AsyncConcurrencyStrategy.Parallel());

        sourceStreamSink.Send(1);

        TestUtil.WaitUntil(() => reported.Count == 1);

        await Assert.That(reported[0]).IsTypeOf<MapAsyncDeliveryException>();
        MapAsyncDeliveryException report = (MapAsyncDeliveryException)reported[0];
        await Assert.That(report.InnerException).IsSameReferenceAs(listenerError);
        await Assert.That(report.UndeliveredError).IsEqualTo(Maybe.Some<Exception>(operationError));

        status.Dispose();
    }

    [Test]
    public async Task MapAsync_TStrategyInputWithoutConverter_AcceptsTInputAsSubtypeOfTStrategyInput()
    {
        StreamSink<Dog> sourceStreamSink = Stream.CreateSink<Dog>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);
        Dog dog = new();
        AlwaysStartStrategy<Animal> strategy = new();

        AsyncMapStatus<Dog> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: static (_, factory, _) => Task.FromResult(factory.FromValue("done")),
                strategy: strategy);

        sourceStreamSink.Send(dog);
        TestUtil.WaitUntil(() => received.Count == 1);

        await Assert.That(strategy.AdmittedValues[0]).IsSameReferenceAs(dog);
        await Assert.That(received[0]).IsEqualTo("done");

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task MapAsync_TStrategyInputWithConverter_AppliesInputConverter()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);
        AlwaysStartStrategy<int> strategy = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v.ToUpperInvariant())),
                strategy: strategy,
                inputConverter: static v => v.Length);

        sourceStreamSink.Send("hello");
        TestUtil.WaitUntil(() => received.Count == 1);

        await Assert.That(strategy.AdmittedValues).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
        await Assert.That(received[0]).IsEqualTo("HELLO");

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task CancelAll_CancelsEveryTrackedOperation()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelAllStream: cancelAllStreamSink);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => op.HasStarted("a") && op.HasStarted("b"));

        cancelAllStreamSink.Send(Unit.Value);

        Thread.Sleep(200);

        await Assert.That(received.Count).IsEqualTo(0).Because("A canceled outcome must never be published.");

        status.Dispose();
        listener.Dispose();
    }

    // A cancel of many Queued items ends them in one Flush after the transaction. Before, the
    // pipeline kept the list of those ends after the Flush, until a later cancel of a Queued item.
    // An item of QueuePerGroup holds its input value, thus an idle pipeline kept each value of the
    // last cancel. After the end of the items, the pipeline must keep no value of a Queued item.
    [Test]
    public async Task CancelAll_OfManyQueuedItems_KeepsNoInputValueAfterTheirEnd()
    {
        const int count = 1000;

        StreamSink<IndexedValue> sourceStreamSink = Stream.CreateSink<IndexedValue>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();
        ConcurrentQueue<int> started = [];

        AsyncMapStatus<IndexedValue, int> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: Stream.CreateSink<int>(),
                errorsStreamSink: Stream.CreateSink<Exception>(),
                handleException: TestUtil.Unexpected,
                operation: async (value, factory, token) =>
                {
                    started.Enqueue(value.Index);

                    await Task.Delay(millisecondsDelay: Timeout.Infinite, cancellationToken: token)
                        .ConfigureAwait(false);

                    return factory.FromValue(0);
                },
                strategy: AsyncConcurrencyStrategy.QueuePerGroup<IndexedValue>()
                    .Create(static value => value.Index % 7),
                cancelAllStream: cancelAllStreamSink);

        List<WeakReference> weak = SendValuesThatOnlyThePipelineKeeps(sourceStreamSink: sourceStreamSink, count: count);

        await Assert.That(Transaction.Run(status.ItemsCell.Sample).Count).IsEqualTo(count);

        cancelAllStreamSink.Send(Unit.Value);
        TestUtil.WaitUntil(() => Transaction.Run(status.ItemsCell.Sample).Count == 0);

        // An operation that ran can keep its value in a frame that this test does not control. Thus,
        // the test reads only the values that never started.
        HashSet<int> ran = [.. started];
        int[] alive = [];

        for (int attempt = 0; attempt < 5; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            alive = [.. Enumerable.Range(start: 0, count: count).Where(i => !ran.Contains(i) && weak[i].IsAlive)];

            if (alive.Length == 0)
            {
                break;
            }

            Thread.Sleep(50);
        }

        await Assert.That(ran.Count).IsEqualTo(7).Because("each group starts one value");
        await Assert.That(alive).IsEmpty();

        GC.KeepAlive(status);
        status.Dispose();
    }

    [Test]
    public async Task CancelMatching_CancelsOnlyTrackedOperationsForMatchingInputValues()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        StreamSink<IReadOnlyCollection<string>> cancelMatchingStreamSink =
            Stream.CreateSink<IReadOnlyCollection<string>>();

        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelMatchingStream: cancelMatchingStreamSink);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => op.HasStarted("a") && op.HasStarted("b"));

        cancelMatchingStreamSink.Send(["a"]);

        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => received.Count == 1);

        Thread.Sleep(100);
        await Assert.That(received).IsEquivalentTo(expected: ["B"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        listener.Dispose();
    }

    // A comparer that ignores case finds "b" equal to the input "B", and the send cancels that item.
    [Test]
    public async Task CancelMatching_WithAComparer_CancelsTheInputsThatTheComparerFindsEqual()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        StreamSink<IReadOnlyCollection<string>> cancelMatchingStreamSink =
            Stream.CreateSink<IReadOnlyCollection<string>>();

        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelMatchingStream: cancelMatchingStreamSink,
                cancelMatchingComparer: StringComparer.OrdinalIgnoreCase);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("B");
        TestUtil.WaitUntil(() => op.HasStarted("a") && op.HasStarted("B"));

        cancelMatchingStreamSink.Send(["b"]);
        TestUtil.WaitUntil(() => !Transaction.Run(status.ItemsCell.Sample).Any(static item => item.Value == "B"));

        op.Release(input: "a", result: "A");
        op.Release(input: "B", result: "B");
        TestUtil.WaitUntil(() => Transaction.Run(status.ItemsCell.Sample).Count == 0);

        await Assert.That(received).IsEquivalentTo(expected: ["A"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        listener.Dispose();
    }

    // With no comparer, the default comparer of string finds "b" and "B" different, and the send
    // cancels nothing.
    [Test]
    public async Task CancelMatching_WithNoComparer_UsesTheDefaultComparer()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        StreamSink<IReadOnlyCollection<string>> cancelMatchingStreamSink =
            Stream.CreateSink<IReadOnlyCollection<string>>();

        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelMatchingStream: cancelMatchingStreamSink);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("B");
        TestUtil.WaitUntil(() => op.HasStarted("a") && op.HasStarted("B"));

        cancelMatchingStreamSink.Send(["b"]);

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => received.Count == 1);
        op.Release(input: "B", result: "B");
        TestUtil.WaitUntil(() => received.Count == 2);

        await Assert.That(received).IsEquivalentTo(expected: ["A", "B"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task CancelAll_EndsARunningItemAndStopsTrackingIt()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelAllStream: cancelAllStreamSink);

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        // Cancel() runs the registrations of the token on this thread, one of those ends the
        // operation, and the continuation of that operation runs here, inside the callback of the
        // listener for this stream. Flush sends, and a send in a callback throws. The throw
        // went into the machinery of Cancel() and no code reported it, thus the item kept the
        // Running status with no operation behind it.
        cancelAllStreamSink.Send(Unit.Value);

        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 0);

        await Assert.That(Transaction.Run(trackedCell.Sample))
            .IsEmpty()
            .Because("a cancellation of a running item should end it and stop the tracking");

        status.Dispose();
    }

    [Test]
    public async Task CancelMatching_EndsAQueuedItemWithNoOtherCompletion()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        StreamSink<IReadOnlyCollection<string>> cancelMatchingStreamSink =
            Stream.CreateSink<IReadOnlyCollection<string>>();

        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Queue(),
                cancelMatchingStream: cancelMatchingStreamSink);

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        // "b" waits behind "a" and runs no operation, thus nothing observes its token.
        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 2);

        cancelMatchingStreamSink.Send(["b"]);

        // Nothing else completes here. Before this, the end of "b" waited for a promotion, and a
        // promotion comes from the end of "a". Thus "b" stayed in the queue with the Queued
        // status.
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 1);

        await Assert.That(Transaction.Run(trackedCell.Sample).Select(static item => item.Value + ":" + item.Status))
            .IsEquivalentTo(expected: ["a:Running"], ordering: CollectionOrdering.Matching)
            .Because("a cancellation should end a queued item and not wait for another completion");

        await Assert.That(op.HasStarted("b")).IsFalse().Because("a canceled queued item should not run");

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 0);

        status.Dispose();
    }

    // A cancellation is an effect out of the graph, and a transaction that fails must not make it.
    // The operation keeps its token, and its result arrives as usual.
    [Test]
    public async Task CancelAll_InATransactionThatFails_CancelsNoOperation()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelAllStream: cancelAllStreamSink);

        IListener throwerListener = TestUtil.ThrowAfterThePipeline(cancelAllStreamSink);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        await Assert.That(() => cancelAllStreamSink.Send(Unit.Value)).ThrowsExactly<InvalidOperationException>();

        await Assert.That(op.IsCanceled("a")).IsFalse().Because("the transaction that asked for the cancel failed");

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => received.Count == 1);

        await Assert.That(received).IsEquivalentTo(expected: ["A"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        throwerListener.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task CancelMatching_InATransactionThatFails_CancelsNoOperation()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        StreamSink<IReadOnlyCollection<string>> cancelMatchingStreamSink =
            Stream.CreateSink<IReadOnlyCollection<string>>();

        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelMatchingStream: cancelMatchingStreamSink);

        IListener throwerListener = TestUtil.ThrowAfterThePipeline(cancelMatchingStreamSink);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        await Assert.That(() => cancelMatchingStreamSink.Send(["a"])).ThrowsExactly<InvalidOperationException>();

        await Assert.That(op.IsCanceled("a")).IsFalse().Because("the transaction that asked for the cancel failed");

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => received.Count == 1);

        await Assert.That(received).IsEquivalentTo(expected: ["A"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        throwerListener.Dispose();
        listener.Dispose();
    }

    // A posted action runs in a transaction of its own. The cancellation here is in a posted
    // action whose transaction fails, thus the cancel that the pipeline posted from it must not
    // run. Before, a post from a posted action stayed in the queue of the first transaction.
    [Test]
    public async Task CancelAll_InAPostedActionWhoseTransactionFails_CancelsNoOperation()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelAllStream: cancelAllStreamSink);

        IListener throwerListener = TestUtil.ThrowAfterThePipeline(cancelAllStreamSink);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        await Assert.That(() => Transaction.RunVoid(() => Transaction.Post(() => cancelAllStreamSink.Send(Unit.Value))))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(op.IsCanceled("a")).IsFalse().Because("the transaction that asked for the cancel failed");

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => received.Count == 1);

        await Assert.That(received).IsEquivalentTo(expected: ["A"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        throwerListener.Dispose();
        listener.Dispose();
    }

    // A queued item runs no operation, thus the cancellation itself ends it. That end must also
    // wait for the commit: after the failure, "b" is in the queue and runs at its turn.
    [Test]
    public async Task CancelMatching_InATransactionThatFails_LeavesAQueuedItemInTheQueue()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        StreamSink<IReadOnlyCollection<string>> cancelMatchingStreamSink =
            Stream.CreateSink<IReadOnlyCollection<string>>();

        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Queue(),
                cancelMatchingStream: cancelMatchingStreamSink);

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;
        IListener throwerListener = TestUtil.ThrowAfterThePipeline(cancelMatchingStreamSink);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));
        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 2);

        await Assert.That(() => cancelMatchingStreamSink.Send(["b"])).ThrowsExactly<InvalidOperationException>();

        await Assert.That(Transaction.Run(trackedCell.Sample).Select(static item => item.Value + ":" + item.Status))
            .IsEquivalentTo(expected: ["a:Running", "b:Queued"], ordering: CollectionOrdering.Matching)
            .Because("the transaction that asked for the cancel failed");

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => op.HasStarted("b"));
        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => received.Count == 2);

        await Assert.That(received).IsEquivalentTo(expected: ["A", "B"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        throwerListener.Dispose();
        listener.Dispose();
    }

    // The cancellation comes from the result of "a", thus it is in the transaction that ends "a".
    // That transaction disposes the source of "a" at its commit, and the cancel runs after the
    // commit. The cancel of "a" must then do nothing, and the cancel of "b" must occur.
    [Test]
    public async Task CancelAll_FromTheResultThatEndsAnItem_CancelsTheOtherItemsAndReportsNothing()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        List<Exception> reported = [];
        IListener listener = resultsStreamSink.Listen(received.Add);
        IListener errorListener = errorsStreamSink.Listen(reported.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelAllStream: resultsStreamSink.Map(static _ => Unit.Value));

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => op.HasStarted("a") && op.HasStarted("b"));

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 0);

        await Assert.That(op.IsCanceled("b")).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: ["A"], ordering: CollectionOrdering.Matching);
        await Assert.That(reported).IsEmpty();

        status.Dispose();
        errorListener.Dispose();
        listener.Dispose();
    }

    // A callback on the token of an operation can throw, and Cancel gives that throw to its
    // caller. The transaction that asked for the cancel committed before the cancel ran, thus the
    // throw has no caller there. It goes to handleException, and it does not stop the cancel of
    // the items after it.
    [Test]
    public async Task CancelAll_WhenACallbackOfATokenThrows_CancelsEachItemAndGivesTheThrowToHandleException()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();
        ControlledOperation<string, string> op = new();
        ConcurrentQueue<Exception> handled = new();
        InvalidOperationException fromCallback = new("The callback of the token throws.");

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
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
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelAllStream: cancelAllStreamSink);

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => op.HasStarted("a") && op.HasStarted("b"));

        cancelAllStreamSink.Send(Unit.Value);

        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 0);

        await Assert.That(op.IsCanceled("a")).IsTrue();
        await Assert.That(op.IsCanceled("b")).IsTrue();
        await Assert.That(handled.Count).IsEqualTo(1);

        // The strategy gives no token, thus the operation gets the token of the item. The throw
        // comes in one AggregateException, from the source of the item. Before, a linked source
        // wrapped it in a second one.
        Exception only = handled.Single();

        await Assert.That(only).IsTypeOf<AggregateException>();

        await Assert.That(((AggregateException)only).InnerExceptions.Single())
            .IsSameReferenceAs(fromCallback);

        status.Dispose();
    }

    // A callback on the token of each of two items throws. The cancel of the stream runs each one,
    // and handleException gets the two throws together, one time, after the last item.
    [Test]
    public async Task CancelAll_WhenTheCallbacksOfTwoTokensThrow_GivesHandleExceptionOneExceptionWithEachThrow()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();
        ControlledOperation<string, string> op = new();
        ConcurrentQueue<Exception> handled = new();

        Dictionary<string, InvalidOperationException> fromCallbacks =
            new()
            {
                ["a"] = new InvalidOperationException("The callback of the token of a throws."),
                ["b"] = new InvalidOperationException("The callback of the token of b throws.")
            };

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: handled.Enqueue,
                operation: (input, resultFactory, token) =>
                {
                    // The registration lives as long as the token, which the pipeline owns.
                    _ = token.Register(() => throw fromCallbacks[input]);

                    return op.Operation(input: input, resultFactory: resultFactory, token: token);
                },
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelAllStream: cancelAllStreamSink);

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => op.HasStarted("a") && op.HasStarted("b"));

        cancelAllStreamSink.Send(Unit.Value);

        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 0);

        await Assert.That(handled.Count).IsEqualTo(1).Because("one report holds the throws of the two items");

        Exception[] thrown = [.. ((AggregateException)handled.Single()).Flatten().InnerExceptions];

        await Assert.That(thrown.SequenceEqual([fromCallbacks["a"], fromCallbacks["b"]])).IsTrue();

        status.Dispose();
    }

    // The cancellation comes from the result of "a", and the end of "a" also promotes "b", which
    // waits in the queue. The cancel runs after the commit, and the start of "b" comes after the
    // cancel. Thus, the pipeline must end "b" and must not call its operation. Before, the pipeline
    // called the operation with a token that was canceled.
    [Test]
    public async Task CancelAll_FromTheResultThatPromotesTheNextItem_RunsNoOperationForThatItem()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Queue(),
                cancelAllStream: resultsStreamSink.Map(static _ => Unit.Value));

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 0);

        await Assert.That(op.HasStarted("b")).IsFalse().Because("a canceled item runs no operation");
        await Assert.That(received).IsEquivalentTo(expected: ["A"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task CancelMatching_EndsSeveralQueuedItemsInOneStep()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        StreamSink<IReadOnlyCollection<string>> cancelMatchingStreamSink =
            Stream.CreateSink<IReadOnlyCollection<string>>();

        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Queue(),
                cancelMatchingStream: cancelMatchingStreamSink);

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        sourceStreamSink.Send("b");
        sourceStreamSink.Send("c");
        sourceStreamSink.Send("d");
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 4);

        List<int> counts = [];
        IListener listener = trackedCell.Updates().Listen(items => counts.Add(items.Count));

        // One transaction ends "b", "c", and "d". One end for each of those gives the strategy
        // three decisions, and the queue takes three edits that an observer can see.
        cancelMatchingStreamSink.Send(["b", "c", "d"]);

        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 1);

        Thread.Sleep(100);

        await Assert.That(counts)
            .IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching)
            .Because("the ends of one transaction should make one edit of the queue");

        await Assert.That(op.HasStarted("b") || op.HasStarted("c") || op.HasStarted("d"))
            .IsFalse()
            .Because("no canceled item should start");

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 0);

        listener.Dispose();
        status.Dispose();
    }

    [Test]
    public async Task OnCanceled_StartsTheNextQueuedItem()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        StreamSink<IReadOnlyCollection<string>> cancelMatchingStreamSink =
            Stream.CreateSink<IReadOnlyCollection<string>>();

        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Queue(),
                cancelMatchingStream: cancelMatchingStreamSink);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => Transaction.Run(status.ItemsCell.Sample).Count == 2);

        await Assert.That(op.HasStarted("b"))
            .IsFalse()
            .Because("the Queue strategy runs one operation at a time");

        // No operation ends here, thus OnCanceled is the one method that can start "b". A strategy
        // that starts nothing there holds a queue that waits for an item which no longer exists.
        cancelMatchingStreamSink.Send(["a"]);
        TestUtil.WaitUntil(() => op.HasStarted("b"));

        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => Transaction.Run(status.ItemsCell.Sample).Count == 0);

        status.Dispose();
    }

    [Test]
    public async Task OnCanceled_GetsACancellationOfOneItemAlone()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        StreamSink<IReadOnlyCollection<string>> cancelMatchingStreamSink =
            Stream.CreateSink<IReadOnlyCollection<string>>();

        ControlledOperation<string, string> op = new();
        QueueFromTrackedStrategy strategy = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: strategy,
                cancelMatchingStream: cancelMatchingStreamSink);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        cancelMatchingStreamSink.Send(["a"]);
        TestUtil.WaitUntil(() => Transaction.Run(status.ItemsCell.Sample).Count == 0);
        Thread.Sleep(100);

        List<string> endedSaw;

        lock (strategy.EndedSaw)
        {
            endedSaw = [.. strategy.EndedSaw];
        }

        // A list of one item is a list also. The outcome selects the method, and not the count of
        // the items.
        await Assert.That(endedSaw)
            .IsEquivalentTo(expected: ["canceled:a"], ordering: CollectionOrdering.Matching)
            .Because("one canceled item goes to OnCanceled, as a group of them does");

        status.Dispose();
    }

    [Test]
    public async Task CancelMatching_GivesTheStrategyOneDecisionForTheWholeTransaction()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        StreamSink<IReadOnlyCollection<string>> cancelMatchingStreamSink =
            Stream.CreateSink<IReadOnlyCollection<string>>();

        ControlledOperation<string, string> op = new();
        QueueFromTrackedStrategy strategy = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: strategy,
                cancelMatchingStream: cancelMatchingStreamSink);

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        sourceStreamSink.Send("b");
        sourceStreamSink.Send("c");
        sourceStreamSink.Send("d");
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 4);

        cancelMatchingStreamSink.Send(["b", "c", "d"]);

        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 1);

        Thread.Sleep(100);

        List<string> endedSaw;
        List<string> completedSaw;

        lock (strategy.EndedSaw)
        {
            endedSaw = [.. strategy.EndedSaw];
        }

        lock (strategy.CompletedSaw)
        {
            completedSaw = [.. strategy.CompletedSaw];
        }

        await Assert.That(endedSaw)
            .IsEquivalentTo(expected: ["canceled:b,c,d"], ordering: CollectionOrdering.Matching)
            .Because("the cancellations of one transaction should give OnCanceled one decision");

        await Assert.That(completedSaw)
            .IsEquivalentTo(expected: ["a:R"], ordering: CollectionOrdering.Matching)
            .Because("the queue of that decision should hold no item that ends in it");

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 0);

        status.Dispose();
    }

    [Test]
    public async Task CancelOnDisposeTrue_CancelsInFlightItem()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelOnDispose: true);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        status.Dispose();

        Thread.Sleep(200);
        await Assert.That(received.Count).IsEqualTo(0);

        listener.Dispose();
    }

    [Test]
    public async Task CancelOnDisposeFalse_LetsInFlightItemFinishAndPublish()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelOnDispose: false);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        status.Dispose();
        op.Release(input: "a", result: "A");

        TestUtil.WaitUntil(() => received.Count == 1);
        await Assert.That(received).IsEquivalentTo(expected: ["A"], ordering: CollectionOrdering.Matching);

        listener.Dispose();
    }

    // A disposal in a transaction that is open. The send of the trigger waits for the close of that
    // transaction. Before, Dispose removed the listener of the trigger before the close, and the
    // disposal canceled nothing.
    [Test]
    public async Task Dispose_InsideATransaction_CancelsARunningItemAndEndsAQueuedOne()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Queue(),
                cancelOnDispose: true);

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        Transaction.RunVoid(status.Dispose);

        await Assert.That(op.IsCanceled("a")).IsTrue();
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 0);
        await Assert.That(op.HasStarted("b")).IsFalse();
        await Assert.That(received.Count).IsEqualTo(0);

        listener.Dispose();
    }

    // A disposal in a transaction whose body then throws. That transaction sends nothing, thus the
    // trigger does not come in it. The pipeline stays disposed, thus the disposal cancels after
    // that transaction.
    [Test]
    public async Task Dispose_InsideATransactionWhoseBodyThrows_StillCancelsAndStaysDisposed()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Queue(),
                cancelOnDispose: true);

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        await Assert.That(() => Transaction.RunVoid(() =>
            {
                status.Dispose();

                throw new InvalidOperationException("The test fails this transaction.");
            }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(op.IsCanceled("a")).IsTrue();
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 0);
        await Assert.That(op.HasStarted("b")).IsFalse();

        sourceStreamSink.Send("c");

        await Assert.That(Transaction.Run(trackedCell.Sample).Count)
            .IsEqualTo(0)
            .Because("the pipeline stays disposed");
    }

    // A start hook can fail the transaction of a disposal before its body runs. Before, the pipeline
    // stayed live after that call, and each later Dispose did nothing. The pipeline must stay live
    // after the call that failed, and the next Dispose must stop it.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Dispose_WhoseTransactionAStartHookFails_LeavesThePipelineLiveAndTheNextDisposeStopsIt(
        bool cancelOnDispose)
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: Stream.CreateSink<string>(),
                errorsStreamSink: Stream.CreateSink<Exception>(),
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelOnDispose: cancelOnDispose);

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;
        InvalidOperationException failure = new("The start hook throws.");

        sourceStreamSink.Send("a");

        using (Transaction.OnStart(() => throw failure))
        {
            await Assert.That(status.Dispose).ThrowsExactly<InvalidOperationException>();
        }

        sourceStreamSink.Send("b");

        await Assert.That(op.HasStarted("b")).IsTrue().Because("the call that failed did not dispose the pipeline");
        await Assert.That(op.IsCanceled("a")).IsFalse();

        status.Dispose();
        sourceStreamSink.Send("c");

        await Assert.That(op.HasStarted("c")).IsFalse().Because("the second call disposed the pipeline");
        await Assert.That(op.IsCanceled("a")).IsEqualTo(cancelOnDispose);
        await Assert.That(op.IsCanceled("b")).IsEqualTo(cancelOnDispose);

        op.Release(input: "a", result: "A");
        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 0);
    }

    // A disposal in a transaction that a listener fails. The first listener throws before the
    // trigger comes, and the second one throws after it. The disposal cancels in each condition.
    //
    // The token of an item changes after the release of the lock. Thus, at the throw it reads as
    // not canceled on each side of the trigger. Before, it read as canceled after the trigger, and
    // this test used that to show the side. The record of the cancel shows the side now, and only
    // SodaFlow.Core.Async.Tests can read it. See
    // Dispose_InsideATransactionThatAListenerFails_RecordsTheCancelOnlyAfterTheTrigger there.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Dispose_InsideATransactionThatAListenerFails_StillCancels(bool throwAfterTheTrigger)
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();
        ControlledOperation<string, string> op = new();
        List<bool> canceledAtTheThrow = [];

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelOnDispose: true);

        // A listener on the sink gets its firing when the transaction sends, which is before each
        // listener below a node. Two maps put a listener after the listener of the trigger, which
        // is one node below its sink.
        Stream<int> throwsHereStream =
            throwAfterTheTrigger ? otherStreamSink.Map(static v => v).Map(static v => v) : otherStreamSink;

        using IListener throwsListener =
            throwsHereStream.Listen(_ =>
            {
                canceledAtTheThrow.Add(op.IsCanceled("a"));

                throw new InvalidOperationException("The test fails this transaction.");
            });

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        await Assert.That(() => Transaction.RunVoid(() =>
            {
                status.Dispose();
                otherStreamSink.Send(1);
            }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(canceledAtTheThrow)
            .IsEquivalentTo(expected: [false], ordering: CollectionOrdering.Matching)
            .Because("the token of an item changes only after the release of the lock");

        await Assert.That(op.IsCanceled("a")).IsTrue();
    }

    // The disposal removes the listeners of the two cancellation streams when the trigger comes,
    // and not before. After the disposal, code of this pipeline must not get a send on a stream of
    // the caller. The key throws from its hash code, which the listener of cancelMatching reads.
    // Thus, a listener that stays makes the send throw.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Dispose_InsideATransaction_RemovesTheListenersOfTheCancellationStreams(bool cancelOnDispose)
    {
        StreamSink<ThrowingKey> sourceStreamSink = Stream.CreateSink<ThrowingKey>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        StreamSink<IReadOnlyCollection<ThrowingKey>> cancelMatchingStreamSink =
            Stream.CreateSink<IReadOnlyCollection<ThrowingKey>>();

        TaskCompletionSource<string> gate = new();

        AsyncMapStatus<ThrowingKey> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: async (_, factory, _) => factory.FromValue(await gate.Task.ConfigureAwait(false)),
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelMatchingStream: cancelMatchingStreamSink,
                cancelOnDispose: cancelOnDispose);

        ThrowingKey key = new();
        sourceStreamSink.Send(key);

        await Assert.That(() => cancelMatchingStreamSink.Send([key]))
            .ThrowsExactly<InvalidOperationException>()
            .Because("before the disposal, the listener reads the hash code of the key");

        Transaction.RunVoid(status.Dispose);

        await Assert.That(() => cancelMatchingStreamSink.Send([key])).ThrowsNothing();

        gate.TrySetResult("done");
    }

    // The same disposal with no transaction open, for the path that did not change.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Dispose_RemovesTheListenersOfTheCancellationStreams(bool cancelOnDispose)
    {
        StreamSink<ThrowingKey> sourceStreamSink = Stream.CreateSink<ThrowingKey>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        StreamSink<IReadOnlyCollection<ThrowingKey>> cancelMatchingStreamSink =
            Stream.CreateSink<IReadOnlyCollection<ThrowingKey>>();

        TaskCompletionSource<string> gate = new();

        AsyncMapStatus<ThrowingKey> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: async (_, factory, _) => factory.FromValue(await gate.Task.ConfigureAwait(false)),
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelMatchingStream: cancelMatchingStreamSink,
                cancelOnDispose: cancelOnDispose);

        ThrowingKey key = new();
        sourceStreamSink.Send(key);

        status.Dispose();

        await Assert.That(() => cancelMatchingStreamSink.Send([key])).ThrowsNothing();

        gate.TrySetResult("done");
    }

    // A send throws in a callback. Thus, a disposal there that cancels does not send in the
    // transaction, and sends the trigger after it. Before, the disposal threw, and the throw failed
    // the transaction of the caller.
    [Test]
    public async Task Dispose_InACallback_WithCancelOnDisposeTrue_DoesNotThrowAndCancelsAfterTheTransaction()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Queue(),
                cancelOnDispose: true);

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;

        using IListener disposesListener = otherStreamSink.Listen(_ => status.Dispose());

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        await Assert.That(() => otherStreamSink.Send(1)).ThrowsNothing();

        await Assert.That(op.IsCanceled("a")).IsTrue();
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 0);
        await Assert.That(op.HasStarted("b")).IsFalse();
        await Assert.That(received.Count).IsEqualTo(0);

        sourceStreamSink.Send("c");

        await Assert.That(Transaction.Run(trackedCell.Sample).Count)
            .IsEqualTo(0)
            .Because("the pipeline stays disposed");

        listener.Dispose();
    }

    // The same disposal in a transaction that a listener after it fails. The trigger goes after the
    // transaction in each condition, thus the disposal cancels also here.
    [Test]
    public async Task Dispose_InACallbackOfATransactionThatFails_StillCancels()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelOnDispose: true);

        // The listener on the sink runs before the listener below the two maps. See
        // Dispose_InsideATransactionThatAListenerFails_StillCancels.
        using IListener disposesListener = otherStreamSink.Listen(_ => status.Dispose());

        using IListener throwsListener =
            otherStreamSink.Map(static v => v)
                .Map(static v => v)
                .Listen(static _ => throw new InvalidOperationException("The test fails this transaction."));

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        await Assert.That(() => otherStreamSink.Send(1))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("The test fails this transaction.");

        await Assert.That(op.IsCanceled("a")).IsTrue();
    }

    // A disposal that does not cancel sends nothing. Thus, it is legal in a callback, where a send
    // throws.
    [Test]
    public async Task Dispose_InACallback_WithCancelOnDisposeFalse_DoesNotThrowAndCancelsNothing()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelOnDispose: false);

        using IListener disposesListener = otherStreamSink.Listen(_ => status.Dispose());

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        await Assert.That(() => otherStreamSink.Send(1)).ThrowsNothing();
        await Assert.That(op.IsCanceled("a")).IsFalse();

        op.Release(input: "a", result: "A");

        TestUtil.WaitUntil(() => received.Count == 1);
        await Assert.That(received).IsEquivalentTo(expected: ["A"], ordering: CollectionOrdering.Matching);

        listener.Dispose();
    }

    [Test]
    public async Task FailedOperationPublishesToErrors()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        InvalidOperationException thrown = new("boom");
        List<Exception> received = [];
        IListener listener = errorsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: (_, _, _) => Task.FromException<MapAsyncResult<string>>(thrown),
                strategy: AsyncConcurrencyStrategy.Parallel());

        sourceStreamSink.Send("hello");
        TestUtil.WaitUntil(() => received.Count == 1);
        await Assert.That(received[0]).IsSameReferenceAs(thrown);

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task ItemsAndIsRunning_ReflectQueuedAndRunningStatus()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Queue());

        await Assert.That(status.IsRunningCell.Sample()).IsFalse();
        await Assert.That(status.ItemsCell.Sample().Count).IsEqualTo(0);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => op.HasStarted("a"));
        TestUtil.WaitUntil(() => status.IsRunningCell.Sample());

        AsyncItemsSnapshot<string> items = status.ItemsCell.Sample();
        await Assert.That(items.Count).IsEqualTo(2);

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => op.HasStarted("b"));
        op.Release(input: "b", result: "B");

        TestUtil.WaitUntil(() => status.ItemsCell.Sample().Count == 0);
        await Assert.That(status.IsRunningCell.Sample()).IsFalse();

        status.Dispose();
    }

    [Test]
    public async Task NonGenericStatus_GivesIsRunningAndDisposalWithoutTheInputType()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        // The type on the left is the point of this test: a caller that reads IsRunningCell and
        // disposes the pipeline does not name the input type.
        AsyncMapStatus status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Queue());

        await Assert.That(status.IsRunningCell.Sample()).IsFalse();

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));
        TestUtil.WaitUntil(() => status.IsRunningCell.Sample());

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => !status.IsRunningCell.Sample());

        status.Dispose();

        // A second disposal does nothing, which the base must keep true now that it holds
        // Dispose.
        status.Dispose();
    }

    [Test]
    public async Task Construct_RunsInTheTransactionThatSendsTheResult()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);
        bool? inTransaction = null;

        AsyncMapStatus status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: (v, factory, _) =>
                    Task.FromResult(
                        factory.Construct(() =>
                        {
                            inTransaction = Transaction.IsActive();

                            return v.ToUpperInvariant();
                        })),
                strategy: AsyncConcurrencyStrategy.Parallel());

        sourceStreamSink.Send("hello");
        TestUtil.WaitUntil(() => received.Count == 1);

        // A result that holds a cell or a stream needs this, and it is the cause for a
        // constructor and not a value in the operation.
        await Assert.That(inTransaction).IsTrue();
        await Assert.That(received[0]).IsEqualTo("HELLO");

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task Construct_DoesNotRunWhenTheStrategyDoesNotPublish()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);
        DropEverythingStrategy strategy = new();
        List<string> constructions = [];

        AsyncMapStatus status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: (v, factory, _) =>
                    Task.FromResult(
                        factory.Construct(() =>
                        {
                            lock (constructions)
                            {
                                constructions.Add(v);
                            }

                            return v;
                        })),
                strategy: strategy);

        sourceStreamSink.Send("hello");
        TestUtil.WaitUntil(() => strategy.Completions.Count == 1);

        await Assert.That(received.Count).IsEqualTo(0);
        await Assert.That(constructions.Count).IsEqualTo(0);

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task Construct_DoesNotRunForAnItemThatACancellationStopped()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();
        List<string> received = [];
        List<Exception> failures = [];
        IListener resultsListener = resultsStreamSink.Listen(received.Add);
        IListener errorsListener = errorsStreamSink.Listen(failures.Add);
        AlwaysStartStrategy<Unit> strategy = new();
        ManualResetEventSlim release = new(false);
        List<string> constructions = [];

        // The operation ignores its token and returns a constructor, thus the cancellation and
        // not the operation is what stops the result here.
        AsyncMapStatus status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: (v, factory, _) =>
                    Task.Run(
                        function: () =>
                        {
                            release.Wait(millisecondsTimeout: 5000);

                            return factory.Construct(() =>
                            {
                                lock (constructions)
                                {
                                    constructions.Add(v);
                                }

                                return v;
                            });
                        },
                        cancellationToken: CancellationToken.None),
                strategy: strategy,
                cancelAllStream: cancelAllStreamSink);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => status.IsRunningCell.Sample());

        cancelAllStreamSink.Send(Unit.Value);
        release.Set();
        TestUtil.WaitUntil(() => strategy.Completions.Count == 1);

        await Assert.That(strategy.Completions[0]).IsEqualTo("canceled");
        await Assert.That(received.Count).IsEqualTo(0);
        await Assert.That(failures.Count).IsEqualTo(0);
        await Assert.That(constructions.Count).IsEqualTo(0);

        status.Dispose();
        resultsListener.Dispose();
        errorsListener.Dispose();
    }

    [Test]
    public async Task Construct_AThrowPublishesToErrorsAndNoResult()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        InvalidOperationException thrown = new("boom");
        List<string> received = [];
        List<Exception> failures = [];
        IListener resultsListener = resultsStreamSink.Listen(received.Add);
        IListener errorsListener = errorsStreamSink.Listen(failures.Add);

        AsyncMapStatus status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: (_, factory, _) => Task.FromResult(factory.Construct(() => throw thrown)),
                strategy: AsyncConcurrencyStrategy.Parallel());

        sourceStreamSink.Send("hello");
        TestUtil.WaitUntil(() => failures.Count == 1);

        await Assert.That(failures[0]).IsSameReferenceAs(thrown);
        await Assert.That(received.Count).IsEqualTo(0);

        status.Dispose();
        resultsListener.Dispose();
        errorsListener.Dispose();
    }

    [Test]
    public async Task OnCompleted_SeesHowTheOperationEnded()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        AlwaysStartStrategy<Unit> strategy = new();

        AsyncMapStatus status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: static (v, factory, _) =>
                    v == "fail"
                        ? Task.FromException<MapAsyncResult<string>>(new InvalidOperationException("no"))
                        : Task.FromResult(factory.FromValue(v)),
                strategy: strategy);

        sourceStreamSink.Send("ok");
        TestUtil.WaitUntil(() => strategy.Completions.Count == 1);

        sourceStreamSink.Send("fail");
        TestUtil.WaitUntil(() => strategy.Completions.Count == 2);

        // The strategy reads how the operation ended and never a result.
        await Assert.That(strategy.Completions)
            .IsEquivalentTo(expected: ["succeeded", "failed:no"], ordering: CollectionOrdering.Matching);

        status.Dispose();
    }

    [Test]
    public async Task Admit_SeesTheQueueWithoutTheIncomingItem()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        QueueFromTrackedStrategy strategy = new();

        AsyncMapStatus status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: strategy);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => strategy.AdmitSaw.Count == 2);

        sourceStreamSink.Send("c");
        TestUtil.WaitUntil(() => strategy.AdmitSaw.Count == 3);

        // The first admission sees an empty pipeline. The second sees the first item Running,
        // and no call sees the value that it is admitting.
        await Assert.That(strategy.AdmitSaw)
            .IsEquivalentTo(
                expected: [string.Empty, "a:R", "a:R,b:Q"],
                ordering: CollectionOrdering.Matching);

        status.Dispose();
    }

    [Test]
    public async Task OnCompleted_SeesTheQueueWithoutTheItemThatEnds()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        QueueFromTrackedStrategy strategy = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: strategy);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));
        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => strategy.AdmitSaw.Count == 2);

        // This strategy keeps no queue of its own. It takes the next item out of the list that
        // the pipeline gives it, which is the point of the test.
        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => op.HasStarted("b"));

        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => received.Count == 2);

        // The pipeline takes the item that ends out of the list before it calls OnCompleted, thus
        // the first call sees only the item behind it, and the second call sees an empty list.
        await Assert.That(strategy.CompletedSaw)
            .IsEquivalentTo(expected: ["b:Q", string.Empty], ordering: CollectionOrdering.Matching);

        await Assert.That(received)
            .IsEquivalentTo(expected: ["A", "B"], ordering: CollectionOrdering.Matching);

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task AResultAndTheQueueEditForItAreOneTransaction()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        // Snapshot reads the cell as it was at the start of the transaction that carries the result.
        // The removal of the item and the send of its result are one transaction. Thus, this sees
        // the queue before that removal, with the item in it. Where the send comes in a different
        // transaction, the cell holds the removal and this sees an empty queue. A graph that reads
        // the queue and the result together must not see two instants for one end.
        List<string> seen = [];

        // The closure below reads this cell and not `status`. A closure over `status` reads it
        // after the disposal at the end of this method.
        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;

        IListener probeListener =
            Transaction.Run(() =>
                resultsStreamSink
                    .Snapshot(
                        cell: trackedCell,
                        f: static (r, items) => r + " with queue of " + items.Count)
                    .Listen(seen.Add));

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => seen.Count == 1);

        await Assert.That(seen)
            .IsEquivalentTo(expected: ["A with queue of 1"], ordering: CollectionOrdering.Matching)
            .Because("the edit of the queue for an end is in the transaction that sends its result");

        probeListener.Dispose();
        status.Dispose();
    }

    [Test]
    public async Task TwoOperationsThatEndInOneTransaction_GiveOneDecisionForEach()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        AlwaysStartStrategy<string> strategy = new();
        List<string> published = [];
        IListener listener = resultsStreamSink.Listen(published.Add);

        // One send releases the gate of each operation. A TaskCompletionSource runs its
        // continuations on the thread that completes it. Thus, the two operations end in the
        // transaction of this send, and no end here is a cancellation.
        StreamSink<Unit> batchAnsweredStreamSink = Stream.CreateSink<Unit>();

        IListener batchListener =
            batchAnsweredStreamSink.Listen(_ =>
            {
                op.Release(input: "a", result: "A");
                op.Release(input: "b", result: "B");
            });

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: strategy);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => op.HasStarted("a") && op.HasStarted("b"));

        batchAnsweredStreamSink.Send(Unit.Value);

        TestUtil.WaitUntil(() => Transaction.Run(status.ItemsCell.Sample).Count == 0);
        TestUtil.WaitUntil(() => published.Count == 2);
        Thread.Sleep(100);

        List<string> endedSaw;

        lock (strategy.EndedSaw)
        {
            endedSaw = [.. strategy.EndedSaw];
        }

        // Each of these ends sends a result, thus each one gets a decision of its own. A stream
        // carries one value for each transaction. The edit of the queue for an end also belongs in
        // the transaction that sends its result. Thus, one such end is the most that a transaction
        // can hold. A canceled end sends nothing, and the pipeline collects only those in a list.
        await Assert.That(endedSaw)
            .IsEquivalentTo(
                expected: ["completed:a", "completed:b"],
                ordering: CollectionOrdering.Matching)
            .Because("an end that sends a result goes to OnCompleted, alone in its decision");

        await Assert.That(published)
            .IsEquivalentTo(expected: ["A", "B"], ordering: CollectionOrdering.Matching)
            .Because("each result reaches the stream, in the sequence of the admissions");

        status.Dispose();
        batchListener.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task Execute_GivesTheResultAndPublishesTheSameValue()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> published = [];
        IListener listener = resultsStreamSink.Listen(published.Add);

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        Task<string> task = status.Execute("a");

        TestUtil.WaitUntil(() => op.HasStarted("a"));
        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(task.Status).IsEqualTo(TaskStatus.RanToCompletion);
        await Assert.That(await task).IsEqualTo("A");

        await Assert.That(published)
            .IsEquivalentTo(expected: ["A"], ordering: CollectionOrdering.Matching)
            .Because("the value of the Task is the value that the results stream gets");

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task Execute_CarriesTheExceptionOfTheOperation()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        InvalidOperationException thrown = new("boom");
        List<Exception> reported = [];
        IListener listener = errorsStreamSink.Listen(reported.Add);

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        Task<string> task = status.Execute("a");

        TestUtil.WaitUntil(() => op.HasStarted("a"));
        op.Fail(input: "a", error: thrown);
        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(task.IsFaulted).IsTrue();
        await Assert.That(task.Exception?.InnerException).IsSameReferenceAs(thrown);

        TestUtil.WaitUntil(() => reported.Count == 1);

        await Assert.That(reported[0])
            .IsSameReferenceAs(thrown)
            .Because("the errors stream gets the same exception that the Task carries");

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task Execute_IsCanceledByACancellation()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelAllStream: cancelAllStreamSink);

        Task<string> task = status.Execute("a");

        TestUtil.WaitUntil(() => op.HasStarted("a"));
        cancelAllStreamSink.Send(Unit.Value);
        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(task.IsCanceled)
            .IsTrue()
            .Because("a cancellation of the value cancels the Task of Execute");

        status.Dispose();
    }

    [Test]
    public async Task Execute_IsCanceledWhereTheStrategyDoesNotPublish()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: new DropEverythingStrategy());

        Task<string> task = status.Execute("a");

        TestUtil.WaitUntil(() => op.HasStarted("a"));
        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(task.IsCanceled)
            .IsTrue()
            .Because("a strategy that does not publish says that no code wants the result");

        status.Dispose();
    }

    [Test]
    public async Task Execute_IsCanceledWhereTheStrategyRefusesTheValue()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: new RefuseEverythingStrategy());

        Task<string> task = status.Execute("a");

        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(task.IsCanceled)
            .IsTrue()
            .Because("the cancel of a refused value ends it, and that end answers the Task");

        await Assert.That(op.HasStarted("a")).IsFalse().Because("a refused value runs no operation");

        status.Dispose();
    }

    // A refused value ends. Without that end, its entry stays in the items with the Queued status,
    // one entry for each refused value, until the disposal of the pipeline.
    [Test]
    public async Task ARefusedValue_LeavesTheItems()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: new RefuseEverythingStrategy());

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        Task<string> c = status.Execute("c");
        TestUtil.WaitUntil(() => c.IsCompleted);

        await Assert.That(Transaction.Run(status.ItemsCell.Sample)).IsEmpty();
        await Assert.That(c.IsCanceled).IsTrue();

        status.Dispose();
    }

    // The Task of a refused value gets its answer when the transaction that ends the value commits,
    // as each other answer of a Task does. That transaction comes after the transaction of the
    // admission. Before the first of these two rules, the admission step canceled the Task in its
    // transaction. Thus, a listener of that transaction found a Task that was complete.
    [Test]
    public async Task Execute_WhereTheStrategyRefusesTheValue_CancelsTheTaskAtTheCommitAndNotBefore()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: new RefuseEverythingStrategy());

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;
        Func<string, Task<string>> execute = status.Execute;
        Task<string>? task = null;
        List<bool> completedInTheAdmission = [];

        // The refused value enters the queue with the Queued status, thus ItemsCell updates in the
        // transaction of the admission, and this listener runs in it. It runs a second time in the
        // transaction that ends the value.
        IListener probeListener =
            Transaction.Run(() =>
                trackedCell.Updates().Listen(_ => completedInTheAdmission.Add(task is { IsCompleted: true })));

        // Execute in a transaction, thus the Task exists before its admission runs.
        Transaction.RunVoid(() => task = execute("a"));

        Task<string> started = task ?? throw new InvalidOperationException("Execute gave no Task.");

        TestUtil.WaitUntil(() => started.IsCompleted);

        await Assert.That(completedInTheAdmission)
            .IsEquivalentTo(expected: [false, false], ordering: CollectionOrdering.Matching)
            .Because("the Task gets its answer at the commit of the end");

        await Assert.That(started.IsCanceled).IsTrue();

        probeListener.Dispose();
        status.Dispose();
    }

    // The admission of an Execute value runs in a transaction of its own, and a listener can fail
    // that transaction. The value then does not enter the queue, and the release of the admission
    // cancels the Task. That holds for a value that the strategy refuses and for a value that it
    // starts.
    [Test]
    public async Task Execute_WhereTheTransactionOfTheAdmissionFails_CancelsTheTaskAndAdmitsNothing()
    {
        foreach (bool refuses in new[] { true, false })
        {
            StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
            StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
            StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
            ControlledOperation<string, string> op = new();

            AsyncMapStatus<string, string> status =
                sourceStreamSink.MapAsync(
                    resultsStreamSink: resultsStreamSink,
                    errorsStreamSink: errorsStreamSink,
                    handleException: TestUtil.Unexpected,
                    operation: op.Operation,
                    strategy: refuses ? new RefuseEverythingStrategy() : AsyncConcurrencyStrategy.Parallel());

            Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;
            Func<string, Task<string>> execute = status.Execute;
            Task<string>? task = null;

            IListener throwerListener =
                Transaction.Run(() =>
                    trackedCell.Updates()
                        .Listen(static _ =>
                            throw new InvalidOperationException("The test fails this transaction.")));

            await Assert.That(() => Transaction.RunVoid(() => task = execute("a")))
                .ThrowsExactly<InvalidOperationException>();

            Task<string> started = task ?? throw new InvalidOperationException("Execute gave no Task.");

            TestUtil.WaitUntil(() => started.IsCompleted);

            await Assert.That(started.IsCanceled).IsTrue();
            await Assert.That(op.HasStarted("a")).IsFalse();
            await Assert.That(Transaction.Run(trackedCell.Sample)).IsEmpty();

            throwerListener.Dispose();
            status.Dispose();
        }
    }

    // With no transaction open, Execute opens the transaction of the admission. A listener can fail
    // that transaction while it propagates. Before, the throw went to the caller of Execute, and the
    // Task never ended. Each overload must give a canceled Task, and handleException must get the
    // throw.
    [Test]
    [Arguments(false, 0)]
    [Arguments(false, 1)]
    [Arguments(false, 2)]
    [Arguments(true, 0)]
    [Arguments(true, 1)]
    [Arguments(true, 2)]
    public async Task Execute_WithNoTransactionOpen_WhereTheTransactionOfTheAdmissionFails_CancelsTheTaskAndReports(
        bool refuses,
        int overload)
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        ControlledOperation<string, string> op = new();
        ConcurrentQueue<Exception> handled = [];

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: Stream.CreateSink<string>(),
                errorsStreamSink: Stream.CreateSink<Exception>(),
                handleException: handled.Enqueue,
                operation: op.Operation,
                strategy: refuses ? new RefuseEverythingStrategy() : AsyncConcurrencyStrategy.Parallel());

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;
        InvalidOperationException failure = new("The test fails this transaction.");

        IListener throwerListener = Transaction.Run(() => trackedCell.Updates().Listen(_ => throw failure));

        Task task =
            overload switch
            {
                0 => status.Execute("a"),
                1 => status.Execute(Cell.Constant("a")),
                _ => status.Execute(Cell.Constant(Maybe.Some("a")))
            };

        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(task.IsCanceled).IsTrue();
        await Assert.That(handled).IsEquivalentTo(expected: new Exception[] { failure });
        await Assert.That(op.HasStarted("a")).IsFalse();
        await Assert.That(Transaction.Run(trackedCell.Sample)).IsEmpty();

        throwerListener.Dispose();
        status.Dispose();
    }

    // The transaction that Execute opens can commit, and then a posted action of that transaction can
    // throw. The value is then in the queue, and its operation runs. Before, the pipeline took the
    // throw as a failed admission and canceled the Task. Each overload must give a Task that ends
    // with the item, and handleException must get the throw one time.
    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    public async Task Execute_WithNoTransactionOpen_WhereAPostedActionThrowsAfterTheAdmission_EndsTheTaskWithTheItem(
        int overload)
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        ControlledOperation<string, string> op = new();
        ConcurrentQueue<Exception> handled = [];
        List<string> published = [];

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: Stream.CreateSink<Exception>(),
                handleException: handled.Enqueue,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        IListener resultsListener = resultsStreamSink.Listen(published.Add);
        InvalidOperationException failure = new("The posted action throws.");
        int posts = 0;

        // Only the transaction of the admission posts the action, because only that transaction
        // gives the first update of the items.
        IListener posterListener =
            Transaction.Run(() =>
                status.ItemsCell.Updates()
                    .Listen(_ =>
                    {
                        if (Interlocked.Increment(ref posts) == 1)
                        {
                            Transaction.Post(() => throw failure);
                        }
                    }));

        Task<string> task =
            overload switch
            {
                0 => status.Execute("a"),
                1 => status.Execute(Cell.Constant("a")),
                _ => SomeOrNone(status.Execute(Cell.Constant(Maybe.Some("a"))))
            };

        await Assert.That(handled).IsEquivalentTo(expected: new Exception[] { failure });
        await Assert.That(op.HasStarted("a")).IsTrue();
        await Assert.That(task.IsCompleted).IsFalse().Because("the item of the value runs");

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(task.IsCanceled).IsFalse();
        await Assert.That(await task).IsEqualTo("A");
        await Assert.That(published).IsEquivalentTo(expected: ["A"], ordering: CollectionOrdering.Matching);
        await Assert.That(handled.Count).IsEqualTo(1);

        posterListener.Dispose();
        resultsListener.Dispose();
        status.Dispose();

        return;

        static async Task<string> SomeOrNone(Task<Maybe<string>> maybeTask) =>
            (await maybeTask.ConfigureAwait(false)).Match(onSome: static s => s, onNone: static () => "none");
    }

    [Test]
    public async Task Execute_IsCanceledAfterADisposal()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        status.Dispose();

        Task<string> task = status.Execute("a");

        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(task.IsCanceled)
            .IsTrue()
            .Because("a disposed pipeline admits no value, thus the Task cannot give a result");

        await Assert.That(op.HasStarted("a")).IsFalse();
    }

    // The pipeline posts the start of an operation from the transaction that admits its value.
    // Here that transaction is the one of a posted action, and a listener fails it. The value
    // does not enter the queue, thus its operation must not start.
    [Test]
    public async Task ASourceValue_InAPostedActionWhoseTransactionFails_StartsNoOperation()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;
        IListener throwerListener = TestUtil.ThrowAfterThePipeline(sourceStreamSink);

        await Assert.That(() => Transaction.RunVoid(() => Transaction.Post(() => sourceStreamSink.Send("a"))))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(Transaction.Run(trackedCell.Sample)).IsEmpty();
        await Assert.That(op.HasStarted("a")).IsFalse();

        status.Dispose();
        throwerListener.Dispose();
    }

    // Execute posts the admission of its value, with a release that cancels its Task. A posted
    // action that calls Execute and then throws takes that admission with it. The value does not
    // enter the queue, and the release cancels the Task.
    [Test]
    public async Task Execute_InAPostedActionThatThrows_AdmitsNothingAndCancelsItsTask()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;
        List<Task<string>> tasks = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                    Transaction.Post(() =>
                    {
                        // ReSharper disable once AccessToDisposedClosure - the assertion runs the lambda before
                        // the disposal.
                        tasks.Add(status.Execute("a"));

                        throw new InvalidOperationException("post");
                    })))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(tasks.Single().IsCanceled).IsTrue();
        await Assert.That(Transaction.Run(trackedCell.Sample)).IsEmpty();
        await Assert.That(op.HasStarted("a")).IsFalse();

        status.Dispose();
    }

    [Test]
    public async Task Execute_ObeysTheStrategy()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Queue());

        Task<string> first = status.Execute("a");

        TestUtil.WaitUntil(() => op.HasStarted("a"));

        Task<string> second = status.Execute("b");

        Thread.Sleep(100);

        await Assert.That(op.HasStarted("b"))
            .IsFalse()
            .Because("the Queue strategy holds the second value while the first one runs");

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => op.HasStarted("b"));

        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => first.IsCompleted && second.IsCompleted);

        await Assert.That(await first).IsEqualTo("A");
        await Assert.That(await second).IsEqualTo("B");

        status.Dispose();
    }

    [Test]
    public async Task Execute_AndTheSourceStreamShareOneQueue()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> published = [];
        IListener listener = resultsStreamSink.Listen(published.Add);

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Queue());

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;

        // A value from the source stream starts, and an Execute value is second in the queue. The
        // two use one stream, thus this shows that the merge of the two keeps each value.
        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        Task<string> second = status.Execute("b");
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 2);

        await Assert.That(op.HasStarted("b"))
            .IsFalse()
            .Because("the Execute value obeys the same queue as a value from the source stream");

        // A third value from the source stream, behind the Execute value.
        sourceStreamSink.Send("c");
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 3);

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => op.HasStarted("b"));

        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => op.HasStarted("c"));

        op.Release(input: "c", result: "C");
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 0);

        await Assert.That(await second)
            .IsEqualTo("B")
            .Because("the Task of Execute gives the result of its own value");

        TestUtil.WaitUntil(() => published.Count == 3);

        await Assert.That(published)
            .IsEquivalentTo(expected: ["A", "B", "C"], ordering: CollectionOrdering.Matching)
            .Because("each value reaches the results stream, in the sequence of the admissions");

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task ExecuteWithACell_ReadsTheValueThatTheCellHasAtTheSend()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        CellSink<string> inputCellSink = Cell.CreateSink("a");
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        Task<string> task = status.Execute(inputCellSink);

        TestUtil.WaitUntil(() => op.HasStarted("a"));

        // The value is in the pipeline now. A new value of the cell does not go to that item,
        // because the read was in the transaction of the send.
        inputCellSink.Send("b");
        Thread.Sleep(100);

        await Assert.That(op.HasStarted("b"))
            .IsFalse()
            .Because("a new value of the cell does not enter the pipeline");

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(await task)
            .IsEqualTo("A")
            .Because("the pipeline admits the value that the cell had at the send");

        status.Dispose();
    }

    [Test]
    public async Task ExecuteWithACell_ReadsTheCellAgainForEachCall()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        CellSink<string> inputCellSink = Cell.CreateSink("a");
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        Task<string> first = status.Execute(inputCellSink);
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        inputCellSink.Send("b");

        Task<string> second = status.Execute(inputCellSink);
        TestUtil.WaitUntil(() => op.HasStarted("b"));

        op.Release(input: "a", result: "A");
        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => first.IsCompleted && second.IsCompleted);

        await Assert.That(await first).IsEqualTo("A");

        await Assert.That(await second)
            .IsEqualTo("B")
            .Because("each call reads the cell again, at its own send");

        status.Dispose();
    }

    [Test]
    public async Task ExecuteWithACell_ReadsTheCellInTheTransactionOfTheSend()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        CellSink<string> inputCellSink = Cell.CreateSink("a");
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        // The closure below reads this delegate and not `status`. A closure over `status` reads it
        // after the disposal at the end of this method.
        Func<Cell<string>, Task<string>> execute = status.Execute;

        // One transaction gives the cell a new value and then calls Execute. A Sample in that
        // transaction gives "a", which is the value from the start of it. The call defers, thus the
        // read is in a new transaction, where the cell holds "b". This is what separates a read
        // in the transaction of the send from a read at the call.
        Task<string> task = InOneTransaction();

        TestUtil.WaitUntil(() => op.HasStarted("b"));

        await Assert.That(op.HasStarted("a"))
            .IsFalse()
            .Because("the read is in the transaction of the send and not at the call");

        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(await task).IsEqualTo("B");

        status.Dispose();

        return;

        Task<string> InOneTransaction()
        {
            Task<string>? answer = null;

            Transaction.RunVoid(() =>
            {
                inputCellSink.Send("b");

                answer = execute(inputCellSink);
            });

            return answer ?? throw new InvalidOperationException("Execute gave no Task.");
        }
    }

    [Test]
    public async Task ExecuteWithACell_WithNoCell_Throws()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        // The closure below reads this delegate and not `status`. A closure over `status` reads it
        // after the disposal at the end of this method.
        Func<Cell<string>, Task<string>> execute = status.Execute;

        bool threw = false;

        try
        {
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            _ = execute(null!);
        }
        catch (ArgumentNullException)
        {
            threw = true;
        }

        status.Dispose();

        await Assert.That(threw).IsTrue().Because("a null cell has no value to read");
    }

    [Test]
    public async Task ExecuteWithAMaybeCell_WithSome_GivesSomeAndPublishesTheSameValue()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        CellSink<Maybe<string>> inputCellSink = Cell.CreateSink(Maybe.Some("a"));
        ControlledOperation<string, string> op = new();
        List<string> published = [];
        IListener listener = resultsStreamSink.Listen(published.Add);

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        Task<Maybe<string>> task = status.Execute(inputCellSink);

        TestUtil.WaitUntil(() => op.HasStarted("a"));
        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(await task).IsEqualTo(Maybe.Some("A"));

        await Assert.That(published)
            .IsEquivalentTo(expected: ["A"], ordering: CollectionOrdering.Matching)
            .Because("the value in the Task is the value that the results stream gets");

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task ExecuteWithAMaybeCell_WithNone_GivesNoneAndAdmitsNothing()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        CellSink<Maybe<string>> inputCellSink = Cell.CreateSink(Maybe<string>.None);
        ConcurrentQueue<string> started = new();
        List<string> published = [];
        List<IReadOnlyList<AsyncItem<string>>> itemUpdates = [];
        IListener publishedListener = resultsStreamSink.Listen(published.Add);

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: (v, factory, _) =>
                {
                    started.Enqueue(v);

                    return Task.FromResult(factory.FromValue(v.ToUpperInvariant()));
                },
                strategy: AsyncConcurrencyStrategy.Parallel());

        IListener itemsListener = status.ItemsCell.Updates().Listen(itemUpdates.Add);

        Task<Maybe<string>> task = status.Execute(inputCellSink);

        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(task.Status).IsEqualTo(TaskStatus.RanToCompletion);
        await Assert.That(await task).IsEqualTo(Maybe<string>.None);

        await Assert.That(started)
            .IsEmpty()
            .Because("a cell that holds None puts no value into the pipeline");

        await Assert.That(itemUpdates)
            .IsEmpty()
            .Because("the pipeline never tracks an item for a cell that holds None");

        await Assert.That(published).IsEmpty();

        status.Dispose();
        itemsListener.Dispose();
        publishedListener.Dispose();
    }

    [Test]
    public async Task ExecuteWithAMaybeCell_ReadsTheCellInTheTransactionOfTheSend()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        CellSink<Maybe<string>> inputCellSink = Cell.CreateSink(Maybe<string>.None);
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        // The closure below reads this delegate and not `status`. A closure over `status` reads it
        // after the disposal at the end of this method.
        Func<Cell<Maybe<string>>, Task<Maybe<string>>> execute = status.Execute;

        // A Sample in this transaction gives None, which is the value from the start of it. The
        // call defers, thus the read is in a new transaction, where the cell holds Some.
        Task<Maybe<string>> task = InOneTransaction();

        TestUtil.WaitUntil(() => op.HasStarted("b"));
        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(await task)
            .IsEqualTo(Maybe.Some("B"))
            .Because("the read is in the transaction of the send and not at the call");

        status.Dispose();

        return;

        Task<Maybe<string>> InOneTransaction()
        {
            Task<Maybe<string>>? answer = null;

            Transaction.RunVoid(() =>
            {
                inputCellSink.Send(Maybe.Some("b"));

                answer = execute(inputCellSink);
            });

            return answer ?? throw new InvalidOperationException("Execute gave no Task.");
        }
    }

    [Test]
    public async Task ExecuteWithAMaybeCell_TestsForNoneInTheTransactionOfTheSend()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        CellSink<Maybe<string>> inputCellSink = Cell.CreateSink(Maybe.Some("a"));
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        // The closure below reads this delegate and not `status`. A closure over `status` reads it
        // after the disposal at the end of this method.
        Func<Cell<Maybe<string>>, Task<Maybe<string>>> execute = status.Execute;

        // The opposite of the test above. A Sample in this transaction gives Some, but the cell
        // holds None in the transaction of the send. Thus, a test at the call admits "a", and a
        // test at the send admits nothing.
        Task<Maybe<string>> task = InOneTransaction();

        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(await task).IsEqualTo(Maybe<string>.None);

        await Assert.That(op.HasStarted("a"))
            .IsFalse()
            .Because("the test for None is in the transaction of the send and not at the call");

        status.Dispose();

        return;

        Task<Maybe<string>> InOneTransaction()
        {
            Task<Maybe<string>>? answer = null;

            Transaction.RunVoid(() =>
            {
                inputCellSink.Send(Maybe<string>.None);

                answer = execute(inputCellSink);
            });

            return answer ?? throw new InvalidOperationException("Execute gave no Task.");
        }
    }

    [Test]
    public async Task ExecuteWithAMaybeCell_IsCanceledAndDoesNotGiveNoneByACancellation()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();
        CellSink<Maybe<string>> inputCellSink = Cell.CreateSink(Maybe.Some("a"));
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelAllStream: cancelAllStreamSink);

        Task<Maybe<string>> task = status.Execute(inputCellSink);

        TestUtil.WaitUntil(() => op.HasStarted("a"));
        cancelAllStreamSink.Send(Unit.Value);
        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(task.IsCanceled)
            .IsTrue()
            .Because("None tells only that the cell held None, thus a cancellation stays a cancellation");

        status.Dispose();
    }

    [Test]
    public async Task ExecuteWithAMaybeCell_CarriesTheExceptionOfTheOperation()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        CellSink<Maybe<string>> inputCellSink = Cell.CreateSink(Maybe.Some("a"));
        ControlledOperation<string, string> op = new();
        InvalidOperationException thrown = new("boom");

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        Task<Maybe<string>> task = status.Execute(inputCellSink);

        TestUtil.WaitUntil(() => op.HasStarted("a"));
        op.Fail(input: "a", error: thrown);
        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(task.IsFaulted).IsTrue();
        await Assert.That(task.Exception?.InnerException).IsSameReferenceAs(thrown);

        status.Dispose();
    }

    [Test]
    public async Task ExecuteWithAMaybeCell_WithNoCell_Throws()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        // The closure below reads this delegate and not `status`. A closure over `status` reads it
        // after the disposal at the end of this method.
        Func<Cell<Maybe<string>>, Task<Maybe<string>>> execute = status.Execute;

        bool threw = false;

        try
        {
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            _ = execute(null!);
        }
        catch (ArgumentNullException)
        {
            threw = true;
        }

        status.Dispose();

        await Assert.That(threw).IsTrue().Because("a null cell has no value to read");
    }

    [Test]
    public async Task ExecuteWithAMaybeCell_WithNoStatus_Throws()
    {
        CellSink<Maybe<string>> inputCellSink = Cell.CreateSink(Maybe.Some("a"));

        bool threw = false;

        try
        {
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            _ = AsyncMapStatusExtensions.Execute<string, string>(status: null!, valueCell: inputCellSink);
        }
        catch (ArgumentNullException)
        {
            threw = true;
        }

        await Assert.That(threw).IsTrue().Because("an extension method can get a null receiver");
    }

    [Test]
    public async Task ExecuteWithAMaybeCell_WhereTheInputTypeIsMaybe_AdmitsNoneAsAValue()
    {
        StreamSink<Maybe<string>> sourceStreamSink = Stream.CreateSink<Maybe<string>>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        CellSink<Maybe<string>> inputCellSink = Cell.CreateSink(Maybe<string>.None);

        AsyncMapStatus<Maybe<string>, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: static (v, factory, _) =>
                    Task.FromResult(factory.FromValue(v.Match(onSome: static s => s, onNone: static () => "none"))),
                strategy: AsyncConcurrencyStrategy.Parallel());

        // Here the cell has the TInput of the pipeline, thus the instance overload takes the call.
        // That overload admits None as a value, and the Task gives TResult and not Maybe<TResult>.
        Task<string> task = status.Execute(inputCellSink);

        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(await task)
            .IsEqualTo("none")
            .Because("a pipeline whose input is a Maybe admits None as a value");

        status.Dispose();
    }

    [Test]
    public async Task ExecuteWithAMaybeCell_WhereTheInputTypeIsMaybe_TakesANestedMaybe()
    {
        StreamSink<Maybe<string>> sourceStreamSink = Stream.CreateSink<Maybe<string>>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        CellSink<Maybe<Maybe<string>>> someNoneCellSink = Cell.CreateSink(Maybe.Some(Maybe<string>.None));
        CellSink<Maybe<Maybe<string>>> noneCellSink = Cell.CreateSink(Maybe<Maybe<string>>.None);

        AsyncMapStatus<Maybe<string>, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: static (v, factory, _) =>
                    Task.FromResult(factory.FromValue(v.Match(onSome: static s => s, onNone: static () => "none"))),
                strategy: AsyncConcurrencyStrategy.Parallel());

        // Here the cell holds a Maybe of the TInput, thus the overload for a Maybe takes the call.
        Task<Maybe<string>> admitted = status.Execute(someNoneCellSink);
        Task<Maybe<string>> skipped = status.Execute(noneCellSink);

        TestUtil.WaitUntil(() => admitted.IsCompleted && skipped.IsCompleted);

        await Assert.That(await admitted)
            .IsEqualTo(Maybe.Some("none"))
            .Because("Some None admits the value None");

        await Assert.That(await skipped)
            .IsEqualTo(Maybe<string>.None)
            .Because("None admits nothing");

        status.Dispose();
    }

    [Test]
    public async Task Execute_RunsOneMapAsyncFromTheOperationOfAnother()
    {
        StreamSink<string> outerSourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> outerResultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> outerErrorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<string> innerSourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> innerResultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> innerErrorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> innerOp = new();
        List<string> outerPublished = [];
        IListener listener = outerResultsStreamSink.Listen(outerPublished.Add);

        // The inner pipeline runs one item at a time.
        AsyncMapStatus<string, string> inner =
            innerSourceStreamSink.MapAsync(
                resultsStreamSink: innerResultsStreamSink,
                errorsStreamSink: innerErrorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: innerOp.Operation,
                strategy: AsyncConcurrencyStrategy.Queue());

        // The closure below reads this delegate and not `inner`. A closure over `inner` reads it
        // after the disposal at the end of this method.
        Func<string, Task<string>> runInner = inner.Execute;

        // The operation of the outer pipeline drives the inner one and waits for each value. This
        // is the one position that Execute is for.
        AsyncMapStatus<string, string> outer =
            outerSourceStreamSink.MapAsync(
                resultsStreamSink: outerResultsStreamSink,
                errorsStreamSink: outerErrorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: async (value, factory, _) =>
                {
                    string first = await runInner(value + "1").ConfigureAwait(false);
                    string second = await runInner(value + "2").ConfigureAwait(false);

                    return factory.FromValue(first + second);
                },
                strategy: AsyncConcurrencyStrategy.Parallel());

        outerSourceStreamSink.Send("x");

        // The inner strategy holds the second value while the first one runs. Thus, the operation
        // of the outer pipeline waits for the queue of the inner one.
        TestUtil.WaitUntil(() => innerOp.HasStarted("x1"));

        await Assert.That(innerOp.HasStarted("x2"))
            .IsFalse()
            .Because("the inner queue holds the second value of the outer operation");

        innerOp.Release(input: "x1", result: "A");
        TestUtil.WaitUntil(() => innerOp.HasStarted("x2"));

        innerOp.Release(input: "x2", result: "B");
        TestUtil.WaitUntil(() => outerPublished.Count == 1);

        await Assert.That(outerPublished[0])
            .IsEqualTo("AB")
            .Because("the outer operation gets the result of each inner value");

        outer.Dispose();
        inner.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task Execute_WhereTheTransactionPropagationThrows_CancelsTheTask()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        // The closure below reads this delegate and not `status`. A closure over `status` reads it
        // after the disposal at the end of this method.
        Func<string, Task<string>> execute = status.Execute;

        // A throw while a transaction propagates reaches the catch in Close, which discards the
        // post queue of that transaction. The deferred admission of this value is in that queue,
        // thus it never runs. Execute asks the transaction to cancel the Task in that condition,
        // and without that the Task waits for an end that cannot come.
        //
        // A throw from the body of a transaction gives the same result by a different path: Apply
        // discards the transaction. The test after this one holds that.
        Task<string> task = InAThrowingTransaction();

        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(task.IsCanceled)
            .IsTrue()
            .Because("a transaction whose propagation throws discards the admission of this value");

        await Assert.That(op.HasStarted("a")).IsFalse().Because("the value never entered the pipeline");

        status.Dispose();

        return;

        Task<string> InAThrowingTransaction()
        {
            Task<string>? answer = null;

            // A listener that throws while this transaction propagates. That throw reaches the
            // catch in Close, which is the path that discards the post queue.
            StreamSink<int> otherStreamSink = Stream.CreateSink<int>();
            IListener badListener = otherStreamSink.Listen(static _ => throw new InvalidOperationException("listener"));

            try
            {
                Transaction.RunVoid(() =>
                {
                    answer = execute("a");

                    otherStreamSink.Send(1);
                });
            }
            catch (Exception e)
            {
                // The listener above is what throws, and this test is about the value that the
                // transaction dropped, and not about the exception.
                _ = e;
            }

            badListener.Dispose();

            return answer ?? throw new InvalidOperationException("Execute gave no Task.");
        }
    }

    // A throw from the body fails the transaction, as a throw from a listener does. The post
    // that carries the value goes with it, and its release cancels the Task. Before SodaFlow.Core
    // 6.0.0, a throw from the body closed the transaction, and the pipeline admitted the value.
    [Test]
    public async Task Execute_InATransactionWhoseBodyThrows_AdmitsNothingAndCancelsItsTask()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;
        List<Task<string>> tasks = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    // ReSharper disable once AccessToDisposedClosure - the assertion runs the lambda before
                    // the disposal.
                    tasks.Add(status.Execute("a"));

                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(tasks.Single().IsCanceled).IsTrue();
        await Assert.That(Transaction.Run(trackedCell.Sample)).IsEmpty();
        await Assert.That(op.HasStarted("a")).IsFalse();

        status.Dispose();
    }

    [Test]
    public async Task Execute_InsideATransaction_DefersTheAdmission()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        // The closure below reads this delegate and not `status`. A closure over `status` reads it
        // after the disposal at the end of this method.
        Func<string, Task<string>> execute = status.Execute;

        // An operation of a pipeline begins in the transaction that started it, because
        // StartOperation goes through PostImpl. Execute is for a call from such an operation, thus
        // it must work with a transaction open. It defers the admission to a transaction of its
        // own and does not throw.
        Task<string> task = InATransaction();

        TestUtil.WaitUntil(() => op.HasStarted("a"));
        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(await task)
            .IsEqualTo("A")
            .Because("a call with a transaction open admits the value after that transaction");

        status.Dispose();

        return;

        Task<string> InATransaction()
        {
            Task<string>? answer = null;

            Transaction.RunVoid(() => answer = execute("a"));

            return answer ?? throw new InvalidOperationException("Execute gave no Task.");
        }
    }

    [Test]
    public async Task Execute_TheContinuationDoesNotRunInATransaction()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Parallel());

        Task<string> task = status.Execute("a");

        TestUtil.WaitUntil(() => op.HasStarted("a"));

        // The pipeline answers the Task in the transaction that publishes. Where that answer runs
        // the continuation of an await on that thread, a send from the continuation joins that
        // transaction. It throws where the code is in a callback. ExecuteSynchronously asks for the
        // worst condition: the continuation runs on the thread that answers, if the Task permits.
        Task<bool> wasInTransaction =
            task.ContinueWith(
                continuationFunction: static _ => Transaction.IsActive(),
                cancellationToken: CancellationToken.None,
                continuationOptions: TaskContinuationOptions.ExecuteSynchronously,
                scheduler: TaskScheduler.Default);

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => wasInTransaction.IsCompleted);

        await Assert.That(await wasInTransaction)
            .IsFalse()
            .Because("the Task must not run its continuations in the transaction that publishes");

        status.Dispose();
    }

    [Test]
    public async Task AsyncStrategyResult_WithNoNextList_Throws() =>
        await Assert.That(new StrategyResultProbe().WithNullNext)
            .ThrowsExactly<ArgumentNullException>();

    [Test]
    public async Task AsyncStrategyStep_WithNoStartList_Throws() =>
        await Assert.That(new StrategyResultProbe().WithNullStart)
            .ThrowsExactly<ArgumentNullException>();

    [Test]
    public async Task ResultThatFeedsTheInputStartsTheNextItemInTheSameTransaction()
    {
        StreamSink<string> triggerStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        // The input depends on the result. Thus Flush publishes, the input fires, and Admit
        // runs in the transaction that Flush opened. The two read the queue, and the two must
        // see that the item which ends here does not count as an item that runs.
        Stream<string> inputStream =
            triggerStreamSink.OrElse(resultsStreamSink.Filter(static r => r.Length < 2).Map(static r => r + "x"));

        AsyncMapStatus<string> status =
            inputStream.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Queue());

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;

        triggerStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        // This is the assertion of the test. The result admits "ax" in the transaction that ends
        // "a". Where OnCompleted and Admit each read the queue from the start of that transaction,
        // the two find no item to start. OnCompleted finds nothing Queued, and Admit finds "a"
        // with the Running status. Thus, no code starts "ax", here or in a transaction after it.
        op.Release(input: "a", result: "a");
        TestUtil.WaitUntil(() => op.HasStarted("ax"));

        // The queue after that transaction. Two edits got to the cell by two paths here: Flush
        // sent one, and the transform that admitted "ax" returned one. The cell must keep the edit
        // that this pipeline made last, which is the admission. A cell that keeps the other one
        // holds an empty queue, and this assertion fails.
        await Assert.That(Transaction.Run(trackedCell.Sample).Select(static item => item.Value + ":" + item.Status))
            .IsEquivalentTo(expected: ["ax:Running"], ordering: CollectionOrdering.Matching)
            .Because("the queue should hold the item that the result admitted");

        op.Release(input: "ax", result: "ax");
        TestUtil.WaitUntil(() => received.Count == 2);

        await Assert.That(received)
            .IsEquivalentTo(expected: ["a", "ax"], ordering: CollectionOrdering.Matching);

        await Assert.That(Transaction.Run(trackedCell.Sample))
            .IsEmpty()
            .Because("the pipeline should hold nothing once the chain ends");

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task TheQueueAfterACompletionHoldsOnlyTheItemThatStarts()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsync(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategy.Queue());

        Cell<AsyncItemsSnapshot<string>> trackedCell = status.ItemsCell;

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));
        sourceStreamSink.Send("b");

        // One transaction removes "a" and promotes "b". The cell takes the value that this
        // pipeline made, thus the two edits get to it in the sequence that made them. A cell that
        // took the removals, then the additions, then the promotions can give a different answer.
        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => op.HasStarted("b"));

        IReadOnlyList<AsyncItem<string>> items = Transaction.Run(trackedCell.Sample);

        await Assert.That(items.Select(static item => item.Value + ":" + item.Status))
            .IsEquivalentTo(expected: ["b:Running"], ordering: CollectionOrdering.Matching)
            .Because("the item that ended should be gone and the item that started should run");

        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => Transaction.Run(trackedCell.Sample).Count == 0);

        status.Dispose();
    }

    /// <summary>
    ///     Refuses each value: it cancels the value and never promotes it, which is
    ///     the documented method for a strategy to refuse one. The cancel ends the
    ///     entry after the transaction of the admission.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class RefuseEverythingStrategy : AsyncConcurrencyStrategy<Unit>
    {
        protected override Unit CreateState() => Unit.Value;

        protected override AsyncStrategyStep<Unit, Unit> Admit(
            Unit state,
            AsyncQueuedItem<Unit> incoming,
            IReadOnlyList<AsyncTrackedItem<Unit>> tracked)
        {
            incoming.Cancel();

            return new AsyncStrategyStep<Unit, Unit>(state: state, start: AsyncToStart<Unit>.None);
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

    /// <summary>
    ///     Reaches the constructors of AsyncStrategyResult and AsyncStrategyStep,
    ///     which a custom strategy can see and other code cannot. Each one refuses a
    ///     null list.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class StrategyResultProbe : AsyncConcurrencyStrategy<Unit>
    {
        public void WithNullNext() =>
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            _ = new AsyncStrategyResult<Unit, Unit>(state: Unit.Value, publish: false, next: null!);

        public void WithNullStart() =>
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            _ = new AsyncStrategyStep<Unit, Unit>(state: Unit.Value, start: null!);

        protected override Unit CreateState() => Unit.Value;

        protected override AsyncStrategyStep<Unit, Unit> Admit(
            Unit state,
            AsyncQueuedItem<Unit> incoming,
            IReadOnlyList<AsyncTrackedItem<Unit>> tracked) =>
            new(state: state, start: AsyncToStart<Unit>.None);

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

    private class Animal;

    private sealed class Dog : Animal;

    /// <summary>
    ///     Starts each item immediately and then refuses to publish its result. It
    ///     shows that the pipeline makes a result only for an item that it publishes.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class DropEverythingStrategy : AsyncConcurrencyStrategy<Unit>
    {
        public readonly List<string> Completions = [];

        protected override Unit CreateState() => Unit.Value;

        protected override AsyncStrategyStep<Unit, Unit> Admit(
            Unit state,
            AsyncQueuedItem<Unit> incoming,
            IReadOnlyList<AsyncTrackedItem<Unit>> tracked) =>
            new(state: state, start: [new AsyncToStart<Unit>(incoming)]);

        protected override AsyncStrategyResult<Unit, Unit> OnCompleted(
            Unit state,
            AsyncQueuedItem<Unit> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<Unit>> tracked)
        {
            lock (this.Completions)
            {
                this.Completions.Add("completed");
            }

            return new AsyncStrategyResult<Unit, Unit>(state: state, publish: false, next: AsyncToStart<Unit>.None);
        }

        protected override AsyncStrategyStep<Unit, Unit> OnCanceled(
            Unit state,
            IReadOnlyList<AsyncQueuedItem<Unit>> canceled,
            IReadOnlyList<AsyncTrackedItem<Unit>> tracked)
        {
            lock (this.Completions)
            {
                for (int i = 0; i < canceled.Count; i++)
                {
                    this.Completions.Add("canceled");
                }
            }

            return new AsyncStrategyStep<Unit, Unit>(state: state, start: AsyncToStart<Unit>.None);
        }
    }

    /// <summary>
    ///     Queues each item and starts one at a time, as the Queue strategy in the
    ///     library does, but with no queue of its own: it reads the queue of the
    ///     pipeline. It also records what that queue held at each call.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class QueueFromTrackedStrategy : AsyncConcurrencyStrategy<string, Unit>
    {
        public readonly List<string> AdmitSaw = [];
        public readonly List<string> CompletedSaw = [];
        public readonly List<string> EndedSaw = [];

        protected override Unit CreateState() => Unit.Value;

        protected override AsyncStrategyStep<string, Unit> Admit(
            Unit state,
            AsyncQueuedItem<string> incoming,
            IReadOnlyList<AsyncTrackedItem<string>> tracked)
        {
            lock (this.AdmitSaw)
            {
                this.AdmitSaw.Add(Describe(tracked));
            }

            // Nothing runs when no tracked item has the Running status.
            bool idle = tracked.All(static item => item.Status != AsyncItemStatus.Running);

            return new AsyncStrategyStep<string, Unit>(
                state: state,
                start: idle ? [new AsyncToStart<string>(incoming)] : []);
        }

        protected override AsyncStrategyResult<string, Unit> OnCompleted(
            Unit state,
            AsyncQueuedItem<string> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<string>> tracked)
        {
            this.Record(hook: "completed", values: item.Value, tracked: tracked);

            return new AsyncStrategyResult<string, Unit>(state: state, publish: true, next: StartOne(tracked));
        }

        protected override AsyncStrategyStep<string, Unit> OnCanceled(
            Unit state,
            IReadOnlyList<AsyncQueuedItem<string>> canceled,
            IReadOnlyList<AsyncTrackedItem<string>> tracked)
        {
            this.Record(
                hook: "canceled",
                values: string.Join(separator: ",", values: canceled.Select(static c => c.Value)),
                tracked: tracked);

            return new AsyncStrategyStep<string, Unit>(state: state, start: StartOne(tracked));
        }

        // The queue holds no item that ends now, thus this takes the first Queued item with no test
        // against them.
        private static IReadOnlyList<AsyncToStart<string>> StartOne(IEnumerable<AsyncTrackedItem<string>> tracked)
        {
            AsyncTrackedItem<string>? next =
                tracked.FirstOrDefault(predicate: static candidate => candidate.Status == AsyncItemStatus.Queued);

            return next is null ? AsyncToStart<string>.None : [new AsyncToStart<string>(next.Item)];
        }

        private static string Describe(IEnumerable<AsyncTrackedItem<string>> tracked) =>
            string.Join(
                separator: ",",
                values: tracked.Select(static e =>
                    e.Item.Value + ":" + (e.Status == AsyncItemStatus.Running ? "R" : "Q")));

        // The name of the method is part of the record. Thus, a test shows which method answered
        // an end, and not only the values of that end.
        private void Record(string hook, string values, IEnumerable<AsyncTrackedItem<string>> tracked)
        {
            lock (this.CompletedSaw)
            {
                this.CompletedSaw.Add(Describe(tracked));
            }

            lock (this.EndedSaw)
            {
                this.EndedSaw.Add(hook + ":" + values);
            }
        }
    }

    /// <summary>
    ///     Starts each item immediately, as the Parallel strategy in the library does.
    ///     It operates on each TStrategyInput, and records the value at the admission
    ///     and how each item ended. Thus, a test can show that a converter ran, and
    ///     not only that it compiled.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class AlwaysStartStrategy<TStrategyInput> : AsyncConcurrencyStrategy<TStrategyInput, Unit>
    {
        public readonly List<TStrategyInput> AdmittedValues = [];
        public readonly List<string> Completions = [];
        public readonly List<string> EndedSaw = [];

        protected override Unit CreateState() => Unit.Value;

        protected override AsyncStrategyStep<TStrategyInput, Unit> Admit(
            Unit state,
            AsyncQueuedItem<TStrategyInput> incoming,
            IReadOnlyList<AsyncTrackedItem<TStrategyInput>> tracked)
        {
            lock (this.AdmittedValues)
            {
                this.AdmittedValues.Add(incoming.Value);
            }

            return new AsyncStrategyStep<TStrategyInput, Unit>(
                state: state,
                start: [new AsyncToStart<TStrategyInput>(incoming)]);
        }

        protected override AsyncStrategyResult<TStrategyInput, Unit> OnCompleted(
            Unit state,
            AsyncQueuedItem<TStrategyInput> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<TStrategyInput>> tracked)
        {
            lock (this.EndedSaw)
            {
                this.EndedSaw.Add("completed:" + item.Value);
            }

            lock (this.Completions)
            {
                completion.MatchVoid(
                    onSucceeded: () => this.Completions.Add("succeeded"),
                    onFailed: e => this.Completions.Add("failed:" + e.Message));
            }

            return new AsyncStrategyResult<TStrategyInput, Unit>(
                state: state,
                publish: true,
                next: AsyncToStart<TStrategyInput>.None);
        }

        protected override AsyncStrategyStep<TStrategyInput, Unit> OnCanceled(
            Unit state,
            IReadOnlyList<AsyncQueuedItem<TStrategyInput>> canceled,
            IReadOnlyList<AsyncTrackedItem<TStrategyInput>> tracked)
        {
            lock (this.EndedSaw)
            {
                this.EndedSaw.Add(
                    "canceled:" + string.Join(separator: ",", values: canceled.Select(static c => c.Value)));
            }

            lock (this.Completions)
            {
                for (int i = 0; i < canceled.Count; i++)
                {
                    this.Completions.Add("canceled");
                }
            }

            return new AsyncStrategyStep<TStrategyInput, Unit>(state: state, start: AsyncToStart<TStrategyInput>.None);
        }
    }

    // Sends `count` new values, and gives a weak reference to each. The values are made here and in
    // no frame of the test. Thus, after the call, only the pipeline can keep them.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> SendValuesThatOnlyThePipelineKeeps(
        StreamSink<IndexedValue> sourceStreamSink,
        int count)
    {
        List<WeakReference> weak = [];

        for (int i = 0; i < count; i++)
        {
            IndexedValue value = new(i);
            weak.Add(new WeakReference(value));
            sourceStreamSink.Send(value);
        }

        return weak;
    }

    /// <summary>
    ///     An input value whose index a test can read, and whose lifetime a weak
    ///     reference can show.
    /// </summary>
    private sealed class IndexedValue(in int index)
    {
        public int Index { get; } = index;
    }

    /// <summary>
    ///     A key that gives no hash code. A test uses it to see if code reads the hash
    ///     code.
    /// </summary>
    private sealed class ThrowingKey
    {
        public override int GetHashCode() =>
            throw new InvalidOperationException("The test key gives no hash code.");
    }
}
