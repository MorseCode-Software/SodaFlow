using System.Diagnostics;
using System.Windows;
using SodaFlow.Bindable.ObjectModel;
using SodaFlow.Samples.Bounce.ViewModels;
using SodaFlow.Time;

namespace SodaFlow.Samples.Bounce.Wpf;

/// <summary>
///     Builds the view model, gives it to the window as its data context, and
///     shows the window.
/// </summary>
/// <remarks>
///     <para>
///         The window does not build its own view model, and that is the purpose
///         of this class. A view that constructs the object that it binds to knows
///         the concrete type and the factory that makes it, and a bind to
///         <see cref="IBounceViewModel" /> prevents that. The window receives the
///         data context, and this code assembles the sample.
///     </para>
///     <para>
///         This also gives the window its data context before the window shows,
///         and not during its constructor. For that cause there is no
///         <c>StartupUri</c>. StartupUri constructs the window and shows it in one
///         step, and gives no position to set the data context.
///     </para>
///     <para>
///         This code also sets the binding scheduler here, before the first
///         bindable, thus no subsequent code depends on the thread of a bindable.
///     </para>
/// </remarks>
// ReSharper disable once InheritdocConsiderUsage
internal sealed partial class App
{
    private SecondsTimerSystem? timers;

    private IBounceViewModel? viewModel;

    /// <inheritdoc />
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // The clock belongs to the startup and not to the view model. The timer system keeps a thread
        // until the startup disposes it at exit, thus one timer system serves the full sample.
        this.timers = new SecondsTimerSystem(handleException: static ex => Trace.WriteLine(ex));

        this.viewModel =
            BounceViewModel.Create(
                bindableFactory: new BindableFactory(SynchronizationContextBindingScheduler.Capture()),
                timers: this.timers);

        MainWindow window = new() { DataContext = this.viewModel };

        window.Show();
    }

    /// <inheritdoc />
    /// <remarks>
    ///     Only the bindable properties use this. The balls do not use it, because
    ///     they are behaviors and no code subscribes to a behavior. The code that
    ///     built the view model releases it, and that is the sample and not the
    ///     window. The timer system stops last. A write of the selection starts a
    ///     scene again, and the scene asks the timer system for an alarm. A timer
    ///     system that stopped refuses the alarm with an ObjectDisposedException.
    /// </remarks>
    protected override void OnExit(ExitEventArgs e)
    {
        this.viewModel?.Dispose();
        this.timers?.Dispose();

        base.OnExit(e);
    }
}
