---
title: Switch and dynamic graphs
---

# Switch and dynamic graphs

Everything else in SodaFlow builds a graph whose *shape* is fixed once constructed. `Switch` is
what lets the shape change at runtime: a list of items where each row has its own streams, a
wizard where each step wires up differently, a connection that is replaced when it drops.

The idea is simple even though the consequences are not. If you have a cell holding *another*
reactive value, `Switch` flattens it — and the result tracks whichever inner value the outer
cell currently holds.

## The three flavors

| You have | Call | You get |
| --- | --- | --- |
| `Cell<Cell<T>>` | `SwitchC()` | `Cell<T>` following the currently-held cell. |
| `Cell<Stream<T>>` | `SwitchS()` | `Stream<T>` firing whatever the currently-held stream fires. |
| `Cell<Behavior<T>>` | `SwitchB()` | `Behavior<T>` following the currently-held behavior. |

The same three exist on `Behavior<...>` as the outer container. In F# the aliases are
`switchC` / `switchS` / `switchB` for a cell outer, and `switchCB` / `switchSB` / `switchBB`
for a behavior outer.

The inner value can also be a sink: a `Cell<StreamSink<T>>` takes `SwitchS()` and gives a
`Stream<T>`, and `SwitchB()` takes a `Cell<Cell<T>>`.

Usually the inner value is a member of the object that the outer cell holds. Then give the switch
a selector for that member:

| You have | C# | F# |
| --- | --- | --- |
| An object with a cell | `cell.SwitchC(selector)` | `switchWithC selector cell` |
| An object with a stream | `cell.SwitchS(selector)` | `switchWithS selector cell` |
| An object with a behavior | `cell.SwitchB(selector)` | `switchWithB selector cell` |

For a behavior outer, the C# calls are the same, and the F# aliases are `switchWithCB`,
`switchWithSB`, and `switchWithBB`.

## A worked example

Say the user picks which of several sensors to display:

# [C#](#tab/csharp)

```csharp
Cell<Sensor> selected = selection.Hold(defaultSensor);

// Each sensor exposes its own Cell<double> of readings. This is always the
// reading of whichever sensor is selected right now.
Cell<double> reading = selected.SwitchC(static sensor => sensor.Reading);
```

# [F#](#tab/fsharp)

```fsharp
let selected = selection |> holdS defaultSensor

// Each sensor exposes its own Cell<double> of readings. This is always the
// reading of whichever sensor is selected right now.
let reading = selected |> switchWithC (fun sensor -> sensor.Reading)
```

---

The selector form is a `Map` and then a switch: `selected.Map(sensor => sensor.Reading)` gives a
`Cell<Cell<double>>`, and `SwitchC()` flattens it. If you find yourself with a `Cell<Cell<T>>` and
no idea how you got there, a switch is usually the answer to what you meant.

## The subtlety in `SwitchS`

`SwitchC` behaves the way intuition suggests. `SwitchS` has one rule that intuition does not
supply, and the XML documentation states it precisely:

> When the cell changes value, the output stream will fire the simultaneous firing (if one
> exists) from the stream which the cell held **at the beginning of the transaction**.

So in the transaction where the switch itself happens, you still get the *old* stream's firing,
not the new one's. The switch takes effect for subsequent transactions.

This keeps a transaction atomic: within it, the graph has the one shape it had when the
transaction opened.

Practically: if you switch to a new stream and it fires in that same transaction, you will not
see that firing. You will see it from the next transaction onward.

It is easier to believe once you have watched it happen:

```csharp
StreamSink<int> fromA = Stream.CreateSink<int>();
StreamSink<int> fromB = Stream.CreateSink<int>();
CellSink<Stream<int>> which = Cell.CreateSink<Stream<int>>(fromA);

Stream<int> selected = which.SwitchS();

using (selected.Listen(v => Console.WriteLine($"got {v}")))
{
    // One transaction: switch to B and fire both. The switch has not taken
    // effect yet, so this prints "got 1" — A's value, not B's.
    Transaction.RunVoid(() =>
    {
        which.Send(fromB);
        fromA.Send(1);
        fromB.Send(2);
    });

    // The next transaction sees the new shape. This prints "got 3".
    fromB.Send(3);
}
```

