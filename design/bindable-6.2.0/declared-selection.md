# A declared selection: no guess about who wrote

This studies the direction that the review of the 6.2.0 prototype proposed. It is reasoning from the code of 9efb0ca1
(6.1.1 with B143), PR 1 (`perf/bindable-refresh-from-the-slot`), and the cases of #615 and of the review. Nothing here
is built or measured. Where a claim needs a check, it says so.

## 1. The rule

All values stay as in 6.1.1. A two-way value made with `CreateTwoWay` sends each write to the graph. That removes the
guess, and with it F1 to F5, B177, B192, the question, the frames, the fences, and the cost on WinForms.

The application declares a list and its selection as one pair:

```csharp
ISelectionBindable<Country> countries = factory.CreateSelection(itemsCell: countryListCell, selectedCellSink: chosenCellSink);
// countries.Items     : IOneWayBindableValue<IReadOnlyList<Country>>, for ItemsSource
// countries.Selected  : ITwoWayBindableValue<Country?>, for SelectedItem
```

The pair owns both bindables. Thus, it knows two things that no guess can know, and it needs nothing of the scheduler:

- **The window.** The items bindable of the pair is raising its `PropertyChanged` now, or the selected bindable of the
  pair is raising its own. A control answers a new list or a new selection only there, synchronously.
- **The graph's state.** The newest list and the newest selection of the graph, from the newest committed update (the
  form of PR 1), or from a sample on this rare path.

A write `w` of `Selected` does not go to the graph only where all of these hold:

1. it comes in the window (rule of time, not of loops);
2. `w` is not in the newest list of the graph (null is not in it unless the list holds null);
3. the newest selection of the graph is in the newest list, and it is not `w`.

In each other case the write goes to the graph, as in 6.1.1. Where the write stays out, the cached value takes it (the
control shows it), and the pair gives the control the graph's selection again after its list: by the refresh of
`Selected` that waits, or, where none waits (that refresh is the one that runs now), by one post of the refresh with no
transaction open, which runs after the current job.

Why the user's write is safe under rule 2 and 3: a selection that the user makes is an item of the list on the screen.
If that item is in the newest list, rule 2 sends it. If it is not, the graph cannot hold it as a selection of its own
list, and the graph has a valid selection on its way (rule 3). The one exception is a clear (null) that the user makes
inside the window, see 3.

Rule 3 keeps B176's second case: where the graph's selection is not in its own new list (a row that left, with the
selection cell firing its old value), the control's null is the right answer and goes to the graph.

## 2. Answer 1: what it fixes

| Case | Plain `CreateTwoWay` (6.1.1) | Declared pair, `SynchronizationContextBindingScheduler` | Declared pair, own scheduler or `Immediate` |
|---|---|---|---|
| 11 list and selection, one transaction | wrong | right: list raises, null stays out, the waiting refresh gives "d" | right: the same, the refresh is a later item |
| 12 as 11, selection sent first | wrong | right: `Selected` raises "d", the box refuses it and writes null in the window, it stays out, a post gives "d" after the list | right |
| 13 list set in `Dispatcher.Invoke` in a handler | wrong | right where the `Invoke` runs inside the raise of `Items` or `Selected` (the window holds on the thread). Wrong where the application sets the box's list itself, not through `Items` | same |
| 14 then a later handler opens a dialog | wrong | right: the null comes in the raise of `Items` | right |
| 15 (R2) a handler before the box opens a dialog | wrong | right: the box writes null in the raise of `Items`, after the dialog closed; no loop matters | right |
| 16 as 15, a job runs in the dialog | wrong | right, with a check: a job in the dialog can give `Selected` its new value before the box got its list; the box refuses it, rule 2 and 3 keep the null out, and the post gives it again after the raise | right, same check |
| 17 list, selection in the next transaction | wrong | right: null in the raise of `Items`, the graph's newest selection is a sample, the later refresh gives it | right |
| 18 (R1) as 17, then a dialog | wrong | right | right |
| 21, 22 list set after a dialog closed | wrong | right where the list comes through `Items` | right |
| 19 (B176) the box clears and selects again | right | right: null stays out where the graph has a valid selection; the item again is in the list and goes | right |
| 20 (B176) a row leaves, the selection fires its old value | right | right: rule 3 sends the null | right |
| B163 | wrong | right | right |

