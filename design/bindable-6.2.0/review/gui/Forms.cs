using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using SodaFlow;
using SodaFlow.Bindable.ObjectModel;

namespace Gui;

internal static class Forms
{
    internal sealed class OffForm : Form
    {
        internal OffForm() { this.StartPosition = FormStartPosition.Manual; this.Location = new Point(-32000, -32000); this.ShowInTaskbar = false; }
        protected override bool ShowWithoutActivation => true;
    }

    internal static TextBox Bound(Vm vm)
    {
        TextBox box = new();
        box.DataBindings.Add(new Binding("Text", vm.Text, "Value", false, DataSourceUpdateMode.OnPropertyChanged));
        return box;
    }

    internal sealed class Main : IDisposable
    {
        internal readonly OffForm Form = new();
        internal readonly Vm Vm;
        internal readonly TextBox Box;
        internal readonly ListBox List = new();
        internal readonly ComboBox Combo = new() { DropDownStyle = ComboBoxStyle.DropDownList };
        private bool setting;

        internal Main(IBindingScheduler? scheduler = null, bool selectedFirst = false, bool dialogBeforeSelector = false)
        {
            this.Vm = new Vm(scheduler ?? SynchronizationContextBindingScheduler.Capture(), selectedFirst);
            if (dialogBeforeSelector) this.Vm.Items.PropertyChanged += (_, _) => ShowDialogFor(this.Vm, 200, null);
            this.Box = Bound(this.Vm);
            this.Form.Controls.Add(this.Box); this.Form.Controls.Add(this.List); this.Form.Controls.Add(this.Combo);
            _ = this.Form.Handle; _ = this.Box.Handle; _ = this.List.Handle; _ = this.Combo.Handle;
        }

        // As a hand-written binding does: a list, and its selection in two directions.
        internal void BindList(ListControl control)
        {
            Vm vm = this.Vm;
            void SetItems() => control.DataSource = vm.Items.Value.ToList();
            void SetSelected() { if (control is ListBox l) l.SelectedItem = vm.Selected.Value; else ((ComboBox)control).SelectedItem = vm.Selected.Value; }
            SetItems(); SetSelected();
            EventHandler changed = (_, _) => vm.Selected.Value = control is ListBox l ? (string?)l.SelectedItem : (string?)((ComboBox)control).SelectedItem;
            if (control is ListBox list) list.SelectedIndexChanged += changed; else ((ComboBox)control).SelectedIndexChanged += changed;
            vm.Items.PropertyChanged += (_, _) => SetItems();
            vm.Selected.PropertyChanged += (_, _) => { if (!this.setting) { this.setting = true; try { SetSelected(); } finally { this.setting = false; } } };
        }

        internal string Shown => $"text={this.Box.Text} list={this.List.SelectedItem} combo={this.Combo.SelectedItem} {string.Join(" ", this.Notes)}";
        internal readonly List<string> Notes = new();
        public void Dispose() { this.Form.Dispose(); this.Vm.Dispose(); }
    }

    // A dialog with a text box on the same value. A thread types an x in it, and closes it.
    internal static void ShowDialogFor(Vm vm, int typeAfter, Action<OffForm, TextBox>? shown)
    {
        using OffForm dialog = new();
        TextBox box = Bound(vm);
        dialog.Controls.Add(box);
        IntPtr handle = IntPtr.Zero;
        dialog.Shown += (_, _) => { handle = box.Handle; shown?.Invoke(dialog, box); };
        System.Windows.Forms.Timer close = new() { Interval = typeAfter * 2 + 100 };
        close.Tick += (_, _) => { close.Stop(); dialog.Close(); };
        close.Start();
        if (shown == null) Native.Later(typeAfter, () => Native.PostMessageW(handle, Native.WmChar, (IntPtr)'x', IntPtr.Zero));
        dialog.ShowDialog();
        close.Dispose();
    }

    private static void Case(string name, Action<Main> start, Func<Main>? make = null, int ms = 900)
    {
        Main main = (make ?? (() => new Main()))();
        try
        {
            // A timer starts the case in the loop, and one ends it.
            System.Windows.Forms.Timer begin = new() { Interval = 30 }, end = new() { Interval = ms };
            begin.Tick += (_, _) => { begin.Stop(); start(main); };
            string shown = ""; end.Tick += (_, _) => { end.Stop(); shown = main.Shown; main.Form.Close(); };
            begin.Start(); end.Start();
            Application.Run(main.Form);
            Program.Write($"{name}\n    {main.Vm.Result(shown)}");
            begin.Dispose(); end.Dispose();
        }
        catch (Exception e) { Program.Write($"{name}\n    THREW {e}"); }
        finally { main.Dispose(); }
    }

