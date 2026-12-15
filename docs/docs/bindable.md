---
title: Data binding
---

# Data binding

A XAML binding engine wants `INotifyPropertyChanged` properties and `ICommand`s. A SodaFlow
graph has cells and streams. The bindable object model is the bridge: a cell or a sink goes
in, and what comes out is an object WPF or Avalonia can bind to, with neither side knowing
about the other.

That is what lets a view model be a plain `netstandard2.0` library with no UI reference at
all — see [the samples](samples.md), where exactly one view model drives both a WPF and an
Avalonia head.

It lives in a separate package; see [Which package do I install?](packages.md).

```bash
dotnet add package SodaFlow.Bindable.ObjectModel
```

## The shape of it

```csharp
using System;
using SodaFlow;
using SodaFlow.Bindable.ObjectModel;
using SodaFlow.Functional;

StreamSink<Unit> increment = Stream.CreateSink<Unit>();
StreamSink<Unit> reset = Stream.CreateSink<Unit>();

Stream<Func<int, int>> edits = new[]
{
    increment.MapTo<Unit, Func<int, int>>(n => n + 1),
    reset.MapTo<Unit, Func<int, int>>(_ => 0)
}.OrElse();

Cell<int> count = edits.Accum(0, (edit, n) => edit(n));

// The view model's properties, built by the factory it was given.
IOneWayBindableValue<int> countValue = factory.CreateOneWay(count);
IBindableAction incrementCommand = factory.CreateBindableAction(increment);
IBindableAction resetCommand = factory.CreateBindableAction(reset, count.Map(n => n != 0));
```

Notice what is absent: no `count` field, no `OnPropertyChanged("Count")`, and nothing that
re-checks whether Reset should be enabled. Enablement is just another cell, so the command
follows the cell and the cell follows the count. They cannot disagree.

## What you can turn into a bindable

Every bindable comes from an `IBindableFactory`; there is no other way to build one.

| You have | You call | You get | Direction |
| --- | --- | --- | --- |
| `Cell<T>` | `CreateOneWay(cell)` | `IOneWayBindableValue<T>` | Graph to view |
| `CellSink<T>` | `CreateTwoWay(sink)` | `ITwoWayBindableValue<T>` | Both |
| `Cell<T>` + `StreamSink<T>` | `CreateTwoWay(cell, editsStreamSink)` | `ITwoWayBindableValue<T>` | Both |
| `StreamSink<T>` | `CreateBindableAction(sink)` | `IBindableAction<T>` | An `ICommand` |

Two `CreateTwoWay` overloads exist because there are two situations. A `CellSink<T>` is the simple
one: the view is the only writer, and the sink is authoritative. Passing a `Cell<T>` and a
separate `StreamSink<T>` is for when the graph computes the value but view edits have to enter
as their own stream — validation, normalization, or any other rule between the edit and the
value.

Each also takes an optional `IEqualityComparer<T>`, used to suppress no-op writes.

There is no write-only bindable. A value that starts in the view, such as a selection or a
scroll offset, is a two-way value on a `CellSink<T>`: the view writes it, the graph reads it, and
the view reads back whatever the graph settled on. Something the view only sends, with no value
to show, is a bindable action whose `CommandParameter` carries it.

Every bindable implements `IBindable`, which is just `IDisposable`. Reading bindables expose
their backing `Cell<T>`, and bindable actions expose `IsEnabledCell` and `FiringsStream`, so a
bindable can be composed back into the graph rather than being a dead end.

A one-way value and a two-way value are each an `IReadableBindableValue<T>`, but a two-way value is
not an `IOneWayBindableValue<T>`: that type promises that no binding writes the value. Type a member
as `IReadableBindableValue<T>` when it takes either kind.

## Bind to `.Value`, not to the property

A bindable value is an *object whose `Value` changes*, not the value itself. The property name
raised on `PropertyChanged` is always `"Value"`, so the binding path carries it:

```xml
<TextBlock Text="{Binding Count.Value}" />
<Button Command="{Binding Increment}" />
```

Binding to `{Binding Count}` shows a type name instead. Commands are the exception — they are
`ICommand` implementations already, so they bind directly.

