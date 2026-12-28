using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using SodaFlow.Bindable.ObjectModel;

namespace ListProbe.Wpf;

/// <summary>A window with two recycling list boxes side by side, and the instruments of the probe.</summary>
public sealed class WpfProbeHost : IProbeHost
{
    private const double RowHeight = 22;

    private const string ItemTemplate =
        "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">"
        + "<StackPanel Orientation=\"Horizontal\" Height=\"22\">"
        + "<TextBlock Width=\"90\" VerticalAlignment=\"Center\" Text=\"{Binding Key}\"/>"
        + "<TextBox Width=\"140\" Padding=\"0\" Text=\"{Binding Text, UpdateSourceTrigger=LostFocus}\"/>"
        + "</StackPanel></DataTemplate>";

    private readonly CountingListBox left;
    private readonly CountingListBox right;
    private readonly TextBox[] fields = [new() { Width = 200, Margin = new Thickness(8) }, new() { Width = 200, Margin = new Thickness(8) }];

    public WpfProbeHost()
    {
        this.left = MakeListBox();
        this.right = MakeListBox();
        Grid grid = new();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(this.right, 1);
        grid.Children.Add(this.left);
        grid.Children.Add(this.right);
        StackPanel fieldsPanel = new() { Orientation = Orientation.Horizontal };
        fieldsPanel.Children.Add(this.fields[0]);
        fieldsPanel.Children.Add(this.fields[1]);
        DockPanel.SetDock(fieldsPanel, Dock.Bottom);
        DockPanel dockPanel = new();
        dockPanel.Children.Add(fieldsPanel);
        dockPanel.Children.Add(grid);

        this.Window = new Window
        {
            Title = "ListProbe: left CreateList, right CreateOneWay(ItemsCell)",
            Content = dockPanel,
            Width = 640,
            SizeToContent = SizeToContent.Height
        };

        Dispatcher.CurrentDispatcher.UnhandledException += (_, e) =>
        {
            this.Error(e.Exception.ToString());
            e.Handled = true;
        };

        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        PresentationTraceSources.DataBindingSource.Listeners.Add(new ErrorListener(this));
    }

    public Window Window { get; }

    public string Name =>
#if NET
        "WPF net10.0-windows";
#else
        "WPF net481";
#endif

    public int RowsOnScreen => 43;

    public int Errors { get; private set; }

    public string? LastError { get; private set; }

    public void Bind(Side side, Scenario scenario)
    {
        this.Unbind();
        CountingListBox box = this.Box(side);

        if (side != Side.Right)
        {
            box.ItemsSource = scenario.Rows;
        }
        else
        {
            box.SetBinding(ItemsControl.ItemsSourceProperty, new Binding("Value") { Source = scenario.RowsValue });
        }

        box.SetBinding(
            Selector.SelectedItemProperty,
            new Binding("Value") { Source = scenario.SelectedValue, Mode = BindingMode.TwoWay });
    }

    public void BindControl(Scenario scenario, ControlCollection items)
    {
        this.Unbind();
        CountingListBox box = this.left;
        box.ItemsSource = items;
        box.SetBinding(
            Selector.SelectedItemProperty,
            new Binding("Value") { Source = scenario.SelectedValue, Mode = BindingMode.TwoWay });
    }

    public void BindValidation(IValidatedBindableValue<string> a, IValidatedBindableValue<string> b)
    {
        IValidatedBindableValue<string>[] values = [a, b];

        for (int field = 0; field < 2; field++)
        {
            this.fields[field].SetBinding(
                TextBox.TextProperty,
                new Binding("Value")
                {
                    Source = values[field],
                    Mode = BindingMode.TwoWay,
                    UpdateSourceTrigger = UpdateSourceTrigger.Explicit,
                    ValidatesOnNotifyDataErrors = true
                });
        }
    }

    public void UnbindValidation()
    {
        foreach (TextBox field in this.fields)
        {
            BindingOperations.ClearAllBindings(field);
        }
    }

    public void WriteField(int field, string text)
    {
        this.fields[field].Text = text;
        BindingOperations.GetBindingExpression(this.fields[field], TextBox.TextProperty)?.UpdateSource();
    }

    public string FieldText(int field) => this.fields[field].Text;

