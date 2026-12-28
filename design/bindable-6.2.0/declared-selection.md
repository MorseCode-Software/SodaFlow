# A declared selection: no guess about who wrote

The application declares a list and its selection as one pair. Every other bindable stays as in 6.1.1. This document
gives the narrow rule that the review ran beside the first rule, the API, the cases, what an application that changes
nothing gets, the cost, and the holes of the narrow rule with the smallest change for each.

Sources:
- the review's programs on `review/bindable-6.2.0` at 802bbcdb (`design/bindable-6.2.0/review/selection`), with the
  pair in `shared/Pair.cs` and the cases in `shared/Scenarios.cs`;
- the review's WPF and WinForms results, as the coordinator reported them;
- my own runs of the review's Avalonia program here, headless, with Avalonia 11.3.24 and 12.1.3, over the published
  packages (SodaFlow 6.1.1, SodaFlow.Bindable.ObjectModel 5.1.1). For the two changes of section 6, I changed only my
  scratch copy of `Pair.cs` and `Scenarios.cs`. No library code changed, and nothing was pushed.

## 0. Decisions of 2026-12-28 (the peer session, for the build)

These decide the points that the rest of this document leaves open. Where a later section says otherwise, this one holds.

- **Proposal (i) is taken.** The pair delays its own `Selected` notification until the raise of the list that holds the selection has ended. The pair keeps a copy of the newest list from its update, so a notification needs no sample. 16b and 16c are on first-item controls, which the pair does not support. The page names those controls and says to use a separate one-way value and two-way value there.
- **Proposal (ii) is not taken.** The page says that the list of the control must be `Items`, and that a filter belongs in the graph.
- **H3** goes in CONTRIBUTING.md. The page gets one sentence on it only if a user can act on it.
- **The list on the screen** is the list of the last raise of `Items` that ended, with a test in which a box behind a dialog still has the old list.
- **The second branch of rule 3 goes**, on one condition: the first build has a randomized test over the box models, with the delay on, that shows that the branch is never reached. After that check passes, the build removes the branch and the check.
- **`Selected.Value` during the delay** gives the old value, to the control and to any other reader. The page says, in one sentence, that a view model reads the cell, and that `Selected` is for the control, as for each bindable.
- **The delayed raise** shows the value of the graph at the moment of that raise, also after a write during the delay.
- **"No refresh of `Selected` waits"** reads the waiting flag of the two-way value, not a comparison of values.
- **"The raise of `Items`"** is the outermost raise, for "before", the end of the window, the list on the screen, and the delayed raise.
- **The comparer** of the pair applies to the items only. Two lists compare by reference.
- **The copy of the newest list** comes from the update of the `Items` value itself, internally. The pair adds no second listener.
- **Dispose** ends a delay with no raise.
- **H5** (the race row) runs again with the library code.
- **Not before the owner answers:** 6.2.0 or not, the names, and the first-item controls. Nothing of the pair is built before that.

## 1. The rule

The pair owns its two bindables: `Items`, a one-way value of the list, and `Selected`, a two-way value of the selection.
The **window** is the time while `Items` or `Selected` raises its notification. Every control that the review ran
answers a new list or a new selection synchronously, inside that raise: WPF, WinForms (net10 and net481), and
Avalonia 11.3 and 12.1. So the window needs no scheduler.

A write `w` of `Selected` does not go to the graph only where all of these hold:

1. The graph's newest selection is in the graph's newest list, and it is not what the pair showed when the raise of
   the list began ("before").
2. `w` is null, or `w` is "before" again.
3. `Items` raises now. Or `Selected` raises while the list on the screen is not the newest one and does not hold the
   graph's selection.

Each other write goes to the graph, as in 6.1.1. A write that stays out becomes the value that the pair shows, because
the control shows it. When the outermost raise of `Items` ends, the pair gives the graph's selection again, if a write
stayed out and no refresh of `Selected` waits. It never posts to do that, so it cannot loop.

Why this is safe for the user's writes:
- A pick that is not "before" goes to the graph. A user pick is "before" again only where the user picks again the
  item that the control had.
