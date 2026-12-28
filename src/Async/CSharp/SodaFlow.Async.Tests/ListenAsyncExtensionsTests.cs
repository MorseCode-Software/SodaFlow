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

public sealed class ListenAsyncExtensionsTests
{
    [Test]
    public async Task ListenAsync_RunsTheHandlerForEachSend()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        ConcurrentQueue<int> handled = new();

        using AsyncListenStatus<int> status =
            sourceStreamSink.ListenAsync(
                handleException: TestUtil.Unexpected,
                handler: (v, _) =>
                {
                    handled.Enqueue(v);

                    return Task.CompletedTask;
                },
                strategy: AsyncConcurrencyStrategy.Parallel());

        sourceStreamSink.Send(1);
        sourceStreamSink.Send(2);

        TestUtil.WaitUntil(() => handled.Count == 2 && status.ItemsCell.Sample().Count == 0);

        await Assert.That(handled).IsEquivalentTo([1, 2]);
        await Assert.That(status.IsRunningCell.Sample()).IsFalse();
    }

    // A send in a callback throws. Thus, the send in the handler shows that the handler does not run
    // in the transaction of the source.
    [Test]
    public async Task ListenAsync_TheHandlerStartsAfterTheTransactionReleasesTheLock()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> echoStreamSink = Stream.CreateSink<int>();
        ConcurrentQueue<int> echoed = new();
        using IListener listener = echoStreamSink.Listen(echoed.Enqueue);

        using AsyncListenStatus<int> status =
            sourceStreamSink.ListenAsync(
                handleException: TestUtil.Unexpected,
                handler: (v, _) =>
                {
                    echoStreamSink.Send(v * 10);

                    return Task.CompletedTask;
                },
                strategy: AsyncConcurrencyStrategy.Parallel());

        // The send is in a transaction of the test. The handler waits for the end of that
        // transaction too.
        Transaction.RunVoid(() => sourceStreamSink.Send(1));
        sourceStreamSink.Send(2);

        TestUtil.WaitUntil(() => echoed.Count == 2);

        await Assert.That(echoed).IsEquivalentTo([10, 20]);
    }

    // A send in a callback throws. Thus, the send in handleException shows that it does not run in
    // the transaction that records the fault.
    [Test]
    public async Task ListenAsync_AFaultGoesToHandleExceptionAfterTheTransaction()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> faultsStreamSink = Stream.CreateSink<Exception>();
        ConcurrentQueue<Exception> reported = new();
        using IListener listener = faultsStreamSink.Listen(reported.Enqueue);
        InvalidOperationException error = new("handler");

        using AsyncListenStatus<int> status =
            sourceStreamSink.ListenAsync(
                handleException: faultsStreamSink.Send,
                handler: async (_, _) =>
                {
                    await Task.Yield();

                    throw error;
                },
                strategy: AsyncConcurrencyStrategy.Parallel());

        sourceStreamSink.Send(1);

        TestUtil.WaitUntil(() => !reported.IsEmpty);

        await Assert.That(reported.Single()).IsSameReferenceAs(error);
    }

    [Test]
    public async Task ListenAsync_AThrowBeforeTheTaskIsAFault()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        ConcurrentQueue<Exception> reported = new();
        InvalidOperationException error = new("handler");

        using AsyncListenStatus<int> status =
            sourceStreamSink.ListenAsync(
                handleException: reported.Enqueue,
                handler: (_, _) => throw error,
                strategy: AsyncConcurrencyStrategy.Parallel());

        sourceStreamSink.Send(1);

        TestUtil.WaitUntil(() => !reported.IsEmpty);

        await Assert.That(reported.Single()).IsSameReferenceAs(error);
    }

    [Test]
    public async Task ListenAsync_AHandlerThatGivesNullIsAFault()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        ConcurrentQueue<Exception> reported = new();

        using AsyncListenStatus<int> status =
            sourceStreamSink.ListenAsync(
                handleException: reported.Enqueue,
                // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for a fault on a null Task.
                handler: static (_, _) => null!,
                strategy: AsyncConcurrencyStrategy.Parallel());

        sourceStreamSink.Send(1);

        TestUtil.WaitUntil(() => !reported.IsEmpty);

        await Assert.That(reported.Single()).IsTypeOf<InvalidOperationException>();
    }

    [Test]
    public async Task Execute_FaultsWithTheErrorOfTheHandler_AndHandleExceptionAlsoGetsIt()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        ConcurrentQueue<Exception> reported = new();
        InvalidOperationException error = new("handler");

        using AsyncListenStatus<int> status =
            sourceStreamSink.ListenAsync(
                handleException: reported.Enqueue,
                handler: async (_, _) =>
                {
                    await Task.Yield();

                    throw error;
                },
                strategy: AsyncConcurrencyStrategy.Parallel());

        Task task = status.Execute(1);

        await Assert.That(async () => await task).ThrowsExactly<InvalidOperationException>();
        TestUtil.WaitUntil(() => !reported.IsEmpty);

        await Assert.That(task.Exception?.InnerException).IsSameReferenceAs(error);
        await Assert.That(reported.Single()).IsSameReferenceAs(error);
    }

    // A listener on ItemsCell throws while the item leaves ItemsCell. Thus, the two transactions of the end
    // fail, and no caller can get the failure. handleException gets it directly, in an
    // AggregateException. It also gets the report of the outcome that the listener stopped, through
    // the errors of the pipeline. A fault of the handler comes as the exception of the handler. Thus,
    // the type of each exception shows its source.
    [Test]
    public async Task ListenAsync_AnEndThatFails_GoesToHandleExceptionWithItsReport()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        ConcurrentQueue<Exception> reported = new();
        TaskCompletionSource<bool> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StrongBox<bool> failing = new(false);

        using AsyncListenStatus<int> status =
            sourceStreamSink.ListenAsync(
                handleException: reported.Enqueue,
                handler: (_, _) => gate.Task,
                strategy: AsyncConcurrencyStrategy.Queue());

        using IListener itemsListener =
            status.ItemsCell.Updates()
                .Listen(items =>
                {
                    if (Volatile.Read(ref failing.Value) && items.Count == 0)
                    {
                        throw new InvalidOperationException("items listener");
                    }
                });

        Task task = status.Execute(1);
        TestUtil.WaitUntil(() => status.IsRunningCell.Sample());

        Volatile.Write(location: ref failing.Value, value: true);
        gate.SetResult(true);

        TestUtil.WaitUntil(() => task.IsCompleted && reported.Count == 2);

        await Assert.That(reported.OfType<AggregateException>().Count()).IsEqualTo(1);
        await Assert.That(reported.OfType<MapAsyncDeliveryException>().Count()).IsEqualTo(1);
        await Assert.That(task.Exception?.InnerException).IsTypeOf<MapAsyncEndNotRecordedException>();

        MapAsyncEndNotRecordedException notRecorded =
            task.Exception?.InnerException as MapAsyncEndNotRecordedException ??
            throw new InvalidOperationException("The task has no MapAsyncEndNotRecordedException.");

        await Assert.That(notRecorded.Report).IsSameReferenceAs(reported.OfType<MapAsyncDeliveryException>().Single());
        await Assert.That(status.ItemsCell.Sample().Count).IsEqualTo(1);

        Volatile.Write(location: ref failing.Value, value: false);
    }

    // The handler fails, and a listener on ItemsCell fails the transaction that sends that fault and
    // ends the item. The pipeline then ends the item again, and sends a report that carries the fault
    // as its UndeliveredError. Before, handleException also got the fault from the transaction that
    // failed, thus it got the fault two times. It must get the report only.
    [Test]
    public async Task ListenAsync_AFaultInATransactionThatFails_GoesToHandleExceptionOneTime()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        ConcurrentQueue<Exception> reported = new();
        TaskCompletionSource<bool> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        InvalidOperationException fault = new("The handler fails.");
        int failures = 1;

        using AsyncListenStatus<int> status =
            sourceStreamSink.ListenAsync(
                handleException: reported.Enqueue,
                handler: async (_, _) =>
                {
                    await gate.Task.ConfigureAwait(false);

                    throw fault;
                },
                strategy: AsyncConcurrencyStrategy.Queue());

        using IListener itemsListener =
            status.ItemsCell.Updates()
                .Listen(items =>
                {
                    if (items.Count == 0 && Interlocked.Decrement(ref failures) >= 0)
                    {
                        throw new InvalidOperationException("items listener");
                    }
                });

        sourceStreamSink.Send(1);
        TestUtil.WaitUntil(() => status.IsRunningCell.Sample());

        gate.SetResult(true);

        // The report comes last, on the thread that ends the item.
        TestUtil.WaitUntil(() => reported.OfType<MapAsyncDeliveryException>().Any());

        await Assert.That(reported.Count).IsEqualTo(1);

        MapAsyncDeliveryException report = reported.OfType<MapAsyncDeliveryException>().Single();

        await Assert.That(report.UndeliveredError).IsEqualTo(Maybe.Some<Exception>(fault));

        await Assert.That(report.InnerException?.Message).IsEqualTo("items listener");
        await Assert.That(status.ItemsCell.Sample().Count).IsEqualTo(0);
    }

    [Test]
    public async Task Execute_EndsWhenTheHandlerEnds()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        TaskCompletionSource<bool> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using AsyncListenStatus<int> status =
            sourceStreamSink.ListenAsync(
                handleException: TestUtil.Unexpected,
                handler: (_, _) => gate.Task,
                strategy: AsyncConcurrencyStrategy.Parallel());

        Task task = status.Execute(1);
        TestUtil.WaitUntil(() => status.IsRunningCell.Sample());

        await Assert.That(task.IsCompleted).IsFalse();

        gate.SetResult(true);

        await task;

        await Assert.That(task.Status).IsEqualTo(TaskStatus.RanToCompletion);
    }

    [Test]
    public async Task Execute_OfACellThatHoldsSome_RunsTheHandlerAndGivesTrue()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        ConcurrentQueue<int> handled = new();

        using AsyncListenStatus<int> status =
            sourceStreamSink.ListenAsync(
                handleException: TestUtil.Unexpected,
                handler: (v, _) =>
                {
                    handled.Enqueue(v);

                    return Task.CompletedTask;
                },
                strategy: AsyncConcurrencyStrategy.Parallel());

        bool admitted = await status.Execute(Cell.Constant(Maybe.Some(5)));

        await Assert.That(admitted).IsTrue();
        await Assert.That(handled).IsEquivalentTo([5]);
    }

    [Test]
    public async Task Execute_OfACellThatHoldsNone_RunsNothingAndGivesFalse()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        ConcurrentQueue<int> handled = new();

        using AsyncListenStatus<int> status =
            sourceStreamSink.ListenAsync(
                handleException: TestUtil.Unexpected,
                handler: (v, _) =>
                {
                    handled.Enqueue(v);

                    return Task.CompletedTask;
                },
                strategy: AsyncConcurrencyStrategy.Parallel());

        bool admitted = await status.Execute(Cell.Constant(Maybe<int>.None));

        await Assert.That(admitted).IsFalse();
        await Assert.That(handled).IsEmpty();
        await Assert.That(status.ItemsCell.Sample().Count).IsEqualTo(0);
    }

    // A caller that reads only IsRunningCell and stops the pipeline keeps the base type, which does not
    // name the input type.
    [Test]
    public async Task TheBaseTypeGivesIsRunningAndStopsThePipeline()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        TaskCompletionSource<bool> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentQueue<int> started = new();

        AsyncListenStatus status =
            sourceStreamSink.ListenAsync(
                handleException: TestUtil.Unexpected,
                handler: (v, _) =>
                {
                    started.Enqueue(v);

                    return gate.Task;
                },
                strategy: AsyncConcurrencyStrategy.Parallel());

        sourceStreamSink.Send(1);
        TestUtil.WaitUntil(() => status.IsRunningCell.Sample());

        status.Dispose();
        sourceStreamSink.Send(2);
        gate.SetResult(true);
        TestUtil.WaitUntil(() => !status.IsRunningCell.Sample());

        await Assert.That(started).IsEquivalentTo([1]);
    }

    // A cancellation is not a fault. Thus, handleException throws if the pipeline gives it one.
    [Test]
    public async Task ListenAsync_CancelAllStopsARunningCall_AndReportsNothing()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();
        ConcurrentQueue<int> started = new();
        ConcurrentQueue<int> canceled = new();

        using AsyncListenStatus<int> status =
            sourceStreamSink.ListenAsync(
                handleException: TestUtil.Unexpected,
                handler: async (v, token) =>
                {
                    started.Enqueue(v);

                    try
                    {
                        await Task.Delay(millisecondsDelay: Timeout.Infinite, cancellationToken: token);
                    }
                    finally
                    {
                        canceled.Enqueue(v);
                    }
                },
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelAllStream: cancelAllStreamSink);

        sourceStreamSink.Send(1);
        TestUtil.WaitUntil(() => started.Count == 1 && status.IsRunningCell.Sample());

        cancelAllStreamSink.Send(Unit.Value);

        TestUtil.WaitUntil(() => canceled.Count == 1 && status.ItemsCell.Sample().Count == 0);

        await Assert.That(status.IsRunningCell.Sample()).IsFalse();
    }

    [Test]
    public async Task ListenAsync_CancelMatchingUsesTheComparer()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();

        StreamSink<IReadOnlyCollection<string>> cancelMatchingStreamSink =
            Stream.CreateSink<IReadOnlyCollection<string>>();

        ConcurrentQueue<string> canceled = new();

        using AsyncListenStatus<string> status =
            sourceStreamSink.ListenAsync(
                handleException: TestUtil.Unexpected,
                handler: async (v, token) =>
                {
                    try
                    {
                        await Task.Delay(millisecondsDelay: Timeout.Infinite, cancellationToken: token);
                    }
                    finally
                    {
                        canceled.Enqueue(v);
                    }
                },
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelMatchingStream: cancelMatchingStreamSink,
                cancelMatchingComparer: StringComparer.OrdinalIgnoreCase);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => status.ItemsCell.Sample().Count == 2 && status.IsRunningCell.Sample());

        cancelMatchingStreamSink.Send(["A"]);

        TestUtil.WaitUntil(() => canceled.Count == 1 && status.ItemsCell.Sample().Count == 1);

        await Assert.That(canceled.Single()).IsEqualTo("a");
        await Assert.That(status.ItemsCell.Sample().Single().Value).IsEqualTo("b");

        cancelMatchingStreamSink.Send(["b"]);
        TestUtil.WaitUntil(() => canceled.Count == 2);
    }

    [Test]
    public async Task ListenAsync_QueueRunsOneCallAtATime()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        ConcurrentDictionary<int, TaskCompletionSource<bool>> gates = new();
        ConcurrentQueue<int> started = new();

        using AsyncListenStatus<int> status =
            sourceStreamSink.ListenAsync(
                handleException: TestUtil.Unexpected,
                handler: (v, _) =>
                {
                    started.Enqueue(v);

                    return gates.GetOrAdd(key: v, valueFactory: static _ => new TaskCompletionSource<bool>()).Task;
                },
                strategy: AsyncConcurrencyStrategy.Queue());

        sourceStreamSink.Send(1);
        sourceStreamSink.Send(2);
        TestUtil.WaitUntil(() => started.Count == 1);

        // The second call waits for the first.
        await Task.Delay(50);
        await Assert.That(started).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);

        gates.GetOrAdd(key: 1, valueFactory: static _ => new TaskCompletionSource<bool>()).SetResult(true);
        TestUtil.WaitUntil(() => started.Count == 2);
        gates.GetOrAdd(key: 2, valueFactory: static _ => new TaskCompletionSource<bool>()).SetResult(true);
        TestUtil.WaitUntil(() => status.ItemsCell.Sample().Count == 0);

        await Assert.That(started).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }

    // The strategy reads a string, and the source sends a string. Thus, this call has no converter.
    [Test]
    public async Task ListenAsync_StrategyOfTheInputType_NeedsNoConverter()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        ConcurrentQueue<string> handled = new();

        using AsyncListenStatus<string> status =
            sourceStreamSink.ListenAsync(
                handleException: TestUtil.Unexpected,
                handler: (v, _) =>
                {
                    handled.Enqueue(v);

                    return Task.CompletedTask;
                },
                strategy: AsyncConcurrencyStrategy.QueuePerGroup<string>().Create(static v => v.Split('-')[0]));

        sourceStreamSink.Send("a-1");
        sourceStreamSink.Send("b-1");

        TestUtil.WaitUntil(() => handled.Count == 2);

        await Assert.That(handled).IsEquivalentTo(["a-1", "b-1"]);
    }

    // The converter puts each int in a group by its parity. One group waits behind its first call,
    // and the other group does not wait for it.
    [Test]
    public async Task ListenAsync_InputConverter_GivesTheStrategyItsInput()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        TaskCompletionSource<bool> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentQueue<int> started = new();

        using AsyncListenStatus<int> status =
            sourceStreamSink.ListenAsync(
                handleException: TestUtil.Unexpected,
                handler: (v, _) =>
                {
                    started.Enqueue(v);

                    return v == 1 ? gate.Task : Task.CompletedTask;
                },
                strategy: AsyncConcurrencyStrategy.QueuePerGroup<string>().Create(static v => v),
                inputConverter: static v => v % 2 == 0 ? "even" : "odd");

        sourceStreamSink.Send(1);
        sourceStreamSink.Send(3);
        sourceStreamSink.Send(2);

        TestUtil.WaitUntil(() => started.Count == 2);
        await Task.Delay(50);

        await Assert.That(started).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);

        gate.SetResult(true);
        TestUtil.WaitUntil(() => started.Count == 3 && status.ItemsCell.Sample().Count == 0);
    }

    [Test]
    public async Task ListenAsync_AfterADisposal_IgnoresEachSend()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        ConcurrentQueue<int> handled = new();

        AsyncListenStatus<int> status =
            sourceStreamSink.ListenAsync(
                handleException: TestUtil.Unexpected,
                handler: (v, _) =>
                {
                    handled.Enqueue(v);

                    return Task.CompletedTask;
                },
                strategy: AsyncConcurrencyStrategy.Parallel());

        sourceStreamSink.Send(1);
        TestUtil.WaitUntil(() => handled.Count == 1);

        status.Dispose();
        sourceStreamSink.Send(2);
        await Task.Delay(50);

        await Assert.That(handled).IsEquivalentTo([1]);
    }

    [Test]
    public async Task ListenAsync_NullArguments_Throw()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();

        await Assert.That(() => sourceStreamSink.ListenAsync(
                // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                handleException: null!,
                handler: static (_, _) => Task.CompletedTask,
                strategy: AsyncConcurrencyStrategy.Parallel()))
            .ThrowsExactly<ArgumentNullException>();

        await Assert.That(() => sourceStreamSink.ListenAsync(
                handleException: TestUtil.Unexpected,
                // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                handler: null!,
                strategy: AsyncConcurrencyStrategy.Parallel()))
            .ThrowsExactly<ArgumentNullException>();
    }
}
