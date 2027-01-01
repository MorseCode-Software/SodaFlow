---
title: Operation reference
---

# Operation reference

The core FRP surface — streams, cells, behaviors, transactions — in both languages, in one
place. C# spells these as extension methods and static factories; F# offers qualified module
functions (`Stream.map`) and `[<AutoOpen>]` suffixed aliases (`mapS`). The alias column below
lists the latter, since that is what you get from `open SodaFlow.FSharp` alone.

The add-on packages carry surfaces of their own, and each has its own page rather than a row
here: [reactive collections](collections.md), [asynchronous work](async.md), [data
binding](bindable.md), and the [`Maybe`, `Either` and `Unit`](functional.md) helpers that come
with `SodaFlow.Functional`. The timer systems, which are part of the core packages, are on
[Time and timers](time.md). Between them and this page, every public operation is described
somewhere.

For full signatures and parameter contracts, follow through to the
[generated API reference](../api/index.md).

## Creating

| C# | F# alias | Result |
| --- | --- | --- |
| `Stream.Never<T>()` | `neverS ()` | A stream that never fires. |
| `Stream.Now(v)` | `nowS v` | A stream that fires `v` once, in the transaction of this call. It throws outside a transaction. Use it for a first event, such as the command that loads the data. |
| `StreamSink.Create<T>()` | `sinkS ()` | A stream you can `Send` into. |
| `StreamSink.Create<T>(coalesce)` | `sinkWithCoalesceS f` | As above; `coalesce` combines multiple sends in one transaction. |
| `Cell.Constant(v)` | `constantC v` | A cell that never changes. |
| `Cell.ConstantLazy(sample)` | `constantLazyC v` | As above, from a `LazySample<T>`, read once, in the transaction that builds the cell. |
| `CellSink.Create(initial)` | `sinkC initial` | A cell you can `Send` into. |
| `CellSink.Create(initial, coalesce)` | `sinkWithCoalesceC initial f` | As above; `coalesce` combines multiple sends in one transaction. |
| `Cell.CreateStreamSink<T>()` | `sinkCS ()` | A stream sink whose firings are treated as cell updates. |
| `Cell.CreateStreamSink<T>(coalesce)` | `sinkWithCoalesceCS f` | As above; `coalesce` combines multiple sends in one transaction. |
| `cs.AsStreamSink()` | — | The same object seen as the `StreamSink<T>` it already is, where one is wanted. |
| `Behavior.Constant(v)` | `constantB v` | A behavior that never changes. |
| `Behavior.ConstantLazy(sample)` | `constantLazyB v` | As above, from a `LazySample<T>`. |
| `BehaviorSink.Create(initial)` | `sinkB initial` | A behavior you can `Send` into. |
| `BehaviorSink.Create(initial, coalesce)` | `sinkWithCoalesceB initial f` | As above; `coalesce` combines multiple sends in one transaction. |

Sinks are the boundary between imperative code and the FRP graph. Send into them from event
handlers, timers, and network callbacks; everything downstream stays pure.

## Stream operations

