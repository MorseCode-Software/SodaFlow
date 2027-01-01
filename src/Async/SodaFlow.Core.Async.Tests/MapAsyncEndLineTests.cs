using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JetBrains.Annotations;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

// O81: each end of an operation waited for the transaction lock on the thread that completed the
// operation. One long transaction then held each thread of the pool. Now, one end at a time has the
// turn to wait, and each other end goes into a line and leaves its thread.
//
// Most of these tests take the turn themselves. Each end then goes into the line, and no test must
// find an instant at which a different thread waits.
public sealed class MapAsyncEndLineTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private static readonly AsyncLocal<string?> Request = new();

    // The test sets the largest number of threads of the pool, thus the pool cannot add a thread for
    // the other work. There are more ends than threads. Before, each thread waited with one end, and
    // the other work ran only after the transaction.
    [Test]
    public async Task OneLongTransactionHoldsOneThreadOfThePoolForTheEndsOfAllPipelines()
    {
        const int pipelineCount = 4;

        ThreadPool.GetMinThreads(workerThreads: out int smallest, completionPortThreads: out _);
        ThreadPool.GetMaxThreads(workerThreads: out int previous, completionPortThreads: out int completionPortThreads);

        int threads = Math.Max(val1: 4, val2: Math.Max(val1: smallest, val2: Environment.ProcessorCount));
        int endsForEach = threads / pipelineCount + 10;
        int ends = pipelineCount * endsForEach;
        int returned = 0;
        TaskCompletionSource<bool> otherWork = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Pipeline[] pipelines =
        [
            .. Enumerable.Range(start: 0, count: pipelineCount)
                .Select(static _ => new Pipeline(AsyncConcurrencyStrategyFactory.Parallel(0)))
        ];

        foreach (Pipeline pipeline in pipelines)
        {
            for (int value = 0; value < endsForEach; value++)
            {
                pipeline.SourceStreamSink.Send(value);
            }
        }

        bool limited = ThreadPool.SetMaxThreads(workerThreads: threads, completionPortThreads: completionPortThreads);
        bool ranInTime;
        bool returnedInTime;

        try
        {
            using (new HeldLock())
            {
                foreach (Pipeline pipeline in pipelines)
                {
                    for (int value = 0; value < endsForEach; value++)
                    {
                        int input = value;

                        // The end runs in this call, on the thread of the work item.
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            pipeline.Operation.Release(input: input, result: input);
                            Interlocked.Increment(ref returned);
                        });
                    }
                }

                ThreadPool.QueueUserWorkItem(_ => otherWork.SetResult(true));

                ranInTime = otherWork.Task.Wait(Limit);

                // One thread waits for the lock, and each other thread returned.
                returnedInTime =
                    ranInTime
                    && SpinWait.SpinUntil(condition: () => Volatile.Read(ref returned) == ends - 1, timeout: Limit);
            }
        }
        finally
        {
            ThreadPool.SetMaxThreads(workerThreads: previous, completionPortThreads: completionPortThreads);
        }

        TestUtil.WaitUntil(() => pipelines.All(pipeline => pipeline.Results.Count == endsForEach));

        foreach (Pipeline pipeline in pipelines)
        {
            pipeline.Dispose();
        }

        await Assert.That(limited).IsTrue();
        await Assert.That(ranInTime).IsTrue();
        await Assert.That(returnedInTime).IsTrue();
        await Assert.That(pipelines.All(static pipeline => pipeline.Unhandled.IsEmpty)).IsTrue();
    }

    [Test]
    public async Task TheEndsInTheLineKeepTheirSequenceAndTheirContexts()
    {
        const int values = 20;

        using Pipeline pipeline = new(AsyncConcurrencyStrategyFactory.Parallel(0));

        for (int value = 1; value <= values; value++)
        {
            pipeline.SendInARequest(value);
        }

        using (new HeldTurn())
        {
            // This sequence is not the sequence of the sends, thus the test sees the one of the ends.
            RunOnAThread(() =>
            {
                for (int value = values; value >= 1; value--)
                {
                    pipeline.Operation.Release(input: value, result: value);
                }
            });

            await Assert.That(pipeline.Results).IsEmpty();
        }

        TestUtil.WaitUntil(() => pipeline.Results.Count == values);

        string[] expected =
            [.. Enumerable.Range(start: 1, count: values).Reverse().Select(static value => $"{value} request {value}")];

        await Assert.That(pipeline.Results).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);

        await Assert.That(pipeline.Unhandled).IsEmpty();
    }

    // The operation of 1 ends with no await, in the send. The send waited for the lock itself, thus
    // its end waits there also, and the result is there when the send returns.
    [Test]
    public async Task AnEndInItsOwnSendDoesNotWaitForTheEndsOfADifferentPipeline()
    {
        using Pipeline pipeline = new(AsyncConcurrencyStrategyFactory.Parallel(0));

        pipeline.Operation.Release(input: 1, result: 1);

        using (new HeldTurn())
        {
            pipeline.SourceStreamSink.Send(1);

            await Assert.That(pipeline.Results.Count).IsEqualTo(1);
        }
    }

    // The end of 1 waits in the line. The operation of 2 ends in its send, but it ended after 1.
    [Test]
    public async Task AnEndInItsOwnSendGoesBehindAnEarlierEndOfItsPipeline()
    {
        using Pipeline pipeline = new(AsyncConcurrencyStrategyFactory.Parallel(0));

        pipeline.SendInARequest(1);

        using (new HeldTurn())
        {
            RunOnAThread(() => pipeline.Operation.Release(input: 1, result: 1));

            pipeline.Operation.Release(input: 2, result: 2);
            pipeline.SendInARequest(2);

            await Assert.That(pipeline.Results).IsEmpty();
        }

        TestUtil.WaitUntil(() => pipeline.Results.Count == 2);

        await Assert.That(pipeline.Results)
            .IsEquivalentTo(expected: ["1 request 1", "2 request 2"], ordering: CollectionOrdering.Matching);

        // The line is empty, thus an end in its own send waits in the send again.
        pipeline.Operation.Release(input: 3, result: 3);

        using (new HeldTurn())
        {
            pipeline.SendInARequest(3);

            await Assert.That(pipeline.Results.Count).IsEqualTo(3);
        }
    }

    // The start of 2 runs on the thread that ended 1, and its operation blocks that thread. The end in
    // the line after it must not wait for that. The start runs after the end and not below it, as where
    // the end does not come from the line. Thus, the end of an operation with no await takes the turn.
    [Test]
    public async Task AnOperationThatBlocksItsStartDoesNotStopTheLine()
    {
        using ManualResetEventSlim release = new();
        using Pipeline first = new(AsyncConcurrencyStrategyFactory.Queue<int>());
        using Pipeline second = new(AsyncConcurrencyStrategyFactory.Queue<int>());

        first.BlockTheStartOf(value: 2, release: release);
        first.SourceStreamSink.Send(1);
        first.SourceStreamSink.Send(2);
        second.SourceStreamSink.Send(1);

        try
        {
            using (new HeldTurn())
            {
                RunOnAThread(() =>
                {
                    first.Operation.Release(input: 1, result: 1);
                    second.Operation.Release(input: 1, result: 1);
                });
            }

            TestUtil.WaitUntil(() => first.Blocked && second.Results.Count == 1);
        }
        finally
        {
            release.Set();
        }

        first.Operation.Release(input: 2, result: 2);

        TestUtil.WaitUntil(() => first.Results.Count == 2);

        await Assert.That(first.BlockedBelowATransaction).IsFalse();
        await Assert.That(first.Unhandled).IsEmpty();
        await Assert.That(second.Unhandled).IsEmpty();
    }

    // The transaction of the first end holds an action until its release, as a bindable value does with
    // BindingScheduler.Immediate. That action blocks the thread below the end itself.
    [Test]
    public async Task AnActionThatBlocksAfterTheReleaseDoesNotStopTheLine()
    {
        using ManualResetEventSlim release = new();
        using Pipeline first = new(AsyncConcurrencyStrategyFactory.Queue<int>());
        using Pipeline second = new(AsyncConcurrencyStrategyFactory.Queue<int>());

        first.BlockAfterTheEndOf(value: 1, release: release);
        first.SourceStreamSink.Send(1);
        second.SourceStreamSink.Send(1);

        try
        {
            using (new HeldTurn())
            {
                RunOnAThread(() =>
                {
                    first.Operation.Release(input: 1, result: 1);
                    second.Operation.Release(input: 1, result: 1);
                });
            }

            TestUtil.WaitUntil(() => first.Blocked && second.Results.Count == 1);
        }
        finally
        {
            release.Set();
        }

        await Assert.That(first.Unhandled).IsEmpty();
        await Assert.That(second.Unhandled).IsEmpty();
    }

    // The same on the thread that took the turn itself, with no line at the start.
    [Test]
    public async Task AnActionThatBlocksTheThreadOfAnEndDoesNotKeepTheTurn()
    {
        using ManualResetEventSlim release = new();
        using Pipeline first = new(AsyncConcurrencyStrategyFactory.Queue<int>());
        using Pipeline second = new(AsyncConcurrencyStrategyFactory.Queue<int>());

        ControlledOperation<int, int> operation = first.Operation;

        first.BlockAfterTheEndOf(value: 1, release: release);
        first.SourceStreamSink.Send(1);
        second.SourceStreamSink.Send(1);

        Thread thread = new(() => operation.Release(input: 1, result: 1)) { IsBackground = true };

        try
        {
            thread.Start();
            TestUtil.WaitUntil(() => first.Blocked);
            RunOnAThread(() => second.Operation.Release(input: 1, result: 1));
            TestUtil.WaitUntil(() => second.Results.Count == 1);
        }
        finally
        {
            release.Set();
            thread.Join();
        }

        await Assert.That(first.Unhandled).IsEmpty();
        await Assert.That(second.Unhandled).IsEmpty();
    }

    // The first transaction of the end of 1 fails, and a different end gets the turn before the second
    // transaction. Thus, the second transaction and the send of the report go into the line. The second
    // transaction starts 2, whose operation blocks its thread.
    [Test]
    public async Task TheSecondTransactionOfAnEndWaitsInTheLineAsAnEndDoes()
    {
        using ManualResetEventSlim release = new();
        using Pipeline failing = new(AsyncConcurrencyStrategyFactory.Queue<int>());
        using Pipeline other = new(AsyncConcurrencyStrategyFactory.Queue<int>());

        HeldTurn held = new(isHeld: false);

        failing.BlockTheStartOf(value: 2, release: release);
        failing.SourceStreamSink.Send(1);
        failing.SourceStreamSink.Send(2);
        other.SourceStreamSink.Send(1);

        failing.FailOneTime(held.Take);

        try
        {
            RunOnAThread(() =>
            {
                failing.Operation.Release(input: 1, result: 1);
                other.Operation.Release(input: 1, result: 1);
            });

            await Assert.That(failing.Status.Items.Sample().Count).IsEqualTo(2);

            held.Dispose();

            TestUtil.WaitUntil(() => failing.Blocked && other.Results.Count == 1);
        }
        finally
        {
            release.Set();
        }

        failing.Operation.Release(input: 2, result: 2);

        TestUtil.WaitUntil(() => failing.Reported.Count == 1 && failing.Results.Contains("2 "));
        TestUtil.WaitUntil(TheTurnIsFree);

        await Assert.That(failing.BlockedBelowATransaction).IsFalse();
        await Assert.That(failing.Unhandled).IsEmpty();

        // The line has no transaction of this pipeline, thus an end in its own send waits in the send.
        failing.Operation.Release(input: 3, result: 3);

        using (new HeldTurn())
        {
            failing.SourceStreamSink.Send(3);

            await Assert.That(failing.Results.Contains("3 ")).IsTrue();
        }
    }

    // The two transactions of the end of 1 fail in the line, and the send of the report has a third
    // transaction. The ends after it go on, and a later transaction ends 1.
    [Test]
    public async Task AnEndThatFailsInTheLineDoesNotStopTheLine()
    {
        using Pipeline failing = new(AsyncConcurrencyStrategyFactory.Queue<int>());
        using Pipeline other = new(AsyncConcurrencyStrategyFactory.Queue<int>());

        Task<int> task = failing.Status.Execute(1);
        other.SourceStreamSink.Send(1);
        failing.Failing = true;

        using (new HeldTurn())
        {
            RunOnAThread(() =>
            {
                failing.Operation.Release(input: 1, result: 1);
                other.Operation.Release(input: 1, result: 1);
            });
        }

        TestUtil.WaitUntil(() => other.Results.Count == 1 && failing.Reported.Count == 1 && task.IsCompleted);

        await Assert.That(task.Exception?.InnerException).IsTypeOf<TestEndNotRecordedException>();
        await Assert.That(failing.Unhandled.Count).IsEqualTo(1);
        await Assert.That(failing.Status.Items.Sample().Count).IsEqualTo(1);

        failing.Failing = false;
        failing.SourceStreamSink.Send(2);

        TestUtil.WaitUntil(() => failing.Operation.HasStarted(2));

        await Assert.That(TheTurnIsFree()).IsTrue();
    }

    // A start hook throws, thus the transaction of the end fails before its body. The body is where the
    // end passes the turn.
    [Test]
    public async Task AStartHookThatThrowsDoesNotStopTheLine()
    {
        using Pipeline first = new(AsyncConcurrencyStrategyFactory.Queue<int>());
        using Pipeline second = new(AsyncConcurrencyStrategyFactory.Queue<int>());

        first.SourceStreamSink.Send(1);
        second.SourceStreamSink.Send(1);

        int throws = 1;

        using (Transaction.OnStart(() =>
               {
                   if (Interlocked.Exchange(location1: ref throws, value: 0) == 1)
                   {
                       throw new InvalidOperationException("The test fails the start of this transaction.");
                   }
               }))
        {
            using (new HeldTurn())
            {
                RunOnAThread(() =>
                {
                    first.Operation.Release(input: 1, result: 1);
                    second.Operation.Release(input: 1, result: 1);
                });
            }

            TestUtil.WaitUntil(() => first.Reported.Count == 1 && second.Results.Count == 1);
        }

        TestUtil.WaitUntil(TheTurnIsFree);

        await Assert.That(first.Status.Items.Sample().Count).IsEqualTo(0);
        await Assert.That(first.Unhandled).IsEmpty();
    }

    // The same failure on the thread that took the turn itself, with no line.
    [Test]
    public async Task AStartHookThatThrowsDoesNotKeepTheTurn()
    {
        using Pipeline pipeline = new(AsyncConcurrencyStrategyFactory.Queue<int>());

        pipeline.SourceStreamSink.Send(1);

        using (Transaction.OnStart(static () => throw new InvalidOperationException("The test fails each start.")))
        {
            RunOnAThread(() => pipeline.Operation.Release(input: 1, result: 1));
        }

        await Assert.That(pipeline.Unhandled.Count).IsEqualTo(2);
        await Assert.That(TheTurnIsFree()).IsTrue();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AnEndInTheLineEndsItsItemAfterADisposal(bool cancelOnDispose)
    {
        using Pipeline pipeline =
            new(strategy: AsyncConcurrencyStrategyFactory.Parallel(0), cancelOnDispose: cancelOnDispose);

        Task<int>[] tasks = [.. Enumerable.Range(start: 1, count: 5).Select(pipeline.Status.Execute)];

        using (new HeldTurn())
        {
            RunOnAThread(() =>
            {
                for (int value = 1; value <= tasks.Length; value++)
                {
                    pipeline.Operation.Release(input: value, result: value);
                }
            });

            pipeline.Status.Dispose();
        }

        TestUtil.WaitUntil(() => tasks.All(static task => task.IsCompleted));

        await Assert.That(tasks.All(task => task.IsCanceled == cancelOnDispose)).IsTrue();
        await Assert.That(pipeline.Results.Count).IsEqualTo(cancelOnDispose ? 0 : tasks.Length);
        await Assert.That(pipeline.Unhandled).IsEmpty();
    }

    // The end of 2 asks for a retry of the kept end of 1, and the two wait in the line. The disposal
    // comes in that wait. Thus, that retry is the last one, and the end of 3 asks for no other.
    [Test]
    public async Task ARetryInTheLineIsTheLastOneWhereADisposalComesBeforeIt()
    {
        using Pipeline pipeline = new(strategy: AsyncConcurrencyStrategyFactory.Parallel(0), cancelOnDispose: false);

        for (int value = 1; value <= 3; value++)
        {
            pipeline.SourceStreamSink.Send(value);
        }

        pipeline.Failing = true;
        RunOnAThread(() => pipeline.Operation.Release(input: 1, result: 1));

        await Assert.That(pipeline.Unhandled.Count).IsEqualTo(1);

        using (new HeldTurn())
        {
            RunOnAThread(() => pipeline.Operation.Release(input: 2, result: 2));
            pipeline.Status.Dispose();
        }

        TestUtil.WaitUntil(() => pipeline.Unhandled.Count == 2 && pipeline.Results.Contains("2 "));
        TestUtil.WaitUntil(TheTurnIsFree);

        pipeline.Failing = false;
        RunOnAThread(() => pipeline.Operation.Release(input: 3, result: 3));

        TestUtil.WaitUntil(() => pipeline.Results.Contains("3 "));

        int[] values = [.. pipeline.Status.Items.Sample().Select(static item => item.Value)];

        await Assert.That(values).IsEquivalentTo([1]);
    }

    // At the depth limit of the core, the end goes to the pool first, and there into the line.
    [Test]
    public async Task AnEndAtTheDepthLimitGoesThroughTheLine()
    {
        using Pipeline pipeline = new(AsyncConcurrencyStrategyFactory.Parallel(0));

        ControlledOperation<int, int> operation = pipeline.Operation;

        pipeline.SendInARequest(1);

        using (new HeldTurn())
        {
            RunOnAThread(() =>
                MapAsyncFailedEndTests.RunInAReleaseAtDepth(
                    depth: TransactionInternal.AfterReleaseDepthLimit,
                    action: () => operation.Release(input: 1, result: 1)));

            // The end cannot run here, thus it does not matter when it comes into the line.
            await Assert.That(pipeline.Results).IsEmpty();
        }

        TestUtil.WaitUntil(() => pipeline.Results.Count == 1);

        await Assert.That(pipeline.Results.Single()).IsEqualTo("1 request 1");
        await Assert.That(pipeline.Unhandled).IsEmpty();
    }

    // The thread has no synchronization context, thus the end of an operation runs in the call that
    // completes its task. The limit is for a fault that blocks the thread. No test waits for it.
    private static void RunOnAThread([InstantHandle] Action action)
    {
        Thread thread = new(() => action()) { IsBackground = true };

        thread.Start();

        if (!thread.Join(Limit))
        {
            throw new TimeoutException("An end that must go into the line blocks its thread.");
        }
    }

    private static bool TheTurnIsFree()
    {
        object turn = new();

        if (!AsyncMapPool.Shared.TryTakeTheTurn(turn))
        {
            return false;
        }

        AsyncMapPool.Shared.PassTheTurn(turn);

        return true;
    }

    // A transaction on a thread of its own, which holds the transaction lock until its disposal.
    private sealed class HeldLock : IDisposable
    {
        private readonly ManualResetEventSlim held = new();
        private readonly ManualResetEventSlim release = new();
        private readonly Thread thread;

        public HeldLock()
        {
            this.thread =
                new Thread(() => Transaction.RunVoid(() =>
                {
                    this.held.Set();
                    this.release.Wait();
                }));

            this.thread.Start();
            this.held.Wait();
        }

        public void Dispose()
        {
            this.release.Set();
            this.thread.Join();
            this.held.Dispose();
            this.release.Dispose();
        }
    }

    // Has the turn of the process until its disposal, as an end that waits for a long transaction.
    private sealed class HeldTurn : IDisposable
    {
        private readonly object turn = new();

        public HeldTurn(bool isHeld = true)
        {
            if (isHeld)
            {
                this.Take();
            }
        }

        public void Take() => TestUtil.WaitUntil(() => AsyncMapPool.Shared.TryTakeTheTurn(this.turn));

        public void Dispose() => AsyncMapPool.Shared.PassTheTurn(this.turn);
    }

    // The results are text: the value, and the request of the execution context at the result.
    private sealed class Pipeline : IDisposable
    {
        private readonly IListener errorsListener;
        private readonly IListener itemsListener;
        private readonly IListener resultsListener;
        private Action? beforeTheOneFailure;
        private volatile bool blocked;
        private int blockedEnd;
        private int blockedStart;
        private volatile bool failing;
        private ManualResetEventSlim? releaseOfTheBlock;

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
                    operation: this.Run,
                    strategy: strategy,
                    inputConverter: static v => v,
                    cancelOnDispose: cancelOnDispose);

            this.resultsListener =
                resultsStreamSink.Listen(value =>
                {
                    this.Results.Enqueue($"{value} {Request.Value}");

                    if (value == this.blockedEnd)
                    {
                        TransactionInternal.AfterReleaseImpl(this.Block);
                    }
                });

            this.errorsListener = errorsStreamSink.Listen(this.Reported.Enqueue);

            // While Failing is true, each transaction that ends 1 fails.
            this.itemsListener =
                this.Status.Items.Updates()
                    // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local - The throw is the test.
                    .Listen(items =>
                    {
                        if (this.failing && items.All(static i => i.Value != 1))
                        {
                            if (this.beforeTheOneFailure is { } action)
                            {
                                this.failing = false;
                                action();
                            }

                            throw new InvalidOperationException("items listener");
                        }
                    });
        }

        public StreamSink<int> SourceStreamSink { get; } = Stream.CreateSink<int>();

        public ControlledOperation<int, int> Operation { get; } = new();

        public AsyncMapStatus<int, int> Status { get; }

        public ConcurrentQueue<string> Results { get; } = new();

        public ConcurrentQueue<Exception> Reported { get; } = new();

        public ConcurrentQueue<Exception> Unhandled { get; } = new();

        public bool Blocked => this.blocked;

        public bool BlockedBelowATransaction { get; private set; }

        public bool Failing
        {
            set => this.failing = value;
        }

        // Only the first transaction that ends 1 fails. The action runs in it, before the throw.
        public void FailOneTime(Action action)
        {
            this.beforeTheOneFailure = action;
            this.failing = true;
        }

        public void BlockTheStartOf(int value, ManualResetEventSlim release)
        {
            this.blockedStart = value;
            this.releaseOfTheBlock = release;
        }

        public void BlockAfterTheEndOf(int value, ManualResetEventSlim release)
        {
            this.blockedEnd = value;
            this.releaseOfTheBlock = release;
        }

        public void SendInARequest(int value)
        {
            Request.Value = $"request {value}";
            this.SourceStreamSink.Send(value);
            Request.Value = null;
        }

        public void Dispose()
        {
            this.Status.Dispose();
            this.itemsListener.Dispose();
            this.errorsListener.Dispose();
            this.resultsListener.Dispose();
        }

        private Task<MapAsyncResult<int>> Run(int input, ResultFactory<int> resultFactory, CancellationToken token)
        {
            if (input == this.blockedStart)
            {
                this.Block();
            }

            return this.Operation.Operation(input: input, resultFactory: resultFactory, token: token);
        }

        private void Block()
        {
            this.BlockedBelowATransaction = TransactionInternal.IsInAnAfterReleaseRun();
            this.blocked = true;
            this.releaseOfTheBlock?.Wait(CancellationToken.None);
        }
    }
}
