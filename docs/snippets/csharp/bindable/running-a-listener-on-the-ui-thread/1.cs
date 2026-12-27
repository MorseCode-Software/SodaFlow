using SodaFlow;
using SodaFlow.Bindable.ObjectModel;

internal sealed class StatusBar
{
    public string Text { get; set; } = string.Empty;
}

Stream<string> status = Stream.CreateSink<string>();
IBindingScheduler scheduler = null!;
StatusBar statusBar = new StatusBar();
