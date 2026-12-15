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

StreamSink<string> queries = Stream.CreateSink<string>();
StreamSink<SearchResult> results = Stream.CreateSink<SearchResult>();
StreamSink<Exception> errors = Stream.CreateSink<Exception>();

AsyncMapStatus<string> status = queries.MapAsync(
    results: results,
    errors: errors,
    handleException: ReportUnhandled,
    operation: async (query, factory, token) => factory.FromValue(await SearchAsync(query, token)),
    strategy: AsyncConcurrencyStrategy.SwitchLatest());
```

# [F#](#tab/fsharp)

```fsharp
open SodaFlow.FSharp
open SodaFlow.FSharp.Async

let queries = sinkS<string> ()
let results = sinkS<SearchResult> ()
let errors = sinkS<exn> ()

let status =
    queries
    |> mapAsync
        results
        errors
        reportUnhandled
        (fun query factory token ->
            task {
                let! found = searchAsync query token
                return factory.FromValue found
            })
        (switchLatestStrategy ())
        None
        None
        true
```

The three arguments after the strategy are `cancelAll`, `cancelMatching`, and `cancelOnDispose`;
see [Cancellation and status](#cancellation-and-status).

---

You supply the source stream, two sinks (one for successes, one for failures), a handler for the
rare exception that cannot go to `errors`, the operation itself, and a concurrency strategy.
Successful values arrive on `results` in completion order; every exception arrives on `errors`.
Nothing throws into the transaction.

### Keep the status

The status that `MapAsync` returns is what keeps the pipeline alive. The pipeline runs while you
hold the status, or a cell from it such as `IsRunning` or `Items`, and while an operation is in
flight. When nothing holds it, the next garbage collection stops it, as it stops a listener that
you dropped. So keep the status in a field of the object that owns the pipeline, and dispose it
with that object:

```csharp
public sealed class SearchViewModel : IDisposable
{
    private readonly AsyncMapStatus<string> searchStatus;

    public SearchViewModel(
        Stream<string> queries,
        StreamSink<SearchResult> results,
        StreamSink<Exception> errors) =>
        this.searchStatus = queries.MapAsync(
            results: results,
            errors: errors,
            handleException: ReportUnhandled,
            operation: async (query, factory, token) => factory.FromValue(await SearchAsync(query, token)),
            strategy: AsyncConcurrencyStrategy.SwitchLatest());

