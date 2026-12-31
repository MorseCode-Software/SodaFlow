using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
#if NET6_0_OR_GREATER
using System.Runtime.CompilerServices;
#endif
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

/// <summary>
///     The parts of an <see cref="AsyncPipeline{TInput,TResult}" /> that a test of
///     a language package cannot see: the listeners on the cancellation streams, and
///     the paths where the pipeline cannot deliver an outcome.
/// </summary>
public sealed class AsyncPipelineTests
{
    // The listeners stay while an item can still end, and go with the last one.
    [Test]
    public async Task ADisposalThatDoesNotCancelKeepsTheCancellationListenersUntilTheLastEnd()
    {
        using Fixture fixture = new(strategy: AsyncConcurrencyStrategyFactory.Queue<int>(), cancelOnDispose: false);

        fixture.Source.Send(1);
        fixture.Source.Send(2);
        fixture.Pipeline.Dispose();
        await Assert.That(fixture.ListensToCancelWhere()).IsTrue();

        fixture.Gate(1).SetResult(10);
        TestUtil.WaitUntil(() => fixture.Pipeline.ItemsCell.Sample().Count == 1);
        await Assert.That(fixture.ListensToCancelWhere()).IsTrue();

        fixture.Gate(2).SetResult(20);
        TestUtil.WaitUntil(() => !fixture.ListensToCancelWhere() && !fixture.ListensToCancelAll());

        await Assert.That(fixture.Received).IsEquivalentTo([10, 20]);
        await Assert.That(fixture.Unhandled).IsEmpty();
    }

    // No end comes for a pipeline with no item, thus the disposal removes the listeners.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ADisposalOfAPipelineWithNoItemRemovesTheCancellationListeners(bool cancelOnDispose)
    {
        using Fixture fixture =
            new(strategy: AsyncConcurrencyStrategyFactory.Queue<int>(), cancelOnDispose: cancelOnDispose);

        await Assert.That(fixture.ListensToCancelWhere()).IsTrue();
        await Assert.That(fixture.ListensToCancelAll()).IsTrue();
        fixture.Pipeline.Dispose();
        await Assert.That(fixture.ListensToCancelWhere()).IsFalse();
        await Assert.That(fixture.ListensToCancelAll()).IsFalse();
    }

    // The value comes before the disposal in one transaction, thus the pipeline tracks it after that
    // transaction, although the queue was empty when the disposal ran.
    [Test]
    public async Task ADisposalInTheTransactionOfAnAdmissionKeepsTheCancellationListeners()
    {
        using Fixture fixture = new(strategy: AsyncConcurrencyStrategyFactory.Queue<int>(), cancelOnDispose: false);

        // The listener runs after the admission, and a disposal is legal in a listener.
        using (fixture.Source.MapImpl(static value => value)
                   .MapImpl(static value => value)
                   // ReSharper disable once AccessToDisposedClosure - The listener ends before the fixture.
                   .ListenImpl(_ => fixture.Pipeline.Dispose()))
        {
            fixture.Source.Send(1);
        }

        await Assert.That(fixture.Pipeline.ItemsCell.Sample().Count).IsEqualTo(1);
        await Assert.That(fixture.ListensToCancelWhere()).IsTrue();

        fixture.CancelAll.Send(UnitInternal.Value);
        TestUtil.WaitUntil(() => !fixture.ListensToCancelWhere());
        await Assert.That(fixture.Received).IsEmpty();
    }

    // A transaction that removes the last item can fail. A cancellation must then still find the item.
    [Test]
    public async Task ALastEndThatFailsKeepsTheCancellationListeners()
    {
        using Fixture fixture = new(strategy: AsyncConcurrencyStrategyFactory.Queue<int>(), cancelOnDispose: false);

        bool fails = true;

        using IListener throwing =
            // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local - The throw is the test.
            fixture.Pipeline.ItemsCell.UpdatesImpl.ListenImpl(items =>
            {
                // ReSharper disable once AccessToModifiedClosure - The test ends the failures at its end.
                if (fails && items.Count == 0)
                {
                    throw new InvalidOperationException("The test fails each end.");
                }
            });

        fixture.Source.Send(1);
        fixture.Pipeline.Dispose();
        fixture.Gate(1).SetResult(10);
        TestUtil.WaitUntil(() => !fixture.Unhandled.IsEmpty && !fixture.Failures.IsEmpty);

        await Assert.That(fixture.Pipeline.ItemsCell.Sample().Count).IsEqualTo(1);
        await Assert.That(fixture.ListensToCancelWhere()).IsTrue();
        fails = false;
    }

