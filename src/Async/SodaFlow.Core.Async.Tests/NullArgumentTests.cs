using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using SodaFlow.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

// Each public member of the package SodaFlow.Async.Core throws ArgumentNullException at the call
// for a null reference argument. See NullArguments for the check.
public sealed class NullArgumentTests
{
    [Test]
    public async Task EachPublicMemberThrowsArgumentNullExceptionForANullArgument()
    {
        (int count, List<string> failures) = NullArguments.Check(package: typeof(AsyncCompletion).Assembly, valueFactory: Value);

        await Assert.That(count).IsGreaterThan(0);
        await Assert.That(string.Join(separator: "\n", values: failures)).IsEmpty();
    }

    // Before, the call kept the null and did not throw.
    [Test]
    public async Task FailedWithANullErrorThrowsAtTheCall()
    {
        ArgumentNullException? e =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(static () => AsyncCompletion.Failed(error: null!))
                .ThrowsExactly<ArgumentNullException>();

        await Assert.That(e?.ParamName).IsEqualTo("error");
    }

    // The values of the types of this package, which the check cannot make itself.
    private static object? Value(Type type)
    {
        if (type == typeof(AsyncCompletion))
        {
            return AsyncCompletion.Succeeded();
        }

        if (!type.IsGenericType)
        {
            return null;
        }

        Type definition = type.GetGenericTypeDefinition();
        Type[] arguments = type.GetGenericArguments();

        if (definition == typeof(ResultFactory<>))
        {
            return Make(name: nameof(Factory), arguments: arguments);
        }

        return definition == typeof(AsyncMapStatus<,>) ? Make(name: nameof(Status), arguments: arguments) : null;
    }

    private static object? Make(string name, Type[] arguments) =>
        typeof(NullArgumentTests)
            .GetMethod(name: name, bindingAttr: BindingFlags.NonPublic | BindingFlags.Static)
            ?.MakeGenericMethod(arguments)
            .Invoke(obj: null, parameters: []);

    private static ResultFactory<TResult> Factory<TResult>() => ResultFactory<TResult>.Instance;

    // The status of a map of a stream that never fires. Thus, the operation never runs.
    private static AsyncMapStatus<TInput, TResult> Status<TInput, TResult>() =>
        Stream.Never<TInput>()
            .MapAsyncImpl(
                results: Stream.CreateSink<TResult>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                // ReSharper disable once NullableWarningSuppressionIsUsed - The operation never runs.
                operation: static (_, _, _) => Task.FromResult<MapAsyncResult<TResult>>(null!),
                strategy: AsyncConcurrencyStrategyFactory.Queue<TInput>(),
                inputConverter: static v => v);
}
