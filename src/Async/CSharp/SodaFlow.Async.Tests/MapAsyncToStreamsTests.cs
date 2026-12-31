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

/// <summary>
///     The form of MapAsync that gives its results and its failures as streams of
///     the pipeline that it returns.
/// </summary>
public sealed class MapAsyncToStreamsTests
{
    [Test]
    public async Task AResultAndTheRemovalOfItsItemComeInOneTransaction()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        ControlledTask<string, string> op = new();

        using AsyncPipeline<string, string> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: op.Run,
            strategy: AsyncConcurrencyStrategy.Parallel());

        ConcurrentQueue<string> log = [];

        using IListener listener =
            pipeline.ResultsStream
                .Merge(
                    stream2: pipeline.ItemsCell.Updates().Map(static items => $"items {items.Count}"),
                    f: static (result, items) => $"{result} with {items}")
                .Listen(log.Enqueue);

        sourceStreamSink.Send("a");
        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => log.Count == 2);

        await Assert.That(log)
            .IsEquivalentTo(expected: ["items 1", "A with items 0"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AFailureNamesItsInput()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        ControlledTask<string, string> op = new();

        using AsyncPipeline<string, string> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: op.Run,
            strategy: AsyncConcurrencyStrategy.Parallel());

        List<string> results = [];
        List<AsyncFailure<string>> failures = [];
        using IListener resultsListener = pipeline.ResultsStream.Listen(results.Add);
        using IListener failuresListener = pipeline.ErrorsStream.Listen(failures.Add);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");

        InvalidOperationException disk = new("disk");
        InvalidOperationException network = new("network");
        op.Fail(input: "b", error: disk);
        TestUtil.WaitUntil(() => failures.Count == 1);
        op.Fail(input: "a", error: network);
        TestUtil.WaitUntil(() => failures.Count == 2);

        await Assert.That(failures.Select(static failure => (failure.Input, failure.Exception)))
            .IsEquivalentTo(expected: [("b", (Exception)disk), ("a", network)], ordering: CollectionOrdering.Matching);

        await Assert.That(results).IsEmpty();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AnOperationThatGivesNoTaskFailsWithItsInput(bool throws)
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        InvalidOperationException thrown = new("no task");

        using AsyncPipeline<int, int> pipeline = sourceStreamSink.MapAsync<int, int>(
            handleException: TestUtil.Unexpected,
            // ReSharper disable once NullableWarningSuppressionIsUsed - The pipeline must refuse this null.
            operation: (_, _) => throws ? throw thrown : null!,
            strategy: AsyncConcurrencyStrategy.Parallel());

        List<AsyncFailure<int>> failures = [];
        using IListener listener = pipeline.ErrorsStream.Listen(failures.Add);

        sourceStreamSink.Send(7);
        TestUtil.WaitUntil(() => failures.Count == 1);

        await Assert.That(failures[0].Input).IsEqualTo(7);
        await Assert.That(ReferenceEquals(objA: failures[0].Exception, objB: thrown)).IsEqualTo(throws);
        await Assert.That(failures[0].Exception).IsTypeOf<InvalidOperationException>();
    }

    // The queue changes at each send and at each end, and the cell of the sink form fires for each.
    [Test]
    public async Task IsRunningCellFiresOnlyWhenItsValueChanges()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        ControlledTask<int, int> op = new();

        using AsyncPipeline<int, int> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: op.Run,
            strategy: AsyncConcurrencyStrategy.Parallel());

        List<bool> running = [];
        using IListener listener = pipeline.IsRunningCell.Listen(running.Add);

        for (int i = 0; i < 5; i++)
        {
            sourceStreamSink.Send(i);
        }

        for (int i = 0; i < 5; i++)
        {
            op.Release(input: i, result: i);
        }

        TestUtil.WaitUntil(() => pipeline.ItemsCell.Sample().Count == 0);

        await Assert.That(running)
            .IsEquivalentTo(expected: [false, true, false], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task CancelAllStreamCancelsEachTrackedItem()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();
        ControlledTask<string, string> op = new();

        using AsyncPipeline<string, string> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: op.Run,
            strategy: AsyncConcurrencyStrategy.Queue(),
            options: new AsyncPipelineOptions<string> { CancelAllStream = cancelAllStreamSink });

        int outcomes = 0;
        using IListener resultsListener = pipeline.ResultsStream.Listen(_ => outcomes++);
        using IListener failuresListener = pipeline.ErrorsStream.Listen(_ => outcomes++);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        cancelAllStreamSink.Send(Unit.Value);
        TestUtil.WaitUntil(() => pipeline.ItemsCell.Sample().Count == 0);

        await Assert.That(op.IsCanceled("a")).IsTrue();
        await Assert.That(op.HasStarted("b")).IsFalse();
        await Assert.That(outcomes).IsEqualTo(0);
    }

    [Test]
    public async Task CancelWhereStreamCancelsTheItemsThatItsFunctionAccepts()
    {
        StreamSink<(int Document, string Text)> sourceStreamSink = Stream.CreateSink<(int Document, string Text)>();
        StreamSink<int> closesStreamSink = Stream.CreateSink<int>();
        ControlledTask<(int Document, string Text), string> op = new();

        using AsyncPipeline<(int Document, string Text), string> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: op.Run,
            strategy: AsyncConcurrencyStrategy.Parallel(),
            options: new AsyncPipelineOptions<(int Document, string Text)>
            {
                CancelWhereStream =
                    closesStreamSink.Map<int, Func<AsyncItem<(int Document, string Text)>, bool>>(static document =>
                        item => item.Value.Document == document)
            });

        sourceStreamSink.Send((1, "a"));
        sourceStreamSink.Send((2, "b"));
        sourceStreamSink.Send((1, "c"));
        closesStreamSink.Send(1);
        TestUtil.WaitUntil(() => pipeline.ItemsCell.Sample().Count == 1);

        await Assert.That(op.IsCanceled((1, "a"))).IsTrue();
        await Assert.That(op.IsCanceled((1, "c"))).IsTrue();
        await Assert.That(op.IsCanceled((2, "b"))).IsFalse();
        await Assert.That(pipeline.ItemsCell.Sample()[0].Value).IsEqualTo((2, "b"));
    }

    // Each overload gives the options to the pipeline itself.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task EachOverloadUsesEachOption(bool readsTheInput)
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();
        StreamSink<int> cancelAboveStreamSink = Stream.CreateSink<int>();
        ControlledTask<int, int> op = new();

        AsyncPipelineOptions<int> options = new()
        {
            CancelAllStream = cancelAllStreamSink,
            CancelWhereStream =
                cancelAboveStreamSink.Map<int, Func<AsyncItem<int>, bool>>(static limit => item => item.Value > limit),
            CancelOnDispose = false
        };

        AsyncPipeline<int, int> pipeline =
            readsTheInput
                ? sourceStreamSink.MapAsync(
                    handleException: TestUtil.Unexpected,
                    operation: op.Run,
                    strategy: AsyncConcurrencyStrategy.QueuePerGroup<int>().Create(static value => value),
                    options: options)
                : sourceStreamSink.MapAsync(
                    handleException: TestUtil.Unexpected,
                    operation: op.Run,
                    strategy: AsyncConcurrencyStrategy.Parallel(),
                    options: options);

        for (int i = 1; i <= 3; i++)
        {
            sourceStreamSink.Send(i);
        }

        cancelAboveStreamSink.Send(2);
        TestUtil.WaitUntil(() => pipeline.ItemsCell.Sample().Count == 2);
        await Assert.That(op.IsCanceled(3)).IsTrue();

        pipeline.Dispose();
        await Assert.That(op.IsCanceled(1)).IsFalse();

        cancelAllStreamSink.Send(Unit.Value);
        TestUtil.WaitUntil(() => pipeline.ItemsCell.Sample().Count == 0);
        await Assert.That(op.IsCanceled(1)).IsTrue();
        await Assert.That(op.IsCanceled(2)).IsTrue();
    }

    // The queue is empty between the two values, and the pipeline is not disposed.
    [Test]
    public async Task ACancellationStillWorksAfterThePipelineBecomesIdle()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();
        ControlledTask<string, string> op = new();

        using AsyncPipeline<string, string> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: op.Run,
            strategy: AsyncConcurrencyStrategy.Parallel(),
            options: new AsyncPipelineOptions<string>
            {
                CancelAllStream = cancelAllStreamSink,
                CancelOnDispose = false
            });

        sourceStreamSink.Send("a");
        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => pipeline.ItemsCell.Sample().Count == 0);

        sourceStreamSink.Send("b");
        cancelAllStreamSink.Send(Unit.Value);
        TestUtil.WaitUntil(() => pipeline.ItemsCell.Sample().Count == 0);
        await Assert.That(op.IsCanceled("b")).IsTrue();
    }

    [Test]
    public async Task CancelWhereStreamCancelsOneOfTwoItemsWithEqualValuesByItsId()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();

        StreamSink<Func<AsyncItem<string>, bool>> cancelWhereStreamSink =
            Stream.CreateSink<Func<AsyncItem<string>, bool>>();

        ControlledTask<string, string> op = new();

        using AsyncPipeline<string, string> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: op.Run,
            strategy: AsyncConcurrencyStrategy.Queue(),
            options: new AsyncPipelineOptions<string> { CancelWhereStream = cancelWhereStreamSink });

        sourceStreamSink.Send("first");
        sourceStreamSink.Send("same");
        sourceStreamSink.Send("same");

        AsyncItem<string>[] before = [.. pipeline.ItemsCell.Sample()];
        await Assert.That(before.Select(static item => item.Id).Distinct().Count()).IsEqualTo(3);

        await Assert.That(before.Select(static item => item.Status))
            .IsEquivalentTo(
                expected: [AsyncItemStatus.Running, AsyncItemStatus.Queued, AsyncItemStatus.Queued],
                ordering: CollectionOrdering.Matching);

        int id = before[1].Id;
        cancelWhereStreamSink.Send(item => item.Id == id);
        TestUtil.WaitUntil(() => pipeline.ItemsCell.Sample().Count == 2);

        await Assert.That(pipeline.ItemsCell.Sample().Select(static item => item.Id))
            .IsEquivalentTo(expected: [before[0].Id, before[2].Id], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AThrowFromTheFunctionOfCancelWhereStreamFailsItsSendAndCancelsNothing()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();

        StreamSink<Func<AsyncItem<string>, bool>> cancelWhereStreamSink =
            Stream.CreateSink<Func<AsyncItem<string>, bool>>();

        ControlledTask<string, string> op = new();

        using AsyncPipeline<string, string> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: op.Run,
            strategy: AsyncConcurrencyStrategy.Parallel(),
            options: new AsyncPipelineOptions<string> { CancelWhereStream = cancelWhereStreamSink });

        List<string> results = [];
        using IListener listener = pipeline.ResultsStream.Listen(results.Add);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");

        await Assert.That(() =>
                cancelWhereStreamSink.Send(static item =>
                    item.Value == "a" ? true : throw new InvalidOperationException("The test fails here.")))
            .Throws<InvalidOperationException>();

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => results.Count == 1);
        await Assert.That(results[0]).IsEqualTo("A");
    }

    [Test]
    public async Task ACancellationInATransactionThatFailsCancelsNothing()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();

        StreamSink<Func<AsyncItem<string>, bool>> cancelWhereStreamSink =
            Stream.CreateSink<Func<AsyncItem<string>, bool>>();

        ControlledTask<string, string> op = new();

        using AsyncPipeline<string, string> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: op.Run,
            strategy: AsyncConcurrencyStrategy.Parallel(),
            options: new AsyncPipelineOptions<string>
            {
                CancelAllStream = cancelAllStreamSink,
                CancelWhereStream = cancelWhereStreamSink
            });

        sourceStreamSink.Send("a");

        using (TestUtil.ThrowAfterThePipeline(cancelAllStreamSink))
        using (TestUtil.ThrowAfterThePipeline(cancelWhereStreamSink))
        {
            await Assert.That(() => cancelAllStreamSink.Send(Unit.Value)).Throws<InvalidOperationException>();
            await Assert.That(() => cancelWhereStreamSink.Send(static _ => true)).Throws<InvalidOperationException>();
        }

        await Assert.That(op.IsCanceled("a")).IsFalse();
        await Assert.That(pipeline.ItemsCell.Sample().Count).IsEqualTo(1);
    }

    [Test]
    public async Task AValueInATransactionThatFailsStartsNothing()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        ControlledTask<string, string> op = new();

        using AsyncPipeline<string, string> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: op.Run,
            strategy: AsyncConcurrencyStrategy.Queue());

        using (TestUtil.ThrowAfterThePipeline(sourceStreamSink))
        {
            await Assert.That(() => sourceStreamSink.Send("a")).Throws<InvalidOperationException>();
        }

        await Assert.That(pipeline.ItemsCell.Sample().Count).IsEqualTo(0);

        // The slot of the queue is free, thus the next value starts.
        sourceStreamSink.Send("b");
        await Assert.That(op.HasStarted("b")).IsTrue();
        await Assert.That(op.HasStarted("a")).IsFalse();
    }

    [Test]
    public async Task ADisposalCancelsTheTrackedItemsByDefault()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        ControlledTask<string, string> op = new();

        AsyncPipeline<string, string> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: op.Run,
            strategy: AsyncConcurrencyStrategy.Queue(),
            options: new AsyncPipelineOptions<string>());

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        pipeline.Dispose();
        sourceStreamSink.Send("c");
        TestUtil.WaitUntil(() => pipeline.ItemsCell.Sample().Count == 0);

        await Assert.That(op.IsCanceled("a")).IsTrue();
        await Assert.That(op.HasStarted("b")).IsFalse();
        await Assert.That(op.HasStarted("c")).IsFalse();
    }

    [Test]
    public async Task ADisposalWithCancelOnDisposeFalseLetsEachTrackedItemEnd()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        ControlledTask<string, string> op = new();

        AsyncPipeline<string, string> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: op.Run,
            strategy: AsyncConcurrencyStrategy.Queue(),
            options: new AsyncPipelineOptions<string> { CancelOnDispose = false });

        List<string> results = [];
        using IListener listener = pipeline.ResultsStream.Listen(results.Add);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        pipeline.Dispose();
        sourceStreamSink.Send("c");
        op.Release(input: "a", result: "A");
        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => results.Count == 2);

        await Assert.That(results).IsEquivalentTo(expected: ["A", "B"], ordering: CollectionOrdering.Matching);
        await Assert.That(op.HasStarted("c")).IsFalse();
    }

    // The sink form removes the listeners of the two streams at the disposal, and its items then run to
    // their ends.
    [Test]
    [Arguments(true, false)]
    [Arguments(false, false)]
    [Arguments(true, true)]
    [Arguments(false, true)]
    public async Task ACancellationAfterADisposalStopsTheItemsThatGoOn(bool all, bool disposesInATransaction)
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();

        StreamSink<Func<AsyncItem<string>, bool>> cancelWhereStreamSink =
            Stream.CreateSink<Func<AsyncItem<string>, bool>>();

        ControlledTask<string, string> op = new();

        AsyncPipeline<string, string> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: op.Run,
            strategy: AsyncConcurrencyStrategy.Queue(),
            options: new AsyncPipelineOptions<string>
            {
                CancelOnDispose = false,
                CancelAllStream = cancelAllStreamSink,
                CancelWhereStream = cancelWhereStreamSink
            });

        List<string> results = [];
        using IListener listener = pipeline.ResultsStream.Listen(results.Add);

        foreach (string value in (string[])["a", "b", "c"])
        {
            sourceStreamSink.Send(value);
        }

        if (disposesInATransaction)
        {
            Transaction.RunVoid(pipeline.Dispose);
        }
        else
        {
            pipeline.Dispose();
        }

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => op.HasStarted("b"));

        if (all)
        {
            cancelAllStreamSink.Send(Unit.Value);
        }
        else
        {
            cancelWhereStreamSink.Send(static _ => true);
        }

        TestUtil.WaitUntil(() => pipeline.ItemsCell.Sample().Count == 0);

        await Assert.That(op.IsCanceled("b")).IsTrue();
        await Assert.That(op.HasStarted("c")).IsFalse();
        await Assert.That(results).IsEquivalentTo(expected: ["A"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AStrategyThatReadsTheInputTakesTheInputOrABaseTypeOfIt()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        ControlledTask<string, string> op = new();

        using AsyncPipeline<string, string> byInput = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: op.Run,
            strategy: AsyncConcurrencyStrategy.QueuePerGroup<string>().Create(static value => value[0]));

        ControlledTask<string, string> baseOp = new();

        using AsyncPipeline<string, string> byBase = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: baseOp.Run,
            strategy: AsyncConcurrencyStrategy.QueuePerGroup<object>().Create(static value => $"{value}".Length));

        sourceStreamSink.Send("a1");
        sourceStreamSink.Send("a2");
        sourceStreamSink.Send("b12");

        await Assert.That(op.HasStarted("a1")).IsTrue();
        await Assert.That(op.HasStarted("a2")).IsFalse();
        await Assert.That(op.HasStarted("b12")).IsTrue();
        await Assert.That(baseOp.HasStarted("a2")).IsFalse();
        await Assert.That(baseOp.HasStarted("b12")).IsTrue();
    }

    [Test]
    public async Task AListenerThatStopsAResultGivesAFailureWithTheInputOfThatItem()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();

        using AsyncPipeline<string, int> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: static (value, _) => Task.FromResult(value.Length),
            strategy: AsyncConcurrencyStrategy.Queue());

        InvalidOperationException thrown = new("The test stops the send.");
        List<AsyncFailure<string>> failures = [];
        using IListener failuresListener = pipeline.ErrorsStream.Listen(failures.Add);

        using IListener throwing =
            // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local - The throw is the test.
            pipeline.ResultsStream.Listen(length =>
            {
                if (length == 3)
                {
                    throw thrown;
                }
            });

        sourceStreamSink.Send("one");
        sourceStreamSink.Send("three");
        TestUtil.WaitUntil(() => failures.Count == 1 && pipeline.ItemsCell.Sample().Count == 0);

        await Assert.That(failures[0].Input).IsEqualTo("one");
        await Assert.That(failures[0].Exception).IsTypeOf<MapAsyncDeliveryException>();
        await Assert.That(failures[0].Exception.InnerException).IsSameReferenceAs(thrown);
    }

    [Test]
    public async Task ExecuteGivesTheResultOrTheExceptionOfItsOwnValue()
    {
        CellSink<string> inputCellSink = Cell.CreateSink("cell");
        CellSink<Maybe<string>> maybeCellSink = Cell.CreateSink(Maybe<string>.None);
        InvalidOperationException thrown = new("disk");

        using AsyncPipeline<string, int> pipeline = Stream.Never<string>()
            .MapAsync(
                handleException: TestUtil.Unexpected,
                operation: (value, _) =>
                    value == "fail" ? Task.FromException<int>(thrown) : Task.FromResult(value.Length),
                strategy: AsyncConcurrencyStrategy.Parallel());

        await Assert.That(await pipeline.Execute("value")).IsEqualTo(5);
        await Assert.That(await pipeline.Execute(inputCellSink)).IsEqualTo(4);
        await Assert.That(await pipeline.Execute(maybeCellSink)).IsEqualTo(Maybe<int>.None);
        maybeCellSink.Send(Maybe.Some("ab"));
        await Assert.That(await pipeline.Execute(maybeCellSink)).IsEqualTo(Maybe.Some(2));

        // The Task has the exception of the operation, and the errors have the same one.
        List<AsyncFailure<string>> failures = [];
        using IListener listener = pipeline.ErrorsStream.Listen(failures.Add);

        InvalidOperationException? fault =
            // ReSharper disable once AccessToDisposedClosure - The assertion ends before the disposal.
            await Assert.That(() => pipeline.Execute("fail")).ThrowsExactly<InvalidOperationException>();

        await Assert.That(fault).IsSameReferenceAs(thrown);
        await Assert.That(failures.Count).IsEqualTo(1);
        await Assert.That(failures[0].Input).IsEqualTo("fail");
        await Assert.That(failures[0].Exception).IsSameReferenceAs(thrown);
    }

    // The strategies of #575 work with this form as with the form with sinks: a limit of two runs two items at a
    // time, a drop and a replacement cancel the Task of Execute, and neither one starts the operation or gives a
    // failure.
    [Test]
    public async Task ParallelWithALimitOfTwoStartsTheThirdValueAfterAnEnd()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        ControlledTask<string, string> op = new();

        using AsyncPipeline<string, string> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: op.Run,
            strategy: AsyncConcurrencyStrategy.Parallel(maxConcurrency: 2));

        ConcurrentQueue<string> results = [];
        using IListener listener = pipeline.ResultsStream.Listen(results.Enqueue);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        sourceStreamSink.Send("c");
        TestUtil.WaitUntil(() => op.HasStarted("a") && op.HasStarted("b"));

        await Assert.That(op.HasStarted("c")).IsFalse();

        op.Release(input: "b", result: "B");
        TestUtil.WaitUntil(() => op.HasStarted("c"));
        op.Release(input: "c", result: "C");
        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => results.Count == 3);

        await Assert.That(results).IsEquivalentTo(expected: ["B", "C", "A"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task DropWhileRunningCancelsAValueThatComesWhileOneRuns()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        ControlledTask<string, string> op = new();

        using AsyncPipeline<string, string> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: op.Run,
            strategy: AsyncConcurrencyStrategy.DropWhileRunning());

        ConcurrentQueue<string> results = [];
        ConcurrentQueue<AsyncFailure<string>> failures = [];
        using IListener resultsListener = pipeline.ResultsStream.Listen(results.Enqueue);
        using IListener failuresListener = pipeline.ErrorsStream.Listen(failures.Enqueue);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        Task<string> dropped = pipeline.Execute("b");

        await Assert.That(dropped.IsCanceled).IsTrue();

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => results.Count == 1);

        await Assert.That(op.HasStarted("b")).IsFalse();
        await Assert.That(results).IsEquivalentTo(expected: ["A"], ordering: CollectionOrdering.Matching);
        await Assert.That(failures).IsEmpty();
    }

    [Test]
    public async Task QueueLatestReplacesTheValueThatWaits()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        ControlledTask<string, string> op = new();

        using AsyncPipeline<string, string> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: op.Run,
            strategy: AsyncConcurrencyStrategy.QueueLatest());

        ConcurrentQueue<string> results = [];
        ConcurrentQueue<AsyncFailure<string>> failures = [];
        using IListener resultsListener = pipeline.ResultsStream.Listen(results.Enqueue);
        using IListener failuresListener = pipeline.ErrorsStream.Listen(failures.Enqueue);

        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => op.HasStarted("a"));

        Task<string> replaced = pipeline.Execute("b");
        sourceStreamSink.Send("c");

        await Assert.That(replaced.IsCanceled).IsTrue();

        op.Release(input: "a", result: "A");
        TestUtil.WaitUntil(() => op.HasStarted("c"));
        op.Release(input: "c", result: "C");
        TestUtil.WaitUntil(() => results.Count == 2);

        await Assert.That(op.HasStarted("b")).IsFalse();
        await Assert.That(results).IsEquivalentTo(expected: ["A", "C"], ordering: CollectionOrdering.Matching);
        await Assert.That(failures).IsEmpty();
    }

    // Each result that is above zero goes back to the source.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task TheSourceCanComeFromTheResultsThroughALoop(bool usesForwardReference)
    {
        StreamSink<int> startsStreamSink = Stream.CreateSink<int>();

        using AsyncPipeline<int, int> pipeline =
            usesForwardReference
                ? ForwardReference<AsyncPipeline<int, int>>.WithoutCaptures(pipelineLoop =>
                    CountDown(pipelineLoop.Map(static made => made.ResultsStream).SwitchS()))
                : Stream.Loop<int>()
                    .WithCaptures(resultsStreamLoop =>
                    {
                        AsyncPipeline<int, int> made = CountDown(resultsStreamLoop);

                        return (Stream: made.ResultsStream, Captures: made);
                    })
                    .Captures;

        List<int> results = [];
        using IListener listener = pipeline.ResultsStream.Listen(results.Add);

        startsStreamSink.Send(4);
        TestUtil.WaitUntil(() => results.Count == 4 && pipeline.ItemsCell.Sample().Count == 0);

        await Assert.That(results).IsEquivalentTo(expected: [3, 2, 1, 0], ordering: CollectionOrdering.Matching);

        return;

        AsyncPipeline<int, int> CountDown(Stream<int> resultsStream) =>
            startsStreamSink.OrElse(resultsStream.Filter(static n => n > 0))
                .MapAsync(
                    handleException: TestUtil.Unexpected,
                    operation: static (n, _) => Task.FromResult(n - 1),
                    strategy: AsyncConcurrencyStrategy.Queue());
    }

    // A caller can keep only what it made from a stream of the pipeline.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AListenerOfOneStreamKeepsThePipeline(bool ofTheResults)
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        List<string> log = [];

        IListener listener =
            ListenToANewPipeline(sourceStreamSink: sourceStreamSink, ofTheResults: ofTheResults, log: log.Add);

        Collect();
        sourceStreamSink.Send(1);
        sourceStreamSink.Send(-1);
        TestUtil.WaitUntil(() => log.Count == 1);

        await Assert.That(log[0]).IsEqualTo(ofTheResults ? "result 1" : "failure -1");
        listener.Dispose();
    }

    [Test]
    public async Task APipelineThatNoCodeHoldsStops()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        int started = 0;

        MakeAndDrop(sourceStreamSink: sourceStreamSink, onStart: () => started++);
        sourceStreamSink.Send(1);
        await Assert.That(started).IsEqualTo(1);

        Collect();
        sourceStreamSink.Send(2);
        await Assert.That(started).IsEqualTo(1);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void MakeAndDrop(Stream<int> sourceStreamSink, Action onStart)
    {
        using IListener listener =
            sourceStreamSink.MapAsync(
                    handleException: TestUtil.Unexpected,
                    operation: (value, _) =>
                    {
                        onStart();

                        return Task.FromResult(value);
                    },
                    strategy: AsyncConcurrencyStrategy.Parallel())
                .ResultsStream.Listen(static _ => { });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IListener ListenToANewPipeline(Stream<int> sourceStreamSink, bool ofTheResults, Action<string> log)
    {
        AsyncPipeline<int, int> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: static (value, _) =>
                value < 0 ? Task.FromException<int>(new InvalidOperationException("negative")) : Task.FromResult(value),
            strategy: AsyncConcurrencyStrategy.Parallel());

        return ofTheResults
            ? pipeline.ResultsStream.Listen(result => log($"result {result}"))
            : pipeline.ErrorsStream.Listen(failure => log($"failure {failure.Input}"));
    }

    private static void Collect()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    // An operation whose end a test controls, as ControlledOperation, with the shape of this form.
    private sealed class ControlledTask<TInput, TResult>
        where TInput : notnull
    {
        private readonly ConcurrentDictionary<TInput, TaskCompletionSource<TResult>> gates = new();
        private readonly ConcurrentDictionary<TInput, bool> startedInputs = new();

        public bool HasStarted(TInput input) => this.startedInputs.ContainsKey(input);

        public bool IsCanceled(TInput input) => this.GateFor(input).Task.IsCanceled;

        public void Release(TInput input, TResult result) => this.GateFor(input).TrySetResult(result);

        public void Fail(TInput input, Exception error) => this.GateFor(input).TrySetException(error);

        public async Task<TResult> Run(TInput input, CancellationToken token)
        {
            this.startedInputs[input] = true;
            TaskCompletionSource<TResult> gate = this.GateFor(input);

            // ReSharper disable once UseAwaitUsing - CancellationTokenRegistration is only
            // IAsyncDisposable from .NET Core 3.0, and this compiles for net472 as well.
            using CancellationTokenRegistration registration = token.Register(() => gate.TrySetCanceled(token));

            return await gate.Task.ConfigureAwait(false);
        }

        private TaskCompletionSource<TResult> GateFor(TInput input) =>
            this.gates.GetOrAdd(key: input, valueFactory: static _ => new TaskCompletionSource<TResult>());
    }
}
