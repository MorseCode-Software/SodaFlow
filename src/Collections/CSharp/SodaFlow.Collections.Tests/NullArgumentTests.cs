using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading.Tasks;
using SodaFlow.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

// Each public member of the C# package SodaFlow.Collections throws ArgumentNullException at
// the call for a null reference argument. See NullArguments for the check.
public sealed class NullArgumentTests
{
    [Test]
    public async Task EachPublicMemberThrowsArgumentNullExceptionForANullArgument()
    {
        (int count, List<string> failures) = NullArguments.Check(package: typeof(CollectionViewExtensionMethods).Assembly, valueFactory: Value);

        await Assert.That(count).IsGreaterThan(0);
        await Assert.That(string.Join(separator: "\n", values: failures)).IsEmpty();
    }

    // Before, the call did not throw ArgumentNullException.
    [Test]
    public async Task FilterWithANullPredicateThrowsAtTheCall()
    {
        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: [TestUtil.Item(number: 1, name: "a", score: 1)]);

        ArgumentNullException? e =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(() => collection.Filter(predicate: null!))
                .ThrowsExactly<ArgumentNullException>();

        await Assert.That(e?.ParamName).IsEqualTo("predicate");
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

        if (definition == typeof(MultipleSelection<>))
        {
            // A selection in an empty collection of the keys, with no requests.
            return typeof(CollectionSelectionExtensionMethods).GetMethod("CreateMultipleSelection")
                ?.MakeGenericMethod(arguments[0], typeof(object), typeof(object))
                .Invoke(
                    obj: null,
                    parameters:
                    [
                        Value(typeof(ReactiveCollection<,,>).MakeGenericType(arguments[0], typeof(object), typeof(object))),
                        Array.CreateInstance(elementType: arguments[0], length: 0),
                        Array.CreateInstance(
                            elementType: typeof(Stream<>).MakeGenericType(typeof(SelectionEdit<>).MakeGenericType(arguments)),
                            length: 0)
                    ]);
        }

        if (definition == typeof(CollectionGroups<,,,>))
        {
            // The groups of an empty collection. The function of the groups never runs.
            Type group = arguments[0];
            Type identity = arguments[2];
            Type state = arguments[3];
            Type groupSelector = typeof(Func<,,>).MakeGenericType(identity, state, group);

            MethodInfo groupBy =
                typeof(CollectionGroupExtensionMethods).GetMethods()
                    .Single(static method => method.Name == "GroupBy" && method.GetParameters().Length == 2);

            return groupBy.MakeGenericMethod(arguments[1], identity, state, group)
                .Invoke(
                    obj: null,
                    parameters:
                    [
                        Value(typeof(ReactiveCollection<,,>).MakeGenericType(arguments[1], identity, state)),
                        Expression.Lambda(
                                delegateType: groupSelector,
                                body: Expression.Default(group),
                                Expression.Parameter(identity),
                                Expression.Parameter(state))
                            .Compile()
                    ]);
        }

        return definition == typeof(KeyOrder<,,>) ? type.GetMethod("ByArrival")?.Invoke(obj: null, parameters: []) : null;
    }
}