    public IReadOnlyList<string> FieldErrors(int field) =>
        [.. Validation.GetErrors(this.fields[field]).Select(static error => error.ErrorContent?.ToString() ?? string.Empty)];

    public bool FieldHasError(int field) => Validation.GetHasError(this.fields[field]);

    public void BindPlain(Side side, IList list)
    {
        this.Unbind();
        this.Box(side).ItemsSource = list;
    }

    public void Unbind()
    {
        foreach (CountingListBox box in new[] { this.left, this.right })
        {
            BindingOperations.ClearAllBindings(box);
            box.ItemsSource = null;
        }
    }

    public async Task IdleAsync()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    public (int Made, int Prepared) Containers(Side side) => (this.Box(side).Made, this.Box(side).Prepared);

    public void ResetContainers()
    {
        foreach (CountingListBox box in new[] { this.left, this.right })
        {
            box.Made = 0;
            box.Prepared = 0;
            box.SelectionChanges = 0;
        }
    }

    public int SelectionChanges(Side side) => this.Box(side).SelectionChanges;

    public Action<object?>? SelectionChangedHook
    {
        get => this.left.Changed;
        set
        {
            this.left.Changed = value;
            this.right.Changed = value;
        }
    }

    public void ScrollToIndex(Side side, int index)
    {
        this.Box(side).UpdateLayout();
        ScrollViewerOf(this.Box(side))?.ScrollToVerticalOffset(index);
        this.Box(side).UpdateLayout();
    }

    public double ScrollOffset(Side side) => ScrollViewerOf(this.Box(side))?.VerticalOffset ?? -1;

    public object? FirstVisibleItem(Side side)
    {
        CountingListBox box = this.Box(side);
        int index = (int)this.ScrollOffset(side);

        return index >= 0 && index < box.Items.Count ? box.Items[index] : null;
    }

    public object? SelectedItem(Side side) => this.Box(side).SelectedItem;

    public void Select(Side side, object item) => this.Box(side).SelectedItem = item;

    public bool IsSelectedContainer(Side side, object item) =>
        this.Box(side).ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem { IsSelected: true };

    public bool TypeInto(Side side, object item, string text)
    {
        if (TextBoxOf(this.Box(side), item) is not { } textBox)
        {
            return false;
        }

        this.Window.Activate();
        textBox.Focus();
        Keyboard.Focus(textBox);
        textBox.Text = text;

        return textBox.IsKeyboardFocused;
    }

    public object? FocusedItem() => (Keyboard.FocusedElement as FrameworkElement)?.DataContext;

    public string? TextOf(Side side, object item) => TextBoxOf(this.Box(side), item)?.Text;

    public int ItemCount(Side side) => this.Box(side).Items.Count;

    public bool Holds(Side side, object item) => this.Box(side).Items.Contains(item);

    private static CountingListBox MakeListBox()
    {
        CountingListBox box = new()
        {
            Height = (43 * RowHeight) + 4,
            ItemTemplate = (DataTemplate)XamlReader.Parse(ItemTemplate)
        };

        VirtualizingPanel.SetIsVirtualizing(box, true);
        VirtualizingPanel.SetVirtualizationMode(box, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(box, ScrollUnit.Item);
        Style containerStyle = new(typeof(ListBoxItem));
        containerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        containerStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, RowHeight));
        box.ItemContainerStyle = containerStyle;

        return box;
    }

    private static ScrollViewer? ScrollViewerOf(DependencyObject root) => Find<ScrollViewer>(root);

    private static TextBox? TextBoxOf(ListBox box, object item) =>
        box.ItemContainerGenerator.ContainerFromItem(item) is DependencyObject container ? Find<TextBox>(container) : null;

    private static T? Find<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);

            if (child is T found)
            {
                return found;
            }

            if (Find<T>(child) is { } deeper)
            {
                return deeper;
            }
        }

        return null;
    }

    private CountingListBox Box(Side side) => side == Side.Right ? this.right : this.left;

    private void Error(string message)
    {
        this.Errors++;
        this.LastError = message;
    }

    /// <summary>Counts each binding error that WPF traces.</summary>
    private sealed class ErrorListener(WpfProbeHost host) : TraceListener
    {
        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message) => host.Error(message ?? "binding error");
    }
}
