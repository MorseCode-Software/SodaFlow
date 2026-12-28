using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using SodaFlow;
using SodaFlow.Bindable.ObjectModel;

namespace P2;

/// <summary>One side of the pair: a property with a notification.</summary>
public sealed class Side<T> : INotifyPropertyChanged
{
    private readonly Func<T> get;
    private readonly Action<T>? set;
    internal Side(Func<T> get, Action<T>? set) { this.get = get; this.set = set; }
    public event PropertyChangedEventHandler? PropertyChanged;
    public T Value { get => this.get(); set => (this.set ?? throw new InvalidOperationException())(value); }
    internal void Raise() => this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Value"));
}

/// <summary>
///     The pair of declared-selection.md over the published bindables. With the
///     rule off, each write goes to the two-way value, as with 6.1.1.
/// </summary>
public sealed class Pair<T> : IDisposable
{
    private readonly CellSink<IReadOnlyList<T>> itemsCellSink;
    private readonly CellSink<T> selectedCellSink;
    private readonly IOneWayBindableValue<IReadOnlyList<T>> items;
    private readonly ITwoWayBindableValue<T> selected;
    private readonly IBindingScheduler scheduler;
    private readonly IEqualityComparer<T> comparer;
    private readonly int rule;
    private readonly List<string> log;
    private int raising;
    private int raisingThread;
    private bool kept;
    private T keptValue = default!;
    internal int Reposts, KeptOut, DeepestWrite, LaterWrites, WindowWrites;
    private int depth;
    internal const int Limit = 200;
    // Where it is set, the chain of posts has no limit while this gives true.
    internal static Func<bool>? KeepsGoing;

    public Side<IReadOnlyList<T>> Items { get; }
    public Side<T> Selected { get; }

    internal Pair(BindableFactory factory, IBindingScheduler scheduler, CellSink<IReadOnlyList<T>> itemsCellSink, CellSink<T> selectedCellSink, int rule, bool selectedFirst, List<string> log, IEqualityComparer<T>? comparer = null)
    {
        this.itemsCellSink = itemsCellSink; this.selectedCellSink = selectedCellSink; this.scheduler = scheduler; this.rule = rule; this.log = log;
        this.comparer = comparer ?? EqualityComparer<T>.Default;
        // Rule 7: the selection is valid in the graph. The cell of the two-way value is the given selection where the list holds
        // it, and null where not, in each transaction. The given sink then gets null too, after that transaction.
        this.graphCell = selectedCellSink;
        // Rules 8 and 9: the selection is not empty while the list has an item. The callback gives the item. Here it gives the
        // last one, because each control that selects by itself selects the first one. Rule 8 also keeps out each write of a
        // control in the raise of the list. Rule 9 keeps the narrow rule.
        if (rule >= 7 && default(T) is null)
        {
            Cell<(T Valid, bool Wrong)> checkedCell = itemsCellSink.Lift(selectedCellSink, (list, value) => { T valid = this.ValidOf(list, value); return (valid, !this.comparer.Equals(valid, value)); });
            Cell<T> validCell = checkedCell.Map(static x => x.Valid); this.graphCell = validCell;
            this.correction = checkedCell.Listen(x => { if (x.Wrong) Transaction.Post(this.Correct); });
            ITwoWayBindableValue<T> Two() => factory.CreateTwoWay(validCell, Stream.CreateSink<T>());
            if (selectedFirst) { this.selected = Two(); this.items = factory.CreateOneWay(itemsCellSink); } else { this.items = factory.CreateOneWay(itemsCellSink); this.selected = Two(); }
        }
        else if (selectedFirst) { this.selected = factory.CreateTwoWay(selectedCellSink); this.items = factory.CreateOneWay(itemsCellSink); }
        else { this.items = factory.CreateOneWay(itemsCellSink); this.selected = factory.CreateTwoWay(selectedCellSink); }
        this.Items = new Side<IReadOnlyList<T>>(() => this.items.Value, null);
        this.Selected = new Side<T>(() => this.kept ? this.keptValue : this.delaying ? this.delayedShown : this.selected.Value, this.Write);
        this.onScreen = this.items.Value; this.shown = this.selected.Value;
        this.items.PropertyChanged += (_, _) => this.RaiseItems();
        this.selected.PropertyChanged += (_, _) =>
        {
            this.kept = false;
            if (this.rule >= 4 && this.Waits()) { if (!this.delaying) { this.delaying = true; this.delayedShown = this.shown; this.Note("delay"); } return; }
            this.delaying = false; this.RaiseSelected("S");
            if (this.checkLater && this.raisingItems == 0) this.Check();
        };
    }

