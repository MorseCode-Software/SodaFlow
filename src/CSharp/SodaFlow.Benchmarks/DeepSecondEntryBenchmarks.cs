using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using JetBrains.Annotations;

namespace SodaFlow.Benchmarks;

/// <summary>
///     What a transaction costs when it has one entry at a low rank and one at a
///     deep rank in the priority queue.
/// </summary>
/// <remarks>
///     <para>
///         Each sink has two targets. The targets of the first sink are two maps,
///         thus a send queues two entries at a low rank. The second target of the
///         other sink is a merge with a chain of streams, which never fires. A merge
///         has a rank above the rank of each source. Thus, a send to that sink
///         queues one entry at a low rank and one at the deep rank of the merge.
///         After the first entry runs, the queue finds the deep one. The difference
///         between the two benchmarks at each length is that search, plus the merge
///         itself, which does not change with the length.
///     </para>
///     <para>
///         <see cref="DeepFirstEntryBenchmarks" /> measures a transaction whose only
///         entry is deep.
///     </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net472)]
[SimpleJob(RuntimeMoniker.Net10_0)]
// Not sealed, and not private to this file: BenchmarkDotNet derives from this and finds it by
// reflection. See BindableValueBenchmarks.
// ReSharper disable once ClassCanBeSealed.Global
// ReSharper disable once MemberCanBeFileLocal
public class DeepSecondEntryBenchmarks
{
    private readonly StreamSink<int> sink = Stream.CreateSink<int>();
    private readonly StreamSink<int> deepSink = Stream.CreateSink<int>();

    private IListener? listener;
    private IListener? deepListener;

    /// <summary>
    ///     The number of maps in the chain of streams that the merge reads.
    /// </summary>
    [Params(10, 1000, 10_000, 100_000)]
    public int Length { get; [UsedImplicitly] set; }

    /// <summary>
    ///     Gives the first sink two maps with one listener each. Gives the second
    ///     sink one map, and merges a chain of streams with it. Each has one
    ///     listener.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        this.listener =
            Transaction.Run(() =>
            {
                IListener first = this.sink.Map(static v => v + 1)
                    .Listen(static _ =>
                    {
                    });

                IListener second = this.sink.Map(static v => v + 2)
                    .Listen(static _ =>
                    {
                    });

                return Listener.Append(listener1: first, listener2: second);
            });

        this.deepListener =
            Transaction.Run(() =>
            {
                Stream<int> chain = Stream.CreateSink<int>();

                for (int i = 0; i < this.Length; i++)
                {
                    chain = chain.Map(static v => v + 1);
                }

                IListener shallow = this.deepSink.Map(static v => v + 1)
                    .Listen(static _ =>
                    {
                    });

                IListener deep = this.deepSink.OrElse(chain)
                    .Listen(static _ =>
                    {
                    });

                return Listener.Append(listener1: shallow, listener2: deep);
            });
    }

    /// <summary>Removes the listeners.</summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        this.listener?.Dispose();
        this.deepListener?.Dispose();
    }

    /// <summary>
    ///     Sends one value to the sink whose two targets have a low rank, with no
    ///     transaction open.
    /// </summary>
    [Benchmark(Baseline = true, Description = "send to a sink with two shallow targets")]
    public void Send() => this.sink.Send(1);

    /// <summary>
    ///     Sends one value to the sink with one shallow target and one merge with
    ///     the deep stream, with no transaction open.
    /// </summary>
    [Benchmark(Description = "send to a sink with a shallow and a deep target")]
    public void SendDeep() => this.deepSink.Send(1);
}