It fixes them also with a scheduler from outside the package, because it reads only its own two bindables.

It does not fix:

- a list and a selection that the application did not declare (it changes nothing, see 4);
- a box whose list is not the `Items` of the pair: a `CollectionViewSource`, a converter, a filtered view, a second
  bindable of the same cell. Its answer comes in the raise of a different bindable, outside the window;
- a box with more than one selection (`ListBox.SelectedItems`): WPF and WinForms bind no property for that, and the pair
  is for one item. A set form can come later;
- `SelectedValue` with `SelectedValuePath` / `ValueMember`, unless the pair gets the key of an item (an overload with a
  `Func<TItem, TKey>`, see 4). `SelectedIndex`: only an index of -1 or out of range can stay out. An index form needs its
  own overload.

## 3. Answer 2: what can be worse than 6.1.1

- **A clear that the user makes in the window.** The user clears a selection (null) while `Items` or `Selected` raises.
  That needs a nested loop in a handler of the pair (a dialog with a box on the same selection) or a commit that a
  refresh of the pair starts, and the graph must have a valid selection on its way. 6.1.1 sends the clear, the pair keeps
  the graph's selection. This is the only way that a write of the user is lost, and it is narrow: only the pair's own
  refreshes open the window, never a refresh of a text box or of another value. A text box is never such a value.
- **F1 with a box that the user changed.** The user picks "c" in a combo box whose binding commits late
  (`UpdateSourceTrigger=LostFocus`, or WinForms validation), and the refresh that takes the focus is the new list of the
  pair, which no longer holds "c". 6.1.1 sends "c" and then the box's null: the graph's selection ends at null. The pair
  keeps the graph's selection and the graph never sees "c". A pick that is still in the new list goes to the graph in
  each case. Where the refresh that takes the focus is any other value, the window is closed, and "c" goes as in 6.1.1.
- **A list whose items are replaced by equal ones.** WPF and WinForms find the old item by `Equals`, keep the selection,
  and write nothing or the equal item. The equal item is in the new list (the pair uses the comparer of the pair, by
  default `EqualityComparer<T>.Default`), so it goes as in 6.1.1. A control that matches by reference and writes null:
  rule 2 and 3 keep the null out, which is better than 6.1.1. An item type with a broken `Equals` can make rule 2 say
  "not in the list" for the user's own pick in the window: the same narrow case as above.
- **Multiple selection, `SelectedIndex`, `SelectedValue`:** not through the pair, thus as 6.1.1.
- **Cost:** one post only where `Selected` raises a value that the box refused, see 6.

## 4. Answer 3 and 4: the API, and a user who changes nothing

The smallest public API, names for the owner:

C#, `SodaFlow.Bindable.ObjectModel`:

```csharp
public interface ISelectionBindable<T> : IBindable
{
    IOneWayBindableValue<IReadOnlyList<T>> Items { get; }
    ITwoWayBindableValue<T> Selected { get; }
}

// On BindableFactory (the class). Not on IBindableFactory in 6.2.0: a member there breaks each implementation of the
// interface. 7.0.0 can move it to the interface with CreateList of #612.
public ISelectionBindable<T> CreateSelection<T>(Cell<IReadOnlyList<T>> itemsCell, CellSink<T> selectedCellSink);
public ISelectionBindable<T> CreateSelection<T>(
    Cell<IReadOnlyList<T>> itemsCell, Cell<T> selectedCell, StreamSink<T> editsStreamSink);
// Optional, both: IEqualityComparer<T>? comparer
```

F#, `SodaFlow.FSharp.Bindable.ObjectModel`: the same two members on the `BindableFactory` class, with `?comparer`, and
in 7.0.0 on the `IBindableFactory` interface.

The core package gets the type behind it (`SelectionBindable<T>`, internal, made by a `ToSelectionImpl`) and the
interface. The value is `T`, so a reference type gives null for "no selection", as the binding engines write it.

Sample (WPF):

```csharp
public sealed class OrderViewModel : IDisposable
{
    public OrderViewModel(BindableFactory factory, Cell<IReadOnlyList<Country>> countries, CellSink<Country?> chosen)
    {
        this.Countries = factory.CreateSelection(itemsCell: countries, selectedCellSink: chosen);
    }

    public ISelectionBindable<Country?> Countries { get; }

    public void Dispose() => this.Countries.Dispose();
}
```

