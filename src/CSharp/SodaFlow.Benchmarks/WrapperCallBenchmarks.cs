using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;

namespace SodaFlow.Benchmarks;

/// <summary>
///     What one call through a public wrapper of the C# package costs, for the
///     wrappers that run at each send or each sample.
/// </summary>
/// <remarks>
///     <para>
///         Each case is one call of a wrapper whose body is one call of the core.
///         Thus, it measures the wrapper and what it calls, and the cost of the
///         call into the wrapper shows when the JIT can inline the wrapper. A
///         wrapper that builds the graph runs one time, thus no case here measures
///         one.
///     </para>
///     <para>
///         The sample of a cell sink is the shortest path: it reads the value and
///         opens no transaction. Each send opens a transaction, thus the cost of
///         the wrapper is a smaller part of it.
///     </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net472)]
[SimpleJob(RuntimeMoniker.Net10_0)]
// Not sealed, and not private to this file: BenchmarkDotNet derives from this and finds it by
// reflection. See BindableValueBenchmarks.
// ReSharper disable once ClassCanBeSealed.Global
// ReSharper disable once MemberCanBeFileLocal
public class WrapperCallBenchmarks
{
    private readonly CellSink<int> cell = Cell.CreateSink(1);
    private readonly BehaviorSink<int> behavior = Behavior.CreateSink(1);
    private readonly StreamSink<int> stream = Stream.CreateSink<int>();
    private readonly CellSink<int> cellToSend = Cell.CreateSink(1);

    private IListener? listener;

    /// <summary>Gives the stream sink one listener.</summary>
    [GlobalSetup]
    public void Setup() =>
        this.listener =
            this.stream.Listen(static _ =>
            {
            });

    /// <summary>Removes the listener.</summary>
    [GlobalCleanup]
    public void Cleanup() => this.listener?.Dispose();

    /// <summary>Samples a cell sink, with no transaction open.</summary>
    [Benchmark(Baseline = true, Description = "sample of a cell")]
    public int SampleOfACell() => this.cell.Sample();

    /// <summary>Samples a behavior sink, with no transaction open.</summary>
    [Benchmark(Description = "sample of a behavior")]
    public int SampleOfABehavior() => this.behavior.Sample();

    /// <summary>Sends one value to a stream sink that has one listener.</summary>
    [Benchmark(Description = "send to a stream sink with one listener")]
    public void SendToAStream() => this.stream.Send(1);

    /// <summary>Sends one value to a cell sink that has no listener.</summary>
    [Benchmark(Description = "send to a cell sink")]
    public void SendToACell() => this.cellToSend.Send(1);

    /// <summary>Opens a transaction that does nothing, and closes it.</summary>
    [Benchmark(Description = "empty transaction")]
    public void EmptyTransaction() =>
        Transaction.RunVoid(static () =>
        {
        });
}
