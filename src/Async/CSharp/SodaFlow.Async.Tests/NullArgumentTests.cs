using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using SodaFlow.Functional;
using SodaFlow.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

// Each public member of the C# package SodaFlow.Async throws ArgumentNullException at the call
// for a null reference argument. See NullArguments for the check.
public sealed class NullArgumentTests
{
    [Test]
    public async Task EachPublicMemberThrowsArgumentNullExceptionForANullArgument()
    {
        (int count, List<string> failures) = NullArguments.Check(package: typeof(AsyncStreamExtensions).Assembly, valueFactory: Value);

        await Assert.That(count).IsGreaterThan(0);
        await Assert.That(string.Join(separator: "\n", values: failures)).IsEmpty();
    }

    // Before, the call kept the null and did not throw.
    [Test]
    public async Task QueuePerGroupWithANullGroupFunctionThrowsAtTheCall()
    {
        ArgumentNullException? e =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(static () => AsyncConcurrencyStrategy.QueuePerGroup<int, int>(getGroup: null!))
                .ThrowsExactly<ArgumentNullException>();

        await Assert.That(e?.ParamName).IsEqualTo("getGroup");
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

#pragma warning disable CS0618 // The check covers the obsolete helper until its removal.
        if (definition == typeof(AsyncConcurrencyStrategy.QueuePerGroupHelper<>))
        {
            return typeof(NullArgumentTests)
                .GetMethod(name: nameof(Helper), bindingAttr: BindingFlags.NonPublic | BindingFlags.Static)
                ?.MakeGenericMethod(arguments)
                .Invoke(obj: null, parameters: []);
        }
#pragma warning restore CS0618 // The check covers the obsolete helper until its removal.

        if (definition == typeof(AsyncConcurrencyStrategyBase<>))
        {
            return typeof(NullArgumentTests)
                .GetMethod(name: nameof(QueuePerGroup), bindingAttr: BindingFlags.NonPublic | BindingFlags.Static)
                ?.MakeGenericMethod(arguments)
                .Invoke(obj: null, parameters: []);
        }

        if (definition == typeof(AsyncListenStatus<>))
        {
            return typeof(NullArgumentTests)
                .GetMethod(name: nameof(ListenStatus), bindingAttr: BindingFlags.NonPublic | BindingFlags.Static)
                ?.MakeGenericMethod(arguments)
                .Invoke(obj: null, parameters: []);
        }

        if (definition == typeof(AsyncValue<>))
        {
            return typeof(NullArgumentTests)
                .GetMethod(name: nameof(LoadingValue), bindingAttr: BindingFlags.NonPublic | BindingFlags.Static)
                ?.MakeGenericMethod(arguments)
                .Invoke(obj: null, parameters: []);
        }

        if (definition == typeof(AsyncPipeline<,>))
        {
            return typeof(NullArgumentTests)
                .GetMethod(name: nameof(Pipeline), bindingAttr: BindingFlags.NonPublic | BindingFlags.Static)
                ?.MakeGenericMethod(arguments)
                .Invoke(obj: null, parameters: []);
        }

        return definition == typeof(AsyncMapStatus<,>)
            ? typeof(NullArgumentTests)
                .GetMethod(name: nameof(Status), bindingAttr: BindingFlags.NonPublic | BindingFlags.Static)
                ?.MakeGenericMethod(arguments)
                .Invoke(obj: null, parameters: [])
            : null;
    }

#pragma warning disable CS0618 // The check covers the obsolete helper until its removal.
    private static AsyncConcurrencyStrategy.QueuePerGroupHelper<TInput> Helper<TInput>() =>
        AsyncConcurrencyStrategy.QueuePerGroup<TInput>();
#pragma warning restore CS0618 // The check covers the obsolete helper until its removal.

    private static AsyncConcurrencyStrategyBase<TInput> QueuePerGroup<TInput>() =>
        AsyncConcurrencyStrategy.QueuePerGroup(static (TInput _) => 0);

    // The status of a map of a stream that never fires. Thus, the operation never runs.
    private static AsyncMapStatus<TInput, TResult> Status<TInput, TResult>() =>
        Stream.Never<TInput>()
            .MapAsync(
                results: Stream.CreateSink<TResult>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: static _ => { },
                // ReSharper disable once NullableWarningSuppressionIsUsed - The operation never runs.
                operation: static (_, _, _) => Task.FromResult<MapAsyncResult<TResult>>(null!),
                strategy: AsyncConcurrencyStrategy.Parallel());

    private static AsyncValue<T> LoadingValue<T>() => AsyncValue<T>.Loading(Maybe<T>.None);

    // A pipeline that gives streams, on a stream that never fires. Thus, the operation never runs.
    private static AsyncPipeline<TInput, TResult> Pipeline<TInput, TResult>() =>
        Stream.Never<TInput>()
            .MapAsync(
                handleException: static _ => { },
                // ReSharper disable once NullableWarningSuppressionIsUsed - The operation never runs.
                operation: static (_, _) => Task.FromResult<TResult>(default!),
                strategy: AsyncConcurrencyStrategy.Parallel());

    // The status of a ListenAsync pipeline on a stream that never fires. Thus, the handler never runs.
    private static AsyncListenStatus<TInput> ListenStatus<TInput>() =>
        Stream.Never<TInput>()
            .ListenAsync(
                handleException: static _ => { },
                handler: static (_, _) => Task.CompletedTask,
                strategy: AsyncConcurrencyStrategy.Parallel());
}
