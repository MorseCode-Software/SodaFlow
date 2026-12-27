# FSharpCounter

[Counter](../Counter), with its view model written in F#: a number, three buttons, and a Reset that
enables itself.

Read [`CounterViewModel.fs`](SodaFlow.Samples.FSharpCounter.ViewModels/CounterViewModel.fs). The
graph is the same as in the C# sample. Each button contributes a function of the current count, and
the count is a fold over those functions:

```fsharp
let editsStream =
    orElseAllS
        [ incrementStreamSink |> mapToS (fun n -> n + 1)
          decrementStreamSink |> mapToS (fun n -> n - 1)
          resetStreamSink |> mapToS (fun _ -> 0) ]

let countCell = editsStream |> accumS 0 (fun edit n -> edit n)
```

The label and whether Reset is enabled are both functions of `countCell`, so they cannot disagree.

Two things differ from the C# sample, and both are about F# rather than about the graph:

- The view model is an object expression returned by `CounterViewModel.create`, not a class with a
  private constructor. It has no members other than those of its interface, and nothing can build
  it except `create`.
- The interface, `ICounterViewModel`, is declared in F#. It cannot be the C# Counter's interface,
  because the F# bindable package has its own `IBindableAction`, whose firings are `unit`.

The solution has three projects:

```
SodaFlow.Samples.FSharpCounter.ViewModels/         netstandard2.0 - F#. The graph. No UI reference.
SodaFlow.Samples.FSharpCounter.ViewModels.Tests/   net10.0        - F#. Tests of the graph.
SodaFlow.Samples.FSharpCounter.Avalonia/           net10.0        - C#. XAML bound to the F# interface.
```

The tests build the view model with `BindingScheduler.Immediate`, click its commands, and read
its bindables, so they need no UI thread. Run them with
`dotnet run --project SodaFlow.Samples.FSharpCounter.ViewModels.Tests`.

The head is the Avalonia head of the C# Counter, bound to the F# interface. From C#, the F# module
`CounterViewModel` is a static class, and `create` is a static method on it.
