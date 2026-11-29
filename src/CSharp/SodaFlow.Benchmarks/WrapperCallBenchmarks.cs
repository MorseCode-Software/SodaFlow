using System;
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
///         Thus, it measures the wrapper and what it calls. When the JIT inlines
///         the wrapper, the call into it has no cost of its own. A wrapper that
///         builds the graph runs one time, thus no case here measures one.
///     </para>
///     <para>
///         A sample from outside a transaction opens a transaction, as a send
///         does. Thus, a sample of a cell and an empty transaction cost about the
///         same, and the cost of the wrapper is a small part of each.
///     </para>
///     <para>
///         The case of 100 samples in one transaction measures the sample alone.
///         Each sample runs in the open transaction, and has a hundredth of the
///         cost of that transaction.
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
    private const int SamplesInOneTransaction = 100;

    private readonly CellSink<int> cell = Cell.CreateSink(1);
    private readonly BehaviorSink<int> behavior = Behavior.CreateSink(1);
    private readonly StreamSink<int> stream = Stream.CreateSink<int>();
    private readonly CellSink<int> cellToSend = Cell.CreateSink(1);

    private readonly Action sampleInTheOpenTransaction;

    private IListener? listener;

    private int total;

    /// <summary>Makes the action that samples the cell sink in the open transaction.</summary>
    public WrapperCallBenchmarks() =>
        // One delegate for each object, thus a run of the transaction allocates no delegate.
        this.sampleInTheOpenTransaction = () =>
        {
            for (int i = 0; i < SamplesInOneTransaction; i++)
            {
                this.total += this.cell.Sample();
            }
        };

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

    /// <summary>Samples a cell sink from outside a transaction. The sample opens a transaction.</summary>
    [Benchmark(Baseline = true, Description = "sample of a cell")]
    public int SampleOfACell() => this.cell.Sample();

    /// <summary>Samples a cell sink 100 times in one transaction, and gives the cost of one sample.</summary>
    [Benchmark(OperationsPerInvoke = SamplesInOneTransaction, Description = "sample of a cell in an open transaction")]
    public int SampleOfACellInAnOpenTransaction()
    {
        Transaction.RunVoid(this.sampleInTheOpenTransaction);

        return this.total;
    }

    /// <summary>Samples a behavior sink from outside a transaction. The sample opens a transaction.</summary>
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
