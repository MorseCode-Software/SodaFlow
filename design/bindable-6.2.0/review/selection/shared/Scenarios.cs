using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SodaFlow;
using SodaFlow.Bindable.ObjectModel;

namespace P2;

/// <summary>A control that shows the pair.</summary>
public sealed class Box
{
    public Func<string> Shown = static () => "";
    // Picks an item or clears, as the control does for an input of the user.
    public Action<object?> Pick = static _ => { };
}

public abstract class Host
{
    public abstract string Name { get; }
    public abstract string[] Kinds { get; }
    public abstract IBindingScheduler Scheduler { get; }
    // Binds one control of the kind to the pair.
    public abstract Box Make<T>(string kind, Vm<T> vm);
    public abstract void Idle();
    // A real nested loop. The body runs in it.
    public abstract void Dialog(Action body);
    public abstract void Reset();
    public abstract void Later(Action a);
    public abstract void Extras(string? only);
}

public static class Scenarios
{
    internal static bool only2 = Environment.GetEnvironmentVariable("ONLY_N1") != null;
    public static Action<string> Out = Console.WriteLine;
    private static string S(object? o) => o?.ToString() ?? "null";

    // Runs a scenario with the rule off (6.1.1) and on (the pair).
    internal static void Two<T>(Host host, string kind, string name, IReadOnlyList<T> items, T selected, Action<Vm<T>, Box, Action> run, bool selectedFirst = false, Action<Vm<T>>? before = null, IEqualityComparer<T>? comparer = null, int boxes = 1, IBindingScheduler? scheduler = null)
    {
        int[] rules = { 0, 7, 9, 8 }; string[] result = new string[4], logs = new string[4];
        for (int i = 0; i < 4; i++)
        {
            string error = "";
            using Vm<T> vm = new(scheduler ?? host.Scheduler, rules[i], items, selected, selectedFirst, comparer);
            Box box = new();
            Pair<T> p = vm.Pair;
            try
            {
                before?.Invoke(vm);
                box = host.Make(kind, vm);
                List<Box> more = Enumerable.Range(1, boxes - 1).Select(_ => host.Make(kind, vm)).ToList();
                host.Idle();
                lock (vm.Log) { if (vm.Log.Count > 0) vm.Log.Insert(0, "[at start]"); vm.Log.Add("|"); }
                p.Monitor(); run(vm, box, host.Idle);
                host.Idle(); host.Idle();
                foreach (Box b in more) error += " box2=" + b.Shown();
            }
            catch (Exception e) { error = " THREW " + e.GetType().Name + " " + e.Message.Split('\n')[0]; }
            string shown; try { shown = box.Shown(); } catch (Exception e) { shown = e.GetType().Name; }
            result[i] = $"graph={S(vm.SelectedCellSink.Sample())} shows={shown}{error}{(p.Reposts > Pair<T>.Limit ? " LIVELOCK" : "")}{(p.Cleared > 0 ? " cleared=" + p.Cleared : "")}{(p.InvalidShown > 0 ? " INVALID" : "")}{(vm.TextCellSink.Sample() != "old" ? " text=" + vm.TextCellSink.Sample() : "")}";
            lock (vm.Log) logs[i] = string.Join(" ", vm.Log);
            host.Reset();
        }
        Out($"{host.Name,-9}|{kind,-26}|{name,-46}|{(result[0] == result[1] && result[1] == result[2] && result[2] == result[3] ? "same " : "DIFF ")}|6.1.1 {result[0]} |graph {result[1]} |narrow {result[2]} |required {result[3]}");
        Out($"      6.1.1: {logs[0]}"); Out($"      graph: {logs[1]}"); Out($"      narr : {logs[2]}"); Out($"      requi: {logs[3]}");
    }

