using System;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

#pragma warning disable CS0618 // These tests read the previous names on purpose.

namespace SodaFlow.Async.Tests;

// IsRunning and Items are the names before 6.2.0. Each one forwards to the name with the suffix of
// its type. Each test fails when the old name gives a cell of its own, such as one from a Map of
// the new cell.
public sealed class StatusPropertyNameTests
{
    [Test]
    public async Task IsRunningOfAMapStatusIsTheCellOfIsRunningCell()
    {
        using AsyncMapStatus status = MapStatus();

        await Assert.That(ReferenceEquals(objA: status.IsRunning, objB: status.IsRunningCell)).IsTrue();
    }

    [Test]
    public async Task ItemsOfAMapStatusIsTheCellOfItemsCell()
    {
        using AsyncMapStatus<int> status = MapStatus();

        await Assert.That(ReferenceEquals(objA: status.Items, objB: status.ItemsCell)).IsTrue();
    }

    [Test]
    public async Task IsRunningOfAListenStatusIsTheCellOfIsRunningCell()
    {
        using AsyncListenStatus status = ListenStatus();

        await Assert.That(ReferenceEquals(objA: status.IsRunning, objB: status.IsRunningCell)).IsTrue();
    }

    [Test]
    public async Task ItemsOfAListenStatusIsTheCellOfItemsCell()
    {
        using AsyncListenStatus<int> status = ListenStatus();

        await Assert.That(ReferenceEquals(objA: status.Items, objB: status.ItemsCell)).IsTrue();
    }

    // The status of a map of a stream that never fires. Thus, the operation never runs.
    private static AsyncMapStatus<int, int> MapStatus() =>
        Stream.Never<int>()
            .MapAsyncImpl(
                results: Stream.CreateSink<int>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: static (value, resultFactory, _) => Task.FromResult(resultFactory.FromValue(value)),
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

    // The status of a ListenAsync pipeline on a stream that never fires. Thus, the handler never runs.
    private static AsyncListenStatus<int> ListenStatus() =>
        Stream.Never<int>()
            .ListenAsyncImpl(
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                handler: static (_, _) => Task.CompletedTask,
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v,
                cancelAllStream: null,
                cancelMatchingStream: null,
                cancelOnDispose: true,
                cancelMatchingComparer: null);
}
