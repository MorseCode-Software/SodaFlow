---
title: Transactions
---

# Transactions

The transaction is the reason to use SodaFlow rather than an event bus or a stream of callbacks.
Everything else in the library is in service of this one property.

## The guarantee

Within a transaction, the entire dependency graph updates **atomically**. No listener ever
observes a partially-updated world, and a value derived from two sources that both changed
simultaneously is computed once, from the new value of both.

The failure mode this eliminates is called a *glitch*. Consider a value derived from two others
that always move together:

```csharp
CellSink<int> x = Cell.CreateSink(1);
Cell<int> doubled = x.Map(v => v * 2);
Cell<string> label = x.Lift(doubled, (a, b) => $"{a} -> {b}");
```

In a naive propagation system, sending `2` into `x` might briefly produce `"2 -> 2"` — the new
`x` combined with the stale `doubled` — before settling on `"2 -> 4"`. That intermediate state
never logically existed, but a listener would see it, and code written against it would be
subtly wrong in ways that only show up under load.

SodaFlow does not produce it. `label` fires once, with `"2 -> 4"`.

This is not achieved by ordering listeners carefully. It comes from the dependency graph: each
node has a rank, updates propagate in rank order within the transaction, and nothing fires
until everything it depends on has settled.

## When transactions start

Sending into a sink starts one implicitly and closes it when the send returns. Most of the
time you never think about this.

You need an **explicit** transaction in three situations.

### Making several sends atomic

Two sends means two transactions, and downstream sees two separate updates:

```csharp
firstName.Send("Ada");     // downstream fires
lastName.Send("Lovelace"); // downstream fires again
```

Wrap them, and downstream sees one:

# [C#](#tab/csharp)

```csharp
Transaction.RunVoid(() =>
{
    firstName.Send("Ada");
    lastName.Send("Lovelace");
});
```

# [F#](#tab/fsharp)

```fsharp
runT (fun () ->
    firstName |> sendC "Ada"
    lastName |> sendC "Lovelace")
```

---

Anything lifted from both cells now fires exactly once, with both new values. This matters
whenever a pair of values must never be observed half-changed — coordinates, ranges,
credentials, a selection and its context.

The atomicity holds on the way out too. If the block throws, the transaction fails: nothing it
sent reaches the graph, every cell keeps its previous value, and the exception continues to the
caller. A throw from a listener during propagation fails the transaction the same way. So a
block that sends twice and then throws leaves the graph as it found it, rather than with the
first send applied and the second lost. What the block built is kept, though: a stream, a cell, or a
listener that it made works in the next transaction. That includes a switch: a `SwitchS`, `SwitchB`,
or `SwitchC` that the block made follows the current value of its outer cell. Only the block's sends
are undone.

### Building a graph that must be observed from its first moment

Build the graph **and attach its listeners inside one `Transaction.Run`**. A graph assembled
outside a transaction is assembled across a series of implicit ones — every operation opening
and closing its own — and any firing that happens between two of them has nowhere to land.

`Values` is where this bites hardest, because a `Values` stream fires during the transaction in
which it was **obtained**, not when it is listened to. Getting the stream is itself enough to
spend that firing:

```csharp
// Wrong: obtaining Values opened an implicit transaction and the initial
// firing happened inside it, before anything was listening.
Stream<int> v = c.Values();
IListener l = v.Listen(Console.WriteLine);   // current value already missed
```

Obtain it and subscribe in the same transaction, and the firing has somewhere to go:

```csharp
// Right.
IListener l = Transaction.Run(() => c.Values().Listen(Console.WriteLine));
```

The failure is silent — you still receive every later change, so the stream looks like it works
and merely skipped its first value. Every `Values` test in the suite is wrapped this way.

The same reasoning applies to a graph built in pieces. Wrap the whole construction, including
any `Hold` whose initial value comes from a `Values`, and any listeners you want attached from
the start:

```csharp
Cell<IReadOnlyList<Item>> items = Transaction.Run(() =>
{
    // build the graph, close any loops, attach listeners
    ...
});
```

Transactions are globally serialized, so doing it this way also closes the window between
construction and subscription in which another thread could send something you would never see.

Loops are the other case that requires an explicit transaction: one must be created and closed
inside a single transaction, which is exactly what the functional form (`Stream.Loop`,
`Cell.Loop`, `Behavior.Loop`) handles for you.

