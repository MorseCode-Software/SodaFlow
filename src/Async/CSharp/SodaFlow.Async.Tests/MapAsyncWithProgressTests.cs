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
///     The MapAsync overloads whose operation reports its progress.
/// </summary>
public sealed class MapAsyncWithProgressTests
{
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task EachReportComesWithItsInputBeforeTheResult(bool readsTheInput)
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        Reports reports = new();

        using AsyncPipeline<string, int, string> pipeline =
            readsTheInput
                ? sourceStreamSink.MapAsync<string, int, string, string>(
                    handleException: TestUtil.Unexpected,
                    operation: reports.Run,
                    strategy: AsyncConcurrencyStrategy.QueuePerGroup<string>().Create(static value => value))
                : sourceStreamSink.MapAsync<string, int, string>(
                    handleException: TestUtil.Unexpected,
                    operation: reports.Run,
                    strategy: AsyncConcurrencyStrategy.Parallel());

        ConcurrentQueue<string> log = [];

        using IListener progressListener =
            pipeline.ProgressStream.Listen(progress => log.Enqueue($"{progress.Input} {progress.Value}"));

        using IListener resultsListener = pipeline.ResultsStream.Listen(log.Enqueue);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        reports.Of("a").Report(1);
        reports.Of("b").Report(2);
        reports.Of("a").Report(3);
        reports.Release("a");
        TestUtil.WaitUntil(() => log.Count == 4);

        // The item ended, thus this report gives nothing.
        reports.Of("a").Report(4);
        reports.Of("b").Report(5);

