using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Async.Testing;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

/// <summary>
///     Each scenario drives a strategy of the library through
///     <see cref="AsyncStrategyTesting" />, and then runs the same scenario in a
///     pipeline. The two must start the same values at each step and publish the
///     same outcomes.
/// </summary>
public sealed class AsyncStrategyTestingTests
{
    // Queue: 1 starts, 2 and 3 wait. The end of 1 starts 2, and the failure of 2 starts 3.
    [Test]
    public async Task QueueThroughTheHelpersStartsAndPublishesAsAPipelineDoes()
    {
        InvalidOperationException failure = new("2 failed");

        // The helpers.
        AsyncConcurrencyStrategy<int, object?> strategy =
            (AsyncConcurrencyStrategy<int, object?>)AsyncConcurrencyStrategyFactory.Queue<int>();

        object? state = AsyncStrategyTesting.CreateState(strategy);
        AsyncQueuedItem<int> one = AsyncStrategyTesting.CreateItem(1);
        AsyncQueuedItem<int> two = AsyncStrategyTesting.CreateItem(2);
        AsyncQueuedItem<int> three = AsyncStrategyTesting.CreateItem(3);
        List<int[]> helperStarts = [];
        List<bool> helperPublishes = [];

        AsyncStrategyStep<int, object?> step = AsyncStrategyTesting.Admit(strategy: strategy, state: state, incoming: one, tracked: []);
        helperStarts.Add(Values(step.Start));

        step =
            AsyncStrategyTesting.Admit(
                strategy: strategy,
                state: step.State,
                incoming: two,
                tracked: [AsyncStrategyTesting.Track(item: one, status: AsyncItemStatus.Running)]);

        helperStarts.Add(Values(step.Start));

        step =
            AsyncStrategyTesting.Admit(
                strategy: strategy,
                state: step.State,
                incoming: three,
                tracked:
                [
                    AsyncStrategyTesting.Track(item: one, status: AsyncItemStatus.Running),
                    AsyncStrategyTesting.Track(item: two, status: AsyncItemStatus.Queued)
                ]);

        helperStarts.Add(Values(step.Start));

        AsyncStrategyResult<int, object?> result =
            AsyncStrategyTesting.OnCompleted(
                strategy: strategy,
                state: step.State,
                item: one,
                completion: AsyncCompletion.Succeeded(),
                tracked:
                [
                    AsyncStrategyTesting.Track(item: two, status: AsyncItemStatus.Queued),
                    AsyncStrategyTesting.Track(item: three, status: AsyncItemStatus.Queued)
                ]);

        helperStarts.Add(Values(result.Next));
        helperPublishes.Add(result.Publish);

        result =
            AsyncStrategyTesting.OnCompleted(
                strategy: strategy,
                state: result.State,
                item: two,
                completion: AsyncCompletion.Failed(failure),
                tracked: [AsyncStrategyTesting.Track(item: three, status: AsyncItemStatus.Queued)]);

        helperStarts.Add(Values(result.Next));
        helperPublishes.Add(result.Publish);

        // The pipeline.
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        ControlledOperation<int, int> operation = new();
        List<int> received = [];
        List<Exception> failed = [];
        using IListener resultsListener = resultsStreamSink.Listen(v => { lock (received) { received.Add(v); } });
        using IListener errorsListener = errorsStreamSink.Listen(e => { lock (failed) { failed.Add(e); } });
        Recorder recorder = new(operation: operation, values: [1, 2, 3]);

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: errorsStreamSink,
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: operation.Operation,
                strategy: AsyncConcurrencyStrategyFactory.Queue<int>(),
                inputConverter: static v => v);

        sourceStreamSink.Send(1);
        recorder.Step();
        sourceStreamSink.Send(2);
        recorder.Step();
        sourceStreamSink.Send(3);
        recorder.Step();
        operation.Release(input: 1, result: 1);
        TestUtil.WaitUntil(() => operation.HasStarted(2));
        recorder.Step();
        operation.Fail(input: 2, error: failure);
        TestUtil.WaitUntil(() => operation.HasStarted(3));
        recorder.Step();

        status.Dispose();

        await Assert.That(helperStarts.Select(Describe))
            .IsEquivalentTo(expected: recorder.Starts.Select(Describe), ordering: CollectionOrdering.Matching);

