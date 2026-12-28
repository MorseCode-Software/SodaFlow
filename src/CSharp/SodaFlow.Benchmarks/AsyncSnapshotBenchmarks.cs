using System;
using System.Threading;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using SodaFlow.Async;

namespace SodaFlow.Benchmarks;

/// <summary>
///     What a foreach on the items of a MapAsync pipeline costs, against a foreach
///     on an array of the same items.
/// </summary>
/// <remarks>
///     The pipeline uses the Queue strategy, and its operation waits until a
///     cancellation. Thus, one item runs, and each other item waits in the queue.
///     The setup reads the snapshot one time, because the first read makes the
///     array of items. Each benchmark then reads that snapshot, or the array, with
///     a foreach on a variable of its own type.
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net472)]
[SimpleJob(RuntimeMoniker.Net10_0)]
// Not sealed, and not private to this file: BenchmarkDotNet derives from this and finds it by
// reflection. See BindableValueBenchmarks.
// ReSharper disable once ClassCanBeSealed.Global
// ReSharper disable once MemberCanBeFileLocal
public class AsyncSnapshotBenchmarks
{
    private AsyncItem<int>[] array = [];
    private AsyncItemsSnapshot<int>? snapshot;
    private AsyncMapStatus<int, int>? status;

    // How many values the pipeline gets.
    private const int ItemCount = 1_000;

    /// <summary>Makes the pipeline, sends the values, and reads the snapshot one time.</summary>
    [GlobalSetup]
    public void Setup()
    {
        StreamSink<int> source = Stream.CreateSink<int>();

        this.status =
            source.MapAsync(
                resultsStreamSink: Stream.CreateSink<int>(),
                errorsStreamSink: Stream.CreateSink<Exception>(),
                handleException: static e =>
                    throw new InvalidOperationException(
                        message: "The pipeline gave an exception to handleException.",
                        innerException: e),
                operation: static async (value, factory, token) =>
                {
                    await Task.Delay(millisecondsDelay: Timeout.Infinite, cancellationToken: token);
                    return factory.FromValue(value);
                },
                strategy: AsyncConcurrencyStrategy.Queue(),
                cancelOnDispose: true);

        for (int i = 0; i < ItemCount; i++)
        {
            source.Send(i);
        }

        AsyncItemsSnapshot<int> items = this.status.ItemsCell.Sample();
        this.array = new AsyncItem<int>[items.Count];

        for (int i = 0; i < items.Count; i++)
        {
            this.array[i] = items[i];
        }

        this.snapshot = items;
    }

    /// <summary>Stops the pipeline, which cancels each item.</summary>
    [GlobalCleanup]
    public void Cleanup() => this.status?.Dispose();

    /// <summary>A foreach on an array of the same items.</summary>
    [Benchmark(Baseline = true, Description = "foreach on an array")]
    public int ForeachOnAnArray()
    {
        int sum = 0;

        // ReSharper disable once LoopCanBeConvertedToQuery - The benchmark times a foreach on an array.
        foreach (AsyncItem<int> item in this.array)
        {
            sum += item.Value;
        }

        return sum;
    }

    /// <summary>A foreach on the snapshot.</summary>
    [Benchmark(Description = "foreach on the snapshot")]
    public int ForeachOnTheSnapshot()
    {
        int sum = 0;

        // ReSharper disable once NullableWarningSuppressionIsUsed - Setup sets the snapshot.
        // ReSharper disable once ForeachCanBeConvertedToQueryUsingAnotherGetEnumerator - The benchmark times the struct enumerator of the snapshot.
        foreach (AsyncItem<int> item in this.snapshot!)
        {
            sum += item.Value;
        }

        return sum;
    }
}
