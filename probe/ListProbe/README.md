# ListProbe (G104 part 2, not for merge)

A probe of `IBindableFactory.CreateList` on real list controls, for section 6 of the G104 design. It lives on the
branch `probe/list-probe-wpf` only.

Each head shows two virtualizing, recycling list boxes side by side over the same `Map` of a sorted view:

- left: `ItemsSource` is `factory.CreateList(rows)`, with one `CollectionChanged` event for each operation;
- right: `ItemsSource` is bound to `factory.CreateOneWay(rows.ItemsCell).Value`, the binding of today.

Each row has a two-way `TextBox` (the text commits at lost focus), and each box binds `SelectedItem` two-way to a
`CreateTwoWay` value. A run binds one side at a time, thus a job measures one binding.

## What a run does

The app runs the 12 actions of section 6 by itself at start, with no clicks, at 200 rows (43 on screen) and, where
the action names it, at 10,000 rows. Before each step it selects the row 5 below the first row on screen, focuses the
text box of the row 10 below it, and types text with no commit. After each step it prints one line:

```
PASS A1 Left 200 rows, middle of the screen: events [Add 100 row 202]; containers made 1, reused 0; jobs 1, 1024 B,
1.209 ms (longest 1.209 ms); until idle 407208 B, 23.4 ms; selection kept, focus kept, text kept; offset 1920 -> 1920,
first row row 80 -> row 80
```

- events: the `CollectionChanged` log of the left list (action, index, item); `values` counts the changes of the
  one-way value on the right.
- containers: `GetContainerForItemOverride` (made) and `PrepareContainerForItemOverride` minus made (reused).
- jobs: the items that the binding scheduler posted, measured inside the item (bytes of the UI thread, time).
- until idle: the UI thread from the edit until the dispatcher is idle, layout included.
- selection, focus, text: whether the same `SelectedItem`, the focused row, and the typed text survived.
- offset and first row: the scroll position before and after.

A step passes on the left where the events are the expected ones, a copy that applies the events equals the list at
each event and after the step, no exception or binding error occurred, the box made at most the containers that the
step allows, and the selection, the focus, and the typed text survived where the step expects that. On the right, a
step passes where no error occurred: its numbers are for the comparison. Action 12 prints the table that sets the
limit of 64: the time and the bytes of k single `Add` events against one `Reset`, for k of 1, 8, 32, 64, 128, 256,
and 512, at 200 and 10,000 rows, through a plain list. Each measurement starts from a new list of the size and inserts
the k new rows at index 0, one after the other, thus a k larger than the list fits at both sizes.

Actions 1, 3, 5, and 9 also run on two controls, which use the left box with a plain `ObservableCollection` and no
SodaFlow: `Control` gets the same `Insert`, `RemoveAt`, and `Move` that the bindable list raised for the step, and
`ControlReset` (action 3 only) gets a replacement of its content and one `Reset` for each of them. Their lines start
with `CONTROL` and give the reason that the left side would fail, or "as the left side expects". They count toward no
result. Thus, a loss on the left that the control also shows is the behavior of the control, and not of SodaFlow.

At the end the app writes a summary file and exits. The first argument is the path of the summary; without one, it
goes to the current directory. `--timeout-minutes=N` sets the watchdog (default 10 minutes; a headless Avalonia run
took 11 seconds in a Linux container).

Actions 3 and 5 also run on `Keep`: the left side, with a selected value whose graph refuses a write of null while
the selected row is still a key of the view (`CreateTwoWay(cell: selectedCell, editsStreamSink: ...)`, with an
`Accum` over the writes and a snapshot of `KeysCell`). Its lines start with `KEEP`, count toward no result, and give
each write of the selected item and each `SelectionChanged` of the box with the job that it came in. In a headless
Avalonia run, `Keep` kept the selection where the left side lost it (action 3, the selected row; action 5, 50 rows):
the box wrote null in the job of the list, the graph refused it, and the binding selected the row again in the next
job.

### Exit codes

| Code | Meaning |
| --- | --- |
| 0 | Each step of the CreateList side (and of the right side) passed. |
| 1 | A step failed. |
| 2 | The run threw an exception outside a step (the console shows it). |
| 3 | The watchdog stopped a run that did not finish in time. |

### The V steps: validated values (G110)

After the actions, the V steps bind two text boxes below the lists to two `IValidatedBindableValue<string>` values,
with an explicit trigger, the errors of `INotifyDataErrorInfo`, and the default error template (WPF:
`Validation.ErrorTemplate`; Avalonia: `DataValidationErrors`). A has the error "Too short." under 3 characters. B has
a rule over two fields, "Must differ from A.", in its own errors cell only. Each step sets the text in code, updates
the source of the binding, and waits until the dispatcher is idle.

- V1: A gets "ab". The cell holds "ab", the box still shows it, box A shows "Too short.", and box B shows no error.
- V2: A gets "abc". The error goes.
- V3: B gets the text of A. Only box B shows "Must differ from A." Then A changes: the error of B goes, and A
  raises no `ErrorsChanged`.
