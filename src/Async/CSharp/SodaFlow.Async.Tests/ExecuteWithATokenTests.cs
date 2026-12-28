using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

/// <summary>
///     The Execute overloads with a token, of each type that has Execute.
/// </summary>
public sealed class ExecuteWithATokenTests
{
    /// <summary>
    ///     The Execute overloads that take a token: of the two forms of MapAsync and
    ///     of ListenAsync, with a value, a cell, and a cell of a maybe.
    /// </summary>
    public enum Call
    {
        StatusValue,
        StatusCell,
        StatusMaybeCell,
        PipelineValue,
        PipelineCell,
        PipelineMaybeCell,
        ListenValue,
        ListenCell,
        ListenMaybeCell
    }

    // The overload of GetValues with a type parameter is not in .NET Framework.
    public static IEnumerable<Call> Calls() =>
#if NET
        Enum.GetValues<Call>();
#else
        Enum.GetValues(typeof(Call)).Cast<Call>();
#endif

    // The second value is equal to the first one, and only the token tells the two apart.
    [Test]
    [MethodDataSource(nameof(Calls))]
    public async Task ATokenCancelsItsOwnRunningValueOnly(Call call)
    {
        using Fixture fixture = new(call: call, strategy: AsyncConcurrencyStrategy.Parallel());
        using CancellationTokenSource source = new();

        Task canceled = fixture.Execute(value: 1, token: source.Token);
        Task other = fixture.Execute(value: 1, token: CancellationToken.None);
        await Assert.That(fixture.Started).IsEquivalentTo([1, 1]);

        // ReSharper disable once MethodHasAsyncOverload - CancelAsync arrived in .NET 8, and this
        // compiles for net472 as well.
        source.Cancel();
        TestUtil.WaitUntil(() => canceled.IsCompleted && fixture.Count == 1);

        await Assert.That(canceled.IsCanceled).IsTrue();
        await Assert.That(other.IsCompleted).IsFalse();
        await Assert.That(await TokenOf(canceled)).IsEqualTo(source.Token);

        fixture.ReleaseAll();
        await other;
    }

    [Test]
    [MethodDataSource(nameof(Calls))]
    public async Task ATokenCancelsAValueThatWaitsAndItNeverStarts(Call call)
    {
        using Fixture fixture = new(call: call, strategy: AsyncConcurrencyStrategy.Queue());
        using CancellationTokenSource source = new();

        Task first = fixture.Execute(value: 1, token: CancellationToken.None);
        Task second = fixture.Execute(value: 2, token: source.Token);
        // ReSharper disable once MethodHasAsyncOverload - CancelAsync arrived in .NET 8, and this
        // compiles for net472 as well.
        source.Cancel();
        TestUtil.WaitUntil(() => second.IsCompleted);

        await Assert.That(second.IsCanceled).IsTrue();
        await Assert.That(await TokenOf(second)).IsEqualTo(source.Token);
        await Assert.That(fixture.Count).IsEqualTo(1);

        fixture.ReleaseAll();
        await first;
        await Assert.That(fixture.Started).IsEquivalentTo([1]);
    }

    [Test]
    [MethodDataSource(nameof(Calls))]
    public async Task ATokenThatIsCanceledBeforeTheCallAdmitsNothing(Call call)
    {
        using Fixture fixture = new(call: call, strategy: AsyncConcurrencyStrategy.Parallel());
        int updates = 0;
        using IListener listener = fixture.CountCell.Updates().Listen(_ => updates++);

        CancellationToken token = new(canceled: true);
        Task task = fixture.Execute(value: 1, token: token);

        await Assert.That(task.IsCanceled).IsTrue();
        await Assert.That(await TokenOf(task)).IsEqualTo(token);
        await Assert.That(updates).IsEqualTo(0);
        await Assert.That(fixture.Started).IsEmpty();
    }

    // The value is in the pipeline, and an operation that ignores its token returns after the cancel.
    [Test]
    public async Task AnOperationThatIgnoresTheTokenPublishesNothing()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        TaskCompletionSource<int> gate = new();
        using CancellationTokenSource source = new();