    // Rule 4 is the narrow rule with the delay of proposal (i). Rule 5 adds proposal B: after a raise of the list, a
    // selection of the graph that is not in its list becomes null. Rule 6 is rule 5 with two
    // changes: the test and the write of a control are one transaction, and a check that a waiting selection stops runs
    // when that selection was raised.
    private bool delaying; private T delayedShown = default!, shown = default!; private IReadOnlyList<T> onScreen;
    internal int Cleared;
    private bool Waits()
    {
        IReadOnlyList<T> newest = this.itemsCellSink.Sample(); T value = this.selected.Value;
        return !this.Holds(this.onScreen, value) && !ReferenceEquals(newest, this.onScreen) && this.Holds(newest, value);
    }
    private readonly Cell<T> graphCell; private readonly IListener? correction;
    // Counts the transactions after which the cell that the pair gives (InvalidShown) or the given sink (InvalidGiven) holds
    // a selection that is not in the list.
    internal int InvalidShown, InvalidGiven; private IListener? monitor;
    internal void Monitor() => this.monitor = this.itemsCellSink.Lift(this.selectedCellSink, this.graphCell, (list, given, shown) => (Given: given is not null && !this.Holds(list, given), Shown: shown is null ? this.rule >= 8 && list.Count > 0 : !this.Holds(list, shown))).Updates().Listen(x => { if (x.Given) this.InvalidGiven++; if (x.Shown) this.InvalidShown++; });
    private T ValidOf(IReadOnlyList<T> list, T value) => value is not null && this.Holds(list, value) ? value : this.rule >= 8 && list.Count > 0 ? list[list.Count - 1] : default!;
    private void Correct()
    {
        bool sent = false;
        Transaction.RunVoid(() => { T value = this.selectedCellSink.Sample(); T valid = this.ValidOf(this.itemsCellSink.Sample(), value); if (this.comparer.Equals(valid, value)) return; this.selectedCellSink.Send(valid); sent = true; });
        if (sent) { this.Cleared++; this.Note("GRAPH-NULL"); }
    }
    private void RaiseSelected(string name) { this.shown = this.Selected.Value; this.Raise(name, this.Selected.Raise); }

    private void ListEnded()
    {
        this.onScreen = this.items.Value;
        if (this.delaying && !this.Waits()) { this.delaying = false; this.RaiseSelected("S-late"); }
        this.Check();
    }

    private bool checkLater;

    private void Check()
    {
        this.checkLater = false;
        if (this.rule is not (5 or 6) || this.delaying || default(T) is not null) return;
        bool cleared = false;
        // One transaction holds the lock, thus no other thread sends between the test and the write.
        Transaction.RunVoid(() =>
        {
            IReadOnlyList<T> list = this.itemsCellSink.Sample(); T graph = this.selectedCellSink.Sample();
            bool selectionWaits = !this.comparer.Equals(this.selected.Value, graph);
            if (selectionWaits && this.rule == 6) this.checkLater = true;
            if (graph is null || this.Holds(list, graph) || !ReferenceEquals(list, this.onScreen) || selectionWaits) return;
            cleared = true; this.selectedCellSink.Send(default!);
        });
        if (cleared) { this.Cleared++; this.Note("CLEAR"); }
    }

    private void Note(string s) { lock (this.log) if (this.log.Count < 60) this.log.Add(s); }

    private void Raise(string name, Action raise)
    {
        int outerThread = this.raisingThread;
        this.raisingThread = Environment.CurrentManagedThreadId; this.raising++;
        this.Note(name + "(");
        try { raise(); } finally { this.raising--; this.raisingThread = outerThread; this.Note(")"); }
    }

