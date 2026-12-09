---
title: Sample applications
---

# Sample applications

The applications in [`samples/`](https://github.com/MorseCode-Software/SodaFlow/tree/main/samples) in the repository are each built twice — once in
WPF and once in Avalonia — over one shared view model that knows about neither. Counter is built a
third time, on .NET Framework. FSharpCounter is Counter with its view model written in F#, and it
has one head, in Avalonia.

| Sample | Uses | What it shows |
| --- | --- | --- |
| [Counter](https://github.com/MorseCode-Software/SodaFlow/tree/main/samples/Counter) | `SodaFlow`, `SodaFlow.Bindable.ObjectModel` | The whole idea on one screen |
| [Search](https://github.com/MorseCode-Software/SodaFlow/tree/main/samples/Search) | those two plus `SodaFlow.Async` | Search-as-you-type against a slow service |
| [Bounce](https://github.com/MorseCode-Software/SodaFlow/tree/main/samples/Bounce) | `SodaFlow`, `SodaFlow.Bindable.ObjectModel` | Continuous time: motion as a function of `Time` |
| [Accounts](https://github.com/MorseCode-Software/SodaFlow/tree/main/samples/Accounts) | those two plus `SodaFlow.Collections` | A large keyed collection behind a paged list |
| [FSharpCounter](https://github.com/MorseCode-Software/SodaFlow/tree/main/samples/FSharpCounter) | `SodaFlow.FSharp`, `SodaFlow.FSharp.Bindable.ObjectModel` | Counter, with an F# view model |

Each is a folder with its own solution: open `Counter/SodaFlow.Samples.Counter.slnx`,
`Search/SodaFlow.Samples.Search.slnx`, `Bounce/SodaFlow.Samples.Bounce.slnx`,
`Accounts/SodaFlow.Samples.Accounts.slnx`, or `FSharpCounter/SodaFlow.Samples.FSharpCounter.slnx`
and run a head.

## Why the view model is its own project

Each sample has a view model holding the FRP graph, targeting a framework with no platform in it,
and UI heads that are almost entirely XAML.

```
Counter/
  SodaFlow.Samples.Counter.ViewModels/         netstandard2.0  - the graph. No UI reference.
  SodaFlow.Samples.Counter.Wpf/                net10.0-windows - XAML and about ten lines of C#
  SodaFlow.Samples.Counter.Wpf.NetFramework/   net481          - the same, on .NET Framework
  SodaFlow.Samples.Counter.Avalonia/           net10.0         - the same, in Avalonia
```

Counter's view model stays on `netstandard2.0`, which is what lets a .NET Framework 4.8.1 copy of
its WPF head reference it unchanged. Both still compile as C# 14: the language version is a
compiler setting, and the code uses nothing that needs a newer runtime. Search, Bounce and Accounts
have one head per framework on .NET 10: a `net10.0` view model, a `net10.0-windows` WPF head and a
`net10.0` Avalonia head, all at C# 14. FSharpCounter has an F# view model on `netstandard2.0`, F#
tests of its graph, and a C# Avalonia head that binds to the F# interface.

The split is the point rather than an accident of layout. A SodaFlow view model is built from
cells, streams and bindables, none of which come from a UI framework, so the view model project
can reference no UI package at all. If it needed one in order to compile, the claim would be
empty. Read the view model first; reading the two heads side by side shows how little of an
application has to know which framework it is running on.

## What each one is for

**Counter** is the smallest thing that is still a real application: a number, three buttons, and
a Reset that enables itself. The interesting part is what is absent — no `count` field, no
`OnPropertyChanged("Count")`, and nothing that has to remember to re-check whether Reset should
be enabled. Each button contributes a *function of the current count* rather than a number,
which is what lets Reset join the same stream as the other two.

**FSharpCounter** is the same counter with its view model in F#. The view model is an object
expression that `CounterViewModel.create` returns, and its interface is declared in F#, because the
F# bindable package has its own `IBindableAction`. Its tests build the view model with
`BindingScheduler.Immediate` and click its commands, which is how an F# view model is tested without
a UI thread.

**Search** is search-as-you-type against a deliberately slow service — the case that is
genuinely awkward to write by hand, and the only one that needs `SodaFlow.Async`. It is built
around the bugs that are *not* reachable in it: an older reply overwriting a newer one, a
spinner that never stops because a canceled request never decremented a counter, and a stale
error left on screen after a later search succeeded. See
[Asynchronous work](async.md) for the mechanism.

**Bounce** is balls bouncing in a box, and the only one about
[`Behavior<T>`](time.md) rather than about cells and streams. A ball's position is a function of
time rather than a number something keeps updating, which has two consequences worth seeing: the
instant it reaches a wall is a root of the quadratic, solved in advance and scheduled with `At`
rather than noticed by a frame; and the views hold no positions at all, asking where things are
once per frame and drawing them there. Its scenes run from one ball on one axis, through
balls that can be picked up and thrown — where `SwitchB` chooses between following the pointer and
following physics — to balls that ricochet off each other, which is the one scene whose flights
cannot be solved a ball at a time.

It is worth seeing which half of it binds and which does not. The balls bind to nothing: they are
behaviors, read by sampling, and a behavior has no changes to raise `PropertyChanged` about. Which
scene is selected is an ordinary changing value, so it is an ordinary cell exposed as an ordinary
two-way bindable property — which is what lets the summary above the tabs be a function of the
selection, and lets the view model change the tab rather than only learn about it.

**Accounts** is a hundred thousand of them behind a page of six, and the one about
[reactive collections](collections.md). What it exists to show is one sentence with a cost attached:
an edit reaches the rows bound to it rather than the rows beside them, so paying into an account
moves that row's balance and rebuilds neither the list nor its neighbors — even under a sort that
could have carried the account somewhere else. The contrast with Search is deliberate rather than
incidental. Binding a list of rows to one cell holding the whole list rebuilds every row on every
edit, which is right for Search, whose results genuinely are one answer that changes as a whole, and
wrong here, where almost every account is one nobody is looking at.

Sorting shows the other half of the idea. All but one of its orders are projected from the *identity*
half of an account, which no edit can change, so under those a deposit moves a balance and cannot
move a row — and the collection knows that rather than being told it, because the selector is handed
the identity and never the state. The last sorts on the balance, which is the half that moves, so
that is where a deposit can re-file a row. Switching between them with the same button is the whole
demonstration.

## Two things that trip people up

See [Data binding](bindable.md) for the full model.

**Bind to `SomeProperty.Value`, not `SomeProperty`.** A bindable property is an object that
raises `PropertyChanged` for `"Value"`; binding to the property itself shows a type name.
Commands are the exception — they are `ICommand` implementations, so `Command="{Binding Reset}"`
is correct.

**WPF needs `UpdateSourceTrigger=PropertyChanged` on a two-way `TextBox`.** Without it WPF
writes the source only when the box loses focus, so nothing reaches the graph while the user
types. Avalonia writes on every keystroke by default. The Search sample shows both.

## They reference packages, not the source next door

Every sample takes its dependencies from nuget.org at a pinned version, exactly as your application
would, rather than from the source beside it in the repository. The project file of each view model
names the versions it uses.
