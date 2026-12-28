using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using SodaFlow;
using SodaFlow.Bindable.ObjectModel;

// A context with a queue. A dialog runs the items that wait before each input, as a message loop does.
internal enum Copies { None, ForEach }

internal sealed class Pump : SynchronizationContext
{
    private readonly Queue<(SendOrPostCallback, object?)> items = new();
    internal readonly Copies Mode;
    private readonly Pump? root;
    internal bool Refuse;
    internal int Posts; internal Action? BeforePost;
    internal Pump(Copies mode, Pump? root = null) { this.Mode = mode; this.root = root; }
    private Pump Root => this.root ?? this;
    public override SynchronizationContext CreateCopy() => this;
    public override void Post(SendOrPostCallback d, object? state)
    {
        Pump r = this.Root; r.BeforePost?.Invoke();
        if (r.Refuse) throw new InvalidOperationException("refused");
        lock (r.items) { r.items.Enqueue((d, state)); r.Posts++; }
    }
    internal bool RunNext()
    {
        (SendOrPostCallback, object?) item;
        lock (this.items) { if (this.items.Count == 0) return false; item = this.items.Dequeue(); }
        this.Within(() => item.Item1(item.Item2));
        return true;
    }
    internal void Within(Action a)
    {
        SynchronizationContext? before = Current;
        SetSynchronizationContext(this.Mode == Copies.None ? this : new Pump(this.Mode, this));
        try { a(); } finally { SetSynchronizationContext(before); }
    }
    internal void RunAll() { while (this.RunNext()) { } }
    internal void Dialog(params Action[] inputs) => this.Within(() =>
    {
        foreach (Action input in inputs) { this.RunAll(); input(); }
        if (inputs.Length == 0) this.RunAll();
    });
}

internal static class Program
{
    private static string Try(Action a) { try { a(); return "no throw"; } catch (Exception e) { return e.GetType().Name + ": " + e.Message.Split('\n')[0]; } }

    // A second dialog, opened by a waiting ListenOn handler while a job with a list and a selection starts.
    private static void NestedOrder(Copies copies, bool questionFirst)
    {
        Pump pump = new(copies);
        SynchronizationContextBindingScheduler scheduler = new(pump);
        BindableFactory factory = new(scheduler);
        CellSink<int> openCellSink = Cell.CreateSink(0);
        CellSink<string> itemsCellSink = Cell.CreateSink("items0");
        CellSink<string> selectedCellSink = Cell.CreateSink("sel0");
        StreamSink<int> eventStreamSink = SodaFlow.Stream.CreateSink<int>();
        CellSink<int> laterCellSink = Cell.CreateSink(0);
        List<string> log = new();
        using IOneWayBindableValue<int> openValue = factory.CreateOneWay(openCellSink);
        using ITwoWayBindableValue<string> selectedValue = factory.CreateTwoWay(selectedCellSink);
        using IOneWayBindableValue<string> itemsValue = factory.CreateOneWay(itemsCellSink);
        using IOneWayBindableValue<int> laterValue = factory.CreateOneWay(laterCellSink);
        using IListener listener = eventStreamSink.ListenOn(scheduler, v =>
        {
            log.Add("handler " + v);
            if (v == 1) pump.Dialog();
            log.Add("handler end " + v);
        });
        openValue.PropertyChanged += (_, _) => { log.Add("open " + openValue.Value); if (openValue.Value == 1) { pump.Dialog(); } log.Add("open end"); };
        selectedValue.PropertyChanged += (_, _) => log.Add("selected " + selectedValue.Value);
        itemsValue.PropertyChanged += (_, _) => log.Add("items " + itemsValue.Value);
        laterValue.PropertyChanged += (_, _) => log.Add("later " + laterValue.Value);
        // O: a refresh that opens a dialog, and a handler that opens a dialog.
        Transaction.RunVoid(() => { openCellSink.Send(1); eventStreamSink.Send(1); });
        // N: the selection before the list, and a handler.
        Transaction.RunVoid(() => { selectedCellSink.Send("sel1"); itemsCellSink.Send("items1"); eventStreamSink.Send(2); });
        // M: a job after N.
        if (!questionFirst) laterCellSink.Send(1);
        string r = Try(pump.RunAll);
        Console.WriteLine($"  thrown: {r}");
        Try(pump.RunAll);
        Console.WriteLine("  log: " + string.Join(", ", log));
        log.Clear();
        laterCellSink.Send(5); selectedCellSink.Send("sel5"); itemsCellSink.Send("items5");
        Try(pump.RunAll); Try(pump.RunAll);
        Console.WriteLine($"  after: {string.Join(", ", log)}  later={laterValue.Value} (cell {laterCellSink.Sample()}) selected={selectedValue.Value} items={itemsValue.Value}");
    }

