using System.ComponentModel;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using SodaFlow.Bindable.ObjectModel;

namespace SodaFlow.Benchmarks;

/// <summary>
///     What the link of a bindable to its cell costs. A bindable links while its
///     event has a handler, and a read with no handler samples the cell.
/// </summary>
/// <remarks>
///     <para>
///         The read with a handler is the baseline. It reads the cached value, as
///         <see cref="BindableValueBenchmarks" /> does. The read with no handler
///         samples the cell in a transaction.
///     </para>
///     <para>
///         The first handler posts the link of the value, and the last handler
///         posts the unlink. The immediate scheduler runs each post at once. Thus,
///         an attach and a detach of the only handler measure one link and one
///         unlink. A value that is created and disposed with no handler never
///         links. Its construction takes a sample of the cell, which a read while
///         the link is in the queue gives.
///     </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net472)]
[SimpleJob(RuntimeMoniker.Net10_0)]
// Not sealed, and not private to this file: BenchmarkDotNet derives from this and finds it by
// reflection. See BindableValueBenchmarks.
// ReSharper disable once ClassCanBeSealed.Global
// ReSharper disable once MemberCanBeFileLocal
public class BindableLinkBenchmarks
{
    private static readonly PropertyChangedEventHandler Handler = static (_, _) => { };

    private readonly CellSink<int> cell = Cell.CreateSink(1);
    private readonly BindableFactory factory = new(BindingScheduler.Immediate);
    private readonly IOneWayBindableValue<int> linked;
    private readonly IOneWayBindableValue<int> unlinked;

    /// <summary>Creates the two values, and attaches a handler to one of them.</summary>
    public BindableLinkBenchmarks()
    {
        this.linked = this.factory.CreateOneWay(this.cell);
        this.linked.PropertyChanged += Handler;
        this.unlinked = this.factory.CreateOneWay(this.cell);
    }

    /// <summary>A read of the cached value, with a handler attached.</summary>
    [Benchmark(Baseline = true, Description = "Value, a handler")]
    public int ReadWithAHandler() => this.linked.Value;

    /// <summary>A read that samples the cell, with no handler.</summary>
    [Benchmark(Description = "Value, no handler")]
    public int ReadWithNoHandler() => this.unlinked.Value;

    /// <summary>The attach and the detach of the only handler: one link and one unlink.</summary>
    [Benchmark(Description = "+= and -= of the only handler")]
    public void AttachAndDetachTheOnlyHandler()
    {
        this.unlinked.PropertyChanged += Handler;
        this.unlinked.PropertyChanged -= Handler;
    }

    /// <summary>A value that is created and disposed with no handler.</summary>
    [Benchmark(Description = "Create and Dispose, no handler")]
    public void CreateAndDisposeWithNoHandler() => this.factory.CreateOneWay(this.cell).Dispose();

    /// <summary>A value that is created, gets one handler, and is disposed: one link.</summary>
    [Benchmark(Description = "Create, +=, Dispose")]
    public void CreateAttachAndDispose()
    {
        IOneWayBindableValue<int> value = this.factory.CreateOneWay(this.cell);
        value.PropertyChanged += Handler;
        value.Dispose();
    }
}
