---
title: Cookbook
---

# Cookbook

Recipes for things that come up constantly. Each one is short enough to read in full and
adapt.

## Ignore repeated values

`Calm` drops a firing whose value equals the one before it, so downstream work only happens on a
real change:

```csharp
Stream<string> meaningful = keystrokes.Calm();
```

It compares with `EqualityComparer<T>.Default`; overloads take an `IEqualityComparer<T>` or a
plain `Func<T, T, bool>` when default equality is not what you want.

`Calm` is about *values*, not about *timing* — it is not a debounce. Typing `ab`, deleting the
`b`, and typing it again produces `ab`, `a`, `ab`, all of which get through. To wait until a
fast source is quiet, use [`Debounce`](time.md#debounce) instead.

## Take the current value when something happens

When the user presses Delete, take the selected account, if there is one. `Snapshot` with a cell and
no function gives the value of the cell, and `FilterSome` drops the firing when there is none:

```csharp
Cell<Maybe<AccountId>> selectedCell = ...;
Stream<AccountId> deletesStream = deleteClicksStream.Snapshot(selectedCell).FilterSome();
```

In F#, that is `deleteClicksStream |> snapshotAndTakeC selectedCell |> filterSomeS`.

## Act on each real change of a cell

`Updates` gives the changes of a cell with no first firing for the current value, and `Calm` before
it drops an update to an equal value:

```csharp
Stream<string> titleChangesStream = titleCell.Calm().Updates();
```

## Parse input, ignoring failures

`Choose` expresses "compute something that might not work, and only fire when it did" in one
step:

```csharp
Stream<int> numbers = input.Choose(s => s.TryParseInt32());
```

`TryParseInt32` is one of the [parsing helpers](functional.md) on `string`, which answer with a
`Maybe<T>` instead of a `bool` and an `out` parameter. Written out by hand the selector would be
`s => int.TryParse(s, out int n) ? Maybe.Some(n) : Maybe.None`.

`Map` followed by `FilterSome` is the same thing spelled out, and is what to reach for when the
intermediate `Stream<Maybe<T>>` is wanted for its own sake:

```csharp
Stream<int> numbers = input
    .Map(s => s.TryParseInt32())
    .FilterSome();
```

## Enable a control conditionally

`Gate` drops firings while a `Cell<bool>` is false — no branching, no shape change:

```csharp
Cell<bool> canSubmit = form.Map(f => f.IsValid);
Stream<Unit> submits = clicks.Gate(canSubmit);
```

## Combine several values into one

`Lift` for a fixed set:

```csharp
Cell<string> summary = firstName.Lift(lastName, (f, l) => $"{f} {l}");
```

`Lift` on a collection when the set is uniform:

```csharp
Cell<IReadOnlyList<int>> allValues = cells.Lift();
Cell<int> total = allValues.Map(vs => vs.Sum());
```

## Keep a running total

`Accum` is a loop with the plumbing already done. It folds a stream into a **cell**, so there is
no `Hold` to add afterwards:

```csharp
Cell<int> total = amounts.Accum(0, static (v, acc) => v + acc);
```

When several kinds of event change one state, give each stream its own function:

# [C#](#tab/csharp)

```csharp
// deposits and withdrawals are Stream<decimal>, and closings is a Stream<Unit>.
Cell<decimal> balance =
    Cell.AccumFrom(0m)
        .On(deposits, static (amount, total) => total + amount)
        .On(withdrawals, static (amount, total) => total - amount)
        .On(closings, static (_, _) => 0m)
        .ToCell();
```

# [F#](#tab/fsharp)

```fsharp
let balance =
    accumAllS 0m [
        deposits |> onS (fun amount total -> total + amount)
        withdrawals |> onS (fun amount total -> total - amount)
        closings |> onS (fun () _ -> 0m)
    ]
```

---

Events that come together in one transaction all count, in the order you list the streams, and the
cell updates once. An `Accum` over an `OrElse` of the streams would keep only one of them.

When each firing needs to emit something *different* from the state it carries, `Collect` is
the general form:

```csharp
// Emit a sequence number with each event.
Stream<string> numbered = events.Collect(
    1,
    (e, n) => (ReturnValue: $"{n}: {e}", State: n + 1));
```

## Update two values atomically

Two sends are two transactions, and downstream sees two updates. Wrap them so it sees one:

```csharp
Transaction.RunVoid(() =>
{
    x.Send(newX);
    y.Send(newY);
});
```

Anything lifted from both now fires exactly once, with both new values. See
[Transactions](transactions.md).

## Take the first of several sources

```csharp
Stream<Command> commands = new[] { fromKeyboard, fromMouse, fromNetwork }.OrElse();
```

`OrElse` is left-biased on simultaneity. If two can fire in the same transaction and you need
both values, use `Merge` with a combining function instead.

## Fire once, then never again

```csharp
Stream<Unit> firstLoad = dataArrived.Once();
```

For the imperative side of the same idea, `ListenOnce` unsubscribes itself, and
`ListenOnceAsync` gives you a `Task<T>` you can `await`. Hold the listener `ListenOnce`
returns until the firing arrives, because nothing else keeps your handler alive.
`ListenOnceAsync` needs no handle: the sources of the stream hold the wait until then. See
[Listener lifetimes](lifetimes.md).

## Time-stamp events

```csharp
SecondsTimerSystem timers = new SecondsTimerSystem(ex => Log.Error(ex));
Stream<double> clickTimes = clicks.Snapshot(timers.Time, (_, t) => t);
```

See [Time and timers](time.md) for alarms and deterministic testing.

## Search-as-you-type

The canonical async case: each keystroke cancels the in-flight request.

```csharp
StreamSink<SearchResult> results = StreamSink.Create<SearchResult>();
StreamSink<Exception> errors = StreamSink.Create<Exception>();

AsyncMapStatus<string> status = queries.Calm().MapAsync(
    results: results,
    errors: errors,
    handleException: ReportUnhandled,
    operation: async (q, factory, token) => factory.FromValue(await SearchAsync(q, token)),
    strategy: AsyncConcurrencyStrategy.SwitchLatest());

Cell<bool> spinner = status.IsRunningCell;
```

`Calm` first so identical queries do not re-fire; `SwitchLatest` so only the newest request
survives. To start no request until the user stops typing, put a
[`Debounce`](time.md#debounce) before the `Calm`. See [Asynchronous work](async.md).

## Do work that has no result

Saving a document gives nothing back to the graph. `ListenAsync` runs the work for each firing, and
`Queue` runs one at a time, in order:

```csharp
AsyncListenStatus<Document> savingStatus = savesStream.ListenAsync(
    handleException: ReportSaveFailure,
    handler: static (document, token) => SaveAsync(document, token),
    strategy: AsyncConcurrencyStrategy.Queue());
```

Hold the status for as long as the work should run. See [Work with no
result](async.md#work-with-no-result).

## Update a control from a listener

A `Listen` handler runs inside the transaction, on whichever thread sent the value. `ListenOn` gives
the value to a queue instead, such as the UI thread's:

```csharp
// Captured on the UI thread.
SynchronizationContext ui = SynchronizationContext.Current!;

IListener priceListener = priceCell.ListenOn(
    post: action => ui.Post(_ => action(), null),
    handler: price => this.priceText.Text = price.ToString("C"));
```

See [Running work outside the lock](transactions.md#running-work-outside-the-lock). In a view model
with data binding, bind to the cell instead.

## Take one stream from a list of rows

Each row owns a stream, and the screen wants all of them as one. `OrElseStreams` follows the list as
rows come and go:

```csharp
Cell<IReadOnlyList<Row>> rowsCell = ...;
Stream<Deposit> depositsStream = rowsCell.OrElseStreams(static row => row.DepositsStream);
```

When two rows can fire in one transaction and you need both values, use `MergeStreams`. See [A stream
from each item of a collection](switch.md#a-stream-from-each-item-of-a-collection).

## Keep a large list on screen

A cell holding a list suits a value that changes as a whole, such as a search result. For
performance, keep a large keyed list, such as every account behind a page of a few rows, in a
`ReactiveCollection` instead: one stage per question, each keeping itself current as edits arrive.

```csharp
ReactiveCollection<int, AccountIdentity, AccountState> accounts =
    ReactiveCollection.Create(initialItems: seed, deposits);

// One stage per question. Each keeps itself current as edits arrive.
ReactiveCollection<int, AccountIdentity, AccountState> page = accounts
    .Filter(static (_, state) => !state.IsFrozen)
    .SortBy(static (identity, _) => identity.Number)
    .Slice(offsetCell: offset, limitCell: Cell.Constant(PageSize));

// One row object per key on the page, each bound to its own item.
MappedItems<AccountRowViewModel> rows = page.Map(
    project: key => new AccountRowViewModel(
        number: bindableFactory.CreateOneWay(
            page.IdentityCell(key).Map(static identity =>
                identity.Match(i => i.Number.ToString(CultureInfo.CurrentCulture), () => string.Empty))),
        balance: bindableFactory.CreateOneWay(
            page.StateCell(key).Map(static state => state.Match(s => s.Balance, () => 0L)))),
    onEvicted: static row => row.Dispose());
```

Bind the view to `rows.ItemsCell`. The important part is that each row's bindings are built from
`IdentityCell` and `StateCell` *inside* the projection, so every row follows its own item. That
is what makes an edit reach the row it is about rather than the list: a deposit moves one
balance while the other rows on the page, and the list itself, stay put.

Both cells answer with a `Maybe<T>`, which is why each projection has a `Match` in it. A row can
outlive the item it is bound to — the key leaves the view, the cell stops having a value, and an
add under the same key later gives it one again — so the empty case is a state the row has to
render rather than an error.

Two things shape the chain. An item is two halves — an identity that cannot change and a
state that can — so a sort over the identity can never be disturbed by an edit to the state,
which is why the example sorts on `identity.Number`. And `Map` ends the chain rather than
continuing it: what comes back is objects, which have no identity or state left for a further
`Filter` or `SortBy` to work on.

Each criterion is a cell where it needs to move — `Filter` takes a criteria cell, `SortBy` an
order cell, `Slice` an offset cell — so turning the page or clicking a header sends to a cell, and
the chain stays the same.

See [Reactive collections](collections.md) for each stage, and the [Accounts sample](samples.md)
for this chain with a UI on it.

## Longer worked examples

The [book](https://www.manning.com/books/functional-reactive-programming) (Blackheath & Jones)
is the long-form treatment of this model, and is worth reading both for the Sodium basics
SodaFlow inherits and for Functional Reactive Programming generally. Its worked examples live in
the upstream [Sodium repository](https://github.com/SodiumFRP/sodium) under
[`book/`](https://github.com/SodiumFRP/sodium/tree/master/book), most of them in C# and F# as
well as Java. They are written against Sodium's API, so the namespaces and package names differ
from SodaFlow's, but the model and the operation names carry over directly — they remain the
best available long-form examples, and they compile.

| Example | Source | Demonstrates |
| --- | --- | --- |
| Petrol pump | [`book/petrol-pump`](https://github.com/SodiumFRP/sodium/tree/master/book/petrol-pump) | The flagship example: a complete state machine driving real UI. |
| Fridgets | [`book/fridgets`](https://github.com/SodiumFRP/sodium/tree/master/book/fridgets) | Composable widgets built entirely from streams and cells. |
| Patterns | [`book/patterns`](https://github.com/SodiumFRP/sodium/tree/master/book/patterns) | Small, focused examples of recurring FRP patterns. |
| Operational | [`book/operational`](https://github.com/SodiumFRP/sodium/tree/master/book/operational) | Correct use of the `Operational` primitives. |
| Continuous time | [`book/continuous-time`](https://github.com/SodiumFRP/sodium/tree/master/book/continuous-time) | Where `Behavior` earns its place over `Cell`. |
| Battle | [`book/battle`](https://github.com/SodiumFRP/sodium/tree/master/book/battle) | A larger simulation. |
| Real world | [`book/real-world`](https://github.com/SodiumFRP/sodium/tree/master/book/real-world) | Integrating FRP with I/O and existing imperative code. |
