using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow.Functional;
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

    // The depth at which the core refuses a new transaction. See RunInAReleaseAtDepth.
    private const int Limit = 32;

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
        await Assert.That(Transaction.Run(status.ItemsCell.Sample).Count).IsEqualTo(0);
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
    // No operation runs at the depth limit. Thus, the release of a post calls Dispose there. The
    // hook throws one time, for the first transaction of this test after the test arms it. That is
    // the disposal on the pool, because the test waits. A hook runs for the transactions of each
    // thread, and work that an earlier test left on the pool can open one. The pool gives the
    // AsyncLocal of the caller to the work that it runs, and that other work does not have it.
    [Test]
    public async Task ADisposeAtTheDepthLimitThatAStartHookFailsCanBeCalledAgain()
    {
        InvalidOperationException failure = new("The start hook throws.");
        TaskCompletionSource<bool> reported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentQueue<Exception> otherUnhandled = [];
        int armed = 0;
        AsyncLocal<bool> inThisTest = new() { Value = true };

        using IDisposable hook =
            Transaction.OnStart(() =>
            {
                if (inThisTest.Value && Interlocked.Exchange(location1: ref armed, value: 0) == 1)
                {
                    throw failure;
                }
            });

        (AsyncMapStatus<int, int> other, Task otherCanceled) =
            StartAnItemThatWaitsForItsToken(handleException: e =>
            {
                otherUnhandled.Enqueue(e);
                reported.TrySetResult(true);
            });

        Action disposeOther = other.Dispose;

        RunInAReleaseAtDepth(
            depth: Limit,
            action: () =>
            {
                Volatile.Write(location: ref armed, value: 1);
                disposeOther();
            });

        await Assert.That(await EndsInTime(reported.Task)).IsTrue();
        await Assert.That(otherUnhandled).IsEquivalentTo(expected: new Exception[] { failure });

        other.Dispose();

        await Assert.That(await EndsInTime(otherCanceled))
            .IsTrue()
            .Because("the second disposal must cancel the item of the other pipeline");

        await Assert.That(otherUnhandled.Count).IsEqualTo(1);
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
                    status.ItemsCell.Updates()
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
            await Assert.That(Transaction.Run(status.ItemsCell.Sample).Count).IsEqualTo(0);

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
                    status.ItemsCell.Updates()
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
            await Assert.That(Transaction.Run(status.ItemsCell.Sample).Count).IsEqualTo(0);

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

    // The innermost operation of the chain samples a cell and sends to a stream before its first
    // await. Each of these opens a transaction at the depth where the operation starts. Before, the
    // operation at the depth limit started on this thread. There, the sample threw, and the chain
    // faulted. The operation must start below the limit, also when the chain is longer.
    [Test]
    [Arguments(28)]
    [Arguments(29)]
    [Arguments(30)]
    [Arguments(31)]
    [Arguments(32)]
    [Arguments(33)]
    [Arguments(34)]
    [Arguments(40)]
    public async Task AnOperationAtEachDepthCanSampleAndSendBeforeItsFirstAwait(int depth)
    {
        const int start = 5;

        ConcurrentQueue<Exception> unhandled = [];
        ConcurrentQueue<int> sent = [];
        CellSink<int> valueCellSink = Cell.CreateSink(start);
        StreamSink<int> sentStreamSink = Stream.CreateSink<int>();
        using IListener sentListener = sentStreamSink.Listen(sent.Enqueue);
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
                            int value = Transaction.Run(valueCellSink.Sample);

                            sentStreamSink.Send(value);

                            return factory.FromValue(value);
                        }

                        int below = await self[0].Execute(n - 1);

                        return factory.FromValue(below + 1);
                    },
                    strategy: AsyncConcurrencyStrategy.Parallel());

        self[0] = status;

        Task<int> result = status.Execute(depth);

        await Assert.That(await EndsInTime(result)).IsTrue();

        // A read of Exception observes a fault. Thus, a fault does not go to a later test.
        await Assert.That(result.Exception)
            .IsNull()
            .Because($"the operation at the end of a chain of {depth} must sample and send");

        await Assert.That(await result).IsEqualTo(depth + start);
        await Assert.That(sent).IsEquivalentTo([start]);
        await Assert.That(unhandled).IsEmpty();

        status.Dispose();
    }

    // B166: a send of the innermost operation has work after its release, and that work sends again,
    // one level deeper for each send. A PropertyChanged handler with BindingScheduler.Immediate does
    // this. Before, an operation one level above the limit started on this thread. The send that
    // followed from its send then threw, and the chain faulted. The start must keep room for 8 such
    // levels, at each depth.
    [Test]
    [Arguments(20)]
    [Arguments(21)]
    [Arguments(22)]
    [Arguments(23)]
    [Arguments(24)]
    [Arguments(25)]
    [Arguments(26)]
    [Arguments(27)]
    [Arguments(28)]
    [Arguments(29)]
    [Arguments(30)]
    [Arguments(31)]
    [Arguments(32)]
    [Arguments(54)]
    public async Task AnOperationAtEachDepthHasRoomForSendsThatFollowFromItsSend(int depth)
    {
        const int levels = 8;

        ConcurrentQueue<Exception> unhandled = [];
        ConcurrentQueue<int> sent = [];
        StreamSink<int> sentStreamSink = Stream.CreateSink<int>();
        using IListener sentListener = sentStreamSink.Listen(sent.Enqueue);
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
                            SendInReleases(level: 1);

                            return factory.FromValue(0);
                        }

                        int below = await self[0].Execute(n - 1);

                        return factory.FromValue(below + 1);
                    },
                    strategy: AsyncConcurrencyStrategy.Parallel());

        self[0] = status;

        Task<int> result = status.Execute(depth);

        await Assert.That(await EndsInTime(result)).IsTrue();

        // A read of Exception observes a fault. Thus, a fault does not go to a later test.
        await Assert.That(result.Exception).IsNull();

        await Assert.That(sent)
            .IsEquivalentTo(expected: Enumerable.Range(start: 1, count: levels + 1), ordering: CollectionOrdering.Matching)
            .Because($"the operation at the end of a chain of {depth} must have room for {levels} levels");

        await Assert.That(unhandled).IsEmpty();

        status.Dispose();

        return;

        // Sends the level, and then does the same one level deeper, in the release of a post that
        // fails. The throw of that post comes out here, thus this method catches it. A send that
        // the limit refuses leaves its value out of the record.
        void SendInReleases(int level)
        {
            sentStreamSink.Send(level);

            if (level > levels)
            {
                return;
            }

            InvalidOperationException deeper = new("The test fails this post to go one level deeper.");

            try
            {
                Transaction.Post(action: () => throw deeper, onFailure: _ => SendInReleases(level + 1));
            }
            catch (Exception)
            {
                // The record of the sends is the result.
            }
        }
    }

    // The documentation of ListenAsync lets handleException send to a sink. The report of a fault
    // runs after the release of the transaction that sends the fault. Before, at the depth limit,
    // the send in handleException threw. The pipeline gave that throw to the thread pool, and the
    // process ended. Thus, this handleException catches a throw from its send, and the test then
    // fails and does not end the process.
    [Test]
    [Arguments(28)]
    [Arguments(29)]
    [Arguments(30)]
    [Arguments(31)]
    [Arguments(32)]
    [Arguments(33)]
    [Arguments(34)]
    [Arguments(40)]
    public async Task AHandleExceptionOfListenAsyncCanSendAtEachDepth(int depth)
    {
        ConcurrentQueue<Exception> unhandled = [];
        ConcurrentQueue<Exception> sendFailures = [];
        ConcurrentQueue<Exception> reports = [];
        InvalidOperationException failure = new("The handler fails.");
        TaskCompletionSource<bool> handled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StreamSink<int> faultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> reportsStreamSink = Stream.CreateSink<Exception>();
        using IListener reportsListener = reportsStreamSink.Listen(reports.Enqueue);

        using AsyncListenStatus<int> listening =
            faultsStreamSink.ListenAsync(
                handleException: e =>
                {
                    try
                    {
                        reportsStreamSink.Send(e);
                    }
                    catch (Exception sendFailure)
                    {
                        sendFailures.Enqueue(sendFailure);
                    }

                    handled.TrySetResult(true);
                },
                handler: (_, _) => Task.FromException(failure),
                strategy: AsyncConcurrencyStrategy.Parallel());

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
                            faultsStreamSink.Send(1);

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
        await Assert.That(await EndsInTime(handled.Task)).IsTrue();

        await Assert.That(sendFailures)
            .IsEmpty()
            .Because($"handleException must send after a chain of {depth}");

        await Assert.That(reports).IsEquivalentTo(expected: new Exception[] { failure });
        await Assert.That(unhandled).IsEmpty();

        status.Dispose();
    }

    // The innermost operation of the chain disposes a different pipeline in a transaction that
    // fails. The disposal then goes after the release of that transaction, in a transaction of its
    // own. Before, where that release ran at the depth limit, the transaction of the disposal threw.
    // The disposal canceled nothing, and a second Dispose did nothing.
    [Test]
    [Arguments(28)]
    [Arguments(29)]
    [Arguments(30)]
    [Arguments(31)]
    [Arguments(32)]
    [Arguments(33)]
    [Arguments(34)]
    [Arguments(40)]
    public async Task ADisposeInATransactionThatFailsAtEachDepthStopsThePipeline(int depth)
    {
        ConcurrentQueue<Exception> unhandled = [];
        ConcurrentQueue<Exception> unexpected = [];
        InvalidOperationException failure = new("The transaction of the disposal fails.");
        TaskCompletionSource<bool> otherCanceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StreamSink<int> otherSourceStreamSink = Stream.CreateSink<int>();

        AsyncMapStatus<int, int> other =
            otherSourceStreamSink.MapAsync(
                results: Stream.CreateSink<int>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: unhandled.Enqueue,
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
                            try
                            {
                                Transaction.RunVoid(() =>
                                {
                                    other.Dispose();

                                    throw failure;
                                });
                            }
                            catch (Exception thrown) when (!ReferenceEquals(objA: thrown, objB: failure))
                            {
                                unexpected.Enqueue(thrown);
                            }
                            catch (Exception)
                            {
                                // The test fails this transaction.
                            }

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
        await Assert.That(unexpected).IsEmpty();

        await Assert.That(await EndsInTime(otherCanceled.Task))
            .IsTrue()
            .Because($"the disposal after a chain of {depth} must cancel the item of the other pipeline");

        await Assert.That(unhandled).IsEmpty();

        status.Dispose();
    }

    // A Dispose in a transaction that fails sends the disposal after the release of that
    // transaction, in a transaction of its own. Where the release runs at the depth limit, that
    // transaction goes to the thread pool. Before, it threw on this thread, and the disposal
    // canceled nothing.
    [Test]
    [Arguments(28)]
    [Arguments(29)]
    [Arguments(30)]
    [Arguments(31)]
    public async Task ADisposeInATransactionThatFailsInAReleaseAtEachDepthStopsThePipeline(int depth)
    {
        ConcurrentQueue<Exception> unhandled = [];
        InvalidOperationException failure = new("The transaction of the disposal fails.");

        (AsyncMapStatus<int, int> other, Task otherCanceled) =
            StartAnItemThatWaitsForItsToken(handleException: unhandled.Enqueue);

        RunInAReleaseAtDepth(
            depth: depth,
            action: () => DisposeInATransactionThatFails(status: other, failure: failure));

        await Assert.That(await EndsInTime(otherCanceled))
            .IsTrue()
            .Because($"the disposal in a release at depth {depth} must cancel the item");

        await Assert.That(unhandled).IsEmpty();
    }

    // The same disposal at the depth limit, but a start hook fails the transaction of the sends on
    // the thread pool. That throw has no caller, thus it must go to handleException one time.
    [Test]
    public async Task AFailureOfTheDisposalOfAFailedTransactionOnThePoolGoesToHandleException()
    {
        InvalidOperationException failure = new("The transaction of the disposal fails.");
        InvalidOperationException hookFailure = new("The start hook throws.");
        TaskCompletionSource<bool> reported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentQueue<Exception> unhandled = [];
        int armed = 0;
        AsyncLocal<bool> inThisTest = new() { Value = true };

        using IDisposable hook =
            Transaction.OnStart(() =>
            {
                if (inThisTest.Value && Interlocked.Exchange(location1: ref armed, value: 0) == 1)
                {
                    throw hookFailure;
                }
            });

        (AsyncMapStatus<int, int> other, _) =
            StartAnItemThatWaitsForItsToken(handleException: e =>
            {
                unhandled.Enqueue(e);
                reported.TrySetResult(true);
            });

        // The transaction that fails is open when the test arms the hook. Thus, the next
        // transaction of this test is the one that sends the disposal. See
        // ADisposeAtTheDepthLimitThatAStartHookFailsCanBeCalledAgain for the AsyncLocal.
        RunInAReleaseAtDepth(
            depth: Limit - 1,
            action: () =>
                DisposeInATransactionThatFails(
                    status: other,
                    failure: failure,
                    beforeTheThrow: () => Volatile.Write(location: ref armed, value: 1)));

        await Assert.That(await EndsInTime(reported.Task)).IsTrue();
        await Assert.That(unhandled).IsEquivalentTo(expected: new Exception[] { hookFailure });
    }

    // The report of a fault of ListenAsync runs after the release of the transaction that ends the
    // item. With a send in a release at these depths, the handler starts on the thread pool, and its
    // report is not at the depth limit. See AHandleExceptionOfListenAsyncCanSendAtEachDepth.
    [Test]
    [Arguments(28)]
    [Arguments(29)]
    [Arguments(30)]
    [Arguments(31)]
    public async Task AHandleExceptionOfListenAsyncCanSendAfterASendInAReleaseAtEachDepth(int depth)
    {
        ConcurrentQueue<Exception> sendFailures = [];
        ConcurrentQueue<Exception> reports = [];
        InvalidOperationException failure = new("The handler fails.");
        TaskCompletionSource<bool> handled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StreamSink<int> faultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> reportsStreamSink = Stream.CreateSink<Exception>();
        using IListener reportsListener = reportsStreamSink.Listen(reports.Enqueue);

        using AsyncListenStatus<int> listening =
            faultsStreamSink.ListenAsync(
                handleException: e =>
                {
                    try
                    {
                        reportsStreamSink.Send(e);
                    }
                    catch (Exception sendFailure)
                    {
                        sendFailures.Enqueue(sendFailure);
                    }

                    handled.TrySetResult(true);
                },
                handler: (_, _) => Task.FromException(failure),
                strategy: AsyncConcurrencyStrategy.Parallel());

        RunInAReleaseAtDepth(depth: depth, action: () => faultsStreamSink.Send(1));

        await Assert.That(await EndsInTime(handled.Task)).IsTrue();

        await Assert.That(sendFailures)
            .IsEmpty()
            .Because($"handleException must send after a send in a release at depth {depth}");

        await Assert.That(reports).IsEquivalentTo(expected: new Exception[] { failure });
    }

    // The handler of ListenAsync waits, and its fault comes in a release at these depths. The end of
    // the item runs on that thread, thus the report comes one level deeper. At 31, that is the depth
    // limit, and the report goes to the thread pool. Without that, the send of handleException throws.
    [Test]
    [Arguments(28)]
    [Arguments(29)]
    [Arguments(30)]
    [Arguments(31)]
    public async Task AHandleExceptionOfListenAsyncCanSendAfterAFaultInAReleaseAtEachDepth(int depth)
    {
        ConcurrentQueue<Exception> sendFailures = [];
        ConcurrentQueue<Exception> reports = [];
        InvalidOperationException failure = new("The handler fails.");
        TaskCompletionSource<bool> handled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // The continuations run on the thread that ends this task, thus the end of the item is at the
        // depth of the release.
        TaskCompletionSource<bool> fault = new();
        StreamSink<int> workStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> reportsStreamSink = Stream.CreateSink<Exception>();
        using IListener reportsListener = reportsStreamSink.Listen(reports.Enqueue);

        using AsyncListenStatus<int> listening =
            workStreamSink.ListenAsync(
                handleException: e =>
                {
                    try
                    {
                        reportsStreamSink.Send(e);
                    }
                    catch (Exception sendFailure)
                    {
                        sendFailures.Enqueue(sendFailure);
                    }

                    handled.TrySetResult(true);
                },
                handler: (_, _) => fault.Task,
                strategy: AsyncConcurrencyStrategy.Parallel());

        workStreamSink.Send(1);

        RunInAReleaseAtDepth(depth: depth, action: () => fault.SetException(failure));

        await Assert.That(await EndsInTime(handled.Task)).IsTrue();

        await Assert.That(sendFailures)
            .IsEmpty()
            .Because($"handleException must send after a fault in a release at depth {depth}");

        await Assert.That(reports).IsEquivalentTo(expected: new Exception[] { failure });
    }

    // A send to cancelAll cancels the token of each item after the release of its transaction. A
    // callback on the token can send. Where the release runs at the depth limit, the cancels go to
    // the thread pool. Before, the send of the callback threw, and handleException got the throw.
    [Test]
    [Arguments(28)]
    [Arguments(29)]
    [Arguments(30)]
    [Arguments(31)]
    public async Task ACallbackOfATokenThatCancelAllCancelsCanSendAtEachDepth(int depth)
    {
        ConcurrentQueue<Exception> unhandled = [];
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();
        StreamSink<int> canceledStreamSink = Stream.CreateSink<int>();
        TaskCompletionSource<int> canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using IListener canceledListener = canceledStreamSink.Listen(v => canceled.TrySetResult(v));

        AsyncMapStatus<int, int> status =
            sourceStreamSink.MapAsync(
                results: Stream.CreateSink<int>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: unhandled.Enqueue,
                operation: (n, factory, token) => WaitForTheTokenAndSend(
                    n: n,
                    factory: factory,
                    started: started,
                    canceledStreamSink: canceledStreamSink,
                    token: token),
                strategy: AsyncConcurrencyStrategy.Parallel(),
                cancelAll: cancelAllStreamSink);

        sourceStreamSink.Send(1);

        await Assert.That(await EndsInTime(started.Task)).IsTrue();

        RunInAReleaseAtDepth(depth: depth, action: () => cancelAllStreamSink.Send(Unit.Value));

        await Assert.That(await EndsInTime(canceled.Task))
            .IsTrue()
            .Because($"the callback of the token must send after a cancel in a release at depth {depth}");

        await Assert.That(await canceled.Task).IsEqualTo(1);
        await Assert.That(unhandled).IsEmpty();

        status.Dispose();
    }

    // SwitchLatest cancels the item that a new value replaces, in the transaction of the admission.
    // The token cancels after the release of that transaction. Where the release runs at the depth
    // limit, the cancel goes to the thread pool. Before, the send of the callback threw.
    [Test]
    [Arguments(28)]
    [Arguments(29)]
    [Arguments(30)]
    [Arguments(31)]
    public async Task ACallbackOfATokenThatSwitchLatestCancelsCanSendAtEachDepth(int depth)
    {
        ConcurrentQueue<Exception> unhandled = [];
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> canceledStreamSink = Stream.CreateSink<int>();
        TaskCompletionSource<int> canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using IListener canceledListener = canceledStreamSink.Listen(v => canceled.TrySetResult(v));

        AsyncMapStatus<int, int> status =
            sourceStreamSink.MapAsync(
                results: Stream.CreateSink<int>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: unhandled.Enqueue,
                operation: (n, factory, token) => WaitForTheTokenAndSend(
                    n: n,
                    factory: factory,
                    started: started,
                    canceledStreamSink: canceledStreamSink,
                    token: token),
                strategy: AsyncConcurrencyStrategy.SwitchLatest());

        sourceStreamSink.Send(1);

        await Assert.That(await EndsInTime(started.Task)).IsTrue();

        RunInAReleaseAtDepth(depth: depth, action: () => sourceStreamSink.Send(2));

        await Assert.That(await EndsInTime(canceled.Task))
            .IsTrue()
            .Because($"the callback of the token must send after a cancel in a release at depth {depth}");

        await Assert.That(await canceled.Task).IsEqualTo(1);
        await Assert.That(unhandled).IsEmpty();

        status.Dispose();
    }

    // B130: two Execute calls of one thread to a Queue pipeline must start in the sequence of the
    // calls. Each operation of a chain calls Execute for the level below it, and then calls Execute
    // on the queue. Thus, the deepest level calls the queue first. Before, the operation at the depth
    // limit ran on this thread, and its admission went to the thread pool. The operation above it
    // then admitted its value on this thread first. Now, no operation runs at the limit, and each
    // admission is on the thread of its call.
    [Test]
    public async Task ExecuteCallsOfAChainAcrossTheDepthLimitStartInTheSequenceOfTheCalls()
    {
        const int levels = 40;

        ConcurrentQueue<Exception> unhandled = [];
        ConcurrentQueue<int> atTheLimit = [];
        List<int> calls = [];
        List<int> started = [];
        TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> allCalled = new(TaskCreationOptions.RunContinuationsAsynchronously);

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

                        await release.Task.ConfigureAwait(false);

                        return factory.FromValue(v);
                    },
                    strategy: AsyncConcurrencyStrategy.Queue());

        AsyncMapStatus<int, int>[] self = new AsyncMapStatus<int, int>[1];
        Func<int, Task<int>> executeOnTheQueue = queue.Execute;

        AsyncMapStatus<int, int> chain =
            Stream.Never<int>()
                .MapAsync(
                    results: Stream.CreateSink<int>(),
                    errors: Stream.CreateSink<Exception>(),
                    handleException: unhandled.Enqueue,
                    operation: async (v, factory, _) =>
                    {
                        if (IsAtTheLimit())
                        {
                            atTheLimit.Enqueue(v);
                        }

                        Task<int> below = v < levels ? self[0].Execute(v + 1) : Task.FromResult(0);
                        Task<int> queued;

                        // The admission of a call is on the thread of the call, in the lock. Thus,
                        // the record holds the sequence of the admissions also across threads.
                        lock (calls)
                        {
                            calls.Add(v);
                            queued = executeOnTheQueue(v);

                            if (calls.Count == levels)
                            {
                                allCalled.TrySetResult(true);
                            }
                        }

                        int sum = await below.ConfigureAwait(false) + await queued.ConfigureAwait(false);

                        return factory.FromValue(sum);
                    },
                    strategy: AsyncConcurrencyStrategy.Parallel());

        self[0] = chain;

        Task<int> result = chain.Execute(1);

        await Assert.That(await EndsInTime(allCalled.Task)).IsTrue();

        release.SetResult(true);

        await Assert.That(await EndsInTime(result)).IsTrue();
        await Assert.That(await result).IsEqualTo(levels * (levels + 1) / 2);

        int[] callOrder;
        int[] startOrder;

        lock (calls)
        {
            callOrder = [.. calls];
        }

        lock (started)
        {
            startOrder = [.. started];
        }

        await Assert.That(startOrder)
            .IsEquivalentTo(expected: callOrder, ordering: CollectionOrdering.Matching)
            .Because("the queue must start the values in the sequence of the calls");

        await Assert.That(atTheLimit)
            .IsEmpty()
            .Because("no operation must run at the depth limit");

        await Assert.That(unhandled).IsEmpty();

        chain.Dispose();
        queue.Dispose();
    }

    // No operation runs at the depth limit, but other code can call Execute there, such as the
    // release of a post. At the limit, each admission goes to the thread pool. The Queue must start
    // the values in the sequence of the calls, and each call must get its result. At 30 and 31, the
    // admissions are on this thread.
    [Test]
    [Arguments(30)]
    [Arguments(31)]
    [Arguments(32)]
    public async Task ExecuteCallsFromAReleaseAtEachDepthStartInTheSequenceOfTheCalls(int depth)
    {
        const int values = 40;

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

                        return factory.FromValue(v * 10);
                    },
                    strategy: AsyncConcurrencyStrategy.Queue());

        Func<int, Task<int>> executeOnTheQueue = queue.Execute;
        Task<int>[] calls = [];

        RunInAReleaseAtDepth(
            depth: depth,
            action: () =>
            {
                calls = [.. Enumerable.Range(start: 0, count: values).Select(executeOnTheQueue)];
                hold.SetResult(true);
            });

        await Assert.That(await EndsInTime(Task.WhenAll(calls))).IsTrue();

        int[] results = [.. calls.Select(static call => call.Result)];

        await Assert.That(results)
            .IsEquivalentTo(
                expected: Enumerable.Range(start: 0, count: values).Select(static v => v * 10),
                ordering: CollectionOrdering.Matching);

        int[] order;

        lock (started)
        {
            order = [.. started];
        }

        await Assert.That(order)
            .IsEquivalentTo(expected: Enumerable.Range(start: 0, count: values), ordering: CollectionOrdering.Matching)
            .Because($"the calls at depth {depth} must start in their sequence");

        await Assert.That(unhandled).IsEmpty();

        queue.Dispose();
    }

    // B165: at the depth limit, the admission of an Execute call is on the thread pool, and a unit of
    // the pool can run in the work item of a different call. The operation must run in the execution
    // context of its own call.
    [Test]
    [Arguments(31)]
    [Arguments(32)]
    public async Task ExecuteCallsFromAReleaseAtEachDepthRunInTheContextOfTheCall(int depth)
    {
        const int values = 40;

        AsyncLocal<int> request = new();
        ConcurrentQueue<Exception> unhandled = [];

        using AsyncMapStatus<int, int> status =
            Stream.Never<int>()
                .MapAsync(
                    results: Stream.CreateSink<int>(),
                    errors: Stream.CreateSink<Exception>(),
                    handleException: unhandled.Enqueue,
                    operation: (_, factory, _) => Task.FromResult(factory.FromValue(request.Value)),
                    strategy: AsyncConcurrencyStrategy.Parallel());

        Func<int, Task<int>> execute = status.Execute;
        Task<int>[] calls = [];

        RunInAReleaseAtDepth(
            depth: depth,
            action: () =>
                calls =
                [
                    .. Enumerable.Range(start: 0, count: values)
                        .Select(v =>
                        {
                            request.Value = v;

                            return execute(v);
                        })
                ]);

        await Assert.That(await EndsInTime(Task.WhenAll(calls))).IsTrue();

        int[] results = [.. calls.Select(static call => call.Result)];

        await Assert.That(results)
            .IsEquivalentTo(expected: Enumerable.Range(start: 0, count: values), ordering: CollectionOrdering.Matching);

        await Assert.That(unhandled).IsEmpty();
    }

    // A listener fails the transaction that admits a value from the release of a post. At the depth
    // limit, that transaction is on the thread pool. The Task must be canceled, and handleException
    // must get the throw one time. A canceled Task holds no exception, thus no exception stays
    // unobserved.
    [Test]
    [Arguments(31)]
    [Arguments(32)]
    public async Task AnAdmissionThatFailsInAReleaseAtEachDepthCancelsItsTask(int depth)
    {
        ConcurrentQueue<Exception> unhandled = [];
        InvalidOperationException failure = new("The test fails this admission.");

        AsyncMapStatus<int, int> status =
            Stream.Never<int>()
                .MapAsync(
                    results: Stream.CreateSink<int>(),
                    errors: Stream.CreateSink<Exception>(),
                    handleException: unhandled.Enqueue,
                    operation: static (v, factory, _) => Task.FromResult(factory.FromValue(v)),
                    strategy: AsyncConcurrencyStrategy.Parallel());

        using IListener throwerListener =
            Transaction.Run(() =>
                status.ItemsCell.Updates()
                    .Filter(static items => items.Any(static item => item.Value == 7))
                    .Listen(_ => throw failure));

        Func<int, Task<int>> execute = status.Execute;
        Task<int>? result = null;

        RunInAReleaseAtDepth(depth: depth, action: () => result = execute(7));

        Task<int> admitted = result ?? throw new InvalidOperationException("The release did not call Execute.");

        await Assert.That(await EndsInTime(admitted)).IsTrue();
        await Assert.That(admitted.IsCanceled).IsTrue();
        await Assert.That(unhandled).IsEquivalentTo(expected: new Exception[] { failure });
        await Assert.That(Transaction.Run(status.ItemsCell.Sample).Count).IsEqualTo(0);

        status.Dispose();
    }

    // The core counts the after-release runs on one thread, and refuses a new transaction at the
    // limit. A post whose action throws runs its release after the lock is free. A release that
    // posts again thus goes one level deeper. This runs the action in the release at the depth
    // that the test gives, on this thread. A throw of the action comes out of this method.
    private static void RunInAReleaseAtDepth(int depth, Action action)
    {
        InvalidOperationException deeper = new("The test fails this post to go one level deeper.");
        ExceptionDispatchInfo? actionFailure = null;
        bool ran = false;

        try
        {
            Transaction.Post(action: () => throw deeper, onFailure: _ => Release(1));
        }
        catch (Exception)
        {
            // Each post of the chain fails, thus its throw comes out here.
        }

        if (!ran)
        {
            throw new InvalidOperationException($"The chain did not come to depth {depth}.");
        }

        actionFailure?.Throw();

        return;

        void Release(int level)
        {
            if (level < depth)
            {
                Transaction.Post(action: () => throw deeper, onFailure: _ => Release(level + 1));

                return;
            }

            if (IsAtTheLimit() != depth >= Limit)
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
                actionFailure = ExceptionDispatchInfo.Capture(e);
            }
        }
    }

    // True when a new transaction on this thread throws for the depth limit. Below the limit, this
    // opens a transaction with no body.
    private static bool IsAtTheLimit()
    {
        try
        {
            Transaction.RunVoid(static () => { });

            return false;
        }
        catch (DeferredChainLimitException)
        {
            return true;
        }
    }

    // A pipeline with one item that waits for the cancel of its token. The task ends when the token
    // cancels the item.
    private static (AsyncMapStatus<int, int> Status, Task Canceled) StartAnItemThatWaitsForItsToken(
        Action<Exception> handleException)
    {
        TaskCompletionSource<bool> canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();

        AsyncMapStatus<int, int> status =
            sourceStreamSink.MapAsync(
                results: Stream.CreateSink<int>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: handleException,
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
                        canceled.TrySetResult(true);

                        throw;
                    }

                    return factory.FromValue(n);
                },
                strategy: AsyncConcurrencyStrategy.Parallel());

        sourceStreamSink.Send(1);

        return (status, canceled.Task);
    }

    // Disposes the pipeline in a transaction that then throws the failure. Only that throw comes out
    // of the transaction, thus this method catches it.
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the class, which each caller gives.
    private static void DisposeInATransactionThatFails(
        AsyncMapStatus<int, int> status,
        Exception failure,
        Action? beforeTheThrow = null)
    {
        try
        {
            Transaction.RunVoid(() =>
            {
                status.Dispose();
                beforeTheThrow?.Invoke();

                throw failure;
            });
        }
        catch (Exception thrown) when (ReferenceEquals(objA: thrown, objB: failure))
        {
            // The test fails this transaction.
        }
    }

    // An operation that waits for the cancel of its token. A callback on the token sends the value
    // of the item. The item ends only at that cancel, thus the registration stays until then.
    private static async Task<MapAsyncResult<int>> WaitForTheTokenAndSend(
        int n,
        ResultFactory<int> factory,
        TaskCompletionSource<bool> started,
        StreamSink<int> canceledStreamSink,
        CancellationToken token)
    {
        _ = token.Register(() => canceledStreamSink.Send(n));

        started.TrySetResult(true);

        await Task.Delay(millisecondsDelay: Timeout.Infinite, cancellationToken: token).ConfigureAwait(false);

        return factory.FromValue(n);
    }

    // True when the task ends before the wait of a test runs out. Where the end of an item does not
    // come, its task does not end.
    private static async Task<bool> EndsInTime(Task task)
    {
        using CancellationTokenSource stopSource = new();

        bool ended =
            await Task.WhenAny(tasks: [task, Task.Delay(delay: Wait, cancellationToken: stopSource.Token)]) == task;

        // ReSharper disable once MethodHasAsyncOverload - CancelAsync arrived in .NET 8, and this compiles for net472.
        stopSource.Cancel();

        return ended;
    }
}