    // An item of the application that waits behind the job writes the text in the dialog, before the question.
    private static void ForeignItem(Copies copies, bool sameJob)
    {
        Pump pump = new(copies);
        SynchronizationContextBindingScheduler scheduler = new(pump);
        BindableFactory factory = new(scheduler);
        CellSink<int> openCellSink = Cell.CreateSink(0);
        CellSink<string> textCellSink = Cell.CreateSink("old");
        List<string> graph = new();
        using IListener graphListener = textCellSink.Updates().Listen(graph.Add);
        using IOneWayBindableValue<int> openValue = factory.CreateOneWay(openCellSink);
        using ITwoWayBindableValue<string> textValue = factory.CreateTwoWay(textCellSink);
        openValue.PropertyChanged += (_, _) => pump.Dialog();
        if (sameJob) Transaction.RunVoid(() => { openCellSink.Send(1); textCellSink.Send("graph"); });
        else openCellSink.Send(1);
        pump.Post(_ => textValue.Value = "loaded", null);
        if (!sameJob) textCellSink.Send("graph");
        pump.RunAll();
        Console.WriteLine($"  graph got [{string.Join(", ", graph)}], cell={textCellSink.Sample()}, value={textValue.Value}");
    }

    // Code of the application, not a control, writes in a handler of a value.
    private static void CodeWrite(Copies copies)
    {
        Pump pump = new(copies);
        BindableFactory factory = new(new SynchronizationContextBindingScheduler(pump));
        CellSink<int> customerCellSink = Cell.CreateSink(0);
        CellSink<string> noteCellSink = Cell.CreateSink("old");
        List<string> graph = new();
        using IListener graphListener = noteCellSink.Updates().Listen(graph.Add);
        using IOneWayBindableValue<int> customerValue = factory.CreateOneWay(customerCellSink);
        using ITwoWayBindableValue<string> noteValue = factory.CreateTwoWay(noteCellSink);
        customerValue.PropertyChanged += (_, _) => noteValue.Value = "code " + customerValue.Value;
        Transaction.RunVoid(() => { customerCellSink.Send(1); noteCellSink.Send("graph"); });
        pump.RunAll();
        Console.WriteLine($"  graph got [{string.Join(", ", graph)}], cell={noteCellSink.Sample()}, value={noteValue.Value}");
    }

    private sealed class Window
    {
        private readonly byte[] big = new byte[100];
        internal void OnChanged(object? s, PropertyChangedEventArgs e) => GC.KeepAlive(this.big);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Subscribe(INotifyPropertyChanged value, Action raise)
    {
        Window window = new();
        value.PropertyChanged += window.OnChanged;
        raise();
        value.PropertyChanged -= window.OnChanged;
        return new WeakReference(window);
    }

    private static void HandlerLeak(Copies copies)
    {
        Pump pump = new(copies);
        SynchronizationContextBindingScheduler scheduler = new(pump);
        BindableFactory factory = new(scheduler);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        IOneWayBindableValue<int> value = factory.CreateOneWay(valueCellSink);
        IListener listener = valueCellSink.Updates().ListenOn(scheduler, _ => { });
        value.PropertyChanged += (_, _) => { };
        WeakReference window = Subscribe(value, () => { valueCellSink.Send(1); pump.RunAll(); });
        for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        Console.WriteLine($"  the closed window is alive: {window.IsAlive}");
        GC.KeepAlive(value); GC.KeepAlive(listener); GC.KeepAlive(valueCellSink);
    }