    // One cancellation ends two items, and the strategy fails there. The failure names the first one.
    [Test]
    public async Task AStrategyThatFailsAtACancellationGivesAFailureWithTheFirstInput()
    {
        using Fixture fixture = new(strategy: new FailsOneTimeAtACancellation(), cancelOnDispose: true);

        fixture.Source.Send(5);
        fixture.Source.Send(6);
        fixture.CancelAll.Send(UnitInternal.Value);
        TestUtil.WaitUntil(() => fixture.Failures.Count == 1 && fixture.Pipeline.ItemsCell.Sample().Count == 0);

        AsyncFailure<int> failure = fixture.Failures.Single();
        await Assert.That(failure.Input).IsEqualTo(5);
        await Assert.That(failure.Exception.Message).IsEqualTo(MapAsyncDeliveryExceptionBase.StrategyFailedMessage);
        await Assert.That(fixture.Unhandled).IsEmpty();
    }

    // The number of an item comes from its admission, and the array and the tree of the queue both
    // keep it. A queue of more than 128 items is a tree.
    [Test]
    [Arguments(3)]
    [Arguments(200)]
    public async Task EachItemHasANumberOfItsOwnThatRises(int count)
    {
        using Fixture fixture = new(strategy: AsyncConcurrencyStrategyFactory.Queue<int>(), cancelOnDispose: true);

        for (int i = 0; i < count; i++)
        {
            fixture.Source.Send(0);
        }

        AsyncItemsSnapshot<int> items = fixture.Pipeline.ItemsCell.Sample();

        await Assert.That(items.Select(static item => item.Id))
            .IsEquivalentTo(Enumerable.Range(start: 1, count: count));

        await Assert.That(items.Count(static item => item.Status == AsyncItemStatus.Running)).IsEqualTo(1);
        await Assert.That(items[0].Status).IsEqualTo(AsyncItemStatus.Running);
    }

    // The admission counts in a long, and an item has the low 31 bits of that count.
    [Test]
    [Arguments(1L, 1)]
    [Arguments(2_147_483_647L, 2_147_483_647)]
    [Arguments(2_147_483_648L, 0)]
    [Arguments(2_147_483_653L, 5)]
    public async Task TheNumberStartsAgainAfterItsLastValue(long sequence, int expected)
    {
        foreach (AsyncItemStatus status in (AsyncItemStatus[])[AsyncItemStatus.Queued, AsyncItemStatus.Running])
        {
            AsyncItem<string> item = new(value: "a", status: status, id: sequence);

            await Assert.That(item.Id).IsEqualTo(expected);
            await Assert.That(item.Status).IsEqualTo(status);
        }
    }

#if NET6_0_OR_GREATER
    // A snapshot holds an item for each entry of the queue. Thus, the number must not add to an item.
    // A pair with the status has the layout of an item in 6.1.
    [Test]
    public async Task AnItemIsNotLargerThanItsValueAndItsStatus()
    {
        await Assert.That(Unsafe.SizeOf<AsyncItem<byte>>())
            .IsEqualTo(Unsafe.SizeOf<KeyValuePair<byte, AsyncItemStatus>>());

        await Assert.That(Unsafe.SizeOf<AsyncItem<int>>())
            .IsEqualTo(Unsafe.SizeOf<KeyValuePair<int, AsyncItemStatus>>());

        await Assert.That(Unsafe.SizeOf<AsyncItem<long>>())
            .IsEqualTo(Unsafe.SizeOf<KeyValuePair<long, AsyncItemStatus>>());

        await Assert.That(Unsafe.SizeOf<AsyncItem<Guid>>())
            .IsEqualTo(Unsafe.SizeOf<KeyValuePair<Guid, AsyncItemStatus>>());

        await Assert.That(Unsafe.SizeOf<AsyncItem<string>>())
            .IsEqualTo(Unsafe.SizeOf<KeyValuePair<string, AsyncItemStatus>>());
    }
#endif

