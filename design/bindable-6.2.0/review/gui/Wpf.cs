using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Forms.Integration;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using SodaFlow;
using SodaFlow.Bindable.ObjectModel;

namespace Gui;

internal static class Wpf
{
    private static Window NewWindow() => new() { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, Width = 200, Height = 200, ShowInTaskbar = false };

    private static TextBox Bound(Vm vm)
    {
        TextBox box = new();
        box.SetBinding(TextBox.TextProperty, new Binding("Value") { Source = vm.Text, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        return box;
    }

    // A message to the window gets to WPF as the input of the user does, through the window procedure. It types an x.
    private static IntPtr InputOf(Window window, TextBox box)
    {
        IntPtr handle = new WindowInteropHelper(window).EnsureHandle();
        HwndSource.FromHwnd(handle)!.AddHook((IntPtr h, int m, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (m == Native.WmApp) { handled = true; TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, box, "x")); }
            return IntPtr.Zero;
        });
        return handle;
    }

    private static void Type(IntPtr h) => Native.PostMessageW(h, Native.WmApp, IntPtr.Zero, IntPtr.Zero);

    private sealed class Main : IDisposable
    {
        internal readonly Window Window = NewWindow();
        internal readonly Vm Vm;
        internal readonly TextBox Box;
        internal readonly ListBox List = new();
        internal readonly ComboBox Combo = new();
        internal readonly System.Windows.Forms.TextBox HostedBox;
        internal readonly WindowsFormsHost Host = new();
        internal readonly IntPtr Handle;

        internal Main(IBindingScheduler scheduler, int bind, bool selectedFirst, bool dialogBeforeSelector)
        {
            this.Vm = new Vm(scheduler, selectedFirst);
            if (dialogBeforeSelector) this.Vm.Items.PropertyChanged += (_, _) => Dialog(this.Vm, false);
            this.Box = Bound(this.Vm);
            this.HostedBox = Forms.Bound(this.Vm);
            this.Host.Child = this.HostedBox;
            StackPanel panel = new(); panel.Children.Add(this.Box); panel.Children.Add(this.List); panel.Children.Add(this.Combo); panel.Children.Add(this.Host);
            this.Window.Content = panel;
            System.Windows.Controls.Primitives.Selector? selector = bind == 1 ? this.List : bind == 2 ? this.Combo : null;
            if (selector != null)
            {
                selector.SetBinding(ItemsControl.ItemsSourceProperty, new Binding("Value") { Source = this.Vm.Items });
                selector.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, new Binding("Value") { Source = this.Vm.Selected, Mode = BindingMode.TwoWay });
            }
            this.Handle = InputOf(this.Window, this.Box);
        }