- V4: in V1, `PropertyChanged` of `Value` came before `ErrorsChanged` of A, both on the binding thread. The errors
  come in a job after the job of the value.

The V steps count toward the exit code and print PASS or FAIL lines with their jobs and bytes. They need no focus,
thus they also run with `--no-focus`.

### A locked screen: --no-focus

The checks run in two groups. The first group needs no desktop: the events of the left list, the copy that the events
give, the containers made and reused, the selection, and the jobs and their bytes and times. The scroll offset and the
first row on screen are recorded in each line, and are not a pass criterion. The second group is the focus: the probe
focuses the text box of a row, types text with no commit, and checks after each step that the focus and the text
survived. A locked or disconnected desktop gives no window the keyboard focus, thus that group fails there.

`--no-focus` leaves the second group out. The probe then focuses nothing and types nothing, each step line says
`focus not checked`, and the first group runs as before. The selection stays in the first group: the probe sets
`SelectedItem` from code, and WPF and Avalonia select an item and keep it with no active window and no keyboard focus.
The first lines of the console and of the summary say which groups ran, for example:

```
Check groups: events, mirror, containers, and selection run; the scroll offset is recorded; focus and typed text do not run (--no-focus)
```

For a run at night on a locked desktop:

```powershell
.\ListProbe.Wpf\bin\Release\net10.0-windows\ListProbe.Wpf.exe --no-focus listprobe-wpf-net10.txt; "exit $LASTEXITCODE"
```

### What a failure prints

A step that fails prints one line, with the reason before the bar and the numbers after it:

```
FAIL A3 Left 200 rows, the selected row: the selection was lost | events [Move 85 88 row 86]; containers made 0, ...
```

The summary file starts with the head, the time, and `passed N, failed M`, then one `FAILED <step>: <reason>` line for
each failure, then (for a timeout) `TIMEOUT after N min`, and then every line of the run. The last console line of a
run is `passed N, failed M; summary in <path>`, or `TIMEOUT after N min`.

### The desktop

Without `--no-focus`, the focus and typed-text checks need an interactive, unlocked desktop, with the probe window in
front for the whole run. Do not lock the screen, use the machine, or run it in a service or a disconnected remote session: the focus then
moves away, and the focus checks fail. The headless Avalonia head needs no desktop.

## Build and run on Windows

From a clone with the branch checked out, in a Developer PowerShell (the .NET 10 SDK and the .NET Framework 4.8.1
targeting pack are needed):

```powershell
cd probe\ListProbe

# WPF on .NET 10
dotnet build ListProbe.Wpf\ListProbe.Wpf.csproj -c Release -f net10.0-windows
.\ListProbe.Wpf\bin\Release\net10.0-windows\ListProbe.Wpf.exe listprobe-wpf-net10.txt; "exit $LASTEXITCODE"

# WPF on .NET Framework 4.8.1 (the libraries ship net472 builds)
dotnet build ListProbe.Wpf\ListProbe.Wpf.csproj -c Release -f net481
.\ListProbe.Wpf\bin\Release\net481\ListProbe.Wpf.exe listprobe-wpf-net481.txt; "exit $LASTEXITCODE"

# Avalonia 11 with a window
$env:AVALONIA_TELEMETRY_OPTOUT = "1"
dotnet run --project ListProbe.Avalonia -c Release -- listprobe-avalonia.txt; "exit $LASTEXITCODE"

# Avalonia 11 with no display (also on Linux)
dotnet run --project ListProbe.Avalonia -c Release -- --headless listprobe-avalonia-headless.txt; "exit $LASTEXITCODE"
```

The net481 head reads the
allocations of the application domain, not of the UI thread, thus its bytes are an upper bound.

Also run the Accounts sample once with its WPF head switched to `CreateList` (a local change); this probe does not
do that.

## What was checked where

On Linux, `dotnet build ListProbe.Wpf -p:EnableWindowsTargeting=true` builds both WPF heads, and the Avalonia head
builds and runs headless (11 seconds of wall clock, Release). A headless run passed 48 steps and failed 5, all on the
left: the move of the selected row loses the selection (actions 3 and 5), and an insert above the realized rows
re-prepares each container and loses the focus of a text box (actions 1 and 9). The control, a plain
`ObservableCollection` with the same operations, loses the same things in the same steps, thus these are the behavior
of the Avalonia 11.3 list box, and not of SodaFlow. On the control of action 3, a `Reset` in place of each `Move` loses
the selection and the focus in each of the three steps, and re-prepares all 43 containers, while a `Move` loses the
selection only where the selected row itself moves. The V steps passed headless on Avalonia, with and without `--no-focus`. The WPF heads did not run. A run with
`--timeout-minutes=0.05`
stopped with `TIMEOUT after 0.05 min` and exit code 3.