    private bool Holds(IReadOnlyList<T> list, T value) => list.Contains(value, this.comparer);

    private void Write(T w)
    {
        if (this.rule >= 7 || this.rule == 6 && this.raising > 0 && this.raisingThread == Environment.CurrentManagedThreadId) this.WriteInOneTransaction(w); else this.WriteNow(w);
    }

    // The test and the send are one transaction, thus no other thread sends between them. The setter of the two-way value
    // cannot do this: in an open transaction, it sends after the transaction. The library makes the test in the write
    // action that it gives to its two-way value.
    private void WriteInOneTransaction(T w)
    {
        bool stays = false; this.WindowWrites++;
        Transaction.RunVoid(() =>
        {
            stays = this.raising > 0 && this.raisingThread == Environment.CurrentManagedThreadId && this.StaysOutNarrow(w);
            if (stays) return;
            this.Note($"w:{w?.ToString() ?? "null"}");
            if (!this.comparer.Equals(this.selectedCellSink.Sample(), w)) this.selectedCellSink.Send(w);
        });
        if (stays) return;
        this.hasBefore = false; if (this.delaying) this.delayedShown = w; this.shown = w;
        // The two-way value gets the write with its refresh. Until then, the pair shows the write, as the two-way value does.
        this.kept = !this.comparer.Equals(this.selected.Value, w); this.keptValue = w;
    }

    private void WriteNow(T w)
    {
        bool window = this.raising > 0 && this.raisingThread == Environment.CurrentManagedThreadId;
        if (window) this.WindowWrites++; else this.LaterWrites++;
        if (this.rule >= 2 && window && this.StaysOutNarrow(w)) return;
        if (this.rule == 1 && window)
        {
            IReadOnlyList<T> list = this.itemsCellSink.Sample();
            T graph = this.selectedCellSink.Sample();
            if (!this.Holds(list, w) && this.Holds(list, graph) && !this.comparer.Equals(w, graph))
            {
                this.Note($"w:{w?.ToString() ?? "null"}-OUT"); this.KeptOut++;
                this.kept = true; this.keptValue = w;
                // The refresh waits where the two-way value does not show the graph yet.
                if (!this.comparer.Equals(this.selected.Value, graph)) return;
                if (++this.Reposts > Limit && KeepsGoing?.Invoke() != true) { this.kept = false; if (this.Reposts == Limit + 1) this.Note("LIVELOCK"); return; }
                this.depth++; this.DeepestWrite = Math.Max(this.DeepestWrite, this.depth);
                try { this.scheduler.Post(this.Again); } finally { this.depth--; }
                return;
            }
        }
        this.Note((window ? "" : "later ") + $"w:{w?.ToString() ?? "null"}");
        // The design writes the cached value where a write stays out. Thus, a write of the value of the graph after it is a
        // change and goes to the graph. The two-way value here did not see the write that stayed out, thus this sends it.
        bool sendsAgain = this.kept && this.comparer.Equals(this.selected.Value, w);
        this.kept = false; this.hasBefore = false; if (this.delaying) this.delayedShown = w; this.shown = w;
        if (sendsAgain) this.selectedCellSink.Send(w); else this.selected.Value = w;
    }

    // The narrower rule of the review. A write stays out only where all of these hold:
    // 1. the graph has a valid selection (in its newest list) that the control did not get yet;
    // 2. the write is null, or it is the selection that the control had before its new list;
    // 3. the list of the pair raises now, or the selection raises while the list on the screen is not the newest one.
    // Rule 3 drops condition 2 in the raise of the list: each write there stays out while the graph has a new selection.
    // The pair gives the selection again when the raise of the list ends, and never with a post of its own.
    private int raisingItems;
    private bool hasBefore;
    private T before = default!;

    private void RaiseItems()
    {
        if (this.raisingItems++ == 0) { this.before = this.Selected.Value; this.hasBefore = true; }
        try { this.Raise("I", this.Items.Raise); }
        finally { if (--this.raisingItems == 0) this.hasBefore = false; }
        if (this.rule < 2 || this.raisingItems != 0) return;
        if (this.rule >= 4) { this.EndKept(); this.ListEnded(); return; }
        this.EndKept();
    }

