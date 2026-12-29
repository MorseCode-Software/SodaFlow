---
title: Coming from another library
---

# Coming from another library

If you know Rx.NET, DynamicData, ReactiveUI, or a signals library, you already know most of the ideas
here under other names. The tables on this page give the SodaFlow name for the operation that you
would reach for first. They use the C# names; the [Operation reference](operations.md) has the F# name
beside each one.

## What is different

- **A value that changes is a `Cell<T>`, and an event is a `Stream<T>`.** An `IObservable<T>` can be
  either. A cell always has a current value. A stream has none, so listening to a stream gives you only
  what fires from then on.
- **A stream does not complete and does not carry an error.** There is no `OnCompleted` and no
  `OnError`. Model an outcome that can fail as a value, such as an
  [`Either`](functional.md), and the end of something as an event of its own.
- **Events can be simultaneous.** Everything that one `Send` causes happens in one
  [transaction](transactions.md), and a value that combines several cells updates once in it. That is
  why merging two streams asks you what to do when both fire.
- **You hold the listener.** A handler runs only as long as something holds the `IListener` that
  `Listen` returned. See [Listener lifetimes](lifetimes.md).
- **The event comes before the state.** A function that takes both, as for `Accum`, `Collect`, and
  `Snapshot`, gets the value of the stream first. The accumulator of `Scan` and of LINQ's `Aggregate`
  comes first instead.

The last point compiles either way when the two types are the same, so check it when you port code:

```csharp
// Rx.NET: withdrawals.Scan(100, (balance, withdrawal) => balance - withdrawal)
Cell<int> balanceCell = withdrawalsStream.Accum(100, static (withdrawal, balance) => balance - withdrawal);
```

## Rx.NET