    // A refresh throws, and the ListenOn handler of the same transaction opens a dialog.
    private static void LateThrow(Copies copies)
    {
        Pump pump = new(copies);
        SynchronizationContextBindingScheduler scheduler = new(pump);
        BindableFactory factory = new(scheduler);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> log = new();
        using IOneWayBindableValue<int> value = factory.CreateOneWay(valueCellSink);
        using IListener listener = valueCellSink.Updates().ListenOn(scheduler, _ =>
        {
            log.Add("dialog opens"); pump.Dialog(); log.Add("dialog closes"); });
        value.PropertyChanged += (_, _) => throw new InvalidOperationException("binding");
        valueCellSink.Send(1);
        for (int i = 0; i < 5; i++) { try { while (pump.RunNext()) { } break; } catch (Exception e) { log.Add("host sees " + e.GetType().Name); } }
        Console.WriteLine("  " + string.Join(", ", log));
    }

    private static void TwoThrows()
    {
        Pump pump = new(Copies.None);
        SynchronizationContextBindingScheduler scheduler = new(pump);
        BindableFactory factory = new(scheduler);
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        List<string> log = new();
        using IOneWayBindableValue<int> value = factory.CreateOneWay(valueCellSink);
        using IOneWayBindableValue<int> otherValue = factory.CreateOneWay(valueCellSink);
        using IListener listener = valueCellSink.Updates().ListenOn(scheduler, v => { log.Add("handler " + v); if (v == 1) throw new ArgumentException("handler"); });
        value.PropertyChanged += (_, _) => { if (value.Value == 1) throw new InvalidOperationException("binding"); };
        otherValue.PropertyChanged += (_, _) => log.Add("other " + otherValue.Value);
        for (int v = 1; v <= 3; v++)
        {
            valueCellSink.Send(v);
            for (int i = 0; i < 5; i++) { try { while (pump.RunNext()) { } break; } catch (Exception e) { log.Add("host sees " + e.GetType().Name); } }
        }
        Console.WriteLine("  " + string.Join(", ", log));
    }

    // Each context instance is shared by its priority and is not a copy for each item, and two schedulers take turns.
    private sealed class SharedContext : SynchronizationContext
    {
        internal readonly Queue<(SharedContext, SendOrPostCallback, object?)> Items;
        private readonly SharedContext? runsAs;
        internal SharedContext(Queue<(SharedContext, SendOrPostCallback, object?)> items, SharedContext? runsAs = null) { this.Items = items; this.runsAs = runsAs; }
        public override void Post(SendOrPostCallback d, object? state) => this.Items.Enqueue((this.runsAs ?? this, d, state));
        internal static void RunAll(Queue<(SharedContext, SendOrPostCallback, object?)> items)
        {
            while (items.Count > 0)
            {
                (SharedContext c, SendOrPostCallback d, object? s) = items.Dequeue();
                SynchronizationContext? before = Current;
                SetSynchronizationContext(c);
                try { d(s); } finally { SetSynchronizationContext(before); }
            }
        }
    }

    private static void SharedInstances()
    {
        Queue<(SharedContext, SendOrPostCallback, object?)> items = new();
        SharedContext normal = new(items), background = new(items);
        // The application made its own context object, as "new AvaloniaSynchronizationContext()" does.
        SynchronizationContextBindingScheduler scheduler = new(new SharedContext(items, normal));
        SynchronizationContextBindingScheduler lowScheduler = new(background);
        CellSink<int> openCellSink = Cell.CreateSink(0), otherCellSink = Cell.CreateSink(0);
        CellSink<string> textCellSink = Cell.CreateSink("old");
        List<string> graph = new();
        using IListener graphListener = textCellSink.Updates().Listen(graph.Add);
        using IOneWayBindableValue<int> openValue = new BindableFactory(scheduler).CreateOneWay(openCellSink);
        using ITwoWayBindableValue<string> textValue = new BindableFactory(scheduler).CreateTwoWay(textCellSink);
        using IOneWayBindableValue<int> otherValue = new BindableFactory(lowScheduler).CreateOneWay(otherCellSink);
        openValue.PropertyChanged += (_, _) => { SharedContext.RunAll(items); textValue.Value = "typed"; };
        otherCellSink.Send(1);
        SharedContext.RunAll(items);
        Transaction.RunVoid(() => { openCellSink.Send(1); textCellSink.Send("graph"); });
        SharedContext.RunAll(items);
        Console.WriteLine($"  graph got [{string.Join(", ", graph)}], cell={textCellSink.Sample()}, value={textValue.Value}");
    }

    private sealed class Box { internal readonly int V; internal Box(int v) { this.V = v; } }

