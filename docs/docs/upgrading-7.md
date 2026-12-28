# Upgrading from 6.x to 7.0

This page is for a project that uses the 6.x packages of SodaFlow. It lists each change that
stops your code from compiling, with what to write in its place. It also lists each change that
lets your code compile and then behave differently. The release notes of each package have the
full list, including fixes that need nothing from you.

For a project on the 5.x packages, follow [Upgrading from 5.x to 6.0](upgrading-6.md) first. See
[Upgrading](upgrading.md) for the order.

## Move every package in one step

The packages of one release go together. Update each SodaFlow package that your project
references, in the same step, to these versions:

| Packages | Version |
| --- | --- |
| SodaFlow, SodaFlow.FSharp, SodaFlow.Core | 7.0 |
| SodaFlow.Async, SodaFlow.FSharp.Async, SodaFlow.Async.Core | 7.0 |
| SodaFlow.Collections, SodaFlow.FSharp.Collections, SodaFlow.Collections.Core | 4.0 |
| SodaFlow.Bindable.ObjectModel, SodaFlow.FSharp.Bindable.ObjectModel, SodaFlow.Bindable.ObjectModel.Core | 6.0 |
| SodaFlow.Functional | 5.0 |

A package accepts the packages under it up to their next major version, and no further. If you
update one package and leave another on its earlier version, NuGet reports warning NU1608 (a
package version outside of a dependency constraint). A build that treats warnings as errors fails
on it. Do not suppress the warning. The package that you left behind calls members that the new
versions do not have, and it can fail at run time. Update the package that NU1608 names, and the
warning goes away. See [Which package do I install?](packages.md#versioning) for the rule.

Compile each of your assemblies again against the new packages. Some members changed in a way
that your source code does not see. An assembly compiled against 6.x fails at run time when it
calls one of them:

- `Listener.CreateComposite` takes an `IEnumerable<IListener>`.
- `Lift` on an `IReadOnlyCollection` of cells or behaviors is gone. A call binds to `Lift` on an
  `IEnumerable`.
- `AsCell`, `AsStream`, and `AsBehavior` on a sink or a loop, and `AsBehavior` on a cell, are gone.
  A call binds to the form on `Cell`, `Stream`, or `Behavior`.
- `SwitchS`, `SwitchC`, and `SwitchB` on a cell are gone. A call binds to the form on `Behavior`.
- F# `Listener.append` has a type parameter for each of its two listeners.

The packages have no `net6.0` build any more. They build for `net472`, `net8.0`, and
`netstandard2.0`. An application on .NET 6 or .NET 7 now uses the `netstandard2.0` build. It
behaves as before, with two exceptions:

- `CanExecute(null)` of a bindable command behaves as in 6.x. On .NET 8 and later, it changes as
  this page says below.
- `TryGetValue` of a collection snapshot has no `[MaybeNullWhen(false)]`, so the compiler can give
  a nullable warning where it gave none.

## Changes that stop your code from compiling

The compiler finds each of these for you. Work through its errors, and use the table to find what
to write in each place.

| In 6.x | In C# 7.0 | In F# 7.0 |
| --- | --- | --- |
| `CellStreamSink<T>` and `Cell.CreateStreamSink<T>()` | `StreamSink<T>` and `StreamSink.Create<T>((_, last) => last)` | `StreamSink.createWithCoalesce (fun _ last -> last)` in place of `CellStreamSink.create ()`, and `sinkWithCoalesceS (fun _ last -> last)` in place of `sinkCS ()` |
| `Cell.CreateStreamSink<T>(coalesce)` | `StreamSink.Create<T>(coalesce)` | `StreamSink.createWithCoalesce coalesce` in place of `CellStreamSink.createWithCoalesce coalesce`, and `sinkWithCoalesceS coalesce` in place of `sinkWithCoalesceCS coalesce` |
| `AsStreamSink()` on a `CellStreamSink<T>` | Remove the call. The sink is a `StreamSink<T>` already | Not applicable |
| `MatchAsyncVoid` of `Maybe<T>`, `IMaybe`, `Either`, and `IEitherOfTwo` to `IEitherOfEight` | `MatchVoidAsync`, with the same arguments | The same |
| `new SystemClockTimerSystem(handleException)` and `new SystemClockTimerSystem(resolution, handleException)` | Give the clock: `new SystemClockTimerSystem(now: () => DateTime.Now, handleException: handleException)`. For a clock in UTC, use `UtcClockTimerSystem`, with the same arguments | Give the clock: `new SystemClockTimerSystem((fun () -> DateTime.Now), handleException)`. For a clock in UTC, use `UtcClockTimerSystem`, with the same arguments |
| `Maybe<IEnumerable<T>>` as the type of the result of `AllSomeOrNone` | `Maybe<IReadOnlyList<T>>`, or `var` | `Maybe<IReadOnlyList<'T>>`, or leave the type out |
| `value.Ignore()` | `_ = value;`. For a listener, keep it, and dispose it | `ignore value`. For a listener, keep it, and dispose it |
| `MaybeMonad.Return(value)` | `Maybe.Some(value)` | The same |
| F# `sortBy`, `orderBy`, `thenBy`, `sortByKey`, `orderByKey`, and their identity and descending forms, with a sort value or a key whose type has no `comparison` constraint | Not applicable | Give a comparer: `sortByComparer`, `sortByIdentityComparer`, `sortByKeyWith`, `orderByComparer`, `orderByIdentityComparer`, `orderByKeyWith`, `thenByWith`, or `thenByIdentityWith`. A generic function of yours that calls one of the others needs `when 'T: comparison` |
| F# `Listener.append<IListener>`, with a type argument | Not applicable | Remove the type argument: `Listener.append` |
| `collection.Fold(...)` and `collection.FoldByIdentity(...)` | `UnorderedFold` and `UnorderedFoldByIdentity`, with the same arguments. 6.2.0 has the new names and warns at the old ones | `unorderedFold` and `unorderedFoldByIdentity` in place of `fold` and `foldByIdentity` |
| A type of your own that implements `IMaybe`, `IEither`, or `IEitherOfTwo` to `IEitherOfEight` | Use `Maybe<T>` or an `Either<…>` for the value, wrap your type in one, or define an interface of your own. These interfaces now have an internal member, so a type outside SodaFlow cannot implement them | The same |
| `Either.GetValueAs<T>().From(either)` | `either.Match<T>(first => first, second => second)`, with one function for each case | `either.Match((fun first -> first :> 'T), (fun second -> second :> 'T))`, with one function for each case |
| A static call to a removed overload, such as `LoopedCellExtensionMethods.AsCell(loop)`, `CellSinkExtensionMethods.AsCell(sink)`, or `CellExtensionMethods.SwitchC(cell)` | Call it as an extension method, such as `loop.AsCell()`, `sink.AsCell()`, or `cell.SwitchC()` | Not applicable |

### Names that end with their type

Some public names now end with the name of their type, as `IsEnabledCell` and `FiringsStream`
already do. A renamed property stops each use of the old name. A renamed parameter stops only a call
that names the argument, such as `Merge(stream2, s3: third)`. A call that passes the argument by
position compiles as before.

In C#, the analyzer has a fix for these renames. Use "Fix all" in the document, the project, or the
solution, in Visual Studio or Rider. It puts in the new name of each argument in the table, and of
each argument that 6.0 renamed. It also puts in `IsRunningCell`, `ItemsCell`, `TimeBehavior`, and
`MatchVoidAsync` where your code uses the old name. F# has no fix: rename by the table.

| Member | Old name | New name |
| --- | --- | --- |
| `IsRunning` of `AsyncMapStatus` and `AsyncListenStatus` | `IsRunning` | `IsRunningCell` |
| `Items` of `AsyncMapStatus<T>`, `AsyncListenStatus<T>`, and `MappedItems<TResult>` | `Items` | `ItemsCell` |
| `Time` of `ITimerSystem<T>` and `TimerSystem<T>`, in C# and F# | `Time` | `TimeBehavior` |
| `Merge` of three to eight streams | `s3` to `s8` | `stream3` to `stream8` |
| `OrElseStreams` and `MergeStreams` of a cell | `items` | `itemsCell` |
| `At` of `ITimerSystem<T>` and `TimerSystem<T>` | `deadline` | `deadlineCell` |
| `MapAsync` and `ListenAsync` | `source` | `sourceStream` |
| `MapAsync` and `ListenAsync` | `cancelAll` | `cancelAllStream` |
| `MapAsync` and `ListenAsync` | `cancelMatching` | `cancelMatchingStream` |
| `MapAsync` | `results` | `resultsStreamSink` |
| `MapAsync` | `errors` | `errorsStreamSink` |
| `Execute` of a status, with a cell, in C# and F# | `value` | `valueCell` |
| `ReactiveCollection.Create`, the forms that take a cell | `initialItems` | `initialItemsCell` |
| `CreateTwoWay` with a `CellSink<T>`, in C# and F# | `sink` | `cellSink` |

SodaFlow 6.2.0 has `IsRunningCell` and `ItemsCell` beside the old names, and it warns at each use
of `IsRunning` and `Items`. Move to the new names there, and 7.0 needs no change for them.
`IsRunningCell` updates only when its value changes, where `IsRunning` updates at each change of the
queue, so a handler of it can run less often. A type of your own that implements `ITimerSystem<T>`
renames its `Time` property to `TimeBehavior`.

## Changes that compile and behave differently

The compiler does not find these. Read each, and look for the code that it describes.

- **`Values` of a cell and `Operational.Value`** (F# `Cell.values`, `valuesC`, and
  `Operational.value`) throw `InvalidOperationException` when no transaction is open. Before, they
  gave the updates with no first value. Call them in `Transaction.Run`, together with the listen
  or the `Hold` that needs the first value. Where only the changes matter, call `Updates`, or
  `Operational.Updates` for a behavior. It gives what the call gave before. See
  [Values in a transaction](#values-in-a-transaction).
- **The deferred work of a transaction runs depth first.** An item of `Operational.Split` (F#
  `Operational.split`) runs before the next item of its split, together with the splits and
  defers below it. Thus, the items of a split of a split, or of a defer of a split, fire in the
  sequence of the lists. Items of different parents do not share a transaction. An `Accum`,
  `Collect`, or `Snapshot` below them sees each item, and a `Merge` below them does not combine
  them.
- **A posted action** (`Transaction.Post`, F# `Transaction.post`) runs after each item of a split
  and each defer that its transaction started, and after the work below them. Before, it could run
  before those items. Code that posted work to run before the items sends it in the transaction,
  or in the listener of an item.
- **`DeferredChainLimitException`** comes from the depth of a chain of splits and defers. The
  chains below two items of a split count apart, and the count starts again at each post. A split
  of many items, each of which defers, is at depth two.
- **`ListenOnce` and `ListenOnceAsync`** (F# `listenOnce` and `listenOnceAsync`) wait for the next
  firing after a transaction that fails, as `Once` does. Before, the task of `ListenOnceAsync`
  failed with the exception of that transaction. Now the task does not fail for it, and the sender
  of the firing gets the exception, as before. The handler of `ListenOnce` runs in the
  transaction. Thus, it can run for a firing whose transaction then fails, and it runs again at the
  next firing. Keep that handler free of side effects that a failed transaction cannot undo.
- **A second send into a stream sink in one transaction** throws `InvalidOperationException` at
  that `Send`, where it threw at the end of `Transaction.Run`. This holds for a sink with no
  function that combines the values. Nothing changes unless your code catches the exception inside
  the transaction. Such code now keeps the first value, where the transaction failed. To fail the
  transaction as before, let the exception go out of the block. To keep both values, make the sink
  with a function that combines them: `Stream.CreateSink(coalesce)` in C#, or
  `StreamSink.createWithCoalesce` in F#.
- **`ItemsCell` of the result of `Map`** (a `MappedItems<TResult>`) gives an array, where it gave
  a `List<T>`. The type of the property is `IReadOnlyList<TResult>`, as before. Code that casts the
  value to `List<T>` fails: read it through `IReadOnlyList<TResult>`. `MappedItems<TResult>` now
  derives from `ReactiveList<TResult>`.
- **An F# sort with no comparer** (`sortBy`, `orderBy`, `thenBy`, `sortByKey`, and the rest)
  compares as `compare` does, so it gives the order of `List.sortBy`. A tuple with a string in it
  was sorted by the culture of the thread, and is now sorted by ordinal. To keep the order of a
  culture, give the sort a comparer that uses it. C# does not change.
- **The `SnapshotCell` of a view** (F# `snapshotCell`) sends only when the view changes. An edit of
  an item that the view does not hold does not reach it, nor any stage that reads it. To hear each
  edit, listen to the `SnapshotCell` of the collection that you edit.
- **On .NET, `CanExecute(null)` of a command** answers `false`, unless the command is of `Unit` or
  `Maybe<T>` (F# `unit` or an option). A button whose parameter binds to an empty selection is then
  disabled, where a click threw before. To read whether a command is enabled, read its
  `IsEnabledCell`. The .NET Framework build does not change. See [Data binding](bindable.md).

### Values in a transaction

Call `Values` in the same transaction as the listen or the `Hold` that needs the first value:

# [C#](#tab/csharp)

```csharp
using SodaFlow;

public sealed class TotalView : IDisposable
{
    private readonly IListener totalListener;

    public TotalView(Cell<decimal> totalCell) =>
        this.totalListener = Transaction.Run(
            () => totalCell.Values().Listen(total => Console.WriteLine($"total {total}")));

    public void Dispose() => this.totalListener.Dispose();
}
```

# [F#](#tab/fsharp)

```fsharp
open System
open SodaFlow
open SodaFlow.FSharp

type TotalView(totalCell: Cell<decimal>) =
    let totalListener =
        Transaction.run (fun () -> totalCell |> Cell.values |> Stream.listen (printfn "total %M"))

    interface IDisposable with
        member _.Dispose() = totalListener.Dispose()
```

---