        internal string Shown => $"text={this.Box.Text} hosted={this.HostedBox.Text} list={this.List.SelectedItem} combo={this.Combo.SelectedItem}";
        public void Dispose() => this.Vm.Dispose();
    }

    private static void Dialog(Vm vm, bool type)
    {
        Window dialog = NewWindow();
        TextBox box = Bound(vm);
        dialog.Content = box;
        IntPtr handle = InputOf(dialog, box);
        if (type) Native.Later(150, () => Type(handle));
        DispatcherTimer close = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
        close.Tick += (_, _) => { close.Stop(); dialog.Close(); };
        close.Start();
        dialog.ShowDialog();
    }

    private static void Case(string name, Action<Main> start, int bind = 0, bool selectedFirst = false, bool dialogBeforeSelector = false, int ms = 1000, Func<IBindingScheduler>? scheduler = null)
    {
        DispatcherFrame frame = new();
        Main main = new((scheduler ?? (() => new SynchronizationContextBindingScheduler(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher))))(), bind, selectedFirst, dialogBeforeSelector);
        try
        {
            main.Window.Show();
            // One job first, thus the next job is not the first job of the thread.
            main.Vm.EventStreamSink.Send(0); main.Vm.OpenCellSink.Send(-1);
            DispatcherTimer begin = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) }, end = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(ms) };
            begin.Tick += (_, _) => { begin.Stop(); start(main); };
            end.Tick += (_, _) => { end.Stop(); frame.Continue = false; };
            begin.Start(); end.Start();
            Dispatcher.PushFrame(frame);
            Program.Write($"{name}\n    {main.Vm.Result(main.Shown)}");
        }
        catch (Exception e) { Program.Write($"{name}\n    THREW {e}"); }
        finally { main.Window.Close(); main.Dispose(); }
    }

    private static void SendBoth(Vm vm) => Transaction.RunVoid(() => { vm.ItemsCellSink.Send(new[] { "d", "a" }); vm.SelectedCellSink.Send("d"); });

    private static void OnOpen(Main m, Action a) => m.Vm.Open.PropertyChanged += (_, _) => { if (m.Vm.Open.Value == 1) a(); };

    internal static void Run(bool reuse)
    {
        if (reuse) BaseCompatibilityPreferences.ReuseDispatcherSynchronizationContextInstance = true;
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        dispatcher.UnhandledException += (_, e) => { e.Handled = true; Program.Write("    DISPATCHER EXCEPTION " + e.Exception.GetType().Name + " " + e.Exception.Message); };

        foreach (int bind in new[] { 1, 2 })
        foreach (bool selectedFirst in new[] { false, true })
        {
            Case($"list and selection, one transaction, {(bind == 1 ? "ListBox" : "ComboBox")} selectedFirst={selectedFirst}", m => SendBoth(m.Vm), bind, selectedFirst, ms: 250);
            Case($"list, then selection, two transactions, {(bind == 1 ? "ListBox" : "ComboBox")} selectedFirst={selectedFirst}", m => { m.Vm.ItemsCellSink.Send(new[] { "d", "a" }); m.Vm.SelectedCellSink.Send("d"); }, bind, selectedFirst, ms: 250);
        }
        Case("R2: a handler before the selector opens a dialog", m => SendBoth(m.Vm), 1, false, true);

        void Dialogs(string kind, Action<Vm> send, Func<IBindingScheduler>? scheduler = null)
        {
            void C(string name, Action<Main> start) => Case($"{kind}: {name}", start, scheduler: scheduler);
            C("ShowDialog, input later", m => { OnOpen(m, () => Dialog(m.Vm, true)); send(m.Vm); });
            C("ShowDialog, input was in the queue before the loop", m => { OnOpen(m, () => Dialog(m.Vm, false)); send(m.Vm); Type(m.Handle); });
            C("ShowDialog, SendMessage of another thread at the start of the handler", m => { OnOpen(m, () => { Native.Later(0, () => Native.SendMessageW(m.Handle, Native.WmApp, IntPtr.Zero, IntPtr.Zero)); Thread.Sleep(60); Dialog(m.Vm, false); }); send(m.Vm); });
            C("PushFrame, input later", m => { OnOpen(m, () => { DispatcherFrame f = new(); Native.Later(100, () => Type(m.Handle)); Native.Later(300, () => f.Continue = false); dispatcher.PushFrame2(f); }); send(m.Vm); });
            C("MessageBox, input later", m => { uint t = Native.GetCurrentThreadId(); OnOpen(m, () => { Native.Later(120, () => Type(m.Handle)); Native.CloseMessageBoxLater(t, 350); MessageBox.Show("probe"); }); send(m.Vm); });
            C("MessageBox, WM_CHAR later in a hosted WinForms box", m => { uint t = Native.GetCurrentThreadId(); IntPtr h = m.HostedBox.Handle; OnOpen(m, () => { Native.Later(120, () => Forms.Type(h)); Native.CloseMessageBoxLater(t, 350); MessageBox.Show("probe"); }); send(m.Vm); });
            C("WinForms ShowDialog, WM_CHAR later in its box", m => { OnOpen(m, () => Forms.ShowDialogFor(m.Vm, 150, null)); send(m.Vm); });
            C("Dispatcher.Invoke writes the box of the user in the handler", m => { OnOpen(m, () => dispatcher.Invoke(() => m.Box.Text = "invoke x")); send(m.Vm); });
            C("ShowDialog, a BeginInvoke of the application waits and writes the text", m => { OnOpen(m, () => Dialog(m.Vm, false)); send(m.Vm); dispatcher.BeginInvoke(new Action(() => m.Box.Text = "loaded x")); });
        }

        void Same(Vm vm) => Transaction.RunVoid(() => { vm.OpenCellSink.Send(1); vm.TextCellSink.Send("graph"); });
        void Later(Vm vm) { vm.OpenCellSink.Send(1); vm.TextCellSink.Send("graph"); }
        Func<IBindingScheduler> low = () => new SynchronizationContextBindingScheduler(new DispatcherSynchronizationContext(dispatcher, DispatcherPriority.ContextIdle));
        Dialogs("same job", Same);
        Dialogs("later job", Later);
        Dialogs("same job, scheduler at ContextIdle", Same, low);
        Dialogs("later job, scheduler at ContextIdle", Later, low);
        // No loop at all. The user typed in a box with the default trigger of WPF (LostFocus), and a refresh of the same
        // transaction moves the focus.
        foreach (string way in new[] { "handler moves the focus", "IsEnabled bound to a cell", "handler removes the box" })
        foreach (bool later in new[] { false, true })
            Case($"focus leaves the box in a refresh, {way}, {(later ? "text in a later job" : "text in the same job")}", m =>
            {
                TextBox box = m.Box;
                box.SetBinding(TextBox.TextProperty, new Binding("Value") { Source = m.Vm.Text, Mode = BindingMode.TwoWay });
                if (way[0] == 'I') box.SetBinding(UIElement.IsEnabledProperty, new Binding("Value") { Source = m.Vm.Enabled });
                else m.Vm.Enabled.PropertyChanged += (_, _) => { if (way.Contains("moves")) m.List.Focus(); else ((StackPanel)m.Window.Content).Children.Remove(box); };
                m.Window.Activate(); m.List.Focusable = true; box.Focus(); box.SelectAll(); Type(m.Handle);
                DispatcherTimer t = new() { Interval = TimeSpan.FromMilliseconds(150) };
                t.Tick += (_, _) =>
                {
                    t.Stop(); lock (m.Vm.Log) m.Vm.Log.Add($"(before: focused={box.IsKeyboardFocused} logical={box.IsFocused} text={box.Text})");
                    if (later) { m.Vm.EnabledCellSink.Send(false); m.Vm.TextCellSink.Send("graph"); }
                    else Transaction.RunVoid(() => { m.Vm.EnabledCellSink.Send(false); m.Vm.TextCellSink.Send("graph"); });
                };
                t.Start();
            }, ms: 600);
        Case("the list is set in Dispatcher.Invoke (row 13)", m => { m.List.ItemsSource = new[] { "a", "b", "c" }; m.List.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, new Binding("Value") { Source = m.Vm.Selected, Mode = BindingMode.TwoWay }); m.Vm.Items.PropertyChanged += (_, _) => dispatcher.Invoke(() => m.List.ItemsSource = m.Vm.Items.Value); SendBoth(m.Vm); }, ms: 300);
    }

    private static void PushFrame2(this Dispatcher _, DispatcherFrame f) { f.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(static () => { })); DispatcherTimer t = new() { Interval = TimeSpan.FromMilliseconds(20) }; t.Tick += static (_, _) => { }; t.Start(); Dispatcher.PushFrame(f); t.Stop(); }
}
