using System;
using Avalonia.Controls;

namespace ListProbe.Avalonia;

/// <summary>A list box that counts the containers that it makes and the containers that it prepares.</summary>
public sealed class CountingListBox : ListBox
{
    public CountingListBox() =>
        this.SelectionChanged += (_, _) =>
        {
            this.SelectionChanges++;
            this.Changed?.Invoke(this.SelectedItem);
        };

    public System.Action<object?>? Changed { get; set; }

    public int Made { get; set; }

    public int Prepared { get; set; }

    public int SelectionChanges { get; set; }

    protected override Type StyleKeyOverride => typeof(ListBox);

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
    {
        this.Made++;

        return base.CreateContainerForItemOverride(item, index, recycleKey);
    }

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        this.Prepared++;
        base.PrepareContainerForItemOverride(container, item, index);
    }
}