    private static void Identity()
    {
        Pump pump = new(Copies.None);
        BindableFactory factory = new(new SynchronizationContextBindingScheduler(pump));
        IEqualityComparer<Box> comparer = ReferenceComparer.Instance;
        void Check(string name, Func<CellSink<int>, Cell<Box>> make)
        {
            CellSink<int> sourceCellSink = Cell.CreateSink(0);
            Cell<Box> cell = make(sourceCellSink);
            StreamSink<Box> editsStreamSink = SodaFlow.Stream.CreateSink<Box>();
            using ITwoWayBindableValue<Box> value = factory.CreateTwoWay(cell, editsStreamSink, comparer);
            string r = ReferenceEquals(value.Value, cell.Sample()) ? "same" : "DIFFERENT";
            for (int i = 1; i < 4; i++) { sourceCellSink.Send(i); pump.RunAll(); r += ReferenceEquals(value.Value, cell.Sample()) && value.Value.V == i ? " same" : $" DIFFERENT({value.Value.V},{cell.Sample().V})"; }
            try { Transaction.RunVoid(() => { sourceCellSink.Send(9); throw new InvalidOperationException(); }); } catch (InvalidOperationException) { }
            pump.RunAll(); r += ReferenceEquals(value.Value, cell.Sample()) ? " same" : " DIFFERENT";
            using IListener bad = sourceCellSink.Updates().Listen(_ => throw new InvalidOperationException("listener"));
            Try(() => sourceCellSink.Send(10)); pump.RunAll(); r += ReferenceEquals(value.Value, cell.Sample()) ? $" same({cell.Sample().V})" : $" DIFFERENT({value.Value.V},{cell.Sample().V})";
            Console.WriteLine($"  {name}: {r}");
        }
        Check("map", c => c.Map(v => new Box(v)));
        Check("lift", c => c.Lift(c.Map(v => v), (a, _) => new Box(a)));
        Check("hold", c => c.Updates().Map(v => new Box(v)).Hold(new Box(0)));
        Check("holdlazy", c => c.Updates().Map(v => new Box(v)).HoldLazy(c.Map(v => new Box(v)).SampleLazy()));
        Check("switchc", c => { Cell<Box> a = c.Map(v => new Box(v)), b = c.Map(v => new Box(v)); return c.Map(v => v % 2 == 0 ? a : b).SwitchC(); });
        Check("switchc new cells", c => c.Map(v => Cell.Constant(new Box(v))).SwitchC());
        Check("loop", c => Cell.Loop<Box>().WithoutCaptures(loop => c.Updates().Snapshot(loop, (v, old) => new Box(v)).Hold(new Box(0))));
        Check("calm", c => c.Map(v => new Box(v)).Calm(comparer));
        // The bindable and an update in one transaction, before and after the send.
        foreach (bool sendFirst in new[] { true, false })
        {
            CellSink<int> sourceCellSink = Cell.CreateSink(0); Cell<Box> cell = sourceCellSink.Map(v => new Box(v));
            ITwoWayBindableValue<Box> value = null!;
            Transaction.RunVoid(() => { if (sendFirst) sourceCellSink.Send(1); value = factory.CreateTwoWay(cell, SodaFlow.Stream.CreateSink<Box>(), comparer); if (!sendFirst) sourceCellSink.Send(1); });
            int before = value.Value.V; pump.RunAll();
            Console.WriteLine($"  same transaction sendFirst={sendFirst}: {before} then {value.Value.V}, same={ReferenceEquals(value.Value, cell.Sample())}");
        }
    }

    private sealed class ReferenceComparer : IEqualityComparer<Box>
    {
        internal static readonly ReferenceComparer Instance = new();
        public bool Equals(Box? a, Box? b) => ReferenceEquals(a, b);
        public int GetHashCode(Box b) => RuntimeHelpers.GetHashCode(b);
    }

