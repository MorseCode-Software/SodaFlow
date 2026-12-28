using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

// The end of an item has two transactions. The second one ends the item again after the first one
// fails. These tests are about an item whose second transaction also fails.
public sealed class MapAsyncFailedEndTests
{
    // The first transaction published the result of 1. The task fails with the exception of a kept
    // end, and not with the plain report. That exception holds the report that the errors get.
    [Test]
    public async Task AKeptEndThatThePipelinePublishedFailsItsExecuteTask()
    {
        using Pipeline pipeline = new(AsyncConcurrencyStrategyFactory.Queue<int>());

        Task<int> task = pipeline.Status.Execute(1);
        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(1));

        pipeline.Failing = true;
        pipeline.Operation.Release(input: 1, result: 10);

        // The pipeline fails the task before it sends the report to the errors.
        TestUtil.WaitUntil(() => task.IsCompleted && !pipeline.Reported.IsEmpty && !pipeline.Unhandled.IsEmpty);

        await AssertTheTaskOfAKeptEnd(pipeline: pipeline, task: task);
    }

    // The cancel of 1 ends it, and that end publishes nothing. Its two transactions fail. The task
    // fails as for a published end, and the pipeline does not cancel it.
    [Test]
    public async Task AKeptEndThatThePipelineDidNotPublishFailsItsExecuteTask()
    {
        using Pipeline pipeline = new(AsyncConcurrencyStrategyFactory.Queue<int>());

        Task<int> task = pipeline.Status.Execute(1);
        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(1));

        pipeline.Failing = true;
        pipeline.CancelAllStreamSink.Send(UnitInternal.Value);

        // The pipeline fails the task before it sends the report to the errors.
        TestUtil.WaitUntil(() => task.IsCompleted && !pipeline.Reported.IsEmpty && !pipeline.Unhandled.IsEmpty);

        await Assert.That(task.IsCanceled).IsFalse();
        await AssertTheTaskOfAKeptEnd(pipeline: pipeline, task: task);
    }

    // Only the first transaction of the end fails, and the second one removes the item. Thus, the
    // task fails with the plain report, as before the change of a kept end.
    [Test]
    public async Task ASecondEndThatCommitsGivesThePlainReportToTheExecuteTask()
    {
        using Pipeline pipeline = new(AsyncConcurrencyStrategyFactory.Queue<int>());

        Task<int> task = pipeline.Status.Execute(1);
        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(1));

        pipeline.FailOneTime();
        pipeline.Operation.Release(input: 1, result: 10);

        // The pipeline can answer the task before it sends the report to the errors.
        TestUtil.WaitUntil(() => task.IsCompleted && !pipeline.Reported.IsEmpty);

        await Assert.That(task.IsFaulted).IsTrue();
        await Assert.That(pipeline.Reported.Count).IsEqualTo(1);
        await Assert.That(task.Exception?.InnerException).IsTypeOf<TestDeliveryException>();
        await Assert.That(task.Exception?.InnerException).IsSameReferenceAs(pipeline.Reported.Single());
        await Assert.That(pipeline.Unhandled.IsEmpty).IsTrue();
        await Assert.That(pipeline.Status.ItemsCell.Sample().Count).IsEqualTo(0);
    }

    // The admission of 2 tries the end of 1 again, after its transaction. With Queue, 2 waits for
    // the end of 1. Thus, the start of 2 shows that the strategy got that end.
    [Test]
    public async Task AnAdmissionTriesAFailedEndAgain()
    {
        using Pipeline pipeline = new(AsyncConcurrencyStrategyFactory.Queue<int>());

        pipeline.FailTheEndOfOne();

        pipeline.Failing = false;
        pipeline.SourceStreamSink.Send(2);

        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(2));

        int[] values = [.. pipeline.Status.ItemsCell.Sample().Select(static i => i.Value)];

        await Assert.That(values).IsEquivalentTo([2]);
        await Assert.That(pipeline.Unhandled.Count).IsEqualTo(1);
    }

    // The release of a post sends 2. At depth 31, its admission is on this thread, and the retry
    // after the release of that admission runs at the depth limit of the core. There, the retry
    // cannot open a transaction, thus it goes to the thread pool. At 30, the retry is on this thread.
    [Test]
    [Arguments(30)]
    [Arguments(31)]
    public async Task AnAdmissionFromAReleaseAtEachDepthTriesAFailedEndAgain(int depth)
    {
        using Pipeline pipeline = new(AsyncConcurrencyStrategyFactory.Queue<int>());

        pipeline.FailTheEndOfOne();

        pipeline.Failing = false;

        StreamSink<int> sourceStreamSink = pipeline.SourceStreamSink;

        RunInAReleaseAtDepth(depth: depth, action: () => sourceStreamSink.Send(2));

        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(2));

        int[] values = [.. pipeline.Status.ItemsCell.Sample().Select(static i => i.Value)];

        await Assert.That(values).IsEquivalentTo([2]);
        await Assert.That(pipeline.Unhandled.Count).IsEqualTo(1);
    }

    [Test]
    public async Task TheEndOfAnOtherItemTriesAFailedEndAgain()
    {
        using Pipeline pipeline = new(AsyncConcurrencyStrategyFactory.Parallel(0));

        pipeline.SourceStreamSink.Send(2);
        pipeline.FailTheEndOfOne();

        pipeline.Failing = false;
        pipeline.Operation.Release(input: 2, result: 20);

        TestUtil.WaitUntil(() => pipeline.Status.ItemsCell.Sample().Count == 0);

        await Assert.That(pipeline.Results.Contains(20)).IsTrue();
        await Assert.That(pipeline.Unhandled.Count).IsEqualTo(1);
    }

    // The operation of 1 has its end, thus the cancel starts no new end of 1.
    [Test]
    public async Task ACancelTriesAFailedEndAgain()
    {
        using Pipeline pipeline = new(AsyncConcurrencyStrategyFactory.Queue<int>());

        pipeline.FailTheEndOfOne();

        pipeline.Failing = false;
        pipeline.CancelAllStreamSink.Send(UnitInternal.Value);

        TestUtil.WaitUntil(() => pipeline.Status.ItemsCell.Sample().Count == 0);

        await Assert.That(pipeline.Unhandled.Count).IsEqualTo(1);
    }

    // Each admission tries the end of 1 again, and each try fails. handleException gets the first
    // failure and two failures of the tries, and no more.
    [Test]
    public async Task AFailedEndGoesToHandleExceptionThreeTimesAtTheMost()
    {
        using Pipeline pipeline = new(AsyncConcurrencyStrategyFactory.Parallel(0));

        pipeline.FailTheEndOfOne();

        for (int value = 2; value <= 6; value++)
        {
            pipeline.SourceStreamSink.Send(value);
        }

        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(6));

        // Each try runs on this thread after the transaction of its admission. Thus, each one ran
        // before this point.
        await Assert.That(pipeline.Unhandled.Count).IsEqualTo(3);
        await Assert.That(pipeline.Unhandled.All(static e => e is AggregateException)).IsTrue();
        await Assert.That(pipeline.Status.ItemsCell.Sample().Count).IsEqualTo(6);
    }

    // Dispose tries the end one time, and that try fails. Then the pipeline drops the end. Thus, a
    // send after the failure stops does not end the item. With cancelOnDispose, the cancel of the
    // item also asks for a retry, and the retry goes to OnCanceled.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ADisposalTriesAFailedEndOneTimeAndThenDropsIt(bool cancelOnDispose)
    {
        using Pipeline pipeline =
            new(strategy: AsyncConcurrencyStrategyFactory.Queue<int>(), cancelOnDispose: cancelOnDispose);

        pipeline.FailTheEndOfOne();

        pipeline.Status.Dispose();

        await Assert.That(pipeline.Unhandled.Count).IsEqualTo(2);

        pipeline.Failing = false;
        pipeline.SourceStreamSink.Send(2);

        await Assert.That(pipeline.Status.ItemsCell.Sample().Count).IsEqualTo(1);
        await Assert.That(pipeline.Unhandled.Count).IsEqualTo(2);
    }

    // The two transactions of the end of 1 fail after the disposal, thus the pipeline drops that
    // end. The end of 2 commits after the failure stops. A kept end gets a retry after that end, and
    // the retry removes 1. Thus, 1 must stay in Items.
    [Test]
    public async Task AnEndThatFailsAfterADisposalIsDroppedAndGetsNoRetry()
    {
        using Pipeline pipeline = new(strategy: AsyncConcurrencyStrategyFactory.Parallel(0), cancelOnDispose: false);

        pipeline.SourceStreamSink.Send(1);
        pipeline.SourceStreamSink.Send(2);
        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(1) && pipeline.Operation.HasStarted(2));

        pipeline.Status.Dispose();

        pipeline.Failing = true;
        pipeline.Operation.Release(input: 1, result: 10);
        TestUtil.WaitUntil(() => !pipeline.Unhandled.IsEmpty);

        // The end of 2, and a retry after it, run on this thread in the release.
        pipeline.Failing = false;
        pipeline.Operation.Release(input: 2, result: 20);
        TestUtil.WaitUntil(() => pipeline.Results.Contains(20));

        int[] values = [.. pipeline.Status.Items.Sample().Select(static i => i.Value)];

        await Assert.That(values).IsEquivalentTo([1]);
        await Assert.That(pipeline.Unhandled.Count).IsEqualTo(1);
    }

    // A start hook of the disposal cancels 1, and the two transactions of that end fail. Then the hook
    // throws, thus the disposal does not start, and the pipeline stays live. Before, the end came to
    // Keep while the disposal was in progress, and Keep read that as a disposal that ran. It dropped
    // the end, 1 stayed in Items, and with Queue no value after it started.
    [Test]
    public async Task ADisposalThatDoesNotStartKeepsAnEndThatFailsWhileItIsInProgress()
    {
        using Pipeline pipeline = new(AsyncConcurrencyStrategyFactory.Queue<int>());

        pipeline.SourceStreamSink.Send(1);
        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(1));

        pipeline.Failing = true;

        // A local, thus the hook does not capture the pipeline that the test disposes at its end.
        StreamSink<UnitInternal> cancelAllStreamSink = pipeline.CancelAllStreamSink;

        Exception? disposalFailure =
            DisposeWithAStartHookThatThrows(
                pipeline: pipeline,
                inTheHook: () => cancelAllStreamSink.Send(UnitInternal.Value));

        await AssertThePipelineKeptTheEndOfOne(
            pipeline: pipeline,
            disposalFailure: disposalFailure,
            send: 2,
            starts: 2);
    }

    // The end of 1 is a kept end. A start hook of the disposal sends 2, and the retry after that
    // admission fails. Then the hook throws, thus the disposal does not start. Before, the retry read
    // the disposal in progress as a disposal that ran. It took the retry as the last one, and dropped
    // the end.
    [Test]
    public async Task ADisposalThatDoesNotStartKeepsAKeptEndWhoseRetryFailsWhileItIsInProgress()
    {
        using Pipeline pipeline = new(AsyncConcurrencyStrategyFactory.Queue<int>());

        pipeline.FailTheEndOfOne();

        // A local, thus the hook does not capture the pipeline that the test disposes at its end.
        StreamSink<int> sourceStreamSink = pipeline.SourceStreamSink;

        Exception? disposalFailure =
            DisposeWithAStartHookThatThrows(pipeline: pipeline, inTheHook: () => sourceStreamSink.Send(2));

        await Assert.That(pipeline.Unhandled.Count).IsEqualTo(2).Because("the retry in the hook failed");

        await AssertThePipelineKeptTheEndOfOne(
            pipeline: pipeline,
            disposalFailure: disposalFailure,
            send: 3,
            starts: 2);
    }

    // Calls Dispose with a start hook that runs inTheHook and then throws. The hook acts only at the
    // first start of a transaction on this thread, and that is the start of the disposal. The hook
    // holds the lock of the transactions. Thus, no transaction on a different thread runs in the
    // hook, and the test does not depend on a race.
    private static Exception? DisposeWithAStartHookThatThrows(Pipeline pipeline, Action inTheHook)
    {
        InvalidOperationException hookFailure = new("The hook fails the start of the disposal.");
        int thread = Environment.CurrentManagedThreadId;
        bool ran = false;
        Exception? disposalFailure = null;

        using IDisposable hook =
            Transaction.OnStart(() =>
            {
                if (Environment.CurrentManagedThreadId != thread || ran)
                {
                    return;
                }

                ran = true;
                inTheHook();

                throw hookFailure;
            });

        try
        {
            pipeline.Status.Dispose();
        }
        catch (Exception e)
        {
            disposalFailure = e;
        }

        return ran ? disposalFailure : new InvalidOperationException("The hook did not run.");
    }

    // The disposal failed, thus the pipeline is live. The admission of send tries the end of 1 again,
    // and that retry removes 1. With Queue, the first value after 1 then starts.
    private static async Task AssertThePipelineKeptTheEndOfOne(
        Pipeline pipeline,
        Exception? disposalFailure,
        int send,
        int starts)
    {
        await Assert.That(disposalFailure?.Message).IsEqualTo("The hook fails the start of the disposal.");

        pipeline.Failing = false;
        pipeline.SourceStreamSink.Send(send);

        bool started =
            SpinWait.SpinUntil(condition: () => pipeline.Operation.HasStarted(starts), millisecondsTimeout: 5_000);

        int[] values = [.. pipeline.Status.Items.Sample().Select(static i => i.Value)];

        await Assert.That(values).DoesNotContain(1).Because("the retry removes the end of 1");
        await Assert.That(started).IsTrue().Because("with Queue, the first value after 1 starts after the end of 1");
    }

    // The task of a kept end fails with a TestEndNotRecordedException. Its report is the report that
    // the errors get. The second failure goes to handleException, and the item stays in ItemsCell.
    private static async Task AssertTheTaskOfAKeptEnd(Pipeline pipeline, Task task)
    {
        await Assert.That(task.IsFaulted).IsTrue();
        await Assert.That(pipeline.Reported.Count).IsEqualTo(1);
        await Assert.That(pipeline.Reported.Single()).IsTypeOf<TestDeliveryException>();

        Exception? exception = task.Exception?.InnerException;

        await Assert.That(exception).IsTypeOf<TestEndNotRecordedException>();

        TestEndNotRecordedException notRecorded =
            exception as TestEndNotRecordedException ??
            throw new InvalidOperationException("The task has no TestEndNotRecordedException.");

        await Assert.That(notRecorded.Report).IsSameReferenceAs(pipeline.Reported.Single());
        await Assert.That(notRecorded.InnerException).IsSameReferenceAs(pipeline.Reported.Single());
        await Assert.That(pipeline.Unhandled.Count).IsEqualTo(1);
        await Assert.That(pipeline.Unhandled.Single()).IsTypeOf<AggregateException>();
        await Assert.That(pipeline.Status.ItemsCell.Sample().Count).IsEqualTo(1);
    }

    // The core counts the after-release runs on one thread, and refuses a new transaction at the
    // limit. A post whose action throws runs its release after the lock is free. A release that
    // posts again thus goes one level deeper. This runs the action in the release at the depth
    // that the test gives, on this thread. The release of a transaction that the action opens runs
    // one level deeper again.
    internal static void RunInAReleaseAtDepth(int depth, Action action)
    {
        InvalidOperationException deeper = new("The test fails this post to go one level deeper.");
        Exception? actionFailure = null;
        bool ran = false;

        try
        {
            TransactionInternal.PostImpl(action: () => throw deeper, onFailure: _ => Release(1));
        }
        catch (Exception)
        {
            // Each post of the chain fails, thus its throw comes out here.
        }

        if (!ran)
        {
            throw new InvalidOperationException($"The chain did not come to depth {depth}.");
        }

        if (actionFailure is not null)
        {
            throw new InvalidOperationException(message: "The action failed.", innerException: actionFailure);
        }

        return;

        void Release(int level)
        {
            if (level < depth)
            {
                TransactionInternal.PostImpl(action: () => throw deeper, onFailure: _ => Release(level + 1));

                return;
            }

            // The release must be at the depth that the test gives.
            if (TransactionInternal.IsAtTheAfterReleaseDepthLimit() != depth >= TransactionInternal.AfterReleaseDepthLimit)
            {
                return;
            }

            ran = true;

            try
            {
                action();
            }
            catch (Exception e)
            {
                actionFailure = e;
            }
        }
    }

    // A pipeline with a listener on ItemsCell. That listener throws, while Failing is true, for each
    // queue that does not hold the item of 1. Thus, while Failing is true, the end of 1 fails, and
    // each other edit of the queue commits.
    private sealed class Pipeline : IDisposable
    {
        private readonly IListener errorsListener;
        private readonly IListener itemsListener;
        private readonly IListener resultsListener;
        private volatile bool failing;
        private volatile bool failOneTime;

        public Pipeline(AsyncConcurrencyStrategyBase<int> strategy, bool cancelOnDispose = true)
        {
            StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
            StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

            this.Status =
                this.SourceStreamSink.MapAsyncImpl(
                    results: resultsStreamSink,
                    errors: errorsStreamSink,
                    handleException: this.Unhandled.Enqueue,
                    createDeliveryException: TestDeliveryException.Create,
                    createEndNotRecordedException: TestEndNotRecordedException.Create,
                    operation: this.Operation.Operation,
                    strategy: strategy,
                    inputConverter: static v => v,
                    cancelAllStream: this.CancelAllStreamSink,
                    cancelOnDispose: cancelOnDispose);

            this.resultsListener = resultsStreamSink.Listen(this.Results.Enqueue);
            this.errorsListener = errorsStreamSink.Listen(this.Reported.Enqueue);

            this.itemsListener =
                this.Status.ItemsCell.Updates()
                    // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local - The throw is the test.
                    .Listen(items =>
                    {
                        if (this.failing && items.All(static i => i.Value != 1))
                        {
                            if (this.failOneTime)
                            {
                                this.failing = false;
                            }

                            throw new InvalidOperationException("items listener");
                        }
                    });
        }

        public StreamSink<int> SourceStreamSink { get; } = Stream.CreateSink<int>();

        public StreamSink<UnitInternal> CancelAllStreamSink { get; } = Stream.CreateSink<UnitInternal>();

        public ControlledOperation<int, int> Operation { get; } = new();

        public AsyncMapStatus<int, int> Status { get; }

        public ConcurrentQueue<int> Results { get; } = new();

        public ConcurrentQueue<Exception> Reported { get; } = new();

        public ConcurrentQueue<Exception> Unhandled { get; } = new();

        public bool Failing
        {
            set => this.failing = value;
        }

        // The listener throws one time, and then stops. Thus, only the first transaction of the end
        // of 1 fails.
        public void FailOneTime()
        {
            this.failOneTime = true;
            this.failing = true;
        }

        // Admits 1 and releases it while Failing is true. Thus, each transaction of its end fails.
        // Failing stays true after this.
        public void FailTheEndOfOne()
        {
            this.SourceStreamSink.Send(1);
            TestUtil.WaitUntil(() => this.Operation.HasStarted(1));

            this.Failing = true;
            this.Operation.Release(input: 1, result: 10);

            TestUtil.WaitUntil(() => !this.Unhandled.IsEmpty);
        }

        public void Dispose()
        {
            this.Status.Dispose();
            this.itemsListener.Dispose();
            this.errorsListener.Dispose();
            this.resultsListener.Dispose();
        }
    }
}
