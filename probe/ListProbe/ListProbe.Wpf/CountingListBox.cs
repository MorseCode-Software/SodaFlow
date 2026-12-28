using System.Windows;
using System.Windows.Controls;

namespace ListProbe.Wpf;

/// <summary>A list box that counts the containers that it makes and the containers that it prepares.</summary>
public sealed class CountingListBox : ListBox
{
    public int Made { get; set; }

    public int Prepared { get; set; }

    protected override DependencyObject GetContainerForItemOverride()
    {
        this.Made++;

        return base.GetContainerForItemOverride();
    }

    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        this.Prepared++;
        base.PrepareContainerForItemOverride(element, item);
    }
}