    // Random jobs, dialogs, and inputs. A typed text must reach the graph in all conditions, and each handler gets
    // each value one time in sequence.
    private static void Fuzz(Copies copies, int seeds)
    {
        int lost = 0, wrongOrder = 0, wrongEnd = 0, thrown = 0; string? first = null; string? firstError = null; int typedCount = 0; int lostThrown = 0;
        for (int seed = 0; seed < seeds; seed++)
        {
            Random random = new(seed);
            Pump pump = new(copies);
            SynchronizationContextBindingScheduler[] schedulers = { new(pump), new(pump) };
            CellSink<int>[] openCellSinks = Enumerable.Range(0, 3).Select(_ => Cell.CreateSink(0)).ToArray();
            CellSink<string>[] textCellSinks = Enumerable.Range(0, 2).Select(_ => Cell.CreateSink("t")).ToArray();
            StreamSink<int>[] eventStreamSinks = Enumerable.Range(0, 2).Select(_ => SodaFlow.Stream.CreateSink<int>()).ToArray();
            HashSet<string> graph = new();
            List<IDisposable> keep = new();
            List<int>[] got = { new(), new() }; int[] sent = { 0, 0 }; int next = 0; int depth = 0; int budget = 40;
            ITwoWayBindableValue<string>[] textValues = new ITwoWayBindableValue<string>[2];
            void SendRandom()
            {
                int mask = random.Next(1, 128); if (budget-- <= 0) return;
                int[] parts = Enumerable.Range(0, 7).OrderBy(_ => random.Next()).ToArray();
                Transaction.RunVoid(() =>
                {
                    foreach (int p in parts)
                    {
                        if ((mask & (1 << p)) == 0) continue;
                        if (p < 3) openCellSinks[p].Send(++next);
                        else if (p < 5) textCellSinks[p - 3].Send("graph" + ++next);
                        else eventStreamSinks[p - 5].Send(++sent[p - 5]);
                    }
                });
            }
            List<string> typed = new();
            void MaybeDialog()
            {
                if (depth >= 4 || random.Next(3) != 0) return;
                depth++;
                pump.Dialog(Enumerable.Range(0, random.Next(0, 4)).Select(_ => (Action)(() =>
                {
                    if (random.Next(2) == 0) SendRandom();
                    if (random.Next(2) == 0) { string t = "typed" + ++next; typed.Add(t); textValues[random.Next(2)].Value = t; }
                    if (random.Next(3) == 0) SendRandom();
                })).ToArray());
                depth--;
            }
            for (int i = 0; i < 3; i++) { IOneWayBindableValue<int> v = new BindableFactory(schedulers[i % 2]).CreateOneWay(openCellSinks[i]); v.PropertyChanged += (_, _) => MaybeDialog(); v.PropertyChanged += (_, _) => MaybeDialog(); keep.Add(v); }
            for (int i = 0; i < 2; i++) { int k = i; textValues[i] = new BindableFactory(schedulers[i]).CreateTwoWay(textCellSinks[i]); textValues[i].PropertyChanged += (_, _) => MaybeDialog(); keep.Add(textValues[i]); keep.Add(textCellSinks[i].Updates().Listen(v => graph.Add(v))); keep.Add(eventStreamSinks[i].ListenOn(schedulers[i], v => { got[k].Add(v); MaybeDialog(); })); }
            string? error = null;
            for (int i = 0; i < 4; i++) { for (int j = random.Next(1, 4); j > 0; j--) SendRandom(); for (int g = 0; g < 50; g++) { try { pump.RunAll(); break; } catch (Exception e) { error ??= e.GetType().Name + e.StackTrace; } } depth = 0; }
            typedCount += typed.Count;
            if (error != null) { thrown++; firstError ??= $"seed {seed}: {error.Split('\n')[0]}"; keep.ForEach(k => k.Dispose()); foreach (string t in typed) if (!graph.Contains(t)) lostThrown++; continue; }
            foreach (string t in typed) if (!graph.Contains(t)) { lost++; first ??= $"seed {seed} lost {t}"; }
            if (error != null) { thrown++; firstError ??= $"seed {seed}: {error}"; }
            for (int i = 0; i < 2; i++) { if (!got[i].SequenceEqual(Enumerable.Range(1, sent[i]))) { wrongOrder++; first ??= $"seed {seed} handler {i} got {string.Join(" ", got[i])} of {sent[i]}"; } if (textValues[i].Value != textCellSinks[i].Sample()) wrongEnd++; }
            keep.ForEach(k => k.Dispose());
        }
        Console.WriteLine($"  {copies}: seeds {seeds}, typed {typedCount}, lost {lost}, handler sequence wrong {wrongOrder}, end value wrong {wrongEnd}, runs with a throw {thrown} (not in the counts, lost there {lostThrown}); {first}\n  {firstError}");
    }

