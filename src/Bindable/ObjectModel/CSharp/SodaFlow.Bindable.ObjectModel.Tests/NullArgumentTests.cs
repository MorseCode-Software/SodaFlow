using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using SodaFlow.Collections;
using SodaFlow.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

// Each public member of the C# package SodaFlow.Bindable.ObjectModel throws
// ArgumentNullException at the call for a null reference argument. See NullArguments for the check.
public sealed class NullArgumentTests
{
    [Test]
    public async Task EachPublicMemberThrowsArgumentNullExceptionForANullArgument()
    {
        (int count, List<string> failures) = NullArguments.Check(package: typeof(BindableFactory).Assembly, valueFactory: Value);

        await Assert.That(count).IsGreaterThan(0);
        await Assert.That(string.Join(separator: "\n", values: failures)).IsEmpty();
    }

    // Before, this threw ArgumentException with no parameter name.
    [Test]
    public async Task CreateTwoWayWithANullSinkNamesTheSink()
    {
        BindableFactory factory = new(BindingScheduler.Immediate);

        ArgumentNullException? e =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(() => factory.CreateTwoWay<int>(sink: null!)).ThrowsExactly<ArgumentNullException>();

        await Assert.That(e?.ParamName).IsEqualTo("sink");
    }

    private static MultipleSelection<T> EmptySelection<T>()
        where T : notnull =>
        ReactiveCollection<T, T, int>.Create(keySelector: static key => key, initialItems: [])
            .CreateMultipleSelection(initialSelection: []);

    // The values of the types of this package, which the check cannot make itself.
    private static object? Value(Type type)
    {
        if (type == typeof(IBindingScheduler))
        {
            return BindingScheduler.Immediate;
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(MultipleSelection<>))
        {
            return typeof(NullArgumentTests)
                .GetMethod(name: nameof(EmptySelection), bindingAttr: BindingFlags.NonPublic | BindingFlags.Static)
                ?.MakeGenericMethod(type.GetGenericArguments())
                .Invoke(obj: null, parameters: []);
        }

        return type == typeof(BindableFactory) ? new BindableFactory(BindingScheduler.Immediate) : null;
    }
}
