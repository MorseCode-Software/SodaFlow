---
title: Which package do I install?
---

# Which package do I install?

SodaFlow ships a package per language surface, per add-on, and per shared core. Most people
install only the package for their language directly.

## The short answer

| You write | Install | And that is it |
| --- | --- | --- |
| C# | `SodaFlow` | Pulls in `SodaFlow.Core` and `SodaFlow.Functional` automatically. |
| F# | `SodaFlow.FSharp` | Pulls in `SodaFlow.Core` automatically. |

Add an async package **only** if you need to run `Task`-based work from a stream — see
[Asynchronous work](async.md). Add a bindable package **only** if you are writing a UI
view model and want cells and streams to reach XAML as `INotifyPropertyChanged`
properties and `ICommand`s — see [Data binding](bindable.md). Add a collections package
**only** if you have a large keyed collection and want to observe individual items without
every observer waking for every edit — see [Reactive collections](collections.md). Add a
testing package **only** to a test project, for a timer system that the test moves by hand and a
recorder of streams and cells — see [Time and timers](time.md#testing).

| You also need | Install |
| --- | --- |
| `MapAsync` or `ListenAsync` in C# | `SodaFlow.Async` |
| `MapAsync` or `ListenAsync` in F# | `SodaFlow.FSharp.Async` |
| Data binding in C# | `SodaFlow.Bindable.ObjectModel` |
| Data binding in F# | `SodaFlow.FSharp.Bindable.ObjectModel` |
| Reactive collections in C# | `SodaFlow.Collections` |
| Reactive collections in F# | `SodaFlow.FSharp.Collections` |
| A test clock and a recorder in C# | `SodaFlow.Testing` |
| A test clock and a recorder in F# | `SodaFlow.FSharp.Testing` |

## The full list

| Package | Assembly | Install directly? |
| --- | --- | --- |
| `SodaFlow` | `SodaFlow` | **Yes**, for C#. |
| `SodaFlow.FSharp` | `SodaFlow.FSharp` | **Yes**, for F#. |
| `SodaFlow.Core` | `SodaFlow.Core` | No — a dependency of both of the above. |
| `SodaFlow.Functional` | `SodaFlow.Functional` | Rarely — a dependency of `SodaFlow`. |
| `SodaFlow.Async` | `SodaFlow.Async` | Only if you need `MapAsync` or `ListenAsync` in C#. |
| `SodaFlow.FSharp.Async` | `SodaFlow.FSharp.Async` | Only if you need `MapAsync` or `ListenAsync` in F#. |
| `SodaFlow.Async.Core` | `SodaFlow.Core.Async` | No — a dependency of both async packages. |
| `SodaFlow.Bindable.ObjectModel` | `SodaFlow.Bindable.ObjectModel` | Only for data binding in C#. |
| `SodaFlow.FSharp.Bindable.ObjectModel` | `SodaFlow.FSharp.Bindable.ObjectModel` | Only for data binding in F#. |
| `SodaFlow.Bindable.ObjectModel.Core` | `SodaFlow.Core.Bindable.ObjectModel` | No — a dependency of both bindable packages. |
| `SodaFlow.Collections` | `SodaFlow.Collections` | Only for reactive collections in C#. |
| `SodaFlow.FSharp.Collections` | `SodaFlow.FSharp.Collections` | Only for reactive collections in F#. |
| `SodaFlow.Collections.Core` | `SodaFlow.Core.Collections` | No — a dependency of both collections packages. |
| `SodaFlow.Testing` | `SodaFlow.Testing` | Only in a C# test project. |
| `SodaFlow.FSharp.Testing` | `SodaFlow.FSharp.Testing` | Only in an F# test project. |

## How `SodaFlow` and `SodaFlow.Core` fit together

`SodaFlow.Core` is the engine. It declares the types you actually hold — `Stream<T>`,
`Cell<T>`, `Behavior<T>`, `IListener`, `LazySample<T>` — and it is language-neutral.

`SodaFlow` and `SodaFlow.FSharp` are the language surfaces over that engine. C# gets extension
methods and static factory classes; F# gets modules of curried, pipeline-friendly functions. Both
work on the *same* core types, so a `Stream<T>` created in a C# library can be consumed by F# code
and the other way around.

Do not reference `SodaFlow.Core` on its own: it has the types but not the operations on them,
which the language surfaces supply.

`SodaFlow.Functional` is a separate concern: it holds `Maybe<T>`, `Either<T1,T2>` and `Unit`,
the small functional vocabulary the C# API needs and C# does not ship with. It has no FRP in
it and can be used on its own. `SodaFlow.FSharp` does not depend on it: the F# API uses F#'s own
`option`, `Result`, and `unit`. In the same way, `SodaFlow.Collections` uses `Maybe<T>` and
`SodaFlow.FSharp.Collections` uses `option`, so the F# package brings no `Maybe<T>` with it.

## The bindable object model

The bindable packages are the bridge to XAML. A cell or a sink goes in, and what comes out is
an object that raises `INotifyPropertyChanged` for its `Value` property, or an `ICommand`, so
WPF and Avalonia can bind to a SodaFlow graph without either side knowing about the other.

Every bindable comes from an `IBindableFactory`, which holds the scheduler that all of them use.

| You have | You call (C# and F#) | You bind to |
| --- | --- | --- |
| `Cell<T>` | `CreateOneWay` | `IOneWayBindableValue<T>` — read-only |
| `CellSink<T>`, or a `Cell<T>` plus a `StreamSink<T>` | `CreateTwoWay` | `ITwoWayBindableValue<T>` — reads and writes |
| `StreamSink<T>` | `CreateBindableAction` | `IBindableAction` — an `ICommand` |

Bind to `SomeProperty.Value`, not `SomeProperty`: a bindable value is an object whose `Value`
changes, not the value itself. Bindable actions are the exception, being `ICommand`
implementations already.

Updates reach the UI through the `IBindingScheduler` the factory was built with. Build one
factory at startup, on the UI thread, with `SynchronizationContextBindingScheduler.Capture()`,
and hand it to each view model; the thread a view model is built on then changes nothing.
There is no process-wide default and no fallback. `BindingScheduler.Immediate` runs handlers on
the calling thread, for tests and headless hosts: at once with no transaction open, or as soon
as the open transaction ends. A notification that a handler causes waits until that handler
returns, as on a dispatcher.

## Versioning

Each package has its own version, and a release of one leaves the others where they were. Do not
expect the version numbers to move together — they are not meant to.

Independent numbering does not mean the packages are independently *installable*, though. Every
wrapper — `SodaFlow` and `SodaFlow.FSharp`, and the async, bindable, and collections packages —
works only with the core packages under it in the major version it was built against, even where
no public API differs. Upgrade a wrapper and the core packages under it together. When the
wrappers move to a new core, the whole group takes a major version together.
A package depends on each SodaFlow package it uses from the version it was built against up to,
but not including, that package's next major, so a wrapper built against 6.1.0 of a dependency
declares `[6.1.0, 7.0.0-0.0)`. The `-0.0` keeps out the prereleases of 7.0.0 too, which NuGet sorts
before 7.0.0. That bound is a SemVer 2.0.0 version, so these packages need NuGet 4.3.0 or later.
A prerelease of a package accepts only the prerelease that it was built with, such as
`[7.0.0-beta.1]`, so move all the SodaFlow packages of a project to the next prerelease together.
NuGet never resolves past that bound on its own. A project that references a newer major directly,
or a prerelease of it, still gets it, with warning NU1608, which a build that treats warnings as
errors fails on. To move a project from the 5.x packages, see
[Upgrading to 6.0](upgrading.md).

## Supported frameworks

Every package multi-targets `net472`, `net6.0`, `net8.0`, and `netstandard2.0`. A project on .NET 8
or later gets the `net8.0` build, and a project on .NET 6 or .NET 7 gets the `net6.0` build.

### Trimming and native AOT

The `net8.0` builds of the C# packages are marked as compatible with trimming and native AOT. The
other builds aren't marked.

The F# packages aren't marked, and a native AOT publish that roots the F# packages reports
warnings inside FSharp.Core.

The trim and AOT analyzers can't see everything the native AOT compiler checks. Where a generic
type nests inside itself with no limit that the compiler can prove, the compiler reports IL3054,
and that code can throw at run time. So read the output of your own native AOT publish for IL3054,
and treat that warning as an error.

For a faster native AOT publish, sort a [view](collections.md#views) by as few different value
types as you can, with `SortBy` and `ThenBy` together. A selector can return an enum as an `int`,
for example.

A publish that roots a whole assembly is a different matter. Rooting `SodaFlow.Core` with
`TrimmerRootAssembly` still reports IL3054, because it makes the compiler build every method of
every generic type, including combinations that no app calls.
