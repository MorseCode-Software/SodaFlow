using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

public sealed class AsyncItemsSnapshotTests
{
    [Test]
    public async Task AForeachOnASnapshotGivesTheItemsInSequence()
    {
        StreamSink<int> source = Stream.CreateSink<int>();
        ControlledOperation<int, int> operation = new();

        AsyncMapStatus<int> status = Map(source: source, operation: operation, strategy: AsyncConcurrencyStrategyFactory.Queue<int>());

        await Assert.That(Values(status.Items.Sample())).IsEmpty();

        source.Send(1);
        source.Send(2);
        source.Send(3);

        AsyncItemsSnapshot<int> snapshot = status.Items.Sample();

        // The second foreach reads the array that the first foreach built.
        await Assert.That(Values(snapshot)).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
        await Assert.That(Values(snapshot)).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);

        List<AsyncItemStatus> statuses = [];

        foreach (AsyncItem<int> item in snapshot)
        {
            statuses.Add(item.Status);
        }

        await Assert.That(statuses)
            .IsEquivalentTo(
                expected: [AsyncItemStatus.Running, AsyncItemStatus.Queued, AsyncItemStatus.Queued],
                ordering: CollectionOrdering.Matching);

        await ReleaseAndDispose(status: status, operation: operation, inputs: [1, 2, 3]);
    }

#if NET
    [Test]
    public async Task AForeachOnASnapshotAllocatesNothingAfterTheFirstRead()
    {
        const int count = 1000;
        StreamSink<int> source = Stream.CreateSink<int>();
        ControlledOperation<int, int> operation = new();

        AsyncMapStatus<int> status =
            Map(source: source, operation: operation, strategy: AsyncConcurrencyStrategyFactory.Parallel(0));

        int[] inputs = [.. Enumerable.Range(start: 1, count: count)];

        foreach (int input in inputs)
        {
            source.Send(input);
        }

        AsyncItemsSnapshot<int> snapshot = status.Items.Sample();

        // The first read builds the array of items, and compiles the loop.
        long sum = Sum(snapshot);

        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 10; i++)
        {
            sum += Sum(snapshot);
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(sum).IsEqualTo(11L * count * (count + 1) / 2);
        await Assert.That(bytes).IsEqualTo(0);

        await ReleaseAndDispose(status: status, operation: operation, inputs: inputs);
    }
#endif

    /// <summary>
    ///     The public surface of SodaFlow.Core.Async names no type of
    ///     System.Collections.Immutable. Thus, the package does not need that
    ///     package, and a snapshot can change how it keeps its items.
    /// </summary>
    [Test]
    public async Task NoPublicMemberOfTheAsyncCoreUsesATypeOfSystemCollectionsImmutable()
    {
        const BindingFlags members =
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        List<string> uses = [];

        foreach (Type type in typeof(AsyncItemsSnapshot<>).Assembly.GetExportedTypes())
        {
            foreach (MethodInfo method in type.GetMethods(members))
            {
                IEnumerable<Type> types =
                    method.GetParameters().Select(static parameter => parameter.ParameterType).Append(method.ReturnType);

                uses.AddRange(
                    types.Where(IsFromSystemCollectionsImmutable).Select(used => $"{type.Name}.{method.Name}: {used}"));
            }

            foreach (Type used in type.GetProperties(members).Select(static property => property.PropertyType)
                         .Concat(type.GetFields(members).Select(static field => field.FieldType))
                         .Concat(type.GetInterfaces())
                         .Where(IsFromSystemCollectionsImmutable))
            {
                uses.Add($"{type.Name}: {used}");
            }
        }

        await Assert.That(uses).IsEmpty();
    }

    private static bool IsFromSystemCollectionsImmutable(Type type) =>
        type.Assembly.GetName().Name == "System.Collections.Immutable"
        || type.DeclaringType is { } declaring && IsFromSystemCollectionsImmutable(declaring)
        || type.HasElementType && IsFromSystemCollectionsImmutable(type.GetElementType()!)
        || type.IsGenericType && !type.IsGenericTypeDefinition
                              && type.GetGenericArguments().Any(IsFromSystemCollectionsImmutable);

    private static AsyncMapStatus<int> Map(
        StreamSink<int> source,
        ControlledOperation<int, int> operation,
        AsyncConcurrencyStrategyBase<int> strategy) =>
        source.MapAsyncImpl(
            results: Stream.CreateSink<int>(),
            errors: Stream.CreateSink<Exception>(),
            handleException: TestUtil.Unexpected,
            createDeliveryException: TestDeliveryException.Create,
            operation: operation.Operation,
            strategy: strategy,
            inputConverter: static v => v);

    private static List<int> Values(AsyncItemsSnapshot<int> snapshot)
    {
        List<int> values = [];

        foreach (AsyncItem<int> item in snapshot)
        {
            values.Add(item.Value);
        }

        return values;
    }

#if NET
    private static long Sum(AsyncItemsSnapshot<int> snapshot)
    {
        long sum = 0;

        foreach (AsyncItem<int> item in snapshot)
        {
            sum += item.Value;
        }

        return sum;
    }
#endif

    private static async Task ReleaseAndDispose(
        AsyncMapStatus<int> status,
        ControlledOperation<int, int> operation,
        IEnumerable<int> inputs)
    {
        foreach (int input in inputs)
        {
            operation.Release(input: input, result: input);
            TestUtil.WaitUntil(() => status.Items.Sample().All(item => item.Value != input));
        }

        await Assert.That(status.Items.Sample().Count).IsEqualTo(0);

        status.Dispose();
    }
}