| Rx.NET | SodaFlow |
| --- | --- |
| `IObservable<T>` | `Stream<T>` for events, `Cell<T>` for a value that changes |
| `Subject<T>` | A `StreamSink<T>`, from `Stream.CreateSink<T>()` |
| `BehaviorSubject<T>` | A `CellSink<T>`, from `Cell.CreateSink(initial)` |
| `OnNext` | `Send` |
| `Subscribe` | `Listen`; hold the listener that it returns |
| `Select` | `Map` |
| `Where` | `Filter` |
| `DistinctUntilChanged` | `Calm` |
| `Scan(seed, f)` | `Accum(seed, f)`, with the arguments of `f` in the other order. The result is a cell, whose first value is the seed. To give something other than the state at each event, use `Collect` |
| `StartWith(value)` | `Hold(value)`, which gives a cell |
| `CombineLatest` | `Lift`, on cells |
| `WithLatestFrom` | `Snapshot`, on a stream with a cell |
| `Merge` | `OrElse`, where the first stream wins when both fire, or `Merge(other, f)`, where `f` combines the two values |
| `Switch` | `SwitchS` on a `Cell<Stream<T>>`, or `SwitchC` on a `Cell<Cell<T>>`. See [Switch](switch.md) |
| `Take(1)` | `Once` |
| `await` of the first value | `await` of `ListenOnceAsync()` |
| `Throttle(dueTime)` | [`Debounce`](time.md#debounce), with the timer system and a function that gives the deadline |
| `Timer`, `Interval` | `At` of a timer system. See [A repeating timer](time.md#a-repeating-timer) |
| `ObserveOn` before `Subscribe` | `ListenOn`. See [Running work outside the lock](transactions.md#running-work-outside-the-lock) |
| `SelectMany` with a `Task` | `MapAsync` with the `Parallel` strategy. See [Asynchronous work](async.md) |
| `Select` to a `Task`, then `Switch` | `MapAsync` with the `SwitchLatest` strategy |

`Merge` with no function also exists, and does something else: `a.Merge(b)` gives one tuple for each
transaction, with a `Maybe` for each stream that says whether it fired.

```csharp
// Rx.NET: a.Merge(b)
Stream<int> eitherStream = aStream.OrElse(bStream);
Stream<int> sumStream = aStream.Merge(bStream, static (a, b) => a + b);

// Not the Merge of Rx.NET.
Stream<(Maybe<int>, Maybe<int>)> bothStream = aStream.Merge(bStream);
```

## DynamicData

A [`ReactiveCollection`](collections.md) takes the place of a `SourceCache`. Its key comes from an
immutable identity, and each edit arrives on a stream that you give to `Create`.

| DynamicData | SodaFlow |
| --- | --- |
| `SourceCache<TObject, TKey>` | `ReactiveCollection<TKey, TIdentity, TState>` |
| `AddOrUpdate`, `Remove` | A `CollectionEdit`, from `Add`, `Update`, or `Remove`, on an edit stream. An add of a key that is there throws, and so does an update of a key that is not |
| `Edit(cache => ...)` | One `CollectionEdit` with all the updates, adds, and removes |
| `Connect()` | Nothing: call the operations on the collection. `ItemChangesStream` gives the changes |
| `Filter(predicate)` | `Filter(predicate)` |
| `Filter` with an observable of predicates | `Filter(criteriaCell, predicate)` |
| `Sort` | `SortBy`, and `SortBy(orderCell)` for an order that changes |
| `Page`, `Virtualise`, `Top` | `Slice` and `Take` |
| `Transform`, `DisposeMany` | `Map`, whose `onEvicted` releases what a row holds |
| `Bind` | `Items` of the result of `Map`, given to `CreateOneWay` |
| `Count` | `ShapeCell.Map(static shape => shape.Count)` |
| Other aggregates | `Fold`. See [Totals and other aggregates](collections.md#totals-and-other-aggregates) |

## ReactiveUI

A view model holds the bindable objects that an `IBindableFactory` makes. See [Data
binding](bindable.md).

| ReactiveUI | SodaFlow |
| --- | --- |
| A property that calls `RaiseAndSetIfChanged` | A `CellSink<T>`, given to `CreateTwoWay` |
| `WhenAnyValue(x => x.Name)` | The cell of that value |
| `WhenAnyValue` of several properties | `Lift` of their cells |
| `ToProperty`, `ObservableAsPropertyHelper<T>` | A `Cell<T>`, given to `CreateOneWay` |
| `ReactiveCommand.Create(execute, canExecute)` | A `StreamSink<T>`, given to `CreateBindableAction(sink, isEnabledCell)`. The command only sends; what it does is in the graph, below that stream |
| `ReactiveCommand.CreateFromTask` | The same, with `MapAsync` or `ListenAsync` on the stream |

## Signals

These are the names of [Preact Signals](https://github.com/preactjs/signals). Most other signals
libraries have the same parts.

| Signals | SodaFlow |
| --- | --- |
| `signal(value)` | A `CellSink<T>`, from `Cell.CreateSink(value)` |
| `computed(fn)` | `Map` of one cell, or `Lift` of several. You name the inputs; they are not found by running the function |
| `effect(fn)` | `Listen` on a cell, which also runs at once with the current value |
| `batch(fn)` | `Transaction.RunVoid(fn)`, or `Transaction.Run(fn)` when it gives a result |
| `peek()`, `untracked(fn)` | `Snapshot`, which reads a cell when a stream fires and does not react to the cell |
| `.value`, outside the graph | `Sample` |

Do not call `Sample` in the function of a `Map` or a `Lift` to read another cell. That does not make
the other cell an input, and the result does not update with it. Give the other cell to `Lift`:

```csharp
// Signals: computed(() => price.value * quantity.value)
Cell<decimal> totalCell = priceCell.Lift(quantityCell, static (price, quantity) => price * quantity);
```

## Sodium

SodaFlow comes from [Sodium](https://github.com/SodiumFRP/sodium) and implements its
[denotational semantics](semantics.md), so most names of the operations are the same. `Unlisten`
is `Dispose` here, and a [loop](loops.md) is a block that you give to `Stream.Loop` or `Cell.Loop`, not
a `StreamLoop` or a `CellLoop` that you close.