    public static void All(Host host, string? only = null)
    {
        foreach (string kind in host.Kinds)
        {
            if (only != null && kind != only) continue;
            string[] abc = { "a", "b", "c" };
            int races = int.Parse(Environment.GetEnvironmentVariable("RACES") ?? "0");
            if (races > 0)
            {
            foreach (int way in new[] { 0, 1, 2 })
                Two<string?>(host, kind, "R: " + races + " short races, " + new[] { "one transaction", "the list and then the selection", "the selection and then its list" }[way], abc, "b", (vm, box, idle) =>
                {
                    int bad = 0, n = 0;
                    for (int trial = 0; trial < races; trial++)
                    {
                        string last = ""; lock (vm.Log) { if (vm.Log.Count > 0 && trial == 0) vm.Log.Clear(); if (bad < 3) vm.Log.RemoveAll(static x => !x.StartsWith("BAD")); }
                        Thread t = new(() => { for (int i = 0; i < 6; i++) { string d = last = "d" + n++; string?[] list = { "a", d }; if (way == 0) Both<string?>(vm, list, d); else if (way == 1) { vm.ItemsCellSink.Send(list); vm.SelectedCellSink.Send(d); } else { vm.SelectedCellSink.Send(d); vm.ItemsCellSink.Send(list); } } });
                        t.Start(); while (t.IsAlive) idle(); t.Join(); idle(); idle();
                        if (vm.SelectedCellSink.Sample() != last || box.Shown().Split('/')[0] != last)
                        {
                            bad++; if (bad <= 3) lock (vm.Log) { string all = string.Join(" ", vm.Log.Where(static x => !x.StartsWith("BAD"))); vm.Log.RemoveAll(static x => !x.StartsWith("BAD")); vm.Log.Add($"BAD last {last} graph {vm.SelectedCellSink.Sample()} box {box.Shown()}: {all} ##"); }
                        }
                    }
                    vm.TextCellSink.Send("bad " + bad);
                });

                continue;
            }
            foreach (bool sf in new[] { false, true })
            {
                string o = sf ? " (selection listens first)" : "";
                Two<string?>(host, kind, "one transaction, d is second" + o, abc, "b", static (vm, _, _) => Both<string?>(vm, new[] { "a", "d" }, "d"), sf);
                Two<string?>(host, kind, "one transaction, d is first" + o, abc, "b", static (vm, _, _) => Both<string?>(vm, new[] { "d", "a" }, "d"), sf);
                Two<string?>(host, kind, "list, then selection, both queued" + o, abc, "b", static (vm, _, _) => { vm.ItemsCellSink.Send(new[] { "a", "d" }); vm.SelectedCellSink.Send("d"); }, sf);
                Two<string?>(host, kind, "selection, then list, both queued" + o, abc, "b", static (vm, _, _) => { vm.SelectedCellSink.Send("d"); vm.ItemsCellSink.Send(new[] { "a", "d" }); }, sf);
            }
            foreach (bool sf in new[] { false, true })
            {
                string o = sf ? " (selection listens first)" : "";
                Two<string?>(host, kind, "L1: the list keeps b and gets d, selection d" + o, abc, "b", static (vm, _, _) => Both<string?>(vm, new[] { "a", "b", "c", "d" }, "d"), sf);
                Two<string?>(host, kind, "L2: as L1, two transactions" + o, abc, "b", static (vm, _, _) => { vm.ItemsCellSink.Send(new[] { "a", "b", "c", "d" }); vm.SelectedCellSink.Send("d"); }, sf);
            }
            Two<string?>(host, kind, "L3: new list object, equal items, selection c", abc, "b", static (vm, _, _) => Both<string?>(vm, new[] { "a", "b", "c" }, "c"));
            Two<string?>(host, kind, "L4: b leaves, selection c, c stays", abc, "b", static (vm, _, _) => Both<string?>(vm, new[] { "a", "c" }, "c"));
            // The next transaction commits between the refresh of the list and the refresh of the selection of the first one. A
            // handler of the list makes it here. Another thread makes it by chance.
            {
                bool did = false;
                Two<string?>(host, kind, "N1: the next transaction comes between the two refreshes", abc, "b", (vm, _, _) => { did = false; vm.Pair.Items.PropertyChanged += (_, _) => { if (did) return; did = true; Both<string?>(vm, new[] { "a", "e" }, "e"); }; Both<string?>(vm, new[] { "a", "d" }, "d"); });
            }
            if (only2) continue;
            Two<string?>(host, kind, "selection, idle, then list", abc, "b", static (vm, _, idle) => { vm.SelectedCellSink.Send("d"); idle(); vm.ItemsCellSink.Send(new[] { "a", "d" }); });
            Two<string?>(host, kind, "list, idle, then selection", abc, "b", static (vm, _, idle) => { vm.ItemsCellSink.Send(new[] { "a", "d" }); idle(); vm.SelectedCellSink.Send("d"); });
            Two<string?>(host, kind, "the list keeps the selection", abc, "b", static (vm, _, _) => vm.ItemsCellSink.Send(new[] { "x", "b" }));
            Two<string?>(host, kind, "the selected row leaves", abc, "b", static (vm, _, _) => vm.ItemsCellSink.Send(new[] { "a", "c" }));
            Two<string?>(host, kind, "empty list, selection null", abc, "b", static (vm, _, _) => Both<string?>(vm, Array.Empty<string?>(), null));
            Two<string?>(host, kind, "empty list, selection stays b", abc, "b", static (vm, _, _) => vm.ItemsCellSink.Send(Array.Empty<string?>()));
            Two<string?>(host, kind, "selection z is not in the list", abc, "b", static (vm, _, _) => vm.SelectedCellSink.Send("z"));
            Two<string?>(host, kind, "duplicates", abc, "b", static (vm, _, _) => Both<string?>(vm, new[] { "a", "d", "d" }, "d"));
            if (kind != "DataGrid") Two<string?>(host, kind, "the list holds null", abc, "b", static (vm, _, _) => Both<string?>(vm, new[] { null, "a", "d" }, "d"));
            Two<string?>(host, kind, "graph clears the selection", abc, "b", static (vm, _, _) => Both<string?>(vm, new[] { "a", "d" }, null));
            Two<Row?>(host, kind, "equal rows, new objects", new[] { new Row("a", 1), new Row("b", 1) }, new Row("b", 1), static (vm, _, _) => vm.ItemsCellSink.Send(new[] { new Row("a", 2), new Row("b", 2) }));
            Two<Row?>(host, kind, "equal rows, and the new selected object", new[] { new Row("a", 1), new Row("b", 1) }, new Row("b", 1), static (vm, _, _) => Both<Row?>(vm, new[] { new Row("a", 2), new Row("b", 2) }, new Row("b", 2)));
            Ref a1 = new("a1"), b1 = new("b1"), a2 = new("a2"), b2 = new("b2");
            Two<Ref?>(host, kind, "no Equals: new objects and new selection", new[] { a1, b1 }, b1, (vm, _, _) => Both<Ref?>(vm, new[] { a2, b2 }, b2));
            Two<Ref?>(host, kind, "no Equals: new objects, old selection", new[] { a1, b1 }, b1, (vm, _, _) => vm.ItemsCellSink.Send(new[] { a2, b2 }));
            IReadOnlyList<string?> one = new List<string?> { "a", "b" };
            Two<string?>(host, kind, "the same list object again", one, "b", (vm, _, _) => vm.ItemsCellSink.Send(one));
            Two<int>(host, kind, "int: one transaction", new[] { 1, 2, 3 }, 2, static (vm, _, _) => Both(vm, new[] { 1, 4 }, 4));
            Two<int>(host, kind, "int: the list holds 0", new[] { 0, 2, 3 }, 2, static (vm, _, _) => Both(vm, new[] { 0, 4 }, 4));
            Two<int?>(host, kind, "int?: one transaction", new int?[] { 1, 2, 3 }, 2, static (vm, _, _) => Both<int?>(vm, new int?[] { 1, 4 }, 4));
            Two<string?>(host, kind, "two boxes, one transaction", abc, "b", static (vm, _, _) => Both<string?>(vm, new[] { "a", "d" }, "d"), boxes: 2);
            Two<string?>(host, kind, "another thread sends both", abc, "b", static (vm, _, _) => { Thread t = new(() => { for (int i = 0; i < 20; i++) Both<string?>(vm, new[] { "a", "d" + i }, "d" + i); }); t.Start(); t.Join(); });
            Two<string?>(host, kind, "another thread sends while the loop runs", abc, "b", static (vm, _, idle) => { Thread t = new(() => { for (int i = 0; i < 30; i++) { Both<string?>(vm, new[] { "a", "d" + i }, "d" + i); Thread.Sleep(1); } }); t.Start(); while (t.IsAlive) idle(); t.Join(); });

            // The user, in the usual condition.
            Two<string?>(host, kind, "user picks c", abc, "b", static (_, box, _) => box.Pick("c"));
            Two<string?>(host, kind, "user clears", abc, "b", static (_, box, _) => box.Pick(null));
            Two<string?>(host, kind, "user picks c, the list waits and holds c", abc, "b", static (vm, box, _) => { Both<string?>(vm, new[] { "a", "c", "d" }, "d"); box.Pick("c"); });
            Two<string?>(host, kind, "user picks c, the list waits without c", abc, "b", static (vm, box, _) => { Both<string?>(vm, new[] { "a", "d" }, "d"); box.Pick("c"); });
            Two<string?>(host, kind, "user clears, the list waits", abc, "b", static (vm, box, _) => { Both<string?>(vm, new[] { "a", "d" }, "d"); box.Pick(null); });

            // Dialogs in a handler of the pair that comes before the box (R2, 15, 16, 22).
            void InItems(string name, Action<Vm<string?>, Func<Box>> body, IReadOnlyList<string?>? list = null, bool after = false)
            {
                Box? current = null; bool did = false;
                void Hook(Vm<string?> vm) => vm.Pair.Items.PropertyChanged += (_, _) => { if (did) return; did = true; host.Dialog(() => body(vm, () => current!)); };
                Two<string?>(host, kind, name, abc, "b", (vm, box, _) => { current = box; did = false; if (after) Hook(vm); Both<string?>(vm, list ?? new[] { "a", "d" }, "d"); }, before: after ? null : Hook);
            }
            InItems("15: handler before the box, dialog", static (_, _) => { });
            InItems("16: as 15, a job in the dialog gives selection a", static (vm, _) => vm.SelectedCellSink.Send("a"));
            InItems("16: as 15, a job in the dialog gives selection e", static (vm, _) => vm.SelectedCellSink.Send("e"), new[] { "a", "d", "e" });
            InItems("16: as 15, a job in the dialog gives e, box alive", (vm, _) => { vm.SelectedCellSink.Send("e"); host.Idle(); host.Idle(); vm.TextCellSink.Send("dialog went on"); }, new[] { "a", "d", "e" });
            InItems("14: handler after the box, user clears in the dialog", static (_, box) => box().Pick(null), after: true);
            InItems("15: user picks c (old list) in the dialog", static (_, box) => box().Pick("c"));
            InItems("15: user picks a in the dialog", static (_, box) => box().Pick("a"));
            InItems("15: user clears in the dialog", static (_, box) => box().Pick(null));
            Two<string?>(host, kind, "22: dialog with a job, then the box gets its list", abc, "b", static (vm, _, _) => vm.OpenCellSink.Send(1),
                before: vm => vm.Open.PropertyChanged += (_, _) => { host.Dialog(() => vm.TextCellSink.Send("job")); Both<string?>(vm, new[] { "a", "d" }, "d"); });
            Two<string?>(host, kind, "code clears the selection for each new list", abc, "b", static (vm, _, _) => vm.ItemsCellSink.Send(new[] { "a", "b", "d" }), before: static vm => vm.Pair.Items.PropertyChanged += (_, _) => vm.Pair.Selected.Value = null);
            Two<string?>(host, kind, "BeginInvoke that waited picks c", abc, "b", (vm, box, _) => { vm.OpenCellSink.Send(1); host.Later(() => box.Pick("c")); Both<string?>(vm, new[] { "a", "c", "d" }, "d"); }, before: vm => vm.Open.PropertyChanged += (_, _) => host.Dialog(static () => { }));

            // Case 16 where the refresh of the selection has a job of its own: only the list was sent, the box has its old list,
            // and a job in the dialog gives the new selection. Then the dialog lives on.
            {
                Box? current = null; bool did = false;
                void Hook(Vm<string?> vm) => vm.Pair.Items.PropertyChanged += (_, _) => { if (did) return; did = true; host.Dialog(() => { vm.SelectedCellSink.Send("d"); host.Idle(); host.Idle(); lock (vm.Log) vm.Log.Add($"[in the dialog: reposts {vm.Pair.Reposts}, box {current?.Shown()}]"); }); };
                Two<string?>(host, kind, "16b: only the list, the dialog job sends d", abc, "b", (vm, box, _) => { current = box; did = false; vm.ItemsCellSink.Send(new[] { "a", "b", "d" }); }, before: Hook);
                Two<string?>(host, kind, "16c: as 16b, outside scheduler", abc, "b", (vm, box, _) => { current = box; did = false; Both<string?>(vm, new[] { "a", "e", "d" }, "e"); }, before: Hook, scheduler: new Outside(host.Later));
            }
            // The list keeps the selection, thus the control writes nothing, and the clear is only the one of the user or of code.
            void Clear(string name, bool ofSelected, Action<Vm<string?>, Box> body, bool dialog)
            {
                bool did = false;
                Two<string?>(host, kind, name, abc, "b", (vm, box, _) =>
                {
                    did = false; Side<string?> s = vm.Pair.Selected;
                    System.ComponentModel.PropertyChangedEventHandler h = (_, _) => { if (did) return; did = true; if (dialog) host.Dialog(() => body(vm, box)); else body(vm, box); };
                    if (ofSelected) { s.PropertyChanged += h; box.Pick("c"); } else { vm.Pair.Items.PropertyChanged += h; vm.ItemsCellSink.Send(new[] { "a", "b", "d" }); }
                });
            }
            {
                bool did = false; Box? current = null;
                Two<string?>(host, kind, "C9: as L1, user clears in a dialog of Items", abc, "b", (vm, box, _) => { did = false; current = box; vm.Pair.Items.PropertyChanged += (_, _) => { if (did) return; did = true; host.Dialog(() => current!.Pick(null)); }; Both<string?>(vm, new[] { "a", "b", "c", "d" }, "d"); });
                Two<string?>(host, kind, "C10: as L1, user picks c, then b, in a dialog of Items", abc, "b", (vm, box, _) => { did = false; current = box; vm.Pair.Items.PropertyChanged += (_, _) => { if (did) return; did = true; host.Dialog(() => { current!.Pick("c"); current.Pick("b"); }); }; Both<string?>(vm, new[] { "a", "b", "c", "d" }, "d"); });
            }
            Clear("C1: list keeps b, user clears in a dialog of Items", false, static (_, box) => box.Pick(null), true);
            Clear("C2: user picks c, clears in a dialog of Selected", true, static (_, box) => box.Pick(null), true);
            Clear("C3: list keeps b, code of Items clears", false, static (vm, _) => vm.Pair.Selected.Value = null, false);
            Clear("C4: user picks c, code of Selected clears once", true, static (vm, _) => vm.Pair.Selected.Value = null, false);
            Two<string?>(host, kind, "C5: user picks c, code of Selected refuses c", abc, "b", static (vm, box, _) => { vm.Pair.Selected.PropertyChanged += (_, _) => { if (vm.Pair.Selected.Value == "c") vm.Pair.Selected.Value = null; }; box.Pick("c"); });
            Two<string?>(host, kind, "C6: the graph sends c, code of Selected refuses c", abc, "b", static (vm, box, _) => { vm.Pair.Selected.PropertyChanged += (_, _) => { if (vm.Pair.Selected.Value == "c") vm.Pair.Selected.Value = null; }; vm.SelectedCellSink.Send("c"); });
            Two<string?>(host, kind, "C7: as C6, runs at once with access", abc, "b", static (vm, box, _) => { vm.Pair.Selected.PropertyChanged += (_, _) => { if (vm.Pair.Selected.Value == "c") vm.Pair.Selected.Value = null; }; vm.SelectedCellSink.Send("c"); }, scheduler: new AtOnce(host.Later));
            Two<string?>(host, kind, "C8: code of Items picks an item that the list does not have yet", abc, "b", static (vm, box, _) => { vm.Pair.Items.PropertyChanged += (_, _) => vm.Pair.Selected.Value = "new"; vm.ItemsCellSink.Send(new[] { "a", "b", "d" }); });

            // Proposal B: the selection of the graph is not in the new list.
            Two<string?>(host, kind, "B1: selection z on purpose, then an equal list", abc, "b", static (vm, _, idle) => { vm.SelectedCellSink.Send("z"); idle(); vm.ItemsCellSink.Send(new[] { "a", "b", "c" }); });
            Two<string?>(host, kind, "B2: one transaction, list without z, selection z", abc, "b", static (vm, _, _) => Both<string?>(vm, new[] { "a", "c" }, "z"));
            Two<string?>(host, kind, "B3: selection d, idle, a list without d, idle, a list with d", abc, "b", static (vm, _, idle) => { vm.SelectedCellSink.Send("d"); idle(); vm.ItemsCellSink.Send(new[] { "a", "c" }); idle(); vm.ItemsCellSink.Send(new[] { "a", "d" }); });
            foreach (bool sf in new[] { false, true })
                Two<string?>(host, kind, "B4: list and c, at once selection d, idle, a list with d" + (sf ? " (selection listens first)" : ""), abc, "b", static (vm, _, idle) => { Both<string?>(vm, new[] { "a", "c" }, "c"); vm.SelectedCellSink.Send("d"); idle(); vm.ItemsCellSink.Send(new[] { "a", "d" }); }, sf);
            Two<string?>(host, kind, "B5: the list empties, idle, the same items come back", abc, "b", static (vm, _, idle) => { vm.ItemsCellSink.Send(Array.Empty<string?>()); idle(); vm.ItemsCellSink.Send(new[] { "a", "b", "c" }); });
            {
                bool did = false;
                Two<string?>(host, kind, "B6: the row leaves in a raise inside the raise", abc, "b", (vm, _, _) => { did = false; vm.Pair.Items.PropertyChanged += (_, _) => { if (did) return; did = true; host.Dialog(() => vm.ItemsCellSink.Send(new[] { "a", "c" })); }; vm.ItemsCellSink.Send(new[] { "a", "b", "d" }); });
                Two<string?>(host, kind, "B7: the row leaves, and comes back in a raise inside the raise", abc, "b", (vm, _, _) => { did = false; vm.Pair.Items.PropertyChanged += (_, _) => { if (did) return; did = true; host.Dialog(() => vm.ItemsCellSink.Send(new[] { "a", "b" })); }; vm.ItemsCellSink.Send(new[] { "a", "c" }); });
            }
            Two<string?>(host, kind, "B8: the row leaves, outside scheduler", abc, "b", static (vm, _, _) => vm.ItemsCellSink.Send(new[] { "a", "c" }), scheduler: new Outside(host.Later));
            Two<string?>(host, kind, "B9: the row leaves, Immediate", abc, "b", static (vm, _, _) => vm.ItemsCellSink.Send(new[] { "a", "c" }), scheduler: ImmediateBindingScheduler.Instance);
            Two<int>(host, kind, "B10: int, the row leaves", new[] { 1, 2, 3 }, 2, static (vm, _, _) => vm.ItemsCellSink.Send(new[] { 1, 3 }));
            Two<string?>(host, kind, "B11: the row leaves, two boxes", abc, "b", static (vm, _, _) => vm.ItemsCellSink.Send(new[] { "a", "c" }), boxes: 2);
            Two<string?>(host, kind, "B12: race, list and selection in one transaction", abc, "b", (vm, _, idle) => { Thread t = new(() => { for (int i = 0; i < 300; i++) { Both<string?>(vm, new[] { "a", "d" + i }, "d" + i); if (i % 7 == 0) Thread.Sleep(1); } }); t.Start(); while (t.IsAlive) idle(); t.Join(); });
            Two<string?>(host, kind, "B13: race, the list and then the selection", abc, "b", (vm, _, idle) => { Thread t = new(() => { for (int i = 0; i < 300; i++) { vm.ItemsCellSink.Send(new[] { "a", "d" + i }); vm.SelectedCellSink.Send("d" + i); if (i % 7 == 0) Thread.Sleep(1); } }); t.Start(); while (t.IsAlive) idle(); t.Join(); });
            Two<string?>(host, kind, "B14: race, the selection and then its list", abc, "b", (vm, _, idle) => { Thread t = new(() => { for (int i = 0; i < 300; i++) { vm.SelectedCellSink.Send("d" + i); vm.ItemsCellSink.Send(new[] { "a", "d" + i }); if (i % 7 == 0) Thread.Sleep(1); } }); t.Start(); while (t.IsAlive) idle(); t.Join(); });

            // Schedulers from outside.
            Two<string?>(host, kind, "outside scheduler that posts each action", abc, "b", static (vm, _, _) => Both<string?>(vm, new[] { "a", "d" }, "d"), scheduler: new Outside(host.Later));
            Two<string?>(host, kind, "outside scheduler, selection first", abc, "b", static (vm, _, _) => Both<string?>(vm, new[] { "a", "d" }, "d"), true, scheduler: new Outside(host.Later));
            Two<string?>(host, kind, "Immediate", abc, "b", static (vm, _, _) => Both<string?>(vm, new[] { "a", "d" }, "d"), scheduler: ImmediateBindingScheduler.Instance);
            Two<string?>(host, kind, "Immediate, selection first", abc, "b", static (vm, _, _) => Both<string?>(vm, new[] { "a", "d" }, "d"), true, scheduler: ImmediateBindingScheduler.Instance);
            Two<string?>(host, kind, "runs at once with access, selection first", abc, "b", static (vm, _, _) => Both<string?>(vm, new[] { "a", "d" }, "d"), true, scheduler: new AtOnce(host.Later));
        }
    }

    internal static void Both<T>(Vm<T> vm, IReadOnlyList<T> list, T selected) => Transaction.RunVoid(() => { vm.ItemsCellSink.Send(list); vm.SelectedCellSink.Send(selected); });

    private sealed class Outside(Action<Action> later) : IBindingScheduler { public bool CheckAccess() => true; public void Post(Action action) => later(action); }

    // As "if (dispatcher.CheckAccess()) action(); else BeginInvoke(action)", but it waits while a transaction is open.
    private sealed class AtOnce(Action<Action> later) : IBindingScheduler
    {
        private readonly int thread = Environment.CurrentManagedThreadId;
        public bool CheckAccess() => true;
        public void Post(Action action)
        {
            if (Environment.CurrentManagedThreadId == this.thread && !Transaction.IsActive()) action(); else later(action);
        }
    }
}
