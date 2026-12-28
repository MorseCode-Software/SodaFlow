using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

/// <summary>
///     Covers the time and the thread of the cancel of a tracked item. The
///     pipeline records the cancel while it holds the transaction lock, and it
///     cancels the token after the release of that lock.
/// </summary>
public sealed class MapAsyncCancellationTests
{
    /// <summary>The source of the cancel in a test.</summary>
    public enum Canceler
    {
        /// <summary>A send on the cancelAll stream.</summary>
        CancelAll,

        /// <summary>A disposal of the status, with cancelOnDispose true.</summary>
        Dispose,

        /// <summary>A second value to a SwitchLatest pipeline, which replaces the first run.</summary>
        SwitchLatest
    }

    // The callbacks of a token run on the thread that cancels it. The code after an await that a
    // callback completes runs there also. The pipeline cancels the token after the release of the
    // lock. Thus, that code runs with no transaction open, a transaction on a different thread can
    // run, and a send there is legal. Before, that code ran with the lock for each of the three. A
    // disposal also ran it in a listener callback, where a send throws.
    [Test]
    [Arguments(Canceler.CancelAll)]
    [Arguments(Canceler.Dispose)]
    [Arguments(Canceler.SwitchLatest)]
    public async Task TheCodeAfterACanceledAwaitRunsWithNoTransactionOpen(Canceler canceler)
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<UnitInternal> cancelAllStreamSink = Stream.CreateSink<UnitInternal>();
        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();
        ConcurrentQueue<int> otherReceived = new();