        using AsyncPipeline<int, int> pipeline = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: (_, _) => gate.Task,
            strategy: AsyncConcurrencyStrategy.Parallel());

        int outcomes = 0;
        using IListener resultsListener = pipeline.ResultsStream.Listen(_ => outcomes++);
        using IListener failuresListener = pipeline.ErrorsStream.Listen(_ => outcomes++);

        Task<int> task = pipeline.Execute(value: 1, token: source.Token);
        // ReSharper disable once MethodHasAsyncOverload - CancelAsync arrived in .NET 8, and this
        // compiles for net472 as well.
        source.Cancel();
        gate.SetResult(10);
        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(task.IsCanceled).IsTrue();
        await Assert.That(outcomes).IsEqualTo(0);
        await Assert.That(pipeline.ItemsCell.Sample().Count).IsEqualTo(0);
    }

    // The operation of the outer pipeline gives its token to the inner one. The inner queue has one
    // slot, and the first value holds it until its cancellation.
    [Test]
    public async Task ACancellationOfAnOuterItemReachesTheInnerPipeline()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();

        using AsyncPipeline<int, int> inner = Stream.Never<int>()
            .MapAsync(
                handleException: TestUtil.Unexpected,
                operation: static async (value, token) =>
                {
                    if (value == 1)
                    {
                        await Task.Delay(millisecondsDelay: -1, cancellationToken: token).ConfigureAwait(false);
                    }

                    return value * 10;
                },
                strategy: AsyncConcurrencyStrategy.Queue());

        using AsyncPipeline<int, int> outer = sourceStreamSink.MapAsync(
            handleException: TestUtil.Unexpected,
            operation: inner.Execute,
            strategy: AsyncConcurrencyStrategy.SwitchLatest());

        List<int> results = [];
        using IListener listener = outer.ResultsStream.Listen(results.Add);

        sourceStreamSink.Send(1);
        sourceStreamSink.Send(2);
        TestUtil.WaitUntil(() => results.Count == 1);

        await Assert.That(results[0]).IsEqualTo(20);
    }

    // A token is out of the graph and stays canceled. Thus, the failure of the transaction that is open
    // does not undo the cancellation, and the cancellation does not run in that transaction.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ACancellationInATransactionTakesEffectAfterIt(bool fails)
    {
        using Fixture fixture = new(call: Call.PipelineValue, strategy: AsyncConcurrencyStrategy.Parallel());
        using CancellationTokenSource source = new();
        Task task = fixture.Execute(value: 1, token: source.Token);

        if (fails)
        {
            await Assert.That(CancelInATransaction).ThrowsExactly<InvalidOperationException>();
        }
        else
        {
            CancelInATransaction();
        }

        TestUtil.WaitUntil(() => task.IsCompleted);
        await Assert.That(task.IsCanceled).IsTrue();
        await Assert.That(fixture.Count).IsEqualTo(0);

        return;

        void CancelInATransaction() =>
            Transaction.RunVoid(() =>
            {
                // ReSharper disable once AccessToDisposedClosure - The test calls this before the disposal.
                source.Cancel();

                if (task.IsCompleted)
                {
                    throw new TimeoutException("The cancellation ran in the transaction.");
                }

                if (fails)
                {
                    throw new InvalidOperationException("The test fails this transaction.");
                }
            });
    }

    // The callbacks on the token of the item are code of the operation, and they can send.
    [Test]
    public async Task ACancellationInATransactionRunsTheCallbacksOfTheItemWithNoTransaction()
    {
        List<bool> isInATransaction = [];

        using AsyncPipeline<int, int> pipeline = Stream.Never<int>()
            .MapAsync(
                handleException: TestUtil.Unexpected,
                operation: (_, token) =>
                {
                    TaskCompletionSource<int> gate = new();

                    token.Register(() =>
                    {
                        isInATransaction.Add(Transaction.IsActive());
                        // ReSharper disable once MethodSupportsCancellation - .NET Framework has no overload.
                        gate.SetCanceled();
                    });

                    return gate.Task;
                },
                strategy: AsyncConcurrencyStrategy.Parallel());

        using CancellationTokenSource source = new();
        Task<int> task = pipeline.Execute(value: 1, token: source.Token);
        Transaction.RunVoid(source.Cancel);
        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(isInATransaction).IsEquivalentTo([false]);
    }

    // The call defers its value to the end of the transaction. The token is canceled before that, thus
    // the operation never starts.
    [Test]
    public async Task ATokenThatIsCanceledBeforeTheAdmissionStartsNothing()
    {
        using Fixture fixture = new(call: Call.PipelineValue, strategy: AsyncConcurrencyStrategy.Parallel());
        using CancellationTokenSource source = new();

        Task task = Transaction.Run(() =>
        {
            Task made = fixture.Execute(value: 1, token: source.Token);
            source.Cancel();

            return made;
        });

        TestUtil.WaitUntil(() => task.IsCompleted);
        await Assert.That(task.IsCanceled).IsTrue();
        await Assert.That(fixture.Started).IsEmpty();
        await Assert.That(fixture.Count).IsEqualTo(0);
    }

    // A callback of the token of the item throws. The caller canceled a token of its own, thus Cancel
    // of that token does not throw.
    [Test]
    public async Task AThrowFromACallbackOfTheItemGoesToHandleException()
    {
        ConcurrentQueue<Exception> unhandled = [];
        TaskCompletionSource<int> gate = new();
        InvalidOperationException thrown = new("callback");

        using AsyncPipeline<int, int> pipeline = Stream.Never<int>()
            .MapAsync(
                handleException: unhandled.Enqueue,
                operation: (_, token) =>
                {
                    token.Register(() => throw thrown);

                    return gate.Task;
                },
                strategy: AsyncConcurrencyStrategy.Parallel());

        using CancellationTokenSource source = new();
        Task<int> task = pipeline.Execute(value: 1, token: source.Token);
        await Assert.That(source.Cancel).ThrowsNothing();
        gate.SetResult(1);
        TestUtil.WaitUntil(() => task.IsCompleted);

        await Assert.That(task.IsCanceled).IsTrue();
        await Assert.That(unhandled.Count).IsEqualTo(1);
        await Assert.That(unhandled.Single().GetBaseException()).IsSameReferenceAs(thrown);
    }

    // An outcome that comes before the cancellation is the outcome of the Task.
    [Test]
    public async Task ACancellationAfterTheEndChangesNothing()
    {
        using AsyncPipeline<int, int> pipeline = Stream.Never<int>()
            .MapAsync(
                handleException: TestUtil.Unexpected,
                operation: static (value, _) =>
                    value < 0
                        ? Task.FromException<int>(new InvalidOperationException("negative"))
                        : Task.FromResult(value),
                strategy: AsyncConcurrencyStrategy.Parallel());

        using CancellationTokenSource source = new();
        Task<int> succeeded = pipeline.Execute(value: 1, token: source.Token);
        Task<int> failed = pipeline.Execute(value: -1, token: source.Token);
        TestUtil.WaitUntil(() => succeeded.IsCompleted && failed.IsCompleted);
        // ReSharper disable once MethodHasAsyncOverload - CancelAsync arrived in .NET 8, and this
        // compiles for net472 as well.
        source.Cancel();

        await Assert.That(await succeeded).IsEqualTo(1);
        await Assert.That(() => failed).ThrowsExactly<InvalidOperationException>();
    }

    // A long-lived token must not hold each value that it served. The item of a strategy that reads the
    // input holds the input.
    [Test]
    public async Task TheRegistrationEndsWithTheValue()
    {
        using AsyncPipeline<object, int> pipeline = Stream.Never<object>()
            .MapAsync(
                handleException: TestUtil.Unexpected,
                operation: static (_, _) => Task.FromResult(1),
                strategy: AsyncConcurrencyStrategy.QueuePerGroup<object>().Create(static _ => 0));

        using CancellationTokenSource source = new();
        CancellationToken token = source.Token;

        WeakReference[] values =
        [
            .. Enumerable.Range(start: 0, count: 5)
                // ReSharper disable once AccessToDisposedClosure - The array runs this before the disposal.
                .Select(_ => ExecuteANewObject(pipeline: pipeline, token: token))
        ];

        // On .NET Framework, a thread of the pool ends the registration.
        TestUtil.WaitUntil(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();

            // The last items can stay in the fields of the pipeline.
            return values.Count(static value => value.IsAlive) <= 1;
        });

        await Assert.That(source.IsCancellationRequested).IsFalse();
        GC.KeepAlive(source);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ExecuteANewObject(AsyncPipeline<object, int> pipeline, CancellationToken token)
    {
        object value = new();
        pipeline.Execute(value: value, token: token).GetAwaiter().GetResult();

        return new WeakReference(value);
    }

    // A cancellation and an end on two threads: each Task ends one time, and no item stays.
    [Test]
    public async Task ACancellationThatRacesTheEndAlwaysEndsTheTask()
    {
        using AsyncPipeline<int, int> pipeline = Stream.Never<int>()
            .MapAsync(
                handleException: TestUtil.Unexpected,
                operation: static async (value, _) =>
                {
                    await Task.Yield();

                    return value;
                },
                strategy: AsyncConcurrencyStrategy.Queue());

        for (int i = 0; i < 300; i++)
        {
            using CancellationTokenSource source = new();
            Task<int> task = pipeline.Execute(value: i, token: source.Token);
            // ReSharper disable once MethodSupportsCancellation - This task makes the cancellation.
            Task canceling = Task.Run(source.Cancel);
            TestUtil.WaitUntil(condition: () => canceling.IsCompleted && task.IsCompleted, timeoutMs: 10_000);
            await Assert.That(task.IsFaulted).IsFalse();
        }

        TestUtil.WaitUntil(() => pipeline.ItemsCell.Sample().Count == 0);
    }

    private static async Task<CancellationToken> TokenOf(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);

            return CancellationToken.None;
        }
        catch (OperationCanceledException e)
        {
            return e.CancellationToken;
        }
    }

    // One pipeline for each kind of call, with an operation that waits for ReleaseAll or its token.
    private sealed class Fixture : IDisposable
    {
        private readonly Call call;
        private readonly IDisposable disposable;
        private readonly TaskCompletionSource<int> gate = new();
        private readonly AsyncListenStatus<int>? listenStatus;
        private readonly AsyncPipeline<int, int>? pipeline;
        private readonly AsyncMapStatus<int, int>? status;

        public Fixture(Call call, AsyncConcurrencyStrategyBase<Unit> strategy)
        {
            this.call = call;

            switch (call)
            {
                case Call.StatusValue or Call.StatusCell or Call.StatusMaybeCell:
                    this.status = Stream.Never<int>()
                        .MapAsync(
                            results: Stream.CreateSink<int>(),
                            errors: Stream.CreateSink<Exception>(),
                            handleException: TestUtil.Unexpected,
                            operation: async (value, factory, token) =>
                                factory.FromValue(await this.Run(value: value, token: token).ConfigureAwait(false)),
                            strategy: strategy);

                    this.disposable = this.status;
                    this.CountCell = this.status.ItemsCell.Map(static items => items.Count);

                    break;
                case Call.PipelineValue or Call.PipelineCell or Call.PipelineMaybeCell:
                    this.pipeline = Stream.Never<int>()
                        .MapAsync(handleException: TestUtil.Unexpected, operation: this.Run, strategy: strategy);

                    this.disposable = this.pipeline;
                    this.CountCell = this.pipeline.ItemsCell.Map(static items => items.Count);

                    break;
                default:
                    this.listenStatus = Stream.Never<int>()
                        .ListenAsync(handleException: TestUtil.Unexpected, handler: this.Run, strategy: strategy);

                    this.disposable = this.listenStatus;
                    this.CountCell = this.listenStatus.ItemsCell.Map(static items => items.Count);

                    break;
            }
        }

        public Cell<int> CountCell { get; }

        public int Count => this.CountCell.Sample();

        public ConcurrentQueue<int> Started { get; } = [];

        public void Dispose() => this.disposable.Dispose();

        public void ReleaseAll() => this.gate.TrySetResult(0);

        // ReSharper disable NullableWarningSuppressionIsUsed - The constructor makes the status of the call.
        public Task Execute(int value, CancellationToken token) =>
            this.call switch
            {
                Call.StatusValue => this.status!.Execute(value: value, token: token),
                Call.StatusCell => this.status!.Execute(value: Cell.Constant(value), token: token),
                Call.StatusMaybeCell =>
                    this.status!.Execute(value: Cell.Constant(Maybe.Some(value)), token: token),
                Call.PipelineValue => this.pipeline!.Execute(value: value, token: token),
                Call.PipelineCell => this.pipeline!.Execute(valueCell: Cell.Constant(value), token: token),
                Call.PipelineMaybeCell =>
                    this.pipeline!.Execute(valueCell: Cell.Constant(Maybe.Some(value)), token: token),
                Call.ListenValue => this.listenStatus!.Execute(value: value, token: token),
                Call.ListenCell => this.listenStatus!.Execute(value: Cell.Constant(value), token: token),
                Call.ListenMaybeCell =>
                    this.listenStatus!.Execute(value: Cell.Constant(Maybe.Some(value)), token: token),
                _ => throw new InvalidOperationException("Unknown call.")
            };
        // ReSharper restore NullableWarningSuppressionIsUsed

        private async Task<int> Run(int value, CancellationToken token)
        {
            this.Started.Enqueue(value);
            TaskCompletionSource<int> canceled = new();

            // ReSharper disable once UseAwaitUsing - CancellationTokenRegistration is only
            // IAsyncDisposable from .NET Core 3.0, and this compiles for net472 as well.
            using CancellationTokenRegistration registration = token.Register(() => canceled.TrySetCanceled(token));

            Task<int> first = await Task.WhenAny(task1: this.gate.Task, task2: canceled.Task).ConfigureAwait(false);

            return await first.ConfigureAwait(false);
        }
    }
}
