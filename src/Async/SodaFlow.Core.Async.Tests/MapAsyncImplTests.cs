using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using StackTrace = System.Diagnostics.StackTrace;

namespace SodaFlow.Async.Tests;

public sealed class MapAsyncImplTests
{
    // The stack tests wait for the thread that releases their queue. This limit only stops a hang.
    // Under the load of a full test run, the work itself took more than 30 s.
    private static readonly TimeSpan HangLimit = TimeSpan.FromMinutes(5);

    [Test]
    public async Task SuccessfulOperationPublishesToResults()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v.ToUpperInvariant())),
                strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                inputConverter: static v => v);

        sourceStreamSink.Send("hello");

        TestUtil.WaitUntil(() => received.Count == 1);
        await Assert.That(received[0]).IsEqualTo("HELLO");

        status.Dispose();
        listener.Dispose();
    }

    // The code of an operation before its first await must not run with the transaction lock. Code
    // there that waits for a transaction on a different thread then ends, and does not wait for the
    // lock that its own thread holds. The operation gives true if the lock was free.
    [Test]
    public async Task AnOperationStartsWithTheTransactionLockFree()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<bool> resultsStreamSink = Stream.CreateSink<bool>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        List<bool> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (_, factory, token) =>
                {
                    bool lockWasFree =
                        Task.Run(
                                action: static () => Transaction.RunVoid(static () =>
                                {
                                }),
                                cancellationToken: token)
                            .Wait(millisecondsTimeout: 5_000, cancellationToken: token);

                    return Task.FromResult(factory.FromValue(lockWasFree));
                },
                strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                inputConverter: static v => v);

        sourceStreamSink.Send("hello");

        TestUtil.WaitUntil(condition: () => received.Count == 1, timeoutMs: 15_000);
        await Assert.That(received[0]).IsTrue();

        status.Dispose();
        listener.Dispose();
    }

    // An after-last action throws in the transaction that admits an item, and it comes before the
    // start of the item in the queue. That transaction committed, thus the operation of the item
    // starts, and the caller gets the exception. A ListenOn post cannot come before the start,
    // because a listener runs after the admission. Thus, this test queues the action directly.
    [Test]
    public async Task AnItemStartsWhenAnAfterLastActionBeforeItsStartThrows()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        TaskCompletionSource<string> started = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: (v, factory, _) =>
                {
                    started.TrySetResult(v);

                    return Task.FromResult(factory.FromValue(v));
                },
                strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                inputConverter: static v => v);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    TransactionInternal.CurrentTransaction().AfterLast(
                        commit: static () => throw new InvalidOperationException("after last"),
                        discard: static () => { });

                    sourceStreamSink.Send("hello");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("after last");

        TestUtil.WaitUntil(() => started.Task.IsCompleted && !status.IsRunningCell.Sample());
        status.Dispose();

        await Assert.That(await started.Task).IsEqualTo("hello");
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
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: (_, _, _) => Task.FromException<MapAsyncResult<string>>(thrown),
                strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                inputConverter: static v => v);

        sourceStreamSink.Send("hello");

        TestUtil.WaitUntil(() => received.Count == 1);
        await Assert.That(received[0]).IsSameReferenceAs(thrown);

        status.Dispose();
        listener.Dispose();
    }

    // A listener on the results that throws stops the send of that result. The item ends, the next
    // item starts, and the errors get the failure of the listener in a wrapper. Before, the pipeline
    // reported the exception of the listener as a failure of the operation.
    [Test]
    public async Task AResultsListenerThatThrowsEndsTheItemAndReportsADeliveryFailure()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        InvalidOperationException thrown = new("results listener");
        List<int> received = [];
        List<Exception> failures = [];

        using IListener resultsListener = resultsStreamSink.Listen(v =>
        {
            if (v == 1)
            {
                throw thrown;
            }

            received.Add(v);
        });

        using IListener errorsListener = errorsStreamSink.Listen(failures.Add);

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        sourceStreamSink.Send(1);
        sourceStreamSink.Send(2);

        TestUtil.WaitUntil(() => received.Count == 1);

        await Assert.That(received).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
        await Assert.That(failures.Count).IsEqualTo(1);
        await Assert.That(failures[0]).IsTypeOf<TestDeliveryException>();
        await Assert.That(failures[0].InnerException).IsSameReferenceAs(thrown);
        await Assert.That((failures[0] as TestDeliveryException)?.UndeliveredError.HasValue()).IsFalse();
        await Assert.That(status.ItemsCell.Sample().Count).IsEqualTo(0);
        await Assert.That(status.IsRunningCell.Sample()).IsFalse();

        status.Dispose();
    }

    // The pipeline reports a failure of a listener to the errors, in a transaction of its own. Thus,
    // a listener on the errors that throws on that report cannot stop the pipeline. The report and
    // that second throw go to handleException together. Before, the item stayed Running, the queue
    // never moved, and Dispose threw.
    [Test]
    public async Task AnErrorsListenerThatThrowsOnTheReportDoesNotStopThePipeline()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        InvalidOperationException thrown = new("results listener");
        List<int> received = [];
        List<Exception> reported = [];
        List<Exception> unhandled = [];

        using IListener resultsListener = resultsStreamSink.Listen(v =>
        {
            if (v == 1)
            {
                throw thrown;
            }

            received.Add(v);
        });

        // This throws on the failure of the results listener, also when it is in a wrapper.
        using IListener errorsListener = errorsStreamSink.Listen(error =>
        {
            reported.Add(error);

            if (ReferenceEquals(objA: error, objB: thrown) || ReferenceEquals(objA: error.InnerException, objB: thrown))
            {
                throw new InvalidOperationException("errors listener");
            }
        });

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: unhandled.Add,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        sourceStreamSink.Send(1);
        sourceStreamSink.Send(2);

        TestUtil.WaitUntil(() => received.Count == 1);

        await Assert.That(received).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
        await Assert.That(reported.Count).IsEqualTo(1);
        await Assert.That(reported[0]).IsTypeOf<TestDeliveryException>();
        await Assert.That(unhandled.Count).IsEqualTo(1);
        await Assert.That((unhandled[0] as AggregateException)?.InnerExceptions[0]).IsSameReferenceAs(reported[0]);
        await Assert.That(status.ItemsCell.Sample().Count).IsEqualTo(0);
        await Assert.That(status.IsRunningCell.Sample()).IsFalse();
        await Assert.That(status.Dispose).ThrowsNothing();
    }

    // A listener can stop the result of an item. The Execute call of that item then fails with the
    // same report that the errors get.
    [Test]
    public async Task ExecuteFailsWithTheReportWhenItsResultIsNotDelivered()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        List<Exception> reported = [];

        using IListener resultsListener =
            resultsStreamSink.Listen(static _ => throw new InvalidOperationException("results listener"));

        using IListener errorsListener = errorsStreamSink.Listen(reported.Add);

        AsyncMapStatus<int, int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        Task<int> task = status.Execute(1);

        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(task.IsFaulted).IsTrue();
        await Assert.That(reported.Count).IsEqualTo(1);
        await Assert.That(task.Exception?.InnerException).IsSameReferenceAs(reported[0]);

        status.Dispose();
    }

    // A listener on the errors that throws on the error of an operation stops the send of that error.
    // The report then holds that error, because no other record of it stays.
    [Test]
    public async Task AnErrorThatAListenerStopsComesInTheReport()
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
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: (_, _, _) => Task.FromException<MapAsyncResult<int>>(operationError),
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        sourceStreamSink.Send(1);

        TestUtil.WaitUntil(() => reported.Count == 1);

        TestDeliveryException? report = reported[0] as TestDeliveryException;
        await Assert.That(report).IsNotNull();
        await Assert.That(report?.InnerException).IsSameReferenceAs(listenerError);
        await Assert.That(report?.UndeliveredError).IsEqualTo(MaybeInternal.Some<Exception>(operationError));
        await Assert.That(status.ItemsCell.Sample().Count).IsEqualTo(0);

        status.Dispose();
    }

    // A function from Construct that throws gives an error in the transaction of the send. A
    // listener that stops the send of that error makes the report hold it, as for an operation.
    [Test]
    public async Task AConstructionErrorThatAListenerStopsComesInTheReport()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        InvalidOperationException constructionError = new("construction");
        List<Exception> reported = [];

        using IListener listener = errorsStreamSink.Listen(error =>
        {
            if (ReferenceEquals(objA: error, objB: constructionError))
            {
                throw new InvalidOperationException("errors listener");
            }

            reported.Add(error);
        });

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: (_, factory, _) => Task.FromResult(factory.Construct(() => throw constructionError)),
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        sourceStreamSink.Send(1);

        TestUtil.WaitUntil(() => reported.Count == 1);

        TestDeliveryException? report = reported[0] as TestDeliveryException;
        await Assert.That(report).IsNotNull();
        await Assert.That(report?.UndeliveredError).IsEqualTo(MaybeInternal.Some<Exception>(constructionError));

        status.Dispose();
    }

    // An operation can end in a transaction, here the one that releases it. The pipeline sends its
    // result after that transaction, and a failure of that send stays in the pipeline. Before, the
    // failure came out of the transaction that released the operation.
    [Test]
    public async Task AFailedDeliveryAfterATransactionDoesNotReachTheCodeThatRanIt()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<int, int> op = new();
        List<Exception> failures = [];

        using IListener resultsListener =
            resultsStreamSink.Listen(static _ => throw new InvalidOperationException("results listener"));

        using IListener errorsListener = errorsStreamSink.Listen(failures.Add);

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        sourceStreamSink.Send(1);
        TestUtil.WaitUntil(() => op.HasStarted(1));

        await Assert.That(() => Transaction.RunVoid(() => op.Release(input: 1, result: 1))).ThrowsNothing();

        TestUtil.WaitUntil(() => failures.Count == 1);

        await Assert.That(failures[0]).IsTypeOf<TestDeliveryException>();
        await Assert.That(status.ItemsCell.Sample().Count).IsEqualTo(0);

        status.Dispose();
    }

    // After a transaction, the report of a failure can fail also. That second failure goes to
    // handleException, and not to the code that ran the transaction, which has no part in this
    // pipeline.
    [Test]
    public async Task ASecondFailureAfterATransactionGoesToHandleException()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<int, int> op = new();
        List<Exception> unhandled = [];

        using IListener resultsListener =
            resultsStreamSink.Listen(static _ => throw new InvalidOperationException("results listener"));

        using IListener errorsListener =
            errorsStreamSink.Listen(static _ => throw new InvalidOperationException("errors listener"));

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: unhandled.Add,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        sourceStreamSink.Send(1);
        TestUtil.WaitUntil(() => op.HasStarted(1));

        await Assert.That(() => Transaction.RunVoid(() => op.Release(input: 1, result: 1))).ThrowsNothing();

        TestUtil.WaitUntil(() => unhandled.Count == 1);

        await Assert.That(unhandled[0]).IsTypeOf<AggregateException>();
        await Assert.That(status.ItemsCell.Sample().Count).IsEqualTo(0);

        status.Dispose();
    }

    // Here, the send of the result fails, and the second end fails also. The item thus stays in the
    // queue. The pipeline disposes its CancellationTokenSource only when a transaction that ends the
    // item commits. Thus, the cancellation at the disposal finds it live. Before, the first failure
    // disposed it, and Dispose threw ObjectDisposedException.
    [Test]
    public async Task AnItemThatCannotEndKeepsALiveCancellationForDispose()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        List<Exception> unhandled = [];

        using IListener listener =
            resultsStreamSink.Listen(static _ => throw new InvalidOperationException("results listener"));

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: unhandled.Add,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                strategy: new FailSecondCompletionStrategy(),
                inputConverter: static v => v,
                cancelOnDispose: true);

        sourceStreamSink.Send(1);

        // The operation ends synchronously. Thus, the pipeline tried each end of the item before this
        // point.
        await Assert.That(status.ItemsCell.Sample().Count).IsEqualTo(1);
        await Assert.That(unhandled.Count).IsEqualTo(1);
        await Assert.That(unhandled[0]).IsTypeOf<AggregateException>();
        await Assert.That(status.Dispose).ThrowsNothing();
    }

    [Test]
    public async Task InputConverterIsAppliedBeforeTheStrategySeesTheValue()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        RecordingStrategy<int> strategy = new();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        // TStrategyInput, which is an int, has no inheritance relation to TInput, which is a
        // string. The inputConverter is what permits that.
        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v.ToUpperInvariant())),
                strategy: strategy,
                inputConverter: static v => v.Length);

        sourceStreamSink.Send("hello");

        TestUtil.WaitUntil(() => received.Count == 1);

        // The strategy sees only the converted int, and never the initial string.
        await Assert.That(strategy.AdmittedValues).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);

        // The pipeline publishes the output of the operation.
        await Assert.That(received[0]).IsEqualTo("HELLO");

        status.Dispose();
        listener.Dispose();
    }

    [Test]
    public async Task CustomStrategyCanRejectAnIncomingValueOutright()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        RejectNegativeStrategy strategy = new();
        List<int> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                strategy: strategy,
                inputConverter: static v => v);

        sourceStreamSink.Send(-1);
        sourceStreamSink.Send(2);

        TestUtil.WaitUntil(() => received.Count == 1);

        // The strategy refused -1. It canceled that item and did not promote it, which is the
        // documented method to refuse a value. Thus, -1 never got to the operation, and only the
        // value of zero or more went through.
        await Assert.That(received).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);

        // The cancel ends the refused item after the transaction of its admission. Thus, the item
        // does not stay in the items with the Queued status.
        TestUtil.WaitUntil(() => status.ItemsCell.Sample().Count == 0);

        await Assert.That(status.ItemsCell.Sample().Any(static i => i.Value == -1)).IsFalse();

        status.Dispose();
        listener.Dispose();
    }

    /// <summary>
    ///     A test for a defect that came from
    ///     <see cref="CustomStrategyCanRejectAnIncomingValueOutright" />. A strategy
    ///     can call <see cref="AsyncQueuedItem{TInput}.Cancel" /> on
    ///     <c>incoming</c> and also return it as an
    ///     <see cref="AsyncToStart{TInput}" /> in the same <c>Admit</c>
    ///     call. The contract of that method permits this, and the method to refuse a
    ///     value above is different, because it cancels the item and never promotes
    ///     it. This sequence stopped the process. The branch in
    ///     <c>PromoteAndLaunch</c> for an item that a cancellation removed ended it in
    ///     the transaction that processes the admission. That end opened a transaction
    ///     of its own, and the <c>Send</c> in it threw the
    ///     <c>InvalidOperationException</c> for a send in a callback.
    ///     <c>EndItem</c> defers each end where a transaction is open, and one
    ///     <c>Flush</c> after that transaction gives them to the strategy where a
    ///     <c>Send</c> is legal. This test fails without that.
    /// </summary>
    [Test]
    public async Task Admit_CancelingAndPromotingTheSameItemInOneCall_CompletesItAsCanceledInstead()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        List<int> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);
        CancelAndPromoteSameItemStrategy strategy = new();

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                strategy: strategy,
                inputConverter: static v => v);

        await Assert.That(() => sourceStreamSink.Send(1))
            .ThrowsNothing()
            .Because(
                "Canceling and promoting the same item in one Admit call should complete it as "
                + "Canceled, not crash the transaction that admitted it.");

        Thread.Sleep(100);
        await Assert.That(received.Count).IsEqualTo(0).Because("A canceled outcome must never be published.");

        List<int> canceledCounts;

        lock (strategy.CanceledCounts)
        {
            canceledCounts = [.. strategy.CanceledCounts];
        }

        await Assert.That(canceledCounts)
            .IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching)
            .Because(
                "The cancellation and the promotion end one item, thus OnCanceled sees it one time. "
                + "An empty list says that this end went to OnCompleted instead.");

        status.Dispose();
        listener.Dispose();
    }

    // Admit names 2 two times. Before, a synchronous operation ran one time, and then
    // handleException got ObjectDisposedException from the second start. An asynchronous operation
    // ran two times. The send now throws. The transaction that fails discards the state of the
    // strategy, thus the next Admit gets the state from before 2.
    [Test]
    public async Task AnAdmitThatNamesAnItemTwoTimesThrowsAndStartsNothing()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        MisnamingStrategy strategy = new();
        ControlledOperation<int, int> operation = new();
        List<int> started = [];
        List<Exception> unhandled = [];

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: unhandled.Add,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: (v, factory, token) =>
                {
                    lock (started)
                    {
                        started.Add(v);
                    }

                    return operation.Operation(input: v, resultFactory: factory, token: token);
                },
                strategy: strategy,
                inputConverter: static v => v);

        sourceStreamSink.Send(1);

        await Assert.That(() => sourceStreamSink.Send(MisnamingStrategy.NamedTwoTimes))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("Could not start item, because the start list names it more than one time.");

        await Assert.That(Snapshot(status)).IsEquivalentTo(
            expected: [(1, AsyncItemStatus.Running)],
            ordering: CollectionOrdering.Matching);

        sourceStreamSink.Send(5);

        await Assert.That(Started(started)).IsEquivalentTo(expected: [1, 5], ordering: CollectionOrdering.Matching);

        await Assert.That(strategy.AdmitStates).IsEquivalentTo(
            expected: [(1, 0), (MisnamingStrategy.NamedTwoTimes, 1), (5, 1)],
            ordering: CollectionOrdering.Matching);

        status.Dispose();
        await Assert.That(unhandled).IsEmpty();
    }

    // Admit names 3 and then 1, which is Running. The test of the list comes before the start of
    // 3, thus the refusal starts no item.
    [Test]
    public async Task AnAdmitThatNamesARunningItemThrowsAndStartsNothing()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        MisnamingStrategy strategy = new();
        ControlledOperation<int, int> operation = new();
        List<int> started = [];
        List<Exception> unhandled = [];

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: unhandled.Add,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: (v, factory, token) =>
                {
                    lock (started)
                    {
                        started.Add(v);
                    }

                    return operation.Operation(input: v, resultFactory: factory, token: token);
                },
                strategy: strategy,
                inputConverter: static v => v);

        sourceStreamSink.Send(1);

        await Assert.That(() => sourceStreamSink.Send(MisnamingStrategy.NamesTheRunningItems))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("Could not start item, because it is already running.");

        await Assert.That(Snapshot(status)).IsEquivalentTo(
            expected: [(1, AsyncItemStatus.Running)],
            ordering: CollectionOrdering.Matching);

        sourceStreamSink.Send(5);

        await Assert.That(Started(started)).IsEquivalentTo(expected: [1, 5], ordering: CollectionOrdering.Matching);

        await Assert.That(strategy.AdmitStates).IsEquivalentTo(
            expected: [(1, 0), (MisnamingStrategy.NamesTheRunningItems, 1), (5, 1)],
            ordering: CollectionOrdering.Matching);

        status.Dispose();
        await Assert.That(unhandled).IsEmpty();
    }

    // The end of 1 names 4, which has the Queued status, and then 6, which is Running. An end has no
    // caller, thus the throw fails the flush and its second try. The two failures go to
    // handleException, as for an item that is not in the queue. No item of the two starts, nothing
    // publishes, and the queue stays as it was before the end.
    [Test]
    public async Task AnEndThatNamesARunningItemReportsTheFailureAndStartsNothing()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        MisnamingStrategy strategy = new();
        ControlledOperation<int, int> operation = new();
        List<int> started = [];
        List<int> received = [];
        List<Exception> unhandled = [];
        using IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: e =>
                {
                    lock (unhandled)
                    {
                        unhandled.Add(e);
                    }
                },
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: (v, factory, token) =>
                {
                    lock (started)
                    {
                        started.Add(v);
                    }

                    return operation.Operation(input: v, resultFactory: factory, token: token);
                },
                strategy: strategy,
                inputConverter: static v => v);

        sourceStreamSink.Send(MisnamingStrategy.EndNamesTheQueuedAndRunningItems);
        sourceStreamSink.Send(MisnamingStrategy.Held);
        sourceStreamSink.Send(6);

        operation.Release(input: MisnamingStrategy.EndNamesTheQueuedAndRunningItems, result: 10);

        TestUtil.WaitUntil(() =>
        {
            lock (unhandled)
            {
                return unhandled.Count > 0;
            }
        });

        Thread.Sleep(100);

        List<Exception> failures;

        lock (unhandled)
        {
            failures = [.. unhandled];
        }

        await Assert.That(failures.Count).IsEqualTo(1);
        await Assert.That(failures[0]).IsTypeOf<AggregateException>();

        await Assert.That(((AggregateException)failures[0]).InnerExceptions.Select(static e => e.Message))
            .IsEquivalentTo(
                expected:
                [
                    "Could not start item, because it is already running.",
                    "Could not start item, because it is already running."
                ],
                ordering: CollectionOrdering.Matching);

        await Assert.That(Started(started)).IsEquivalentTo(
            expected: [MisnamingStrategy.EndNamesTheQueuedAndRunningItems, 6],
            ordering: CollectionOrdering.Matching);

        await Assert.That(received).IsEmpty();

        await Assert.That(Snapshot(status)).IsEquivalentTo(
            expected:
            [
                (MisnamingStrategy.EndNamesTheQueuedAndRunningItems, AsyncItemStatus.Running),
                (MisnamingStrategy.Held, AsyncItemStatus.Queued),
                (6, AsyncItemStatus.Running)
            ],
            ordering: CollectionOrdering.Matching);

        status.Dispose();
    }

    // A Queue pipeline runs 1 and holds 2. A listener disposes the pipeline, and a different thread
    // then ends 1 while it waits for the lock. The cancel must come before that thread, or the end of
    // 1 promotes 2 and starts its operation after the disposal. Before, the cancel waited for the
    // release of the lock, and 2 started about two times in five. Thus, the test does this many
    // times, and a miss is improbable.
    [Test]
    public async Task Dispose_InAListenerCancelsBeforeATransactionOnADifferentThread()
    {
        const int rounds = 50;
        List<int> startsOfTwo = [];

        for (int round = 0; round < rounds; round++)
        {
            StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
            StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
            StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
            StreamSink<int> disposalsStreamSink = Stream.CreateSink<int>();
            TaskCompletionSource<bool> endOfOne = new();
            TaskCompletionSource<bool> startOfTwo = new();

            AsyncMapStatus<int> status =
                sourceStreamSink.MapAsyncImpl(
                    results: resultsStreamSink,
                    errors: errorsStreamSink,
                    handleException: TestUtil.Unexpected,
                    createDeliveryException: TestDeliveryException.Create,
                    createEndNotRecordedException: TestEndNotRecordedException.Create,
                    operation: async (v, factory, _) =>
                    {
                        if (v == 1)
                        {
                            await endOfOne.Task;
                        }
                        else
                        {
                            startOfTwo.TrySetResult(true);
                        }

                        return factory.FromValue(v);
                    },
                    strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                    inputConverter: static v => v);

            sourceStreamSink.Send(1);
            sourceStreamSink.Send(2);

            // The continuation of the operation runs on this thread, and its end waits for the lock.
            Thread ender = new(() => endOfOne.SetResult(true)) { IsBackground = true };

            using (disposalsStreamSink.Listen(_ =>
                   {
                       status.Dispose();
                       ender.Start();

                       SpinWait.SpinUntil(
                           condition: () => (ender.ThreadState & ThreadState.WaitSleepJoin) != 0 || !ender.IsAlive,
                           timeout: TimeSpan.FromSeconds(10));
                   }))
            {
                disposalsStreamSink.Send(0);
            }

            await Assert.That(ender.Join(TimeSpan.FromSeconds(10))).IsTrue();

            // A start of 2 goes after the release of the lock, on the thread that promoted it.
            Thread.Sleep(20);

            startsOfTwo.Add(startOfTwo.Task.IsCompleted ? 1 : 0);
        }

        await Assert.That(startsOfTwo.Distinct())
            .IsEquivalentTo(expected: [0], ordering: CollectionOrdering.Matching)
            .Because("A Queued item must not start after a disposal that canceled it.");
    }

    [Test]
    public async Task Dispose_StopsFurtherAdmission()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        List<string> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                inputConverter: static v => v);

        status.Dispose();
        sourceStreamSink.Send("after-dispose");

        Thread.Sleep(100);
        await Assert.That(received.Count).IsEqualTo(0);

        listener.Dispose();
    }

    // The disposal switches the source to a stream that never fires. Thus, the core removes the
    // link from the source, and a send of the source does no work in the pipeline. A disposal in a
    // listener cannot send, and posts the switch. Each path must remove the link.
    [Test]
    [Arguments(true, false)]
    [Arguments(false, false)]
    [Arguments(true, true)]
    [Arguments(false, true)]
    public async Task Dispose_RemovesTheLinkFromTheSource(bool cancelOnDispose, bool inAListener)
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<int> disposalsStreamSink = Stream.CreateSink<int>();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                results: Stream.CreateSink<string>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                inputConverter: static v => v,
                cancelOnDispose: cancelOnDispose);

        await Assert.That(sourceStreamSink.Node.GetListenersCopy().Count).IsEqualTo(1);

        if (inAListener)
        {
            using (disposalsStreamSink.Listen(_ => status.Dispose()))
            {
                disposalsStreamSink.Send(0);
            }
        }
        else
        {
            status.Dispose();
        }

        await Assert.That(sourceStreamSink.Node.GetListenersCopy().Count)
            .IsEqualTo(0)
            .Because("A disposed pipeline must not stay linked to its source.");
    }

    // Only a disposal with cancelOnDispose true sends the trigger. Thus, a pipeline with false
    // keeps no listener on it.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Attach_ConnectsTheDisposeCancelTriggerOnlyWhereADisposalCancels(bool cancelOnDispose)
    {
        AsyncMapSinkExecutionManager<string, string, string> manager =
            new(
                strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                inputConverter: static v => v,
                resultsStreamSink: Stream.CreateSink<string>(),
                errorsStreamSink: Stream.CreateSink<Exception>(),
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                cancelAllStream: null,
                cancelMatchingStream: null,
                cancelOnDispose: cancelOnDispose,
                cancelMatchingComparer: EqualityComparer<string>.Default);

        AsyncMapStatus<string> status = manager.Attach(Stream.CreateSink<string>());

        await Assert.That(manager.DisposeCancelTrigger.Node.GetListenersCopy().Count)
            .IsEqualTo(cancelOnDispose ? 1 : 0)
            .Because("Only a disposal that cancels sends the trigger, thus only that pipeline listens to it.");

        status.Dispose();
    }

    // A transaction that fails discards the switch, but the pipeline stays disposed. Thus, the
    // disposal sends the switch again after that transaction.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Dispose_InATransactionThatFailsRemovesTheLinkAfterTheTransaction(bool cancelOnDispose)
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                results: Stream.CreateSink<string>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                inputConverter: static v => v,
                cancelOnDispose: cancelOnDispose);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    status.Dispose();

                    throw new InvalidOperationException("The transaction fails.");
                }))
            .Throws<InvalidOperationException>();

        await Assert.That(sourceStreamSink.Node.GetListenersCopy().Count).IsEqualTo(0);
    }

    // A transaction that builds the pipeline and then throws keeps the graph that it built. The
    // pipeline thus gets a send after that transaction, and its operation starts.
    [Test]
    public async Task APipelineThatATransactionThatThrowsBuiltStartsTheOperationOfALaterSend()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        TaskCompletionSource<string> started = new();
        List<AsyncMapStatus<string>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(
                        sourceStreamSink.MapAsyncImpl(
                            results: Stream.CreateSink<string>(),
                            errors: Stream.CreateSink<Exception>(),
                            handleException: TestUtil.Unexpected,
                            createDeliveryException: TestDeliveryException.Create,
                            createEndNotRecordedException: TestEndNotRecordedException.Create,
                            operation: (input, _, _) =>
                            {
                                started.TrySetResult(input);

                                return new TaskCompletionSource<MapAsyncResult<string>>().Task;
                            },
                            strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                            inputConverter: static v => v,
                            cancelOnDispose: true));

                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        using AsyncMapStatus<string> status = made[0];
        sourceStreamSink.Send("after");
        TestUtil.WaitUntil(() => started.Task.IsCompleted);

        await Assert.That(await started.Task).IsEqualTo("after");
    }

    // A disposal in a listener cannot send, and posts the switch and the cancel. A listener after it
    // throws, thus the transaction fails and the core drops the post. The failure action of the post
    // then sends the disposal after the transaction. A running item gets its cancel only where the
    // pipeline cancels on a disposal.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Dispose_InAListenerOfATransactionThatFailsSendsTheDisposalAfterTheTransaction(
        bool cancelOnDispose)
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<int> disposalsStreamSink = Stream.CreateSink<int>();
        TaskCompletionSource<CancellationToken> tokenSource = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                results: Stream.CreateSink<string>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: (_, _, token) =>
                {
                    tokenSource.TrySetResult(token);

                    return new TaskCompletionSource<MapAsyncResult<string>>().Task;
                },
                strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                inputConverter: static v => v,
                cancelOnDispose: cancelOnDispose);

        sourceStreamSink.Send("running");
        TestUtil.WaitUntil(() => tokenSource.Task.IsCompleted);
        CancellationToken token = await tokenSource.Task;

        // The map gives the second listener a higher rank. Thus, it runs after the disposal.
        using IListener disposerListener = disposalsStreamSink.Listen(_ => status.Dispose());

        using IListener throwerListener =
            disposalsStreamSink.Map(static v => v)
                .Listen(static _ => throw new InvalidOperationException("The transaction fails."));

        await Assert.That(() => disposalsStreamSink.Send(0)).Throws<InvalidOperationException>();

        await Assert.That(sourceStreamSink.Node.GetListenersCopy().Count).IsEqualTo(0);
        await Assert.That(token.IsCancellationRequested).IsEqualTo(cancelOnDispose);
    }

    // A disposal in the function of a lift runs in the drain, where a send throws. Thus, it posts the
    // switch and the cancel, as in a listener. Before, it sent in the drain, and the transaction
    // failed after its last actions.
    [Test]
    public async Task Dispose_InTheFunctionOfALiftPostsTheDisposal()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        CellSink<int> triggerCellSink = Cell.CreateSink(0);
        TaskCompletionSource<CancellationToken> tokenSource = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                results: Stream.CreateSink<string>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: (_, _, token) =>
                {
                    tokenSource.TrySetResult(token);

                    return new TaskCompletionSource<MapAsyncResult<string>>().Task;
                },
                strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                inputConverter: static v => v,
                cancelOnDispose: true);

        sourceStreamSink.Send("running");
        TestUtil.WaitUntil(() => tokenSource.Task.IsCompleted);
        CancellationToken token = await tokenSource.Task;

        Cell<int> disposerCell = triggerCellSink.Lift(
            cell2: Cell.Constant(0),
            f: (trigger, _) =>
            {
                if (trigger == 1)
                {
                    status.Dispose();
                }

                return trigger;
            });

        using IListener disposerListener = disposerCell.Listen(static _ => { });
        triggerCellSink.Send(1);

        await Assert.That(triggerCellSink.Sample()).IsEqualTo(1);
        await Assert.That(sourceStreamSink.Node.GetListenersCopy().Count).IsEqualTo(0);
        await Assert.That(token.IsCancellationRequested).IsTrue();
    }

    // The switch removes the link at the commit of the disposal. A send in that transaction, after
    // the disposal, comes before the commit. The pipeline must give that send no queue, thus ItemsCell
    // and IsRunningCell get no new value.
    [Test]
    public async Task Dispose_ASendInTheTransactionOfTheDisposalChangesNoItems()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        ControlledOperation<string, string> op = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                results: Stream.CreateSink<string>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                inputConverter: static v => v);

        int itemsUpdates = 0;
        int isRunningUpdates = 0;
        IListener itemsListener = status.ItemsCell.Updates().Listen(_ => itemsUpdates++);
        IListener isRunningListener = status.IsRunningCell.Updates().Listen(_ => isRunningUpdates++);

        Transaction.RunVoid(() =>
        {
            status.Dispose();
            sourceStreamSink.Send("after-dispose");
        });

        await Assert.That(itemsUpdates).IsEqualTo(0);
        await Assert.That(isRunningUpdates).IsEqualTo(0);
        await Assert.That(op.HasStarted("after-dispose")).IsFalse();

        isRunningListener.Dispose();
        itemsListener.Dispose();
    }

    // Execute does not use the source, thus the switch does not stop it. The pipeline cancels the
    // Task of an Execute call after the disposal, and must give that call no queue.
    [Test]
    public async Task Dispose_AnExecuteAfterTheDisposalChangesNoItems()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();

        AsyncMapStatus<string, string> status =
            sourceStreamSink.MapAsyncImpl(
                results: Stream.CreateSink<string>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                inputConverter: static v => v);

        int itemsUpdates = 0;
        IListener itemsListener = status.ItemsCell.Updates().Listen(_ => itemsUpdates++);

        status.Dispose();
        Task<string> task = status.Execute("after-dispose");

        TestUtil.WaitUntil(() => task.IsCompleted);
        await Assert.That(task.IsCanceled).IsTrue();
        await Assert.That(itemsUpdates).IsEqualTo(0);

        itemsListener.Dispose();
    }

