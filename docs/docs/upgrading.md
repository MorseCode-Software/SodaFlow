# Upgrading to 6.0

This page is for a project that uses the 5.x packages of SodaFlow. It lists each change that
stops your code from compiling, with what to write in its place, and each change that lets your
code compile and then behave differently. The release notes of each package have the full list,
including fixes that need nothing from you.

## Move every package in one step

The packages of one release go together. Update each SodaFlow package that your project
references, in the same step, to these versions:

| Packages | Version |
| --- | --- |
| SodaFlow, SodaFlow.FSharp, SodaFlow.Core | 6.0 |
| SodaFlow.Async, SodaFlow.FSharp.Async, SodaFlow.Async.Core | 6.0 |
| SodaFlow.Collections, SodaFlow.FSharp.Collections, SodaFlow.Collections.Core | 3.0 |
| SodaFlow.Bindable.ObjectModel, SodaFlow.FSharp.Bindable.ObjectModel, SodaFlow.Bindable.ObjectModel.Core | 5.0 |
| SodaFlow.Functional | 4.0 |

A package accepts the packages under it up to their next major version, and no further. If you
update one package and leave another on 5.x, NuGet reports warning NU1608 (a package version
outside of a dependency constraint), and a build that treats warnings as errors fails on it. Do
not suppress the warning: the package that you left behind calls members that the new versions
do not have, and it can fail at run time. Update the package that NU1608 names, and the warning
goes away. See [Which package do I install?](packages.md#versioning) for the rule.

SodaFlow 6.0 has an analyzer in its package. It needs the C# compiler of the .NET 8 SDK or of
Visual Studio 2022 17.8, or a later one. With an earlier compiler, SodaFlow 6.0 and 6.1 give
warning CS9057, and from 6.2 on the build leaves the analyzer out. The analyzer also warns, as
SF2001, where your code calls `Listen` and keeps nothing of the result. Read
[Listeners](#listeners) before you fix those warnings.

## Changes that stop your code from compiling

The compiler finds each of these for you. Work through its errors, and use the table to find what
to write in each place.

| In 5.x | In C# 6.0 | In F# 6.0 |
| --- | --- | --- |
| F# `open SodaFlow`, `open SodaFlow.Async`, `open SodaFlow.Collections`, or `open SodaFlow.Bindable.ObjectModel` to reach a function, an alias such as `mapS`, the `Time` module, or the F# `BindableFactory` | Not applicable | `open SodaFlow.FSharp`, `SodaFlow.FSharp.Async`, `SodaFlow.FSharp.Collections`, or `SodaFlow.FSharp.Bindable.ObjectModel`: each F# package now uses the name of its assembly, and `Time` is `SodaFlow.FSharp.Time`. Keep the old open as well where the file names a type of a core package, such as `Cell<'T>`, `Item<_, _>`, or `IOneWayBindableValue<'T>`, because those stay where they were. An F# assembly built on 5.x must be built again |
| `ListenStrong`, `ListenOnceStrong` | `Listen`, `ListenOnce`, and keep the listener | `listen`, `listenOnce` (and `listenS`, `listenOnceS`, `listenC`), and keep the listener |
| `IWeakListener`, `IStrongListener` | `IListener` | `IListener` |
| `Listener.EmptyWeak`, `CreateWeakComposite`, `AppendWeak`, and the `Strong` forms | `Listener.Empty`, `Listener.CreateComposite`, `Listener.Append` | The `Listener` module: `Listener.empty`, `Listener.fromList`, `Listener.fromSeq`, `Listener.append` |
| `listener.Unlisten()` | `listener.Dispose()` | `listener.Dispose()`, or `Listener.unlisten` and `unlistenL` |
| `Listener.fromList` with an array or a `ResizeArray` | Not applicable | `Listener.fromSeq`, because `fromList` takes an F# list |
| `Stream.CreateLoop`, `Cell.CreateLoop`, `Behavior.CreateLoop` | `Stream.Loop<T>()`, `Cell.Loop<T>()`, `Behavior.Loop<T>()` with `WithoutCaptures` or `WithCaptures`; see [Loops](#loops) | Not applicable: F# loops do not change |
| `SampleLazy()` gives a `Lazy<T>` | It gives a `LazySample<T>`; see [Lazy samples](#lazy-samples) | `sampleLazy` gives a `LazySample<'T>` |
| `HoldLazy`, `AccumLazy`, `CollectLazy`, `ConstantLazy` take a `Lazy<T>` | They take a `LazySample<T>`: make one with `LazySample.Defer` | They take a `LazySample<'T>`: make one with `LazySample.defer` or `lazySample`, in place of `lazy (...)` |
| F# `BehaviorSink.createWithCoalesce` and `sinkWithCoalesceB` with a `Func<'a, 'a, 'a>` | Not applicable | Pass an F# function, as the other `createWithCoalesce` functions take: `(fun a b -> a + b)` in place of `Func<int, int, int>(fun a b -> a + b)`, or `(fun a b -> f.Invoke(a, b))` for a `Func` that you hold |
| `CreateOneWayToSource` | `CreateTwoWay` on a `CellSink<T>`, or on a `Cell<T>` with a `StreamSink<T>` for the edits; for a value that the view only sends, `CreateBindableAction` | `CreateTwoWay`, as in C#; for a value that the view only sends, `CreateBindableAction` |
| F# `ToOneWay`, `ToTwoWay`, `ToBindableAction`, and `ToBindableOptionAction` of `IBindableFactory` | Not applicable | `CreateOneWay`, `CreateTwoWay`, `CreateBindableAction`, and `CreateBindableOptionAction`, with the same parameters |
| A class that derives from `BindableFactory` | Implement `IBindableFactory`, or wrap a `BindableFactory`: the class is sealed | The same |
| A class that implements `IBindableFactory` | Implement both members of each pair: the one without the optional comparer or enablement cell, and the one that requires it | No change |
| A call to `IBindableFactory` that passes `null` for the comparer or the enablement cell | Omit the argument | No change |
| A two-way value given where an `IOneWayBindableValue<T>` is wanted | Change the target type to `IReadableBindableValue<T>`, which takes either kind | The same |
| `MapAsync(results, errors, operation, strategy)` | `MapAsync(results, errors, handleException, operation, strategy)`; see [MapAsync](#mapasync) | `mapAsync results errors handleException operation strategy ...` |
| A strategy's `Admit` and `OnCanceled` return a list | They return `new AsyncStrategyStep<TInput, TState>(state, list)` | They return `AsyncStrategyStep(state, list)` |
| A strategy's `OnCompleted` returns `new AsyncStrategyResult<TInput>(publish, next)` | It returns `new AsyncStrategyResult<TInput, TState>(state, publish, next)` | It returns `AsyncStrategyResult(state, publish, next)` |
| `AsyncStrategyResult<TInput>.None` | `AsyncToStart<TInput>.None` | `AsyncToStart<'TInput>.None` |
| `AsyncMapBase.AsyncQueuedItem<T>` and the other strategy types | `AsyncQueuedItem<T>`, in the namespace `SodaFlow.Async` | The same |
| `AsyncMapBase`, for example in a test of the type of a strategy | `AsyncConcurrencyStrategyBase<TInput>`; a strategy that derives from `AsyncConcurrencyStrategy<TInput, TState>` compiles as it is | The same |
| `AsyncCompletion.MatchVoid` with `null` for an end | A handler that does nothing, such as `() => { }` | A function that does nothing, such as `fun () -> ()` |
| `AsyncMapStatus<TInput>.Items` is a `Cell<IReadOnlyList<AsyncItem<TInput>>>` | `Cell<AsyncItemsSnapshot<TInput>>`; a snapshot is still an `IReadOnlyList<AsyncItem<TInput>>` | The same |
| `collection.Map(project, retainedBeyondTheView, onEvicted)` | `collection.Map(project, onEvicted, retainedBeyondTheView)`, or name the arguments; drop an `onEvicted` of `null` | Not applicable: `map` and `mapWith` do not change |
| `ReactiveCollection.Create(initialEntries: ...)`, the form that takes the key from the identity | `initialItems:` | No change: `create` already names them `initialItems` |
| A custom `ITimerSystemImplementation<T>` | Add a `Stop()` method; it can be empty | Add `Stop` |
| `ITimer` | `ITimerHandle` | `ITimerHandle` |
| F# `inherit SecondsTimerSystem` | Not applicable: the class was already sealed | For a clock of your own, derive from `TimerSystemImplementationBase` and give it to `TimerSystem` |
| `TimerSystemImplementationBase<T>` with a `T` that is only `IComparable` | `T` must be `IComparable<T>` | No change |
| `Transaction.OnStart(action)` gives nothing | It gives an `IDisposable`; keep it to remove the hook, or ignore it | `Transaction.onStart` gives an `IDisposable`: pipe it to `ignore` |
| `TryParseEnum<TEnum>` with a `TEnum` that is not an enum | `TEnum` must be a `struct, Enum` | The same |
| `GetListenerWithWeakReference`, `MutableListener`, `Cleanup` | Gone, with no replacement | Gone, with the `MutableListener` and `Cleanup` modules |
| A C# call that names an argument of the wrapper, such as `Lift(c2: rate, f: ...)` or `Send(a: 3)` | The word name, such as `Lift(cell2: rate, f: ...)` or `Send(value: 3)`; the notes of SodaFlow list each name. A call that passes its arguments by position does not change | Not applicable |

`Either.First` to `Either.Eighth` give a `readonly struct` now, where they gave a class. Code that
uses them compiles as before, unless it compares one with `null`, but an assembly that was
compiled against SodaFlow.Functional 3.x must be compiled again.

### Listeners

A strong listener kept firing after you dropped it, for as long as a source of its stream lived,
and then nothing could stop it. Each call to a strong form stops compiling, which marks every
place to change. Call `Listen` or `ListenOnce` there, and keep the result in a field or in a
`using` statement. Code that calls `Listen` and discards the result compiles, and it is
[the mistake that fails silently](lifetimes.md#the-mistake-that-fails-silently): the listener
stops at the next garbage collection.

# [C#](#tab/csharp)

```csharp
using SodaFlow;

public sealed class PriceView : IDisposable
{
    private readonly IListener priceListener;

    public PriceView(Cell<decimal> priceCell) =>
        this.priceListener = priceCell.Listen(price => Console.WriteLine($"price {price}"));

    public void Dispose() => this.priceListener.Dispose();
}
```

# [F#](#tab/fsharp)

```fsharp
open System
open SodaFlow
open SodaFlow.FSharp

type PriceView(priceCell: Cell<decimal>) =
    let priceListener = priceCell |> listenC (printfn "price %M")

    interface IDisposable with
        member _.Dispose() = priceListener.Dispose()
```

---

Rename `IWeakListener` to `IListener`, and the weak and strong forms of `Listener.Empty`,
`CreateComposite`, and `Append` to the plain ones. Change each call to `Unlisten()` to
`Dispose()`, and a type that implements `IListener` renames its `Unlisten` to `Dispose`. In F#,
the same applies to `listenStrong`, `listenOnceStrong`, and their `S` and `C` aliases, and the
`WeakListener` and `StrongListener` modules are now `Listener`. `Listener.unlisten` and
`unlistenL` stay, and they call `Dispose()`.

### Loops

`Stream.CreateLoop`, `Cell.CreateLoop`, and `Behavior.CreateLoop` are gone, with the
`StreamLoop<T>`, `CellLoop<T>`, and `BehaviorLoop<T>` that a later statement closed. Write each
such loop as a block: the block gets the placeholder, and its return value is the definition.

```csharp
Cell<int> total = Cell.Loop<int>().WithoutCaptures(
    totalLoop => deposits.Snapshot(totalLoop, static (amount, sum) => sum + amount).Hold(0));
```

When the block makes something else that you need outside it, return both with `WithCaptures`.
For a value that refers to itself, use `ForwardReference<T>`. See
[Feedback loops](loops.md).

### Lazy samples

`SampleLazy` gives a `LazySample<T>`, where it gave a `Lazy<T>`. A `LazySample<T>` has no `Value`,
and your code cannot force it. Where your code read `.Value`, read the cell itself with `Sample`.
Where it built a `Lazy<T>` for `HoldLazy` or `ConstantLazy`, build a `LazySample<T>` with
`LazySample.Defer`, and change one with `Map` or `Lift`:

# [C#](#tab/csharp)

```csharp
LazySample<int> start = LazySample.Defer(() => 10);
Cell<int> doubled = deposits.HoldLazy(start.Map(static v => v * 2));
```

# [F#](#tab/fsharp)

```fsharp
let start = LazySample.defer (fun () -> 10)
let doubled = deposits |> holdLazyS (start |> LazySample.map (fun v -> v * 2))
```

---

The library runs a function that you give to `Defer`, `Map`, or `Lift` when it reads the sample, and
again at the next read if the function throws. Keep it free of side effects, and do not send from it.

### MapAsync

`MapAsync` takes a `handleException` after `errors`. It gets each exception that has no caller to
go to and that `errors` cannot take. It must not throw, because a throw from it ends the process.
Log the exception there.

# [C#](#tab/csharp)

```csharp
AsyncMapStatus<string> status = queries.MapAsync(
    results: results,
    errors: errors,
    handleException: static e => Console.Error.WriteLine(e),
    operation: async (query, factory, token) => factory.FromValue(await SearchAsync(query, token)),
    strategy: AsyncConcurrencyStrategy.SwitchLatest());
```

# [F#](#tab/fsharp)

```fsharp
let status =
    queries
    |> mapAsync
        results
        errors
        (fun e -> eprintfn "%O" e)
        (fun query factory token ->
            task {
                let! found = searchAsync query token
                return factory.FromValue found
            })
        (switchLatestStrategy ())
        None
        None
        true
```

---

A strategy of your own returns its next state from each answer. Where nothing changes, return
the state that it was given. Keep the state immutable: the pipeline gives a strategy its state
again after a transaction fails, and a change made in place would stay. See
[Asynchronous work](async.md).

## Changes that compile and behave differently

The compiler does not find these. Read each, and look for the code that it describes.

- **A throw from the body of `Transaction.Run` or `RunVoid`** (F# `Transaction.run` and
  `runVoid`) fails the whole transaction. No send made before the throw reaches the graph, and
  each cell keeps the value that it had before the call. The exception still comes out to the
  caller. Code that depended on the sends before the throw sends them first, in a transaction of
  their own.
- **A derived stream or cell that nothing listens to** disconnects from its inputs. The function
  that you give to `Map`, `Lift`, or a switch runs when a read or a listen needs its value, and
  not on each update, so keep those functions free of side effects. A function that throws for
  some input throws from the read or the listen that needs its value, not from the send that
  changed the input, and that send commits. Give such a function an answer for every input, for
  example a `Maybe`.
- **`Time` of a timer system** updates only when its clock moves. A listener on the updates of
  `Time` fires fewer times than before. A sample of `Time` and an alarm from `At` do not change.
- **The updates of a switch** (`Updates()` of `SwitchC`, `Operational.Updates` of `SwitchB`) do not
  fire for the first value in the transaction that builds the switch. `Values()` and
  `Operational.Value` still give it.
- **A posted action that throws** (`Transaction.Post`) delivers none of its sends, and the posted
  actions after it still run. When more than one throws, the exceptions come out together in one
  `AggregateException`, in the order of the posts.
- **A custom strategy that calls `Cancel()` on a queued item** ends that item, in a transaction
  after the one of the cancel. The item leaves `Items`, `OnCanceled` runs for it, and the `Task`
  of its `Execute` call ends. Before, the cancel only marked the item, and it stayed queued. To
  ignore an item that the strategy canceled, read its new `IsCancelRequested`.
- **`Take` and `Slice` of a collection** throw `ArgumentOutOfRangeException` for a negative count
  or offset, where they gave an empty page. The overloads that take a `Cell<int>`, and F#
  `takeC` and `sliceC`, still give an empty page.
- **Two adds of one key in one transaction** throw `InvalidOperationException`, where the last
  one won. So do two updates of keys that the key comparer makes one key. A remove and an add of
  one key is still a change of its value.
- **The `onEvicted` of `Map` on a collection** (F# `mapWith`) runs after the transaction that
  evicted the object, with no transaction open, where it ran inside that transaction. A
  transaction that fails evicts nothing. A send from `onEvicted` is a transaction of its own. A
  throw from `onEvicted` no longer fails the edit: the edit commits, and the exception comes out
  of the call that made the edit, or out of `Dispose`.
- **An order with no comparer** compares a string by ordinal, where it used the culture of the
  current thread. For the order of a culture, pass one comparer instance and keep it in a field.
  See [Reactive collections](collections.md).
- **An order by a value with no key comparer** (`KeyOrder.By`, `ByIdentity`, their descending forms,
  and each order that `ThenBy` makes from one of them; C# `SortBy` and `SortByIdentity`; F#
  `sortBy`, `sortByIdentity`, `orderBy`, and `orderByIdentity`) breaks a tie by arrival, where it
  compared the two keys. Two keys with equal sort values stay in the order that they arrived in, and
  the key type needs no order. For ties in key order, give a key comparer (F# `sortByWith` or
  `orderByWith`).
- **`KeyOrder.ByKey` and `ByKeyDescending` with no comparer** (C# `SortByKey` and
  `SortByKeyDescending`; F# `sortByKey`, `orderByKey`, and their descending forms) throw
  `InvalidOperationException` at the call for a key type that implements neither `IComparable<TKey>`
  nor `IComparable`. Before, they threw at the first comparison of two keys, inside the transaction
  that built or edited the view.
- **Two items of a collection** are equal when their identities and their states are equal, where
  each item equaled only itself. `ItemCell(key).Calm()` (F# `calmC` on the cell from `itemCell`)
  skips an edit that leaves the item equal, and a set or a dictionary of items compares their parts.
- **A default `Either`** holds no case. `Match`, and each member that reads the value, throw
  `InvalidOperationException`, where they matched the first case with a default value. Make the
  value with `Either.First` and the other factories.
- **A one-way bindable value and a command** announce a burst of changes one time, with the last
  value, where they announced each value in turn.
- **With `BindingScheduler.Immediate`, a notification that a handler causes** arrives after that
  handler returns, and not before the send in the handler returns. A notification of a send
  outside a handler still arrives before the send returns. A handler that throws stops none after
  it: the exception comes out of the call that started the chain once the chain is done, and two
  or more come out together in an `AggregateException`. A chain of any length runs, where a long one
  threw, and a chain that never stops never returns, as on a dispatcher.
- **In F#, `listenOnceAsync` with a token that is canceled first** cancels the async, where it
  failed with `TaskCanceledException`.
- **`CreateBindableAction<T>` called with `T` as `Maybe<U>`**, from a method that is generic in
  `T` or with the type argument written, throws `ArgumentException` at the call. Before, it built
  a command that threw at each `Execute`. Call the overload for a `StreamSink<Maybe<U>>`, with no
  type argument. With `T` as `Unit`, it builds the command that ignores its `CommandParameter`,
  where it built one that accepted only a `Unit`. In F#, `CreateBindableAction` on an option sink
  builds the command of `CreateBindableOptionAction`, where it built one that threw at each
  `Execute`. On a `unit` sink that comes from a function that is generic in `'T`, it builds the
  command that ignores its parameter.
