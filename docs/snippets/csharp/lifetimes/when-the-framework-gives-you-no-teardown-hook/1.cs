using SodaFlow;

// The names that WPF gives the control. They are here, thus the block compiles on each platform.
public class UserControl
{
}

internal sealed class TextBlock
{
    public string Text { get; set; } = string.Empty;
}

public partial class RateView
{
    private TextBlock RateText { get; } = new TextBlock();

    private void InitializeComponent()
    {
    }
}

public sealed class RateViewModel
{
    public Cell<decimal> Rate { get; } = Cell.Constant(1m);
}
