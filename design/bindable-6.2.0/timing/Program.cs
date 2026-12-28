using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using SodaFlow;
using SodaFlow.Bindable.ObjectModel;

// One process measures each path once per round, after a warm-up. Output: path<TAB>ns/op<TAB>bytes/op.
internal static class Program
{
    private static int Main(string[] args)
    {
        bool copies = args.Length > 0 && args[0] == "copies";
        int ops = args.Length > 1 ? int.Parse(args[1]) : 20000;
        Thread.CurrentThread.Priority = ThreadPriority.Highest;
        PumpContext context = new(copies);
        SynchronizationContext.SetSynchronizationContext(context);
        SynchronizationContextBindingScheduler scheduler = new(context);
        BindableFactory factory = new(scheduler);
        List<(string Name, Action Op)> paths = Paths.Make(factory, scheduler, context);
        if (args.Length > 2) paths = paths.FindAll(p => p.Name.Contains(args[2]));
        int reps = args.Length > 3 ? int.Parse(args[3]) : 5;

        // Warm-up: tiering and PGO.
        for (int w = 0; w < 4; w++)
        {
            foreach ((string _, Action op) in paths)
            {
                for (int i = 0; i < 30000; i++) op();
            }
            Thread.Sleep(50);
        }

        foreach ((string name, Action op) in paths)
        {
            double best = double.MaxValue;
            long bytes = 0;
            for (int rep = 0; rep < reps; rep++)
            {
                GC.Collect();
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < ops; i++) op();
                long end = Stopwatch.GetTimestamp();
                bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / ops;
                double ns = (end - start) * 1e9 / Stopwatch.Frequency / ops;
                best = Math.Min(best, ns);
            }
            Console.WriteLine($"{name}\t{best:F1}\t{bytes}");
        }
        return 0;
    }
}

internal sealed class PumpContext : SynchronizationContext
{
    private readonly Queue<(SendOrPostCallback, object?)> items;
    private readonly bool copies;
    private readonly PumpContext? original;

    public PumpContext(bool copies) { this.copies = copies; this.items = new Queue<(SendOrPostCallback, object?)>(64); }
    private PumpContext(PumpContext original) { this.copies = original.copies; this.items = original.items; this.original = original; }

    public override void Post(SendOrPostCallback d, object? state) => this.items.Enqueue((d, state));
    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

    public void RunAll()
    {
        Queue<(SendOrPostCallback, object?)> q = this.items;
        while (q.Count > 0)
        {
            (SendOrPostCallback d, object? s) = q.Dequeue();
            if (this.copies)
            {
                SynchronizationContext? outer = Current;
                SetSynchronizationContext(new PumpContext(this.original ?? this));
                try { d(s); } finally { SetSynchronizationContext(outer); }
            }
            else
            {
                d(s);
            }
        }
    }
}

internal static class Paths
{
    internal static List<(string, Action)> Make(BindableFactory f, IBindingScheduler scheduler, PumpContext ctx)
    {
        List<(string, Action)> list = new();
        PropertyChangedEventHandler bound = static (_, _) => { };

        // 1. One-way update.
        {
            CellSink<int> c = Cell.CreateSink(0);
            IOneWayBindableValue<int> v = f.CreateOneWay(c); v.PropertyChanged += bound; Keep(v);
            int n = 0;
            list.Add(("one-way update", () => { c.Send(++n); ctx.RunAll(); }));
        }
        // 2. Two-way update.
        {
            CellSink<int> c = Cell.CreateSink(0);
            ITwoWayBindableValue<int> v = f.CreateTwoWay(c); v.PropertyChanged += bound; Keep(v);
            int n = 0;
            list.Add(("two-way update", () => { c.Send(++n); ctx.RunAll(); }));
        }
        // 3. Two-way write of the view.
        {
            CellSink<int> c = Cell.CreateSink(0);
            ITwoWayBindableValue<int> v = f.CreateTwoWay(c); v.PropertyChanged += bound; Keep(v);
            int n = 0;
            list.Add(("two-way write", () => { v.Value = ++n; ctx.RunAll(); }));
        }
        // 4. A pair in one transaction: a one-way value, then a two-way value (posted in that order).
        {
            CellSink<int> c = Cell.CreateSink(0);
            CellSink<int> d = Cell.CreateSink(0);
            IOneWayBindableValue<int> a = f.CreateOneWay(c); a.PropertyChanged += bound; Keep(a);
            ITwoWayBindableValue<int> b = f.CreateTwoWay(d); b.PropertyChanged += bound; Keep(b);
            int n = 0;
            list.Add(("pair in one transaction", () => { n++; Transaction.RunVoid(() => { c.Send(n); d.Send(n); }); ctx.RunAll(); }));
        }
        // 5. A mixed batch: a two-way value posted before a one-way value (the batch reorders it).
        {
            CellSink<int> c = Cell.CreateSink(0);
            ITwoWayBindableValue<int> b = f.CreateTwoWay(c); b.PropertyChanged += bound; Keep(b);
            IOneWayBindableValue<int> a = f.CreateOneWay(c.Map(static x => x + 1)); a.PropertyChanged += bound; Keep(a);
            int n = 0;
            list.Add(("mixed batch (two-way, then one-way)", () => { c.Send(++n); ctx.RunAll(); }));
        }
        // 6. 20 one-way values in one transaction.
        {
            CellSink<int> c = Cell.CreateSink(0);
            for (int i = 0; i < 20; i++) { IOneWayBindableValue<int> v = f.CreateOneWay(c); v.PropertyChanged += bound; Keep(v); }
            int n = 0;
            list.Add(("20 one-way values", () => { c.Send(++n); ctx.RunAll(); }));
        }
        // 7. A one-way value with a ListenOn handler on the same cell (the bindable listens first).
        {
            CellSink<int> c = Cell.CreateSink(0);
            IOneWayBindableValue<int> v = f.CreateOneWay(c); v.PropertyChanged += bound; Keep(v);
            int seen = 0;
            Keep(c.ListenOn(scheduler: scheduler, handler: x => seen = x));
            int n = 0;
            list.Add(("one-way with ListenOn", () => { c.Send(++n); ctx.RunAll(); }));
        }
        // 8. A list and a selection in one transaction; the control answers the list with -1.
        {
            CellSink<int> listCell = Cell.CreateSink(0);
            CellSink<int> selectedCell = Cell.CreateSink(0);
            IOneWayBindableValue<int> list1 = f.CreateOneWay(listCell); Keep(list1);
            ITwoWayBindableValue<int> sel = f.CreateTwoWay(selectedCell); sel.PropertyChanged += bound; Keep(sel);
            list1.PropertyChanged += (_, _) => sel.Value = -1;
            int n = 0;
            list.Add(("answer of a control (list + selection)", () => { n++; Transaction.RunVoid(() => { listCell.Send(n); selectedCell.Send(n); }); ctx.RunAll(); }));
        }
        return list;
    }

    private static readonly List<object> Kept = new();
    private static void Keep(object o) => Kept.Add(o);
}
