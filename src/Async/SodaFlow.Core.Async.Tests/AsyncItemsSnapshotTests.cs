using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

/// <summary>
///     The public surface of SodaFlow.Core.Async names no type of
///     System.Collections.Immutable. Thus, the package does not need that
///     package, and a snapshot can change how it keeps its items.
/// </summary>
/// <remarks>
///     The sequence of the items and the allocation of a foreach on a snapshot
///     have their tests in <see cref="MapAsyncImplTests" />.
/// </remarks>
public sealed class AsyncItemsSnapshotTests
{
    [Test]
    public async Task NoPublicMemberOfTheAsyncCoreUsesATypeOfSystemCollectionsImmutable()
    {
        const BindingFlags members =
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        IEnumerable<string> fromMethods =
            from type in typeof(AsyncItemsSnapshot<>).Assembly.GetExportedTypes()
            from method in type.GetMethods(members)
            from used in method.GetParameters().Select(static parameter => parameter.ParameterType).Append(method.ReturnType)
            where IsFromSystemCollectionsImmutable(used)
            select $"{type.Name}.{method.Name}: {used}";

        IEnumerable<string> fromTypes =
            from type in typeof(AsyncItemsSnapshot<>).Assembly.GetExportedTypes()
            from used in type.GetProperties(members)
                .Select(static property => property.PropertyType)
                .Concat(type.GetFields(members).Select(static field => field.FieldType))
                .Concat(type.GetInterfaces())
            where IsFromSystemCollectionsImmutable(used)
            select $"{type.Name}: {used}";

        await Assert.That(fromMethods.Concat(fromTypes)).IsEmpty();
    }

    // A debugger shows ToString. The text gives the items and their status, and not the name of
    // the internal type of the snapshot.
    [Test]
    public async Task ToStringGivesTheCountAndEachItemWithItsStatus()
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        ControlledOperation<string, string> operation = new();

        AsyncMapStatus<string> status =
            sourceStreamSink.MapAsyncImpl(
                resultsStreamSink: Stream.CreateSink<string>(),
                errorsStreamSink: Stream.CreateSink<Exception>(),
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: operation.Operation,
                strategy: AsyncConcurrencyStrategyFactory.Queue<string>(),
                inputConverter: static v => v);

        await Assert.That(status.ItemsCell.Sample().ToString()).IsEqualTo("Count = 0");

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("b");

        await Assert.That(status.ItemsCell.Sample().ToString()).IsEqualTo("Count = 2: a (Running), b (Queued)");

        status.Dispose();
    }

    // A long queue gives the first 20 items, and then "...".
    [Test]
    public async Task ToStringOfALongQueueGivesTheFirstItemsOnly()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        ControlledOperation<int, int> operation = new();

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                resultsStreamSink: Stream.CreateSink<int>(),
                errorsStreamSink: Stream.CreateSink<Exception>(),
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: operation.Operation,
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        for (int i = 0; i < 25; i++)
        {
            sourceStreamSink.Send(i);
        }

        string expected =
            "Count = 25: 0 (Running), "
            + string.Join(separator: ", ", values: Enumerable.Range(start: 1, count: 19).Select(static i => $"{i} (Queued)"))
            + ", ...";

        await Assert.That(status.ItemsCell.Sample().ToString()).IsEqualTo(expected);

        status.Dispose();
    }

    private static bool IsFromSystemCollectionsImmutable(Type type) =>
        type.Assembly.GetName().Name == "System.Collections.Immutable"
        || (type.DeclaringType is { } declaring && IsFromSystemCollectionsImmutable(declaring))
        || (type.GetElementType() is { } element && IsFromSystemCollectionsImmutable(element))
        || (type is { IsGenericType: true, IsGenericTypeDefinition: false }
            && type.GetGenericArguments().Any(IsFromSystemCollectionsImmutable));
}