- A null in the raise of `Items` is what a control writes when its new list does not hold its item. That holds only
  where the graph has a valid new selection for that list (rule 1).
- A text box is never such a value.

## 2. The earlier rule and why it failed

The earlier rule kept out each write that was not in the newest list, while the graph had another valid selection.
After a write stayed out, it posted the graph's selection again. The review found five faults with real controls:

- **P1.** A handler of `Selected` that refuses an item (`Selected.Value = null`) looped without end. Null is not in
  the list, so it stayed out, and the pair posted the item again. WPF made 12,575 posts in one second. With a
  scheduler that runs a post at once, the posts nested.
- **P2.** A clear by code or by the user was lost. `Selected` raises after each pick, so each handler of it was in the
  window. That covers a handler of `Selected` or `Items` that clears, and a clear in a dialog that such a handler
  opened.
- **P3.** Avalonia writes null and then the old item for each new list. "Add d and select it" ended at the old item.
- **P4.** Controls that select the first item answer with an item that is in the list, so the pair did nothing. These
  are WinForms `ListBox` and `ComboBox` with a direct `DataSource`, Avalonia `TabStrip`, `TabControl`, `Carousel`, and
  `SelectionMode.AlwaysSelected`, and WPF with `IsSynchronizedWithCurrentItem` or a collection view. My earlier
  document wrongly called the WinForms case right.
- **P5.** The post that gave the selection again could run inside a dialog while the box still had its old list. The
  graph had d, and the box stayed empty (Avalonia).

## 3. The API

The same API as before. The names are the owner's to decide.

C#, `SodaFlow.Bindable.ObjectModel`:

```csharp
public interface ISelectionBindable<T> : IBindable
{
    IOneWayBindableValue<IReadOnlyList<T>> Items { get; }
    ITwoWayBindableValue<T> Selected { get; }
}

// On the BindableFactory class, not on IBindableFactory in 6.2.0: a member there breaks each implementation of the
// interface. 7.0.0 can move it to the interface, beside CreateList of #612.
public ISelectionBindable<T> CreateSelection<T>(Cell<IReadOnlyList<T>> itemsCell, CellSink<T> selectedCellSink);
public ISelectionBindable<T> CreateSelection<T>(
    Cell<IReadOnlyList<T>> itemsCell, Cell<T> selectedCell, StreamSink<T> editsStreamSink);
// Both also with IEqualityComparer<T> comparer.
```

F#, `SodaFlow.FSharp.Bindable.ObjectModel`: the same two members on the `BindableFactory` class, with `?comparer`. In
7.0.0, they move to the `IBindableFactory` interface.

Sample:

```csharp
public sealed class OrderViewModel : IDisposable
{
    public OrderViewModel(BindableFactory factory, Cell<IReadOnlyList<Country>> countries, CellSink<Country?> chosen) =>
        this.Countries = factory.CreateSelection(itemsCell: countries, selectedCellSink: chosen);

    public ISelectionBindable<Country?> Countries { get; }

    public void Dispose() => this.Countries.Dispose();
}
```

```xml
<ComboBox ItemsSource="{Binding Countries.Items.Value}" SelectedItem="{Binding Countries.Selected.Value}" />
```

```fsharp
let countries = factory.CreateSelection(countryListCell, chosenCellSink)
```

The control's list must be `Items` itself. A filter, a sort, or a projection belongs in the graph, in the cell of the
pair, and not in a converter or a collection view (see 6.2).

## 4. The cases

Values are "graph / control" at the end. "Selectors" are Avalonia `ListBox`, `ComboBox`, and `SelectingItemsControl`.
"First-item boxes" are `TabStrip`, `TabControl`, `Carousel`, and `ListBox` with `AlwaysSelected`. "Filtered" is a
`ListBox` whose list comes through a converter that drops d.

The narrow and wider columns come from the review's program. The last column is my scratch change of section 6, which
holds both proposals. Avalonia 11.3.24 and 12.1.3 gave the same table, except two rows of another thread that sends
while the loop runs, which depend on timing.

