using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading.Tasks;
using SodaFlow.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

// Each public member of the package SodaFlow.Collections.Core throws ArgumentNullException at the
// call for a null reference argument. See NullArguments for the check.
public sealed class NullArgumentTests
{
    [Test]
    public async Task EachPublicMemberThrowsArgumentNullExceptionForANullArgument()
    {
        // The Create overloads of ReactiveCollection need an identity that holds its own key.
        (int count, List<string> failures) =
            NullArguments.Check(
                package: typeof(KeyOrder<,,>).Assembly,
                valueFactory: Value,
                typeArguments: [typeof(SelfKeyedItemIdentity)]);

        await Assert.That(count).IsGreaterThan(0);
        await Assert.That(string.Join(separator: "\n", values: failures)).IsEmpty();
    }

    // Before, the call kept the null and did not throw.
    [Test]
    public async Task ByWithANullSelectorThrowsAtTheCall()
    {
        ArgumentNullException? e =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(static () => KeyOrder<int, ItemIdentity, ItemState>.By<int>(selector: null!))
                .ThrowsExactly<ArgumentNullException>();

        await Assert.That(e?.ParamName).IsEqualTo("selector");
    }

    // The values of the types of this package, which the check cannot make itself.
    private static object? Value(Type type)
    {
        if (!type.IsGenericType)
        {
            return null;
        }

        Type definition = type.GetGenericTypeDefinition();
        Type[] arguments = type.GetGenericArguments();

        if (definition == typeof(ReactiveCollection<,,>))
        {
            // An empty collection with no edits. Its key selector never runs.
            Type key = arguments[0];
            Type identity = arguments[1];
            Type keySelector = typeof(Func<,>).MakeGenericType(identity, key);
            Type item = typeof(Item<,>).MakeGenericType(identity, arguments[2]);
            Type edit = typeof(Stream<>).MakeGenericType(typeof(CollectionEdit<,,>).MakeGenericType(arguments));

            MethodInfo? create =
                type.GetMethod(name: "Create", types: [keySelector, typeof(IEnumerable<>).MakeGenericType(item), edit.MakeArrayType()]);

            return create?.Invoke(
                obj: null,
                parameters:
                [
                    Expression.Lambda(delegateType: keySelector, body: Expression.Default(key), Expression.Parameter(identity)).Compile(),
                    Array.CreateInstance(elementType: item, length: 0),
                    Array.CreateInstance(elementType: edit, length: 0)
                ]);
        }

        if (definition == typeof(CollectionGroups<,,,>))
        {
            // The groups of an empty collection. The function of the groups never runs.
            Type[] parts = [arguments[1], arguments[2], arguments[3]];
            Type selector = typeof(Func<,,>).MakeGenericType(arguments[2], arguments[3], arguments[0]);

            return Activator.CreateInstance(
                type: type,
                bindingAttr: BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null,
                args:
                [
                    Value(typeof(ReactiveCollection<,,>).MakeGenericType(parts)),
                    Expression.Lambda(
                            delegateType: selector,
                            body: Expression.Default(arguments[0]),
                            Expression.Parameter(arguments[2]),
                            Expression.Parameter(arguments[3]))
                        .Compile(),
                    typeof(EqualityComparer<>).MakeGenericType(arguments[0]).GetProperty("Default")?.GetValue(null)
                ],
                culture: null);
        }

        if (definition == typeof(KeyOrder<,,>))
        {
            return type.GetMethod("ByArrival")?.Invoke(obj: null, parameters: []);
        }

        if (definition == typeof(CollectionEdit<,,>))
        {
            return type.GetProperty("Empty")?.GetValue(null);
        }

        return definition == typeof(IReadOnlyDictionary<,>)
            ? Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(arguments))
            : null;
    }
}