    private void EndKept()
    {
        if (!this.kept) return;
        // Where a refresh of the selection waits, it gives the selection.
        if (this.comparer.Equals(this.selected.Value, this.graphCell.Sample())) this.Again();
    }

    private bool StaysOutNarrow(T w)
    {
        IReadOnlyList<T> list = this.itemsCellSink.Sample(); T graph = this.graphCell.Sample();
        if (this.comparer.Equals(w, graph) || !this.Holds(list, graph)) return false;
        if (this.rule == 8 && this.raisingItems > 0) { this.Note($"w:{w?.ToString() ?? "null"}-OUT"); this.KeptOut++; this.kept = true; this.keptValue = w; return true; }
        bool isNull = w is null;
        bool stays = this.raisingItems > 0
            ? this.hasBefore && !this.comparer.Equals(this.before, graph) && (this.rule == 3 || isNull || this.comparer.Equals(this.before, w))
            : isNull && !ReferenceEquals(list, this.rule >= 4 ? this.onScreen : this.items.Value) && !this.Holds(this.rule >= 4 ? this.onScreen : this.items.Value, graph);
        if (!stays) return false;
        this.Note($"w:{w?.ToString() ?? "null"}-OUT"); this.KeptOut++; this.kept = true; this.keptValue = w;
        return true;
    }

    private void Again()
    {
        if (!this.kept) return;
        this.kept = false;
        if (this.comparer.Equals(this.keptValue, this.selected.Value)) return;
        this.Raise("S'", this.Selected.Raise);
    }

    public void Dispose() { this.correction?.Dispose(); this.monitor?.Dispose(); this.items.Dispose(); this.selected.Dispose(); }
}

public sealed record Row(string Name, int Version) { public override string ToString() => this.Name + this.Version; public bool Equals(Row? o) => o != null && o.Name == this.Name; public override int GetHashCode() => this.Name.GetHashCode(); }
public sealed class Ref(string name) { public string Name { get; } = name; public override string ToString() => this.Name; }

/// <summary>A pair, a text box value, a switch, and the values that the graph got.</summary>
public sealed class Vm<T> : IDisposable
{
    internal readonly List<string> Log = new();
    internal readonly CellSink<IReadOnlyList<T>> ItemsCellSink;
    internal readonly CellSink<T> SelectedCellSink;
    internal readonly CellSink<string> TextCellSink = Cell.CreateSink("old");
    internal readonly CellSink<int> OpenCellSink = Cell.CreateSink(0);
    internal readonly IBindingScheduler Scheduler;
    private readonly List<IDisposable> keep = new();
    public Pair<T> Pair { get; }
    public ITwoWayBindableValue<string> Text { get; }
    public IOneWayBindableValue<int> Open { get; }

    internal Vm(IBindingScheduler scheduler, int rule, IReadOnlyList<T> items, T selected, bool selectedFirst = false, IEqualityComparer<T>? comparer = null)
    {
        this.Scheduler = scheduler;
        this.ItemsCellSink = Cell.CreateSink(items); this.SelectedCellSink = Cell.CreateSink(selected);
        BindableFactory factory = new(scheduler);
        this.Open = factory.CreateOneWay(this.OpenCellSink);
        this.Pair = new Pair<T>(factory, scheduler, this.ItemsCellSink, this.SelectedCellSink, rule, selectedFirst, this.Log, comparer);
        this.Text = factory.CreateTwoWay(this.TextCellSink);
        this.keep.AddRange(new IDisposable[] { this.Open, this.Pair, this.Text,
            this.SelectedCellSink.Updates().Listen(v => { lock (this.Log) if (this.Log.Count < 60) this.Log.Add("g:" + (v?.ToString() ?? "null")); }),
            this.TextCellSink.Updates().Listen(v => { lock (this.Log) this.Log.Add("text:" + v); }) });
    }

    public void Dispose() => this.keep.ForEach(static k => k.Dispose());
}