Rows where all four versions agree are not listed. They include:
- the user picks c, or clears, with no list waiting;
- C1 to C8: the clears by code or by the user in handlers, the refusals in handlers (no loop), and code that picks an
  item before its list;
- the empty list, a graph that clears the selection, a selection that is not in the list, equal rows, the same list
  object again, `int` selections, and a list that keeps the selection.

| Scenario | Box | 6.1.1 | Narrow | Wider (no condition 2 in the raise of `Items`) | Narrow with 6.1 and 6.2 |
|---|---|---|---|---|---|
| A text box beside the pair loses the focus to the pair's list, or to its selection, or is typed in a dialog of `Items` | Selectors | null/null, text=typed | d/d, text=typed | d/d, text=typed | d/d, text=typed |
| One transaction, d second or first, either listener first | Selectors | null/null | **d/d** | d/d | d/d |
| One transaction, d second | First-item | a/a | a/a | **d/d** | a/a |
| One transaction | Filtered | null/null | d/null | d/null | d/null |
| List, then selection, two transactions | Selectors | null/null | **d/d** | d/d | d/d |
| L1, L2: the list keeps b and gets d, selection d | Selectors | b/b | **d/d** | d/d | d/d |
| L1, L2 | First-item | b/b | b/b | d/d | b/b |
| L1, L2 | Filtered | b/b | null/null (ii) | null/null | **b/b** |
| L3: equal items, new list object, selection c | Selectors, filtered | b/b | **c/c** | c/c | c/c |
| L4: b leaves, selection c | Selectors, filtered | null/null | **c/c** | c/c | c/c |
| N1: the next transaction commits between the two refreshes | Selectors | e/null | e/null (i) | e/null | **e/e** |
| N1 | First-item | e/a | e/a | e/a | **e/e** |
| Duplicates; the list holds null; no `Equals`, new objects; `int?` | Selectors | null/null | **the new one** | the new one | the new one |
| Two boxes on the pair | Selectors | null/null, null | **d/d, d** | d/d, d | d/d, d |
| Another thread sends both 20 times | Selectors | null/null | **d19/d19** | d19/d19 | d19/d19 |
| 15 (R2): a handler before the box opens a dialog | Selectors | null/null | **d/d** | d/d | d/d |
| 16: as 15, a job in the dialog gives a, or e | Selectors, filtered | null/null | **a/a, e/e** | a/a, e/e | a/a, e/e |
| 22: a dialog with a job, then the box gets its list | Selectors | null/null | **d/d** | d/d | d/d |
| 16b: only the list, a job in the dialog sends d | Selectors | null/null | **d/d** | d/d | d/d |
| 16b | First-item | a/a | a/a | d/d | b/b (6.1 changes it) |
| 16b | Filtered | null/null | d/null | d/null | b/b (6.2 changes it) |
| 16c: as 16b, with a scheduler from outside | Selectors | d/null | d/null (i) | d/null | **d/d** |
| 16c | First-item | d/a | d/a | d/a | a/a (6.1 changes it) |
| 14, 15: the user clears in a dialog of `Items`, with a new selection on its way | Selectors | null/null | d/d (H3) | d/d | d/d |
| C9: as L1, the user clears in a dialog of `Items` | Selectors | null/null | d/d (H3) | d/d | d/d |
| 15: the user picks a, or c of the old list, in a dialog of `Items` | Selectors | a/a, null/null | a/a, null/null | **d/d, d/d: the pick is lost** | a/a, null/null |
| C10: the user picks c, then b, in a dialog of `Items` | Selectors | b/b | b/b | **d/d: the pick is lost** | b/b |
| An outside scheduler, either order; `Immediate`, either order; at once with access | Selectors | null/null | **d/d** | d/d | d/d |
| Each of those | First-item | a/a | a/a | d/d | a/a |
| C5, C6, C7: a handler of `Selected` refuses c (P1) | All | null or a | as 6.1.1, no loop | as 6.1.1 | as 6.1.1 |

