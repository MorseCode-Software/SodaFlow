using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

// Each MapAsync and ListenAsync overload gives its cancellation arguments to the core by hand. An
// overload that drops one makes a pipeline that a caller cannot cancel, and no other test sees that.
// Each row calls one overload with one argument at a value that changes the behavior. Then, the row
// reads which tokens the pipeline canceled.
public sealed class CancellationArgumentTests
{
    /// <summary>The overload that a row calls.</summary>
    public enum Overload
    {
        /// <summary>MapAsync with a strategy of Unit.</summary>
        MapAsyncWithAUnitStrategy,

        /// <summary>
        ///     MapAsync where TInput is the input type of the strategy.
        /// </summary>
        MapAsyncWithAStrategyOfTheInputType,

        /// <summary>MapAsync with an input converter.</summary>
        MapAsyncWithAnInputConverter,

        /// <summary>ListenAsync with a strategy of Unit.</summary>
        ListenAsyncWithAUnitStrategy,

        /// <summary>
        ///     ListenAsync where TInput is the input type of the strategy.
        /// </summary>
        ListenAsyncWithAStrategyOfTheInputType,

        /// <summary>ListenAsync with an input converter.</summary>
        ListenAsyncWithAnInputConverter
    }

    /// <summary>
    ///     The argument that a row sets, and the event that the row then makes.
    /// </summary>
    public enum Argument
    {
        /// <summary>A cancelAll stream, and a send on it.</summary>
        CancelAll,

        /// <summary>A cancelMatching stream, and a send of "a" on it.</summary>
        CancelMatching,

        /// <summary>
        ///     A cancelMatching stream and a comparer that ignores case, and a send
        ///     of "b" on the stream.
        /// </summary>
        CancelMatchingComparer,

        /// <summary>cancelOnDispose true, and a disposal.</summary>
        CancelOnDisposeTrue,

        /// <summary>cancelOnDispose false, and a disposal.</summary>
        CancelOnDisposeFalse
    }

