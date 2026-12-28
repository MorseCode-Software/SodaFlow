using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using JetBrains.Annotations;
using SodaFlow.Async;
using SodaFlow.Functional;

namespace SodaFlow.Benchmarks;

/// <summary>
///     What it costs to cancel many Queued items of a long queue in one
///     transaction, with Queue and with QueuePerGroup.
/// </summary>
/// <remarks>
///     <para>
///         The operation waits until a cancellation. Thus, with Queue one item
///         runs, and with QueuePerGroup one item of each of the eight groups runs.
///         Each other item waits in the queue. Each benchmark makes the pipeline
///         and sends the values. The others then cancel each item, each second
///         item through cancelMatching, or ten items through cancelMatching. The
///         time of a cancellation is the difference from the first benchmark.
///     </para>
///     <para>
///         A long queue is a tree. The removal of a few items copies one path of
///         the tree for each item. The removal of many items walks the tree one
///         time and builds a new tree. These benchmarks measure the two paths, and
///         the limit between them.
///     </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net472)]
[SimpleJob(RuntimeMoniker.Net10_0)]
// Not sealed, and not private to this file: BenchmarkDotNet derives from this and finds it by
// reflection. See BindableValueBenchmarks.
// ReSharper disable once ClassCanBeSealed.Global
// ReSharper disable once MemberCanBeFileLocal
public class AsyncCancelManyBenchmarks
{
    /// <summary>The strategy of the pipeline.</summary>
    public enum QueueKind
    {
        /// <summary>One queue for the pipeline.</summary>
        Queue,

        /// <summary>One queue for each of eight groups.</summary>
        QueuePerGroup
    }

    private IReadOnlyCollection<int> half = [];
    private IReadOnlyCollection<int> ten = [];

    /// <summary>The strategy of the pipeline.</summary>
    [Params(QueueKind.Queue, QueueKind.QueuePerGroup)]
    public QueueKind Kind { get; [UsedImplicitly] set; }

    /// <summary>How many values the pipeline gets.</summary>
    [Params(1_000, 10_000)]
    public int ItemCount { get; [UsedImplicitly] set; }

    /// <summary>Makes the lists of the values that cancelMatching gets.</summary>
    [GlobalSetup]
    public void Setup()
    {
        this.half = [.. Enumerable.Range(start: 0, count: this.ItemCount).Where(static i => i % 2 == 0)];
        this.ten = [.. Enumerable.Range(start: 0, count: 10).Select(i => this.ItemCount / 2 + i * 3)];
    }

    /// <summary>Makes the pipeline and sends the values.</summary>
    [Benchmark(Baseline = true, Description = "fill the queue")]
    public void Fill() => this.Run(cancel: null);

    /// <summary>The same, and cancels each item through cancelAll.</summary>
    [Benchmark(Description = "fill the queue and cancel each item")]
    public void FillAndCancelAll() => this.Run(cancel: static (cancelAll, _) => cancelAll.Send(Unit.Value));

    /// <summary>The same, and cancels each second item through cancelMatching.</summary>
    [Benchmark(Description = "fill the queue and cancel each second item")]
    public void FillAndCancelHalf() => this.Run(cancel: (_, cancelMatching) => cancelMatching.Send(this.half));

    /// <summary>The same, and cancels ten items through cancelMatching.</summary>
    [Benchmark(Description = "fill the queue and cancel ten items")]
    public void FillAndCancelTen() => this.Run(cancel: (_, cancelMatching) => cancelMatching.Send(this.ten));

    private void Run(Action<StreamSink<Unit>, StreamSink<IReadOnlyCollection<int>>>? cancel)
    {
        StreamSink<int> source = Stream.CreateSink<int>();
        StreamSink<int> results = Stream.CreateSink<int>();
        StreamSink<Exception> errors = Stream.CreateSink<Exception>();
        StreamSink<Unit> cancelAll = Stream.CreateSink<Unit>();
        StreamSink<IReadOnlyCollection<int>> cancelMatching = Stream.CreateSink<IReadOnlyCollection<int>>();

        MapAsyncOperation<int, int> operation =
            static async (value, factory, token) =>
            {
                await Task.Delay(millisecondsDelay: Timeout.Infinite, cancellationToken: token);
                return factory.FromValue(value);
            };

        Action<Exception> handleException =
            static e =>
                throw new InvalidOperationException(
                    message: "The pipeline gave an exception to handleException.",
                    innerException: e);

        // The two strategies have different input types, thus each needs its own call.
        AsyncMapStatus<int, int> status =
            this.Kind == QueueKind.Queue
                ? source.MapAsync(
                    resultsStreamSink: results,
                    errorsStreamSink: errors,
                    handleException: handleException,
                    operation: operation,
                    strategy: AsyncConcurrencyStrategy.Queue(),
                    cancelAllStream: cancelAll,
                    cancelMatchingStream: cancelMatching)
                : source.MapAsync(
                    resultsStreamSink: results,
                    errorsStreamSink: errors,
                    handleException: handleException,
                    operation: operation,
                    strategy: AsyncConcurrencyStrategy.QueuePerGroup<int>().Create(static value => value % 8),
                    cancelAllStream: cancelAll,
                    cancelMatchingStream: cancelMatching);

        for (int i = 0; i < this.ItemCount; i++)
        {
            source.Send(i);
        }

        cancel?.Invoke(arg1: cancelAll, arg2: cancelMatching);

        GC.KeepAlive(status);
    }
}
