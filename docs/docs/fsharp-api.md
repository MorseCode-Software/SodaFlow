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