The same rule can make a cycle. Here, `loggedStream` follows the updates of `shownCell`, and
`lastLoggedCell` holds the last value logged:

```csharp
CellSink<Cell<int>> sourceCellSink = Cell.CreateSink(Cell.Constant(1));
Cell<int> shownCell = sourceCellSink.SwitchC();

CellSink<Stream<int>> loggedStreamCellSink = Cell.CreateSink(shownCell.Updates());
Stream<int> loggedStream = loggedStreamCellSink.SwitchS();
Cell<int> lastLoggedCell = loggedStream.Hold(0);
```

Now log a stream of clicks instead, and show the last value logged:

```csharp
// Throws DependencyCycleException. Until this transaction ends, loggedStream
// still follows shownCell, and shownCell would now follow loggedStream.
Transaction.RunVoid(() =>
{
    loggedStreamCellSink.Send(clicksStreamSink);
    sourceCellSink.Send(lastLoggedCell);
});

// Works. The first send ends its own transaction, so loggedStream has left
// shownCell before shownCell starts to follow it.
loggedStreamCellSink.Send(clicksStreamSink);
sourceCellSink.Send(lastLoggedCell);
```

`OrElseStreams` and `MergeStreams` keep their old streams until the transaction ends too, so the
same applies to them.

## A stream from each item of a collection

A list of rows where each row owns a stream, such as the deposits its buttons send, is the most
common reason to switch: the screen wants one stream of all of them. Two operators give it:

| You want | C# | F# |
| --- | --- | --- |
| The first firing of each transaction, from the earliest item | `items.OrElseStreams(selector)` | `Cell.orElseStreams selector items` |
| Every firing of each transaction, in one collection | `items.MergeStreams(selector)` | `Cell.mergeStreams selector items` |

```csharp
// Cell<IReadOnlyList<Row>> rows
Stream<Deposit> firstDeposit = rows.OrElseStreams(static row => row.DepositsStream);
Stream<IReadOnlyCollection<Deposit>> deposits = rows.MergeStreams(static row => row.DepositsStream);
```

`OrElseStreams` gives what `rows.Map(list => list.Select(selector).OrElse()).SwitchS()` gives.
`MergeStreams` gives what the switch of a `Merge` gives, with each stream mapped to a collection of
one value and the merge's function a concatenation. Two items that give the same stream give it
one time. For performance, prefer these operators to a switch of an `OrElse` or a `Merge` over
the list.

The timing is the switch's: a new list takes effect when its transaction commits, so a row that
leaves still gives its firing of that transaction and a row that arrives gives none. The selector
runs for each item of each new list, inside that transaction, so give it the stream the item already
holds rather than building one there. It also runs for each item each time the result gets a
listener again after it had none.

`OrElseStreams` takes an `ICell<IReadOnlyList<T>>` and `MergeStreams` an
`ICell<IReadOnlyCollection<T>>`, so a cell of `List<T>`, `ImmutableList<T>`, or `HashSet<T>` binds
as it is, with no map. A cell of a struct such as `ImmutableArray<T>` does not, because variance
does not apply to a value type; map it to the interface first. In F# the functions take a cell of
any type that implements the interface, struct or not, such as an F# list or a `Set`.

## Resource lifetime

`Switch` handles its own wiring: the subscription to the outer cell and the subscription to the
currently selected inner value are both tied to the lifetime of the stream or cell `Switch`
returns, so they are released when the result is.

What `Switch` does *not* do is stop anything you created. A subscription you make inside a
branch follows the ordinary rule: it lives as long as you hold the listener. The outer cell
moving off a branch does not release it. If a subscription should not survive its
branch, its lifetime has to be tied to something that ends with the branch. See
[Listener lifetimes](lifetimes.md).

## When not to reach for it

For performance, and for code that is easier to follow, check whether the graph shape really
needs to change before you use `Switch`:

- Selecting among a **fixed, known** set of sources? `Lift` them all and pick with a `Map`.
  Simpler, and everything stays statically wired.
- Enabling and disabling a source? `Gate` does that without changing the shape.
- Merging several sources where only one is active at a time? `Merge` or `OrElse` over the
  collection, with the inactive ones gated off.

Reach for `Switch` when the set itself is genuinely dynamic — rows added and removed, sensors
discovered at runtime, connections replaced. That is what it is for, and nothing else does it.
