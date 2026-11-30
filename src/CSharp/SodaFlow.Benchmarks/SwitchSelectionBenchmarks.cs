using System;
using System.Collections.Generic;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;

namespace SodaFlow.Benchmarks;

/// <summary>
///     The cost of one selection of a switch of streams, for each type of stream
///     that the outer cell can hold.
/// </summary>
/// <remarks>
///     <para>
///         Each switch has a listener, and each benchmark gives the outer cell the
///         other stream of a pair. Thus, one call is one selection: the link of
///         the new stream and the unlink of the previous one.
///     </para>
///     <para>
///         The node of a sink does not disconnect. A map and a merge are on
///         nodes that disconnect, and a selection keeps such a node linked until
///         it links the output. See <c>SwitchSAction</c> in SodaFlow.Core. The
///         last benchmark sends to the source of the two maps first. The map that
///         the switch does not hold then disconnects, and the selection links it
///         to its source again.
///     </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net472)]
[SimpleJob(RuntimeMoniker.Net10_0)]
// Not sealed, and not private to this file: BenchmarkDotNet derives from this and finds it by
// reflection. See ListenOnceBenchmarks.
// ReSharper disable once ClassCanBeSealed.Global
// ReSharper disable once MemberCanBeFileLocal
public class SwitchSelectionBenchmarks
{
    private const int Rows = 20;

    private static readonly Action<int> Handler = static _ =>
    {
    };

    private readonly StreamSink<int> firstSink = Stream.CreateSink<int>();
    private readonly StreamSink<int> secondSink = Stream.CreateSink<int>();
    private readonly StreamSink<int> mapSource = Stream.CreateSink<int>();
    private readonly StreamSink<int> disconnectSource = Stream.CreateSink<int>();
    private readonly List<IListener> listeners = [];

    private CellSink<Stream<int>> sinkOuter = Cell.CreateSink(Stream.Never<int>());
    private CellSink<Stream<int>> mapOuter = Cell.CreateSink(Stream.Never<int>());
    private CellSink<Stream<int>> mergeOuter = Cell.CreateSink(Stream.Never<int>());
    private CellSink<Stream<int>> disconnectOuter = Cell.CreateSink(Stream.Never<int>());
    private Stream<int> firstMap = Stream.Never<int>();
    private Stream<int> secondMap = Stream.Never<int>();
    private Stream<int> firstMerge = Stream.Never<int>();
    private Stream<int> secondMerge = Stream.Never<int>();
    private Stream<int> firstDisconnect = Stream.Never<int>();
    private Stream<int> secondDisconnect = Stream.Never<int>();
    private bool second;

    /// <summary>Builds the four switches, each with a listener.</summary>
    [GlobalSetup]
    public void Setup()
    {
        this.firstMap = this.mapSource.Map(static x => x + 1);
        this.secondMap = this.mapSource.Map(static x => x + 2);
        this.firstMerge = Merge();
        this.secondMerge = Merge();
        this.firstDisconnect = this.disconnectSource.Map(static x => x + 1);
        this.secondDisconnect = this.disconnectSource.Map(static x => x + 2);

        this.sinkOuter = this.Switch(this.firstSink);
        this.mapOuter = this.Switch(this.firstMap);
        this.mergeOuter = this.Switch(this.firstMerge);
        this.disconnectOuter = this.Switch(this.firstDisconnect);

        return;

        static Stream<int> Merge()
        {
            List<Stream<int>> rows = [];

            for (int i = 0; i < Rows; i++)
            {
                rows.Add(Stream.CreateSink<int>());
            }

            return rows.OrElse();
        }
    }

    /// <summary>Releases the listeners.</summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        foreach (IListener listener in this.listeners)
        {
            listener.Dispose();
        }
    }

    /// <summary>A selection of a sink, whose node does not disconnect.</summary>
    [Benchmark]
    public void SelectSink() => this.sinkOuter.Send(this.Flip() ? this.secondSink : this.firstSink);

    /// <summary>A selection of a map that is linked to its source.</summary>
    [Benchmark]
    public void SelectMap() => this.mapOuter.Send(this.Flip() ? this.secondMap : this.firstMap);

    /// <summary>A selection of a merge of twenty streams that is linked to them.</summary>
    [Benchmark]
    public void SelectMergeOfRows() => this.mergeOuter.Send(this.Flip() ? this.secondMerge : this.firstMerge);

    /// <summary>
    ///     A send that disconnects the map that the switch does not hold, and then
    ///     a selection of that map.
    /// </summary>
    [Benchmark]
    public void SendAndSelectDisconnectedMap()
    {
        this.disconnectSource.Send(1);
        this.disconnectOuter.Send(this.Flip() ? this.secondDisconnect : this.firstDisconnect);
    }

    private CellSink<Stream<int>> Switch(Stream<int> first)
    {
        CellSink<Stream<int>> outer = Cell.CreateSink(first);
        this.listeners.Add(outer.SwitchS().Listen(Handler));

        return outer;
    }

    private bool Flip() => this.second = !this.second;
}