> [!NOTE]
> WPF needs `UpdateSourceTrigger=PropertyChanged` on a two-way `TextBox`, or it writes the
> source only when the box loses focus and nothing reaches the graph while the user types.
> Avalonia writes on every keystroke by default.

## Two-way writes are optimistic

The graph stays authoritative, but a setter that waited for a round trip would fight the
user's caret. So the setter updates its cached value immediately — the binding engine reads
back exactly what it wrote — and then pushes the value into the graph. Once the graph settles,
a reconciliation pass samples the cell and corrects the cached value if the graph changed or
rejected the write.

The visible consequence is that an input mask which upper-cases text, or a validation rule
which discards a value, corrects the view a moment after the keystroke rather than blocking
it. Setting a value the comparer considers unchanged does nothing at all.

## When the graph throws on a write

A rejected value is something the graph expresses by not accepting it; the refresh above shows
the result. An exception thrown while the write propagates — a bug in a `Map` lambda, say — is
different, and the setter does not hand it back to its caller. The caller is the binding engine,
and binding engines catch what a setter throws. Avalonia turns it into a validation error, which
the two-way refresh clears a moment later, or, for a property without data validation, discards
it outright. Either way the bug disappears and the control is left showing a value the graph
never took.

So the setter posts the exception to the binding scheduler instead, which throws it on the UI
thread with its original stack trace, outside the binding engine. On a dispatcher it reaches the
application's unhandled-exception handler, which by default stops the application. A two-way
value schedules its refresh first, so by then it already shows the cell's value again.

