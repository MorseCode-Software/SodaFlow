using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

/// <summary>
///     Covers the core overload that the published SodaFlow.Async and
///     SodaFlow.FSharp.Async 6.1 call. These wrappers accept each 6.x core. Thus, a
///     6.x core must keep the overload with its signature.
/// </summary>
#pragma warning disable CS0618 // The test calls the obsolete overload that the published wrappers call.
public sealed class PublishedWrapperOverloadTests
{
    [Test]
    public async Task ExecuteIfSomeWithNoTokenRunsTheHandlerForAValueAndTellsIfThereWasOne()
    {
        List<int> handled = [];
        InvalidOperationException failure = new("The test fails this value.");

        using AsyncListenStatus<int> status =
            Stream.Never<int>()
                .ListenAsyncImpl(
                    handleException: static _ => { },
                    createDeliveryException: TestDeliveryException.Create,
                    createEndNotRecordedException: TestEndNotRecordedException.Create,
                    handler: (value, _) =>
                    {
                        handled.Add(value);

                        return value < 0 ? Task.FromException(failure) : Task.CompletedTask;
                    },
                    strategy: AsyncConcurrencyStrategyFactory.Parallel(0),
                    inputConverter: static v => v,
                    cancelAllStream: null,
                    cancelMatchingStream: null,
                    cancelOnDispose: true,
                    cancelMatchingComparer: null);

        await Assert.That(await status.ExecuteIfSome(static () => MaybeInternal.Some(7))).IsTrue();
        await Assert.That(await status.ExecuteIfSome(static () => MaybeInternal<int>.None)).IsFalse();

        // ReSharper disable once AccessToDisposedClosure - The assertion ends before the disposal.
        await Assert.That(() => status.ExecuteIfSome(static () => MaybeInternal.Some(-1)))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(handled).IsEquivalentTo(expected: [7, -1], ordering: CollectionOrdering.Matching);
    }
}
#pragma warning restore CS0618 // The test calls the obsolete overload that the published wrappers call.
