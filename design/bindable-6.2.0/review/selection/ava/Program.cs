using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using SodaFlow;
using SodaFlow.Bindable.ObjectModel;

namespace P2;

public sealed class App : Application { public override void Initialize() { this.Styles.Add(new FluentTheme()); 
#if GRID
    this.Styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude(new Uri("avares://ava/")) { Source = new Uri("avares://Avalonia.Controls.DataGrid/Themes/Fluent.xaml") });
#endif
} }

// The base control with no change, to see the rule of the base.
public sealed class PlainSelector : SelectingItemsControl { }

internal sealed class AvaHost : Host
{
    private Window window = null!; private StackPanel panel = null!;
    internal AvaHost() => this.Reset();
    public override string Name => "Ava " + typeof(Control).Assembly.GetName().Version!.ToString(3);
    public override string[] Kinds => new[] { "ListBox", "ComboBox", "SelectingItemsControl", "TabStrip", "TabControl", "Carousel", "ListBox AlwaysSelected", "ListBox filtered list"
#if GRID
        , "DataGrid"
#endif
    };
    public override IBindingScheduler Scheduler => SynchronizationContextBindingScheduler.Capture();
    public override void Reset() { this.window?.Close(); this.window = new Window { Width = 300, Height = 300 }; this.panel = new StackPanel(); this.window.Content = this.panel; this.window.Show(); Dispatcher.UIThread.RunJobs(); }
    public override void Idle() => Dispatcher.UIThread.RunJobs();
    public override void Later(Action a) => Dispatcher.UIThread.Post(a);
    public override void Dialog(Action body)
    {
        DispatcherFrame frame = new();
        Dispatcher.UIThread.Post(() => { try { body(); this.Idle(); } finally { frame.Continue = false; } }, DispatcherPriority.Background);
        Dispatcher.UIThread.PushFrame(frame);
    }

    public override Box Make<T>(string kind, Vm<T> vm)
    {
        Binding itemsBinding = new("Value") { Source = vm.Pair.Items }, selectedBinding = new("Value") { Source = vm.Pair.Selected, Mode = BindingMode.TwoWay };
#if GRID
        if (kind == "DataGrid")
        {
            DataGrid g = new() { Height = 100 }; g.Bind(DataGrid.ItemsSourceProperty, itemsBinding); g.Bind(DataGrid.SelectedItemProperty, selectedBinding); this.panel.Children.Add(g); this.Idle();
            return new Box { Shown = () => g.SelectedItem?.ToString() ?? "null", Pick = o => g.SelectedItem = o };
        }
#endif
        SelectingItemsControl s = kind switch { "ComboBox" => new ComboBox(), "SelectingItemsControl" => new PlainSelector(), "TabStrip" => new TabStrip(), "TabControl" => new TabControl(), "Carousel" => new Carousel(), "ListBox AlwaysSelected" => new ListBox { SelectionMode = SelectionMode.AlwaysSelected }, _ => new ListBox() };
        if (kind == "ListBox filtered list") itemsBinding.Converter = new Avalonia.Data.Converters.FuncValueConverter<System.Collections.IEnumerable?, List<object?>?>(static l => l?.Cast<object?>().Where(static o => o?.ToString() != "d").ToList());
        s.Bind(ItemsControl.ItemsSourceProperty, itemsBinding); s.Bind(SelectingItemsControl.SelectedItemProperty, selectedBinding);
        this.panel.Children.Add(s); this.Idle();
        return new Box { Shown = () => s.SelectedItem?.ToString() ?? "null", Pick = o => s.SelectedItem = o };
    }

    public override void Extras(string? only)
    {
        if (only != null && only != "extras") return;
        string[] abc = { "a", "b", "c" };
        foreach (int way in new[] { 0, 1, 2 })
            Scenarios.Two<string?>(this, "ListBox", "text box: " + new[] { "the pair's list takes the focus", "the pair's selection takes the focus", "typed in a dialog of the pair's list" }[way], abc, "b", (vm, _, idle) =>
            {
                TextBox t = new(); t.Bind(TextBox.TextProperty, new Binding("Value") { Source = vm.Text, Mode = BindingMode.TwoWay, UpdateSourceTrigger = way == 2 ? UpdateSourceTrigger.PropertyChanged : UpdateSourceTrigger.LostFocus });
                Button other = new(); this.panel.Children.Add(t); this.panel.Children.Add(other); idle(); bool did = false;
                System.ComponentModel.PropertyChangedEventHandler h = (_, _) => { if (did) return; did = true; if (way == 2) this.Dialog(() => t.Text = "typed"); else other.Focus(); };
                if (way == 1) vm.Pair.Selected.PropertyChanged += h; else vm.Pair.Items.PropertyChanged += h;
                if (way != 2) { t.Focus(); t.Text = "typed"; } idle();
                Transaction.RunVoid(() => { vm.ItemsCellSink.Send(new[] { "a", "d" }); vm.SelectedCellSink.Send("d"); vm.TextCellSink.Send("graph"); });
            });
        // A change of the DataContext holds the changes of the control back (BeginUpdating).
    }
}

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using StreamWriter file = new(args[0]); Scenarios.Out = s => { file.WriteLine(s); file.Flush(); };
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
        Host host = new AvaHost(); Scenarios.Out($"{host.Name} context {System.Threading.SynchronizationContext.Current?.GetType().Name}");
        string? only = args.Length > 1 ? args[1] : null;
        host.Extras(only); Scenarios.All(host, only); Scenarios.Out("done");
    }
}