    // The pipeline cancels a token after the release of the lock, on the thread of the send or of
    // the disposal. Thus, each cancel ran when that call returns, and the row reads the tokens then.
    [Test]
    [Arguments(Overload.MapAsyncWithAUnitStrategy, Argument.CancelAll)]
    [Arguments(Overload.MapAsyncWithAUnitStrategy, Argument.CancelMatching)]
    [Arguments(Overload.MapAsyncWithAUnitStrategy, Argument.CancelMatchingComparer)]
    [Arguments(Overload.MapAsyncWithAUnitStrategy, Argument.CancelOnDisposeTrue)]
    [Arguments(Overload.MapAsyncWithAUnitStrategy, Argument.CancelOnDisposeFalse)]
    [Arguments(Overload.MapAsyncWithAStrategyOfTheInputType, Argument.CancelAll)]
    [Arguments(Overload.MapAsyncWithAStrategyOfTheInputType, Argument.CancelMatching)]
    [Arguments(Overload.MapAsyncWithAStrategyOfTheInputType, Argument.CancelMatchingComparer)]
    [Arguments(Overload.MapAsyncWithAStrategyOfTheInputType, Argument.CancelOnDisposeTrue)]
    [Arguments(Overload.MapAsyncWithAStrategyOfTheInputType, Argument.CancelOnDisposeFalse)]
    [Arguments(Overload.MapAsyncWithAnInputConverter, Argument.CancelAll)]
    [Arguments(Overload.MapAsyncWithAnInputConverter, Argument.CancelMatching)]
    [Arguments(Overload.MapAsyncWithAnInputConverter, Argument.CancelMatchingComparer)]
    [Arguments(Overload.MapAsyncWithAnInputConverter, Argument.CancelOnDisposeTrue)]
    [Arguments(Overload.MapAsyncWithAnInputConverter, Argument.CancelOnDisposeFalse)]
    [Arguments(Overload.ListenAsyncWithAUnitStrategy, Argument.CancelAll)]
    [Arguments(Overload.ListenAsyncWithAUnitStrategy, Argument.CancelMatching)]
    [Arguments(Overload.ListenAsyncWithAUnitStrategy, Argument.CancelMatchingComparer)]
    [Arguments(Overload.ListenAsyncWithAUnitStrategy, Argument.CancelOnDisposeTrue)]
    [Arguments(Overload.ListenAsyncWithAUnitStrategy, Argument.CancelOnDisposeFalse)]
    [Arguments(Overload.ListenAsyncWithAStrategyOfTheInputType, Argument.CancelAll)]
    [Arguments(Overload.ListenAsyncWithAStrategyOfTheInputType, Argument.CancelMatching)]
    [Arguments(Overload.ListenAsyncWithAStrategyOfTheInputType, Argument.CancelMatchingComparer)]
    [Arguments(Overload.ListenAsyncWithAStrategyOfTheInputType, Argument.CancelOnDisposeTrue)]
    [Arguments(Overload.ListenAsyncWithAStrategyOfTheInputType, Argument.CancelOnDisposeFalse)]
    [Arguments(Overload.ListenAsyncWithAnInputConverter, Argument.CancelAll)]
    [Arguments(Overload.ListenAsyncWithAnInputConverter, Argument.CancelMatching)]
    [Arguments(Overload.ListenAsyncWithAnInputConverter, Argument.CancelMatchingComparer)]
    [Arguments(Overload.ListenAsyncWithAnInputConverter, Argument.CancelOnDisposeTrue)]
    [Arguments(Overload.ListenAsyncWithAnInputConverter, Argument.CancelOnDisposeFalse)]
    public async Task EachOverloadGivesTheCancellationArgumentToThePipeline(Overload overload, Argument argument)
    {
        StreamSink<string> sourceStreamSink = Stream.CreateSink<string>();
        StreamSink<Unit> cancelAllStreamSink = Stream.CreateSink<Unit>();

        StreamSink<IReadOnlyCollection<string>> cancelMatchingStreamSink =
            Stream.CreateSink<IReadOnlyCollection<string>>();

        TokenRecorder recorder = new();

        IDisposable status =
            Start(
                overload: overload,
                sourceStream: sourceStreamSink,
                recorder: recorder,
                cancelAll: argument == Argument.CancelAll ? cancelAllStreamSink : null,
                cancelMatching: argument is Argument.CancelMatching or Argument.CancelMatchingComparer
                    ? cancelMatchingStreamSink
                    : null,
                cancelOnDispose: argument != Argument.CancelOnDisposeFalse,
                cancelMatchingComparer: argument == Argument.CancelMatchingComparer
                    ? StringComparer.OrdinalIgnoreCase
                    : null);

        sourceStreamSink.Send("a");
        sourceStreamSink.Send("B");

        await Assert.That(recorder.Started())
            .IsEquivalentTo(expected: ["B", "a"], ordering: CollectionOrdering.Matching);

        switch (argument)
        {
            case Argument.CancelAll:
                cancelAllStreamSink.Send(Unit.Value);

                break;
            case Argument.CancelMatching:
                cancelMatchingStreamSink.Send(["a"]);

                break;
            case Argument.CancelMatchingComparer:
                cancelMatchingStreamSink.Send(["b"]);

                break;
            case Argument.CancelOnDisposeTrue:
            case Argument.CancelOnDisposeFalse:
                status.Dispose();

                break;
            default:
                throw new ArgumentOutOfRangeException(paramName: nameof(argument), actualValue: argument, message: null);
        }

        string[] expected =
            argument switch
            {
                Argument.CancelAll => ["B", "a"],
                Argument.CancelMatching => ["a"],
                Argument.CancelMatchingComparer => ["B"],
                Argument.CancelOnDisposeTrue => ["B", "a"],
                _ => []
            };

        await Assert.That(recorder.Canceled())
            .IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching)
            .Because($"{overload} must give {argument} to the pipeline");

