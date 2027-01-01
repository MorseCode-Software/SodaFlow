---
title: Getting started
---

# Getting started

## Install

Most people want one package. If you write C#, that is `SodaFlow`; if you write F#, it is
`SodaFlow.FSharp`. Both pull in the core engine as a dependency.

# [C#](#tab/csharp)

```bash
dotnet add package SodaFlow
```

# [F#](#tab/fsharp)

```bash
dotnet add package SodaFlow.FSharp
```

---

In C#, a project made with `dotnet new console` imports `System.IO` through its implicit usings, and
`System.IO.Stream` then clashes with the static class `SodaFlow.Stream` (error CS0104). `Stream<T>` and
`StreamSink.Create` do not clash. Add this alias at the top of each file that uses the static class, as
`Stream.Now`, `Stream.Never`, and `Stream.Loop` do:

```csharp
using Stream = SodaFlow.Stream;
```

Or take `System.IO` out of the implicit usings of the project, in an `ItemGroup` of the project file:
`<Using Remove="System.IO" />`.

If you are not sure — or you have seen `SodaFlow.Core` and wondered what it is for — read
[Which package do I install?](packages.md).

In C#, the `SodaFlow` package also brings a Roslyn analyzer, which runs when your project builds.
It reports the common mistakes with feedback loops as `SF1001` to `SF1007`, and a listener or an
async status that nothing holds as `SF2001`. It also reports a `Send` or an `async` function where a
transaction runs, as `SF2002` to `SF2004`. [Feedback loops](loops.md#the-loop-analyzer),
[Listener lifetimes](lifetimes.md#the-mistake-that-fails-silently), and
[Transactions](transactions.md#what-the-analyzer-reports-in-a-function) describe the rules, and
[Feedback loops](loops.md#the-loop-analyzer) also says how to silence a rule or remove the analyzer.

## Your first program

A `StreamSink` is a stream you can push values into from ordinary imperative code. `Hold`
turns a stream into a cell that remembers the most recent value. `Listen` subscribes.

# [C#](#tab/csharp)

```csharp
using System;
using SodaFlow;

StreamSink<int> s = StreamSink.Create<int>();
Cell<int> c = s.Hold(0);
IListener l = c.Listen(Console.WriteLine);

s.Send(2);
s.Send(9);

l.Dispose();
```

Output:

```
0
2
9
```

# [F#](#tab/fsharp)

```fsharp
open SodaFlow.FSharp

let s = sinkS<int> ()
let c = s |> holdS 0
let l = c |> listenC (printfn "%d")

s |> sendS 2
s |> sendS 9

l |> unlistenL
```

Output:

```
0
2
9
```

---

Note the `0` before `2`. `Listen` on a cell fires immediately with the cell's current value,
then again on every change. Listening to a *stream* does not do this — a stream has no
"current value" to report.

## The shape of the API

The two languages present the same model very differently, and it is worth knowing which
you are reading before you copy an example.

**C# leans on extension methods.** `Stream<T>` and `Cell<T>` themselves carry almost nothing;
`Map`, `Hold`, `Snapshot`, `Filter`, `Merge`, `Listen` and the rest are extension methods in
`SodaFlow.StreamExtensionMethods` and friends. `using SodaFlow;` brings them all into
scope. `Maybe`, `Either`, and `Unit` need `using SodaFlow.Functional;`, a package that comes with
`SodaFlow`. Construction goes through static factories: `StreamSink.Create<T>()`,
`CellSink.Create(initial)`, `Cell.Constant(value)`.

**F# offers two spellings of most operations.** There are qualified module functions —
`Stream.map`, `Cell.listen`, `StreamSink.send` — and a set of suffixed aliases in an
`[<AutoOpen>]` module, so `open SodaFlow.FSharp` alone gives you `mapS`, `listenC`, `sendS`,
`sinkS`. The suffix names the type the function operates on: `S` for stream, `C` for cell,
`B` for behavior, `L` for listener. They are the same functions; pick whichever reads better
and stay consistent. Some functions have no alias and are spelled only the qualified way;
[F# and the API reference](fsharp-api.md) lists them.

**In F#, the functions and the types are in different namespaces.** The modules and the aliases
are in `SodaFlow.FSharp`, the name of the package. The types they work on, such as `Stream<'T>`,
`Cell<'T>`, and `StreamSink<'T>`, are in `SodaFlow`, the namespace that C# uses. Code that only
calls functions needs `open SodaFlow.FSharp`, as in the program above. Add `open SodaFlow` when
you write a type name. The F# add-on packages follow the same rule: for example,
`SodaFlow.FSharp.Collections` holds the functions, and `SodaFlow.Collections` holds the types.

## Build your graph inside a transaction

The example above is small enough not to care, but as soon as a graph is more than a couple of
operations, construct it — and attach its listeners — inside a single `Transaction.Run`:

```csharp
Cell<Report> report = Transaction.Run(() =>
{
    // build the graph, attach listeners
    ...
});
```

Built outside one, a graph is built across a series of implicit transactions, one per
operation, and a firing that occurs between two of them is simply lost. `Values` makes this
easy to hit: the stream fires during the transaction in which it was *obtained*, so obtaining
it outside an explicit transaction spends that firing before anything is listening. You still
get every later change, which is what makes the omission easy to miss.

See [Transactions](transactions.md).

## Next

- [Transactions](transactions.md) — why graph construction belongs inside `Transaction.Run`.
- [Core concepts](concepts.md) — what streams, cells, behaviors and transactions actually mean.
- [Operation reference](operations.md) — every operation, in both languages.
- [Cookbook](cookbook.md) — recipes for common problems.
- [Listener lifetimes](lifetimes.md) — when to hold a listener and when to dispose it.
- [Asynchronous work](async.md) — running tasks from a stream without breaking the model.
- [Data binding](bindable.md) — exposing a graph to XAML as properties and commands.
- [Reactive collections](collections.md) — a large keyed collection behind a few bound rows.
- [Maybe, Either and Unit](functional.md) — the functional vocabulary the C# API uses throughout.
- [Sample applications](samples.md) — complete WPF and Avalonia apps to read end to end.
