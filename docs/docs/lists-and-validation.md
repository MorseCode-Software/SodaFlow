---
title: Show a list and its errors in a control
---

# Show a list and its errors in a control

This page shows two ways to bind a view model to controls: a list for a `ListBox` or a `DataGrid`,
and a text field that shows the errors of its value. Both come from the bindable factory. See
[Data binding](bindable.md) for the factory and the other bindables.

## A list

Project a view of a collection with `Map`, and give the result to `CreateList`. Bind the
`ItemsSource` of the control to the list that it gives, with no `.Value`:

```csharp
this.rows = accounts
    .Filter(static (_, state) => state.IsOpen)
    .SortBy(static (_, state) => state.Balance)
    .Map(project: key => new AccountRow(key, accounts));

this.Rows = factory.CreateList(this.rows);
```

```xml
<ListBox ItemsSource="{Binding Rows}" />
```

F#:

```fsharp
let rows =
    accounts
    |> filter (fun _ state -> state.IsOpen)
    |> sortBy (fun _ state -> state.Balance)
    |> map (fun key -> AccountRow(key, accounts))

let rowsList = factory.CreateList rows
```

The control gets one event for each row that a transaction inserts, removes, or moves. Thus, it
keeps the rows that stay, and the scroll position stays where it was. What else a row keeps is up
to the control. In Avalonia 11, an insert above the rows on the screen can take the focus from a
text box in a row, as it does with an `ObservableCollection`.

When one transaction changes a large part of the list, for example a new page or a new sort
order, the control gets one reset in place of the events. What a control keeps at a reset is up
to the control. A `ListBox` of WPF or Avalonia builds the rows on the screen again. WPF keeps
the selected row where the list still holds it, and Avalonia 11 loses the selection.

The list is read-only. A control that tries to add or remove an item gets a
`NotSupportedException`. Change the collection in the graph, and the list follows.

Read `ItemsCell` of the `Map` result in the graph, not the bindable list. The bindable list
belongs to the binding thread, as `Value` of a bindable does.

Dispose the bindable list with the other bindables of the view model. Dispose the `Map` result
too: it owns the rows. Where a row holds bindables, use the `Map` overload that takes `onEvicted`
(`mapWith` in F#), and dispose each row there.

### The selected row

Bind `SelectedItem` two-way to a value from `CreateTwoWay`, as for any other field.

In Avalonia 11, a move of the selected row clears the selection, also with an
`ObservableCollection`: the control writes null. To keep the selection, refuse that null in the
graph while the selected row is still in the view. The binding then selects the row again,
after a short moment with no selection:

```csharp
Cell<AccountRow?> selectedCell =
    this.selectedEditsStreamSink
        .Snapshot(view.KeysCell, static (edit, keys) => (Edit: edit, Keys: keys))
        .Accum<(AccountRow? Edit, OrderedKeys<int, Account, AccountState> Keys), AccountRow?>(
            initialState: null,
            f: static (pair, current) =>
                pair.Edit == null && current != null && pair.Keys.Contains(current.Key) ? current : pair.Edit);

this.Selected = factory.CreateTwoWay(cell: selectedCell, editsStreamSink: this.selectedEditsStreamSink);
```

Here `view` is the view before `Map`. A null for a row that left the view still clears the
selection.

## A field with its errors

Give `CreateTwoWay` a cell of the errors of the value, as a list of messages. The graph decides
the errors, so a rule can read any cell, also the value of a different field:

```csharp
CellSink<string> nameCellSink = Cell.CreateSink(string.Empty);

Cell<IReadOnlyList<string>> nameErrorsCell =
    nameCellSink.Map(static IReadOnlyList<string> (string name) =>
        string.IsNullOrWhiteSpace(name) ? ["Give a name."] : []);

this.Name = factory.CreateTwoWay(cellSink: nameCellSink, errorsCell: nameErrorsCell);
```

```xml
<TextBox Text="{Binding Name.Value, UpdateSourceTrigger=PropertyChanged, ValidatesOnNotifyDataErrors=True}" />
```

F#:

```fsharp
let nameCellSink = CellSink.create ""

let nameErrorsCell =
    nameCellSink
    |> Cell.map (fun name ->
        if String.IsNullOrWhiteSpace name then [| "Give a name." |] :> IReadOnlyList<string>
        else Array.empty :> IReadOnlyList<string>)

let name = factory.CreateTwoWay(nameCellSink, nameErrorsCell)
```

The result is an `IValidatedBindableValue<T>`. It is a two-way value that is also an
`INotifyDataErrorInfo`, thus WPF shows its errors with `ValidatesOnNotifyDataErrors=True`.
Avalonia shows them with no setting. Each of the four `CreateTwoWay` overloads has a form with an
`errorsCell`.

What a user sees:

- A wrong value stays in the field, with its error, and goes into the graph. To refuse a value,
  refuse it in the graph, as for any other two-way value.
- The error goes when the value is correct again.
- For a rule over two fields, put the error in the errors cell of the field that shows it. Only
  that field shows the error.

The control reads the new errors after the new value. A handler of `PropertyChanged` of `Value`
that reads `GetErrors` or `HasErrors` gets the errors from before that change. Read the errors in
a handler of `ErrorsChanged`, or in the graph.
