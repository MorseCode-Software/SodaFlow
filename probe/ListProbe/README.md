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
limit of 64: the time and the bytes of k single `Add` events against one `Reset`, for k of 1, 8, 32, 64, and 128, at
200 and 10,000 rows, through a plain list.

At the end the app writes a summary file (the failures first, then every line) and exits with 0 only where each step
passed. The first argument is the path of the summary; without one, it goes to the current directory.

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

Keep the window in front while a head runs: the focus checks need an active window. The net481 head reads the
allocations of the application domain, not of the UI thread, thus its bytes are an upper bound.

Also run the Accounts sample once with its WPF head switched to `CreateList` (a local change); this probe does not
do that.

## What was checked where

On Linux, `dotnet build ListProbe.Wpf -p:EnableWindowsTargeting=true` builds both WPF heads, and the Avalonia head
builds and runs headless. A headless run of this commit passed 48 steps and failed 5, all on the left, all platform
behavior of Avalonia 11.3 with no display: the move of the selected row loses the selection (actions 3 and 5), and an
insert above the realized rows re-prepares each container and loses the focus of a text box (actions 1 and 9). The
WPF heads did not run.
