using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using SodaFlow;
using SodaFlow.Bindable.ObjectModel;

namespace P2;

internal sealed class FormsHost : Host
{
    private sealed class OffForm : Form { internal OffForm() { this.StartPosition = FormStartPosition.Manual; this.Location = new Point(-32000, -32000); this.ShowInTaskbar = false; } protected override bool ShowWithoutActivation => true; }
    private OffForm form = null!;
    private readonly OffForm root;

    internal FormsHost()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Scenarios.Out("      EXCEPTION " + e.Exception.GetType().Name + " " + e.Exception.Message.Split('\n')[0]);
        this.root = new OffForm(); IntPtr handle = this.root.Handle; this.Reset();
    }
    public override string Name => "WinForms";
    public override string[] Kinds => new[] { "ListBox events", "ComboBox events", "ListBox binding", "ComboBox binding", "ComboBox BindingSource" };
    public override IBindingScheduler Scheduler => SynchronizationContextBindingScheduler.Capture();
    public override void Reset() { this.form?.Dispose(); this.form = new OffForm(); this.form.Show(); if (SynchronizationContext.Current is not WindowsFormsSynchronizationContext) SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext()); }
    public override void Idle() { Stopwatch w = Stopwatch.StartNew(); do { Application.DoEvents(); Thread.Sleep(1); } while (w.ElapsedMilliseconds < 15); if (SynchronizationContext.Current is not WindowsFormsSynchronizationContext) SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext()); }
    public override void Later(Action a) => this.root.BeginInvoke(a);
    public override void Dialog(Action body)
    {
        using OffForm dialog = new();
        System.Windows.Forms.Timer t = new() { Interval = 20 };
        t.Tick += (_, _) => { t.Stop(); try { body(); this.Idle(); } finally { dialog.Close(); } };
        t.Start(); dialog.ShowDialog(); t.Dispose();
    }

    public override Box Make<T>(string kind, Vm<T> vm)
    {
        ListControl c = kind[0] == 'L' ? new ListBox() : new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        object? Get() => c is ListBox l ? l.SelectedItem : ((ComboBox)c).SelectedItem;
        void Set(object? o) { if (c is ListBox l) l.SelectedItem = o; else ((ComboBox)c).SelectedItem = o; }
        this.form.Controls.Add(c); _ = c.Handle;
        void Commit() { object? o = Get(); vm.Pair.Selected.Value = o == null ? default! : (T)o; }
        if (kind.EndsWith("events"))
        {
            c.DataSource = vm.Pair.Items.Value.ToList(); Set(vm.Pair.Selected.Value);
            EventHandler h = (_, _) => Commit();
            if (c is ListBox lb) lb.SelectedIndexChanged += h; else ((ComboBox)c).SelectedIndexChanged += h;
            vm.Pair.Items.PropertyChanged += (_, _) => c.DataSource = vm.Pair.Items.Value.ToList();
            vm.Pair.Selected.PropertyChanged += (_, _) => Set(vm.Pair.Selected.Value);
        }
        else
        {
            if (kind.EndsWith("BindingSource")) { BindingSource source = new() { DataSource = vm.Pair.Items.Value.ToList() }; c.DataSource = source; vm.Pair.Items.PropertyChanged += (_, _) => source.DataSource = vm.Pair.Items.Value.ToList(); }
            else c.DataBindings.Add(new Binding("DataSource", vm.Pair.Items, "Value", true, DataSourceUpdateMode.Never));
            Binding b = new("SelectedItem", vm.Pair.Selected, "Value", true, DataSourceUpdateMode.OnPropertyChanged);
            c.DataBindings.Add(b);
            // SelectedItem has no event of its own for the binding. This is the usual way to commit at once.
            if (c is ComboBox cb) cb.SelectedIndexChanged += (_, _) => b.WriteValue(); else ((ListBox)c).SelectedIndexChanged += (_, _) => b.WriteValue();
        }
        return new Box { Shown = () => Get()?.ToString() ?? "null", Pick = o => { if (o == null) c.SelectedIndex = -1; else Set(o); } };
    }

    public override void Extras(string? only)
    {
        if (only != null && only != "extras") return;
        string[] abc = { "a", "b", "c" };
        // The plain binding of WinForms commits SelectedItem at the validation.
        void Late(string name, string[] list, bool pairMoves) => Scenarios.Two<string?>(this, "ComboBox", name, abc, "b", (vm, _, idle) =>
        {
            this.Reset(); TextBox other = new(); this.form.Controls.Add(other); ComboBox c = new() { DropDownStyle = ComboBoxStyle.DropDownList };
            if (pairMoves) vm.Pair.Items.PropertyChanged += (_, _) => other.Focus(); else vm.Open.PropertyChanged += (_, _) => other.Focus();
            this.form.Controls.Add(c); IntPtr hc = c.Handle;
            c.DataBindings.Add(new Binding("DataSource", vm.Pair.Items, "Value", true, DataSourceUpdateMode.Never)); c.DataBindings.Add(new Binding("SelectedItem", vm.Pair.Selected, "Value", true));
            c.Focus(); c.SelectedItem = "c"; idle(); lock (vm.Log) vm.Log.Add($"[picked {c.SelectedItem}, focused={c.Focused}]");
            Transaction.RunVoid(() => { vm.OpenCellSink.Send(1); vm.ItemsCellSink.Send(list); vm.SelectedCellSink.Send("d"); });
            idle(); lock (vm.Log) vm.Log.Add("[shows " + (c.SelectedItem ?? "null") + "]");
        });
        Late("late pick c, the pair's list takes the focus, no c", new[] { "a", "d" }, true);
        Late("late pick c, the pair's list takes the focus, c in it", new[] { "a", "c", "d" }, true);
        Late("late pick c, another value takes the focus, no c", new[] { "a", "d" }, false);
        foreach (int way in new[] { 0, 1, 2 })
            Scenarios.Two<string?>(this, "ListBox events", "text box: " + new[] { "the pair's list takes the focus", "the pair's selection takes the focus", "typed in a dialog of the pair's list" }[way], abc, "b", (vm, _, idle) =>
            {
                TextBox t = new(), other = new(); t.DataBindings.Add(new Binding("Text", vm.Text, "Value", false, way == 2 ? DataSourceUpdateMode.OnPropertyChanged : DataSourceUpdateMode.OnValidation));
                this.form.Controls.Add(t); this.form.Controls.Add(other); IntPtr ht = t.Handle; bool did = false;
                System.ComponentModel.PropertyChangedEventHandler h = (_, _) => { if (did) return; did = true; if (way == 2) this.Dialog(() => t.Text = "typed"); else other.Focus(); };
                if (way == 1) vm.Pair.Selected.PropertyChanged += h; else vm.Pair.Items.PropertyChanged += h;
                if (way != 2) { t.Focus(); t.Text = "typed"; } idle();
                Transaction.RunVoid(() => { vm.ItemsCellSink.Send(new[] { "a", "d" }); vm.SelectedCellSink.Send("d"); vm.TextCellSink.Send("graph"); });
            });
    }
}
