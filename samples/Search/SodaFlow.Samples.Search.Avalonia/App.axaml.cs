using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SodaFlow.Bindable.ObjectModel;
using SodaFlow.Samples.Search.ViewModels;

namespace SodaFlow.Samples.Search.Avalonia;

/// <summary>
///     Builds the view model and gives it to the window as its data context,
///     before the lifetime shows the window.
/// </summary>
/// <remarks>
///     The window does not build its own view model. A view that constructs the
///     object that it binds to knows the concrete type and the factory that makes
///     it, and a bind to <see cref="ISearchViewModel" /> prevents that. The window
///     receives the data context, and this code does the composition. Compare the
///     WPF head, which does the same operation in <c>OnStartup</c>.
/// </remarks>
// The last segment of the namespace is Avalonia. Thus, in the code of the namespace, the name
// Avalonia refers to this namespace and not to the root namespace of the framework. A full name
// such as Avalonia.Controls.Window is then an error that is difficult to read. The using
// directives above the namespace do not have this problem, thus this code uses them and no full
// names.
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
            ISearchViewModel viewModel =
                SearchViewModel.Create(
                    bindableFactory: new BindableFactory(SynchronizationContextBindingScheduler.Capture()),
                    search: Catalog.SearchAsync,
                    handleException: static exception => Trace.TraceError(exception.ToString()));

            // This code assigns the window and does not show it. The lifetime shows this window
            // after this method returns, thus the window has its data context before it is on
            // the screen.
            desktop.MainWindow = new MainWindow { DataContext = viewModel };

            // Disposal of the view model also removes the async pipeline and cancels each
            // operation in it. The code that built one releases it, and that is the sample.
            desktop.Exit += (_, _) => viewModel.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
