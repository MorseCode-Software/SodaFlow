using System;
using System.IO;
using System.Windows;

namespace ListProbe.Wpf;

/// <summary>
///     Runs the 12 actions by itself at the start, writes the summary, and exits with
///     0 only where each one passed.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Application application = new() { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        WpfProbeHost host = new();
        string summaryPath = Path.GetFullPath(
            ProbeRunner.PathFrom(args) ?? $"listprobe-{(host.Name.Contains("481") ? "wpf-net481" : "wpf-net10")}.txt");

        TimeSpan limit = ProbeRunner.LimitFrom(args);
        int exitCode = 2;

        host.Window.Loaded += async (_, _) =>
        {
            try
            {
                exitCode = await new ProbeRunner(host, limit, ProbeRunner.ChecksFocusFrom(args)).RunAsync(summaryPath);
            }
            catch (Exception e)
            {
                Console.WriteLine(e);
                exitCode = 2;
            }

            application.Shutdown(exitCode);
        };

        application.Run(host.Window);

        return exitCode;
    }
}