        // The two ends published: 1 as a result, and the failure of 2 as an error.
        await Assert.That(helperPublishes).IsEquivalentTo(expected: [true, true], ordering: CollectionOrdering.Matching);
        await Assert.That(received).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
        await Assert.That(failed.Count).IsEqualTo(1);
        await Assert.That(failed[0]).IsSameReferenceAs(failure);
    }

    // SwitchLatest: 2 replaces 1. Admit of 2 cancels 1, and the item of the helpers records that
    // cancel. The cancel of 1 starts nothing. The end of 2 publishes.
    [Test]
    public async Task SwitchLatestThroughTheHelpersCancelsAndStartsAsAPipelineDoes()
    {
        // The helpers.
        AsyncConcurrencyStrategy<int, MaybeInternal<AsyncQueuedItem<int>>> strategy =
            (AsyncConcurrencyStrategy<int, MaybeInternal<AsyncQueuedItem<int>>>)AsyncConcurrencyStrategyFactory.SwitchLatest<int>();

        MaybeInternal<AsyncQueuedItem<int>> state = AsyncStrategyTesting.CreateState(strategy);
        AsyncQueuedItem<int> one = AsyncStrategyTesting.CreateItem(1);
        AsyncQueuedItem<int> two = AsyncStrategyTesting.CreateItem(2);
        List<int[]> helperStarts = [];

        AsyncStrategyStep<int, MaybeInternal<AsyncQueuedItem<int>>> step =
            AsyncStrategyTesting.Admit(strategy: strategy, state: state, incoming: one, tracked: []);

        helperStarts.Add(Values(step.Start));

        step =
            AsyncStrategyTesting.Admit(
                strategy: strategy,
                state: step.State,
                incoming: two,
                tracked: [AsyncStrategyTesting.Track(item: one, status: AsyncItemStatus.Running)]);

        helperStarts.Add(Values(step.Start));
        bool oneCanceledByTheHelpers = one.IsCancelRequested;

        step =
            AsyncStrategyTesting.OnCanceled(
                strategy: strategy,
                state: step.State,
                canceled: [one],
                tracked: [AsyncStrategyTesting.Track(item: two, status: AsyncItemStatus.Running)]);

        helperStarts.Add(Values(step.Start));

        AsyncStrategyResult<int, MaybeInternal<AsyncQueuedItem<int>>> result =
            AsyncStrategyTesting.OnCompleted(
                strategy: strategy,
                state: step.State,
                item: two,
                completion: AsyncCompletion.Succeeded(),
                tracked: []);

        // The pipeline.
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        ControlledOperation<int, int> operation = new();
        List<int> received = [];
        using IListener resultsListener = resultsStreamSink.Listen(v => { lock (received) { received.Add(v); } });
        Recorder recorder = new(operation: operation, values: [1, 2]);

        AsyncMapStatus<int> status =
            sourceStreamSink.MapAsyncImpl(
                resultsStreamSink: resultsStreamSink,
                errorsStreamSink: Stream.CreateSink<Exception>(),
                handleException: TestUtil.Unexpected,
                createDeliveryException: TestDeliveryException.Create,
                createEndNotRecordedException: TestEndNotRecordedException.Create,
                operation: operation.Operation,
                strategy: AsyncConcurrencyStrategyFactory.SwitchLatest<int>(),
                inputConverter: static v => v);

        sourceStreamSink.Send(1);
        recorder.Step();
        sourceStreamSink.Send(2);
        recorder.Step();
        TestUtil.WaitUntil(() => status.ItemsCell.Sample().Count == 1);
        recorder.Step();
        operation.Release(input: 2, result: 2);
        TestUtil.WaitUntil(() => status.ItemsCell.Sample().Count == 0);

        status.Dispose();

        await Assert.That(oneCanceledByTheHelpers).IsTrue();
        await Assert.That(two.IsCancelRequested).IsFalse();

        await Assert.That(helperStarts.Select(Describe))
            .IsEquivalentTo(expected: recorder.Starts.Select(Describe), ordering: CollectionOrdering.Matching);

        await Assert.That(result.Publish).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task CreateItemGivesANewIdentityForEachValue()
    {
        AsyncQueuedItem<string> first = AsyncStrategyTesting.CreateItem("a");
        AsyncQueuedItem<string> second = AsyncStrategyTesting.CreateItem("a");

        await Assert.That(first.Value).IsEqualTo("a");
        await Assert.That(first.Id).IsNotEqualTo(second.Id);
        await Assert.That(first.IsCancelRequested).IsFalse();

        first.Cancel();

        await Assert.That(first.IsCancelRequested).IsTrue();
        await Assert.That(second.IsCancelRequested).IsFalse();
    }

    [Test]
    public async Task TrackGivesTheItemWithItsStatus()
    {
        AsyncQueuedItem<string> item = AsyncStrategyTesting.CreateItem("a");
        AsyncTrackedItem<string> tracked = AsyncStrategyTesting.Track(item: item, status: AsyncItemStatus.Running);

        await Assert.That(tracked.Item).IsSameReferenceAs(item);
        await Assert.That(tracked.Status).IsEqualTo(AsyncItemStatus.Running);
    }

    [Test]
    public async Task CreateStateGivesTheFirstStateOfTheStrategy()
    {
        FirstStateStrategy strategy = new();

        await Assert.That(AsyncStrategyTesting.CreateState(strategy)).IsEqualTo(FirstStateStrategy.FirstState);
    }

    // Each reference parameter of each helper, one at a time.
    [Test]
    public async Task EachHelperRefusesANullArgument()
    {
        AsyncConcurrencyStrategy<int, object?> strategy =
            (AsyncConcurrencyStrategy<int, object?>)AsyncConcurrencyStrategyFactory.Queue<int>();

        AsyncQueuedItem<int> item = AsyncStrategyTesting.CreateItem(1);

        await Assert.That(static () =>
                AsyncStrategyTesting.Track<int>(
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    item: null!,
                    status: AsyncItemStatus.Queued))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("item");

        await Assert.That(static () =>
                AsyncStrategyTesting.CreateState<int, object?>(
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    strategy: null!))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("strategy");

        await Assert.That(() =>
                AsyncStrategyTesting.Admit<int, object?>(
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    strategy: null!,
                    state: null,
                    incoming: item,
                    tracked: []))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("strategy");

        await Assert.That(() =>
                AsyncStrategyTesting.Admit(
                    strategy: strategy,
                    state: null,
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    incoming: null!,
                    tracked: []))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("incoming");

        await Assert.That(() =>
                AsyncStrategyTesting.Admit(
                    strategy: strategy,
                    state: null,
                    incoming: item,
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    tracked: null!))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("tracked");

        await Assert.That(() =>
                AsyncStrategyTesting.OnCompleted<int, object?>(
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    strategy: null!,
                    state: null,
                    item: item,
                    completion: AsyncCompletion.Succeeded(),
                    tracked: []))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("strategy");

        await Assert.That(() =>
                AsyncStrategyTesting.OnCompleted(
                    strategy: strategy,
                    state: null,
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    item: null!,
                    completion: AsyncCompletion.Succeeded(),
                    tracked: []))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("item");

        await Assert.That(() =>
                AsyncStrategyTesting.OnCompleted(
                    strategy: strategy,
                    state: null,
                    item: item,
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    completion: null!,
                    tracked: []))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("completion");

        await Assert.That(() =>
                AsyncStrategyTesting.OnCompleted(
                    strategy: strategy,
                    state: null,
                    item: item,
                    completion: AsyncCompletion.Succeeded(),
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    tracked: null!))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("tracked");

        await Assert.That(static () =>
                AsyncStrategyTesting.OnCanceled<int, object?>(
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    strategy: null!,
                    state: null,
                    canceled: [],
                    tracked: []))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("strategy");

        await Assert.That(() =>
                AsyncStrategyTesting.OnCanceled(
                    strategy: strategy,
                    state: null,
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    canceled: null!,
                    tracked: []))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("canceled");

        await Assert.That(() =>
                AsyncStrategyTesting.OnCanceled(
                    strategy: strategy,
                    state: null,
                    canceled: [],
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    tracked: null!))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("tracked");
    }

    private static int[] Values(IEnumerable<AsyncToStart<int>> start) => [.. start.Select(static s => s.Item.Value)];

    private static string Describe(int[] values) => $"[{string.Join(separator: ",", values: values)}]";

    // A strategy with a first state that is not the default value of its type.
    private sealed class FirstStateStrategy : AsyncConcurrencyStrategy<int, string>
    {
        public const string FirstState = "first";

        protected override string CreateState() => FirstState;

        protected internal override AsyncStrategyStep<int, string> Admit(
            string state,
            AsyncQueuedItem<int> incoming,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, start: AsyncToStart<int>.None);

        protected internal override AsyncStrategyResult<int, string> OnCompleted(
            string state,
            AsyncQueuedItem<int> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, publish: true, next: AsyncToStart<int>.None);

        protected internal override AsyncStrategyStep<int, string> OnCanceled(
            string state,
            IReadOnlyList<AsyncQueuedItem<int>> canceled,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, start: AsyncToStart<int>.None);
    }

    // Records, at each step of a pipeline, the values whose operation started since the step
    // before.
    private sealed class Recorder(in ControlledOperation<int, int> operation, in IEnumerable<int> values)
    {
        private readonly Func<int, bool> hasStarted = operation.HasStarted;
        private readonly int[] values = [.. values];
        private readonly HashSet<int> seen = [];

        public List<int[]> Starts { get; } = [];

        public void Step()
        {
            int[] started = [.. this.values.Where(v => this.hasStarted(v) && this.seen.Add(v))];
            this.Starts.Add(started);
        }
    }
}