WPF and WinForms, as the review reported them:
- The original fault is fixed on WPF `ListBox`, `ComboBox`, `TabControl`, and `DataGrid`, and on Avalonia `ListBox`,
  `ComboBox`, `SelectingItemsControl`, and `DataGrid`.
- With the narrow rule, 1 or 2 of 346 WinForms rows differ from 6.1.1. The first rule had 45.
- P1 occurs in no run, and P3 and P5 are fixed. P4 stays as in 6.1.1. P2 is as in 6.1.1 in each case but one (H3
  below).

## 5. What an application that changes nothing gets

Exactly 6.1.1:
- Every `CreateOneWay` and `CreateTwoWay` value, every scheduler, and every handler behaves as before.
- B163 stays: a list and a selection that change together can lose the selection.
- B141 (a `ListenOn` handler in a job of its own) stays.

`bindable.md` says how to keep the selection: make the pair, and bind the control's list to `Items`. The upgrade
guide needs no step, because nothing breaks.

## 6. The holes of the narrow rule, and the smallest change for each

### 6.1 Open point (i): a selection that the box gets before its list (N1, 16c)

**What happens.** `Selected` raises the new selection while the box still has a list that does not hold it. The box
refuses it. A box that already shows null writes nothing, so nothing stays out, and the pair gives nothing again after
the list. The box ends empty while the graph has the selection. A first-item box ends at its first item. 6.1.1 does
the same, so this is not a regression, but the pair should fix it.

**Why your suggestion is not enough.** Counting a selection that the box got before its list, in condition 1, changes
only which writes stay out, and here there is no write. Raising `Selected` again after the list is not enough either.
I tried that first: Avalonia's binding does not push a value equal to the one it pushed last, so the box stayed empty.

**Proposal.** The pair delays its own notification of `Selected` while two things hold:
- the list on the screen (the list of the last raise of `Items` that ended) does not hold the new selection;
- a newer list that holds it is on its way (the newest list of the graph is not the list on the screen).

While it waits, the pair shows what it showed before. It raises the selection when the raise of that list ends. That
is B163's order, made by the pair for its own two values, with no scheduler.

**Checked (Avalonia 11.3).** N1 and 16c are fixed for selectors (e/e and d/d), and N1 for first-item boxes and for the
filtered box. No other selector row changed.

**What it can break.** A first-item box writes its first item in the raise of the list. That write now comes after the
graph's selection instead of before it.
- In 16c, the graph ends at the box's first item (a/a), where 6.1.1 kept d in the graph and showed a.
- In 16b, it ends at b/b, where 6.1.1 had a/a.

Both versions are wrong there (P4). The difference is which wrong value the graph keeps.

The wait needs the graph's newest list at each notification of `Selected`. That is a sample, and a sample opens a
transaction, unless the pair keeps the newest list from its own listener of the items cell (the form of PR 1).

### 6.2 Open point (ii): "add and select" on a filtered list ends at null

**What happens.** The box's list comes through a converter that drops d, so it is not `Items`. On a new list, the box
writes null and then its old item b (P3), and both stay out. The pair then gives d, the box refuses d (its list does
not hold it), and it writes null. That null comes in the raise of `Selected`, while the list on the screen is the
newest one, so it goes to the graph. 6.1.1 ends at b, because it sent null and then b.

**Proposal.** The box answers with null a selection that the pair gave after its list, and that is in the pair's
list. That shows that the box's list is not the pair's list. Where an answer of the box stayed out in the raise of
the list just before, the pair then sends that earlier answer (b) in place of the null. That is 6.1.1's end state.

**Checked (Avalonia 11.3).** L1 and L2 on the filtered box end at b/b, as in 6.1.1. 16b on the filtered box ends at
b/b, where 6.1.1 had null/null.

**What it can break.** A handler of `Selected` that refuses, by code, the selection that the pair gives after a list
change in which the box's answer stayed out. The graph then gets the box's old item, not the null of the code.

**My recommendation for (ii).** Do not take the change. Say instead that the control's list must be `Items`, and put
the filter in the graph. The change guesses again (whose null is it?), and the case is outside what the pair declares.
If the owner wants 6.1.1's result for converters, the change is small and its one break is above.

