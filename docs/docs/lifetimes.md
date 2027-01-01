---
title: Listener lifetimes
---

# Listener lifetimes

FRP graphs are held together by references, and getting those references wrong is the most
common way to break a SodaFlow program. Listeners that die early stop firing, silently; listeners
that never die leak, also silently. Neither throws.

## One rule

`Listen` returns an `IListener`. The handler runs for as long as you hold that listener, and no
longer. The listener keeps the graph that it observes in memory, and nothing but your reference
keeps the listener. `IListener` is an `IDisposable`, and `Dispose()` stops the handler for every
transaction that starts after it. It takes the place of `unlisten` in Sodium. In F#,
`Listener.unlisten` calls it.

Hold the listener in a field of the object that owns the subscription:

```csharp
this.listener = s.Map(x => x * 2).Listen(Console.WriteLine);
```

In a scoped context, `using` holds the listener and stops it:

```csharp
using (result.Listen(@out.Add))
{
    s.Send(1);
    s.Send(2);
}
```

`ListenOnce` unsubscribes itself after the first firing, and follows the same rule. Hold its
listener until the firing that you wait for.

To hold several listeners as one, use `Listener.CreateComposite`, or `Listener.fromList` in F#. It
gives one listener that stops all of them:

```csharp
this.listener = Listener.CreateComposite([
    totalCell.Listen(this.ShowTotal),
    statusCell.Listen(this.ShowStatus)
]);
```

