---
title: Asynchronous work
---

# Asynchronous work

SodaFlow's model is synchronous and atomic: a transaction runs to completion and everything
settles. A `Task` does not fit that shape. `MapAsync` is the bridge — it runs asynchronous work
in response to stream firings and feeds the outcome back in as ordinary streams.

It lives in a separate package; see [Which package do I install?](packages.md).

```bash
dotnet add package SodaFlow.Async
```

## The shape of it

# [C#](#tab/csharp)

```csharp
using SodaFlow;
using SodaFlow.Async;

StreamSink<string> queriesStreamSink = Stream.CreateSink<string>();

AsyncPipeline<string, SearchResult> searches = queriesStreamSink.MapAsync(
    handleException: ReportUnhandled,
    operation: (query, token) => SearchAsync(query, token),
    strategy: AsyncConcurrencyStrategy.SwitchLatest());

Stream<SearchResult> foundStream = searches.ResultsStream;
Stream<string> messagesStream =
    searches.ErrorsStream.Map(failure => $"The search for {failure.Input} failed: {failure.Exception.Message}");
```

# [F#](#tab/fsharp)

```fsharp
open SodaFlow.FSharp
open SodaFlow.FSharp.Async

let queriesStreamSink = sinkS<string> ()

let searches =
    queriesStreamSink
    |> mapAsyncS reportUnhandled (fun query token -> searchAsync query token) (switchLatestStrategy ())

let foundStream = searches.ResultsStream

let messagesStream =
    searches.ErrorsStream
    |> mapS (fun failure -> $"The search for {failure.Input} failed: {failure.Exception.Message}")
```

---

You supply the source stream, a handler for the rare exception that `ErrorsStream` cannot give, the
operation itself, and a concurrency strategy. The operation gets the input and a cancellation token,
and returns a `Task`. The pipeline gives you two streams: `ResultsStream` has each successful value,
in completion order, and `ErrorsStream` has each failure, with the `Input` that failed and its
`Exception`. Nothing throws into the transaction.

