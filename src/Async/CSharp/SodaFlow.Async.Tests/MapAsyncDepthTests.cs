using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

// An operation starts in an action after the release of a transaction. Thus, a call to Execute in
// the synchronous part of the operation opens a transaction one level deeper. That transaction
// starts the next operation one more level deeper. The core refuses a new transaction at a depth of
// 32 such levels. These tests hold that the pipeline then continues on the thread pool, and that
// the end of each item comes. Each test waits for its result with a timeout, because an end that
// does not come makes a pending Task, and not a throw.
public sealed class MapAsyncDepthTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    // Each operation calls Execute for the value below its own value, and then waits for that
    // result. Thus, the depth of the chain is the value that the test sends. With 31 calls, the
    // innermost operation starts at depth 32. It ends with no await, thus its end needs a
    // transaction at that depth. With a first await in that operation, the limit comes at 32 calls.
    [Test]
    [Arguments(30)]
    [Arguments(31)]
    [Arguments(32)]
    [Arguments(200)]
    [Arguments(1000)]
    public async Task AnOperationThatCallsExecuteBeforeItsFirstAwaitReachesEachDepth(int depth)
    {
        ConcurrentQueue<Exception> unhandled = [];

        // The operation calls Execute on its own pipeline, which is not there before the call that
        // makes it. Thus, the operation reads it from this array.
        AsyncMapStatus<int, int>[] self = new AsyncMapStatus<int, int>[1];

        AsyncMapStatus<int, int> status =
            Stream.Never<int>()
                .MapAsync(
                    results: Stream.CreateSink<int>(),
                    errors: Stream.CreateSink<Exception>(),
                    handleException: unhandled.Enqueue,
                    operation: async (n, factory, _) =>
                    {
                        if (n == 0)
                        {
                            return factory.FromValue(0);
                        }

                        int below = await self[0].Execute(n - 1);

                        return factory.FromValue(below + 1);
                    },
                    strategy: AsyncConcurrencyStrategy.Parallel());

        self[0] = status;

        Task<int> result = status.Execute(depth);

        await Assert.That(await EndsInTime(result))
            .IsTrue()
            .Because("each level of the chain must end");

        await Assert.That(await result).IsEqualTo(depth);
        await Assert.That(Transaction.Run(status.Items.Sample).Count).IsEqualTo(0);
        await Assert.That(unhandled).IsEmpty();

        status.Dispose();
    }

    // A disposal at that depth needs a new transaction too. Before, it marked the pipeline as
    // disposed and then threw, thus a second call did nothing, and the pipeline stayed live.
    [Test]
    public async Task ADisposeAtTheDepthLimitStopsThePipeline()
    {
        const int depth = 31;

        ConcurrentQueue<Exception> unhandled = [];
        TaskCompletionSource<bool> otherCanceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StreamSink<int> otherSource = Stream.CreateSink<int>();

        AsyncMapStatus<int, int> other =
            otherSource.MapAsync(
                results: Stream.CreateSink<int>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: unhandled.Enqueue,
                operation: async (n, factory, token) =>
                {
                    // The disposal cancels the token, thus Task.Delay throws. A registration on the
                    // token is not the signal. The token runs the callback of Task.Delay first, and
                    // the continuation can remove the registration before its callback runs.
                    try
                    {
                        await Task.Delay(millisecondsDelay: Timeout.Infinite, cancellationToken: token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        otherCanceled.TrySetResult(true);

                        throw;
                    }

                    return factory.FromValue(n);
                },
                strategy: AsyncConcurrencyStrategy.Parallel());

        otherSource.Send(1);

        AsyncMapStatus<int, int>[] self = new AsyncMapStatus<int, int>[1];

        AsyncMapStatus<int, int> status =
            Stream.Never<int>()
                .MapAsync(
                    results: Stream.CreateSink<int>(),
                    errors: Stream.CreateSink<Exception>(),
                    handleException: unhandled.Enqueue,
                    operation: async (n, factory, _) =>
                    {
                        if (n == 0)
                        {
                            other.Dispose();

                            return factory.FromValue(0);
                        }

                        int below = await self[0].Execute(n - 1);

                        return factory.FromValue(below + 1);
                    },
                    strategy: AsyncConcurrencyStrategy.Parallel());

        self[0] = status;

        Task<int> result = status.Execute(depth);

        await Assert.That(await EndsInTime(result)).IsTrue();
        await Assert.That(await result).IsEqualTo(depth);

        await Assert.That(await EndsInTime(otherCanceled.Task))
            .IsTrue()
            .Because("the disposal must cancel the item of the other pipeline");

        await Assert.That(unhandled).IsEmpty();

        status.Dispose();
    }

    // A listener fails the transaction that admits one value of the chain. Each value below the
    // depth limit has its admission on this thread. The admission at the limit goes to the thread
    // pool. Before, a failure there left the Task without an end, and the chain stayed Running. A
    // failure on this thread threw into the operation, and handleException got nothing. Each Task
    // must end, and handleException must get the throw one time, at each position of the failure.
    [Test]
    public async Task AnAdmissionThatFailsAtEachDepthEndsTheChainAndReportsTheFailure()
    {
        const int depth = 40;

        for (int failAt = 0; failAt <= depth; failAt++)
        {
            ConcurrentQueue<Exception> unhandled = [];
            AsyncMapStatus<int, int>[] self = new AsyncMapStatus<int, int>[1];
            InvalidOperationException failure = new("The test fails this admission.");
            int failing = failAt;

            AsyncMapStatus<int, int> status =
                Stream.Never<int>()
                    .MapAsync(
                        results: Stream.CreateSink<int>(),
                        errors: Stream.CreateSink<Exception>(),
                        handleException: unhandled.Enqueue,
                        operation: async (n, factory, _) =>
                        {
                            if (n == 0)
                            {
                                return factory.FromValue(0);
                            }

                            int below = await self[0].Execute(n - 1);

                            return factory.FromValue(below + 1);
                        },
                        strategy: AsyncConcurrencyStrategy.Parallel());

            self[0] = status;

            IListener thrower =
                Transaction.Run(() =>
                    status.Items.Updates()
                        .Listen(items =>
                        {
                            if (items.Any(item => item.Value == failing))
                            {
                                throw failure;
                            }
                        }));

            Task<int> result = status.Execute(depth);

            await Assert.That(await EndsInTime(result))
                .IsTrue()
                .Because($"the chain must end where the admission of {failAt} fails");

            // The admission of the first value is the call of the test. Each other admission is in
            // an operation, which gets the canceled Task and throws. Thus, the result then faults,
            // and this test reads its exception.
            if (failAt == depth)
            {
                await Assert.That(result.IsCanceled).IsTrue();
            }
            else
            {
                await Assert.That(result.Exception?.InnerException).IsTypeOf<TaskCanceledException>();
            }

            await Assert.That(unhandled).IsEquivalentTo(expected: new Exception[] { failure });
            await Assert.That(Transaction.Run(status.Items.Sample).Count).IsEqualTo(0);

            thrower.Dispose();
            status.Dispose();
        }
    }

    // True when the task ends before the wait of a test runs out. Where the end of an item does not
    // come, its task does not end.
    private static async Task<bool> EndsInTime(Task task) =>
        await Task.WhenAny(tasks: [task, Task.Delay(delay: Wait)]) == task;
}