    private static void Concurrency(Copies copies, int seconds)
    {
        // Two binding threads, each with two schedulers, and three threads that send.
        int errors = 0; string? sample = null; bool stop = false; long total = 0;
        CellSink<int>[] cellSinks = Enumerable.Range(0, 6).Select(_ => Cell.CreateSink(0)).ToArray();
        List<(int[] Got, int[] Bad)> stats = new(); List<Thread> ui = new(); object gate = new();
        using CountdownEvent ready = new(2);
        List<Action> finals = new(); 
        for (int t = 0; t < 2; t++)
        {
            Thread thread = new(() =>
            {
                Pump pump = new(copies);
                pump.Within(() => { });
                SynchronizationContextBindingScheduler s1 = new(pump), s2 = new(pump);
                int[] last = new int[6]; int bad = 0; List<IDisposable> keep = new(); List<ITwoWayBindableValue<int>> values = new(); List<IOneWayBindableValue<int>> ones = new();
                for (int i = 0; i < 6; i++)
                {
                    int k = i; IBindingScheduler s = i % 2 == 0 ? s1 : s2;
                    keep.Add(cellSinks[i].Updates().ListenOn(s, v => { if (v != last[k] + 1) { bad++; } last[k] = v; Interlocked.Increment(ref total); if (v % 997 == 0) throw new InvalidOperationException("x"); if (v % 501 == 0) pump.Dialog(); }));
                    ITwoWayBindableValue<int> two = new BindableFactory(s).CreateTwoWay(cellSinks[i], SodaFlow.Stream.CreateSink<int>()); values.Add(two); keep.Add(two);
                    IOneWayBindableValue<int> one = new BindableFactory(s).CreateOneWay(cellSinks[i]); ones.Add(one); keep.Add(one);
                    int seen = 0; two.PropertyChanged += (_, _) => { if (two.Value < seen) bad++; seen = two.Value; if (two.Value % 701 == 0) pump.Dialog(); };
                    int seen1 = 0; one.PropertyChanged += (_, _) => { if (one.Value < seen1) bad++; seen1 = one.Value; if (one.Value % 703 == 0) pump.Dialog(); };
                }
                ready.Signal();
                while (!Volatile.Read(ref stop)) { try { if (!pump.RunNext()) Thread.Yield(); } catch (Exception e) when (e is InvalidOperationException or AggregateException) { } catch (Exception e) { lock (gate) { errors++; sample ??= e.ToString(); } } }
                for (int g = 0; g < 1000; g++) { try { pump.RunAll(); break; } catch (Exception) { } }
                lock (gate) { errors += bad; for (int i = 0; i < 6; i++) { int c = cellSinks[i].Sample(); if (values[i].Value != c || ones[i].Value != c || last[i] != c) { errors++; sample ??= $"end {i}: cell {c} two {values[i].Value} one {ones[i].Value} handler {last[i]}"; } } keep.ForEach(k => k.Dispose()); }
            }); thread.Start(); ui.Add(thread);
        }
        ready.Wait();
        bool sendStop = false;
        Thread[] senders = Enumerable.Range(0, 3).Select(n => new Thread(() =>
        {
            Random random = new(n); int a = 0, b = 0;
            while (!Volatile.Read(ref sendStop)) { if (random.Next(2) == 0) { Transaction.RunVoid(() => { cellSinks[n * 2].Send(++a); cellSinks[n * 2 + 1].Send(++b); }); } else cellSinks[n * 2].Send(++a); if (random.Next(20) == 0) Thread.Sleep(1); }
        })).ToArray();
        foreach (Thread s in senders) s.Start(); Thread.Sleep(seconds * 1000); Volatile.Write(ref sendStop, true); foreach (Thread s in senders) s.Join();
        Volatile.Write(ref stop, true); foreach (Thread u in ui) u.Join();
        Console.WriteLine($"  {copies}: handler calls {total}, errors {errors} {sample}");
    }