If the application can recover from such a failure, say by logging it, telling the user, and
carrying on, give the factory a handler of failed writes: `new BindableFactory(scheduler,
handleWriteFailure)` in C#, or `BindableFactory.createWithWriteFailureHandler scheduler
handleWriteFailure` in F#. A two-way value from that factory then posts a call to the handler
instead of the exception, still on the UI thread and still after its refresh. The handler receives
a `BindableWriteFailure` with the exception and the value the view wrote. By then the graph has
discarded the failed transaction and the control shows the cell's value, so the application can
continue once the handler returns. A handler that throws sends its exception on to the
application's unhandled-exception handler, as if there were no handler.

Only failed writes go to that handler. An exception from a `PropertyChanged` or
`CanExecuteChanged` handler comes from code the library does not own, such as a converter or
code-behind, and still goes to the application's unhandled-exception handler.

Two cases still throw where they did. With `BindingScheduler.Immediate` the post runs at once, so a
test that sets `Value` directly gets the exception from the setter, or, with a handler of failed
writes, sees the handler run before the setter returns. A setter called from a handler that the
scheduler is running differs: its post waits for the handler, so the exception comes out of the call
that started the chain, as the part on the scheduler below describes, and a handler of failed writes
runs at that point instead. And a setter called inside an open transaction, which happens when a
nested message loop delivers the write from a callback, holds its write until that transaction ends
and releases its lock. The write then runs in a transaction of its own, even if the open one failed
for some other reason, and its exception comes out of the code that opened the transaction, together
with that transaction's own exception if it had one. A command's `Execute` inside an open
transaction waits the same way.

If you write your own `IBindingScheduler`, let a posted action throw. A scheduler that catches it
and carries on hides the bug again. Two more rules: run posts in the order they were made, and run
a post made inside a transaction even when that transaction fails. A scheduler that drops those
posts loses them. A bindable value catches up at its next update, but a post that is not a refresh
is gone for good, such as the notification a command sends when it is disposed. A dispatcher keeps
every post without being asked.

## Commands

`CreateBindableAction` turns a `StreamSink<T>` into an `ICommand`. The `CommandParameter` is
carried through to the stream, and enablement comes from an optional `Cell<bool>` — omit it
and the command is always enabled. `CanExecuteChanged` is raised for you when that cell
changes; nothing raises it by hand. Changes that reach the UI thread together raise it once, for
the last value, and not at all if that leaves `CanExecute` where it was.

The command checks its enablement twice. `CanExecute` answers from a copy of the cell that the
binding scheduler carries to the UI thread, so for a moment after the cell changes it can still
say the command is enabled. When the command fires, it reads the cell again in the transaction
that sends the parameter, and sends nothing if the cell is false. That is the same check a `Gate`
on the sink would make, so you don't need to add one with the same cell. The check covers only
what the command sends: code that sends into the sink directly is not gated.

A disposed action reports `CanExecute` as false, so a torn-down view model cannot be invoked
through a stale binding. An `Execute` that is still waiting for an open transaction to end when
the action is disposed sends nothing, just as a two-way value drops a write that is waiting when
it is disposed.

For a `StreamSink<Unit>` the parameterless overload wins overload resolution and yields the
non-generic `IBindableAction`, whose command ignores its `CommandParameter`. A
`StreamSink<Maybe<T>>` gives a command whose `CommandParameter` can be null, a `T`, or a
`Maybe<T>`.

The compiler makes both choices from the type of the sink. A method that is generic in `T`, or a
call that writes the type argument, as in `CreateBindableAction<Unit>(sink)`, reaches the generic
overload instead. For `Unit` the factory still builds a command that ignores its
`CommandParameter`, typed as `IBindableAction<Unit>`. For a `Maybe<T>` it throws an
`ArgumentException`: that command has to know the inner type, so call `CreateBindableAction` with
the sink typed as `StreamSink<Maybe<T>>` and no type argument.

## The binding scheduler

Notifications have to reach the UI on the UI thread. An `IBindingScheduler` does that, and the
factory holds the one that every bindable it builds uses. `BindableFactory` requires one:

```csharp
// At startup, on the UI thread.
IBindableFactory factory = new BindableFactory(SynchronizationContextBindingScheduler.Capture());
```

Hand that factory to each view model, through its constructor. A bindable never picks a
scheduler for itself, so the thread a view model happens to be built on changes nothing: build
it on any thread, and its notifications still reach the thread the factory was given.

`SynchronizationContextBindingScheduler` sends everything one transaction posts to the UI thread
as a single job, in the order it was posted. The UI therefore gets all of a transaction's changes
in one turn of its message loop, with nothing else running in between. That matters to a control
whose properties depend on each other. When a transaction changes a combo box's list and its
selected item together, both arrive in the same job, so the control can apply them as a pair
instead of reacting to a new list whose selection hasn't arrived yet. If one of the posted actions
throws, the rest of the job still runs, and the exception is thrown once they have finished.

There is no process-wide default and no fallback. `BindableFactory` throws
`ArgumentNullException` for a null scheduler, so a missing scheduler fails at the one line that
builds the factory.

`BindingScheduler.Immediate` runs handlers on the calling thread, which is what tests and headless
hosts want. With no transaction open it runs them at once. Inside a transaction it runs them as
soon as that transaction ends and releases its lock, whether it committed or failed, which is when
a dispatcher would run them too. Either way it never opens a transaction around a handler, so each
value a handler sends commits on its own, as it would on the UI thread.

Inside a handler it keeps the order a dispatcher gives. A notification caused by a send in the
handler waits until the handler returns, rather than arriving before that send returns, and the
scheduler then runs the waiting handlers one after another on the same thread, before the first
send returns. So a chain of handlers that each send the next value runs to its end however long it
is, and the stack does not grow; as on a dispatcher, a chain that never stops never returns. If one
of those handlers throws, the rest still run, and the exception comes out of the call that started
the chain once they have finished. Two or more come out together in an `AggregateException`.

## Running a listener on the UI thread

A handler passed to `Listen` runs inside the transaction, which holds a lock for the whole process
until it ends. A handler that waits for the UI thread, as `Dispatcher.Invoke` does, therefore
deadlocks as soon as the UI thread opens a transaction of its own, and commands and two-way writes
do exactly that. A listener must not wait for the UI thread.

`ListenOn` gives each value to the binding scheduler instead, which runs the handler on the UI
thread after the transaction has ended:

```csharp
// The handler runs on the UI thread, with no transaction open.
IListener statusListener = status.ListenOn(scheduler: scheduler, handler: s => statusBar.Text = s);
```

Pass the scheduler that the `BindableFactory` was given, so that the handler and the bindables
reach the UI through the same queue, in the order of their transactions. The handler can send to
a sink. In F#, pass the scheduler's `Post` as the post function:
`status |> Cell.listenOn scheduler.Post (fun s -> statusBar.Text <- s)`.

This is the `ListenOn` of SodaFlow with the scheduler's `Post` as its post function.
[Running work outside the lock](transactions.md#running-work-outside-the-lock) says what that
function must do, and what else runs inside the lock and outside it.

## Disposal

Every bindable owns a subscription into the graph, which is why `IBindable` is `IDisposable`.
A view model keeps them in a `DisposableGroup` and disposes the group in its own `Dispose`.
`Add` hands back what it was given, so one line builds a bindable, registers it, and stores it:

```csharp
private readonly DisposableGroup disposables = new();