        TaskCompletionSource<(bool InTransaction, bool OtherSendEnded, Exception? SendHere)> cleanUp =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        using IListener listener = otherStreamSink.Listen(otherReceived.Enqueue);

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: async (v, factory, token) =>
                {
                    if (v != 1)
                    {
                        return factory.FromValue(v);
                    }

                    TaskCompletionSource<bool> canceled = new();

                    // ReSharper disable once UseAwaitUsing - CancellationTokenRegistration is only
                    // IAsyncDisposable from .NET Core 3.0, and this compiles for net472 as well.
                    using CancellationTokenRegistration registration =
                        token.Register(() => canceled.TrySetCanceled(token));

                    try
                    {
                        await canceled.Task.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // The code of an operation after the cancel, such as a clean up. The wait
                        // has a limit, thus a lock that this thread holds fails the test and does not
                        // stop the test run.
                        bool inTransaction = Transaction.IsActive();

                        bool otherSendEnded =
                            Task.Run(action: () => otherStreamSink.Send(1), cancellationToken: CancellationToken.None)
                                .Wait(millisecondsTimeout: 5_000, cancellationToken: CancellationToken.None);

                        Exception? sendHere = null;

                        try
                        {
                            otherStreamSink.Send(2);
                        }
                        catch (Exception e)
                        {
                            sendHere = e;
                        }

                        cleanUp.SetResult((inTransaction, otherSendEnded, sendHere));

                        throw;
                    }

                    return factory.FromValue(v);
                },
                strategy: canceler == Canceler.SwitchLatest
                    ? AsyncConcurrencyStrategyFactory.SwitchLatest<int>()
                    : AsyncConcurrencyStrategyFactory.Parallel(0),
                inputConverter: static v => v,
                cancelAllStream: cancelAllStreamSink,
                cancelOnDispose: true);

        // The operation starts inline after the release of the lock. Thus, it awaits its token now.
        sourceStreamSink.Send(1);

        switch (canceler)
        {
            case Canceler.CancelAll:
                cancelAllStreamSink.Send(UnitInternal.Value);
                break;
            case Canceler.Dispose:
                status.Dispose();
                break;
            case Canceler.SwitchLatest:
                sourceStreamSink.Send(2);
                break;
            default:
                throw new ArgumentOutOfRangeException(
                    paramName: nameof(canceler),
                    actualValue: canceler,
                    message: null);
        }

        (bool inTransaction, bool otherSendEnded, Exception? sendHere) = await cleanUp.Task;

        await Assert.That(inTransaction).IsFalse();

        await Assert.That(otherSendEnded)
            .IsTrue()
            .Because("a transaction on a different thread must not wait for the code after the await");

        await Assert.That(sendHere).IsNull();

        TestUtil.WaitUntil(() => otherReceived.Count == 2);

        status.Dispose();
    }

    // EndItem reads the record of a cancel when the operation returns, and the flush that publishes
    // takes the lock after that. Here, the operation returns in a transaction, which defers the flush
    // to the release of the lock. The same transaction then cancels. Thus, on one thread, the cancel
    // commits after that read and before the flush. A different thread that cancels while the flush
    // waits for the lock is the same condition. Before, the flush published the result, also for an
    // operation that ignores its token.
    [Test]
    [Arguments(Canceler.CancelAll, false)]
    [Arguments(Canceler.CancelAll, true)]
    [Arguments(Canceler.Dispose, false)]
    [Arguments(Canceler.Dispose, true)]
    public async Task ACancelThatCommitsAfterTheReturnOfTheOperationAndBeforeItsFlushPublishesNothing(
        Canceler canceler,
        bool execute)
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<UnitInternal> cancelAllStreamSink = Stream.CreateSink<UnitInternal>();
        TaskCompletionSource<int> gate = new();
        ConcurrentQueue<int> received = new();
        ConcurrentQueue<Exception> receivedErrors = new();

        using IListener resultsListener = resultsStreamSink.Listen(received.Enqueue);
        using IListener errorsListener = errorsStreamSink.Listen(receivedErrors.Enqueue);

        // The operation ignores its token.
        AsyncMapStatus<int, int> status =
            sourceStreamSink.MapAsyncImpl(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: async (v, factory, _) => factory.FromValue(await gate.Task.ConfigureAwait(false) + v),
                strategy: AsyncConcurrencyStrategyFactory.Parallel(0),
                inputConverter: static v => v,
                cancelAllStream: cancelAllStreamSink,
                cancelOnDispose: true);

        Task<int>? executed = null;

        if (execute)
        {
            executed = status.Execute(1);
        }
        else
        {
            sourceStreamSink.Send(1);
        }

        Transaction.RunVoid(() =>
        {
            // The continuation of the operation runs here, inline. Its end sees this transaction and
            // waits for the release of the lock.
            gate.SetResult(41);

            if (canceler == Canceler.CancelAll)
            {
                cancelAllStreamSink.Send(UnitInternal.Value);
            }
            else
            {
                status.Dispose();
            }
        });

        await Assert.That(received).IsEmpty().Because("a cancel that committed holds the result");
        await Assert.That(receivedErrors).IsEmpty();
        await Assert.That(status.ItemsCell.Sample().Count).IsEqualTo(0);

        if (executed != null)
        {
            await Assert.That(executed.IsCanceled).IsTrue();
        }

        status.Dispose();
    }

    // A Queue pipeline runs 1 and holds 2 and 3. A callback on the token of 1 throws at the disposal.
    // Before, that throw stopped the cancels at 1, made the transaction of Dispose fail, and came out
    // of Dispose. The listener of the trigger removed itself before the throw, thus nothing canceled
    // 2 and 3 again. The end of 1 then started 2 after the disposal.
    [Test]
    public async Task ACallbackOfATokenThatThrowsAtADisposalStartsNoQueuedItem()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        InvalidOperationException thrown = new("The callback of the token throws.");
        ConcurrentQueue<int> started = new();
        ConcurrentQueue<Exception> handled = new();

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: handled.Enqueue,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: (v, factory, token) => CancelableOperation(
                    value: v,
                    factory: factory,
                    started: started,
                    thrown: v == 1 ? thrown : null,
                    token: token),
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v,
                cancelOnDispose: true);

        sourceStreamSink.Send(1);
        sourceStreamSink.Send(2);
        sourceStreamSink.Send(3);

        await Assert.That(status.Dispose).ThrowsNothing();

        await Assert.That(started)
            .IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching)
            .Because("a queued item must not start after a disposal that canceled it");

        await Assert.That(status.ItemsCell.Sample().Count).IsEqualTo(0);
        await Assert.That(handled.Count).IsEqualTo(1);

        // The strategy gives no token, thus the operation gets the token of the item. The throw
        // comes in one AggregateException, from the source of the item. Before, a linked source
        // wrapped it in a second one.
        await Assert.That(((AggregateException)handled.Single()).InnerExceptions.Single())
            .IsSameReferenceAs(thrown);
    }

    // A Parallel pipeline runs 1, 2, and 3, and a callback on the token of 1 throws at the disposal.
    // The cancel of 2 and 3 must occur also. Before, the throw stopped the cancels at 1. Items 2 and
    // 3 continued with tokens that no code canceled.
    [Test]
    public async Task ACallbackOfATokenThatThrowsAtADisposalStopsNoOtherCancel()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        InvalidOperationException thrown = new("The callback of the token throws.");
        ConcurrentQueue<int> started = new();
        ConcurrentQueue<Exception> handled = new();

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: handled.Enqueue,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: (v, factory, token) => CancelableOperation(
                    value: v,
                    factory: factory,
                    started: started,
                    thrown: v == 1 ? thrown : null,
                    token: token),
                strategy: AsyncConcurrencyStrategyFactory.Parallel(0),
                inputConverter: static v => v,
                cancelOnDispose: true);

        sourceStreamSink.Send(1);
        sourceStreamSink.Send(2);
        sourceStreamSink.Send(3);

        await Assert.That(status.Dispose).ThrowsNothing();

        await Assert.That(started.OrderBy(static v => v))
            .IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);

        await Assert.That(status.ItemsCell.Sample().Count).IsEqualTo(0).Because("each operation obeys its token");
        await Assert.That(handled.Count).IsEqualTo(1);

        // The strategy gives no token, thus the operation gets the token of the item. The throw
        // comes in one AggregateException, from the source of the item. Before, a linked source
        // wrapped it in a second one.
        await Assert.That(((AggregateException)handled.Single()).InnerExceptions.Single())
            .IsSameReferenceAs(thrown);
    }

    // Waits for its token. Where `thrown` is not null, a second callback on the token throws it.
    private static async Task<MapAsyncResult<int>> CancelableOperation(
        int value,
        ResultFactory<int> factory,
        ConcurrentQueue<int> started,
        Exception? thrown,
        CancellationToken token)
    {
        started.Enqueue(value);

        TaskCompletionSource<int> canceled = new();

        // ReSharper disable UseAwaitUsing - CancellationTokenRegistration is only IAsyncDisposable
        // from .NET Core 3.0, and this compiles for net472 as well.
        using CancellationTokenRegistration ends = token.Register(() => canceled.TrySetCanceled(token));

        using CancellationTokenRegistration throws =
            thrown is null ? default : token.Register(() => throw thrown);

        // ReSharper restore UseAwaitUsing

        return factory.FromValue(await canceled.Task.ConfigureAwait(false) + value);
    }

    // A disposal that is not in a callback sends its trigger in its transaction. The trigger reads
    // the queue as it was at the start of that transaction, thus a value that the same transaction
    // admits is not in it, and the trigger does not cancel that value. Such a disposal comes only
    // from the body of a transaction: the code of a listener or of an operator runs in a callback,
    // where a disposal posts its trigger. The body runs before the admission, and the disposal
    // marks the pipeline as disposed at once. Thus, the admission refuses the value, whatever the
    // order of the send and the disposal in the body.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AValueThatTheTransactionOfADisposalSendsDoesNotStart(bool sendFirst)
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ConcurrentQueue<int> started = new();
        ConcurrentQueue<int> received = new();
        using IListener resultsListener = resultsStreamSink.Listen(received.Enqueue);

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: (v, factory, token) => CancelableOperation(
                    value: v,
                    factory: factory,
                    started: started,
                    thrown: null,
                    token: token),
                strategy: AsyncConcurrencyStrategyFactory.Parallel(0),
                inputConverter: static v => v,
                cancelOnDispose: true);

        Transaction.RunVoid(() =>
        {
            if (sendFirst)
            {
                sourceStreamSink.Send(1);
            }

            status.Dispose();

            if (!sendFirst)
            {
                sourceStreamSink.Send(1);
            }
        });

        await Assert.That(started).IsEmpty().Because("the disposal came before the admission");
        await Assert.That(status.ItemsCell.Sample().Count).IsEqualTo(0);
        await Assert.That(received).IsEmpty();
    }

    // At the second start of a transaction in the attach, a hook sends a value and then a cancellation.
    // Before, the link to the source was the first transaction, and the listener of each cancellation came
    // after it, in a different transaction. The value of the hook started, and no listener got its
    // cancellation. That item then ran to its end. Now the attach is one transaction, thus it has no second
    // start.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task NoCancellationIsLostWhileThePipelineAttaches(bool cancelMatching)
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<UnitInternal> cancelAllStreamSink = Stream.CreateSink<UnitInternal>();
        StreamSink<IReadOnlyCollection<int>> cancelMatchingStreamSink = Stream.CreateSink<IReadOnlyCollection<int>>();
        ConcurrentQueue<int> started = new();
        ConcurrentQueue<int> received = new();
        List<bool> running = [];
        int thread = Environment.CurrentManagedThreadId;
        int starts = 0;

        using IListener resultsListener = resultsStreamSink.Listen(received.Enqueue);

        // The hook runs for each transaction of the process, thus it acts only on this thread. No await comes
        // before its disposal, thus no other code runs on this thread in that time.
        IDisposable hook =
            Transaction.OnStart(() =>
            {
                if (Environment.CurrentManagedThreadId != thread || ++starts != 2)
                {
                    return;
                }

                sourceStreamSink.Send(starts);
                Cancel(starts);
            });

        AsyncMapStatus<int> status;

        try
        {
            status =
                sourceStreamSink.MapAsyncImpl(
                    resultsStreamSink: resultsStreamSink,
                    errorsStreamSink: errorsStreamSink,
                    handleException: TestUtil.Unexpected,
                    createDeliveryException: TestDeliveryException.Create,
                    createEndNotRecordedException: TestEndNotRecordedException.Create,
                    operation: async (v, factory, token) =>
                    {
                        started.Enqueue(v);

                        await Task.Delay(millisecondsDelay: Timeout.Infinite, cancellationToken: token)
                            .ConfigureAwait(false);

                        return factory.FromValue(v);
                    },
                    strategy: AsyncConcurrencyStrategyFactory.Parallel(0),
                    inputConverter: static v => v,
                    cancelAllStream: cancelMatching ? null : cancelAllStreamSink,
                    cancelMatchingStream: cancelMatching ? cancelMatchingStreamSink : null);
        }
        finally
        {
            hook.Dispose();
        }

        int startsOfTheAttach = starts;
        int[] startedInTheAttach = [.. started];
        Cell<bool> isRunningCell = status.IsRunningCell;

        // The item of the hook got a cancellation, thus it ends.
        bool endedAfterTheAttach =
            SpinWait.SpinUntil(condition: () => !isRunningCell.Sample(), millisecondsTimeout: 5_000);

        // A listener of a cell of the status gets the value at the attach first.
        using IListener runningListener = isRunningCell.Listen(running.Add);

        sourceStreamSink.Send(100);
        Cancel(100);
        TestUtil.WaitUntil(() => !isRunningCell.Sample());

        await Assert.That(endedAfterTheAttach).IsTrue().Because("the value of the hook came before a cancellation");
        await Assert.That(startsOfTheAttach).IsEqualTo(1).Because("the attach is one transaction");
        await Assert.That(startedInTheAttach).IsEmpty().Because("no value reached the pipeline before its link");

        await Assert.That(running)
            .IsEquivalentTo(expected: [false, true, false], ordering: CollectionOrdering.Matching);

        await Assert.That(started.Skip(startedInTheAttach.Length))
            .IsEquivalentTo(expected: [100], ordering: CollectionOrdering.Matching);

        await Assert.That(received).IsEmpty();

        status.Dispose();

        return;

        void Cancel(int value)
        {
            if (cancelMatching)
            {
                cancelMatchingStreamSink.Send([value]);
            }
            else
            {
                cancelAllStreamSink.Send(UnitInternal.Value);
            }
        }
    }

    // A throw at the start of a transaction of the attach fails the attach. Then nothing of the pipeline
    // stays linked to the source. Before, the link to the source had a transaction of its own. A throw at
    // the next transaction left that link, and each value of the source after it started an item.
    [Test]
    public async Task AFailedAttachLeavesNothingLinkedToTheSource()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        StreamSink<UnitInternal> cancelAllStreamSink = Stream.CreateSink<UnitInternal>();
        ConcurrentQueue<int> started = new();
        List<int> startedAfterAFailedAttach = [];
        int thread = Environment.CurrentManagedThreadId;
        int failAt = 0;
        AsyncMapStatus<int>? status = null;

        // The attach fails at the first start of a transaction, then at the second, and on until it does not
        // fail. Each failed attach gets a send of the source.
        while (status == null)
        {
            failAt++;

            int starts = 0;
            int failThisStart = failAt;
            Exception? failure = null;

            IDisposable hook =
                Transaction.OnStart(() =>
                {
                    if (Environment.CurrentManagedThreadId == thread && ++starts == failThisStart)
                    {
                        throw new InvalidOperationException("The hook fails this start.");
                    }
                });

            try
            {
                status =
                    sourceStreamSink.MapAsyncImpl(
                        resultsStreamSink: resultsStreamSink,
                        errorsStreamSink: errorsStreamSink,
                        handleException: TestUtil.Unexpected,
                        createDeliveryException: TestDeliveryException.Create,
                        createEndNotRecordedException: TestEndNotRecordedException.Create,
                        operation: (v, factory, _) =>
                        {
                            started.Enqueue(v);

                            return Task.FromResult(factory.FromValue(v));
                        },
                        strategy: AsyncConcurrencyStrategyFactory.Parallel(0),
                        inputConverter: static v => v,
                        cancelAllStream: cancelAllStreamSink);
            }
            catch (InvalidOperationException e)
            {
                failure = e;
            }
            finally
            {
                hook.Dispose();
            }

            if (failure != null)
            {
                sourceStreamSink.Send(failAt);
                startedAfterAFailedAttach.AddRange(started);
            }
        }

        await Assert.That(startedAfterAFailedAttach).IsEmpty().Because("a failed attach leaves no link to the source");

        await Assert.That(failAt)
            .IsEqualTo(2)
            .Because("the attach is one transaction, thus only its first start fails");

        status.Dispose();
    }
}
