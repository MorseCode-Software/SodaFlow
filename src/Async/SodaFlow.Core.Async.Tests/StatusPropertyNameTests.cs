using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

#pragma warning disable CS0618 // These tests read the previous names on purpose.

namespace SodaFlow.Async.Tests;

// IsRunning and Items are the names before 6.2.0. Items forwards to ItemsCell. Its tests fail when it
// gives a cell of its own, such as one from a Map of the new cell. IsRunning is a different cell from
// IsRunningCell, with the same value. IsRunningCell updates only when that value changes. IsRunning
// updates at each change of the queue, as in 6.1.
public sealed class StatusPropertyNameTests
{
    [Test]
    public async Task OnlyIsRunningCellOfAMapStatusIsCalm()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        ControlledOperation<int, int> operation = new();

        using AsyncMapStatus<int, int> status =
            MapStatus(sourceStream: sourceStreamSink, operation: operation.Operation);

        await AssertOnlyTheNewNameIsCalm(
            sourceStreamSink: sourceStreamSink,
            isRunningCell: status.IsRunningCell,
            isRunning: status.IsRunning,
            release: value => operation.Release(input: value, result: value),
            itemsCell: status.ItemsCell);

        await Assert.That(status.IsRunningCell).IsSameReferenceAs(status.IsRunningCell);
    }

    [Test]
    public async Task ItemsOfAMapStatusIsTheCellOfItemsCell()
    {
        using AsyncMapStatus<int> status = MapStatus(sourceStream: Stream.Never<int>(), operation: Unused);

        await Assert.That(ReferenceEquals(objA: status.Items, objB: status.ItemsCell)).IsTrue();
    }

    [Test]
    public async Task OnlyIsRunningCellOfAListenStatusIsCalm()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        ConcurrentDictionary<int, TaskCompletionSource<int>> gates = new();

        using AsyncListenStatus<int> status =
            ListenStatus(sourceStream: sourceStreamSink, handler: (value, _) => GateFor(value).Task);

        await AssertOnlyTheNewNameIsCalm(
            sourceStreamSink: sourceStreamSink,
            isRunningCell: status.IsRunningCell,
            isRunning: status.IsRunning,
            release: value => GateFor(value).SetResult(value),
            itemsCell: status.ItemsCell);

        return;

        TaskCompletionSource<int> GateFor(int value) =>
            gates.GetOrAdd(key: value, valueFactory: static _ => new TaskCompletionSource<int>());
    }

    // The status makes the calm cell at the first read, and that read can be in a transaction that fails.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task IsRunningCellWorksAfterAFirstReadInATransaction(bool fails)
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        ControlledOperation<int, int> operation = new();

        using AsyncMapStatus<int, int> status =
            MapStatus(sourceStream: sourceStreamSink, operation: operation.Operation);

        sourceStreamSink.Send(1);

        try
        {
            TransactionInternal.RunVoidImpl(() =>
            {
                status.IsRunningCell.Sample();

                if (fails)
                {
                    throw new InvalidOperationException("The test fails this transaction.");
                }
            });
        }
        catch (InvalidOperationException) when (fails)
        {
        }

        await Assert.That(status.IsRunningCell.Sample()).IsTrue();

        List<bool> running = [];
        using IListener listener = status.IsRunningCell.Listen(running.Add);
        operation.Release(input: 1, result: 1);
        TestUtil.WaitUntil(() => status.ItemsCell.Sample().Count == 0);
        sourceStreamSink.Send(2);

        await Assert.That(running)
            .IsEquivalentTo(expected: [true, false, true], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ItemsOfAListenStatusIsTheCellOfItemsCell()
    {
        using AsyncListenStatus<int> status =
            ListenStatus(sourceStream: Stream.Never<int>(), handler: static (_, _) => Task.CompletedTask);

        await Assert.That(ReferenceEquals(objA: status.Items, objB: status.ItemsCell)).IsTrue();
    }

    // Three values run together, and then end. The queue changes six times, and the value two times.
    private static async Task AssertOnlyTheNewNameIsCalm(
        StreamSink<int> sourceStreamSink,
        Cell<bool> isRunningCell,
        Cell<bool> isRunning,
        Action<int> release,
        Cell<AsyncItemsSnapshot<int>> itemsCell)
    {
        List<bool> calm = [];
        List<bool> each = [];
        using IListener calmListener = isRunningCell.Listen(calm.Add);
        using IListener eachListener = isRunning.Listen(each.Add);

        for (int i = 0; i < 3; i++)
        {
            sourceStreamSink.Send(i);
        }

        for (int i = 0; i < 3; i++)
        {
            release(i);
        }

        TestUtil.WaitUntil(() => itemsCell.Sample().Count == 0);

        await Assert.That(calm).IsEquivalentTo(expected: [false, true, false], ordering: CollectionOrdering.Matching);

        await Assert.That(each)
            .IsEquivalentTo(
                expected: [false, true, true, true, true, true, false],
                ordering: CollectionOrdering.Matching);
    }

    private static Task<MapAsyncResult<int>> Unused(int value, ResultFactory<int> factory, CancellationToken token) =>
        throw new InvalidOperationException("The stream never fires, thus the operation never runs.");

    private static AsyncMapStatus<int, int> MapStatus(
        Stream<int> sourceStream,
        MapAsyncOperation<int, int> operation) =>
        sourceStream.MapAsyncImpl(
            results: Stream.CreateSink<int>(),
            errors: Stream.CreateSink<Exception>(),
            handleException: TestUtil.Unexpected,
            createDeliveryException: TestDeliveryException.Create,
            createEndNotRecordedException: TestEndNotRecordedException.Create,
            operation: operation,
            strategy: AsyncConcurrencyStrategyFactory.Parallel(0),
            inputConverter: static v => v);

    private static AsyncListenStatus<int> ListenStatus(
        Stream<int> sourceStream,
        Func<int, CancellationToken, Task> handler) =>
        sourceStream.ListenAsyncImpl(
            handleException: TestUtil.Unexpected,
            createDeliveryException: TestDeliveryException.Create,
            createEndNotRecordedException: TestEndNotRecordedException.Create,
            handler: handler,
            strategy: AsyncConcurrencyStrategyFactory.Parallel(0),
            inputConverter: static v => v,
            cancelAllStream: null,
            cancelMatchingStream: null,
            cancelOnDispose: true,
            cancelMatchingComparer: null);
}