    public void Dispose() => this.searchStatus.Dispose();
}
```

In C#, the analyzer in the `SodaFlow` package reports a status that nothing holds as `SF2001`, the
rule for a dropped listener, and the IDE offers the same two fixes. [Listener
lifetimes](lifetimes.md#the-mistake-that-fails-silently) describes the rule. Code that keeps only
`IsRunning` or `Items` still holds the pipeline, so the rule does not report that.

A listener can still throw while the pipeline delivers an outcome: one on `results`, on `errors`, or
on `Items`. Delivering an outcome is a single transaction, so it fails as a whole: a listener that
ran before the throw has seen the outcome, but no cell keeps it, and the item stays in the queue.
The pipeline then ends the item again without delivering anything, which lets the next item start.
After that it sends a `MapAsyncDeliveryException` on `errors`, in a transaction of its own, with the
listener's exception as its `InnerException`. When the outcome that did not get through was itself
an exception, from the operation or from a `factory.Construct` function, the report also carries it
as `UndeliveredError`, because neither `errors` nor the `Execute` task received it. It is `None`
when the outcome was a result: the property is a `Maybe<Exception>` in C# and an `exn option` in F#.
Each language package has its own sealed `MapAsyncDeliveryException`, derived from
`MapAsyncDeliveryExceptionBase` in the SodaFlow.Async.Core package, and a pipeline always sends the
one from the package that built it, so test for that type. An operation's own failure never arrives
wrapped, so a handler can tell the two apart. If the item has an `Execute` task, that task fails
with the same exception. A custom strategy that throws in `OnCompleted` or `OnCanceled`, or that
returns a list of items to start that the pipeline refuses, stops the delivery in the same way. The
report then says that the strategy failed, and its `InnerException` is the strategy's exception.
When that happens in `OnCompleted` or after it, the item's `Execute` task fails with the report,
because the pipeline cannot deliver the outcome: a throw leaves no decision about it, and a refused
list stops the transaction that carries the decision. If the operation failed, the report carries
its exception as `UndeliveredError`. An item that a cancellation ended still has its task canceled.
If a listener on `errors` throws on that report as well, the pipeline still carries on, and both
exceptions go to `handleException` together in an `AggregateException`.

`handleException` is for exceptions that have no caller to go to and that `errors` cannot take:
the case above, the rarer one where ending the item fails too, and a bug in the pipeline itself.
The pipeline keeps running after each one. Log it, or fail fast if that is your policy, but do not
throw from it: a throw there ends the process, the same as a throw from the handler you give a
timer system. The pipeline never leaves an exception in a task that nobody observes.

When ending the item fails too, `errors` still gets the report. The item, though, stays in `Items`,
and the pipeline tries to end it again after each later transaction of the pipeline: an admission, a
cancellation, the end of another item, or `Dispose`. An `Execute` task for the item does not wait
for that retry. It fails at once with a `MapAsyncEndNotRecordedException`, whose `Report` is the
report that `errors` gets, so your code can see that the item is still in `Items`. A retry publishes
nothing, so once the failure clears, the next retry simply frees the item. `handleException` gets at
most three exceptions for one such item, the first failure and the first two failed retries, so an
item that never ends does not flood it. `Dispose` makes one last attempt and then drops the item.

The operation gets three arguments, not two: the input, a factory for its answer, and a
cancellation token. `factory.FromValue(value)` is the answer when you have a plain value, which
is most of the time. The other answer, `factory.Construct(() => ...)`, is for a result that
contains part of a SodaFlow graph — see [Building a result in the
transaction](#building-a-result-in-the-transaction).

## Work with no result

Some work in response to a firing produces nothing for the graph: saving a document, sending a
message, writing a log. Starting that work from a `Listen` handler goes wrong in two ways. The
handler runs inside the transaction, so the work before the task's first `await` runs while the
transaction holds its lock. And the task that the handler starts belongs to nobody, so a failure in
it goes unobserved.

`ListenAsync` is `MapAsync` with no results. It takes the same strategies and the same cancellation
arguments, but it needs no sinks, and it returns an `AsyncListenStatus<TInput>`. The handler gets the input
and a cancellation token, and returns a `Task`:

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

The F# functions follow the `mapAsync` family: `listenAsyncWithInputConverter` for a strategy that
reads the input, and a `WithCancelMatchingComparer` form of each.

---

The handler starts after the transaction that admitted its input releases the lock, so even its
code before the first `await` runs outside the lock, and it can send to a sink. A failure goes to
`handleException`, also outside any transaction, so it can send the failure to a sink of your own.
A cancellation from the token is not a failure. `handleException` also gets the exceptions that have
no caller, as it does for `MapAsync`, and the same rule holds: do not throw from it.

Everything else is `MapAsync`. Keep the status, as [Keep the status](#keep-the-status) describes:
when nothing holds it, the pipeline stops. `IsRunning` and `Items` report the work in flight, and
`Execute` starts one call and gives you a `Task` that ends with it. If the call fails, that task
fails, and `handleException` gets the failure as well. The `Execute` that reads a `Cell<Maybe<T>>`
(a `Cell<'T option>` in F#) gives a `Task<bool>`: `true` once the call ends, and `false` at once if
the cell held nothing, in which case no call starts. Code that only reads `IsRunning` or stops the
pipeline can keep the status as the non-generic `AsyncListenStatus`.

## Concurrency strategies

The interesting decision is what happens when a firing arrives while earlier work is still in
flight. `AsyncConcurrencyStrategy` offers these answers:

