using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Logging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SodaFlow.Bindable.ObjectModel;

namespace ListProbe.Avalonia;

/// <summary>A window with two virtualizing list boxes side by side, and the instruments of the probe.</summary>
public sealed class AvaloniaProbeHost : IProbeHost
{
    private const double RowHeight = 24;

    private readonly bool headless;
    private readonly CountingListBox left;
    private readonly CountingListBox right;
    private readonly TextBox[] fields = [new() { Width = 200, Margin = new Thickness(8) }, new() { Width = 200, Margin = new Thickness(8) }];

    public AvaloniaProbeHost(bool headless)
    {
        this.headless = headless;
        this.left = MakeListBox();
        this.right = MakeListBox();
        Grid grid = new() { ColumnDefinitions = new ColumnDefinitions("*,*") };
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
            Height = (43 * RowHeight) + 80
        };

        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            this.Error(e.Exception.ToString());
            e.Handled = true;
        };

        Logger.Sink = new ErrorSink(this);
    }

    public Window Window { get; }

    public string Name => this.headless ? "Avalonia 11 net10.0 (headless)" : "Avalonia 11 net10.0";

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
            box.Bind(ItemsControl.ItemsSourceProperty, new Binding("Value") { Source = scenario.RowsValue });
        }

        box.Bind(
            SelectingItemsControl.SelectedItemProperty,
            new Binding("Value") { Source = scenario.SelectedValue, Mode = BindingMode.TwoWay });
    }

    public void BindControl(Scenario scenario, ControlCollection items)
    {
        this.Unbind();
        CountingListBox box = this.left;
        box.ItemsSource = items;
        box.Bind(
            SelectingItemsControl.SelectedItemProperty,
            new Binding("Value") { Source = scenario.SelectedValue, Mode = BindingMode.TwoWay });
    }

    public void BindValidation(IValidatedBindableValue<string> a, IValidatedBindableValue<string> b)
    {
        IValidatedBindableValue<string>[] values = [a, b];

        for (int field = 0; field < 2; field++)
        {
            this.fields[field].Bind(
                TextBox.TextProperty,
                new Binding("Value")
                {
                    Source = values[field],
                    Mode = BindingMode.TwoWay,
                    UpdateSourceTrigger = UpdateSourceTrigger.Explicit
                });
        }
    }

    public void UnbindValidation()
    {
        foreach (TextBox field in this.fields)
        {
            field.ClearValue(TextBox.TextProperty);
        }
    }

    public void WriteField(int field, string text)
    {
        this.fields[field].Text = text;
        BindingOperations.GetBindingExpressionBase(this.fields[field], TextBox.TextProperty)?.UpdateSource();
    }

    public string FieldText(int field) => this.fields[field].Text ?? string.Empty;

    public IReadOnlyList<string> FieldErrors(int field) =>
        [.. (DataValidationErrors.GetErrors(this.fields[field]) ?? []).Select(static error => error?.ToString() ?? string.Empty)];

    public bool FieldHasError(int field) => DataValidationErrors.GetHasErrors(this.fields[field]);

    public void BindPlain(Side side, IList list)
    {
        this.Unbind();
        this.Box(side).ItemsSource = list;
    }

    public void Unbind()
    {
        foreach (CountingListBox box in new[] { this.left, this.right })
        {
            box.ClearValue(SelectingItemsControl.SelectedItemProperty);
            box.ClearValue(ItemsControl.ItemsSourceProperty);
        }
    }

    public async Task IdleAsync()
    {
        for (int pass = 0; pass < 2; pass++)
        {
            if (this.headless)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }

            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            this.Window.UpdateLayout();
        }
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
        this.Window.UpdateLayout();

        if (ScrollViewerOf(this.Box(side)) is { } scrollViewer)
        {
            scrollViewer.Offset = new Vector(0, index * RowHeight);
        }

        this.Window.UpdateLayout();
    }

    public double ScrollOffset(Side side) => ScrollViewerOf(this.Box(side))?.Offset.Y ?? -1;

    public object? FirstVisibleItem(Side side)
    {
        CountingListBox box = this.Box(side);
        int index = (int)Math.Round(this.ScrollOffset(side) / RowHeight);

        return index >= 0 && index < box.ItemCount ? box.Items[index] : null;
    }

    public object? SelectedItem(Side side) => this.Box(side).SelectedItem;

    public void Select(Side side, object item) => this.Box(side).SelectedItem = item;

    public bool IsSelectedContainer(Side side, object item) =>
        this.Box(side).ContainerFromItem(item) is ListBoxItem { IsSelected: true };

    public bool TypeInto(Side side, object item, string text)
    {
        if (this.TextBoxOf(side, item) is not { } textBox)
        {
            return false;
        }

        this.Window.Activate();
        textBox.Focus();
        textBox.Text = text;

        return textBox.IsFocused;
    }

    public object? FocusedItem() =>
        (TopLevel.GetTopLevel(this.Window)?.FocusManager?.GetFocusedElement() as StyledElement)?.DataContext;

    public string? TextOf(Side side, object item) => this.TextBoxOf(side, item)?.Text;

    public int ItemCount(Side side) => this.Box(side).ItemCount;

    public bool Holds(Side side, object item) => this.Box(side).Items.Contains(item);

    private static CountingListBox MakeListBox()
    {
        CountingListBox box = new()
        {
            Height = 43 * RowHeight,
            ItemTemplate = new FuncDataTemplate<RowViewModel>(
                static (_, _) => new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Height = RowHeight,
                    Children =
                    {
                        new TextBlock { Width = 90, [!TextBlock.TextProperty] = new Binding("Key") },
                        new TextBox
                        {
                            Width = 140,
                            MinHeight = 0,
                            Height = RowHeight,
                            Padding = new Thickness(0),
                            [!TextBox.TextProperty] = new Binding("Text") { UpdateSourceTrigger = UpdateSourceTrigger.LostFocus }
                        }
                    }
                })
        };

        // The Fluent theme gives an item a padding and a least height. The probe needs one height for
        // each row, thus an offset gives the index of the first row.
        box.Styles.Add(
            new Style(static selector => selector.OfType<ListBoxItem>())
            {
                Setters =
                {
                    new Setter(TemplatedControl.PaddingProperty, new Thickness(0)),
                    new Setter(Layoutable.MinHeightProperty, 0d),
                    new Setter(Layoutable.HeightProperty, RowHeight)
                }
            });

        return box;
    }

    private static ScrollViewer? ScrollViewerOf(Visual root) => root.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    private TextBox? TextBoxOf(Side side, object item) =>
        this.Box(side).ContainerFromItem(item) is Visual container
            ? container.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()
            : null;

    private CountingListBox Box(Side side) => side == Side.Right ? this.right : this.left;

    private void Error(string message)
    {
        this.Errors++;
        this.LastError = message;
    }

    /// <summary>Counts each binding error that Avalonia logs.</summary>
    private sealed class ErrorSink(AvaloniaProbeHost host) : ILogSink
    {
        public bool IsEnabled(LogEventLevel level, string area) => level >= LogEventLevel.Error && area == LogArea.Binding;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) =>
            host.Error(messageTemplate);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues) =>
            host.Error(messageTemplate + " " + string.Join(", ", propertyValues));
    }
}