    // One item at a time, each on another thread of the pool.
    private sealed class ManyThreads : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback, object?)> items = new(); private bool running; internal int Threads; private int lastThread;
        internal readonly List<Exception> Failures = new();
        public override void Post(SendOrPostCallback d, object? s) { lock (this.items) { this.items.Enqueue((d, s)); if (this.running) return; this.running = true; } this.Next(); }
        private void Next() => new Thread(() =>
        {
            (SendOrPostCallback, object?) i; lock (this.items) i = this.items.Dequeue();
            if (this.lastThread != Environment.CurrentManagedThreadId) this.Threads++; this.lastThread = Environment.CurrentManagedThreadId;
            SetSynchronizationContext(this); try { i.Item1(i.Item2); } catch (Exception e) { this.Failures.Add(e); }
            lock (this.items) { if (this.items.Count == 0) { this.running = false; return; } } this.Next();
        }).Start();
        internal bool Idle { get { lock (this.items) return !this.running; } }
    }

    private static void ManyThreadsCase()
    {
        ManyThreads context = new(); SynchronizationContextBindingScheduler scheduler = new(context); BindableFactory factory = new(scheduler);
        CellSink<int> aCellSink = Cell.CreateSink(0), bCellSink = Cell.CreateSink(0); List<int> got = new(), got2 = new();
        using IOneWayBindableValue<int> one = factory.CreateOneWay(aCellSink); using ITwoWayBindableValue<int> two = factory.CreateTwoWay(bCellSink);
        using IListener l1 = aCellSink.Updates().ListenOn(scheduler, got.Add); using IListener l2 = bCellSink.Updates().ListenOn(scheduler, got2.Add);
        int raised = 0; one.PropertyChanged += (_, _) => raised++; two.PropertyChanged += (_, _) => raised++; 
        for (int i = 1; i <= 2000; i++) { int v = i; Transaction.RunVoid(() => { bCellSink.Send(v); aCellSink.Send(v); }); }
        while (!context.Idle) Thread.Sleep(1);
        Console.WriteLine($"  threads {context.Threads}, handlers {got.SequenceEqual(Enumerable.Range(1, 2000))} {got2.SequenceEqual(Enumerable.Range(1, 2000))}, raised {raised}, failures {context.Failures.Count}, end one={two.Cell.Sample()}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] Leave(Pump pump, SynchronizationContextBindingScheduler scheduler, int kind)
    {
        CellSink<int> valueCellSink = Cell.CreateSink(0); object captured = new(); List<IDisposable> keep = new();
        IOneWayBindableValue<int> one = new BindableFactory(scheduler).CreateOneWay(valueCellSink);
        ITwoWayBindableValue<int> two = new BindableFactory(scheduler).CreateTwoWay(valueCellSink);
        one.PropertyChanged += (_, _) => { GC.KeepAlive(captured); if (kind == 3) throw new InvalidOperationException(); };
        IListener l = valueCellSink.Updates().ListenOn(scheduler, _ => GC.KeepAlive(captured));
        if (kind == 1) pump.Refuse = true;
        Try(() => Transaction.RunVoid(() => { valueCellSink.Send(1); if (kind == 2) throw new InvalidOperationException(); }));
        pump.Refuse = false;
        if (kind == 4) { one.Dispose(); two.Dispose(); }
        Try(pump.RunAll); Try(pump.RunAll);
        one.Dispose(); two.Dispose(); l.Dispose();
        return new[] { new WeakReference(captured), new WeakReference(one), new WeakReference(two), new WeakReference(valueCellSink) };
    }

    private static void ActionLeak()
    {
        Pump pump = new(Copies.None); SynchronizationContextBindingScheduler scheduler = new(pump);
        string[] names = { "run", "refused", "failed transaction", "handler throws", "disposed in the queue" };
        for (int kind = 0; kind < 5; kind++)
        {
            WeakReference[] r = Leave(pump, scheduler, kind);
            for (int i = 0; i < 4; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            Console.WriteLine($"  {names[kind]}: alive {string.Join(" ", r.Select(x => x.IsAlive))}");
        }
        GC.KeepAlive(scheduler);
    }

    private static void Refused()
    {
        Pump pump = new(Copies.None); SynchronizationContextBindingScheduler scheduler = new(pump); BindableFactory factory = new(scheduler);
        CellSink<int> valueCellSink = Cell.CreateSink(0); List<string> log = new();
        using IOneWayBindableValue<int> one = factory.CreateOneWay(valueCellSink); using ITwoWayBindableValue<int> two = factory.CreateTwoWay(valueCellSink);
        using IListener l = valueCellSink.Updates().ListenOn(scheduler, v => log.Add("handler " + v));
        one.PropertyChanged += (_, _) => log.Add("one " + one.Value); two.PropertyChanged += (_, _) => log.Add("two " + two.Value);
        pump.Refuse = true; log.Add(Try(() => valueCellSink.Send(1))); pump.Refuse = false; pump.RunAll();
        valueCellSink.Send(2); pump.RunAll(); Try(() => Transaction.RunVoid(() => { valueCellSink.Send(3); throw new InvalidOperationException(); })); pump.RunAll();
        valueCellSink.Send(4); pump.RunAll();
        Console.WriteLine("  " + string.Join(", ", log));
    }

    // Two handlers of one transaction each open a dialog.
    private static void TwoHandlers()
    {
        Pump pump = new(Copies.ForEach); SynchronizationContextBindingScheduler scheduler = new(pump);
        StreamSink<int> eventStreamSink = SodaFlow.Stream.CreateSink<int>(); List<string> log = new();
        using IListener a = eventStreamSink.ListenOn(scheduler, _ => { log.Add("box 1 opens"); pump.Dialog(() => log.Add("user closes box 1")); log.Add("box 1 closed"); });
        using IListener b = eventStreamSink.ListenOn(scheduler, _ => { log.Add("box 2 opens"); pump.Dialog(() => log.Add("user closes box 2")); log.Add("box 2 closed"); });
        eventStreamSink.Send(1); pump.RunAll(); Console.WriteLine("  " + string.Join(", ", log));
    }

    // Another thread sends the text, and its Post is slow. The user types before the item is in the queue.
    private static void SlowPost()
    {
        Pump pump = new(Copies.None); SynchronizationContextBindingScheduler scheduler = new(pump); BindableFactory factory = new(scheduler);
        CellSink<int> openCellSink = Cell.CreateSink(0); CellSink<string> textCellSink = Cell.CreateSink("old"); List<string> graph = new();
        using IListener graphListener = textCellSink.Updates().Listen(graph.Add);
        using IOneWayBindableValue<int> openValue = factory.CreateOneWay(openCellSink); using ITwoWayBindableValue<string> textValue = factory.CreateTwoWay(textCellSink);
        openValue.PropertyChanged += (_, _) => pump.Dialog(() => textValue.Value = "typed");
        openCellSink.Send(1);
        using ManualResetEventSlim inPost = new(); int ui = Environment.CurrentManagedThreadId;
        pump.BeforePost = () => { if (Environment.CurrentManagedThreadId != ui && !inPost.IsSet) { inPost.Set(); Thread.Sleep(300); } };
        Thread sender = new(() => textCellSink.Send("graph")); sender.Start(); inPost.Wait();
        pump.RunNext(); sender.Join(); pump.RunAll();
        Console.WriteLine($"  graph got [{string.Join(", ", graph)}], cell={textCellSink.Sample()}, value={textValue.Value}");
    }

    private static void Run(string name, Action a) { Console.WriteLine(name); string r = Try(a); if (r != "no throw") Console.WriteLine("  CASE THREW " + r); }

    private static void Main(string[] args)
    {
        Console.WriteLine($"{Environment.Version} {typeof(BindableFactory).Assembly.GetName().Version} {typeof(IBindingScheduler).Assembly.Location}");
        foreach (Copies c in new[] { Copies.None, Copies.ForEach })
        {
            Run($"== {c}: nested order, the question runs in the second dialog", () => NestedOrder(c, true));
            Run($"== {c}: nested order, a job runs in the second dialog", () => NestedOrder(c, false));
            Run($"== {c}: item of the application, same job", () => ForeignItem(c, true));
            Run($"== {c}: item of the application, selection in a later job", () => ForeignItem(c, false));
            Run($"== {c}: code writes in a handler", () => CodeWrite(c));
            Run($"== {c}: handler leak", () => HandlerLeak(c));
            Run($"== {c}: late throw", () => LateThrow(c));
        }
        Run("== two handlers open dialogs", TwoHandlers);
        Run("== slow post", SlowPost);
        Run("== two throws", TwoThrows);
        Run("== shared context instances", SharedInstances);
        Run("== identity", Identity);
        Run("== many threads", ManyThreadsCase);
        Run("== leaks", ActionLeak);
        Run("== refused", Refused);
        int seeds = args.Length > 0 ? int.Parse(args[0]) : 3000;
        Run("== fuzz", () => { Fuzz(Copies.None, seeds); Fuzz(Copies.ForEach, seeds); });
        Run("== concurrency", () => { Concurrency(Copies.None, 5); Concurrency(Copies.ForEach, 5); });
    }
}
