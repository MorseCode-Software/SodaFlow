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

## A worked example

Say the user picks which of several sensors to display:

# [C#](#tab/csharp)

```csharp
Cell<Sensor> selected = selection.Hold(defaultSensor);

// Each sensor exposes its own Cell<double> of readings.
Cell<Cell<double>> nested = selected.Map(sensor => sensor.Reading);

// Flatten: always the reading of whichever sensor is selected right now.
Cell<double> reading = nested.SwitchC();
```

# [F#](#tab/fsharp)

```fsharp
let selected = selection |> holdS defaultSensor

// Each sensor exposes its own Cell<double> of readings.
let nested = selected |> mapC (fun sensor -> sensor.Reading)

// Flatten: always the reading of whichever sensor is selected right now.
let reading = nested |> switchC
```

---

The `Map` producing a nested cell followed by a `Switch` to flatten it is the standard shape.
If you find yourself with a `Cell<Cell<T>>` and no idea how you got there, this is usually the
answer to what you meant.

## The subtlety in `SwitchS`

`SwitchC` behaves the way intuition suggests. `SwitchS` has one rule that intuition does not
supply, and the XML documentation states it precisely:

> When the cell changes value, the output stream will fire the simultaneous firing (if one
> exists) from the stream which the cell held **at the beginning of the transaction**.

So in the transaction where the switch itself happens, you still get the *old* stream's firing,
not the new one's. The switch takes effect for subsequent transactions.

This is the only choice that preserves the model. A transaction is atomic: within it, the graph
has one consistent shape, decided when the transaction opened. If switching took effect
immediately, the same transaction would have two different graph shapes depending on when you
looked, and the atomicity guarantee would be gone.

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

## A stream from each item of a collection

A list of rows where each row owns a stream, such as the deposits its buttons send, is the most
common reason to switch: the screen wants one stream of all of them. The switch of a merge gives
it, but builds a new merge for each new list, one link per row, and drops every link of the old
one. A page of a thousand rows then pays a thousand links when one row comes or one row moves.
Two operators give the same values and keep the link of each stream that stays:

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
one value and the merge's function a concatenation. A new list links only the streams that came,
and removes only the streams that left. A stream that stays keeps its link and gets its new
position. Two items that give the same stream give it one time.

The timing is the switch's: a new list takes effect when its transaction commits, so a row that
leaves still gives its firing of that transaction and a row that arrives gives none. The selector
runs for each item of each new list, inside that transaction, so give it the stream the item
already holds rather than building one there. It also runs for each item each time the result
links again after it had no listener, and a throw there comes out of the `Listen` call.

`OrElseStreams` takes an `ICell<IReadOnlyList<T>>` and `MergeStreams` an
`ICell<IReadOnlyCollection<T>>`, so a cell of `List<T>`, `ImmutableList<T>`, or `HashSet<T>` binds
as it is, with no map. A cell of a struct such as `ImmutableArray<T>` does not, because variance
does not apply to a value type; map it to the interface first. In F# the functions take a cell of
any type that implements the interface, struct or not, such as an F# list or a `Set`.

Measured on .NET 10 at a thousand rows, each row with a stream of its own. Each figure is the bytes
allocated beyond a graph without the merge, against the idiom that the operator replaces. 1 KB is
1,000 bytes.

| | Build and first listen | A row leaves or arrives | A row moves | One item fires |
| --- | ---: | ---: | ---: | ---: |
| `OrElseStreams` / its idiom | 308 KB / 277 KB | 8.0 KB / 295 KB | about 120 bytes / 294 KB | 224 / 304 bytes |
| `MergeStreams` / its idiom | 308 KB / 614 KB | 8.0 KB / 622 KB | about 120 bytes / 621 KB | 280 / 408 bytes |

A row that leaves or arrives takes about 115 µs with either operator. The switch of an `OrElse`
takes 660 µs, and the switch of a `Merge` 1,513 µs. A move costs about 120 bytes. That is less than
the graph without the merge allocates for the change, so the table gives the operator's own figure
there. The build of `OrElseStreams` costs about a tenth more than its idiom, for the table that
keeps each link and its position. Each other figure on .NET 10 is lower than the idiom's.

.NET 10 is the target for performance. On .NET Framework 4.7.2, the build costs more. At a thousand
rows, it allocates 432 KB, which is 55 percent more than the 278 KB of the switch of an `OrElse`.

## Resource lifetime

`Switch` is where FRP graphs start allocating and releasing at runtime. Its own wiring is
handled for you: the subscription to the outer cell and the subscription to the currently
selected inner value are both tied to the lifetime of the stream or cell `Switch` returns, so
they are released when the result is.

What `Switch` does *not* do is stop anything you created. A subscription you make inside a
branch follows the ordinary rule: it lives as long as you hold the listener. The outer cell
moving off a branch does not release it. If a subscription should not survive its
branch, its lifetime has to be tied to something that ends with the branch. See
[Listener lifetimes](lifetimes.md).

## When not to reach for it

`Switch` is the most expensive construct in the library, both computationally and in how hard
the resulting code is to follow. Before using it, check whether the graph shape really needs to
change:

- Selecting among a **fixed, known** set of sources? `Lift` them all and pick with a `Map`.
  Simpler, and everything stays statically wired.
- Enabling and disabling a source? `Gate` does that without changing the shape.
- Merging several sources where only one is active at a time? `Merge` or `OrElse` over the
  collection, with the inactive ones gated off.

Reach for `Switch` when the set itself is genuinely dynamic — rows added and removed, sensors
discovered at runtime, connections replaced. That is what it is for, and nothing else does it.
