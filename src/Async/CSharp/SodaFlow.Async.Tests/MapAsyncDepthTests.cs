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
        StreamSink<int> otherSourceStreamSink = Stream.CreateSink<int>();

        AsyncMapStatus<int, int> other =
            otherSourceStreamSink.MapAsync(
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

        otherSourceStreamSink.Send(1);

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

    // The same disposal, but a start hook fails its transaction on the thread pool before the body
    // runs. The failure goes to handleException. Before, the pipeline stayed live, and each later
    // Dispose did nothing. The next Dispose must stop the pipeline.
    //
    // The hook throws one time, for the first transaction after the operation arms it. No other
    // transaction starts until the pool runs the disposal, because the chain waits.
    [Test]
    public async Task ADisposeAtTheDepthLimitThatAStartHookFailsCanBeCalledAgain()
    {
        const int depth = 31;

        ConcurrentQueue<Exception> unhandled = [];
        ConcurrentQueue<Exception> otherUnhandled = [];
        InvalidOperationException failure = new("The start hook throws.");
        TaskCompletionSource<bool> reported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> otherCanceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StreamSink<int> otherSourceStreamSink = Stream.CreateSink<int>();
        int armed = 0;

        using IDisposable hook =
            Transaction.OnStart(() =>
            {
                if (Interlocked.Exchange(location1: ref armed, value: 0) == 1)
                {
                    throw failure;
                }
            });

        AsyncMapStatus<int, int> other =
            otherSourceStreamSink.MapAsync(
                results: Stream.CreateSink<int>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: e =>
                {
                    otherUnhandled.Enqueue(e);
                    reported.TrySetResult(true);
                },
                operation: async (n, factory, token) =>
                {
                    // See ADisposeAtTheDepthLimitStopsThePipeline for why Task.Delay is the signal.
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

        otherSourceStreamSink.Send(1);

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
                            Volatile.Write(location: ref armed, value: 1);
                            other.Dispose();

                            // The code after this await runs on a different thread, below the limit.
                            await reported.Task.ConfigureAwait(false);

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
        await Assert.That(otherUnhandled).IsEquivalentTo(expected: new Exception[] { failure });

        await Assert.That(await EndsInTime(otherCanceled.Task))
            .IsTrue()
            .Because("the second disposal must cancel the item of the other pipeline");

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

            IListener throwerListener =
                Transaction.Run(() =>
                    status.Items.Updates()
                        .Filter(items => items.Any(item => item.Value == failing))
                        .Listen(_ => throw failure));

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

            throwerListener.Dispose();
            status.Dispose();
        }
    }

    // The transaction that admits one value of the chain commits, and then a posted action of that
    // transaction throws. The value is in the queue, and its operation runs. Before, the pipeline
    // took the throw as a failed admission and canceled the Task, also on the thread pool at the
    // depth limit. Each Task must end with its result, and handleException must get the throw one
    // time, at each position of the throw.
    //
    // The operation of that value waits until handleException gets the throw. Without the wait, the
    // chain below the value can end before the throw, and a cancel of a Task that ended does nothing.
    [Test]
    public async Task AThrowAfterTheCommitOfAnAdmissionAtEachDepthEndsTheChainWithItsResult()
    {
        const int depth = 40;

        for (int throwAt = 0; throwAt <= depth; throwAt++)
        {
            ConcurrentQueue<Exception> unhandled = [];
            AsyncMapStatus<int, int>[] self = new AsyncMapStatus<int, int>[1];
            InvalidOperationException failure = new("The test throws after this admission.");
            int throwing = throwAt;
            int posts = 0;
            TaskCompletionSource<bool> reported = new(TaskCreationOptions.RunContinuationsAsynchronously);

            AsyncMapStatus<int, int> status =
                Stream.Never<int>()
                    .MapAsync(
                        results: Stream.CreateSink<int>(),
                        errors: Stream.CreateSink<Exception>(),
                        handleException: e =>
                        {
                            unhandled.Enqueue(e);
                            reported.TrySetResult(true);
                        },
                        operation: async (n, factory, _) =>
                        {
                            if (n == throwing)
                            {
                                await reported.Task.ConfigureAwait(false);
                            }

                            if (n == 0)
                            {
                                return factory.FromValue(0);
                            }

                            int below = await self[0].Execute(n - 1);

                            return factory.FromValue(below + 1);
                        },
                        strategy: AsyncConcurrencyStrategy.Parallel());

            self[0] = status;

            // The first update of the items that holds the value is in the transaction of its
            // admission. Only that transaction posts the action.
            IListener posterListener =
                Transaction.Run(() =>
                    status.Items.Updates()
                        .Filter(items => items.Any(item => item.Value == throwing))
                        .Listen(_ =>
                        {
                            if (Interlocked.Increment(ref posts) == 1)
                            {
                                Transaction.Post(() => throw failure);
                            }
                        }));

            Task<int> result = status.Execute(depth);

            await Assert.That(await EndsInTime(result))
                .IsTrue()
                .Because($"the chain must end where the throw comes after the admission of {throwAt}");

            await Assert.That(result.Status).IsEqualTo(TaskStatus.RanToCompletion);
            await Assert.That(await result).IsEqualTo(depth);
            await Assert.That(unhandled).IsEquivalentTo(expected: new Exception[] { failure });
            await Assert.That(Transaction.Run(status.Items.Sample).Count).IsEqualTo(0);

            posterListener.Dispose();
            status.Dispose();
        }
    }

    // An operation calls Execute on a Queue pipeline for 40 values with no await. Where the operation
    // runs at the depth limit, each admission goes to the thread pool. The Queue must start the
    // values in the sequence of the calls. Before, several threads of the pool took the admissions,
    // and the transactions of the admissions sometimes committed in a different sequence. The chain
    // puts the calls at each depth near the limit.
    [Test]
    public async Task ExecuteCallsAtTheDepthLimitStartInTheSequenceOfTheCalls()
    {
        const int values = 40;

        for (int fanOutAt = 28; fanOutAt <= 34; fanOutAt++)
        {
            ConcurrentQueue<Exception> unhandled = [];
            List<int> started = [];
            TaskCompletionSource<bool> hold = new(TaskCreationOptions.RunContinuationsAsynchronously);

            AsyncMapStatus<int, int> queue =
                Stream.Never<int>()
                    .MapAsync(
                        results: Stream.CreateSink<int>(),
                        errors: Stream.CreateSink<Exception>(),
                        handleException: unhandled.Enqueue,
                        operation: async (v, factory, _) =>
                        {
                            lock (started)
                            {
                                started.Add(v);
                            }

                            // The first value holds the queue until each call has its admission.
                            if (v == 0)
                            {
                                await hold.Task.ConfigureAwait(false);
                            }

                            return factory.FromValue(v);
                        },
                        strategy: AsyncConcurrencyStrategy.Queue());

            AsyncMapStatus<int, int>[] self = new AsyncMapStatus<int, int>[1];
            int fanOut = fanOutAt;
            Func<int, Task<int>> executeOnTheQueue = queue.Execute;

            AsyncMapStatus<int, int> chain =
                Stream.Never<int>()
                    .MapAsync(
                        results: Stream.CreateSink<int>(),
                        errors: Stream.CreateSink<Exception>(),
                        handleException: unhandled.Enqueue,
                        operation: async (n, factory, _) =>
                        {
                            if (n == fanOut)
                            {
                                Task<int>[] calls = [.. Enumerable.Range(start: 0, count: values).Select(executeOnTheQueue)];

                                hold.SetResult(true);

                                await Task.WhenAll(calls).ConfigureAwait(false);

                                return factory.FromValue(0);
                            }

                            int above = await self[0].Execute(n + 1);

                            return factory.FromValue(above + 1);
                        },
                        strategy: AsyncConcurrencyStrategy.Parallel());

            self[0] = chain;

            Task<int> result = chain.Execute(0);

            await Assert.That(await EndsInTime(result)).IsTrue();

            int[] order;

            lock (started)
            {
                order = [.. started];
            }

            await Assert.That(order)
                .IsEquivalentTo(expected: Enumerable.Range(start: 0, count: values), ordering: CollectionOrdering.Matching)
                .Because($"the calls at depth {fanOutAt} must start in their sequence");

            await Assert.That(unhandled).IsEmpty();

            chain.Dispose();
            queue.Dispose();
        }
    }

    // True when the task ends before the wait of a test runs out. Where the end of an item does not
    // come, its task does not end.
    private static async Task<bool> EndsInTime(Task task) =>
        await Task.WhenAny(tasks: [task, Task.Delay(delay: Wait)]) == task;
}
