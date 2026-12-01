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

    private static bool IsFromSystemCollectionsImmutable(Type type) =>
        type.Assembly.GetName().Name == "System.Collections.Immutable"
        || (type.DeclaringType is { } declaring && IsFromSystemCollectionsImmutable(declaring))
        || (type.GetElementType() is { } element && IsFromSystemCollectionsImmutable(element))
        || (type is { IsGenericType: true, IsGenericTypeDefinition: false }
            && type.GetGenericArguments().Any(IsFromSystemCollectionsImmutable));
}
