using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

// B165: an item that waited in a queue starts at the end of an earlier item, on the thread of that
// end. Before, its operation also ran in the execution context of that end. Thus, a trace, the scopes
// of a logger, and each AsyncLocal named the send of a different item. These tests hold that each
// operation runs in the execution context of its own send.
public sealed class MapAsyncContextTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static readonly AsyncLocal<string?> Request = new();

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AnItemThatWaitedRunsInTheContextOfItsSend(bool perGroup)
    {
        const int values = 4;

        TaskCompletionSource<bool> ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentQueue<Exception> unhandled = [];
        ConcurrentQueue<string> atTheStart = [];
        ConcurrentQueue<string> afterTheAwait = [];
        ConcurrentQueue<string> atTheResult = [];
        TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();

        using IListener resultsListener =
            resultsStreamSink.Listen(n =>
            {
                atTheResult.Enqueue($"{n} {Request.Value}");

                if (atTheResult.Count == values)
                {
                    ended.SetResult(true);
                }
            });

        using AsyncMapStatus<int, int> status =
            perGroup
                ? sourceStreamSink.MapAsync(
                    results: resultsStreamSink,
                    errors: Stream.CreateSink<Exception>(),
                    handleException: unhandled.Enqueue,
                    operation: Operation,
                    strategy: AsyncConcurrencyStrategy.QueuePerGroup<int>().Create(static _ => 0))
                : sourceStreamSink.MapAsync(
                    results: resultsStreamSink,
                    errors: Stream.CreateSink<Exception>(),
                    handleException: unhandled.Enqueue,
                    operation: Operation,
                    strategy: AsyncConcurrencyStrategy.Queue());

        foreach (int n in Enumerable.Range(start: 1, count: values))
        {
            await SendInARequest(streamSink: sourceStreamSink, value: n);
        }

        release.SetResult(true);

        await Assert.That(await EndsInTime(ended.Task)).IsTrue();

        string[] expected = [.. Enumerable.Range(start: 1, count: values).Select(static n => $"{n} request {n}")];

        await Assert.That(atTheStart).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
        await Assert.That(afterTheAwait).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
        await Assert.That(atTheResult).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
        await Assert.That(unhandled).IsEmpty();

        return;

        async Task<MapAsyncResult<int>> Operation(int n, ResultFactory<int> factory, CancellationToken token)
        {
            atTheStart.Enqueue($"{n} {Request.Value}");
            await release.Task.ConfigureAwait(false);
            await Task.Yield();
            afterTheAwait.Enqueue($"{n} {Request.Value}");

            return factory.FromValue(n);
        }
    }

    // The operations end with no await. Thus, each one after the first starts below the end of the
    // one before it, on one thread. The start must also put the context of that thread back.
    [Test]
    public async Task TheStartOfAnItemThatWaitedPutsTheContextOfTheThreadBack()
    {
        ConcurrentQueue<Exception> unhandled = [];
        ConcurrentQueue<string> seen = [];
        TaskCompletionSource<bool> first = new();
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();

        using AsyncMapStatus<int, int> status =
            sourceStreamSink.MapAsync(
                results: Stream.CreateSink<int>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: unhandled.Enqueue,
                operation: (n, factory, _) =>
                {
                    seen.Enqueue($"{n} {Request.Value}");

                    // The context of this item must not come to the next one or to the thread.
                    Request.Value = $"changed by {n}";

                    return n == 1 ? AndThen(source: first, result: factory.FromValue(n)) : Task.FromResult(factory.FromValue(n));
                },
                strategy: AsyncConcurrencyStrategy.Queue());

        await SendInARequest(streamSink: sourceStreamSink, value: 1);
        await SendInARequest(streamSink: sourceStreamSink, value: 2);
        await SendInARequest(streamSink: sourceStreamSink, value: 3);

        Request.Value = "the test";

        // The end of 1 runs on this thread, and so do the starts of 2 and 3.
        first.SetResult(true);

        await Assert.That(Request.Value).IsEqualTo("the test");

        await Assert.That(seen)
            .IsEquivalentTo(
                expected: ["1 request 1", "2 request 2", "3 request 3"],
                ordering: CollectionOrdering.Matching);

        await Assert.That(unhandled).IsEmpty();
    }

    // The operations of 2 and 3 end with no await. Thus, the flush of each of them waits for the step
    // that started it, which is the flush of the item before it. The result must go out in the context
    // of its own item also there. An operation with an await can end that way too, where a fast thread
    // ends it before its caller awaits it.
    [Test]
    public async Task AnItemThatEndsAtItsStartGivesItsResultInTheContextOfItsSend()
    {
        ConcurrentQueue<Exception> unhandled = [];
        ConcurrentQueue<string> results = [];
        ConcurrentQueue<string> errors = [];
        TaskCompletionSource<bool> first = new();
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

        using IListener resultsListener =
            resultsStreamSink.Listen(n => results.Enqueue($"{n} {Request.Value}"));

        using IListener errorsListener =
            errorsStreamSink.Listen(e => errors.Enqueue($"{e.Message} {Request.Value}"));

        using AsyncMapStatus<int, int> status =
            sourceStreamSink.MapAsync(
                results: resultsStreamSink,
                errors: errorsStreamSink,
                handleException: unhandled.Enqueue,
                operation: (n, factory, _) =>
                    n switch
                    {
                        1 => AndThen(source: first, result: factory.FromValue(n)),
                        3 => throw new InvalidOperationException("3"),
                        _ => Task.FromResult(factory.FromValue(n))
                    },
                strategy: AsyncConcurrencyStrategy.Queue());

        await SendInARequest(streamSink: sourceStreamSink, value: 1);
        await SendInARequest(streamSink: sourceStreamSink, value: 2);
        await SendInARequest(streamSink: sourceStreamSink, value: 3);
        await SendInARequest(streamSink: sourceStreamSink, value: 4);

        Request.Value = "the test";

        // Each end and each start after this runs on this thread, before this returns.
        first.SetResult(true);

        await Assert.That(Request.Value).IsEqualTo("the test");

        await Assert.That(results)
            .IsEquivalentTo(
                expected: ["1 request 1", "2 request 2", "4 request 4"],
                ordering: CollectionOrdering.Matching);

        await Assert.That(errors).IsEquivalentTo(["3 request 3"]);
        await Assert.That(unhandled).IsEmpty();
    }

    // The operation ends in a transaction of the test. Its result cannot go out there, thus the flush
    // runs after the release of that transaction, on the thread and in the context of the test.
    [Test]
    public async Task AnItemThatEndsInATransactionGivesItsResultInTheContextOfItsSend()
    {
        ConcurrentQueue<Exception> unhandled = [];
        ConcurrentQueue<string> results = [];
        TaskCompletionSource<bool> first = new();
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();

        using IListener resultsListener =
            resultsStreamSink.Listen(n => results.Enqueue($"{n} {Request.Value}"));

        using AsyncMapStatus<int, int> status =
            sourceStreamSink.MapAsync(
                results: resultsStreamSink,
                errors: Stream.CreateSink<Exception>(),
                handleException: unhandled.Enqueue,
                operation: (n, factory, _) => AndThen(source: first, result: factory.FromValue(n)),
                strategy: AsyncConcurrencyStrategy.Parallel());

        await SendInARequest(streamSink: sourceStreamSink, value: 1);

        Request.Value = "the test";

        Transaction.RunVoid(() => first.SetResult(true));

        await Assert.That(results).IsEquivalentTo(["1 request 1"]);
        await Assert.That(Request.Value).IsEqualTo("the test");
        await Assert.That(unhandled).IsEmpty();
    }

    // A value that a transaction sends comes to the pipeline after the body of that transaction. An
    // async method puts the context of its caller back when it returns. Thus, where the method sends
    // in a transaction, the operation gets the context of the transaction and not of the method.
    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task AValueFromATransactionGetsTheContextOfTheEndOfThatTransaction(bool inATransaction, bool execute)
    {
        ConcurrentQueue<Exception> unhandled = [];
        ConcurrentQueue<string> seen = [];
        TaskCompletionSource<bool> first = new();
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();

        using AsyncMapStatus<int, int> status =
            sourceStreamSink.MapAsync(
                results: Stream.CreateSink<int>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: unhandled.Enqueue,
                operation: (n, factory, _) =>
                {
                    seen.Enqueue($"{n} {Request.Value}");

                    return n == 1
                        ? AndThen(source: first, result: factory.FromValue(n))
                        : Task.FromResult(factory.FromValue(n));
                },
                strategy: AsyncConcurrencyStrategy.Queue());

        await SendInARequest(streamSink: sourceStreamSink, value: 1);

        await Task.Run(() =>
        {
            Request.Value = "the caller";

#pragma warning disable SF2004 // This test gives an async method to a transaction on purpose. The method sends before its await.
            return inATransaction ? Transaction.Run(SendInAMethod) : SendInAMethod();
#pragma warning restore SF2004
        });

        // The end of 1 and the start of 2 run on this thread.
        first.SetResult(true);

        await Assert.That(seen)
            .IsEquivalentTo(
                expected: ["1 request 1", inATransaction ? "2 the caller" : "2 the method"],
                ordering: CollectionOrdering.Matching);

        await Assert.That(unhandled).IsEmpty();

        return;

        async Task SendInAMethod()
        {
            Request.Value = "the method";

            if (execute)
            {
                _ = status.Execute(2);
            }
            else
            {
                sourceStreamSink.Send(2);
            }

            await Task.CompletedTask;
        }
    }

    // A context that .NET Framework captures holds the SynchronizationContext of the sender. The
    // operation of an item that waited starts on a different thread, thus it must not get it.
    [Test]
    public async Task AnItemThatWaitedDoesNotGetTheSynchronizationContextOfItsSend()
    {
        ConcurrentQueue<Exception> unhandled = [];
        TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        TaskCompletionSource<(string? Request, SynchronizationContext? Synchronization)> second =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();

        using AsyncMapStatus<int, int> status =
            sourceStreamSink.MapAsync(
                results: Stream.CreateSink<int>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: unhandled.Enqueue,
                operation: async (n, factory, _) =>
                {
                    if (n == 1)
                    {
                        await release.Task.ConfigureAwait(false);
                    }
                    else
                    {
                        second.SetResult((Request: Request.Value, Synchronization: SynchronizationContext.Current));
                    }

                    return factory.FromValue(n);
                },
                strategy: AsyncConcurrencyStrategy.Queue());

        await SendInARequest(streamSink: sourceStreamSink, value: 1);

        await Task.Run(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());

            try
            {
                Request.Value = "request 2";
                sourceStreamSink.Send(2);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(null);
            }
        });

        release.SetResult(true);

        await Assert.That(await EndsInTime(second.Task)).IsTrue();

        (string? request, SynchronizationContext? synchronization) = await second.Task;

        await Assert.That(request).IsEqualTo("request 2");
        await Assert.That(synchronization).IsNull();
        await Assert.That(unhandled).IsEmpty();
    }

    // Sends in a context of its own, as a server does for a request.
    private static Task SendInARequest(StreamSink<int> streamSink, int value) =>
        Task.Run(() =>
        {
            Request.Value = $"request {value}";
            streamSink.Send(value);
        });

    // True when the task ends before the wait of a test runs out.
    private static async Task<bool> EndsInTime(Task task)
    {
        // The delay ends when the task comes first, thus no timer of it stays after the test.
        using CancellationTokenSource waitCancellation = new();

        Task first =
            await Task.WhenAny(
                tasks: [task, Task.Delay(delay: Wait, cancellationToken: waitCancellation.Token)]);

        // ReSharper disable once MethodHasAsyncOverload - CancelAsync arrived in .NET 8, and this compiles for net472.
        waitCancellation.Cancel();

        return first == task;
    }

    // Ends with the result after the source ends, on the thread that ends the source.
    private static async Task<MapAsyncResult<int>> AndThen(
        TaskCompletionSource<bool> source,
        MapAsyncResult<int> result)
    {
        await source.Task.ConfigureAwait(false);

        return result;
    }
}
