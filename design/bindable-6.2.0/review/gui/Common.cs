using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using SodaFlow;
using SodaFlow.Bindable.ObjectModel;

namespace Gui;

internal static class Native
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern bool PostMessageW(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr SendMessageW(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateDesktopW(string name, IntPtr dev, IntPtr mode, int flags, uint access, IntPtr sa);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcessW(string? app, StringBuilder cmd, IntPtr a, IntPtr b, bool inherit, int flags, IntPtr env, string? dir, ref StartupInfo si, out ProcessInfo pi);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr h, uint code);
    internal delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] internal static extern bool EnumThreadWindows(uint thread, EnumProc p, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
    internal const int WmChar = 0x102, WmClose = 0x10, WmCommand = 0x111, WmApp = 0x8001;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo { public int cb; public string? r; public string? desktop; public string? title; public int x, y, xs, ys, xc, yc, fill, flags; public short show, cb2; public IntPtr r2, i, o, e; }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInfo { public IntPtr p, t; public int pid, tid; }

    // Starts this program on a desktop of its own, thus no window of it is on the screen of the owner.
    internal static void RunOnOwnDesktop(string exe, string args, uint timeout)
    {
        string name = "bindrev" + Process.GetCurrentProcess().Id;
        IntPtr desktop = CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new InvalidOperationException("no desktop");
        StartupInfo si = new() { cb = Marshal.SizeOf<StartupInfo>(), desktop = "WinSta0\\" + name };
        if (!CreateProcessW(null, new StringBuilder($"\"{exe}\" {args}"), IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero, null, ref si, out ProcessInfo pi)) throw new InvalidOperationException("no process " + Marshal.GetLastWin32Error());
        if (WaitForSingleObject(pi.p, timeout) != 0) { TerminateProcess(pi.p, 99); Console.WriteLine("TIMEOUT, stopped " + pi.pid); }
        CloseDesktop(desktop);
    }

    // Closes a message box of the thread after a time.
    internal static void CloseMessageBoxLater(uint thread, int ms) => Later(ms, () =>
        EnumThreadWindows(thread, (h, _) => { StringBuilder s = new(64); GetClassNameW(h, s, 64); if (s.ToString() == "#32770") { PostMessageW(h, WmCommand, (IntPtr)1, IntPtr.Zero); PostMessageW(h, WmCommand, (IntPtr)2, IntPtr.Zero); } return true; }, IntPtr.Zero));

    internal static void Later(int ms, Action a) => new Thread(() => { Thread.Sleep(ms); a(); }) { IsBackground = true }.Start();
}

internal sealed class Vm : IDisposable
{
    internal readonly CellSink<int> OpenCellSink = Cell.CreateSink(0);
    internal readonly CellSink<IReadOnlyList<string>> ItemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(new[] { "a", "b", "c" });
    internal readonly CellSink<string?> SelectedCellSink = Cell.CreateSink<string?>("b");
    internal readonly CellSink<string> TextCellSink = Cell.CreateSink("old");
    internal readonly StreamSink<int> EventStreamSink = SodaFlow.Stream.CreateSink<int>();
    internal readonly CellSink<bool> EnabledCellSink = Cell.CreateSink(true);
    internal readonly List<string> Log = new();
    private readonly List<IDisposable> keep = new();
    public IOneWayBindableValue<int> Open { get; }
    public IOneWayBindableValue<bool> Enabled { get; }
    public IOneWayBindableValue<IReadOnlyList<string>> Items { get; }
    public ITwoWayBindableValue<string?> Selected { get; }
    public ITwoWayBindableValue<string> Text { get; }
    internal readonly IBindingScheduler Scheduler;

    // The sequence of the listeners gives the sequence of the posts.
    internal Vm(IBindingScheduler scheduler, bool selectedFirst = false)
    {
        this.Scheduler = scheduler;
        BindableFactory f = new(scheduler);
        this.Open = f.CreateOneWay(this.OpenCellSink);
        this.Enabled = f.CreateOneWay(this.EnabledCellSink);
        if (selectedFirst) { this.Selected = f.CreateTwoWay(this.SelectedCellSink); this.Items = f.CreateOneWay(this.ItemsCellSink); }
        else { this.Items = f.CreateOneWay(this.ItemsCellSink); this.Selected = f.CreateTwoWay(this.SelectedCellSink); }
        this.Text = f.CreateTwoWay(this.TextCellSink);
        this.keep.AddRange(new IDisposable[] { this.Open, this.Enabled, this.Items, this.Selected, this.Text,
            this.SelectedCellSink.Updates().Listen(v => { lock (this.Log) this.Log.Add("sel:" + (v ?? "null")); }), this.TextCellSink.Updates().Listen(v => { lock (this.Log) this.Log.Add("text:" + v); }) });
    }

    internal string Result(string shown)
    {
        lock (this.Log) return $"graph [{string.Join(", ", this.Log)}] cells sel={this.SelectedCellSink.Sample() ?? "null"} text={this.TextCellSink.Sample()} | shows {shown}";
    }

    public void Dispose() => this.keep.ForEach(static k => k.Dispose());
}

internal static class Program
{
    internal static StreamWriter Out = null!;
    internal static void Write(string s) { Out.WriteLine(s); Out.Flush(); }

    [STAThread]
    private static void Main(string[] args)
    {
        if (args[0] == "run")
        {
            string exe = Process.GetCurrentProcess().MainModule!.FileName!;
            string file = args[2];
            if (File.Exists(file)) File.Delete(file);
            Native.RunOnOwnDesktop(exe, $"{args[1]} \"{file}\"", 110000);
            Console.WriteLine(File.Exists(file) ? File.ReadAllText(file) : "no output");
            return;
        }

        Out = new StreamWriter(args[1]);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write("UNHANDLED " + e.ExceptionObject);
        Write($"{args[0]} {Environment.Version} {typeof(IBindingScheduler).Assembly.Location}");
        if (args[0] == "forms") Forms.Run(); else if (args[0] == "wpfreuse") Wpf.Run(true); else Wpf.Run(false);
        Write("done");
    }
}
