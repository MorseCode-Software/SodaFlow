using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SodaFlow.Bindable.ObjectModel;
using SodaFlow.FSharp.Bindable.ObjectModel;
using SodaFlow.Samples.FSharpCounter.ViewModels;

namespace SodaFlow.Samples.FSharpCounter.Avalonia;

/// <summary>
///     Builds the F# view model and gives it to the window as its data context,
///     before the lifetime shows the window.
/// </summary>
/// <remarks>
///     This head is in C#, and the view model is in F#. The F# module
///     <c>CounterViewModel</c> is a static class to C#, and its function
///     <c>create</c> is a static method. The F# <c>BindableFactory</c> has a
///     public constructor that takes the scheduler.
/// </remarks>
// The last segment of the namespace is Avalonia. Thus, in the code of the namespace, the name
// Avalonia refers to this namespace and not to the root namespace of the framework. The C# Counter
// has the same problem, and its App explains it.
// ReSharper disable once InheritdocConsiderUsage
internal sealed class App : Application
{
    /// <inheritdoc />
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <inheritdoc />
    public override void OnFrameworkInitializationCompleted()
    {
        if (this.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            ICounterViewModel viewModel =
                CounterViewModel.create(new BindableFactory(SynchronizationContextBindingScheduler.Capture()));

            // The lifetime shows this window after this method returns, thus the window has its data
            // context before it is on the screen.
            desktop.MainWindow = new MainWindow { DataContext = viewModel };

            // The code that built the view model releases it.
            desktop.Exit += (_, _) => viewModel.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
