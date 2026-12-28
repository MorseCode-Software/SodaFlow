using System.ComponentModel;

namespace ListProbe;

/// <summary>The state of one item: its sort value and a name that sorts nothing.</summary>
public sealed record RowState(int Score, string Name);

/// <summary>
///     One row. The text box of the row binds <see cref="Text" /> two-way with the
///     default trigger of the platform, thus text that the probe types and does not
///     commit lives only in the text box. It survives only where the container
///     survives.
/// </summary>
public sealed class RowViewModel(int key) : INotifyPropertyChanged
{
    private string text = "row " + key;

    public int Key { get; } = key;

    public string Text
    {
        get => this.text;
        set
        {
            if (this.text == value)
            {
                return;
            }

            this.text = value;
            this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(this.Text)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public override string ToString() => "row " + this.Key;
}
