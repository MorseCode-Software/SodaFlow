using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using SodaFlow;
using SodaFlow.Bindable.ObjectModel;

namespace P2;

internal sealed class WpfHost : Host
{
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private Window window = null!;
    private StackPanel panel = null!;

    internal WpfHost() { this.dispatcher.UnhandledException += (_, e) => { e.Handled = true; Scenarios.Out("      EXCEPTION " + e.Exception.GetType().Name + " " + e.Exception.Message); }; this.Reset(); }
    public override string Name => "WPF";
    public override string[] Kinds => new[] { "ListBox", "ComboBox", "ComboBox editable", "TabControl", "DataGrid", "ListBox synchronized", "ListBox filtered view" };
    public override IBindingScheduler Scheduler => new SynchronizationContextBindingScheduler(new DispatcherSynchronizationContext(this.dispatcher));
    private static Window New() => new() { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, Width = 300, Height = 300, ShowInTaskbar = false };
    public override void Reset() { this.window?.Close(); this.window = New(); this.panel = new StackPanel(); this.window.Content = this.panel; this.window.Show(); }
    public override void Idle() => this.dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(static () => { }));
    public override void Later(Action a) => this.dispatcher.BeginInvoke(a);
    public override void Dialog(Action body)
    {
        Window dialog = New();
        this.dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => { try { body(); this.Idle(); } finally { dialog.Close(); } }));
        dialog.ShowDialog();
    }

    // The control gets a view that hides the item d, as a filter of the view does.
    private sealed class FilterConverter : IValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c) => new ListCollectionView(((System.Collections.IEnumerable)value).Cast<object>().ToList()) { Filter = static o => o?.ToString() != "d" };
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    public override Box Make<T>(string kind, Vm<T> vm)
    {
        Selector s = kind switch
        {
            "ComboBox" => new ComboBox(), "ComboBox editable" => new ComboBox { IsEditable = true }, "TabControl" => new TabControl(), "DataGrid" => new DataGrid { Height = 100 },
            "ListBox synchronized" => new ListBox { IsSynchronizedWithCurrentItem = true }, _ => new ListBox()
        };
        Binding items = new("Value") { Source = vm.Pair.Items }; if (kind == "ListBox filtered view") items.Converter = new FilterConverter();
        s.SetBinding(ItemsControl.ItemsSourceProperty, items);
        s.SetBinding(Selector.SelectedItemProperty, new Binding("Value") { Source = vm.Pair.Selected, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        this.panel.Children.Add(s); this.window.UpdateLayout();
        return new Box { Shown = () => (s.SelectedItem?.ToString() ?? "null") + (kind == "ComboBox editable" ? "/text '" + ((ComboBox)s).Text + "'" : ""), Pick = o => { if (kind == "ComboBox editable") ((ComboBox)s).Text = o?.ToString() ?? "zz"; else s.SelectedItem = o; } };
    }

    public override void Extras(string? only)
    {
        if (only != null && only != "extras") return;
        string[] abc = { "a", "b", "c" };
        // Proposal A: the ways to bind the selection of a WPF box, with a clear of the user while a change waits.
        foreach (string way in new[] { "SelectedItem, default", "SelectedItem, LostFocus", "editable, SelectedItem", "editable, Text, default", "editable, Text, LostFocus", "editable, Text, PropertyChanged" })
            Scenarios.Two<string?>(this, "ComboBox", "A: " + way + ", the change waits, then the clear", abc, "b", (vm, _, idle) =>
            {
                this.panel.Children.Clear(); Button other = new() { Content = "x" }; this.panel.Children.Add(other); vm.Pair.Items.PropertyChanged += (_, _) => other.Focus();
                bool text = way.Contains("Text"); ComboBox c = new() { IsEditable = way.StartsWith("editable") };
                c.SetBinding(ItemsControl.ItemsSourceProperty, new Binding("Value") { Source = vm.Pair.Items });
                c.SetBinding(text ? ComboBox.TextProperty : Selector.SelectedItemProperty, new Binding("Value") { Source = vm.Pair.Selected, Mode = BindingMode.TwoWay, UpdateSourceTrigger = way.EndsWith("LostFocus") ? UpdateSourceTrigger.LostFocus : way.EndsWith("PropertyChanged") ? UpdateSourceTrigger.PropertyChanged : UpdateSourceTrigger.Default });
                this.panel.Children.Add(c); this.window.Activate(); idle(); c.Focus(); idle(); lock (vm.Log) vm.Log.Add($"[focused={c.IsKeyboardFocusWithin} shows {c.SelectedItem ?? "null"} text '{c.Text}']");
                Scenarios.Both<string?>(vm, new[] { "a", "d" }, "d"); if (c.IsEditable) c.Text = ""; else c.SelectedItem = null; lock (vm.Log) vm.Log.Add("[cleared]");
                idle(); lock (vm.Log) vm.Log.Add($"[ends: shows {c.SelectedItem ?? "null"} text '{c.Text}']");
            });
        // The pick of a box that commits late (LostFocus).
        void Late(string name, string[] list, bool pairMoves) => Scenarios.Two<string?>(this, "ComboBox", name, abc, "b", (vm, _, idle) =>
        {
            this.panel.Children.Clear();
            Button other = new() { Content = "x" }; this.panel.Children.Add(other);
            // The handler that moves the focus comes before the box.
            if (pairMoves) vm.Pair.Items.PropertyChanged += (_, _) => other.Focus(); else vm.Open.PropertyChanged += (_, _) => other.Focus();
            ComboBox c = new();
            c.SetBinding(ItemsControl.ItemsSourceProperty, new Binding("Value") { Source = vm.Pair.Items });
            c.SetBinding(Selector.SelectedItemProperty, new Binding("Value") { Source = vm.Pair.Selected, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
            this.panel.Children.Add(c); this.window.Activate(); idle(); c.Focus(); c.SelectedItem = "c"; idle();
            lock (vm.Log) vm.Log.Add($"[picked, focused={c.IsKeyboardFocusWithin}]");
            Transaction.RunVoid(() => { vm.OpenCellSink.Send(1); vm.ItemsCellSink.Send(list); vm.SelectedCellSink.Send("d"); });
            idle(); lock (vm.Log) vm.Log.Add("[shows " + (c.SelectedItem ?? "null") + "]");
        });
        Late("late pick c, the pair's list takes the focus, no c", new[] { "a", "d" }, true);
        Late("late pick c, the pair's list takes the focus, c in it", new[] { "a", "c", "d" }, true);
        Late("late pick c, another value takes the focus, no c", new[] { "a", "d" }, false);
        // The chain of posts of a handler that refuses an item, with no limit for one second. An item at the priority of the
        // input of the user waits.
        Scenarios.Two<string?>(this, "ListBox", "a refusing handler and an item at Input priority", abc, "b", (vm, box, _) =>
        {
            System.Diagnostics.Stopwatch w = System.Diagnostics.Stopwatch.StartNew(); long ran = -1;
            Pair<string?>.KeepsGoing = () => w.ElapsedMilliseconds < 1000;
            vm.Pair.Selected.PropertyChanged += (_, _) => { if (vm.Pair.Selected.Value == "c") vm.Pair.Selected.Value = null; };
            box.Pick("c"); this.dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => ran = w.ElapsedMilliseconds));
            this.Idle(); Pair<string?>.KeepsGoing = null;
            Scenarios.Out($"      [the item at Input priority ran after {ran} ms, posts of the pair {vm.Pair.Reposts}]");
        });
        // An editable box: Text goes to a value of its own, and SelectedItem to the pair.
        foreach (bool typed in new[] { false, true })
            Scenarios.Two<string?>(this, "ComboBox", "editable box with Text on a plain value" + (typed ? ", user typed zz" : ""), abc, "b", (vm, _, idle) =>
            {
                ComboBox c = new() { IsEditable = true }; vm.TextCellSink.Send("b"); idle();
                c.SetBinding(ItemsControl.ItemsSourceProperty, new Binding("Value") { Source = vm.Pair.Items });
                c.SetBinding(Selector.SelectedItemProperty, new Binding("Value") { Source = vm.Pair.Selected, Mode = BindingMode.TwoWay });
                c.SetBinding(ComboBox.TextProperty, new Binding("Value") { Source = vm.Text, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
                this.panel.Children.Add(c); idle(); if (typed) { c.Text = "zz"; idle(); } lock (vm.Log) vm.Log.Add("[change]");
                Scenarios.Both<string?>(vm, new[] { "a", "d" }, "d"); idle(); lock (vm.Log) vm.Log.Add($"[box {c.SelectedItem ?? "null"} text '{c.Text}']");
            });
        // A text box beside the pair (F1, F3): the same as 6.1.1 in all conditions.
        foreach (int way in new[] { 0, 1, 2 })
            Scenarios.Two<string?>(this, "ListBox", "text box: " + new[] { "the pair's list takes the focus", "the pair's selection takes the focus", "typed in a dialog of the pair's list" }[way], abc, "b", (vm, _, idle) =>
            {
                TextBox t = new(); t.SetBinding(TextBox.TextProperty, new Binding("Value") { Source = vm.Text, Mode = BindingMode.TwoWay, UpdateSourceTrigger = way == 2 ? UpdateSourceTrigger.PropertyChanged : UpdateSourceTrigger.LostFocus });
                Button other = new(); this.panel.Children.Add(t); this.panel.Children.Add(other); this.window.Activate();
                bool did = false;
                PropertyChangedEventHandler h = (_, _) => { if (did) return; did = true; if (way == 2) this.Dialog(() => t.Text = "typed"); else other.Focus(); };
                if (way == 1) vm.Pair.Selected.PropertyChanged += h; else vm.Pair.Items.PropertyChanged += h;
                if (way != 2) { t.Focus(); t.Text = "typed"; } idle();
                Transaction.RunVoid(() => { vm.ItemsCellSink.Send(new[] { "a", "d" }); vm.SelectedCellSink.Send("d"); vm.TextCellSink.Send("graph"); });
            });
    }
}