        await Assert.That(log)
            .IsEquivalentTo(
                expected: ["a 1", "b 2", "a 3", "done a", "b 5"],
                ordering: CollectionOrdering.Matching);
    }

    // The operation of the first value does not obey its token, and continues to report.
    [Test]
    public async Task ARunThatANewerOneReplacedReportsNothing()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        Reports reports = new();

        using AsyncPipeline<string, int, string> pipeline = sourceStreamSink.MapAsync<string, int, string>(
            handleException: TestUtil.Unexpected,
            operation: reports.Run,
            strategy: AsyncConcurrencyStrategy.SwitchLatest());

        List<string> log = [];

        using IListener listener =
            pipeline.ProgressStream.Listen(progress => log.Add($"{progress.Input} {progress.Value}"));

        sourceStreamSink.Send("a");
        reports.Of("a").Report(1);
        sourceStreamSink.Send("b");
        reports.Of("b").Report(2);
        reports.Of("a").Report(3);

        await Assert.That(log).IsEquivalentTo(expected: ["a 1", "b 2"], ordering: CollectionOrdering.Matching);
    }

    // A value that the strategy keeps back starts after the end of the first one, and its reports come with
    // its own input. A value that DropWhileRunning drops does not start, and gives no report.
    [Test]
    [Arguments(nameof(AsyncConcurrencyStrategy.Parallel))]
    [Arguments(nameof(AsyncConcurrencyStrategy.QueueLatest))]
    [Arguments(nameof(AsyncConcurrencyStrategy.DropWhileRunning))]
    public async Task AValueThatTheStrategyKeepsBackReportsWithItsInputWhenItStarts(string strategyName)
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        Reports reports = new();

        AsyncConcurrencyStrategyBase<Unit> strategy =
            strategyName switch
            {
                nameof(AsyncConcurrencyStrategy.Parallel) => AsyncConcurrencyStrategy.Parallel(maxConcurrency: 1),
                nameof(AsyncConcurrencyStrategy.QueueLatest) => AsyncConcurrencyStrategy.QueueLatest(),
                _ => AsyncConcurrencyStrategy.DropWhileRunning()
            };

        using AsyncPipeline<string, int, string> pipeline = sourceStreamSink.MapAsync<string, int, string>(
            handleException: TestUtil.Unexpected,
            operation: reports.Run,
            strategy: strategy);

        ConcurrentQueue<string> log = [];

        using IListener progressListener =
            pipeline.ProgressStream.Listen(progress => log.Enqueue($"{progress.Input} {progress.Value}"));

        using IListener resultsListener = pipeline.ResultsStream.Listen(log.Enqueue);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");
        TestUtil.WaitUntil(() => reports.HasStarted("a"));

        await Assert.That(reports.HasStarted("b")).IsFalse();

        reports.Of("a").Report(1);
        reports.Release("a");
        TestUtil.WaitUntil(() => log.Count == 2);

        bool keeps = strategyName != nameof(AsyncConcurrencyStrategy.DropWhileRunning);

        if (keeps)
        {
            TestUtil.WaitUntil(() => reports.HasStarted("b"));
            reports.Of("b").Report(2);
            reports.Release("b");
            TestUtil.WaitUntil(() => log.Count == 4);
        }

        await Assert.That(reports.HasStarted("b")).IsEqualTo(keeps);

        string[] expected = keeps ? ["a 1", "done a", "b 2", "done b"] : ["a 1", "done a"];

        await Assert.That(log).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    // The cancel commits while the report waits for the transaction lock. A test of the token before the
    // send does not find it.
    [Test]
    public async Task AReportThatWaitsForTheTransactionOfItsCancelGivesNothing()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();
        Reports reports = new();

        using AsyncPipeline<string, int, string> pipeline = sourceStreamSink.MapAsync<string, int, string>(
            handleException: TestUtil.Unexpected,
            operation: reports.Run,
            strategy: AsyncConcurrencyStrategy.Parallel(),
            options: new AsyncPipelineOptions<string> { CancelAllStream = cancelAllStreamSink });

        int count = 0;
        using IListener listener = pipeline.ProgressStream.Listen(_ => count++);
        sourceStreamSink.Send("a");

        Thread? reporting = null;

        Transaction.RunVoid(() =>
        {
            cancelAllStreamSink.Send(Unit.Value);
            reporting = new Thread(() => reports.Of("a").Report(1));
            reporting.Start();
            TestUtil.WaitUntil(() => (reporting.ThreadState & ThreadState.WaitSleepJoin) != 0);
        });

        reporting?.Join();
        await Assert.That(count).IsEqualTo(0);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AReportInATransactionComesAfterIt(bool fails)
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        Reports reports = new();

        using AsyncPipeline<string, int, string> pipeline = sourceStreamSink.MapAsync<string, int, string>(
            handleException: TestUtil.Unexpected,
            operation: reports.Run,
            strategy: AsyncConcurrencyStrategy.Parallel());

        List<int> log = [];
        using IListener listener = pipeline.ProgressStream.Listen(progress => log.Add(progress.Value));
        sourceStreamSink.Send("a");
        int inside = -1;

        try
        {
            Transaction.RunVoid(() =>
            {
                reports.Of("a").Report(1);
                inside = log.Count;

                if (fails)
                {
                    throw new InvalidOperationException("The test fails this transaction.");
                }
            });
        }
        catch (InvalidOperationException) when (fails)
        {
        }

        await Assert.That(inside).IsEqualTo(0);
        await Assert.That(log).IsEquivalentTo([1]);
    }

    [Test]
    public async Task AListenerThatThrowsAtAReportDoesNotFailTheOperation()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        ConcurrentQueue<Exception> unhandled = [];
        InvalidOperationException thrown = new("listener");

        using AsyncPipeline<string, int, string> pipeline = sourceStreamSink.MapAsync(
            handleException: unhandled.Enqueue,
            operation: static (string input, IProgress<int> progress, CancellationToken _) =>
            {
                progress.Report(1);

                return Task.FromResult($"done {input}");
            },
            strategy: AsyncConcurrencyStrategy.Parallel());

        List<string> results = [];
        using IListener resultsListener = pipeline.ResultsStream.Listen(results.Add);
        using IListener throwing = pipeline.ProgressStream.Listen(_ => throw thrown);
        sourceStreamSink.Send("a");
        TestUtil.WaitUntil(() => results.Count == 1);

        await Assert.That(results[0]).IsEqualTo("done a");
        await Assert.That(unhandled.Single()).IsSameReferenceAs(thrown);
    }

    // The plain overload and this one differ in the parameters of the operation only.
    [Test]
    public async Task TheOtherPartsOfThePipelineWork()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        InvalidOperationException disk = new("disk");

        using AsyncPipeline<string, int, int> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: (string input, IProgress<int> _, CancellationToken _) =>
                input == "fail" ? Task.FromException<int>(disk) : Task.FromResult(input.Length),
            strategy: AsyncConcurrencyStrategy.Queue());

        List<AsyncFailure<string>> failures = [];
        using IListener listener = pipeline.ErrorsStream.Listen(failures.Add);

        await Assert.That(await pipeline.Execute("abc")).IsEqualTo(3);
        sourceStreamSink.Send("fail");
        TestUtil.WaitUntil(() => failures.Count == 1 && pipeline.ItemsCell.Sample().Count == 0);
        await Assert.That(failures[0].Input).IsEqualTo("fail");
        await Assert.That(failures[0].Exception).IsSameReferenceAs(disk);
        await Assert.That(pipeline.IsRunningCell.Sample()).IsFalse();
    }

    [Test]
    public async Task AListenerOfTheProgressKeepsThePipeline()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        List<int> log = [];
        IListener listener = ListenToANewPipeline(sourceStreamSink: sourceStreamSink, log: log.Add);

        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        sourceStreamSink.Send(7);
        await Assert.That(log).IsEquivalentTo([7]);
        listener.Dispose();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IListener ListenToANewPipeline(Stream<int> sourceStreamSink, Action<int> log) =>
        sourceStreamSink.MapAsync(
                handleException: TestUtil.Unexpected,
                operation: static (int value, IProgress<int> progress, CancellationToken _) =>
                {
                    progress.Report(value);

                    return Task.FromResult(value);
                },
                strategy: AsyncConcurrencyStrategy.Parallel())
            .ProgressStream.Listen(progress => log(progress.Value));

    // An operation whose reports and whose end a test makes. It does not obey its token.
    private sealed class Reports
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> gates = new();
        private readonly ConcurrentDictionary<string, IProgress<int>> reporters = new();

        public bool HasStarted(string input) => this.reporters.ContainsKey(input);

        public IProgress<int> Of(string input) => this.reporters[input];

        public void Release(string input) => this.GateFor(input).SetResult($"done {input}");

        public Task<string> Run(string input, IProgress<int> progress, CancellationToken token)
        {
            this.reporters[input] = progress;

            return this.GateFor(input).Task;
        }

        private TaskCompletionSource<string> GateFor(string input) =>
            this.gates.GetOrAdd(key: input, valueFactory: static _ => new TaskCompletionSource<string>());
    }
}