| Strategy | Behavior |
| --- | --- |
| `Parallel()` | Every firing starts its own operation immediately; results arrive in completion order. |
| `Queue()` | At most one operation runs at a time; later firings queue and run in order. |
| `QueuePerGroup<TInput>().Create(getGroup)` | Queued within a group, concurrent across groups. |
| `SwitchLatest()` | A new firing cancels whatever is in flight and takes its place. |

In F# they are `parallelStrategy ()`, `queueStrategy ()`, `switchLatestStrategy ()`, and
`queuePerGroupStrategy getGroup`. A per-group strategy reads the input, so it goes to
`mapAsyncWithInputConverter`, with `id` as the converter, in place of `mapAsync`.

`SwitchLatest` is what you almost always want for search-as-you-type. `QueuePerGroup` is the
one to reach for when operations are only mutually exclusive per entity — per user, per
document, per connection. You supply the function that says which group a firing belongs to:

```csharp
// Saves to the same document run one at a time and in order. Saves to different
// documents run concurrently, because they cannot conflict.
AsyncMapStatus<SaveRequest> status = saves.MapAsync(
    results: saved,
    errors: saveErrors,
    handleException: ReportUnhandled,
    operation: static async (request, factory, token) =>
        factory.FromValue(await SaveAsync(request, token)),
    strategy: AsyncConcurrencyStrategy
        .QueuePerGroup<SaveRequest>()
        .Create(static request => request.DocumentId));
```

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
`new AsyncStrategyResult<TInput, TState>(state, publish: bool, next: ...)`. One item and not a
list, because a
stream carries one value per transaction and the queue edit for that end happens in the same
transaction as its send — so a graph that reads `Items` and `results` together never sees two
instants where the pipeline made one. `publish: false` means nobody wants this result; the pipeline
sends nothing and builds nothing, which is how `SwitchLatest` drops a run that a newer send
replaced.

If you want a result per batch of inputs, say so in the types: one `MapAsync` from `TInput` to a
list, and a second from that list to a list of results. `MapAsync` is `TInput -> TResult` and does
not model two results at one instant.

**`OnCanceled` gets a list, and makes no publish decision.** `cancelAll` and `cancelMatching` can
end several queued items and a running one at the same instant, and a canceled item sends nothing to
`results` or `errors` — so they arrive as one call and one `Items` edit, rather than a sequence of
decisions each of which still sees the others. There is nothing to publish, so the return type
has no publish decision: an `AsyncStrategyStep<TInput, TState>`, the same as `Admit` returns, with
`AsyncToStart<TInput>.None` when nothing starts. This is where a queueing strategy starts the next
item after a cancellation frees its slot, and where a strategy that holds its current run in its
state returns a state without it.

`AsyncCompletion` says only that the operation returned or that it threw (with the exception), never
the result itself. That is what lets the pipeline build a result only for an item it is going to
publish; see below. If you want to decide what to publish by looking at a value, filter the
`results` stream downstream instead.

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
and `Admit` run one after the other in a single transaction. Each sees what the other did, which
is what stops a queueing strategy from stalling because both believed an item was still running.

`Queue` and `QueuePerGroup` are written this way: neither keeps a queue in its own state, because
the pipeline already has one in the right order. `Queue` starts an item when nothing is `Running`
and, when items end, starts the first item still `Queued` — but only if nothing is `Running`,
since a cancellation can end queued items while another is still going. `QueuePerGroup` does the
same test per group, once for each group an end leaves free.

A strategy can hear about the same end more than once. When a listener throws while the pipeline
delivers an outcome, the transaction that called `OnCompleted` or `OnCanceled` fails, and the
pipeline calls it again for the same item in a new transaction, publishing nothing from that second
call. The first call's decision and its state both went with the failed transaction, so the second
call gets exactly what the first one got. If that second transaction fails as well, the pipeline
calls the hook again after each later transaction of the pipeline until one commits, each time
with the state of the last transaction that did. A strategy that only reads its arguments gives
the same answer and needs no special handling. One that does something else in a hook, such as
counting calls in a field of its own, should not assume each item arrives once.

