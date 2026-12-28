using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Themes.Fluent;

namespace ListProbe.Avalonia;

/// <summary>
///     Runs the 12 actions by itself at the start, writes the summary, and exits with
///     0 only where each one passed. With --headless, it runs with no display.
/// </summary>
public static class Program
{
    internal static bool Headless { get; private set; }

    internal static string SummaryPath { get; private set; } = string.Empty;

    internal static TimeSpan Limit { get; private set; } = ProbeRunner.DefaultLimit;

    internal static bool ChecksFocus { get; private set; } = true;

    [STAThread]
    public static int Main(string[] args)
    {
        Headless = args.Contains("--headless");
        Limit = ProbeRunner.LimitFrom(args);
        ChecksFocus = ProbeRunner.ChecksFocusFrom(args);
        SummaryPath = Path.GetFullPath(
            ProbeRunner.PathFrom(args) ?? (Headless ? "listprobe-avalonia-headless.txt" : "listprobe-avalonia.txt"));
        AppBuilder builder = AppBuilder.Configure<ProbeApplication>();

        builder = Headless
            ? builder.UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true })
            : builder.UsePlatformDetect();

        return builder.StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    /// <summary>The application, with the Fluent theme and the probe window.</summary>
    private sealed class ProbeApplication : Application
    {
        public override void Initialize() => this.Styles.Add(new FluentTheme());

        public override void OnFrameworkInitializationCompleted()
        {
            if (this.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                AvaloniaProbeHost host = new(Headless);
                desktop.MainWindow = host.Window;

                host.Window.Opened += async (_, _) =>
                {
                    int exitCode;

                    try
                    {
                        exitCode = await new ProbeRunner(host, Limit, ChecksFocus).RunAsync(SummaryPath);
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine(e);
                        exitCode = 2;
                    }

                    desktop.Shutdown(exitCode);
                };
            }

            base.OnFrameworkInitializationCompleted();
        }
    }
}