| C# | F# alias | Meaning |
| --- | --- | --- |
| `s.Map(f)` | `mapS f s` | Transform each value. |
| `s.Widen<TBase>()` | — | The covariant upcast: the same values as a base type, for values of a reference type. The compiler checks the type. F# uses `mapS (fun x -> x :> TBase) s`. |
| `s.MapTo(v)` | `mapToS v s` | Replace each value with a constant. |
| `s.Filter(pred)` | `filterS pred s` | Drop firings failing the predicate. |
| `s.FilterSome()` | `filterSomeS s` | Unwrap `Maybe<T>` / `option`, dropping empties. |
| `s.Choose(f)` | `chooseS f s` | Map and filter in one step: fire only the values `f` produced. |
| `s.Partition()` | — | One stream for each case of a stream of `Either`, as a tuple. Two to eight cases. F# uses `chooseS` with a `function` for each case. |
| `s.Merge(s2, f)` | `mergeS f (s, s2)` | Combine two streams; `f` resolves simultaneous firings. |
| `s.OrElse(s2)` | `orElseS (s, s2)` | Combine two streams; on simultaneity the left wins. |
| `s.Merge(s2)` | `mergeOptions2S (s, s2)` | Combine streams of different types into a tuple of `Maybe<T>` / `option`, one element per stream, set for each stream that fired. Up to eight streams. |
| `streams.Merge(f)` | `mergeAllS f streams` | Merge a collection of streams. |
| `streams.OrElse()` | `orElseAllS streams` | Left-biased merge of a collection. |
| `streams.MergeToList()` | `mergeToListS streams` | Merge a collection of streams and keep every value: one firing per transaction, with the list of the values in the order of the streams. |
| `s.Hold(initial)` | `holdS initial s` | Turn into a cell remembering the latest value. |
| `s.HoldLazy(sample)` | `holdLazyS v s` | As above with a `LazySample<T>` initial value. |
| `s.Snapshot(c)` | `snapshotAndTakeC c s` | On each firing, take the cell's value, discarding the stream's. |
| `s.Snapshot(c, f)` | `snapshotC c f s` | On each firing, combine the stream value with the cell's. |
| `s.Snapshot(c1, c2, f)` | `snapshot2C c1 c2 f s` | Same, over more cells (up to 8). |
| `s.SnapshotLatest(c)` | `snapshotLatestAndTakeC c s` | Like `Snapshot(c)`, but sees the cell's value after this transaction. |
| `s.SnapshotLatest(c, f)` | `snapshotLatestC c f s` | Like `Snapshot(c, f)`, but sees the cell's value after this transaction. |
| `s.SnapshotLatest(c1, c2, f)` | `snapshotLatest2C c1 c2 f s` | Same, over more cells (up to 8). |
| `s.Gate(c)` | `gateC c s` | Drop firings while a `Cell<bool>` is false. |
| `s.Calm()` | `calmS s` | Suppress firings equal to the last value the stream sent, never to one it suppressed. C# compares with `EqualityComparer<T>.Default`, where `NaN` equals `NaN`, and F# with `=`, where it never does. |
| `s.Calm(comparer)` | `calmWithEqualityComparerS cmp s` | As above with an explicit comparer. |
| `s.Accum(initial, f)` | `accumS initial f s` | Fold into a **cell** holding the accumulated state. |
| `s.AccumLazy(initial, f)` | `accumLazyS initial f s` | As above with a `LazySample<T>` initial state, for a fold whose starting value comes from the graph it is part of. |
| `s.Collect(initial, f)` | `collectS initial f s` | Mealy machine: emit an output and a new state. |
| `s.CollectLazy(initial, f)` | `collectLazyS initial f s` | As above with a `LazySample<T>` initial state. |
| `s.Once()` | `onceS s` | Only the next firing, then never again. |
| `s.Debounce(timers, deadline)` | `debounceS timers deadline s` | The last value, once no other has come for a time that you choose. See [Time and timers](time.md#debounce). |
| `s.Listen(handler)` | `listenS handler s` | Subscribe. Returns an `IListener`, and the handler runs only while you hold it. See [Listener lifetimes](lifetimes.md). |
| `s.ListenOn(post, handler)` | `listenOnS post handler s` | Subscribe, with a handler that runs outside the transaction, in a queue of yours such as the UI thread. See [Running work outside the lock](transactions.md#running-work-outside-the-lock). |
| `s.ListenOnce(handler)` | `listenOnceS handler s` | Subscribe, then unsubscribe after one firing. Hold the `IListener` until that firing. |
| `s.ListenOnceAsync()` | `listenOnceAsyncS s` | The next firing as a `Task<T>`. Needs no handle: the sources of the stream hold the wait. |

The `Snapshot` family is the workhorse. `Gate` is `Snapshot` plus `Filter`; `MapTo` is `Map`
with a constant. Reach for the specific one, which reads better and is better for performance.

`Snapshot`, `SnapshotLatest`, and `Gate` also take a `Behavior<T>` wherever the table shows a cell.
In C# that form is an overload with `Behavior<T>` in place of `Cell<T>`, and its parameters have
their own names. In F# it is the function or shorthand whose name ends in `B`, such as
`snapshotB`, `snapshotLatestB`, and `gateB`. A cell is a behavior, so the behavior form also takes
a cell, and the two forms give the same stream. Which one you call matters only when you name the
argument.

`Snapshot` sees the value a cell had *before* the current transaction, which is what lets a loop
read its own last state. When a change of one cell should read another cell *after* the same
change, use `SnapshotLatest`: `c1.Values().SnapshotLatest(c2, f)` fires only when `c1` changes,
and gives `c2`'s new value if the same transaction also updated `c2`. It cannot close a loop. It
takes up to eight cells; beyond that, give it a cell from `Lift`, whose value inside a transaction
is already the new one.

## Cell operations

| C# | F# alias | Meaning |
| --- | --- | --- |
| `c.Sample()` | `sampleC c` | Read the current value *now*. An imperative escape hatch. |
| `c.SampleLazy()` | `sampleLazyC c` | A `LazySample<T>` of the committed value, which is the value that `Sample` gives, read by the library once in the transaction; for `HoldLazy` and loops. |
| `sample.Map(f)` | `LazySample.map f sample` | A `LazySample<T>` of the transformed value. |
| `a.Lift(b, f)` | `LazySample.lift2 f (a, b)` | A `LazySample<T>` combining two to eight samples, which F# takes as one tuple, as `lift2C` takes its cells. |
| `LazySample.Defer(f)` | `lazySample f` | A `LazySample<T>` from a function, for a starting value that is not a sample of the graph. |
| `c.Map(f)` | `mapC f c` | Transform the value. |
| `c.Widen<TBase>()` | — | The covariant upcast: the same value as a base type, for values of a reference type. The compiler checks the type. F# uses `mapC (fun x -> x :> TBase) c`. |
| `c.Lift(c2, f)` | `lift2C f (c, c2)` | Combine two cells. Overloads up to 8 cells in both languages. |
| `cells.Lift()` | `liftAllC id cells` | Combine a collection into `Cell<IReadOnlyList<T>>`. F#'s `liftAllC` always takes a combining function; C# also has `cells.Lift(f)`. |
| `c.Apply(cf)` | `applyC cf c` | Apply a function held in a cell. |
| `c.Calm()` | `calmC c` | Suppress updates equal to the last value the cell sent, which it keeps through a suppressed update. C# compares with `EqualityComparer<T>.Default`, where `NaN` equals `NaN`, and F# with `=`, where it never does. |
| `c.Updates()` | `updatesC c` | The stream of changes. Does **not** fire on subscribe. |
| `c.Values()` | `valuesC c` | Changes, **plus** one firing in the transaction it was obtained in. |
| `c.Listen(handler)` | `listenC handler c` | Subscribe. Fires immediately with the current value. The handler runs only while you hold the `IListener`. |
| `c.ListenOn(post, handler)` | `listenOnC post handler c` | As above, with a handler that runs outside the transaction, in a queue of yours such as the UI thread. |
| `c.AsBehavior()` | `asBehaviorC c` | View this cell as a behavior. A cell already is one, so this is an upcast. |
| `cc.SwitchC()` | `switchC cc` | Flatten `Cell<Cell<T>>`. See [Switch](switch.md). |
| `cs.SwitchS()` | `switchS cs` | Flatten `Cell<Stream<T>>`. |
| `items.OrElseStreams(f)` | `orElseStreamsC f items` | One stream from each item of a list in a cell: the first firing of each transaction, from the earliest item. See [Switch](switch.md#a-stream-from-each-item-of-a-collection). |
| `items.MergeStreams(f)` | `mergeStreamsC f items` | One stream from each item of a collection in a cell: every firing of each transaction, in one collection. |
| `cb.SwitchB()` | `switchB cb` | Flatten `Cell<Behavior<T>>`. |
| `c.SwitchC(f)` | `switchWithC f c` | `c.Map(f).SwitchC()`: follow the cell that `f` selects from the current value. |
| `c.SwitchS(f)` | `switchWithS f c` | `c.Map(f).SwitchS()`: fire what the stream that `f` selects fires. |
| `c.SwitchB(f)` | `switchWithB f c` | `c.Map(f).SwitchB()`: follow the behavior that `f` selects. |

The function you give `Map` or `Lift` does not run on every update: where nothing listens, it runs
when the cell is read instead. Keep those functions free of side effects.
[Listener lifetimes](lifetimes.md#one-rule) says when this happens.

### `Updates` versus `Values`

These differ in exactly one way, and it catches people out.

`Updates` gives you changes only. `Values` gives you changes *plus* an initial firing — but
only if you obtain and use it inside the same explicit transaction. Outside a transaction that
initial firing has nowhere to happen, and you silently get `Updates` behavior instead.

```csharp
// Correct: the initial firing has a transaction to happen in.
IListener l = Transaction.Run(() => c.Values().Listen(Console.WriteLine));
```

If all you want is "current value, then changes", `Listen` on the cell already does exactly
that and needs none of the ceremony.

## Behavior operations

`Behavior<T>` has a much smaller surface than `Cell<T>`:

| C# | F# alias | Meaning |
| --- | --- | --- |
| `b.Sample()` | `sampleB b` | Read the current value. |
| `b.SampleLazy()` | `sampleLazyB b` | A `LazySample<T>` of the committed value, as for a cell. |
| `b.Map(f)` | `mapB f b` | Transform the value. |
| `b.Widen<TBase>()` | — | The covariant upcast: the same value as a base type, for values of a reference type. The compiler checks the type. F# uses `mapB (fun x -> x :> TBase) b`. |
| `b.Lift(b2, f)` | `lift2B f (b, b2)` | Combine behaviors. Overloads up to 8 behaviors in both languages. |
| `behaviors.Lift()` | `liftAllB id behaviors` | Combine a collection into `Behavior<IReadOnlyList<T>>`. F#'s `liftAllB` always takes a combining function; C# also has `behaviors.Lift(f)`. |
| `b.Apply(bf)` | `applyB bf b` | Apply a function held in a behavior. |
| `bb.SwitchB()` | `switchBB bb` | Flatten `Behavior<Behavior<T>>`. |
| `b.SwitchB(f)` | `switchWithBB f b` | `b.Map(f).SwitchB()`. `SwitchC(f)` and `SwitchS(f)` do the same for a cell and a stream. |

Note what is **missing**: a behavior has no `Listen`, no `Updates`, and no `Values`. A behavior
is defined at every point in time, and in the model its steps are invisible.

When you genuinely need those steps, `Operational.Updates(b)` and `Operational.Value(b)` will
hand them over, with the caveats below.

Going the other way needs no conversion at all: `Cell<T>` derives from `Behavior<T>`, so a cell
goes anywhere a behavior is expected, and every operation in the table above accepts one. A lift
that mixes cells and behaviors
gives a behavior, and so does a behavior operation applied to a cell — the result is not a cell,
so a cast cannot recover steps that its type says are invisible.

## Transactions

| C# | F# alias | Meaning |
| --- | --- | --- |
| `Transaction.Run(f)` | `runT f` | Run `f` in one transaction, returning its result. |
| `Transaction.RunVoid(a)` | `runT` | Run an action in one transaction. |
| `Transaction.IsActive()` | `isActiveT ()` | Whether a transaction is currently running. |
| `Transaction.Post(a)` | `postT a` | Run after the current transaction closes. |
| `Transaction.Post(a, onFailure)` | `Transaction.postWithFailureHandler onFailure a` | As above, with a release that runs when the action does not run or throws. |
| `Transaction.OnStart(a)` | `onStartT a` | Run whenever any transaction starts. |

See [Transactions](transactions.md) for what this buys you and when you need to reach for it.

## Listeners

| C# | F# | Meaning |
| --- | --- | --- |
| `l.Dispose()` | `unlistenL l` | Stop a listener. See [Listener lifetimes](lifetimes.md). |
| `Listener.CreateComposite(listeners)` | `Listener.fromList listeners`, `Listener.fromSeq listeners` | One listener that stops all of those in a list. |
| `Listener.Append(l1, l2)` | `Listener.append l1 l2` | One listener that stops both. |
| `Listener.Empty` | `Listener.empty` | A listener with nothing to stop. |

## Operational primitives

| C# | F# | Meaning |
| --- | --- | --- |
| `Operational.Updates(b)` | `Operational.updates b` | The stream of steps of a behavior. |
| `Operational.Value(b)` | `Operational.value b` | Fires once on listening with the current value, then on each step. |
| `Operational.Defer(s)` | `Operational.defer s` | Push firings into a subsequent transaction. |
| `Operational.Split<T, TCollection>(s)` | `Operational.split s` | Turn a stream of collections into a stream firing once per element, each in its own transaction. C# cannot infer the two type arguments, so write both. |

The first two are not part of the main SodaFlow API: they let you detect the steps of a behavior,
which the model keeps invisible. Use them only inside a function that does not let its caller
detect those steps, which usually means library code rather than application code.

`Defer` and `Split` are different in kind. They concern transaction scheduling rather than
observability, and `Split` in particular is the normal, unremarkable way to fan a collection
out into individual firings.