public AccountViewModel(IBindableFactory factory, Account account)
{
    this.Name = this.disposables.Add(factory.CreateOneWay(account.NameCell));
    this.Deposit = this.disposables.Add(factory.CreateBindableAction(account.Deposits));
}

public IOneWayBindableValue<string> Name { get; }

public IBindableAction<decimal> Deposit { get; }

public void Dispose() => this.disposables.Dispose();
```

The group takes any `IDisposable` of a reference type, so a `MappedItems` or a listener the view
model holds goes in the same place as its bindables. A struct such as a
`CancellationTokenRegistration` goes in as `Add<IDisposable>(registration)`. The group disposes the
objects in the order it took them, once: a second `Dispose` does nothing, and anything added after
the dispose is disposed at once rather than leaked. If a dispose throws, the rest are still
disposed, and the exception comes out of `Dispose` after the last one; two or more come out together
in an `AggregateException`. That is the same rule the binding scheduler follows. See
[Listener lifetimes](lifetimes.md) for why the subscription needs holding onto in the first place.

A bindable follows its cell from the moment it is built until it is disposed, whether or not a
view is showing it. Every change to the cell is delivered to the UI thread, so a bindable that
nothing is bound to still costs a little UI-thread time at each change. That is what keeps every
bindable at the same point as the ones on screen: a view that is shown again reads values that
belong together, never a mix of older and newer ones. For most views the cost does not matter.
When a view model holds thousands of bindables behind a view that is often closed while its data
changes quickly, dispose those bindables when the view closes, and build new ones when it opens.

## Testing, and injecting the scheduler

Because a view model takes its `IBindableFactory` through its constructor, a test builds it with
`new BindableFactory(BindingScheduler.Immediate)` in place of the real one. Without that
substitution, assertions would race the UI thread's message pump. `IBindableFactory` is an
interface, so a test can also supply its own.

## F#

The F# package builds bindables the same way, through an `IBindableFactory`:

```fsharp
open SodaFlow.FSharp
open SodaFlow.Bindable.ObjectModel
open SodaFlow.FSharp.Bindable.ObjectModel

let factory =
    BindableFactory.create (SynchronizationContextBindingScheduler.Capture())

let incrementSink = sinkS<unit> ()
let count = incrementSink |> accumS 0 (fun _ n -> n + 1)

let countBindable = factory.CreateOneWay count
let increment = factory.CreateBindableAction incrementSink
```

`CreateOneWay`, `CreateTwoWay`, and `CreateBindableAction` have the names of the C# members and
take an optional comparer or enablement cell. `CreateBindableOptionAction` is the command whose
`CommandParameter` can be null, a `'T`, or a `'T option`. `CreateBindableAction` builds that same
command when it is given an option sink, and a command that ignores its `CommandParameter` when a
`unit` sink reaches it from a function that is generic in `'T`.

`BindableFactory.create` gives the factory as an `IBindableFactory`. F# implements an interface
explicitly, so a `BindableFactory` has no member to call until it is cast to that interface, and
`create` does the cast for you. A test passes `BindingScheduler.Immediate`.

The [FSharpCounter sample](https://github.com/MorseCode-Software/SodaFlow/tree/main/samples/FSharpCounter)
is a complete F# view model: its interface, the graph, tests that click its commands, and an
Avalonia head that binds to it.

> [!NOTE]
> The generated [API reference](../api/index.md) carries the full parameter contract for every
> C# overload. It does not cover `SodaFlow.FSharp.Bindable.ObjectModel`: DocFX renders an F#
> assembly in its compiled shape, which misleads more than it helps, so the F# packages are
> deliberately absent from it. See [F# and the API reference](fsharp-api.md). The F# functions
> are documented in their own source.