### 6.3 Hole H3: a clear inside the window, while a new selection is on its way

This covers C9, and 14 and 15 with the user's clear. The user's null cannot be told from the box's answer, so it
stays out, and the graph keeps its new selection. This is the one P2 case that the review still sees. It needs a
dialog opened by a handler of `Items`, a clear in it, and a new valid selection in the same change. It is inherent to
any rule that keeps the box's null out, so document it.

### 6.4 Hole H4: first-item boxes (P4)

The narrow rule leaves them as in 6.1.1. The wider form fixes them, but it loses real picks in a dialog of an `Items`
handler (15: a, c; C10: b), and in WinForms a late pick that is still in the new list. So the wider form must not be
the default.

The smallest choice is to document which controls answer with an item instead of null. If the owner wants those
controls covered later, an opt-in of the pair (for example `answersWithAnItem: true`) can drop condition 2 for one
pair, where the application knows that the user cannot pick inside the window.

### 6.5 Hole H5: timing with another thread

"Another thread sends while the loop runs" on a first-item box ended at the box's first item with the narrow rule in
one run (11.3, `TabStrip`) and with the first rule in another (12.1). 6.1.1 ended at the last selection in both. The
box's last write can land after the last selection. This is P4 plus a race, not a hole of rule 1 to 3. To rerun
several times on the peer's machines before it counts.

### 6.6 By reading: "the list on the screen"

`Pair.cs` takes the list on the screen to be the `Items` bindable's value. That value changes when the refresh of
`Items` starts, before a box behind a dialog in an earlier handler got it. The library form should keep the list of
the last raise of `Items` that ended, as the check of 6.1 does. I found no case where `Pair.cs` goes wrong by it,
because condition 3 then takes its first branch.

## 7. The cost, by reading

| Row | Cost |
|---|---|
| Every path of the timing table (one-way, two-way, pair, mixed, 20 values, `ListenOn`, own scheduler) | None. No existing bindable or scheduler changes. PR 1 alone sets the numbers. |
| Construction of a one-way value, a two-way value, a command | None. |
| A pair: an update of the list | A one-way update, plus a counter and the value "before" around the raise. |
| A pair: an update of the selection | A two-way update, plus the raise counter. With 6.1, also the newest list: one read of the pair's own copy of the newest update, or a sample. |
| A pair: a write outside the window | One read of the counter, then a two-way write. |
| A pair: a write in the window | The newest list and selection (reads of the newest committed updates, or samples), one search of the list (O(n) with the comparer), and, where the write stays out, no write to the graph and one raise at the end of the list's raise. |
| Construction of a pair | One one-way value, one two-way value, and the pair object. To measure. |

## 8. The owner's three questions

- **6.2.0 or not.** It can be in 6.2.0. It is additive (two members on the `BindableFactory` classes and one
  interface), and it changes nothing for an application that does not use it. The interface member waits for 7.0.0.
  Before code, the owner should choose on 6.1 (take it: it fixes N1 and 16c, and its break is on first-item boxes
  only) and 6.2 (my advice: no, document instead).
- **The names.**
  - The pair: `CreateSelection` and `ISelectionBindable<T>`, with `Items` and `Selected`, are proposals. Other
    candidates are `CreateListWithSelection`, or `Selection` and `List`.
  - The overload with a key for `SelectedValue`, and a form for `SelectedIndex`, can come later.
  - A pair over the list of #612 (`CreateSelection(IBindableList<T>, …)`) fits the same rule. The list's operations
    give the window, and the list after its last operation is the newest list.
- **The controls that select the first item.** They are as in 6.1.1 with the narrow rule. List them in `bindable.md`:
  - WinForms `ListBox` and `ComboBox` with a direct `DataSource`;
  - WPF with `IsSynchronizedWithCurrentItem` or a collection view;
  - Avalonia `TabStrip`, `TabControl`, `Carousel`, and `AlwaysSelected`.

  An opt-in for them (6.4) can come later, if the owner wants one.