If all you need is "the current value, then every change", `Listen` on a cell already delivers
the current value first and needs none of this.

### Reading a consistent snapshot

`Sample` reads a cell's current value immediately. Several `Sample` calls outside a transaction
can straddle an update and give you an inconsistent picture; inside one, they cannot.

```csharp
// Wrong: another thread can commit a move between the two reads, and the point
// you build is one the graph never held.
Point stale = new Point(x.Sample(), y.Sample());

// Right: both reads see the same instant.
Point consistent = Transaction.Run(() => new Point(x.Sample(), y.Sample()));
```

Deriving the value in the graph — `x.Lift(y, static (a, b) => new Point(a, b))` — is better
still, because then there is no read to get wrong. Reach for the wrapped `Sample` at the edge of
the program, where a value has to leave the graph for code that knows nothing about it.

## `Post` and `OnStart`

`Transaction.Post(action)` defers work until after the current transaction closes — or runs it
immediately if there is no current transaction. Use it for side effects that must not run
inside the propagation, such as writing to disk or sending into another sink. It does not
release the lock, so it is not the place to wait for the UI thread: see
[Running work outside the lock](#running-work-outside-the-lock). The action runs
in a transaction of its own, under the same rule as a block: if it throws, nothing it sent
reaches the graph, every cell keeps its previous value, and the exception continues to whoever
ran the transaction that posted it.

Posted actions run one after another, each in its own transaction, once the transaction that
posted them has committed. One that throws does not stop the ones after it, and it does not undo
the transaction that posted it, whose sends have already reached the graph. When the queue is
done, a single exception is rethrown as it is, and several come out together in an
`AggregateException`, in the order the actions were posted. The elements of `Operational.Split`
follow the same rule: one element whose listeners throw does not stop the elements after it.

An action that a failed transaction drops never runs, which matters when something waits for it:
a `TaskCompletionSource`, or a callback into another library. For that case, `Post` takes a
second action, a release: `Transaction.Post(action, onFailure)` in C#, and
`Transaction.postWithFailureHandler onFailure action` in F#. The release runs once, only if the
action does not run or throws, with the exception behind the failure. It runs after the
transaction lock is free, with no transaction open, so a send or a post from it arrives. If it
throws, its exception comes after the one that caused it. Nothing else about it is fixed: a
transaction on another thread can run first, and its place among the other posted actions can
change. Use a release to free whatever waits, and not to read cells or to undo state outside the
graph.

A posted action that fails also takes with it whatever it deferred in turn. The actions it posted
do not run, and if one was posted with a release, the release runs with the exception that failed
the action. A value it pushed through `Operational.Defer` or `Operational.Split` does not arrive.
An element of `Split` whose transaction fails behaves the same way. This is the rule for any
transaction: one that fails leaves nothing behind for later.

Deferred work can defer more work, and that chain has to end. A value that finds its way back to
its own source through `Operational.Defer`, `Operational.Split`, or a posted action that posts
again, with nothing on the way to stop it, makes a new transaction for every lap. Left alone it
would never finish, and the call that started it would never return. SodaFlow stops such a chain
when it is 100,000 laps deep and throws `DeferredChainLimitException` from that call. It cannot
tell a chain with no end from one that ends later, so a chain that needs more laps than that is
stopped as well. The laps that ran have committed, so their values stay in the graph. Whatever
was still waiting does not run, and a post that was waiting gets its release. The limit counts how
deep the chain goes, not how much work there is: splitting a single list of a million elements is
one lap. If you meet the exception, give the feedback an end, with a `Calm` so that an unchanged
value stops, or a filter for the case that is finished.

Releases make a chain of their own. A release runs after the transaction lock is free, and a
transaction that it opens runs its own releases before it returns, so a release that posts again
every time its action fails goes one level deeper on the thread each time. SodaFlow allows 32
levels. At that depth, a new transaction or post on that thread throws
`DeferredChainLimitException` before it starts, so that last post runs neither its action nor its
release, and the exception comes out of the call that started the first transaction. Every release
that is already waiting still runs. Nothing real comes close to that depth: give a retry a bound,
and where you can, retry after a delay, which starts again from a timer. MapAsync is the one part of
SodaFlow that can go that deep, when each operation calls `Execute` before its first `await`, and it
moves that work to the thread pool at the limit rather than throw.

Sending into a sink from inside a listener is the classic mistake. The XML docs on `Listen` say
it directly: neither `StreamSinkExtensionMethods.Send` nor `CellSinkExtensionMethods.Send` may
be called from inside a handler. If you need that, `Post` it.

```csharp
IListener l = s.Listen(v => Transaction.Post(() => other.Send(v)));
```

`Transaction.OnStart(action)` runs an action whenever any transaction begins, and returns a
registration; dispose it to remove the action again, from the next transaction on. Its stated
purpose is implementing a time or alarm system, and that is what `TimerSystem` uses it for:
the hook is where a clock advances itself in step with transactions, and disposing the timer
system is what removes it. An action registered here may start transactions of its own without
the hooks recursing. Instrumentation is a reasonable secondary use, but this is a low-level
integration point rather than a debugging aid: the hook runs at the start of every transaction
in the process, so it has a cost, and it stays until something disposes the registration.

`Transaction.IsActive()` reports whether a transaction is currently running, which is
occasionally useful in library code that must behave differently depending on its caller.

## Running work outside the lock

A transaction holds one lock for the whole process from its start to its end, and everything that
runs as part of it runs under that lock. That is what makes it atomic. It also means that code
inside a transaction must not wait for another thread: if that thread opens a transaction of its
own, it waits for the lock, and the lock is not released until the wait ends. On a UI thread this
is not a rare case, because commands and two-way writes open transactions there.

Where each kind of callback runs:

- A `Listen` handler runs inside the transaction, under the lock. Keep it short, and never wait in
  it for another thread.
- An action passed to `Transaction.Post` runs after the transaction commits, but in a transaction
  of its own, so it holds the lock too. It is the place to send into a sink, not to wait for
  another thread.
- A `ListenOn` handler runs outside the lock. `ListenOn` takes a post function as well as the
  handler. It calls the post function inside the transaction with each value, and the handler runs
  wherever that queue runs it: on the UI thread, for the `Post` of a dispatcher or a
  `SynchronizationContext`.
- The functions given to `MapAsync` start after the lock is released. See
  [Asynchronous work](async.md).

# [C#](#tab/csharp)

```csharp
// Captured on the UI thread.
SynchronizationContext ui = SynchronizationContext.Current!;

IListener chartListener = prices.ListenOn(post: a => ui.Post(_ => a(), null), handler: p => chart.Add(p));
```

# [F#](#tab/fsharp)

```fsharp
// Captured on the UI thread.
let ui = SynchronizationContext.Current

let chartListener =
    prices |> Stream.listenOn (fun a -> ui.Post((fun _ -> a.Invoke()), null)) chart.Add
```

---

Because the post function is called inside the transaction, the queue receives the values in
transaction order, even when the transactions come from different threads. For the same reason,
the post function must only queue the action: if it ran the action, or waited for it, the handler
would be back under the lock. A cell's handler gets the current value first and then each update,
as with `Listen`, and the listener has to be kept for as long as the handler should run. Once
`Dispose` returns on the thread that runs the queue, the handler does not run again, even for a
value that was already queued.

In an application that uses data binding, pass the binding scheduler instead. See
[Running a listener on the UI thread](bindable.md#running-a-listener-on-the-ui-thread).

## Simultaneity

Two streams fire "simultaneously" when they fire in the same transaction. This is common when
both derive from a shared source.

`Merge` requires you to say what happens then — its second argument combines the two values:

```csharp
Stream<int> both = a.Merge(b, (x, y) => x + y);
```

`OrElse` is the shorthand for "take the left one and drop the right":

```csharp
Stream<int> either = a.OrElse(b);
```

There is no version that fires twice. Two firings in one transaction is precisely what the
model forbids, and being forced to state the resolution is the point rather than an
inconvenience — it surfaces a decision you were making implicitly anyway.

The same reasoning explains the `coalesce` argument on `Stream.CreateSink`. If your imperative
code might send twice within one transaction, that overload says how to combine them:

```csharp
StreamSink<int> s = Stream.CreateSink<int>((older, newer) => newer);
```

Without it, sending twice in one transaction is an error rather than a silent last-write-wins.