#if NET
    // A send of the source after the disposal does no work in the pipeline. Thus, it allocates as
    // much as a send of a sink with no listener. The reference assemblies of net472 do not have the
    // read of the bytes that a thread allocated. Thus, this test is for the newer target only.
    [Test]
    public async Task Dispose_ASendAfterTheDisposalAllocatesAsMuchAsASinkWithNoListener()
    {
        const int sends = 1000;
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> aloneStreamSink = Stream.CreateSink<string>();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                results: Stream.CreateSink<string>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                inputConverter: static v => v);

        IListener itemsListener = status.ItemsCell.Updates().Listen(static _ => { });

        status.Dispose();

        long aloneBytes = BytesOfSends(streamSink: aloneStreamSink, sends: sends);
        long disposedBytes = BytesOfSends(streamSink: sourceStreamSink, sends: sends);

        await Assert.That(disposedBytes).IsLessThanOrEqualTo(aloneBytes);

        itemsListener.Dispose();
        GC.KeepAlive(status);

        return;

        static long BytesOfSends(StreamSink<string> streamSink, int sends)
        {
            // The first sends compile the code, and the measure excludes them.
            for (int i = 0; i < sends; i++)
            {
                streamSink.Send("x");
            }

            long before = GC.GetAllocatedBytesForCurrentThread();

            for (int i = 0; i < sends; i++)
            {
                streamSink.Send("x");
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }
#endif

    [Test]
    public async Task Dispose_WithCancelOnDisposeTrue_CancelsInFlightItem()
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
                inputConverter: static v => v,
                cancelOnDispose: true);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        status.Dispose();
        TestUtil.WaitUntil(() => op.IsCanceled("a"));

        await Assert.That(received.Count).IsEqualTo(0).Because("A canceled outcome must never be published.");

        listener.Dispose();
    }

    [Test]
    public async Task Dispose_WithCancelOnDisposeFalse_LetsInFlightItemFinishAndPublish()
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
                inputConverter: static v => v,
                cancelOnDispose: false);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        status.Dispose();
        op.Release(input: "a", result: "A");

        TestUtil.WaitUntil(() => received.Count == 1);
        await Assert.That(received).IsEquivalentTo(expected: ["A"], ordering: CollectionOrdering.Matching);

        listener.Dispose();
    }

    // A disposal in a transaction that a listener fails. The first listener throws before the
    // trigger comes, and the second one throws after it. The record of the cancel shows the side of
    // the throw. The token reads as not canceled on each side, because it changes after the release
    // of the lock. The disposal cancels the token in each condition.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Dispose_InsideATransactionThatAListenerFails_RecordsTheCancelOnlyAfterTheTrigger(
        bool throwAfterTheTrigger)
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();
        ControlledOperation<int, int> op = new();
        KeepItemsStrategy strategy = new();
        List<(bool Recorded, bool Canceled)> atTheThrow = [];

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: strategy,
                inputConverter: static v => v,
                cancelOnDispose: true);

        // A listener on the sink gets its firing when the transaction sends, which is before each
        // listener below a node. Two maps put a listener after the listener of the trigger, which
        // is one node below its sink.
        Stream<int> throwsHereStream =
            throwAfterTheTrigger ? otherStreamSink.Map(static v => v).Map(static v => v) : otherStreamSink;

        using IListener throwsListener =
            throwsHereStream.Listen(_ =>
            {
                AsyncItemCancellationSource cancellation = strategy.FirstItem.Cancellation;

                atTheThrow.Add((cancellation.IsCancelCommitted, cancellation.IsCancellationRequested));

                throw new InvalidOperationException("The test fails this transaction.");
            });

        sourceStreamSink.Send(1);
        TestUtil.WaitUntil(() => op.HasStarted(1));

        await Assert.That(() => Transaction.RunVoid(() =>
            {
                status.Dispose();
                otherStreamSink.Send(1);
            }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(atTheThrow.SequenceEqual([(throwAfterTheTrigger, false)]))
            .IsTrue()
            .Because("the record shows the side of the trigger, and the token changes after the release");

        await Assert.That(strategy.FirstItem.Cancellation.IsCancellationRequested).IsTrue();

        TestUtil.WaitUntil(() => status.ItemsCell.Sample().Count == 0);
    }

    // A transaction that fails must cancel nothing: no token, and no record. A record that stays
    // after the failure holds the result of the item, also with a token that no code canceled.
    [Test]
    public async Task ACancelAllInATransactionThatFailsRecordsNoCancel()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<UnitInternal> cancelAllStreamSink = Stream.CreateSink<UnitInternal>();
        ControlledOperation<int, int> op = new();
        KeepItemsStrategy strategy = new();
        List<int> received = [];

        using IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: strategy,
                inputConverter: static v => v,
                cancelAllStream: cancelAllStreamSink);

        // The two maps put this listener after the listener of the pipeline on the stream. Thus, the
        // pipeline gets the cancellation before the throw.
        using IListener throwsListener =
            cancelAllStreamSink.Map(static v => v)
                .Map(static v => v)
                .Listen(static _ => throw new InvalidOperationException("The test fails this transaction."));

        sourceStreamSink.Send(1);
        TestUtil.WaitUntil(() => op.HasStarted(1));

        await Assert.That(() => cancelAllStreamSink.Send(UnitInternal.Value))
            .ThrowsExactly<InvalidOperationException>();

        AsyncItemCancellationSource cancellation = strategy.FirstItem.Cancellation;

        await Assert.That(cancellation.IsCancelCommitted).IsFalse();
        await Assert.That(cancellation.IsCancellationRequested).IsFalse();

        op.Release(input: 1, result: 10);
        TestUtil.WaitUntil(() => received.Count == 1);

        await Assert.That(received).IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching);

        status.Dispose();
    }

    // The pipeline finds the items with a dictionary and a set where it ends more than a few items.
    // This test cancels half of a long queue. Then the release of the item that runs must start the
    // next item that remains.
    [Test]
    public async Task CancelMatchingOnALongQueueEndsTheMatchesAndKeepsTheRestInOrder()
    {
        const int count = 20;
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<IReadOnlyCollection<int>> cancelMatchingStreamSink = Stream.CreateSink<IReadOnlyCollection<int>>();
        ControlledOperation<int, int> op = new();
        List<int> received = [];
        IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v,
                cancelMatchingStream: cancelMatchingStreamSink);

        for (int i = 0; i < count; i++)
        {
            sourceStreamSink.Send(i);
        }

        TestUtil.WaitUntil(() => op.HasStarted(0));

        // The odd values from 1 to 19: ten Queued items.
        cancelMatchingStreamSink.Send([.. Enumerable.Range(start: 0, count: count / 2).Select(static i => 2 * i + 1)]);

        int[] remaining = [.. status.ItemsCell.Sample().Select(static item => item.Value)];

        op.Release(input: 0, result: 0);
        TestUtil.WaitUntil(() => op.HasStarted(2));

        int[] expectedRemaining = [.. Enumerable.Range(start: 0, count: count / 2).Select(static i => 2 * i)];
        bool anOddValueStarted = Enumerable.Range(start: 0, count: count / 2).Any(i => op.HasStarted(2 * i + 1));

        await Assert.That(remaining).IsEquivalentTo(expected: expectedRemaining, ordering: CollectionOrdering.Matching);
        await Assert.That(anOddValueStarted).IsFalse();
        await Assert.That(received).IsEquivalentTo(expected: [0], ordering: CollectionOrdering.Matching);

        status.Dispose();
        listener.Dispose();
    }

    // A Queue pipeline holds 10,000 items behind item 0, and the operation of each completes
    // synchronously. The release of item 0 then starts, ends, and flushes each item on the thread of
    // the release. Before, each item did that in a call from the item before it, and the stack
    // overflowed at fewer than 1,000 items. That stopped the test host.
    [Test]
    public async Task AQueueOfSynchronousOperationsDeliversEachResultInOrderWithoutAStackOverflow()
    {
        const int count = 10_000;
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        TaskCompletionSource<bool> gate = new();
        List<int> received = [];
        HashSet<int> threads = [];

        using IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: async (v, factory, _) =>
                {
                    if (v == 0)
                    {
                        await gate.Task.ConfigureAwait(false);
                    }
                    else
                    {
                        threads.Add(Environment.CurrentManagedThreadId);
                    }

                    return factory.FromValue(v);
                },
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        for (int i = 0; i <= count; i++)
        {
            sourceStreamSink.Send(i);
        }

        Thread release = new(() => gate.SetResult(true));
        release.Start();

        await Assert.That(release.Join(HangLimit)).IsTrue();

        await Assert.That(received)
            .IsEquivalentTo(expected: Enumerable.Range(start: 0, count: count + 1), ordering: CollectionOrdering.Matching);

        await Assert.That(threads)
            .IsEquivalentTo(expected: [release.ManagedThreadId])
            .Because("Each operation starts inline, on the thread of the release.");

        await Assert.That(status.ItemsCell.Sample().Count).IsEqualTo(0);

        status.Dispose();
    }

    // The same queue with fewer items, which do not overflow the stack without the trampoline. The
    // stack at the operation of the last item is no deeper than at the first. Before, it was
    // approximately ten frames deeper for each item.
    [Test]
    public async Task AQueueOfSynchronousOperationsStartsEachItemAtTheSameDepthOfStack()
    {
        const int count = 100;
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        TaskCompletionSource<bool> gate = new();
        Dictionary<int, int> depths = [];

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: async (v, factory, _) =>
                {
                    if (v == 0)
                    {
                        await gate.Task.ConfigureAwait(false);
                    }
                    else
                    {
                        depths[v] = new StackTrace().FrameCount;
                    }

                    return factory.FromValue(v);
                },
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        for (int i = 0; i <= count; i++)
        {
            sourceStreamSink.Send(i);
        }

        Thread release = new(() => gate.SetResult(true));
        release.Start();

        await Assert.That(release.Join(HangLimit)).IsTrue();
        await Assert.That(depths.Count).IsEqualTo(count);
        await Assert.That(depths[count]).IsLessThanOrEqualTo(depths[1]);

        status.Dispose();
    }

    // Each result of one Queue pipeline goes into a second Queue pipeline of a different type, and
    // the operations of the two complete synchronously. One trampoline on the thread serves the two
    // pipelines. Thus, the stack does not overflow, and the second pipeline keeps the sequence.
    [Test]
    public async Task TwoPipelinesOfDifferentTypesInAChainDeliverEachResultInOrderWithoutAStackOverflow()
    {
        const int count = 10_000;
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<string> textsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        TaskCompletionSource<bool> gate = new();
        List<string> received = [];

        using IListener listener = textsStreamSink.Listen(received.Add);

        AsyncMapStatus<int> first =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: async (v, factory, _) =>
                {
                    if (v == 0)
                    {
                        await gate.Task.ConfigureAwait(false);
                    }

                    return factory.FromValue(v);
                },
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        AsyncMapStatus<int> second =
            resultsStreamSink.MapAsyncImpl(
                results: textsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (v, factory, _) =>
                    Task.FromResult(factory.FromValue(v.ToString(CultureInfo.InvariantCulture))),
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        for (int i = 0; i <= count; i++)
        {
            sourceStreamSink.Send(i);
        }

        Thread release = new(() => gate.SetResult(true));
        release.Start();

        await Assert.That(release.Join(HangLimit)).IsTrue();

        await Assert.That(received)
            .IsEquivalentTo(
                expected: Enumerable.Range(start: 0, count: count + 1)
                    .Select(static i => i.ToString(CultureInfo.InvariantCulture)),
                ordering: CollectionOrdering.Matching);

        second.Dispose();
        first.Dispose();
    }

    // A results listener throws at one item in the middle of a chain of synchronous operations. The
    // flush of that item waited on the trampoline. Its failure goes to the errors in a
    // TestDeliveryException, as it does for a flush that does not wait, and the chain continues.
    // After the chain, a send on the same thread starts and delivers immediately, thus the
    // trampoline is clear.
    [Test]
    public async Task AFailedDeliveryInAChainOfSynchronousOperationsDoesNotStopTheChain()
    {
        const int count = 1_000;
        const int failing = 500;
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        InvalidOperationException thrown = new("results listener");
        TaskCompletionSource<bool> gate = new();
        List<int> received = [];
        List<Exception> failures = [];
        bool deliveredAtOnce = false;

        using IListener resultsListener = resultsStreamSink.Listen(v =>
        {
            if (v == failing)
            {
                throw thrown;
            }

            received.Add(v);
        });

        using IListener errorsListener = errorsStreamSink.Listen(failures.Add);

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: async (v, factory, _) =>
                {
                    if (v == 0)
                    {
                        await gate.Task.ConfigureAwait(false);
                    }

                    return factory.FromValue(v);
                },
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        for (int i = 0; i <= count; i++)
        {
            sourceStreamSink.Send(i);
        }

        Thread release = new(() =>
        {
            gate.SetResult(true);
            sourceStreamSink.Send(count + 1);
            deliveredAtOnce = received.Contains(count + 1);
        });

        release.Start();

        await Assert.That(release.Join(HangLimit)).IsTrue();

        await Assert.That(received)
            .IsEquivalentTo(
                expected: Enumerable.Range(start: 0, count: count + 2).Where(static i => i != failing),
                ordering: CollectionOrdering.Matching);

        await Assert.That(failures.Count).IsEqualTo(1);
        await Assert.That(failures[0]).IsTypeOf<TestDeliveryException>();
        await Assert.That(failures[0].InnerException).IsSameReferenceAs(thrown);
        await Assert.That(deliveredAtOnce).IsTrue();
        await Assert.That(status.ItemsCell.Sample().Count).IsEqualTo(0);

        status.Dispose();
    }

    // The operation of an item that a flush starts calls Execute on a second pipeline and waits for
    // its Task. The start and the flush of that Execute must run in the call, and not after the
    // operation returns. The operation cannot return before they run. The wait has a limit, thus a
    // failure gives -1 and does not stop the test.
    [Test]
    public async Task AnOperationThatAFlushStartsCanWaitForExecuteOnADifferentPipeline()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<int> otherSourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> otherResultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        TaskCompletionSource<bool> gate = new();
        List<int> received = [];

        using IListener listener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<int, int> other =
            otherSourceStreamSink.MapAsyncImpl(
                results: otherResultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v * 10)),
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        Func<int, Task<int>> executeOther = other.Execute;

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: async (v, factory, token) =>
                {
                    if (v == 0)
                    {
                        await gate.Task.ConfigureAwait(false);

                        return factory.FromValue(v);
                    }

                    Task<int> task = executeOther(v);

                    return factory.FromValue(
                        task.Wait(millisecondsTimeout: 5000, cancellationToken: token) ? task.Result : -1);
                },
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        sourceStreamSink.Send(0);
        sourceStreamSink.Send(1);
        sourceStreamSink.Send(2);

        Thread release = new(() => gate.SetResult(true));
        release.Start();

        await Assert.That(release.Join(HangLimit)).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: [0, 10, 20], ordering: CollectionOrdering.Matching);

        status.Dispose();
        other.Dispose();
    }

    // One end starts more than one item, and the first of them starts one more. Each operation
    // completes synchronously. The starts and the results come in the sequence that calls in calls
    // give. That is the first item, then each item that it starts, then the second item. This test
    // passes also before the trampoline, which shows that the trampoline keeps that sequence.
    [Test]
    public async Task AnEndThatStartsMoreThanOneItemKeepsTheSequenceOfTheStartsAndTheResults()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        TaskCompletionSource<bool> gate = new();
        List<string> log = [];

        using IListener listener =
            resultsStreamSink.Listen(v => log.Add("result " + v.ToString(CultureInfo.InvariantCulture)));

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: async (v, factory, _) =>
                {
                    if (v == 0)
                    {
                        await gate.Task.ConfigureAwait(false);
                    }
                    else
                    {
                        log.Add("start " + v.ToString(CultureInfo.InvariantCulture));
                    }

                    return factory.FromValue(v);
                },
                strategy: new FanOutStrategy(),
                inputConverter: static v => v);

        for (int i = 0; i <= 4; i++)
        {
            sourceStreamSink.Send(i);
        }

        Thread release = new(() => gate.SetResult(true));
        release.Start();

        await Assert.That(release.Join(HangLimit)).IsTrue();

        await Assert.That(log)
            .IsEquivalentTo(
                expected:
                [
                    "result 0",
                    "start 1",
                    "result 1",
                    "start 4",
                    "result 4",
                    "start 2",
                    "result 2",
                    "start 3",
                    "result 3"
                ],
                ordering: CollectionOrdering.Matching);

        status.Dispose();
    }

    [Test]
    public async Task ItemsAndIsRunning_ReflectQueuedAndRunningStatus()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<string, string> op = new();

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

        await Assert.That(status.IsRunningCell.Sample()).IsFalse();
        await Assert.That(status.ItemsCell.Sample().Count).IsEqualTo(0);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");

        TestUtil.WaitUntil(() => op.HasStarted("a"));
        TestUtil.WaitUntil(() => status.IsRunningCell.Sample());

        AsyncItemsSnapshot<string> items = status.ItemsCell.Sample();
        await Assert.That(items.Count).IsEqualTo(2);
        await Assert.That(items.Any(static i => i is { Value: "a", Status: AsyncItemStatus.Running })).IsTrue();
        await Assert.That(items.Any(static i => i is { Value: "b", Status: AsyncItemStatus.Queued })).IsTrue();

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => op.HasStarted("b"));

        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => status.ItemsCell.Sample().Count == 0);
        await Assert.That(status.IsRunningCell.Sample()).IsFalse();

        status.Dispose();
    }

    [Test]
    public async Task NullSourceThrowsArgumentNullException()
    {
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        await Assert.That(() =>
                AsyncStreamUtility.MapAsyncImpl<string, string, string>(
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    source: null!,
                    results: resultsStreamSink,
                    errors: errorsStreamSink,
                    handleException: TestUtil.Unexpected,
                    createDeliveryException: TestDeliveryException.Create,
                    createEndNotRecordedException: TestEndNotRecordedException.Create,
                    operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                    strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                    inputConverter: static v => v))
            .ThrowsExactly<ArgumentNullException>();
    }

    [Test]
    public async Task NullResultsThrowsArgumentNullException()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        await Assert.That(() =>
                sourceStreamSink.MapAsyncImpl<string, string, string>(
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    results: null!,
                    errors: errorsStreamSink,
                    handleException: TestUtil.Unexpected,
                    createDeliveryException: TestDeliveryException.Create,
                    createEndNotRecordedException: TestEndNotRecordedException.Create,
                    operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                    strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                    inputConverter: static v => v))
            .ThrowsExactly<ArgumentNullException>();
    }

    [Test]
    public async Task NullErrorsThrowsArgumentNullException()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();

        await Assert.That(() =>
                sourceStreamSink.MapAsyncImpl(
                    results: resultsStreamSink,
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    errors: null!,
                    handleException: TestUtil.Unexpected,
                    createDeliveryException: TestDeliveryException.Create,
                    createEndNotRecordedException: TestEndNotRecordedException.Create,
                    operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                    strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                    inputConverter: static v => v))
            .ThrowsExactly<ArgumentNullException>();
    }

    [Test]
    public async Task NullHandleExceptionThrowsArgumentNullException()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        await Assert.That(() =>
                sourceStreamSink.MapAsyncImpl(
                    results: resultsStreamSink,
                    errors: errorsStreamSink,
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    handleException: null!,
                    createDeliveryException: TestDeliveryException.Create,
                    createEndNotRecordedException: TestEndNotRecordedException.Create,
                    operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                    strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                    inputConverter: static v => v))
            .ThrowsExactly<ArgumentNullException>();
    }

    [Test]
    public async Task NullCreateDeliveryExceptionThrowsArgumentNullException()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        await Assert.That(() =>
                sourceStreamSink.MapAsyncImpl(
                    results: resultsStreamSink,
                    errors: errorsStreamSink,
                    handleException: TestUtil.Unexpected,
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    createDeliveryException: null!,
                    createEndNotRecordedException: TestEndNotRecordedException.Create,
                    operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                    strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                    inputConverter: static v => v))
            .ThrowsExactly<ArgumentNullException>();
    }

    [Test]
    public async Task NullCreateEndNotRecordedExceptionThrowsArgumentNullException()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        await Assert.That(() =>
                sourceStreamSink.MapAsyncImpl(
                    results: resultsStreamSink,
                    errors: errorsStreamSink,
                    handleException: TestUtil.Unexpected,
                    createDeliveryException: TestDeliveryException.Create,
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    createEndNotRecordedException: null!,
                    operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                    strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                    inputConverter: static v => v))
            .ThrowsExactly<ArgumentNullException>();
    }

    [Test]
    public async Task NullOperationThrowsArgumentNullException()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        await Assert.That(() =>
                sourceStreamSink.MapAsyncImpl(
                    results: resultsStreamSink,
                    errors: errorsStreamSink,
                    handleException: TestUtil.Unexpected,
                    createDeliveryException: TestDeliveryException.Create,
                    createEndNotRecordedException: TestEndNotRecordedException.Create,
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    operation: null!,
                    strategy: AsyncConcurrencyStrategyFactory.Parallel("unused"),
                    inputConverter: static v => v))
            .ThrowsExactly<ArgumentNullException>();
    }

    [Test]
    public async Task NullStrategyThrowsArgumentNullException()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<string> resultsStreamSink = Stream.CreateSink<string>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        await Assert.That(() =>
                sourceStreamSink.MapAsyncImpl(
                    results: resultsStreamSink,
                    errors: errorsStreamSink,
                    handleException: TestUtil.Unexpected,
                    createDeliveryException: TestDeliveryException.Create,
                    createEndNotRecordedException: TestEndNotRecordedException.Create,
                    operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    strategy: null!,
                    inputConverter: static v => v))
            .ThrowsExactly<ArgumentNullException>();
    }

    // ItemsCell is a view of the immutable entry array, and not a copy. A list that a caller holds
    // keeps its contents after the subsequent updates of the queue.
    [Test]
    public async Task AListOfTheItemsKeepsItsContentsAfterSubsequentUpdates()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<int, int> op = new();

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        sourceStreamSink.Send(1);
        sourceStreamSink.Send(2);

        AsyncItemsSnapshot<int> held = status.ItemsCell.Sample();

        // The end of 1 promotes 2, and a third value comes after it. Each changes the queue.
        op.Release(input: 1, result: 1);
        TestUtil.WaitUntil(() => op.HasStarted(2));
        sourceStreamSink.Send(3);

        await Assert.That(Read(held)).IsEquivalentTo(
            expected: [(1, AsyncItemStatus.Running), (2, AsyncItemStatus.Queued)],
            ordering: CollectionOrdering.Matching);

        await Assert.That(Snapshot(status)).IsEquivalentTo(
            expected: [(2, AsyncItemStatus.Running), (3, AsyncItemStatus.Queued)],
            ordering: CollectionOrdering.Matching);

        status.Dispose();
    }

    // The same, where the list is read before the updates. The first read makes the array of the
    // items, and the list keeps that array. Thus, the updates do not change what it gives.
    [Test]
    public async Task AListOfTheItemsThatWasReadKeepsItsContentsAfterSubsequentUpdates()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<int, int> op = new();

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        sourceStreamSink.Send(1);
        sourceStreamSink.Send(2);

        AsyncItemsSnapshot<int> held = status.ItemsCell.Sample();
        List<(int Value, AsyncItemStatus Status)> before = Read(held);

        op.Release(input: 1, result: 1);
        TestUtil.WaitUntil(() => op.HasStarted(2));
        sourceStreamSink.Send(3);

        await Assert.That(before).IsEquivalentTo(
            expected: [(1, AsyncItemStatus.Running), (2, AsyncItemStatus.Queued)],
            ordering: CollectionOrdering.Matching);

        await Assert.That(Read(held)).IsEquivalentTo(expected: before, ordering: CollectionOrdering.Matching);

        status.Dispose();
    }

    // A list that a caller keeps after a read holds only its items. The first read releases the
    // entry array, and an entry holds the item of the strategy. Thus, after the item leaves the
    // queue, the held list does not keep that item.
    [Test]
    public async Task AListOfTheItemsThatWasReadDoesNotKeepTheEntriesOfThePipeline()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<int, int> op = new();
        WeakItemsStrategy strategy = new();

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: strategy,
                inputConverter: static v => v);

        sourceStreamSink.Send(1);

        AsyncItemsSnapshot<int> held = status.ItemsCell.Sample();
        List<(int Value, AsyncItemStatus Status)> before = Read(held);

        op.Release(input: 1, result: 1);
        TestUtil.WaitUntil(() => status.ItemsCell.Sample().Count == 0);

        // The finalizer step and the second collection also let the sweep of
        // StreamListenerManager run. See StreamTests.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        await Assert.That(strategy.FirstItem.IsAlive)
            .IsFalse()
            .Because("only the entry array of the held list could keep the item");

        await Assert.That(Read(held)).IsEquivalentTo(expected: before, ordering: CollectionOrdering.Matching);

        status.Dispose();
    }