```xml
<ComboBox ItemsSource="{Binding Countries.Items.Value}" SelectedItem="{Binding Countries.Selected.Value}" />
```

**A user who has a list and a selection today and changes nothing** keeps 6.1.1's behavior exactly: B163 stays (the
selection can be lost when the list and the selection change together), and nothing else changes. `bindable.md` must
say so and point to the pair. The upgrade text: "To keep a selection that comes with a new list, make the pair with
`CreateSelection` and bind the box's list to `Items`." B141 (a `ListenOn` handler in a job of its own) also stays as in
6.1.1; the paragraph that promised one job is already gone (#627).

## 5. What is left of #505, #508 and #615

- Nothing in the scheduler. The order "read-only refreshes first" is not needed: the pair gives the selection again
  after the list where it came first. It saves one post in case 12 only, and it costs a pass in each mixed batch. The
  owner can still take it for a pair, but it is not needed for correctness.
- Of #508: the cause of a refresh (`PostedForAWrite` against `PostedForTheGraph`) is not needed. Rule 3 covers B176's
  second case by the graph's own list, and the first case by membership. The writer mark goes too.
- Of #615: nothing.
- The tests of #505 and #508 that are about the selection move to the pair. `ModalDialogTests` and the review tests that
  are about text stay, and pass because nothing is kept out. The tests of `BindReviewTests` pass for the same cause.

## 6. Answer 5: the cost on each row, by reading

On top of PR 1:

| Row | Cost |
|---|---|
| One-way update, two-way update and write, pair, mixed batch, 20 values, `ListenOn` | None. The plain values and the scheduler do not change. |
| The answer that stays out (a plain `CreateTwoWay`) | None, and it no longer stays out: as 6.1.1, the write goes to the graph. |
| Own scheduler | None. |
| Construction of a one-way value, a two-way value, a command | None. |
| An update of a declared pair | As a one-way and a two-way update, plus a counter of the raise of each of the two (two stores each raise, only in the pair). |
| A write of `Selected` outside the window | One read of the two counters, then as a two-way write. |
| A write of `Selected` in the window | The newest list and selection (two reads of the newest committed updates, or a sample in a new transaction where they are not committed), one search of the list (O(n) with the comparer), and, where it stays out, no write to the graph. In case 12 shapes, one post. |
| Construction of a pair | Two bindables and the pair object: about one one-way value, one two-way value, and 24 bytes more. To measure. |

Only an application that declares a pair pays anything, and only on the pair.

## 7. With #612 and G110

- **The bindable list (#612).** A pair over a list: `CreateSelection(IBindableList<T> list, CellSink<T> selected)`, or
  the pair makes the list with `CreateList`. The list knows its operations, so the window is "the list raises an
  operation, or has operations left in this job", and rule 2 tests the list after its last operation (the list's
  `ItemsCell`). A removed row that was selected: the box writes null in the raise of the Remove; the graph's selection
  after the operations decides. The follow-up of #612 ("the list finishes its own rest first", `RunRest`) is not needed
  for the pair: the pair gives the selection again after the list's last operation. `RunRest` is still a question of
  the list's own order in a dialog, not of the selection.
- **G110, the validated value (#616).** It is orthogonal: a pair whose `Selected` is validated is a member with an
  errors cell, later. A write that stays out never reaches the graph, thus it makes no error. Option 2 of #616 (the
  errors after the value in one job) needs an order in the batch of the scheduler: that is the only part of #505's
  order that a later pull request would still bring, and only for the errors refresh.

## 8. Checks that the owner or the peer should make before code

- Case 16 and 22 with real WPF and WinForms boxes: a job in a dialog gives `Selected` before the box got its list, and
  the post after the raise gives it again.
- That WPF and WinForms commit `SelectedItem` synchronously inside the raise of `ItemsSource` (the window). The review's
  gui program has these boxes.
- That the window holds when a binding engine defers the answer (Avalonia posts some selection changes): if the answer
  comes in a later item, outside the raise, the pair does not see it. Then the window must also cover "a refresh of
  the pair waits, or ran in the current item of the context", which needs the scheduler again. To check with Avalonia
  12 headless before the API is fixed.
