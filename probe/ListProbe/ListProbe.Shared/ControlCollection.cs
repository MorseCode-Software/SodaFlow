using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace ListProbe;

/// <summary>
///     The control of the probe: a plain observable collection, with no SodaFlow
///     between it and the list box. The probe applies to it each event that the
///     bindable list raised, with the same operation, or with a reset.
/// </summary>
public sealed class ControlCollection(IEnumerable<RowViewModel> rows, bool resetsEachChange)
    : ObservableCollection<RowViewModel>(rows)
{
    /// <summary>Applies one event of the bindable list, whose content is <paramref name="after" /> now.</summary>
    public void Apply(NotifyCollectionChangedEventArgs e, IReadOnlyList<RowViewModel> after)
    {
        if (resetsEachChange || e.Action == NotifyCollectionChangedAction.Reset)
        {
            this.ReplaceAll(after);

            return;
        }

        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                this.Insert(e.NewStartingIndex, (RowViewModel)e.NewItems![0]!);
                break;
            case NotifyCollectionChangedAction.Remove:
                this.RemoveAt(e.OldStartingIndex);
                break;
            case NotifyCollectionChangedAction.Move:
                this.Move(e.OldStartingIndex, e.NewStartingIndex);
                break;
            case NotifyCollectionChangedAction.Replace:
                this[e.NewStartingIndex] = (RowViewModel)e.NewItems![0]!;
                break;
        }
    }

    /// <summary>Replaces the content and raises one reset, as a list that does not know the operations does.</summary>
    private void ReplaceAll(IReadOnlyList<RowViewModel> after)
    {
        this.CheckReentrancy();
        this.Items.Clear();

        foreach (RowViewModel row in after)
        {
            this.Items.Add(row);
        }

        this.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Count"));
        this.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        this.OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