    private static void SendBoth(Vm vm, bool dSecond) => Transaction.RunVoid(() =>
    {
        vm.ItemsCellSink.Send(dSecond ? new[] { "a", "d" } : new[] { "d", "a" });
        vm.SelectedCellSink.Send("d");
    });

    internal static void Type(IntPtr h, char c = 'x') => Native.PostMessageW(h, Native.WmChar, (IntPtr)c, IntPtr.Zero);

    internal static void Run()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Program.Write("    THREAD EXCEPTION " + e.Exception.GetType().Name + " " + e.Exception.Message);

        foreach (bool combo in new[] { false, true })
        foreach (bool selectedFirst in new[] { false, true })
        foreach (bool second in new[] { false, true })
        {
            Func<Main> make = () => { Main m = new(selectedFirst: selectedFirst); m.BindList(combo ? m.Combo : m.List); return m; };
            Case($"list and selection, one transaction, combo={combo} selectedFirst={selectedFirst} item second={second}", m => SendBoth(m.Vm, second), make, 250);
            Case($"list, then selection, two transactions, combo={combo} selectedFirst={selectedFirst} item second={second}", m => { m.Vm.ItemsCellSink.Send(second ? new[] { "a", "d" } : new[] { "d", "a" }); m.Vm.SelectedCellSink.Send("d"); }, make, 250);
        }
        Case("R2: a handler before the selector opens a dialog", m => SendBoth(m.Vm, true), () => { Main m = new(dialogBeforeSelector: true); m.BindList(m.List); return m; });

        void Dialogs(string kind, Action<Vm> send)
        {
            Case($"{kind}: ShowDialog, a posted WM_CHAR types later", m => { m.Vm.Open.PropertyChanged += (_, _) => ShowDialogFor(m.Vm, 150, null); send(m.Vm); });
            Case($"{kind}: ShowDialog, WM_CHAR to the main form was in the queue before the loop", m => { m.Vm.Open.PropertyChanged += (_, _) => ShowDialogFor(m.Vm, 100, static (_, _) => { }); send(m.Vm); Type(m.Box.Handle); });
            Case($"{kind}: ShowDialog, WM_CHAR in the queue before the last send", m => { m.Vm.Open.PropertyChanged += (_, _) => ShowDialogFor(m.Vm, 100, static (_, _) => { }); if (kind == "same job") { send(m.Vm); Type(m.Box.Handle); } else { m.Vm.OpenCellSink.Send(1); Type(m.Box.Handle); m.Vm.TextCellSink.Send("graph"); } });
            Case($"{kind}: ShowDialog, SendMessage(WM_CHAR) of another thread at the start of the handler", m => { IntPtr h = m.Box.Handle; m.Vm.Open.PropertyChanged += (_, _) => { Native.Later(0, () => Native.SendMessageW(h, Native.WmChar, (IntPtr)'x', IntPtr.Zero)); Thread.Sleep(60); ShowDialogFor(m.Vm, 100, static (_, _) => { }); }; send(m.Vm); });
            Case($"{kind}: ShowDialog, SendMessage(WM_CHAR) of another thread later", m => { IntPtr h = m.Box.Handle; m.Vm.Open.PropertyChanged += (_, _) => { Native.Later(120, () => Native.SendMessageW(h, Native.WmChar, (IntPtr)'x', IntPtr.Zero)); ShowDialogFor(m.Vm, 100, static (_, _) => { }); }; send(m.Vm); });
            Case($"{kind}: MessageBox, WM_CHAR later to the main form", m => { IntPtr h = m.Box.Handle; uint t = Native.GetCurrentThreadId(); m.Vm.Open.PropertyChanged += (_, _) => { Native.Later(120, () => Type(h)); Native.CloseMessageBoxLater(t, 300); MessageBox.Show("probe"); }; send(m.Vm); });
            Case($"{kind}: DoEvents, WM_CHAR was in the queue before", m => { m.Vm.Open.PropertyChanged += (_, _) => Application.DoEvents(); send(m.Vm); Type(m.Box.Handle); });
            Case($"{kind}: DoEvents loop, WM_CHAR later", m => { IntPtr h = m.Box.Handle; m.Vm.Open.PropertyChanged += (_, _) => { Native.Later(60, () => Type(h)); for (int i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(10); } }; send(m.Vm); });
            Case($"{kind}: ShowDialog, a WinForms timer writes the text", m => { m.Vm.Open.PropertyChanged += (_, _) => { System.Windows.Forms.Timer t = new() { Interval = 10 }; t.Tick += (_, _) => { t.Stop(); m.Box.Text = "timer x"; }; t.Start(); Thread.Sleep(50); ShowDialogFor(m.Vm, 100, static (_, _) => { }); }; send(m.Vm); });
            Case($"{kind}: ShowDialog, an item of the application (BeginInvoke) waits and writes the text", m => { m.Vm.Open.PropertyChanged += (_, _) => ShowDialogFor(m.Vm, 100, static (_, _) => { }); send(m.Vm); m.Form.BeginInvoke(new Action(() => m.Box.Text = "loaded x")); });
        }

