using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using SodaFlow.Async.Testing;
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

        if (definition == typeof(AsyncQueuedItem<>))
        {
            return Make(name: nameof(Item), arguments: arguments);
        }

        if (definition == typeof(AsyncConcurrencyStrategy<,>))
        {
            return Make(name: nameof(Strategy), arguments: arguments);
        }

        if (definition == typeof(AsyncListenStatus<>))
        {
            return Make(name: nameof(ListenStatus), arguments: arguments);
        }

        if (definition == typeof(AsyncPipeline<,>))
        {
            return Make(name: nameof(Pipeline), arguments: arguments);
        }

        return definition == typeof(AsyncMapStatus<,>) ? Make(name: nameof(Status), arguments: arguments) : null;
    }

    private static object? Make(string name, Type[] arguments) =>
        typeof(NullArgumentTests)
            .GetMethod(name: name, bindingAttr: BindingFlags.NonPublic | BindingFlags.Static)
            ?.MakeGenericMethod(arguments)
            .Invoke(obj: null, parameters: []);

    private static ResultFactory<TResult> Factory<TResult>() => ResultFactory<TResult>.Instance;

    private static AsyncQueuedItem<TInput> Item<TInput>()
        where TInput : new() =>
        AsyncStrategyTesting.CreateItem(new TInput());

    private static AsyncConcurrencyStrategy<TInput, TState> Strategy<TInput, TState>() =>
        new UnusedStrategy<TInput, TState>();

    // A pipeline that gives streams, on a stream that never fires. Thus, the operation never runs.
    private static AsyncPipeline<TInput, TResult> Pipeline<TInput, TResult>() =>
        Stream.Never<TInput>()
            .MapAsyncToStreamsImpl(
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                // ReSharper disable once NullableWarningSuppressionIsUsed - The operation never runs.
                operation: static (_, _) => Task.FromResult<TResult>(default!),
                strategy: AsyncConcurrencyStrategyFactory.Queue<TInput>(),
                inputConverter: static v => v,
                cancelAllStream: null,
                cancelWhereStream: null,
                cancelOnDispose: true);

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

    // The status of a ListenAsync pipeline on a stream that never fires. Thus, the handler never runs.
    private static AsyncListenStatus<TInput> ListenStatus<TInput>() =>
        Stream.Never<TInput>()
            .ListenAsyncImpl(
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                handler: static (_, _) => Task.CompletedTask,
                strategy: AsyncConcurrencyStrategyFactory.Queue<TInput>(),
                inputConverter: static v => v,
                cancelAllStream: null,
                cancelMatchingStream: null,
                cancelOnDispose: true,
                cancelMatchingComparer: null);

    // A strategy for the calls of AsyncStrategyTesting. Each call that the check makes has a null
    // argument, thus it must throw before it calls the strategy. A call that gets here throws a
    // different exception, and the check then shows that call.
    private sealed class UnusedStrategy<TInput, TState> : AsyncConcurrencyStrategy<TInput, TState>
    {
        protected override TState CreateState() => throw NotCalled();

        protected internal override AsyncStrategyStep<TInput, TState> Admit(
            TState state,
            AsyncQueuedItem<TInput> incoming,
            IReadOnlyList<AsyncTrackedItem<TInput>> tracked) =>
            throw NotCalled();

        protected internal override AsyncStrategyResult<TInput, TState> OnCompleted(
            TState state,
            AsyncQueuedItem<TInput> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<TInput>> tracked) =>
            throw NotCalled();

        protected internal override AsyncStrategyStep<TInput, TState> OnCanceled(
            TState state,
            IReadOnlyList<AsyncQueuedItem<TInput>> canceled,
            IReadOnlyList<AsyncTrackedItem<TInput>> tracked) =>
            throw NotCalled();

        private static InvalidOperationException NotCalled() =>
            new("The check gives a null argument, thus the strategy must not get the call.");
    }
}
