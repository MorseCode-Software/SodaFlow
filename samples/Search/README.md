# Search

Search-as-you-type against a deliberately slow service. This is the case that is genuinely awkward
to write by hand, which is why it is the sample that uses the core, the async library, and the
bindable layer together.

Type a city. Type `fail` to see the error path. Type quickly to see one search supersede another.

## The bugs that are not here

Typing faster than the service responds means several searches are outstanding at once. The
familiar failures are:

- an older reply arriving last and overwriting a newer one
- a spinner that never stops, because a canceled request never decremented a counter
- a stale error left on screen after a later search succeeded

None of them are reachable in
[`SearchViewModel.cs`](SodaFlow.Samples.Search.ViewModels/SearchViewModel.cs):

- `AsyncConcurrencyStrategy.SwitchLatest()` means a superseded search can never publish
- `IsRunning` is derived from the pipeline, not counted, so there is no `+= 1` to get out of step
- the error is cleared by the same stream that starts a search, so it cannot outlive its request

```csharp
Cell<string> error = failed
    .Map(e => e.Message)
    .OrElse(searches.MapTo(string.Empty))
    .Hold(string.Empty);
```

## Cancellation

`Catalog.SearchAsync` honors its `CancellationToken`. That is what makes Cancel — and
supersession — stop work rather than merely discard its result. An operation that ignores the
token still runs to completion; canceling then only means nothing is published.

## Exceptions with no caller

A failed search goes to the `failed` stream, which the screen shows. `MapAsync` also takes a
`handleException`, for an exception that has no caller to go to and that `failed` cannot take. A
throw from it would end the process, so `SearchViewModel.Create` takes it from its caller, and each
head passes a handler that logs the exception with `Trace.TraceError`.

Run either `SodaFlow.Samples.Search.Wpf` or `SodaFlow.Samples.Search.Avalonia`.