        Dialogs("same job", static vm => Transaction.RunVoid(() => { vm.OpenCellSink.Send(1); vm.TextCellSink.Send("graph"); }));
        Dialogs("later job", static vm => { vm.OpenCellSink.Send(1); vm.TextCellSink.Send("graph"); });

        // An item of the application between the two sends.
        Case("later job: BeginInvoke between the two sends writes the text", m => { m.Vm.Open.PropertyChanged += (_, _) => ShowDialogFor(m.Vm, 100, static (_, _) => { }); m.Vm.OpenCellSink.Send(1); m.Form.BeginInvoke(new Action(() => m.Box.Text = "loaded x")); m.Vm.TextCellSink.Send("graph"); });

        // No loop at all. The user typed in a box that gives its text at the validation (the default of WinForms). A
        // refresh of the same transaction then takes the focus from the box, and the box gives its text to the value.
        foreach (string way in new[] { "Enabled bound to a cell", "Visible bound to a cell", "a handler moves the focus" })
        foreach (bool later in new[] { false, true })
            Case($"focus leaves the box in a refresh, {way}, {(later ? "text in a later job" : "text in the same job")}", m =>
            {
                TextBox box = m.Box; box.DataBindings.Clear();
                box.DataBindings.Add(new Binding("Text", m.Vm.Text, "Value", false, DataSourceUpdateMode.OnValidation));
                if (way[0] == 'E') box.DataBindings.Add("Enabled", m.Vm.Enabled, "Value"); else if (way[0] == 'V') box.DataBindings.Add("Visible", m.Vm.Enabled, "Value");
                else m.Vm.Enabled.PropertyChanged += (_, _) => m.List.Focus();
                void Note(string n) { lock (m.Vm.Log) m.Vm.Log.Add($"({n} {Environment.TickCount % 100000}: focused={box.Focused} text={box.Text})"); }
                box.Focus(); box.SelectAll(); Note("start");
                foreach (char c in "typed") Native.SendMessageW(box.Handle, Native.WmChar, (IntPtr)c, IntPtr.Zero);
                Native.Later(150, () => m.Form.BeginInvoke(new Action(() =>
                {
                    Note("before");
                    if (later) { m.Vm.EnabledCellSink.Send(false); m.Vm.TextCellSink.Send("graph"); }
                    else Transaction.RunVoid(() => { m.Vm.EnabledCellSink.Send(false); m.Vm.TextCellSink.Send("graph"); });
                })));
            }, ms: 6000);

        // A login dialog before Application.Run. WinForms removes its context at the end of that loop and installs a new one.
        SynchronizationContext.SetSynchronizationContext(null);
        OffForm login = new(); _ = login.Handle;
        SynchronizationContextBindingScheduler early = SynchronizationContextBindingScheduler.Capture();
        SynchronizationContext? first = SynchronizationContext.Current;
        using (Vm loginVm = new(early))
        {
            System.Windows.Forms.Timer t = new() { Interval = 50 }; t.Tick += (_, _) => { t.Stop(); loginVm.TextCellSink.Send("login"); login.BeginInvoke(new Action(login.Close)); }; t.Start(); login.ShowDialog();
        }
        login.Dispose();
        SynchronizationContext? between = SynchronizationContext.Current;
        Case("first job after a login dialog, the scheduler captured before it: ShowDialog, a posted WM_CHAR types later", m =>
        {
            m.Notes.Add($"(context: captured={first?.GetHashCode()} between={between?.GetType().Name} now={SynchronizationContext.Current?.GetHashCode()})");
            m.Vm.Open.PropertyChanged += (_, _) => ShowDialogFor(m.Vm, 150, null);
            Transaction.RunVoid(() => { m.Vm.OpenCellSink.Send(1); m.Vm.TextCellSink.Send("graph"); });
        }, () => new Main(early));
    }
}