A second form of `MapAsync` sends to two sinks that you make. Use it for a result that contains part
of a SodaFlow graph; see [Building a result in the
transaction](#building-a-result-in-the-transaction).

A result is not always on `results` when the task of its operation completes. While another thread
runs a transaction, the result can wait for it and arrive a moment later, on a thread-pool thread.
So don't read a result right after you complete a task, for example with
`TaskCompletionSource.SetResult` in a test: listen to `results`, or await the task of `Execute`.

### Keep the status

`MapAsync` returns the pipeline, which is also its status and the handle that stops it. The pipeline
runs while you hold it, or anything you made from its streams and cells, such as a
listener or a cell, and while an operation is in flight. When nothing holds it, the next garbage
collection stops it, as it stops a listener that you dropped. So keep it in a field of the object
that owns it, and dispose it with that object:

```csharp
public sealed class SearchViewModel : IDisposable
{
    private readonly AsyncPipeline<string, SearchResult> searches;

    public SearchViewModel(Stream<string> queriesStream) =>
        this.searches = queriesStream.MapAsync(
            handleException: ReportUnhandled,
            operation: SearchAsync,
            strategy: AsyncConcurrencyStrategy.SwitchLatest());

    public void Dispose() => this.searches.Dispose();
}
```

In C#, the analyzer in the `SodaFlow` package reports a pipeline that nothing holds as `SF2001`, the
rule for a dropped listener, and the IDE offers the same two fixes. [Listener
lifetimes](lifetimes.md#the-mistake-that-fails-silently) describes the rule. Code that keeps only a
stream or a cell of the pipeline still holds the pipeline, so the rule does not report that.

A listener can still throw while the pipeline delivers an outcome: one on `ResultsStream`, on
`ErrorsStream`, or on `ItemsCell`. `ErrorsStream` then gives a `MapAsyncDeliveryException`, with the
input of that item and with the listener's exception as its `InnerException`, and the pipeline goes on
with the next item. When the outcome that did not get through was itself an exception, the report also
carries it as `UndeliveredError`, which is a `Maybe<Exception>` in C# and an `exn option` in F#. A
custom strategy that throws while it ends an item is reported in the same way. An operation's own
failure never arrives wrapped, so a handler can tell the two apart.

`handleException` is for exceptions that have no caller to go to and that `ErrorsStream` cannot give,
such as one from a listener on `ErrorsStream` that throws on that report. Log it, or fail fast if that is your
policy, but do not throw from it: a throw there ends the process, the same as a throw from the
handler you give a timer system.

## The answer for the current value of a cell

A search box, a detail pane for the selected row, a price for an order: in each, the answer belongs to
the *current* value of a cell. `MapAsync` of a cell gives that answer as a cell:

# [C#](#tab/csharp)

```csharp
CellSink<int> selectedIdCellSink = Cell.CreateSink(1);

AsyncCell<Document> selected = selectedIdCellSink.MapAsync(
    handleException: ReportUnhandled,
    operation: LoadDocumentAsync);

Cell<string> titleCell = selected.ValueCell.Map(static state =>
    state.Match(
        onLoading: static lastDocument => "Loading...",
        onLoaded: static document => document.Title,
        onFailed: static exception => $"The document did not load: {exception.Message}"));
```

# [F#](#tab/fsharp)

```fsharp
let selectedIdCellSink = sinkC 1
let selected = selectedIdCellSink |> mapAsyncC reportUnhandled loadDocumentAsync

let titleCell =
    selected.ValueCell
    |> mapC (function
        | AsyncValue.Loading _ -> "Loading..."
        | AsyncValue.Loaded document -> document.Title
        | AsyncValue.Failed error -> $"The document did not load: {error.Message}")
```

---

The operation runs for the value that the cell has, and again for each different value after it. The
state becomes `Loading` in the same transaction as the change of the input, so nothing in your graph
ever reads an input together with the answer to another one. `Loading` carries the last value that
loaded, as a `Maybe<T>` (an `option` in F#), for a view that keeps showing it while the next one loads.
A new input cancels the operation for the old one, as `SwitchLatest` does. An input that equals the
one before it starts nothing; pass a `comparer` when the default equality is not the right one
(`mapAsyncWithEqualityComparerC` in F#).

The first operation starts right after the transaction that makes the `AsyncCell`. Keep the
`AsyncCell` and dispose it as you do a pipeline. After a disposal, `ValueCell` keeps its state.

Use a stream and a strategy instead when every input matters, such as a save, or when you need the
work in flight as `ItemsCell` or a cancellation stream.

## Progress and partial answers

Give `MapAsync` an operation with an `IProgress<TProgress>` between its input and its token, and the
pipeline has a `ProgressStream` as well. It gives each value that an operation reports, with the
`Input` that the value is about:

# [C#](#tab/csharp)

```csharp
AsyncPipeline<Uri, int, byte[]> downloads = addressesStream.MapAsync(
    handleException: ReportUnhandled,
    operation: async (Uri address, IProgress<int> percent, CancellationToken token) =>
        await DownloadAsync(address, percent, token),
    strategy: AsyncConcurrencyStrategy.SwitchLatest());

Cell<int> percentCell = downloads.ProgressStream.Map(static progress => progress.Value).Hold(0);
```

# [F#](#tab/fsharp)

```fsharp
let downloads =
    addressesStream
    |> mapAsyncWithProgressS
        reportUnhandled
        (fun (address: Uri) (percent: IProgress<int>) token -> downloadAsync address percent token)
        (switchLatestStrategy ())

let percentCell = downloads.ProgressStream |> mapS (fun progress -> progress.Value) |> holdS 0
```

---

In C#, write the types of the parameters, as here. The compiler cannot infer the type of the progress
from a method group or from a lambda without them.

Do not send progress to a sink of your own from an operation: after a new input replaces that
operation, its last reports can still arrive, and the bar of the new download jumps to the old one.
`ProgressStream` gives nothing from an item that ended or that was canceled or replaced, also when its
operation goes on reporting.

An answer that comes in parts, such as a page at a time, is progress too: report each part, and fold
`ProgressStream` with `Accum`. A listener that throws while a report goes out does not fail the
operation: `handleException` gets that exception.

In F#, `mapAsyncByInputWithProgressS` is for a strategy that reads the input, and
`mapAsyncWithProgressAndOptionsS` and `mapAsyncByInputWithProgressAndOptionsS` take the options.

## Work with no result

Some work in response to a firing produces nothing for the graph: saving a document, sending a
message, writing a log. Do not start that work from a `Listen` handler: the handler runs inside
the transaction, under its lock, and nothing observes a failure of the task that it starts.

`ListenAsync` is `MapAsync` with no results. It takes the same strategies, and it returns an
`AsyncListenStatus<TInput>`. The handler gets the input and a cancellation token, and returns a `Task`:

# [C#](#tab/csharp)

```csharp
AsyncListenStatus<Document> saving = saves.ListenAsync(
    handleException: ReportSaveFailure,
    handler: (document, token) => SaveAsync(document, token),
    strategy: AsyncConcurrencyStrategy.Queue());
```

# [F#](#tab/fsharp)

```fsharp
let saving =
    saves
    |> listenAsync
        reportSaveFailure
        (fun document token -> saveAsync document token)
        (queueStrategy ())
        None
        None
        true
```

`ListenAsync` takes the cancellation arguments of [the form with two
sinks](#building-a-result-in-the-transaction): `cancelAll`, `cancelMatching`, and `cancelOnDispose`,
which are the last three arguments in F#. The F# functions follow the `mapAsync` family:
`listenAsyncWithInputConverter` for a strategy that reads the input, and a
`WithCancelMatchingComparer` form of each.

---

The handler starts after the transaction that admitted its input releases the lock, so even its
code before the first `await` runs outside the lock, and it can send to a sink. A failure goes to
`handleException`, also outside any transaction, so it can send the failure to a sink of your own.
A cancellation from the token is not a failure. `handleException` also gets the exceptions that have
no caller, as it does for `MapAsync`, and the same rule holds: do not throw from it.

Everything else is `MapAsync`. Keep the status, as [Keep the status](#keep-the-status) describes:
when nothing holds it, the pipeline stops. `IsRunningCell` and `ItemsCell` report the work in flight,
and `Execute` starts one call and gives you a `Task` that ends with it. If the call fails, that task
fails, and `handleException` gets the failure as well. The `Execute` that reads a `Cell<Maybe<T>>`
(a `Cell<'T option>` in F#) gives a `Task<bool>`: `true` once the call ends, and `false` at once if
the cell held nothing, in which case no call starts. Code that only reads `IsRunningCell` or stops the
pipeline can keep the status as the non-generic `AsyncListenStatus`.

## Concurrency strategies

The interesting decision is what happens when a firing arrives while earlier work is still in
flight. `AsyncConcurrencyStrategy` offers these answers:

| Strategy | Behavior |
| --- | --- |
| `Parallel()` | Every firing starts its own operation immediately; results arrive in completion order. |
| `Parallel(maxConcurrency)` | At most `maxConcurrency` operations run at a time; the rest queue and run in order. |
| `Queue()` | At most one operation runs at a time; later firings queue and run in order. |
| `QueuePerGroup<TInput>().Create(getGroup)` | Queued within a group, concurrent across groups. |
| `SwitchLatest()` | A new firing cancels whatever is in flight and takes its place. |
| `DropWhileRunning()` | A firing while one runs is dropped: it never runs, and its `Execute` task is canceled. |
| `QueueLatest()` | At most one operation runs and one firing waits; a newer firing cancels the waiting one. |

In F# they are `parallelStrategy ()`, `parallelWithLimitStrategy maxConcurrency`,
`queueStrategy ()`, `switchLatestStrategy ()`, `dropWhileRunningStrategy ()`,
`queueLatestStrategy ()`, and `queuePerGroupStrategy getGroup`. A per-group strategy reads the
input, so it goes to `mapAsyncByInputS` in place of `mapAsyncS`.

`SwitchLatest` is what you almost always want for search-as-you-type. `Parallel(maxConcurrency)`
is for work that must not all run at once, such as downloads four at a time; a limit of one is the
same as `Queue()`, and a limit below one throws `ArgumentOutOfRangeException`. `DropWhileRunning`
suits a submit button or a refresh, where a second click while the first is in flight should do
nothing; a dropped firing sends nothing to `results` or `errors`. `QueueLatest` suits auto-save:
the save in progress finishes, and then only the newest text is saved, where `SwitchLatest` would
cancel the save in progress.

`QueuePerGroup` is the one to reach for when operations are only mutually exclusive per entity —
per user, per document, per connection. You supply the function that says which group a firing
belongs to:

```csharp
// Saves to the same document run one at a time and in order. Saves to different
// documents run concurrently, because they cannot conflict.
AsyncPipeline<SaveRequest, SaveReceipt> saves = requestsStream.MapAsync(
    handleException: ReportUnhandled,
    operation: SaveAsync,
    strategy: AsyncConcurrencyStrategy
        .QueuePerGroup<SaveRequest>()
        .Create(static request => request.DocumentId));
```

The function must return the same group every time it is given the same input.

By default, the group key is compared with `EqualityComparer<TGroup>.Default`, so any type that
equates sensibly will do. For a key that needs a different equality, such as a string compared
without regard to case, pass it as `groupComparer`: `.Create(getGroup, groupComparer)` in C#, or
`queuePerGroupStrategyWithComparer groupComparer getGroup` in F#.

You can also write your own by subclassing `AsyncConcurrencyStrategy<TInput, TState>`, with the
`AsyncConcurrencyStrategy<TState>` shorthand when the strategy does not read the input either.
`CreateState` makes the first state for one `MapAsync` call, `Admit` decides what starts, and two
hooks handle the ends: `OnCompleted` for an operation that returned or threw, `OnCanceled` for a
cancellation.

**A strategy does not change its state; it returns the next one.** Every hook is handed the
current state and returns its decision together with the state for the next call. `Admit` and
`OnCanceled` return `new AsyncStrategyStep<TInput, TState>(state, start)`, and `OnCompleted`
returns `new AsyncStrategyResult<TInput, TState>(state, publish, next)`. Return the state you were
given when nothing changes.

The pipeline keeps that state and treats it like the rest of its graph. If the transaction a hook
ran in fails, the state the hook returned is discarded along with the queue edit, and the next
call gets the state from before. That only works if the state is a value you replace. A strategy
that changes an object inside its state and returns the same object keeps the change after a
failure, so build the state from immutable types: a record, a tuple, an immutable collection, a
`Maybe<T>`.

**`OnCompleted` gets one item.** It takes the `AsyncQueuedItem` that ended, an `AsyncCompletion`
saying which of the two ends it was, and the queue; it returns
`new AsyncStrategyResult<TInput, TState>(state, publish: bool, next: ...)`. The queue edit for that
end happens in the same transaction as its send, so a graph that reads `ItemsCell` and
`ResultsStream` together sees both change at one instant. `publish: false` means nobody wants this result; the
pipeline sends nothing and builds nothing, which is how `SwitchLatest` drops a run that a newer
send replaced.

If you want a result per batch of inputs, say so in the types: one `MapAsync` from `TInput` to a
list, and a second from that list to a list of results. `MapAsync` is `TInput -> TResult` and does
not model two results at one instant.

**`OnCanceled` gets a list, and makes no publish decision.** A firing of a cancellation stream can
end several queued items and a running one at the same instant, and those items arrive in one call,
with one edit of the queue. A canceled item sends no result and no error, so the return type
has no publish decision: an `AsyncStrategyStep<TInput, TState>`, the same as `Admit` returns, with
`AsyncToStart<TInput>.None` when nothing starts. This is where a queueing strategy starts the next
item after a cancellation frees its slot, and where a strategy that holds its current run in its
state returns a state without it.

`AsyncCompletion` says only that the operation returned or that it threw (with the exception), never
the result itself. If you want to decide what to publish by looking at a value, filter the
`ResultsStream` downstream instead.

Every hook is also handed the pipeline's queue: every item it tracks, `Queued` or `Running`,
in admission order, as `IReadOnlyList<AsyncTrackedItem<TInput>>`. Each entry carries the
`AsyncQueuedItem` the strategy was given at admission — the same instance, so `ReferenceEquals`
works and `Cancel()` on it cancels that item — plus its current status. A strategy that schedules
on order alone needs no queue in its own state.

`Cancel()` on a `Queued` item ends it: after the transaction of the call, the item leaves the queue,
`OnCanceled` runs for it, and the task of its `Execute` call is canceled. The queued items that one
hook cancels arrive in one `OnCanceled` call. A `Running` item keeps its status until its operation
stops. `IsCancelRequested` on the item is true once a cancel holds it, including a cancel made
earlier in the same hook, so a strategy that picks from the queue can skip the items it has already
canceled.

Two boundaries worth knowing, because they decide what "next" means:

- In `Admit`, the list does **not** include the value being admitted; the pipeline adds it after
  the call.
- In `OnCompleted` and `OnCanceled`, the list does **not** include the items that ended either;
  the pipeline removes all of them before the call, so you can take the first `Queued` item
  without checking whether it is one of the items you were told about.

The list is the queue as the pipeline holds it at the moment of the call, not a snapshot from the
start of the transaction. It does not change while your callback runs, and an item your decision
promotes still reads as `Queued` in it — but an edit made **earlier in the same transaction** is
already there. That matters when the graph feeds results back into inputs: publishing a result can
fire the input stream inside the transaction that completed the previous item, so `OnCompleted`
and `Admit` run one after the other in a single transaction. Each sees what the other did.

A strategy can hear about the same end more than once. When a listener throws while the pipeline
delivers an outcome, the pipeline calls `OnCompleted` or `OnCanceled` again for the same item, with
the same arguments and the same state as the first time. So keep the state immutable, and return a
new one rather than change the one you were given. A strategy that only reads its arguments gives
the same answer and needs no special handling. One that does something else in a hook, such as
counting calls in a field of its own, should not assume each item arrives once.

`Cancel()` follows the transaction too. Every hook runs in a transaction, and a cancel asked for
inside one takes effect when that transaction commits. Two things follow. The item's token still
reads as not canceled for the rest of the hook, and it changes only once the transaction has
released its lock, as described under [Cancellation and status](#cancellation-and-status). And an
exception thrown by a callback registered on that token goes to `handleException`, because by then
the transaction has finished and there is no caller left to throw to.

### A strategy of your own

When none of these fits, derive a strategy from `AsyncConcurrencyStrategy`. A strategy answers
three questions, each from the items the pipeline tracks: which items start when a value arrives
(`Admit`), which start and whether to publish when an operation ends (`OnCompleted`), and which
start when a cancellation ends items (`OnCanceled`). This one runs two operations at a time, and
when one ends it starts the newest waiting value, not the oldest:

# [C#](#tab/csharp)

```csharp
using System.Collections.Generic;
using System.Linq;
using SodaFlow.Async;
using SodaFlow.Functional;

public sealed class TwoAtATimeNewestFirst : AsyncConcurrencyStrategy
{
    private const int Limit = 2;

    protected override Unit CreateState() => Unit.Value;

    protected override AsyncStrategyStep<Unit, Unit> Admit(
        Unit state,
        AsyncQueuedItem<Unit> incoming,
        IReadOnlyList<AsyncTrackedItem<Unit>> tracked) =>
        new(state, Running(tracked) < Limit ? [new AsyncToStart<Unit>(incoming)] : AsyncToStart<Unit>.None);

    protected override AsyncStrategyResult<Unit, Unit> OnCompleted(
        Unit state,
        AsyncQueuedItem<Unit> item,
        AsyncCompletion completion,
        IReadOnlyList<AsyncTrackedItem<Unit>> tracked) =>
        new(state, publish: true, next: NewestWaiting(tracked));

    protected override AsyncStrategyStep<Unit, Unit> OnCanceled(
        Unit state,
        IReadOnlyList<AsyncQueuedItem<Unit>> canceled,
        IReadOnlyList<AsyncTrackedItem<Unit>> tracked) =>
        new(state, NewestWaiting(tracked));

    private static int Running(IReadOnlyList<AsyncTrackedItem<Unit>> tracked) =>
        tracked.Count(t => t.Status == AsyncItemStatus.Running);

    private static IReadOnlyList<AsyncToStart<Unit>> NewestWaiting(IReadOnlyList<AsyncTrackedItem<Unit>> tracked) =>
        tracked
            .Where(t => t.Status == AsyncItemStatus.Queued)
            .Reverse()
            .Take(Limit - Running(tracked))
            .Select(t => new AsyncToStart<Unit>(t.Item))
            .ToList();
}
```

# [F#](#tab/fsharp)

```fsharp
open System.Collections.Generic
open SodaFlow.Async
open SodaFlow.FSharp.Async

type TwoAtATimeNewestFirst() =
    inherit AsyncConcurrencyStrategy()

    static let limit = 2

    static let running (tracked: IReadOnlyList<AsyncTrackedItem<unit>>) =
        tracked |> Seq.filter (fun t -> t.Status = AsyncItemStatus.Running) |> Seq.length

    static let newestWaiting (tracked: IReadOnlyList<AsyncTrackedItem<unit>>) : IReadOnlyList<AsyncToStart<unit>> =
        tracked
        |> Seq.filter (fun t -> t.Status = AsyncItemStatus.Queued)
        |> Seq.rev
        |> Seq.truncate (max 0 (limit - running tracked))
        |> Seq.map (fun t -> AsyncToStart<unit>(t.Item))
        |> ResizeArray
        :> _

    override _.CreateState() = EmptyState

    override _.Admit(state, incoming, tracked) =
        let start = if running tracked < limit then [| AsyncToStart<unit>(incoming) |] else [||]
        AsyncStrategyStep(state, start)

    override _.OnCompleted(state, _, _, tracked) =
        AsyncStrategyResult(state, true, newestWaiting tracked)

    override _.OnCanceled(state, _, tracked) =
        AsyncStrategyStep(state, newestWaiting tracked)
```

---

The pipeline gives each call of a strategy the items it tracks, so this one needs no state, and
one instance can serve any number of pipelines. A strategy that keeps state of its own derives
from `AsyncConcurrencyStrategy<TState>`, returns the first state from `CreateState`, and returns
the next state from each answer.

In F#, a strategy with no state of its own inherits `AsyncConcurrencyStrategy()` and returns
`EmptyState` from `CreateState`, as above. `inherit AsyncConcurrencyStrategy<unit>()` with
`override _.CreateState() = ()` does not compile (FS0017), because F# cannot tell an override with
no parameter from one that takes `unit`.

### Testing a strategy

A pipeline makes the items a strategy reads and calls its methods, and a test does not need one.
`AsyncStrategyTesting`, in the `SodaFlow.Async.Testing` namespace of SodaFlow.Async.Core, makes the
items and calls the methods directly: `CreateItem` makes an item as an admission does, `Track` gives
it a status in a queue, `CreateState` gives the first state, and `Admit`, `OnCompleted`, and
`OnCanceled` call the strategy and return what it returns. You give each queue yourself, as the
pipeline would: `Admit` gets the queue without the new item, and `OnCompleted` and `OnCanceled` get
the queue without the items that ended. In F#, the `SodaFlow.FSharp.AsyncStrategyTesting` module, in
the SodaFlow.FSharp.Async package, has the same functions in camel case, curried with the strategy
first, and takes F# lists for the queues. It adds `running` and `queued`, which give an item the
Running or the Queued status. This test checks that the strategy above starts the newest waiting
item when a running one ends:

# [C#](#tab/csharp)

```csharp
using SodaFlow.Async;
using SodaFlow.Async.Testing;
using SodaFlow.Functional;

TwoAtATimeNewestFirst strategy = new();
Unit state = AsyncStrategyTesting.CreateState(strategy);

AsyncQueuedItem<Unit> first = AsyncStrategyTesting.CreateItem(Unit.Value);
AsyncQueuedItem<Unit> second = AsyncStrategyTesting.CreateItem(Unit.Value);
AsyncQueuedItem<Unit> third = AsyncStrategyTesting.CreateItem(Unit.Value);
AsyncQueuedItem<Unit> fourth = AsyncStrategyTesting.CreateItem(Unit.Value);

// Two run and one waits, so the fourth waits too.
AsyncStrategyStep<Unit, Unit> step =
    AsyncStrategyTesting.Admit(
        strategy,
        state,
        fourth,
        [
            AsyncStrategyTesting.Track(first, AsyncItemStatus.Running),
            AsyncStrategyTesting.Track(second, AsyncItemStatus.Running),
            AsyncStrategyTesting.Track(third, AsyncItemStatus.Queued),
        ]);

// step.Start is empty.

AsyncStrategyResult<Unit, Unit> result =
    AsyncStrategyTesting.OnCompleted(
        strategy,
        step.State,
        first,
        AsyncCompletion.Succeeded(),
        [
            AsyncStrategyTesting.Track(second, AsyncItemStatus.Running),
            AsyncStrategyTesting.Track(third, AsyncItemStatus.Queued),
            AsyncStrategyTesting.Track(fourth, AsyncItemStatus.Queued),
        ]);

// result.Publish is true, and result.Next holds one entry, whose Item is fourth.
```

# [F#](#tab/fsharp)

```fsharp
open SodaFlow.Async
open SodaFlow.FSharp
open SodaFlow.FSharp.Async

let strategy = TwoAtATimeNewestFirst()
let state = AsyncStrategyTesting.createState strategy

let first = AsyncStrategyTesting.createItem ()
let second = AsyncStrategyTesting.createItem ()
let third = AsyncStrategyTesting.createItem ()
let fourth = AsyncStrategyTesting.createItem ()

// Two run and one waits, so the fourth waits too.
let step =
    AsyncStrategyTesting.admit
        strategy
        state
        fourth
        [ AsyncStrategyTesting.running first
          AsyncStrategyTesting.running second
          AsyncStrategyTesting.queued third ]

// step.Start is empty.

let result =
    AsyncStrategyTesting.onCompleted
        strategy
        step.State
        first
        (AsyncCompletion.Succeeded())
        [ AsyncStrategyTesting.running second
          AsyncStrategyTesting.queued third
          AsyncStrategyTesting.queued fourth ]

// result.Publish is true, and result.Next holds one entry, whose Item is fourth.
```

---

The helpers open no transaction, so outside one, `Cancel()` on one of these items takes effect at
once: `IsCancelRequested` reads true right after the call, and nothing else happens, because no
pipeline holds the item. A strategy that cancels an item it replaces, as `SwitchLatest` does, can be checked
that way. What the helpers cannot show is how a strategy behaves with the rest of a pipeline: when
a listener throws, when a cancellation lands between two calls, or what reaches
`ResultsStream`. Test
those with a pipeline.

## Cancellation and status

`AsyncPipelineOptions<TInput>` holds the optional parts of a pipeline. Each has a default, so give
only the ones you change:

- **`CancelAllStream`**: any firing cancels everything that the pipeline tracks.
- **`CancelWhereStream`**: a firing gives a function, and cancels each tracked item for which the
  function returns true. The function gets an `AsyncItem<TInput>`, with its `Value`, its `Status`, and
  its `Id`.
- **`CancelOnDispose`**: whether disposing the pipeline also cancels whatever is in flight. It is
  true by default.

This pipeline saves documents one at a time for each document. Closing a document cancels its saves,
and closing the application lets the saves in flight finish:

# [C#](#tab/csharp)

```csharp
AsyncPipeline<SaveRequest, SaveReceipt> saves = requestsStream.MapAsync(
    handleException: ReportUnhandled,
    operation: SaveAsync,
    strategy: AsyncConcurrencyStrategy
        .QueuePerGroup<SaveRequest>()
        .Create(static request => request.DocumentId),
    options: new AsyncPipelineOptions<SaveRequest>
    {
        // A Stream<int> with the id of each document that closes.
        CancelWhereStream = closesStream.Map<int, Func<AsyncItem<SaveRequest>, bool>>(
            static documentId => item => item.Value.DocumentId == documentId),
        CancelOnDispose = false,
    });
```

# [F#](#tab/fsharp)

```fsharp
let saves =
    requestsStream
    |> mapAsyncByInputWithOptionsS
        { AsyncPipelineOptions.defaults with
            // A Stream<int> with the id of each document that closes.
            CancelWhereStream =
                closesStream
                |> mapS (fun documentId (item: AsyncItem<SaveRequest>) -> item.Value.DocumentId = documentId)
                |> Some
            CancelOnDispose = false }
        reportUnhandled
        saveAsync
        (queuePerGroupStrategy (fun request -> request.DocumentId))
```

`mapAsyncWithOptionsS` is the same for a strategy that does not read the input. Always write the
options as a copy, `{ AsyncPipelineOptions.defaults with ... }`, so your code still compiles when a
later version adds an option.

---

To cancel one item, compare `Id` with the id of an item you read from `ItemsCell`. Two items with
equal values have different ids.

With `CancelOnDispose = false`, the items that the pipeline tracks go on to their ends after a
disposal, the queued ones too, and their results still arrive. The two streams still work for those
items, so "let the saves finish, but give up after ten seconds" is a disposal, and then a firing of
`CancelAllStream`.

A cancellation from either stream takes effect once the transaction that fired the stream has
committed. If a callback you registered on an operation's token throws while the pipeline cancels
it, the exception goes to `handleException`.

Taking effect has two steps. At the commit, before a transaction on any other thread can run, the
pipeline records the cancellation. From then on a queued item does not start, and a running item
does not publish, even when its operation has already returned. The tokens themselves are canceled
a moment later, once the transaction has released the lock. A callback registered on the token runs
on the thread that cancels it, and so does the code after an `await` that such a callback
completes, such as the cleanup in a `catch (OperationCanceledException)`. All of it runs with no
transaction open, so it can send, start a transaction, or wait on another thread that needs one. An
operation that polls its token sees the cancellation just after the commit, not at it.

A cancellation is a request, and every item ends on its own terms. Only entry into the queue is
synchronous with your input: an item enters `ItemsCell` in the same transaction as the value that
admitted it. A canceled item leaves in a later transaction. A queued item leaves right after the
transaction that fired the cancellation stream. A running item leaves when its operation ends,
which is when it honors its token, or when it finishes if it ignores the token. So a graph that
reads a cancellation stream together with `ItemsCell` or `IsRunningCell` sees the request first, with
the queue as it was, and the change after it.

The pipeline is itself reactive, which makes progress reporting straightforward: `IsRunningCell` is a
`Cell<bool>` that fires only when the pipeline becomes busy or idle, and `ItemsCell` is a
`Cell<AsyncItemsSnapshot<TInput>>` describing what is queued and running. A snapshot is an `IReadOnlyList<AsyncItem<TInput>>` wherever you need one; for performance,
`foreach` over the snapshot type itself. Bind them directly to your UI. Disposing the pipeline stops
it, so a later send of the source starts nothing and leaves `ItemsCell` and `IsRunningCell` as they
are. With `CancelOnDispose`, disposing also cancels what is in flight. Disposing from a
listener callback is fine too; the cancel then happens straight after the transaction, before any
other thread gets a turn, so another thread that finishes a running item cannot start a queued one
after the disposal. The tokens follow the same two steps as above, so the code that a disposal's
cancellation runs is never inside your listener callback, and an exception from it goes to
`handleException`.

## Calling a pipeline from inside an operation

`Execute` exists for one situation: an operation of one `MapAsync` pipeline needs to run a *second*
`MapAsync` pipeline and wait for that one value's result. It is the way to nest pipelines, and that
is the whole of it.

The reason it is needed is that the inner work has its own concurrency rules. Suppose each incoming
request needs several documents saved, and saves to one document must not overlap. The outer
pipeline handles requests; the inner one owns the save queue. The operation of the outer pipeline
calls the inner one, and the inner strategy decides when each save actually runs:

```csharp
// The inner pipeline: saves to the same document run one at a time.
AsyncPipeline<SaveRequest, SaveReceipt> saver = requestsStream.MapAsync(
    handleException: ReportUnhandled,
    operation: SaveAsync,
    strategy: AsyncConcurrencyStrategy
        .QueuePerGroup<SaveRequest>()
        .Create(static request => request.DocumentId));

// The outer pipeline: its operation drives the inner one and awaits each save.
AsyncPipeline<Batch, BatchReceipt> batcher = batchesStream.MapAsync(
    handleException: ReportUnhandled,
    operation: async (batch, token) =>
    {
        List<SaveReceipt> receipts = [];

        foreach (SaveRequest request in batch.Requests)
        {
            // Queues behind anything already saving that document.
            receipts.Add(await saver.Execute(request, token));
        }

        return new BatchReceipt(receipts);
    },
    strategy: AsyncConcurrencyStrategy.Parallel());
```

Note the `token` that the outer operation passes on. It cancels that one value: when the outer item is
canceled, for example because the batch was replaced, the save that it waits for is canceled too, and
the inner pipeline goes on with its next one. A queued value never starts, a running operation gets the
cancellation through its own token, and the task ends as canceled. A token that is already canceled
admits nothing. Without a token, a cancellation of the outer item leaves the inner work running.

An operation is an `async` method, so it can await the task — and it does not have to worry about
transactions. An operation starts only after the transaction that started it has finished and
released its lock, so even the code before its first `await` runs with no transaction open, and a
call to `Execute` there sends its value at once. `Execute` still accepts a caller that has a
transaction open: it defers the value to a transaction of its own, and the pipeline admits it once
the caller's transaction ends. The same holds at the other end: when a cancellation completes an
`await` in the operation, the code after it also runs with no transaction open (see [Cancellation
and status](#cancellation-and-status)).

Synchronous work before the first `await` therefore runs outside the lock, so it can be slow
without blocking transactions.

**An operation can start on a different thread from the send.** Which transaction starts an item
depends on the strategy. An item that starts as soon as it is admitted, as every item does under
`Parallel` and `SwitchLatest` and the first one does under `Queue`, normally starts on the thread
that sent its value. An item that the strategy holds back, as `Queue`, `QueuePerGroup`, or a
custom strategy does with the items behind a running one, starts when an earlier item ends, on the
thread that ended it. That is usually a thread-pool thread, because the pipeline does not return
to the caller's context after an operation. So an operation sees the caller's
`SynchronizationContext` only when it started on the sending thread: code that needs the UI thread
would work for the first queued item and fail for the ones after it.

The ambient data of the sender does come with the item, whichever thread starts it: an operation sees
the `AsyncLocal` values, the current `Activity`, and the logging scopes of the send that its value
came from.

Don't rely on a captured `SynchronizationContext` in an operation. If the work needs a particular thread, the
operation moves it there itself, with a scheduler or a dispatcher it was given. Most often the
better shape is to keep that work out of the operation: return a value, and let the code that
listens to `ResultsStream` do the rest, for example a bindable value that the binding scheduler delivers
on the UI thread.

**Everywhere else, do not use it.** Code that has a value for a pipeline sends that value on the
pipeline's source stream and reads the results stream. That is a pipeline's interface, and it keeps
the identity of a single value out of code that has no business tracking it. Reaching for `Execute`
from a view model or a command handler is a sign the graph should be wired up instead.

The value goes through `Admit` and `OnCompleted` like any other, so the inner strategy sees no
difference between it and a value that arrived on the source stream. The result reaches the inner
`ResultsStream` as well — `Execute` gives you the same object, it does not divert it.

**The task finishes**, with one exception below. It carries the result when the operation returns
one and the strategy publishes it; it carries the operation's exception when it throws and the
strategy publishes that, and `ErrorsStream` gives the same exception; it carries the
`MapAsyncDeliveryException` that `ErrorsStream` gives when a listener or the strategy stops the delivery of
the outcome; and it is canceled when a cancellation stops the value, when the strategy refuses it,
when the strategy declines to publish the outcome, or when the pipeline was already disposed.
Declining to publish means nobody wants the result anymore, which is a cancellation that arrived
late, so the task treats it as one. A `MapAsyncEndNotRecordedException` means that the item could
not be taken off the queue either, so it is still in `ItemsCell`.

One thing can leave it pending, and it is outside the position `Execute` is for: a custom strategy
that parks a value in the queue forever without cancelling it. Nothing ends such an item, so nothing
completes its task. The documented way to refuse a value — cancel it in `Admit` and do not promote
it — does complete the task, as a cancellation, and every built-in strategy completes it.

If the transaction that admits the value fails, the task ends as canceled. When no transaction is
open, `Execute` opens one to admit the value, and an exception from it goes to `handleException`
rather than to the caller.

There is a second overload taking a `Cell<TInput>`, for when the value to run is whatever the cell
holds at that moment — again, from inside an operation:

```csharp
// currentRequest is a Cell<SaveRequest> that some other part of the graph keeps up to date.
SaveReceipt receipt = await saver.Execute(currentRequest, token);
```

It reads the cell inside the same transaction that puts the value in, so the pipeline admits the
cell's value at that instant. Sampling the cell yourself and passing the result to the other
overload is two transactions, and the cell can change between them. When the call defers — because
a transaction was open — the read and the send travel together into the deferred transaction, so
the guarantee still holds.

When there may be nothing to run, there is an overload taking a `Cell<Maybe<TInput>>` (a
`Cell<'TInput option>` in F#). If the cell holds `Some` at the instant of the send, the pipeline
admits its value and the task gives `Some` with the result. If it holds `None`, nothing is admitted,
the operation does not run, and the task gives `None` — it does not wait for the cell to fill. The
check happens in the same transaction as the read, so the guarantee above covers it too.

```csharp
// pendingRequest is a Cell<Maybe<SaveRequest>> that holds None while nothing is waiting.
Maybe<SaveReceipt> receipt = await saver.Execute(pendingRequest, token);
```

`None` means only that the cell held `None`. Every other outcome is the same as for the overloads
above: a cancellation still cancels the task, and an operation's exception still faults it. If
`TInput` is itself a `Maybe<T>`, a `Cell<TInput>` goes to the plain cell overload instead, which
admits `None` as an ordinary value, and this overload takes a `Cell<Maybe<Maybe<T>>>`.

In F#, the value and cell overloads are members on the pipeline, the same as in C#. The option
overload is a type extension in the `SodaFlow.FSharp.Async` module, so it is in scope wherever you
have opened that module to call `mapAsyncS`. The same rule about where to call any of
them applies:

```fsharp
let! receipt = saver.Execute(request, token)
let! current = saver.Execute(currentRequest, token)
let! pending = saver.Execute(pendingRequest, token) // a Cell<SaveRequest option>; gives SaveReceipt option
```

## Building a result in the transaction

An operation runs outside any transaction — that is the point of it — and the pipeline publishes
what it returns in a transaction of its own. That is fine for a plain value. It is not fine when
the result *contains* part of a graph: a cell, a stream, or a view model built out of them has to
come into existence inside the transaction that sends it, or the first listener can see it before
it is connected.

That is what the second form of `MapAsync` is for. You make two sinks, and the pipeline sends the
results and the exceptions to them. Its operation gets a third argument, a factory for its answer:

```csharp
StreamSink<DocumentViewModel> documentsStreamSink = Stream.CreateSink<DocumentViewModel>();
StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();

AsyncMapStatus<DocumentRequest> status = requestsStream.MapAsync(
    results: documentsStreamSink,
    errors: errorsStreamSink,
    handleException: ReportUnhandled,
    operation: async (request, factory, token) =>
    {
        // Outside the transaction: the slow part.
        Document document = await LoadAsync(request, token);

        // Inside the transaction that publishes: the graph.
        return factory.Construct(() => new DocumentViewModel(document));
    },
    strategy: AsyncConcurrencyStrategy.SwitchLatest());
```

The function you hand to `Construct` runs once, in the transaction that sends the result,
so anything it builds is part of that same instant. Two things follow from that:

- **Keep it short.** It holds the transaction while it runs. Do the waiting before it.
- **It may not run at all.** The strategy decides whether the item publishes *before* the
  pipeline builds the result, so a superseded or canceled item never constructs anything. Do not
  put effects that matter outside the returned value inside it.

If the function throws, the pipeline publishes that exception on `errors` instead of a result —
even though the strategy was told the operation succeeded, because it did. Construction is part
of publishing, not part of the operation. `factory.FromValue(value)` is the answer when you have a
plain value.

This form returns an `AsyncMapStatus<TInput, TResult>`. Keep it and dispose it in the same way. To
name fewer types, hold it as an `AsyncMapStatus<TInput>`, which has no `Execute`, or as an
`AsyncMapStatus`, which has no `ItemsCell` either. Its cells and its `Execute` are those of a pipeline.
It differs in three ways:

- **Errors.** `errors` gets the exception alone, without the input.
- **Cancellation.** It takes `cancelAll`, `cancelMatching`, and `cancelOnDispose` as arguments.
  `cancelMatching` cancels tracked operations by input value: a firing holds the inputs to cancel, and
  `cancelMatchingComparer` compares them.
- **Disposal.** Disposing the status stops the two cancellation streams at once, also with
  `cancelOnDispose: false`.

In F#, the functions are `mapAsync`, and `mapAsyncWithInputConverter` for a strategy that reads the
input, with `id` as the converter. The three arguments after the strategy are `cancelAll`,
`cancelMatching`, and `cancelOnDispose`, and `None None true` is the usual end of a call:

```fsharp
let status =
    requestsStream
    |> mapAsync
        documentsStreamSink
        errorsStreamSink
        reportUnhandled
        (fun request factory token ->
            task {
                let! document = loadAsync request token
                return factory.Construct(fun () -> DocumentViewModel document)
            })
        (switchLatestStrategy ())
        None
        None
        true
```

> [!NOTE]
> `MapAsync` with two sinks has one overload for each way the strategy can read the input: as it
> stands, through a converter, or not at all. The generated
> [API reference](../api/index.md) carries the full parameter contract for each; the canonical
> one is the overload that takes an `inputConverter`.