        status.Dispose();
        recorder.ReleaseAll();
    }

    // Each strategy starts a value at its admission. Each QueuePerGroup strategy puts "a" and "B" in
    // two different groups.
    private static IDisposable Start(
        Overload overload,
        Stream<string> sourceStream,
        TokenRecorder recorder,
        Stream<Unit>? cancelAll,
        Stream<IReadOnlyCollection<string>>? cancelMatching,
        bool cancelOnDispose,
        IEqualityComparer<string>? cancelMatchingComparer) =>
        overload switch
        {
            Overload.MapAsyncWithAUnitStrategy =>
                sourceStream.MapAsync(
                    results: Stream.CreateSink<string>(),
                    errors: Stream.CreateSink<Exception>(),
                    handleException: TestUtil.Unexpected,
                    operation: recorder.Operation,
                    strategy: AsyncConcurrencyStrategy.Parallel(),
                    cancelAll: cancelAll,
                    cancelMatching: cancelMatching,
                    cancelOnDispose: cancelOnDispose,
                    cancelMatchingComparer: cancelMatchingComparer),
            Overload.MapAsyncWithAStrategyOfTheInputType =>
                sourceStream.MapAsync(
                    results: Stream.CreateSink<string>(),
                    errors: Stream.CreateSink<Exception>(),
                    handleException: TestUtil.Unexpected,
                    operation: recorder.Operation,
                    strategy: AsyncConcurrencyStrategy.QueuePerGroup<string>().Create(static v => v),
                    cancelAll: cancelAll,
                    cancelMatching: cancelMatching,
                    cancelOnDispose: cancelOnDispose,
                    cancelMatchingComparer: cancelMatchingComparer),
            Overload.MapAsyncWithAnInputConverter =>
                sourceStream.MapAsync(
                    results: Stream.CreateSink<string>(),
                    errors: Stream.CreateSink<Exception>(),
                    handleException: TestUtil.Unexpected,
                    operation: recorder.Operation,
                    strategy: AsyncConcurrencyStrategy.QueuePerGroup<char>().Create(static v => v),
                    inputConverter: static v => v[0],
                    cancelAll: cancelAll,
                    cancelMatching: cancelMatching,
                    cancelOnDispose: cancelOnDispose,
                    cancelMatchingComparer: cancelMatchingComparer),
            Overload.ListenAsyncWithAUnitStrategy =>
                sourceStream.ListenAsync(
                    handleException: TestUtil.Unexpected,
                    handler: recorder.Handler,
                    strategy: AsyncConcurrencyStrategy.Parallel(),
                    cancelAll: cancelAll,
                    cancelMatching: cancelMatching,
                    cancelOnDispose: cancelOnDispose,
                    cancelMatchingComparer: cancelMatchingComparer),
            Overload.ListenAsyncWithAStrategyOfTheInputType =>
                sourceStream.ListenAsync(
                    handleException: TestUtil.Unexpected,
                    handler: recorder.Handler,
                    strategy: AsyncConcurrencyStrategy.QueuePerGroup<string>().Create(static v => v),
                    cancelAll: cancelAll,
                    cancelMatching: cancelMatching,
                    cancelOnDispose: cancelOnDispose,
                    cancelMatchingComparer: cancelMatchingComparer),
            Overload.ListenAsyncWithAnInputConverter =>
                sourceStream.ListenAsync(
                    handleException: TestUtil.Unexpected,
                    handler: recorder.Handler,
                    strategy: AsyncConcurrencyStrategy.QueuePerGroup<char>().Create(static v => v),
                    inputConverter: static v => v[0],
                    cancelAll: cancelAll,
                    cancelMatching: cancelMatching,
                    cancelOnDispose: cancelOnDispose,
                    cancelMatchingComparer: cancelMatchingComparer),
            _ => throw new ArgumentOutOfRangeException(paramName: nameof(overload), actualValue: overload, message: null)
        };

    /// <summary>
    ///     An operation and a handler that record the token of each input. They do
    ///     not obey the token. They wait for <see cref="ReleaseAll" />, thus the
    ///     tokens stay live while a row reads them.
    /// </summary>
    private sealed class TokenRecorder
    {
        private readonly TaskCompletionSource<bool> release = new();
        private readonly ConcurrentDictionary<string, CancellationToken> tokens = new();

        public MapAsyncOperation<string, string> Operation => this.RunOperation;

        public Func<string, CancellationToken, Task> Handler => this.RunHandler;

        public string[] Started() =>
            [.. this.tokens.Keys.OrderBy(keySelector: static v => v, comparer: StringComparer.Ordinal)];

        public string[] Canceled() =>
        [
            .. this.tokens.Where(static pair => pair.Value.IsCancellationRequested)
                .Select(static pair => pair.Key)
                .OrderBy(keySelector: static v => v, comparer: StringComparer.Ordinal)
        ];

        // The continuations run on this thread, thus each item ends before this call returns.
        public void ReleaseAll() => this.release.TrySetResult(true);

        private async Task<MapAsyncResult<string>> RunOperation(
            string input,
            ResultFactory<string> resultFactory,
            CancellationToken token)
        {
            await this.RunHandler(input: input, token: token).ConfigureAwait(false);

            return resultFactory.FromValue(input);
        }

        private Task RunHandler(string input, CancellationToken token)
        {
            this.tokens[input] = token;

            return this.release.Task;
        }
    }
}