`Admit` is covered the same way. It runs in the input stream's transaction, before that
transaction commits. If a listener throws later in the same transaction, the value is not admitted
after all: the queue goes back, no operation starts, no hook is called for that value again, and
the state `Admit` returned is discarded.

`Cancel()` follows the transaction too. Every hook runs in a transaction, and a cancel asked for
inside one takes effect when that transaction commits; a transaction that fails cancels nothing.
Two things follow. The item's token still reads as not canceled for the rest of the hook, and it
changes only once the transaction has released its lock, as described under [Cancellation and
status](#cancellation-and-status). And an exception thrown by a callback registered on that token
goes to `handleException`, because by then the transaction has finished and there is no caller left
to throw to.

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
a listener throws, when a cancellation lands between two calls, or what reaches `results`. Test
those with a pipeline.

## Cancellation and status

`MapAsync` takes two optional cancellation streams: `cancelAll`, where any firing cancels
everything tracked, and `cancelMatching`, where a firing cancels tracked operations by input
value. By default (`cancelOnDispose: true`) disposing the returned status also cancels
whatever is in flight.

A cancellation from either stream takes effect once the transaction that fired the stream has
committed. If that transaction fails, nothing is canceled: a running operation keeps its token,
and a queued item stays queued. If a callback you registered on an operation's token throws while
the pipeline cancels it, the other items are still canceled, and the exception goes to
`handleException`.

Taking effect has two steps. At the commit, before a transaction on any other thread can run, the
pipeline records the cancellation. From then on a queued item does not start, and a running item
does not publish, even when its operation has already returned and its result is only waiting for
the lock to be delivered. The tokens themselves are canceled a moment later, once the transaction
has released the lock. That is what makes cancellation safe to react to. A callback registered on
the token runs on the thread that cancels it, and so does the code after an `await` that such a
callback completes, such as the cleanup in a `catch (OperationCanceledException)`. All of it runs
with no transaction open, so it can send, start a transaction, or wait on another thread that needs
one. The cost is small: an operation that polls its token sees the cancellation just after the
commit rather than at it.

A cancellation is a request, and every item ends on its own terms. Only entry into the queue is
synchronous with your input: an item enters `Items` in the same transaction as the value that
admitted it. A canceled item leaves in a later transaction. A queued item leaves right after the
transaction that fired the cancellation stream. A running item leaves when its operation ends,
which is when it honors its token, or when it finishes if it ignores the token. So a graph that
reads a cancellation stream together with `Items` or `IsRunning` sees the request first, with the
queue as it was, and the change after it.

The returned status is itself reactive, which makes progress reporting straightforward: `IsRunning`
is a `Cell<bool>`, and `Items` is a `Cell<AsyncItemsSnapshot<TInput>>` describing what is queued and
running. A snapshot is an `IReadOnlyList<AsyncItem<TInput>>` wherever you need one, and a `foreach`
over the snapshot type itself allocates nothing. Bind them directly to your UI. Disposing the status
tears the pipeline down and unlinks it from the source stream, so a later send of the source does no
work in the pipeline and leaves `Items` and `IsRunning` as they are. With `cancelOnDispose`,
disposing also cancels what is in flight even when you dispose inside a transaction, and even if
that transaction then fails: a disposal is not undone. Disposing from a listener callback is fine
too; the cancel then happens straight after the transaction, before any other thread gets a turn, so
another thread that finishes a running item cannot start a queued one after the disposal. Only when
that transaction fails can another thread get in first. The tokens follow the same two steps as
above, so the code that a disposal's cancellation runs is never inside your listener callback, and a
callback on a token that throws does not make `Dispose` throw: the other items are still canceled,
and the exception goes to `handleException`.

How much of the status you hold is your choice, and you make it by how many type parameters you
keep. The declared return type is `AsyncMapStatus<TInput, TResult>`, which carries everything;
assigning it to `AsyncMapStatus<TInput>` keeps `Items` and drops `Execute`; assigning it to the
non-generic `AsyncMapStatus` keeps `IsRunning` and disposal and names no types at all. So a view
model that shows a busy indicator and owns the pipeline's lifetime can hold the narrowest one:

```csharp
AsyncMapStatus status = queries.MapAsync(
    results: results,
    errors: errors,
    handleException: ReportUnhandled,
    operation: async (query, factory, token) => factory.FromValue(await SearchAsync(query, token)),
    strategy: AsyncConcurrencyStrategy.SwitchLatest());

Cell<bool> busy = status.IsRunning;
```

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
AsyncMapStatus<SaveRequest, SaveReceipt> saver = saveRequests.MapAsync(
    results: saved,
    errors: saveErrors,
    handleException: ReportUnhandled,
    operation: static async (request, factory, token) =>
        factory.FromValue(await SaveAsync(request, token)),
    strategy: AsyncConcurrencyStrategy
        .QueuePerGroup<SaveRequest>()
        .Create(static request => request.DocumentId));

// The outer pipeline: its operation drives the inner one and awaits each save.
AsyncMapStatus<Batch, BatchReceipt> batcher = batches.MapAsync(
    results: batchesDone,
    errors: batchErrors,
    handleException: ReportUnhandled,
    operation: async (batch, factory, _) =>
    {
        List<SaveReceipt> receipts = [];

        foreach (SaveRequest request in batch.Requests)
        {
            // Queues behind anything already saving that document.
            receipts.Add(await saver.Execute(request));
        }

        return factory.FromValue(new BatchReceipt(receipts));
    },
    strategy: AsyncConcurrencyStrategy.Parallel());
```

Note the discarded token in that outer operation. `Execute` takes no `CancellationToken`, so an
outer item's token cannot reach the inner pipeline: cancelling the outer item does not cancel the
inner work it started. If you need that, cancel the inner pipeline through its own `cancelAll` or
`cancelMatching`.

An operation is an `async` method, so it can await the task — and it does not have to worry about
transactions. An operation starts only after the transaction that started it has finished and
released its lock, on the same thread, so even the code before its first `await` runs with no
transaction open, and a call to `Execute` there sends its value at once. The exception is a deep
chain of such calls. Each one starts the next operation a level deeper on the same thread, and after
32 levels the pipeline admits the value on the thread pool instead, so the inner operation starts on
a pool thread and the chain goes on at any depth. An operation that calls `Execute` with no end
therefore never stops on its own: it moves to the pool every 32 levels. `Execute` still accepts a
caller that has a transaction open: it defers the value to a transaction of its own, and the
pipeline admits it once the caller's transaction ends. The same holds at the other end: when a
cancellation completes an `await` in the operation, the code after it also runs with no
transaction open (see [Cancellation and status](#cancellation-and-status)).

That ordering matters for any synchronous work at the start of an operation. If it ran inside the
transaction, it would hold the lock that every thread needs to start a transaction, so slow work
there would stall all of them, and waiting there on another thread that needs a transaction would
deadlock. It runs after the lock is released, so neither can happen.

**An operation can start on a different thread from the send.** Which transaction starts an item
depends on the strategy. An item that starts as soon as it is admitted, as every item does under
`Parallel` and `SwitchLatest` and the first one does under `Queue`, starts on the thread that sent
its value. An item that the strategy holds back, as `Queue`, `QueuePerGroup`, or a custom strategy
does with the items behind a running one, starts when an earlier item ends, on the thread that ended
it. That is usually a thread-pool thread, because the pipeline does not return to the caller's
context after an operation. So an operation sees the caller's `SynchronizationContext` only when it
started on the sending thread: code that needs the UI thread would work for the first queued item
and fail for the ones after it.

Don't rely on a captured context in an operation. If the work needs a particular thread, the
operation moves it there itself, with a scheduler or a dispatcher it was given. Most often the
better shape is to keep that work out of the operation: return a value, and let the code that
listens to `results` do the rest, for example a bindable value that the binding scheduler delivers
on the UI thread.

**Everywhere else, do not use it.** Code that has a value for a pipeline sends that value on the
pipeline's source stream and reads the results stream. That is a pipeline's interface, and it keeps
the identity of a single value out of code that has no business tracking it. Reaching for `Execute`
from a view model or a command handler is a sign the graph should be wired up instead.

The value goes through `Admit` and `OnCompleted` like any other, so the inner strategy sees no
difference between it and a value that arrived on the source stream. The result reaches the inner
`results` stream as well — `Execute` gives you the same object, it does not divert it.

**The task finishes**, with one exception below. It carries the result when the operation returns
one and the strategy publishes it; it carries the operation's exception when it throws and the
strategy publishes that, and `errors` gets the same exception; it carries the
`MapAsyncDeliveryException` that `errors` gets when a listener throws while the pipeline delivers
the outcome, or when the strategy fails while it decides on the outcome; it carries a
`MapAsyncEndNotRecordedException` when ending the item then fails too, whether or not the strategy
published the outcome, and its `Report` is that same `MapAsyncDeliveryException`; and it is canceled
when a cancellation stops the value, when the strategy refuses it, when the strategy declines to
publish the outcome, or when the pipeline was already disposed.
Declining to publish means nobody wants the result any more, which is a cancellation that arrived
late, so the task treats it as one.

One thing can leave it pending, and it is outside the position `Execute` is for: a custom strategy
that parks a value in the queue forever without cancelling it. Nothing ends such an item, so nothing
completes its task. The documented way to refuse a value — cancel it in `Admit` and do not promote
it — does complete the task, as a cancellation, and every built-in strategy completes it.

A failing transaction is handled rather than excluded. When a transaction is open, `Execute`
defers the value into that transaction's post queue, and a transaction that fails discards the
queue, so the value never arrives. It makes no difference how it fails: a throw from the
transaction's body and a throw while it propagates end the same way. `Execute` registers a
cancellation for exactly that case, so the task ends as canceled. The same holds one level down:
if you call `Execute` from a posted action and that action's own transaction fails, the value is
not admitted and the task is canceled.

There is a second overload taking a `Cell<TInput>`, for when the value to run is whatever the cell
holds at that moment — again, from inside an operation:

```csharp
// currentRequest is a Cell<SaveRequest> that some other part of the graph keeps up to date.
SaveReceipt receipt = await saver.Execute(currentRequest);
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
Maybe<SaveReceipt> receipt = await saver.Execute(pendingRequest);
```

`None` means only that the cell held `None`. Every other outcome is the same as for the overloads
above: a cancellation still cancels the task, and an operation's exception still faults it. If
`TInput` is itself a `Maybe<T>`, a `Cell<TInput>` goes to the plain cell overload instead, which
admits `None` as an ordinary value, and this overload takes a `Cell<Maybe<Maybe<T>>>`.

In F#, the value and cell overloads are members on the returned status, the same as in C#. The
option overload is a type extension in the `SodaFlow.FSharp.Async` module, so it is in scope
wherever you have opened that module to call `mapAsync`. The same rule about where to call any of
them applies:

```fsharp
let! receipt = saver.Execute request
let! current = saver.Execute currentRequest
let! pending = saver.Execute pendingRequest // a Cell<SaveRequest option>; gives SaveReceipt option
```

## Building a result in the transaction

An operation runs outside any transaction — that is the point of it — and the pipeline publishes
what it returns in a transaction of its own. That is fine for a plain value. It is not fine when
the result *contains* part of a graph: a cell, a stream, or a view model built out of them has to
come into existence inside the transaction that sends it, or the first listener can see it before
it is connected.

That is what the second answer is for:

```csharp
StreamSink<DocumentViewModel> documents = Stream.CreateSink<DocumentViewModel>();
StreamSink<Exception> documentErrors = Stream.CreateSink<Exception>();

AsyncMapStatus status = requests.MapAsync(
    results: documents,
    errors: documentErrors,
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
of publishing, not part of the operation.

> [!NOTE]
> `MapAsync` has one overload for each way the strategy can read the input: as it stands,
> through a converter, or not at all. The generated
> [API reference](../api/index.md) carries the full parameter contract for each; the canonical
> one is the overload that takes an `inputConverter`.