#if NET
    // The reference assemblies of net472 do not have the read of the bytes that a thread allocated.
    // Thus, this test is for the newer target only. The view is the same code on each target.
    //
    // The first read of a list makes its array of the items, and each read after it uses that
    // array. Thus, a second full read through the index allocates nothing. The test measures the
    // first read also, to show that the measurement can see the array that it makes.
    [Test]
    public async Task ASecondReadOfTheItemsMakesNoNewArray()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<int, int> op = new();

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        for (int v = 1; v <= 100; v++)
        {
            sourceStreamSink.Send(v);
        }

        // A first list, read in full, so that the code of a read is ready before the measurement.
        _ = SumByIndex(status.ItemsCell.Sample());

        // A new value makes a new list, which no code read.
        sourceStreamSink.Send(101);

        IReadOnlyList<AsyncItem<int>> list = status.ItemsCell.Sample();

        long before = GC.GetAllocatedBytesForCurrentThread();
        long first = SumByIndex(list);
        long firstBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        before = GC.GetAllocatedBytesForCurrentThread();
        long second = SumByIndex(list);
        long secondBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(firstBytes).IsGreaterThan(0).Because("the first read makes the array of the items");
        await Assert.That(secondBytes).IsEqualTo(0).Because("the second read uses the same array");
        await Assert.That(second).IsEqualTo(first);

        status.Dispose();
    }

    private static long SumByIndex(IReadOnlyList<AsyncItem<int>> items)
    {
        long sum = 0;

        // ReSharper disable once ForCanBeConvertedToForeach - The test reads each item by its index.
        // ReSharper disable once LoopCanBeConvertedToQuery - The test reads each item by its index.
        for (int i = 0; i < items.Count; i++)
        {
            sum += items[i].Value;
        }

        return sum;
    }

    // A foreach on the snapshot type uses the struct enumerator, thus it allocates nothing. The
    // read before the measurement makes the array of the items.
    [Test]
    public async Task AForeachOnTheSnapshotTypeAllocatesNothing()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<int, int> op = new();

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        for (int v = 1; v <= 100; v++)
        {
            sourceStreamSink.Send(v);
        }

        AsyncItemsSnapshot<int> snapshot = status.ItemsCell.Sample();
        long byIndex = SumByIndex(snapshot);

        // A first foreach, so that the code of the loop is ready before the measurement.
        _ = SumByForeach(snapshot);

        long before = GC.GetAllocatedBytesForCurrentThread();
        long byForeach = SumByForeach(snapshot);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(bytes).IsEqualTo(0).Because("the enumerator of the snapshot type is a struct");
        await Assert.That(byForeach).IsEqualTo(byIndex);

        status.Dispose();
    }

    private static long SumByForeach(AsyncItemsSnapshot<int> items)
    {
        long sum = 0;

        // ReSharper disable once ForeachCanBeConvertedToQueryUsingAnotherGetEnumerator - The test reads through the struct enumerator of the type.
        foreach (AsyncItem<int> item in items)
        {
            sum += item.Value;
        }

        return sum;
    }
