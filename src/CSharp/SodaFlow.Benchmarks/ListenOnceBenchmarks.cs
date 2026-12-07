using System;
using System.Threading;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;

namespace SodaFlow.Benchmarks;

/// <summary>
///     What it costs to attach a one-shot listener, and to attach one and fire it.
/// </summary>
/// <remarks>
///     <para>
///         ListenOnce opens a transaction and gives the listener its handle
///         before that transaction closes. It gives that transaction to Listen,
///         thus Listen does not open a second one. These benchmarks measure that
///         cost. A plain Listen is the baseline.
///     </para>
///     <para>
///         In an open transaction, ListenOnce uses that transaction. The attach
///         and the send is the full life of a one-shot listener.
///     </para>
///     <para>
///         ListenOnceAsync gives no handle, thus it puts its listener in the
///         keep-alive set of each root of the stream. It finds those roots with a
///         walk from the set of the stream. The two last benchmarks measure that
///         walk on a sink, which is its own root, and on a deep chain of lifts
///         over two cells.
///     </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net472)]
[SimpleJob(RuntimeMoniker.Net10_0)]
// Not sealed, and not private to this file, at each report from the inspections.
// BenchmarkDotNet generates a class that derives from this one and finds it by reflection.
// Thus, "has no inheritors" is not true, and "nothing here uses it" is not true. A seal fails at run
// time and not at build time, with "Declaring type must be unsealed", which is a poor
// procedure to find this.
// ReSharper disable once ClassCanBeSealed.Global
// ReSharper disable once MemberCanBeFileLocal
public class ListenOnceBenchmarks
{
    private static readonly Action<int> Handler = static _ =>
    {
    };

    private const int Lifts = 1_000;

    // The updates of the last lift of a chain over two cells. The listener keeps the chain linked,
    // thus the benchmark does not measure the link of the chain.
    private readonly Stream<int> deepUpdates;

    // ReSharper disable once NotAccessedField.Local - This field keeps the listener.
    private readonly IListener keepsTheChainLinked;

    private readonly StreamSink<int> sink = Stream.CreateSink<int>();

    public ListenOnceBenchmarks()
    {
        CellSink<int> a = Cell.CreateSink(1);
        CellSink<int> b = Cell.CreateSink(2);
        Cell<int> total = a.Lift(cell2: b, f: static (x, y) => x + y);

        for (int i = 0; i < Lifts; i++)
        {
            total = total.Lift(cell2: i % 2 == 0 ? a : b, f: static (x, y) => x + y);
        }

        this.keepsTheChainLinked = total.Listen(Handler);
        this.deepUpdates = total.Updates();
    }

    /// <summary>
    ///     Attaches a plain listener and removes it.
    /// </summary>
    [Benchmark(Baseline = true, Description = "Listen, attach and Dispose")]
    public void Listen() => this.sink.Listen(Handler).Dispose();

    /// <summary>
    ///     Attaches a one-shot listener and removes it before it fires.
    /// </summary>
    [Benchmark(Description = "ListenOnce, attach and Dispose")]
    public void ListenOnce() => this.sink.ListenOnce(Handler).Dispose();

    /// <summary>
    ///     Attaches a one-shot listener in an open transaction, which the listener
    ///     then uses.
    /// </summary>
    [Benchmark(Description = "ListenOnce in a transaction, attach and Dispose")]
    public void ListenOnceInATransaction() =>
        Transaction.RunVoid(() => this.sink.ListenOnce(Handler).Dispose());

    /// <summary>
    ///     Attaches a one-shot listener and sends one value, which removes it.
    /// </summary>
    [Benchmark(Description = "ListenOnce, attach and Send")]
    public void ListenOnceAndSend()
    {
        // The local keeps the listener until the send. Without it, a collection between the two
        // calls can remove the listener, and the send then measures a stream with no listener.
        IListener listener = this.sink.ListenOnce(Handler);
        this.sink.Send(1);
        GC.KeepAlive(listener);
    }

    /// <summary>
    ///     Starts a wait on a sink and cancels it.
    /// </summary>
    [Benchmark(Description = "ListenOnceAsync and cancel, on a sink")]
    public void ListenOnceAsyncAndCancel() => WaitAndCancel(this.sink);

    /// <summary>
    ///     Starts a wait on the updates of a chain of 1,000 lifts over two cells, and
    ///     cancels it.
    /// </summary>
    [Benchmark(Description = "ListenOnceAsync and cancel, on a chain of 1,000 lifts over two cells")]
    public void ListenOnceAsyncAndCancelOnADeepChain() => WaitAndCancel(this.deepUpdates);

    // The task is not the result of the benchmark, because BenchmarkDotNet awaits a task that a
    // benchmark returns, and this task is canceled.
    private static void WaitAndCancel(Stream<int> stream)
    {
        using CancellationTokenSource source = new();
        Task<int> wait = stream.ListenOnceAsync(source.Token);
        source.Cancel();
        GC.KeepAlive(wait);
    }
}
