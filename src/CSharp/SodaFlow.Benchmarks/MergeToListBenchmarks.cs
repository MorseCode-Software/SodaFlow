using System;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using JetBrains.Annotations;

namespace SodaFlow.Benchmarks;

/// <summary>
///     What <c>MergeToList</c> costs: the build of the merge and its listener, and
///     one transaction in which one stream or each stream fires.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net472)]
[SimpleJob(RuntimeMoniker.Net10_0)]
// Not sealed, and not private to this file: BenchmarkDotNet derives from this and finds it by
// reflection. See BindableValueBenchmarks.
// ReSharper disable once ClassCanBeSealed.Global
// ReSharper disable once MemberCanBeFileLocal
public class MergeToListBenchmarks
{
    // Populated fully in the setup. Built small here, thus the fields never have to be nullable.
    private IListener listener = new Stream<int>[] { Stream.Never<int>() }.MergeToList().Listen(static _ => { });
    private Action sendToEach = static () => { };
    private StreamSink<int>[] streamSinks = [];
    private int value;

    /// <summary>The number of streams that the merge takes.</summary>
    [Params(2, 3, 10)]
    public int StreamCount { get; [UsedImplicitly] set; }

    /// <summary>Makes the sinks, the merge, and its listener.</summary>
    [GlobalSetup]
    public void Setup()
    {
        this.streamSinks = MakeSinks(this.StreamCount);
        this.listener = this.streamSinks.MergeToList().Listen(static _ => { });

        // Made one time here, thus the transaction of each firing allocates no delegate.
        this.sendToEach = () =>
        {
            foreach (StreamSink<int> streamSink in this.streamSinks)
            {
                streamSink.Send(this.value);
            }
        };
    }

    /// <summary>Disposes the listener.</summary>
    [GlobalCleanup]
    public void Cleanup() => this.listener.Dispose();

    /// <summary>Builds the merge and its listener, and disposes the listener.</summary>
    [Benchmark]
    public void BuildAndListen()
    {
        using IListener built = this.streamSinks.MergeToList().Listen(static _ => { });
    }

    /// <summary>One stream fires.</summary>
    [Benchmark]
    public void OneStreamFires() => this.streamSinks[0].Send(++this.value);

    /// <summary>Each stream fires, in one transaction.</summary>
    [Benchmark]
    public void EachStreamFires()
    {
        this.value++;
        Transaction.RunVoid(this.sendToEach);
    }

    private static StreamSink<int>[] MakeSinks(int count)
    {
        StreamSink<int>[] streamSinks = new StreamSink<int>[count];

        for (int i = 0; i < count; i++)
        {
            streamSinks[i] = Stream.CreateSink<int>();
        }

        return streamSinks;
    }
}