#endif

    // The snapshot gives the same items in the same sequence as the copy it replaces gave, through
    // each path that Read uses. The cases: an empty queue, one item, a deep queue, and the queue
    // after items end and leave it. A bad index throws as the index of an array through
    // IReadOnlyList does, through the snapshot type and through that interface.
    [Test]
    public async Task TheItemsGiveEachItemInTheSequenceOfTheQueue()
    {
        const int depth = 100;
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<int, int> op = new();

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        await Assert.That(Read(status.ItemsCell.Sample())).IsEmpty();

        sourceStreamSink.Send(1);

        await Assert.That(Read(status.ItemsCell.Sample())).IsEquivalentTo(
            expected: [(1, AsyncItemStatus.Running)],
            ordering: CollectionOrdering.Matching);

        for (int v = 2; v <= depth; v++)
        {
            sourceStreamSink.Send(v);
        }

        List<(int, AsyncItemStatus)> deep = [(1, AsyncItemStatus.Running)];

        for (int v = 2; v <= depth; v++)
        {
            deep.Add((v, AsyncItemStatus.Queued));
        }

        await Assert.That(Read(status.ItemsCell.Sample()))
            .IsEquivalentTo(expected: deep, ordering: CollectionOrdering.Matching);

        // 1 and 2 end. Each end removes its item, and promotes the next one.
        op.Release(input: 1, result: 1);
        TestUtil.WaitUntil(() => op.HasStarted(2));
        op.Release(input: 2, result: 2);
        TestUtil.WaitUntil(() => op.HasStarted(3));

        List<(int, AsyncItemStatus)> afterTheEnds = [(3, AsyncItemStatus.Running)];

        for (int v = 4; v <= depth; v++)
        {
            afterTheEnds.Add((v, AsyncItemStatus.Queued));
        }

        AsyncItemsSnapshot<int> items = status.ItemsCell.Sample();
#pragma warning disable CA1859 // The test reads through the interface on purpose.
        IReadOnlyList<AsyncItem<int>> list = items;
#pragma warning restore CA1859 // The test reads through the interface on purpose.

        await Assert.That(Read(items)).IsEquivalentTo(expected: afterTheEnds, ordering: CollectionOrdering.Matching);
        await Assert.That(() => items[-1]).ThrowsExactly<ArgumentOutOfRangeException>();
        await Assert.That(() => items[items.Count]).ThrowsExactly<ArgumentOutOfRangeException>();
        await Assert.That(() => list[-1]).ThrowsExactly<ArgumentOutOfRangeException>();
        await Assert.That(() => list[list.Count]).ThrowsExactly<ArgumentOutOfRangeException>();

        status.Dispose();
    }

    // A disposal in a callback posts its trigger, and the trigger records the cancel of each item.
    // The start of an item waits for the release of the lock, and reads that record again before it
    // calls the operation. Here, one transaction admits an item and then disposes of the pipeline in
    // a listener on the updates of the queue, thus the start of the item is queued before the
    // trigger. The operation must not start after the disposal, and the item must end.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AnItemThatTheTransactionOfAPostedDisposalAdmitsDoesNotStart(bool parallel)
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<int, int> op = new();
        List<int> received = [];
        using IListener resultsListener = resultsStreamSink.Listen(received.Add);

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: parallel
                    ? AsyncConcurrencyStrategyFactory.Parallel(0)
                    : AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v,
                cancelOnDispose: true);

        // A listener callback, thus the disposal posts its trigger and does not send it.
        using IListener disposesListener =
            status.ItemsCell.Updates()
                .Listen(items =>
                {
                    if (items.Count > 0)
                    {
                        status.Dispose();
                    }
                });

        sourceStreamSink.Send(1);

        // The start runs on this thread after the release, thus it ran when the send returns.
        await Assert.That(op.HasStarted(1)).IsFalse().Because("the disposal canceled the item before its start");

        TestUtil.WaitUntil(() => status.ItemsCell.Sample().Count == 0);

        await Assert.That(received).IsEmpty();
    }

    // A strategy can give a token of its own with an item to start. The operation then gets one
    // token that each of the two cancels: the token of the strategy, and the cancel of the item.
    // Each cancel ends the item, and the item publishes nothing.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task TheTokenOfTheOperationObeysTheTokenOfTheStrategyAndTheItem(bool cancelTheStrategyToken)
    {
        using CancellationTokenSource strategySource = new();
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<int, int> op = new();
        StrategyTokenStrategy strategy = new(strategySource.Token);
        List<int> received = [];
        List<Exception> failed = [];
        using IListener resultsListener = resultsStreamSink.Listen(received.Add);
        using IListener errorsListener = errorsStreamSink.Listen(failed.Add);

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: op.Operation,
                strategy: strategy,
                inputConverter: static v => v);

        sourceStreamSink.Send(1);
        TestUtil.WaitUntil(() => op.HasStarted(1));

        if (cancelTheStrategyToken)
        {
            // ReSharper disable once MethodHasAsyncOverload - CancelAsync arrived in .NET 8, and this
            // compiles for net472 as well.
            strategySource.Cancel();
        }
        else
        {
            strategy.FirstItem.Cancel();
        }

        TestUtil.WaitUntil(() => status.ItemsCell.Sample().Count == 0);

        await Assert.That(received).IsEmpty();
        await Assert.That(failed).IsEmpty();

        status.Dispose();
    }

    // The token of the strategy cancels before the operation returns a function of Construct, and
    // that function then throws a cancellation. The token of the operation joins the token of the
    // strategy. Thus, the pipeline reads the throw as a cancellation and publishes nothing.
    [Test]
    public async Task AConstructThatThrowsACancellationAfterTheTokenOfTheStrategyCanceledPublishesNothing()
    {
        using CancellationTokenSource strategySource = new();
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        List<int> received = [];
        List<Exception> failed = [];
        using IListener resultsListener = resultsStreamSink.Listen(received.Add);
        using IListener errorsListener = errorsStreamSink.Listen(failed.Add);

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: (_, factory, token) =>
                {
                    // The operation does not obey its token, thus it returns after the cancel.
                    // ReSharper disable once MethodHasAsyncOverload - CancelAsync arrived in .NET 8,
                    // and this compiles for net472 as well.
                    // ReSharper disable once AccessToDisposedClosure - The operation runs before the test disposes the source.
                    strategySource.Cancel();

                    return Task.FromResult(factory.Construct(() => throw new OperationCanceledException(token)));
                },
                strategy: new StrategyTokenStrategy(strategySource.Token),
                inputConverter: static v => v);

        sourceStreamSink.Send(1);
        TestUtil.WaitUntil(() => status.Items.Sample().Count == 0);

        await Assert.That(received).IsEmpty();
        await Assert.That(failed).IsEmpty();

        status.Dispose();
    }

    // The pipeline joins a token of the strategy and the token of the item in a linked source. It
    // disposes that source at the end of the operation. Thus, a token of the strategy that lives
    // longer than the item keeps no registration for that item. A later cancel of that token then
    // does not get to the token of the operation.
    [Test]
    public async Task ALaterCancelOfTheTokenOfTheStrategyDoesNotGetToTheTokenOfAnOperationThatEnded()
    {
        using CancellationTokenSource strategySource = new();
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        List<int> received = [];
        using IListener resultsListener = resultsStreamSink.Listen(received.Add);
        CancellationToken operationToken = CancellationToken.None;

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                results: resultsStreamSink,
                errors: Stream.CreateSink<Exception>(),
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: (v, factory, token) =>
                {
                    operationToken = token;

                    return Task.FromResult(factory.FromValue(v));
                },
                strategy: new StrategyTokenStrategy(strategySource.Token),
                inputConverter: static v => v);

        // The operation ends before its first await. Thus, its start and its end ran on this thread
        // when the send returns, and the linked source is disposed.
        sourceStreamSink.Send(1);

        await Assert.That(received).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
        await Assert.That(operationToken.CanBeCanceled).IsTrue().Because("the token comes from the linked source");

        // ReSharper disable once MethodHasAsyncOverload - CancelAsync arrived in .NET 8, and this
        // compiles for net472 as well.
        strategySource.Cancel();

        await Assert.That(operationToken.IsCancellationRequested).IsFalse();

        status.Dispose();
    }

    // The pipeline does not wait for the Task of a start. A fault of that Task must reach the
    // report, which also marks the Task as observed. That holds for a Task that faults after the
    // call, and for a Task that faulted before it. A Task that ran to completion gets no
    // continuation, and a check of the status that also skips a faulted Task fails here.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task FireAndForgetGivesTheFaultOfTheTaskToTheReport(bool faultedBeforeTheCall)
    {
        InvalidOperationException fault = new("The Task faults.");
        TaskCompletionSource<bool> gate = new();
        List<Exception> reported = [];

        if (faultedBeforeTheCall)
        {
            gate.SetException(fault);
        }

        AsyncMapExecutionManager<int, int, int>.FireAndForget(
            task: gate.Task,
            report: e =>
            {
                lock (reported)
                {
                    reported.Add(e);
                }
            });

        if (!faultedBeforeTheCall)
        {
            gate.SetException(fault);
        }

        TestUtil.WaitUntil(() =>
        {
            lock (reported)
            {
                return reported.Count > 0;
            }
        });

        await Assert.That(reported.Count).IsEqualTo(1);
        await Assert.That(reported[0]).IsSameReferenceAs(fault);
    }

    // Reads a snapshot through each path: the index and a foreach on the snapshot type, and the
    // index and an enumeration through IReadOnlyList. Fails where two paths disagree, or where
    // Count does not agree with them.
    private static List<(int Value, AsyncItemStatus Status)> Read(AsyncItemsSnapshot<int> items)
    {
        List<(int Value, AsyncItemStatus Status)> byIndex = [];

        // ReSharper disable once ForCanBeConvertedToForeach - This reads each item by its index.
        // ReSharper disable once LoopCanBeConvertedToQuery - This reads each item by its index.
        for (int i = 0; i < items.Count; i++)
        {
            byIndex.Add((items[i].Value, items[i].Status));
        }

        List<(int Value, AsyncItemStatus Status)> byForeach = [];

        // ReSharper disable once ForeachCanBeConvertedToQueryUsingAnotherGetEnumerator - This reads through the struct enumerator of the type.
        foreach (AsyncItem<int> item in items)
        {
            byForeach.Add((item.Value, item.Status));
        }

#pragma warning disable CA1859 // The test reads through the interface on purpose.
        IReadOnlyList<AsyncItem<int>> list = items;
#pragma warning restore CA1859 // The test reads through the interface on purpose.
        List<(int Value, AsyncItemStatus Status)> byListIndex = [];

        // ReSharper disable once ForCanBeConvertedToForeach - This reads each item by its index.
        // ReSharper disable once LoopCanBeConvertedToQuery - This reads each item by its index.
        for (int i = 0; i < list.Count; i++)
        {
            byListIndex.Add((list[i].Value, list[i].Status));
        }

        List<(int Value, AsyncItemStatus Status)> byEnumeration = [.. list.Select(static i => (i.Value, i.Status))];

        return byIndex.SequenceEqual(byForeach)
            && byIndex.SequenceEqual(byListIndex)
            && byIndex.SequenceEqual(byEnumeration)
                ? byIndex
                : throw new InvalidOperationException("The paths that read the items disagree.");
    }

    private static List<(int Value, AsyncItemStatus Status)> Snapshot(AsyncMapStatus<int> status) =>
        [.. status.ItemsCell.Sample().Select(static i => (i.Value, i.Status))];

    private static List<int> Started(List<int> started)
    {
        lock (started)
        {
            return [.. started];
        }
    }

    /// <summary>
    ///     Starts each item immediately and records the converted value of each item
    ///     at its admission.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class RecordingStrategy<TStrategyInput>
        : AsyncConcurrencyStrategy<TStrategyInput, object?>
    {
        // This state is global and is not the state of one MapAsync call. A TState object holds
        // the state of one MapAsync call.
        private readonly List<TStrategyInput> admittedValues = [];

        public IReadOnlyList<TStrategyInput> AdmittedValues => this.admittedValues;

        protected override object? CreateState() => null;

        protected internal override AsyncStrategyStep<TStrategyInput, object?> Admit(
            object? state,
            AsyncQueuedItem<TStrategyInput> incoming,
            IReadOnlyList<AsyncTrackedItem<TStrategyInput>> tracked)
        {
            this.admittedValues.Add(incoming.Value);

            return new AsyncStrategyStep<TStrategyInput, object?>(
                state: state,
                start: [new AsyncToStart<TStrategyInput>(incoming)]);
        }

        protected internal override AsyncStrategyResult<TStrategyInput, object?> OnCompleted(
            object? state,
            AsyncQueuedItem<TStrategyInput> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<TStrategyInput>> tracked) =>
            new(state: state, publish: true, next: AsyncToStart<TStrategyInput>.None);

        protected internal override AsyncStrategyStep<TStrategyInput, object?> OnCanceled(
            object? state,
            IReadOnlyList<AsyncQueuedItem<TStrategyInput>> canceled,
            IReadOnlyList<AsyncTrackedItem<TStrategyInput>> tracked) =>
            new(state: state, start: AsyncToStart<TStrategyInput>.None);
    }

    /// <summary>
    ///     Starts each item immediately and keeps each item that it admits. Thus, a
    ///     test can read the cancellation of an item.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class KeepItemsStrategy : AsyncConcurrencyStrategy<int, object?>
    {
        // This state is global and is not the state of one MapAsync call, as in RecordingStrategy.
        private readonly List<AsyncQueuedItem<int>> items = [];

        public AsyncQueuedItem<int> FirstItem => this.items[0];

        protected override object? CreateState() => null;

        protected internal override AsyncStrategyStep<int, object?> Admit(
            object? state,
            AsyncQueuedItem<int> incoming,
            IReadOnlyList<AsyncTrackedItem<int>> tracked)
        {
            this.items.Add(incoming);

            return new AsyncStrategyStep<int, object?>(state: state, start: [new AsyncToStart<int>(incoming)]);
        }

        protected internal override AsyncStrategyResult<int, object?> OnCompleted(
            object? state,
            AsyncQueuedItem<int> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, publish: true, next: AsyncToStart<int>.None);

        protected internal override AsyncStrategyStep<int, object?> OnCanceled(
            object? state,
            IReadOnlyList<AsyncQueuedItem<int>> canceled,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, start: AsyncToStart<int>.None);
    }

    /// <summary>
    ///     Starts each item immediately and keeps a weak reference to each item that it
    ///     admits. Thus, a test can see whether other code keeps an item.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class WeakItemsStrategy : AsyncConcurrencyStrategy<int, object?>
    {
        // This state is global and is not the state of one MapAsync call, as in RecordingStrategy.
        private readonly List<WeakReference> items = [];

        public WeakReference FirstItem => this.items[0];

        protected override object? CreateState() => null;

        protected internal override AsyncStrategyStep<int, object?> Admit(
            object? state,
            AsyncQueuedItem<int> incoming,
            IReadOnlyList<AsyncTrackedItem<int>> tracked)
        {
            this.items.Add(new WeakReference(incoming));

            return new AsyncStrategyStep<int, object?>(state: state, start: [new AsyncToStart<int>(incoming)]);
        }

        protected internal override AsyncStrategyResult<int, object?> OnCompleted(
            object? state,
            AsyncQueuedItem<int> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, publish: true, next: AsyncToStart<int>.None);

        protected internal override AsyncStrategyStep<int, object?> OnCanceled(
            object? state,
            IReadOnlyList<AsyncQueuedItem<int>> canceled,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, start: AsyncToStart<int>.None);
    }

    /// <summary>
    ///     Starts each item immediately with a token of its own, and keeps each item
    ///     that it admits.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class StrategyTokenStrategy(in CancellationToken token) : AsyncConcurrencyStrategy<int, object?>
    {
        // This state is global and is not the state of one MapAsync call, as in RecordingStrategy.
        private readonly List<AsyncQueuedItem<int>> items = [];
        private readonly CancellationToken token = token;

        public AsyncQueuedItem<int> FirstItem => this.items[0];

        protected override object? CreateState() => null;

        protected internal override AsyncStrategyStep<int, object?> Admit(
            object? state,
            AsyncQueuedItem<int> incoming,
            IReadOnlyList<AsyncTrackedItem<int>> tracked)
        {
            this.items.Add(incoming);

            return new AsyncStrategyStep<int, object?>(
                state: state,
                start: [new AsyncToStart<int>(item: incoming, strategyToken: this.token)]);
        }

        protected internal override AsyncStrategyResult<int, object?> OnCompleted(
            object? state,
            AsyncQueuedItem<int> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, publish: true, next: AsyncToStart<int>.None);

        protected internal override AsyncStrategyStep<int, object?> OnCanceled(
            object? state,
            IReadOnlyList<AsyncQueuedItem<int>> canceled,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, start: AsyncToStart<int>.None);
    }

    /// <summary>
    ///     Starts each item immediately, and throws from each call of OnCompleted
    ///     after the first.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class FailSecondCompletionStrategy : AsyncConcurrencyStrategy<int, object?>
    {
        private int completions;

        protected override object? CreateState() => null;

        protected internal override AsyncStrategyStep<int, object?> Admit(
            object? state,
            AsyncQueuedItem<int> incoming,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, start: [new AsyncToStart<int>(incoming)]);

        protected internal override AsyncStrategyResult<int, object?> OnCompleted(
            object? state,
            AsyncQueuedItem<int> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            Interlocked.Increment(ref this.completions) > 1
                ? throw new InvalidOperationException("second completion")
                : new AsyncStrategyResult<int, object?>(state: state, publish: true, next: AsyncToStart<int>.None);

        protected internal override AsyncStrategyStep<int, object?> OnCanceled(
            object? state,
            IReadOnlyList<AsyncQueuedItem<int>> canceled,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, start: AsyncToStart<int>.None);
    }

    /// <summary>
    ///     Refuses a negative value. It cancels the value at its admission and never
    ///     promotes it.
    ///     That is the method that the base class documents to refuse a value, and
    ///     the cancel ends the item after that transaction. The other method
    ///     cancels the value and also returns it as an
    ///     <see cref="AsyncToStart{TInput}" /> to start in the same call.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class RejectNegativeStrategy : AsyncConcurrencyStrategy<int, object?>
    {
        protected override object? CreateState() => null;

        protected internal override AsyncStrategyStep<int, object?> Admit(
            object? state,
            AsyncQueuedItem<int> incoming,
            IReadOnlyList<AsyncTrackedItem<int>> tracked)
        {
            if (incoming.Value < 0)
            {
                incoming.Cancel();
                return new AsyncStrategyStep<int, object?>(state: state, start: AsyncToStart<int>.None);
            }

            return new AsyncStrategyStep<int, object?>(state: state, start: [new AsyncToStart<int>(incoming)]);
        }

        protected internal override AsyncStrategyResult<int, object?> OnCompleted(
            object? state,
            AsyncQueuedItem<int> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, publish: true, next: AsyncToStart<int>.None);

        protected internal override AsyncStrategyStep<int, object?> OnCanceled(
            object? state,
            IReadOnlyList<AsyncQueuedItem<int>> canceled,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, start: AsyncToStart<int>.None);
    }

    /// <summary>
    ///     Starts 0 at its admission and holds each other value. The end of 0 starts
    ///     1, 2, and 3, and the end of 1 starts 4.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class FanOutStrategy : AsyncConcurrencyStrategy<int, object?>
    {
        protected override object? CreateState() => null;

        protected internal override AsyncStrategyStep<int, object?> Admit(
            object? state,
            AsyncQueuedItem<int> incoming,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(
                state: state,
                start: incoming.Value == 0 ? [new AsyncToStart<int>(incoming)] : AsyncToStart<int>.None);

        protected internal override AsyncStrategyResult<int, object?> OnCompleted(
            object? state,
            AsyncQueuedItem<int> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<int>> tracked)
        {
            int[] next =
                item.Value switch
                {
                    0 => [1, 2, 3],
                    1 => [4],
                    _ => []
                };

            return new AsyncStrategyResult<int, object?>(
                state: state,
                publish: true,
                next:
                [
                    .. tracked
                        .Where(t => t.Status == AsyncItemStatus.Queued && next.Contains(t.Item.Value))
                        .Select(static t => new AsyncToStart<int>(t.Item))
                ]);
        }

        protected internal override AsyncStrategyStep<int, object?> OnCanceled(
            object? state,
            IReadOnlyList<AsyncQueuedItem<int>> canceled,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, start: AsyncToStart<int>.None);
    }

    /// <summary>
    ///     Cancels each incoming value and returns it as an
    ///     <see cref="AsyncToStart{TInput}" /> to promote in the same
    ///     call.
    ///     <see cref="RejectNegativeStrategy" /> does not return it. This test thus
    ///     runs the branch in <c>PromoteAndLaunch</c> for an item that a cancellation
    ///     removed with the Queued status, synchronously, in the transaction of the
    ///     admission. The usual path to that branch is a subsequent transaction: a
    ///     send on an external cancelAll stream or cancelMatching stream, or the end
    ///     of one item that promotes a Queued item.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class CancelAndPromoteSameItemStrategy : AsyncConcurrencyStrategy<int, object?>
    {
        public readonly List<int> CanceledCounts = [];

        protected override object? CreateState() => null;

        protected internal override AsyncStrategyStep<int, object?> Admit(
            object? state,
            AsyncQueuedItem<int> incoming,
            IReadOnlyList<AsyncTrackedItem<int>> tracked)
        {
            incoming.Cancel();
            return new AsyncStrategyStep<int, object?>(state: state, start: [new AsyncToStart<int>(incoming)]);
        }

        protected internal override AsyncStrategyResult<int, object?> OnCompleted(
            object? state,
            AsyncQueuedItem<int> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, publish: true, next: AsyncToStart<int>.None);

        protected internal override AsyncStrategyStep<int, object?> OnCanceled(
            object? state,
            IReadOnlyList<AsyncQueuedItem<int>> canceled,
            IReadOnlyList<AsyncTrackedItem<int>> tracked)
        {
            lock (this.CanceledCounts)
            {
                this.CanceledCounts.Add(canceled.Count);
            }

            return new AsyncStrategyStep<int, object?>(state: state, start: AsyncToStart<int>.None);
        }
    }

    /// <summary>
    ///     Names incorrect items to start for some values, and starts each other
    ///     value immediately. The state counts the admissions, and the strategy
    ///     records the state that each Admit gets. Thus, a test can see that a
    ///     transaction that fails discards the state.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class MisnamingStrategy : AsyncConcurrencyStrategy<int, int>
    {
        /// <summary>The end of this value names each Queued item and then each Running item.</summary>
        public const int EndNamesTheQueuedAndRunningItems = 1;

        /// <summary>Admit names this value two times.</summary>
        public const int NamedTwoTimes = 2;

        /// <summary>Admit names this value and then each Running item.</summary>
        public const int NamesTheRunningItems = 3;

        /// <summary>Admit names no item for this value, thus it stays Queued.</summary>
        public const int Held = 4;

        // This record is global and is not the state of one MapAsync call, as in RecordingStrategy.
        private readonly List<(int Value, int State)> admitStates = [];

        public IReadOnlyList<(int Value, int State)> AdmitStates => this.admitStates;

        protected override int CreateState() => 0;

        protected internal override AsyncStrategyStep<int, int> Admit(
            int state,
            AsyncQueuedItem<int> incoming,
            IReadOnlyList<AsyncTrackedItem<int>> tracked)
        {
            this.admitStates.Add((incoming.Value, state));

            IReadOnlyList<AsyncToStart<int>> start =
                incoming.Value switch
                {
                    NamedTwoTimes => [new AsyncToStart<int>(incoming), new AsyncToStart<int>(incoming)],
                    NamesTheRunningItems =>
                    [
                        new AsyncToStart<int>(incoming),
                        .. tracked
                            .Where(static t => t.Status == AsyncItemStatus.Running)
                            .Select(static t => new AsyncToStart<int>(t.Item))
                    ],
                    Held => AsyncToStart<int>.None,
                    _ => [new AsyncToStart<int>(incoming)]
                };

            return new AsyncStrategyStep<int, int>(state: state + 1, start: start);
        }

        protected internal override AsyncStrategyResult<int, int> OnCompleted(
            int state,
            AsyncQueuedItem<int> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(
                state: state,
                publish: true,
                next: item.Value == EndNamesTheQueuedAndRunningItems
                    ?
                    [
                        .. tracked
                            .Where(static t => t.Status == AsyncItemStatus.Queued)
                            .Concat(tracked.Where(static t => t.Status == AsyncItemStatus.Running))
                            .Select(static t => new AsyncToStart<int>(t.Item))
                    ]
                    : AsyncToStart<int>.None);

        protected internal override AsyncStrategyStep<int, int> OnCanceled(
            int state,
            IReadOnlyList<AsyncQueuedItem<int>> canceled,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, start: AsyncToStart<int>.None);
    }
}
