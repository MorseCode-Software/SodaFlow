---
title: Lists and their selection
---

# Lists and their selection

A view model often shows a list and lets the user pick one item of it: a combo box of countries,
a list of files, a set of tabs. The list and the selected item belong together. When the list
changes, the selection has to stay an item of the new list, or become nothing.

`SingleSelection<T>` keeps the two together in the graph. You give it a cell of the list, and it
gives you a cell of the selection that is always an item of the list, or no selection. To show it
in a view, you turn it into a bindable with `CreateSelection`, which is described
[further down](#showing-a-selection-in-a-view).

`SingleSelection` is in the `SodaFlow` package. In F#, it is in `SodaFlow.FSharp`.

## Making a selection

```csharp
using System.Collections.Generic;
using SodaFlow;
using SodaFlow.Functional;

CellSink<IReadOnlyList<string>> countriesCellSink =
    Cell.CreateSink<IReadOnlyList<string>>(["France", "Italy", "Spain"]);

SingleSelection<string> selection = SingleSelection.Create(
    itemsCell: countriesCellSink,
    initialSelection: Maybe.Some("Italy"));

Cell<Maybe<string>> selectedCell = selection.SelectedCell;   // Some("Italy")

countriesCellSink.Send(["France", "Spain"]);
// selectedCell is now None: the new list does not hold "Italy".
```

`SelectedCell` is a `Cell<Maybe<T>>`. It holds `Maybe.Some(item)` for an item of the list, or
`Maybe<T>.None` for no selection. It changes only when the selection changes, so a new list that
still holds the selected item does not fire it.

If the list holds an item that is equal to the selection but is a different object, the selection
becomes the object of the list.

## Choosing a selection from the graph

A selection changes when the user picks an item in a view. To choose one from the graph, give
`SingleSelection.Create` a stream of the selections you want. The stream can carry several kinds
of request, joined with `OrElse`:

```csharp
StreamSink<string> addedCountryStreamSink = Stream.CreateSink<string>();
StreamSink<Unit> clearStreamSink = Stream.CreateSink<Unit>();

Stream<Maybe<string>> selectionsStream = addedCountryStreamSink
    .Map(Maybe.Some)
    .OrElse(clearStreamSink.MapTo(Maybe<string>.None));

SingleSelection<string> selection = SingleSelection.Create(
    itemsCell: countriesCell,
    initialSelection: Maybe<string>.None,
    selectionsStream: selectionsStream);
```

A request for an item that the list does not hold gives no selection. If the user picks an item in
the same transaction as a request from the graph, the user's pick wins.

### Send a new list and its selection together

When you add an item to the list and select it, send the new list and the request in one
transaction:

```csharp
Transaction.RunVoid(() =>
{
    countriesCellSink.Send(["France", "Italy", "Portugal", "Spain"]);
    addedCountryStreamSink.Send("Portugal");
});
```

The request is checked against the new list, so `"Portugal"` is selected. You can also send the
list first, and the selection in a later transaction. If you send the selection first, in a
transaction of its own, the list does not hold the item yet, so the selection becomes nothing.

### A "next" button

A button that selects the next item needs the current selection to make its request. The request
then depends on the selection it changes, so build the two in a loop:

```csharp
string[] items = ["France", "Italy", "Spain"];
StreamSink<Unit> nextStreamSink = Stream.CreateSink<Unit>();

(Cell<Maybe<string>> selectedCell, SingleSelection<string> selection) =
    Cell.Loop<Maybe<string>>().WithCaptures(selectedCellLoop =>
    {
        Stream<Maybe<string>> nextStream = nextStreamSink.Snapshot(
            cell: selectedCellLoop,
            f: (_, current) => Maybe.Some(
                current.Match(
                    onSome: item => items[(Array.IndexOf(items, item) + 1) % items.Length],
                    onNone: () => items[0])));

        SingleSelection<string> made = SingleSelection.Create(
            itemsCell: Cell.Constant<IReadOnlyList<string>>(items),
            initialSelection: Maybe.Some("France"),
            selectionsStream: nextStream);

        return (made.SelectedCell, made);
    });
```

Each send to `nextStreamSink` moves the selection one item on, and back to the first after the
last.

## A selection that is never empty

Some views always show one item as selected: tabs, for example. For these, give
`SingleSelection.Create` a callback that chooses an item when the selection would otherwise be
empty. The selection then stays an item of the list for as long as the list has any items:

```csharp
SingleSelection<string> selection = SingleSelection.Create(
    itemsCell: countriesCell,
    initialSelection: Maybe<string>.None,
    chooseSelection: fallback => fallback.Items[0]);
```

The selection calls the callback when the list changes and no longer holds the selection, when
something asks for no selection, when something asks for an item that is not in the list, and for
the first list. It never calls it for an empty list: then the selection is nothing.

The callback gets a `SelectionFallback<T>`:

| Member | What it holds |
|---|---|
| `Items` | The new list. It is never empty. |
| `PreviousItems` | The list before the change. |
| `LostSelection` | The selection that the list no longer holds, or `None` where the selection was cleared. |
| `LostIndex` | The index of `LostSelection` in `PreviousItems`, or `-1`. |

The callback must return an item of `Items`. Returning anything else throws an
`InvalidOperationException` from the transaction.

### Select the neighbor of the row that left

A common choice is the item that took the place of the one that left:

```csharp
chooseSelection: fallback =>
    fallback.Items[Math.Max(0, Math.Min(fallback.LostIndex, fallback.Items.Count - 1))]
```

`LostIndex` is `-1` after a clear, so keep the `Math.Max(0, ...)`.

## Comparing items

By default, items are compared with their own `Equals`. A record type compares by its values, so
an equal record in a new list keeps the selection. To compare in another way, pass a comparer:

```csharp
SingleSelection<Country> selection = SingleSelection.Create(
    itemsCell: countriesCell,
    initialSelection: Maybe<Country>.None,
    comparer: new CountryCodeComparer());

sealed class CountryCodeComparer : IEqualityComparer<Country>
{
    public bool Equals(Country? x, Country? y) => x?.Code == y?.Code;

    public int GetHashCode(Country obj) => obj.Code.GetHashCode();
}
```

With a comparer, an item of a new list that the comparer finds equal to the selection becomes the
selection, and a view shows it: for example, the row of the same country with a new name.

`SingleSelection.Create` has overloads for each combination of `selectionsStream`,
`chooseSelection`, and `comparer`.

## Several selected items

`MultipleSelection` keeps several selected items of a list, such as the tags of a document in a list of check boxes:

```csharp
CellSink<IReadOnlyList<string>> tagsCellSink =
    Cell.CreateSink<IReadOnlyList<string>>(["draft", "internal", "urgent"]);

StreamSink<SelectionEdit<string>> editsStreamSink = Stream.CreateSink<SelectionEdit<string>>();

MultipleSelection<string> selection = MultipleSelection.Create(
    itemsCell: tagsCellSink,
    initialSelection: ["draft"],
    editsStreamSink);

editsStreamSink.Send(SelectionEdit<string>.Toggle("urgent"));

Cell<SelectedValues<string>> selectedCell = selection.SelectedCell;   // "draft" and "urgent"
Cell<bool> isUrgentCell = selection.IsSelectedCell("urgent");         // true
```

- A request is a `SelectionEdit<T>`: `Select`, `Deselect`, `Toggle`, `Replace`, `Clear`, or `SelectAll`.
  `SelectedValues<T>` has a `Count` and `Contains`, and you can enumerate it.
- The selection only has items that the list holds. A new list and a request in one transaction make one new selection,
  against the new list. A request for an item that is not in the list does nothing for that item.
- Several requests in one transaction apply one after the other, in the order of the streams that you gave.
- Equal items of a list count as one item. To select one of them selects them all.

To show the state of one item in a view, such as a check box, use `CreateIsSelected` of the `BindableFactory`:

```csharp
ITwoWayBindableValue<bool> isUrgent = factory.CreateIsSelected(selection, "urgent");
```

**An item that you edit is a new item.** With the default comparison, a record with one changed field is not equal to
the old one, so it is no longer selected. Pass a comparer of the item's id to `Create` to keep it selected. If your items
have an id, change on their own, or show their state in many rows, use a reactive collection instead.

## Selecting in a reactive collection

For the items of a [reactive collection](collections.md), select by the key. `CreateSingleSelection` makes a
`SingleSelection` of [one item](collections.md#the-selected-item) of a collection or of a view, and
`CreateMultipleSelection` makes a selection of [several items](collections.md#several-selected-items). An item that
changes keeps its key, so it stays selected.

## Showing a selection in a view

`CreateSelection` turns a selection into an object that a selector control binds to. It is in the
`SodaFlow.Bindable.ObjectModel` package, on the `BindableFactory` class. See
[Data binding](bindable.md) for the factory and its scheduler.

```csharp
using SodaFlow.Bindable.ObjectModel;

public sealed class OrderViewModel : IDisposable
{
    public OrderViewModel(BindableFactory factory, SingleSelection<string> countrySelection) =>
        this.Countries = factory.CreateSelection(countrySelection);

    public IBindableSelection<string> Countries { get; }

    public void Dispose() => this.Countries.Dispose();
}
```

`IBindableSelection<T>` has three properties:

| Property | Bind it to |
|---|---|
| `Items` | The list of the control: `ItemsSource`, or a `DataSource`. |
| `Selected` | The selected item of the control. It is `null` for no selection, or an item. |
| `SelectedMaybe` | The same selection as a `Maybe<T>`, for a control that takes one, or through a converter. |

The user's pick goes to the selection, and the view model reads it from `SelectedCell`. A value
that the control writes to `Selected` and that is not a `T` counts as no selection.

WPF:

```xml
<ComboBox ItemsSource="{Binding Countries.Items.Value}"
          SelectedItem="{Binding Countries.Selected.Value}" />
```

Avalonia:

```xml
<ComboBox ItemsSource="{Binding Countries.Items.Value}"
          SelectedItem="{Binding Countries.Selected.Value}" />
```

### Several views of one selection

Call `CreateSelection` once for each view. Each view gets an object of its own, and all of them
show the one selection: a pick in one view shows in the others. Dispose each of them.

## Points that depend on the control

### A control that selects an item by itself

Some controls select an item of their own when they get a new list:

- tabs, such as a `TabControl` or an Avalonia `TabStrip`;
- an Avalonia `ListBox` with `SelectionMode="AlwaysSelected"`, and a `Carousel`;
- a WinForms `ListBox` or `ComboBox` with a `DataSource`;
- a WPF selector with `IsSynchronizedWithCurrentItem="True"`.

Use the form with `chooseSelection` for these. The selection then always has an item to show, and
the control follows the selection instead of choosing its own.

With this form, a pick that the user makes while the list is changing, for example in a dialog that
opens while the control gets its new list, does not count.

### A WinForms list without a `DataSource`

A WinForms `ListBox` or `ComboBox` that is bound to a `DataSource` cannot show "no selection". To
show it, fill the box from code, and set its selection from code:

```csharp
void ShowItems()
{
    listBox.Items.Clear();
    listBox.Items.AddRange([.. countries.Items.Value]);
    ShowSelected();
}

void ShowSelected()
{
    if (countries.Selected.Value is { } item)
    {
        listBox.SelectedItem = item;
    }
    else
    {
        listBox.SelectedIndex = -1;
    }
}

countries.Items.PropertyChanged += (_, _) => ShowItems();
countries.Selected.PropertyChanged += (_, _) => ShowSelected();
listBox.SelectedIndexChanged += (_, _) => countries.Selected.Value = listBox.SelectedItem;
ShowItems();
```

### A WPF `DataGrid` where the user adds rows

The new row of a `DataGrid` with `CanUserAddRows="True"` is not an item of the list, so selecting it
counts as no selection. Use the form without `chooseSelection` for such a grid, so that the user
can stay on the new row.

### A binding that writes late

The user's clear can be lost when a binding writes the selection only later, for example when the
control loses focus. Bind the selection so that it writes at once:

- in WPF, leave `UpdateSourceTrigger` at its default for `SelectedItem`, and do not set it to
  `LostFocus`;
- in WinForms, with a `Binding` of `SelectedItem`, call `WriteValue()` on that binding in the
  `SelectedIndexChanged` handler. The default and `OnPropertyChanged` both write too late.

### A callback and a control that refuse the same item

The callback must not give an item that the application refuses. If a handler of `Selected` sets
the selection back to `null` each time it gets a certain item, and the callback gives that item
again, the control shows nothing while the graph holds the item.

### A filter or a sort

The control's list must be `Items` itself. Put a filter, a sort, or a projection in the graph, in
the cell of the list. Do not put it in a converter or in a collection view of the control. The
control can then show every item that the selection can hold.

## F#

`SingleSelection.Create` takes the optional arguments by name:

```fsharp
open System.Collections.Generic
open SodaFlow
open SodaFlow.FSharp

let countriesCellSink: CellSink<IReadOnlyList<string>> =
    sinkC ([| "France"; "Italy"; "Spain" |] :> IReadOnlyList<_>)

let selectionsStreamSink = sinkS<string option> ()

let selection =
    SingleSelection.Create(
        countriesCellSink,
        Some "Italy",
        selectionsStream = selectionsStreamSink,
        chooseSelection = (fun fallback -> fallback.Items[max 0 (min fallback.LostIndex (fallback.Items.Count - 1))])
    )

let selectedCell: Cell<string option> = selection.SelectedCell
```

The selection is a `'T option`, and `SelectionFallback<'T>` is a record with the same members as in
C#, where `LostSelection` is an option.

A selection of several items takes its requests as a sequence of streams, and an optional comparer:

```fsharp
let editsStreamSink = sinkS<SelectionEdit<string>> ()

let tagSelection = MultipleSelection.Create(tagsCell, [ "draft" ], [ editsStreamSink ])

editsStreamSink |> sendS (SelectionEdit<string>.Toggle "urgent")
```

Write the type of the items in a request, as in `SelectionEdit<string>`. With `SelectionEdit<_>`, F# takes a single string
for a sequence of characters, and the request does not compile.

`CreateSelection` is a member of the `BindableFactory` class, so make the factory with its
constructor, and not with `BindableFactory.create`, which gives the interface:

```fsharp
open SodaFlow.Bindable.ObjectModel
open SodaFlow.FSharp.Bindable.ObjectModel

let factory = BindableFactory(scheduler)
let countries = factory.CreateSelection selection
```

The F# `IBindableSelection<'T>` has `Items`, `Selected`, and `SelectedOption`, where
`SelectedOption` is the selection as a `'T option`.
