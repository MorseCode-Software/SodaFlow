<h1><img src="logo/SodaFlowWithText.png" alt="SodaFlow" width="360"></h1>

[![Build status](https://github.com/MorseCode-Software/SodaFlow/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/MorseCode-Software/SodaFlow/actions/workflows/build.yml)
[![Coverage Status](https://coveralls.io/repos/github/MorseCode-Software/SodaFlow/badge.svg)](https://coveralls.io/github/MorseCode-Software/SodaFlow)
[![Total Downloads](https://img.shields.io/nuget/dt/SodaFlow.svg)](http://www.nuget.org/packages/SodaFlow/)
[![Latest Stable Version](https://img.shields.io/nuget/v/SodaFlow.svg)](http://www.nuget.org/packages/SodaFlow/)

Functional Reactive Programming for .NET, in C# and F#.

SodaFlow gives you composable primitives: `Stream` for discrete events, `Cell` for values that
change over time, and `Behavior` for values defined at every instant.  It also provides a
transaction system that guarantees every derived value updates atomically and in dependency order.
This means that there are no glitches, no ordering bugs, and no manual subscription bookkeeping.

## Packages

| C# Package | F# Package | Contents |
| --- | --- | --- |
| `SodaFlow`<br>[![Latest Stable Version](https://img.shields.io/nuget/v/SodaFlow.svg)](http://www.nuget.org/packages/SodaFlow/) | `SodaFlow.FSharp`<br>[![Latest Stable Version](https://img.shields.io/nuget/v/SodaFlow.FSharp.svg)](http://www.nuget.org/packages/SodaFlow.FSharp/) | The core FRP library. |
| `SodaFlow.Functional`<br>[![Latest Stable Version](https://img.shields.io/nuget/v/SodaFlow.Functional.svg)](http://www.nuget.org/packages/SodaFlow.Functional/) | N/A | `Maybe`, `Either`, and `Unit` used across the C# API. |
| `SodaFlow.Async`<br>[![Latest Stable Version](https://img.shields.io/nuget/v/SodaFlow.Async.svg)](http://www.nuget.org/packages/SodaFlow.Async/) | `SodaFlow.FSharp.Async`<br>[![Latest Stable Version](https://img.shields.io/nuget/v/SodaFlow.FSharp.Async.svg)](http://www.nuget.org/packages/SodaFlow.FSharp.Async/) | `async`/`Task` integration. |
| `SodaFlow.Bindable.ObjectModel`<br>[![Latest Stable Version](https://img.shields.io/nuget/v/SodaFlow.Bindable.ObjectModel.svg)](http://www.nuget.org/packages/SodaFlow.Bindable.ObjectModel/) | `SodaFlow.FSharp.Bindable.ObjectModel`<br>[![Latest Stable Version](https://img.shields.io/nuget/v/SodaFlow.FSharp.Bindable.ObjectModel.svg)](http://www.nuget.org/packages/SodaFlow.FSharp.Bindable.ObjectModel/) | Bindable support for XAML UIs. |
| `SodaFlow.Collections`<br>[![Latest Stable Version](https://img.shields.io/nuget/v/SodaFlow.Collections.svg)](http://www.nuget.org/packages/SodaFlow.Collections/) | `SodaFlow.FSharp.Collections`<br>[![Latest Stable Version](https://img.shields.io/nuget/v/SodaFlow.FSharp.Collections.svg)](http://www.nuget.org/packages/SodaFlow.FSharp.Collections/) | Large keyed collections with per-item observation. |

All libraries target `net472`, `net6.0`, `net8.0`, and `netstandard2.0`. The `net8.0` builds of the C# libraries are marked as compatible with trimming and native AOT.

NOTE: `SodaFlow.Functional` is only needed by the C# libraries, as it provides types that are built-in to F#.  Whereas C# uses `Maybe`, `Either`, and `Unit` from this package,
the F# libraries simply use the built-in types `option`, discriminated unions, and `unit` respectively.

## Building

```
dotnet build src/SodaFlow.slnx
dotnet test  src/CSharp/SodaFlow.Tests/SodaFlow.Tests.csproj
```

A test project runs its tests on each framework it targets. To run them on one framework, name the
project and the framework:

```
dotnet test --project src/CSharp/SodaFlow.Tests/SodaFlow.Tests.csproj -f net6.0
```

Give `-f` with a project and not with the solution. Not every test project targets every framework:
the analyzer tests target .NET 10 only, so `dotnet test --solution src/SodaFlow.slnx -f net6.0` stops
with a build error before any test runs.

The full CI build — restore, build, test, test again with coverage, pack, inspect — lives in `build.cake` and
runs locally with `dotnet tool restore && dotnet cake`. GitHub Actions runs the same targets; see
`.github/workflows/build.yml`.

A pull request that changes the loop analyzer is also timed against the analyzer on its base
branch, on several runners at once, and fails if the analyzer got slower by the median of those
runners; see `.github/workflows/analyzer-timing.yml`. To run the comparison on one machine locally,
use `dotnet cake --target=Time-Analyzer --baseline=origin/main`. It takes several minutes, and its
numbers are only meaningful on an otherwise idle machine. One machine can disagree with the median by
a few points, so a local result close to the limit does not settle what CI will decide.

## Documentation

The documentation is published at
[morsecode-software.github.io/SodaFlow](https://morsecode-software.github.io/SodaFlow/),
where it is browsable without building anything: the guides under **Docs**, and the
generated **API Reference**.

It is generated with DocFX from `docs/`. To build and serve it locally, follow
[docs/README.md](docs/README.md): DocFX is a local tool of this repository, and the analyzer has to
be built before the site.

## Contributing

To work on SodaFlow itself, read [CONTRIBUTING.md](CONTRIBUTING.md). It covers how parts of the
libraries work inside, how they are tested, and how the packages are released.

## License and attribution

SodaFlow is BSD 3-Clause licensed. See [LICENSE](LICENSE).

SodaFlow is derived from [Sodium](https://github.com/SodiumFRP/sodium), the
Functional Reactive Programming library by Stephen Blackheath and Anthony
Jones, and began as that project's .NET implementation. It retains the full
commit history of that implementation, back to the original C# port in 2014.

SodaFlow implements Sodium's **denotational semantics** unchanged. The formal
specification and its executable Haskell reference are vendored under
`denotational/` (Copyright (c) 2015 Stephen Blackheath, separately licensed —
see `denotational/LICENSE`), and `DenotationalSemanticsTests` asserts
conformance with a matching set of tests in C# and in F#.

Sodium is Copyright (c) 2012-2015 Stephen Blackheath and Anthony Jones. The
BSD 3-Clause license covering it applies to SodaFlow as well, and the LICENSE
file must be retained in all source and binary redistributions. See
[NOTICE](NOTICE) for the full derivation and third-party components.

SodaFlow is not endorsed by, affiliated with, or sponsored by the Sodium
authors or project.

If you want the theory rather than the API, Blackheath and Jones' book
[*Functional Reactive Programming*](https://www.manning.com/books/functional-reactive-programming)
(Manning) is the long-form treatment, and its concepts map directly onto this
library.
