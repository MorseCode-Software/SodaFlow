using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace P2;

internal static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateDesktopW(string name, IntPtr dev, IntPtr mode, int flags, uint access, IntPtr sa);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcessW(string? app, StringBuilder cmd, IntPtr a, IntPtr b, bool inherit, int flags, IntPtr env, string? dir, ref StartupInfo si, out ProcessInfo pi);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr h, uint code);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo { public int cb; public string? r; public string? desktop; public string? title; public int x, y, xs, ys, xc, yc, fill, flags; public short show, cb2; public IntPtr r2, i, o, e; }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInfo { public IntPtr p, t; public int pid, tid; }

    [STAThread]
    private static void Main(string[] args)
    {
        // run <framework> <file> [kind]: starts this program on a desktop of its own.
        if (args[0] == "run")
        {
            string name = "bindrev" + Process.GetCurrentProcess().Id;
            if (CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero) == IntPtr.Zero) throw new InvalidOperationException("no desktop");
            StartupInfo si = new() { cb = Marshal.SizeOf<StartupInfo>(), desktop = "WinSta0\\" + name };
            StringBuilder cmd = new($"\"{Process.GetCurrentProcess().MainModule!.FileName}\" {args[1]} \"{args[2]}\" {(args.Length > 3 ? args[3] : "")}");
            if (!CreateProcessW(null, cmd, IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero, null, ref si, out ProcessInfo pi)) throw new InvalidOperationException("no process");
            if (WaitForSingleObject(pi.p, 165000) != 0) { TerminateProcess(pi.p, 99); Console.WriteLine("TIMEOUT"); }
            return;
        }

        using StreamWriter file = new(args[1]);
        Scenarios.Out = s => { file.WriteLine(s); file.Flush(); };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Scenarios.Out("UNHANDLED " + e.ExceptionObject);
        string? only = args.Length > 2 && args[2] != "" ? args[2] : null;
        Host host = args[0] == "forms" ? new FormsHost() : new WpfHost();
        Scenarios.Out($"{host.Name} {Environment.Version}");
        host.Extras(only);
        Scenarios.All(host, only);
        Scenarios.Out("done");
    }
}