A view model with bindables as well as listeners can keep them all in a
[`DisposableGroup`](bindable.md#disposal).

The library keeps its own wiring alive. A combinator such as [`Switch`](switch.md) holds the
subscriptions it makes for as long as the stream it returns lives, so the only listener you hold
is your own. A `MapAsync` or `ListenAsync` pipeline returns no stream: what you hold is its status,
and the pipeline stops when nothing holds that. See [Keep the status](async.md#keep-the-status).

Wiring that nothing listens to stops running. A map, a lift, a filter, a merge, a snapshot, or a
switch whose result has no listener disconnects from its inputs after the next time one of them
fires, so later sends do not run it. It still gives the right value: sampling a
disconnected cell computes the value from its inputs, at most once for each change of those
inputs, and listening to it again reconnects it with the value of that moment. The function you
pass to `Map` or `Lift` therefore runs when its value is needed, not on every update, so keep
those functions free of side effects. A function that throws for some input throws from the read
or the listen that needs its value, not from the send that changed the input, and that send
commits. So give such a function an answer for every input, for example a `Maybe`. Stateful
operations such as `Hold` and `Accum` stay connected, because they have to see every update to
keep their state.

## Releasing what a handler uses

`Dispose()` does not wait for a transaction that another thread is running at that moment, and that
transaction can still run the handler. Before you release something that the handler uses, dispose the
listener inside a transaction, which waits for the other one to end:

# [C#](#tab/csharp)

```csharp
Transaction.RunVoid(() => this.listener.Dispose());
this.connection.Dispose();
```

# [F#](#tab/fsharp)

```fsharp
runT (fun () -> listener |> unlistenL)
connection.Dispose()
```

---

## Waiting for one firing

`ListenOnceAsync` gives you the next firing as a `Task<T>`, with an optional
`CancellationToken`. An `await` has no place to keep a listener, so this is the one call that
needs no handle: the sources of the stream hold the wait.

A stream with more than one input, which is a lift, a merge, `Apply`, or a switch, is held by every one of its roots, so the wait lives while any of them does. Lift a
cell you own with one you were handed, and the wait stays after the owner of the handed cell
drops it, for as long as yours lives. A switch is held by the outer cell and by the inner
stream or cell that it selects now, so `Cell.Constant(s).SwitchS().ListenOnceAsync()` waits for
as long as `s` lives.

When nothing can fire the stream anymore, because every one of those sources is unreachable,
the wait goes away with them. The task then never completes, and the code after the `await`
never runs. No exception arrives, and a `finally` block in that method does not run. A token
changes this: while a token that can cancel is reachable, it holds the wait and the stream, and
a cancellation ends the wait with an `OperationCanceledException`.

F#'s `listenOnceAsync` returns an `Async`, which might never run, so it splits the
difference. The listener attaches as soon as you call it, so a firing before you start the
async is not lost, but until the async runs, the async value itself is the only thing
holding the listener. Once it runs, the stream holds the listener until the first firing or
a cancellation. An async that never runs — say, because a cancellation stopped the
workflow before it got there — leaves nothing behind once it's garbage collected.

## The mistake that fails silently

```csharp
// Wrong: nothing holds the listener, so it can be collected and stop firing.
s.Map(x => x * 2).Listen(Console.WriteLine);

// Wrong for the same reason, and easier to write by accident.
s.Map(x => x * 2).ListenOnce(Console.WriteLine);
```

This compiles, runs, and works until a garbage collection happens, after which it silently
stops. The `IListener` from the call is the only thing that keeps the handler alive. Drop it, and
the handler becomes collectable. A
test usually ends before a collection, so it passes. A long session does not.

Hold the listener for exactly as long as you want the subscription to live. `ListenOnce` is the
same method with a shorter lifetime: hold its listener until the firing arrives, or call
`ListenOnceAsync`.

In C#, the analyzer in the `SodaFlow` package reports this mistake as `SF2001`, a warning. It
reports a call to `Listen`, `ListenOnce`, or `ListenOn` whose result is dropped: a statement of the
call alone, a discard, or a local that no later code reads. A local that later code reads, a field,
a return value, an argument, an element of a collection, and a local that a lambda captures all
count as held. So does a `using` declaration, which holds the listener to the end of its block. The
rule sees no further than that: where the listener goes into an object, a list, or a lambda that
nothing holds, it stops at a collection all the same, and the rule does not report it.

The rule also reports a dropped result of `Transaction.Run` when the function that you give it
returns a new listener, as in `Transaction.Run(() => s.Listen(handler));`. When the function puts the
listener in a field or adds it to a `DisposableGroup`, something holds it, and the rule reports
nothing.

A `DisposableGroup` holds a listener only while something holds the group. The rule reports a new
group that the code adds a listener to and never uses again. Keep the group in a field, or dispose
it when you want its listeners to stop.

The rule reports the status that `MapAsync` and `ListenAsync` return in the same way, because the
status holds its pipeline as a listener holds its handler. See [Keep the
status](async.md#keep-the-status).

The IDE offers two fixes for `SF2001`. Choose the one whose lifetime is right for the handler. For
a status, the fixes say "status" where they say "listener" here:

- **Keep the listener in a field.** The fix adds a private field and puts the listener in it, so
  the handler runs as long as the object lives. The IDE offers it in an instance member of a class
  or a record class. A static field holds the listener for the life of the process, thus the IDE
  does not offer the fix in a static member. A field cannot name a type parameter of a method, thus
  the IDE does not offer the fix for a status whose type does, such as `AsyncListenStatus<T>` in a
  generic method.
- **Hold the listener to the end of the block with `using`.** The fix makes a `using` declaration,
  so the handler runs to the end of the block and then stops. The IDE offers it for a statement in
  a block, in C# 8 or later, where code follows the statement in that block. It also offers it for
  a top-level statement, and the handler then runs to the end of the program.

A test that drops a listener on purpose says so with a pragma and a reason:

```csharp
#pragma warning disable SF2001 // The test proves that a dropped listener stops.
s.Listen(seen.Add);
#pragma warning restore SF2001
```

F# has no analyzer in the build, so in F# this stays a matter of care.

## When the framework gives you no teardown hook

Some UI frameworks discard a view without ever calling anything you can hook. A WPF
`UserControl` is the usual case: it goes out of use and is simply dropped, with no `Dispose`,
and `Unloaded` is unreliable enough that you cannot hang teardown off it.

The rule covers this case with no more work. Hold the listener in a field of the control:

```csharp
public partial class RateView : UserControl
{
    // Held so the subscription lives exactly as long as this control does.
    private readonly IListener listener;

    public RateView(RateViewModel vm)
    {
        this.InitializeComponent();
        this.listener = vm.Rate.Listen(r => this.RateText.Text = r.ToString());
    }
}
```

The graph does not keep the handler alive, so the view model does not keep the control alive
either. The field keeps delivery running for as long as the control is alive, and the
control becoming unreachable is what unsubscribes it — lifetime coupling without a teardown
hook. The control and its listener form a reference cycle between themselves, which the
collector reclaims as a unit.

Two things to be clear-eyed about. Teardown is **not deterministic**: between the control
falling out of use and the collection that reclaims it, the handler still fires. That is fine
when it only updates controls nobody is looking at, and not fine when the handler has effects
beyond the control — writing to a store, sending a command — which will keep happening for an
unbounded interval. And the pattern is only as good as the control's collectability: a CLR
event subscription to a long-lived object, a static, or a binding whose source outlives the
control will root the control and the listener with it, leaving a leak that now *looks* like it
handles lifetime correctly.

## Do not `Send` from inside a handler

Neither `StreamSinkExtensionMethods.Send` nor `CellSinkExtensionMethods.Send` may be called from a
handler, and doing so **throws**.

When you need a handler to feed another sink, defer it past the transaction boundary:

```csharp
IListener l = s.Listen(v => Transaction.Post(() => other.Send(v)));
```

Handlers also carry no thread guarantee: make no assumptions about which thread they run on, and
do not block in them.
