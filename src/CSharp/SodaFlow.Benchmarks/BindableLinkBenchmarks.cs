using System;
using System.Collections.Generic;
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
///         The first handler posts a batch with the link of the value, and the last
///         handler posts one with the unlink. BindingScheduler.Immediate runs each
///         post in the call. Thus, an attach and a detach of the only handler measure one link
///         and one unlink. A value that is created and disposed with no handler never
///         links. Its construction takes a sample of the cell, which a read while the
///         link is in the queue gives.
///     </para>
///     <para>
///         A view can show or hide many bindings in one turn of its message loop.
///         The case with a queue attaches a handler to each of
///         <see cref="ManyValues" /> values through a scheduler that queues its posts.
///         It then runs the queue, detaches each handler, and runs the queue again.
///         The links and unlinks that wait on one scheduler go in one batch. Thus, the
///         queue gets one post for the attaches, and one for the detaches.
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
    /// <summary>The count of the values of the case with a queue.</summary>
    private const int ManyValues = 1000;

    private static readonly PropertyChangedEventHandler Handler = static (_, _) => { };

    private readonly CellSink<int> cell = Cell.CreateSink(1);
    private readonly BindableFactory factory = new(BindingScheduler.Immediate);
    private readonly IOneWayBindableValue<int> linked;
    private readonly Queue queue = new();
    private readonly IOneWayBindableValue<int>[] queued;
    private readonly IOneWayBindableValue<int> unlinked;

    /// <summary>
    ///     Creates the two values, and attaches a handler to one of them. Creates the
    ///     values of the case with a queue, each over a map of its own cell, in one
    ///     transaction.
    /// </summary>
    public BindableLinkBenchmarks()
    {
        this.linked = this.factory.CreateOneWay(this.cell);
        this.linked.PropertyChanged += Handler;
        this.unlinked = this.factory.CreateOneWay(this.cell);

        BindableFactory queuing = new(this.queue);

        this.queued = Transaction.Run(() =>
        {
            IOneWayBindableValue<int>[] values = new IOneWayBindableValue<int>[ManyValues];

            for (int i = 0; i < values.Length; i++)
            {
                values[i] = queuing.CreateOneWay(Cell.CreateSink(i).Map(static value => value + 1));
            }

            return values;
        });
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

    /// <summary>
    ///     Attaches a handler to each of <see cref="ManyValues" /> values through a
    ///     queue, and runs the queue. Then detaches each handler, and runs the queue.
    /// </summary>
    [Benchmark(Description = "+= and -= on 1,000 values, through a queue")]
    public void AttachAndDetachManyThroughAQueue()
    {
        foreach (IOneWayBindableValue<int> value in this.queued)
        {
            value.PropertyChanged += Handler;
        }

        this.queue.RunAll();

        foreach (IOneWayBindableValue<int> value in this.queued)
        {
            value.PropertyChanged -= Handler;
        }

        this.queue.RunAll();
    }

    /// <summary>A value that is created, gets one handler, and is disposed: one link.</summary>
    [Benchmark(Description = "Create, +=, Dispose")]
    public void CreateAttachAndDispose()
    {
        IOneWayBindableValue<int> value = this.factory.CreateOneWay(this.cell);
        value.PropertyChanged += Handler;
        value.Dispose();
    }

    // Holds each post until the case runs the queue, as a message loop does.
    private sealed class Queue : IBindingScheduler
    {
        private readonly List<Action> actions = [];

        public bool CheckAccess() => true;

        public void Post(Action action) => this.actions.Add(action);

        internal void RunAll()
        {
            // An action can post again, thus each round takes the actions that wait.
            while (this.actions.Count > 0)
            {
                Action[] waiting = [.. this.actions];
                this.actions.Clear();

                foreach (Action action in waiting)
                {
                    action();
                }
            }
        }
    }
}
