---
title: F# and the API reference
---

# F# and the API reference

This site has no generated API reference for the F# packages. Every public module, type, and
function in them carries `///` documentation, with a summary, its parameters, its return value,
and remarks, and your editor shows it as you write.

## What to read instead

The F# surface is covered in the conceptual pages, which show C# and F# side by side —
start with [Getting started](getting-started.md). Beyond that, the source is short, documented and
readable: one file per type under `src/FSharp/SodaFlow.FSharp`.

Most operations have two spellings:

```fsharp
// Qualified module functions.
let c = s |> Stream.hold 0
let l = c |> Cell.listen (printfn "%d")

// Suffixed aliases, from the [<AutoOpen>] module in Shorthand.fs.
let c = s |> holdS 0
let l = c |> listenC (printfn "%d")
```

The suffix names the type operated on — `S` stream, `C` cell, `B` behavior, `L` listener,
`T` transaction. `Shorthand.fs` is the single file listing the aliases, and it doubles as an
index of most of the F# API.

Some functions have no alias and are spelled only the qualified way: the whole `Operational`
module, `Cell.orElseStreams` and `Cell.mergeStreams`, `LazySample.map` and `LazySample.lift2` to
`lift8`, `Listener.empty`, `Listener.fromList`, `Listener.fromSeq`, and `Listener.append`, and
`Transaction.postWithFailureHandler`. For those, read the module's own file.

## Combining cells with a cell expression

A `cell` expression combines cells, as the `lift` functions do. Each value stands beside its cell:

```fsharp
let widthCell = sinkC 2
let heightCell = sinkC 3

let areaCell =
    cell {
        let! width = widthCell
        and! height = heightCell
        return width * height
    }
```

This is the same cell as `(widthCell, heightCell) |> lift2C (fun width height -> width * height)`.
When both inputs change in one transaction, `areaCell` updates once. What comes after the cells is
the function of the lift, so keep it pure. An expression can take more than eight cells, which is the
most that a `lift` function takes.

Write `and!`, not a second `let!`. A second `let!` could use the value of the first one to choose its
cell. That is a [switch](switch.md), and an expression does not make one. The compiler refuses it with
FS0708: "This control construct may only be used if the computation expression builder defines a
'Bind' method". Write the switch with `switchC`:

```fsharp
let isMetricCell = sinkC true
let metersCell = sinkC 2.0
let feetCell = sinkC 6.5

let lengthCell =
    isMetricCell
    |> mapC (fun isMetric -> if isMetric then metersCell else feetCell)
    |> switchC
```