    // The number came later than the type, thus the equality of two items must stay as it was.
    [Test]
    public async Task TheEqualityOfTwoItemsReadsTheValueAndTheStatusOnly()
    {
        AsyncItem<string?> item = new(value: "a", status: AsyncItemStatus.Running, id: 7);
        AsyncItem<string?> same = new(value: "a", status: AsyncItemStatus.Running);
        AsyncItem<string?> withADifferentStatus = new(value: "a", status: AsyncItemStatus.Queued);
        AsyncItem<string?> withADifferentValue = new(value: "b", status: AsyncItemStatus.Running);
        object text = "a";

        await Assert.That(item.Id).IsEqualTo(7);
        await Assert.That(item.GetHashCode()).IsEqualTo(same.GetHashCode());

        await Assert.That(item.Equals(same)).IsTrue();
        await Assert.That(item.Equals((object)same)).IsTrue();
        await Assert.That(item == same).IsTrue();
        await Assert.That(item != same).IsFalse();

        foreach (AsyncItem<string?> different in (AsyncItem<string?>[])[withADifferentStatus, withADifferentValue])
        {
            await Assert.That(item.Equals(different)).IsFalse();
            await Assert.That(item.Equals((object)different)).IsFalse();
            await Assert.That(item == different).IsFalse();
            await Assert.That(item != different).IsTrue();
        }

        await Assert.That(item.Equals(text)).IsFalse();
        await Assert.That(default(AsyncItem<string?>).GetHashCode()).IsEqualTo(0);
        await Assert.That(default(AsyncItem<string?>).Status).IsEqualTo(AsyncItemStatus.Queued);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly IListener errorsListener;
        private readonly ConcurrentDictionary<int, TaskCompletionSource<int>> gates = new();
        private readonly IListener resultsListener;

        public Fixture(AsyncConcurrencyStrategyBase<int> strategy, bool cancelOnDispose)
        {
            this.Pipeline =
                this.Source.MapAsyncToStreamsImpl(
                    handleException: this.Unhandled.Enqueue,
                    createDeliveryException: TestDeliveryException.Create,
                    createEndNotRecordedException: TestEndNotRecordedException.Create,
                    operation: this.Run,
                    strategy: strategy,
                    inputConverter: static v => v,
                    cancelAllStream: this.CancelAll,
                    cancelWhereStream: this.CancelWhere,
                    cancelOnDispose: cancelOnDispose);

            this.resultsListener = this.Pipeline.ResultsStream.Listen(this.Received.Enqueue);
            this.errorsListener = this.Pipeline.ErrorsStream.Listen(this.Failures.Enqueue);
        }

        public StreamSink<int> Source { get; } = Stream.CreateSink<int>();

        public StreamSink<UnitInternal> CancelAll { get; } = Stream.CreateSink<UnitInternal>();

        private StreamSink<Func<AsyncItem<int>, bool>> CancelWhere { get; } =
            Stream.CreateSink<Func<AsyncItem<int>, bool>>();

        public AsyncPipeline<int, int> Pipeline { get; }

        public ConcurrentQueue<int> Received { get; } = new();

        public ConcurrentQueue<AsyncFailure<int>> Failures { get; } = new();

        public ConcurrentQueue<Exception> Unhandled { get; } = new();

        // The operators below a stream leave it at the first send after their last listener stops. Thus,
        // each of these sends first. This send cancels nothing.
        public bool ListensToCancelWhere()
        {
            this.CancelWhere.Send(static _ => false);

            return this.CancelWhere.Node.GetListenersCopy().Count > 0;
        }

        // The send cancels each item.
        public bool ListensToCancelAll()
        {
            this.CancelAll.Send(UnitInternal.Value);

            return this.CancelAll.Node.GetListenersCopy().Count > 0;
        }

        public TaskCompletionSource<int> Gate(int input) =>
            this.gates.GetOrAdd(key: input, valueFactory: static _ => new TaskCompletionSource<int>());

        public void Dispose()
        {
            this.Pipeline.Dispose();
            this.resultsListener.Dispose();
            this.errorsListener.Dispose();
        }

        private async Task<int> Run(int input, CancellationToken token)
        {
            TaskCompletionSource<int> gate = this.Gate(input);

            // ReSharper disable once UseAwaitUsing - CancellationTokenRegistration is only
            // IAsyncDisposable from .NET Core 3.0, and this compiles for net472 as well.
            using CancellationTokenRegistration registration = token.Register(() => gate.TrySetCanceled(token));

            return await gate.Task.ConfigureAwait(false);
        }
    }

    // Starts the first value only, thus a cancellation ends the values after it together. The first
    // call of OnCanceled throws.
    private sealed class FailsOneTimeAtACancellation : AsyncConcurrencyStrategy<int, int>
    {
        private int failures;

        protected override int CreateState() => 0;

        protected internal override AsyncStrategyStep<int, int> Admit(
            int state,
            AsyncQueuedItem<int> incoming,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, start: AsyncToStart<int>.None);

        protected internal override AsyncStrategyResult<int, int> OnCompleted(
            int state,
            AsyncQueuedItem<int> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            new(state: state, publish: true, next: AsyncToStart<int>.None);

        protected internal override AsyncStrategyStep<int, int> OnCanceled(
            int state,
            IReadOnlyList<AsyncQueuedItem<int>> canceled,
            IReadOnlyList<AsyncTrackedItem<int>> tracked) =>
            Interlocked.Increment(ref this.failures) == 1
                ? throw new InvalidOperationException("The test fails the strategy.")
                : new AsyncStrategyStep<int, int>(state: state, start: AsyncToStart<int>.None);
    }
}
