# Samples

Each application here is built twice — once in WPF and once in Avalonia — over one shared view
model that knows about neither. Counter has a third head, on .NET Framework. FSharpCounter is the
exception: it is Counter with its view model written in F#, and it has one head, in Avalonia.

| Sample | Libraries it uses | What it shows |
| --- | --- | --- |
| [Counter](Counter) | `SodaFlow`, `SodaFlow.Bindable.ObjectModel` | The whole idea on one screen |
| [Search](Search) | those two plus `SodaFlow.Async` | Search-as-you-type against a slow service |
| [Bounce](Bounce) | `SodaFlow`, `SodaFlow.Bindable.ObjectModel` | Continuous time: motion as a function of `Time` |
| [Accounts](Accounts) | those two plus `SodaFlow.Collections` | A large keyed collection behind a paged list |
| [FSharpCounter](FSharpCounter) | `SodaFlow.FSharp`, `SodaFlow.FSharp.Bindable.ObjectModel` | Counter, with an F# view model |

Each sample is a folder with its own solution. Open the one beside the sample —
`Counter/SodaFlow.Samples.Counter.slnx`, `Search/SodaFlow.Samples.Search.slnx`,
`Bounce/SodaFlow.Samples.Bounce.slnx`, `Accounts/SodaFlow.Samples.Accounts.slnx`, or
`FSharpCounter/SodaFlow.Samples.FSharpCounter.slnx` — and run a head.

Search and Accounts are a deliberate pair. Search binds its results to one cell that holds the
whole list, which rebuilds every row on every change. That is right for Search, whose results are
one answer that changes as a whole, and wrong for Accounts, where almost every account is one that
nobody is looking at, so Accounts uses a reactive collection. [What to
watch](Accounts/README.md#what-to-watch) in the Accounts README shows the difference.

## Layout

Each sample has a view model project and one or more heads. Counter has a head for each UI framework:

```
Counter/
  SodaFlow.Samples.Counter.ViewModels/         netstandard2.0  - the FRP graph. No UI reference.
  SodaFlow.Samples.Counter.ViewModels.Tests/   net10.0         - tests of the graph, with no UI thread
  SodaFlow.Samples.Counter.Wpf/                net10.0-windows - XAML and about ten lines of C#
  SodaFlow.Samples.Counter.Wpf.NetFramework/   net481          - the same, on .NET Framework
  SodaFlow.Samples.Counter.Avalonia/           net10.0         - the same, in Avalonia
```

Counter is the one with an extra head. Its view model stays on `netstandard2.0`, which is what
lets a .NET Framework 4.8.1 copy of the WPF head reference it unchanged. Both still compile as
C# 14: the language version is a compiler setting, and the code uses nothing that needs a newer
runtime.

Search, Bounce, and Accounts share one shape: a `net10.0` view model, a `net10.0-windows` WPF head,
and a `net10.0` Avalonia head, all at C# 14. Accounts adds a `net10.0` benchmarks project beside
them, which measures the drain of its collection.

FSharpCounter has an F# view model on `netstandard2.0` and a C# Avalonia head on `net10.0` that binds
to the F# interface.

Every sample also has a test project on `net10.0` beside its view model, which tests the graph with no
UI thread. A view model takes its scheduler, its clock, and its slow service from whoever builds it,
so a test gives it ones that it controls.

The split is the point. A SodaFlow view model is built from cells, streams, and bindables, none of
which come from a UI framework, so the view model project targets a framework with no platform in
it - `netstandard2.0` for Counter and FSharpCounter, `net10.0` for the others - and references no
UI package at all. If it ever needed one to compile, the claim would be empty.

Read the view model first. The two heads are almost entirely XAML, and reading them side by side
shows how little of an application has to know which framework it is running on.

## Two things that trip people up

**Bind to `SomeProperty.Value`, not `SomeProperty`.** A bindable property is an object that raises
`PropertyChanged` for `"Value"`. Binding to the property itself shows a type name. Commands are
the exception: they are `ICommand` implementations, so `Command="{Binding Reset}"` is correct.

**WPF needs `UpdateSourceTrigger=PropertyChanged` on a two-way `TextBox`.** Without it WPF writes
the source only when the box loses focus, so nothing reaches the graph while the user types.
Avalonia writes on every keystroke by default. The Search sample shows both.

## They reference packages, not the source next door

Every sample takes its dependencies from nuget.org, at a pinned version, exactly as an
application outside this repository would:

```xml
<PackageReference Include="SodaFlow" Version="6.1.1" />
<PackageReference Include="SodaFlow.Async" Version="6.1.1" />
<PackageReference Include="SodaFlow.Bindable.ObjectModel" Version="5.1.1" />
```

That is Search. Counter and Bounce take the first and the third. Accounts takes `SodaFlow`,
`SodaFlow.Collections` 3.1.1, and `SodaFlow.Bindable.ObjectModel`. FSharpCounter takes the F#
packages: `SodaFlow.FSharp` 6.1.1 and `SodaFlow.FSharp.Bindable.ObjectModel` 5.0.1.

Project references into `src/` would have been easier to set up and worse to live with: a sample
would then break the moment anyone changed a library API, and it would break in whatever branch
that work was happening in. Pinning to released versions means a sample moves when someone
deliberately bumps the version here, and until then it keeps demonstrating a combination that is
actually installable.

It also means the samples are a real test of the published packages rather than of the working
tree, which is the only place a mistake in the package metadata itself will show up.
