using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

/// <summary>
///     A custom strategy with a defect. The pipeline reports the defect as a failure of the
///     strategy, and not as a failure of a listener or a null reference.
/// </summary>
public sealed class MapAsyncStrategyFailureTests
{
    // Admit gives a start list that holds null. The send fails with the same exception as for each
    // other list that the pipeline refuses, and no item starts.
    [Test]
    public async Task AnAdmitWithANullEntryInItsStartListThrowsAndStartsNothing()
    {
        using Pipeline pipeline = new(new DefectStrategy(DefectStrategy.Defect.NullInTheAdmitList));
        StreamSink<int> sourceStreamSink = pipeline.Source;

        await Assert.That(() => sourceStreamSink.Send(DefectStrategy.Defective))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("Could not start item, because the start list holds null.");

        await Assert.That(pipeline.Status.ItemsCell.Sample().Count).IsEqualTo(0);

        pipeline.Source.Send(1);

        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(1));
        await Assert.That(pipeline.Operation.HasStarted(DefectStrategy.Defective)).IsFalse();
        await Assert.That(pipeline.Unhandled).IsEmpty();
    }

    // OnCompleted throws one time. The report names the strategy, and its inner exception is the
    // exception of the strategy. The strategy made no decision about the outcome, thus the Task of
    // Execute fails with the report.
    [Test]
    public async Task AnOnCompletedThatThrowsOneTimeReportsTheStrategyAndFailsTheExecuteTask()
    {
        using Pipeline pipeline = new(new DefectStrategy(DefectStrategy.Defect.ThrowInOnCompleted));

        Task<int> task = pipeline.Status.Execute(DefectStrategy.Defective);

        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(DefectStrategy.Defective));
        pipeline.Operation.Release(input: DefectStrategy.Defective, result: 10);
        TestUtil.WaitUntil(() => task.IsCompleted && !pipeline.Errors.IsEmpty);

        await AssertTheStrategyReport(pipeline: pipeline, task: task, innerMessage: DefectStrategy.Thrown);
        await Assert.That(pipeline.Received).IsEmpty();
        await Assert.That(pipeline.Status.ItemsCell.Sample().Count).IsEqualTo(0);
        await Assert.That(pipeline.Unhandled).IsEmpty();
    }

    // OnCompleted gives a start list that holds null, and does not publish. The pipeline refuses
    // the list after OnCompleted. That is a failure of the strategy also.
    [Test]
    public async Task AnOnCompletedWithANullEntryInItsStartListReportsTheStrategyAndFailsTheExecuteTask()
    {
        using Pipeline pipeline = new(new DefectStrategy(DefectStrategy.Defect.NullInTheCompletionList));

        Task<int> task = pipeline.Status.Execute(DefectStrategy.Defective);

        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(DefectStrategy.Defective));
        pipeline.Operation.Release(input: DefectStrategy.Defective, result: 10);
        TestUtil.WaitUntil(() => task.IsCompleted && !pipeline.Errors.IsEmpty);

        await AssertTheStrategyReport(
            pipeline: pipeline,
            task: task,
            innerMessage: "Could not start item, because the start list holds null.");

        await Assert.That(pipeline.Unhandled).IsEmpty();
    }

    // OnCanceled throws one time. The report names the strategy. A cancellation ended the item, thus
    // the pipeline cancels the Task of Execute, as for each other cancellation.
    [Test]
    public async Task AnOnCanceledThatThrowsOneTimeReportsTheStrategyAndCancelsTheExecuteTask()
    {
        using Pipeline pipeline = new(new DefectStrategy(DefectStrategy.Defect.ThrowInOnCanceled));

        Task<int> task = pipeline.Status.Execute(DefectStrategy.Defective);

        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(DefectStrategy.Defective));
        pipeline.CancelAll.Send(UnitInternal.Value);
        TestUtil.WaitUntil(() => task.IsCompleted && !pipeline.Errors.IsEmpty);

        await Assert.That(task.IsCanceled).IsTrue();

        Exception report = pipeline.Errors.Single();
        await Assert.That(report).IsTypeOf<TestDeliveryException>();
        await Assert.That(report.Message).IsEqualTo(MapAsyncDeliveryExceptionBase.StrategyFailedMessage);
        await Assert.That(report.InnerException?.Message).IsEqualTo(DefectStrategy.Thrown);
        await Assert.That(pipeline.Unhandled).IsEmpty();
    }

    // A listener that throws still gives the report that names a listener. The task fails with it
    // because the first transaction published the outcome.
    [Test]
    public async Task AListenerThatThrowsStillGivesTheReportThatNamesAListener()
    {
        using Pipeline pipeline = new(new DefectStrategy(DefectStrategy.Defect.None));
        int throws = 0;

        using IListener listener =
            pipeline.Results.Listen(_ =>
            {
                if (Interlocked.Increment(ref throws) == 1)
                {
                    throw new InvalidOperationException("listener");
                }
            });

        Task<int> task = pipeline.Status.Execute(DefectStrategy.Defective);

        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(DefectStrategy.Defective));
        pipeline.Operation.Release(input: DefectStrategy.Defective, result: 10);
        TestUtil.WaitUntil(() => task.IsCompleted && !pipeline.Errors.IsEmpty);

        Exception report = pipeline.Errors.Single();
        await Assert.That(report.Message).IsEqualTo(MapAsyncDeliveryExceptionBase.DefaultMessage);
        await Assert.That(task.Exception?.InnerException).IsSameReferenceAs(report);
    }

    // OnCompleted throws at each call. The second end fails also, thus the Task fails with the
    // exception for an end that the pipeline cannot record. The strategy caused the two failures,
    // thus the message of that exception does not name a listener.
    [Test]
    public async Task AnOnCompletedThatThrowsAtEachCallGivesAnEndNotRecordedExceptionThatNamesNoListener()
    {
        using Pipeline pipeline = new(new DefectStrategy(DefectStrategy.Defect.ThrowInOnCompletedAtEachCall));

        Task<int> task = pipeline.Status.Execute(DefectStrategy.Defective);

        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(DefectStrategy.Defective));
        pipeline.Operation.Release(input: DefectStrategy.Defective, result: 10);
        TestUtil.WaitUntil(() => task.IsCompleted && !pipeline.Errors.IsEmpty);

        Exception? exception = task.Exception?.InnerException;

        await Assert.That(exception).IsTypeOf<TestEndNotRecordedException>();

        TestEndNotRecordedException notRecorded =
            exception as TestEndNotRecordedException ??
            throw new InvalidOperationException("The task has no TestEndNotRecordedException.");

        await Assert.That(notRecorded.Message).IsEqualTo(MapAsyncEndNotRecordedExceptionBase.DefaultMessage);
        await Assert.That(notRecorded.Message).DoesNotContain("listener");
        await Assert.That(notRecorded.Report).IsSameReferenceAs(pipeline.Errors.Single());
        await Assert.That(notRecorded.Report.Message).IsEqualTo(MapAsyncDeliveryExceptionBase.StrategyFailedMessage);
        await Assert.That(pipeline.Status.ItemsCell.Sample().Count).IsEqualTo(1);
    }

    // The operation fails, and OnCompleted throws before the send of that error. No listener of the
    // errors got the error, and the Task did not get it. Thus, the report holds it.
    [Test]
    public async Task AnOnCompletedThatThrowsAfterAFailedOperationKeepsTheErrorInTheReport()
    {
        using Pipeline pipeline = new(new DefectStrategy(DefectStrategy.Defect.ThrowInOnCompleted));
        InvalidOperationException failure = new("operation");

        Task<int> task = pipeline.Status.Execute(DefectStrategy.Defective);

        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(DefectStrategy.Defective));
        pipeline.Operation.Fail(input: DefectStrategy.Defective, error: failure);
        TestUtil.WaitUntil(() => task.IsCompleted && !pipeline.Errors.IsEmpty);

        await AssertTheStrategyReport(pipeline: pipeline, task: task, innerMessage: DefectStrategy.Thrown);

        TestDeliveryException report = (TestDeliveryException)pipeline.Errors.Single();
        await Assert.That(report.UndeliveredError.TryGetValue(out Exception undelivered)).IsTrue();
        await Assert.That(undelivered).IsSameReferenceAs(failure);
        await Assert.That(pipeline.Unhandled).IsEmpty();
    }

    // The operation fails, and the strategy does not publish the outcome. A listener stops the
    // transaction of that end. The strategy dropped the error, thus the report does not hold it.
    [Test]
    public async Task AStrategyThatDoesNotPublishAFailedOutcomeGivesAReportWithNoUndeliveredError()
    {
        using Pipeline pipeline = new(new DefectStrategy(DefectStrategy.Defect.DropTheOutcome));
        int throws = 0;

        Task<int> task = pipeline.Status.Execute(DefectStrategy.Defective);

        TestUtil.WaitUntil(() => pipeline.Operation.HasStarted(DefectStrategy.Defective));

        // The listen comes after the admission, thus the first update is the end of the item.
        using IListener listener =
            pipeline.Status.ItemsCell.Updates()
                .Listen(_ =>
                {
                    if (Interlocked.Increment(ref throws) == 1)
                    {
                        throw new InvalidOperationException("listener");
                    }
                });

        pipeline.Operation.Fail(input: DefectStrategy.Defective, error: new InvalidOperationException("operation"));
        TestUtil.WaitUntil(() => task.IsCompleted && !pipeline.Errors.IsEmpty);

        TestDeliveryException report = (TestDeliveryException)pipeline.Errors.Single();
        await Assert.That(report.Message).IsEqualTo(MapAsyncDeliveryExceptionBase.DefaultMessage);
        await Assert.That(report.UndeliveredError.TryGetValue(out _)).IsFalse();
        await Assert.That(task.IsCanceled).IsTrue();
    }

    private static async Task AssertTheStrategyReport(Pipeline pipeline, Task task, string innerMessage)
    {
        Exception report = pipeline.Errors.Single();

        await Assert.That(report).IsTypeOf<TestDeliveryException>();
        await Assert.That(report.Message).IsEqualTo(MapAsyncDeliveryExceptionBase.StrategyFailedMessage);
        await Assert.That(report.InnerException?.Message).IsEqualTo(innerMessage);
        await Assert.That(task.IsFaulted).IsTrue();
        await Assert.That(task.Exception?.InnerException).IsSameReferenceAs(report);
    }

    private sealed class Pipeline : IDisposable
    {
        private readonly IListener errorsListener;
        private readonly IListener resultsListener;

        public Pipeline(DefectStrategy strategy)
        {
            StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

            this.errorsListener = errorsStreamSink.Listen(this.Errors.Enqueue);
            this.resultsListener = this.Results.Listen(this.Received.Enqueue);

            this.Status =
                this.Source.MapAsyncImpl(
                    resultsStreamSink: this.Results,
                    errorsStreamSink: errorsStreamSink,
                    handleException: this.Unhandled.Enqueue,
                    createDeliveryException: TestDeliveryException.Create,
                    createEndNotRecordedException: TestEndNotRecordedException.Create,
                    operation: this.Operation.Operation,
                    strategy: strategy,
                    inputConverter: static v => v,
                    cancelAllStream: this.CancelAll);
        }

        public StreamSink<int> Source { get; } = Stream.CreateSink<int>();

        public StreamSink<int> Results { get; } = Stream.CreateSink<int>();

        public StreamSink<UnitInternal> CancelAll { get; } = Stream.CreateSink<UnitInternal>();

        public ControlledOperation<int, int> Operation { get; } = new();

        public ConcurrentQueue<Exception> Errors { get; } = new();

        public ConcurrentQueue<int> Received { get; } = new();

        public ConcurrentQueue<Exception> Unhandled { get; } = new();

        public AsyncMapStatus<int, int> Status { get; }

        public void Dispose()
        {
            this.Status.Dispose();
            this.resultsListener.Dispose();
            this.errorsListener.Dispose();
        }
    }

    // Starts each value at its admission, as Parallel does, and has one defect for the value
    // Defective. Each hook that throws throws only one time, thus the second end of the pipeline
    // commits. ThrowInOnCompletedAtEachCall is the exception: it throws at each call.
    private sealed class DefectStrategy(in DefectStrategy.Defect defect) : AsyncConcurrencyStrategy<int, object?>
    {
        public const int Defective = 7;

        public const string Thrown = "The strategy has a defect.";

        // The defect of a start list: one entry, and that entry is null.
        // ReSharper disable once NullableWarningSuppressionIsUsed - The defect is the null entry.
        private static readonly AsyncToStart<int>[] NullEntry = [null!];

        private readonly Defect defect = defect;
        private int throws;

        public enum Defect
        {
            None,
            NullInTheAdmitList,
            ThrowInOnCompleted,
            NullInTheCompletionList,
            ThrowInOnCanceled,
            ThrowInOnCompletedAtEachCall,
            DropTheOutcome
        }

        protected override object? CreateState() => null;

        protected internal override AsyncStrategyStep<int, object?> Admit(
            object? state,
            AsyncQueuedItem<int> incoming,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            this.defect == Defect.NullInTheAdmitList && incoming.Value == Defective
                ? new AsyncStrategyStep<int, object?>(state: state, start: NullEntry)
                : new AsyncStrategyStep<int, object?>(state: state, start: [new AsyncToStart<int>(incoming)]);

        protected internal override AsyncStrategyResult<int, object?> OnCompleted(
            object? state,
            AsyncQueuedItem<int> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<int>> tracked)
        {
            if (this.FirstTime(Defect.ThrowInOnCompleted) || this.defect == Defect.ThrowInOnCompletedAtEachCall)
            {
                throw new InvalidOperationException(Thrown);
            }

            return this.FirstTime(Defect.NullInTheCompletionList)
                ? new AsyncStrategyResult<int, object?>(state: state, publish: false, next: NullEntry)
                : new AsyncStrategyResult<int, object?>(
                    state: state,
                    publish: this.defect != Defect.DropTheOutcome,
                    next: AsyncToStart<int>.None);
        }

        protected internal override AsyncStrategyStep<int, object?> OnCanceled(
            object? state,
            IReadOnlyList<AsyncQueuedItem<int>> canceled,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            this.FirstTime(Defect.ThrowInOnCanceled)
                ? throw new InvalidOperationException(Thrown)
                : new AsyncStrategyStep<int, object?>(state: state, start: AsyncToStart<int>.None);

        private bool FirstTime(Defect hook) =>
            this.defect == hook && Interlocked.Exchange(location1: ref this.throws, value: 1) == 0;
    }
}
