---
title: Feedback loops
---

# Feedback loops

Some values depend on their own past. A running total, a state machine, a position updated by
velocity — each needs its previous value to compute its next one. That is a circular reference,
and ordinary construction cannot express it: you must pass the value to itself before it exists.

A loop resolves this with a forward declaration. You get a placeholder, build the graph that
refers to it, and then say what it was a reference to.

## Try `Accum` and `Collect` first

The common case is an accumulator, and `Accum` and `Collect` are loops that are already written:

```csharp
Cell<int> total     = s.Accum(0, (v, acc) => v + acc);
Stream<string> outp = s.Collect(0, (v, st) => (ReturnValue: $"#{st}", State: st + 1));
```

Write a loop yourself when the feedback path has logic that `Accum` and `Collect` cannot express,
typically when it goes through other cells or through a `Switch`.

## Writing a loop

`Stream.Loop<T>()`, `Cell.Loop<T>()`, and `Behavior.Loop<T>()` give your block the placeholder, a
`LoopedStream<T>`, `LoopedCell<T>`, or `LoopedBehavior<T>`. They take back the definition that the
block returns, and they close the loop for you, in the explicit transaction that it needs.

# [C#](#tab/csharp)

```csharp
StreamSink<int> s = Stream.CreateSink<int>();

// A running total: each firing adds to the total so far.
Stream<int> total = Stream.Loop<int>()
    .WithoutCaptures(l => s.Snapshot(l.Hold(0), (n, o) => n + o));

using (total.Listen(Console.WriteLine))
{
    s.Send(1);   // 1
    s.Send(2);   // 3
    s.Send(3);   // 6
}
```

# [F#](#tab/fsharp)

```fsharp
let s = sinkS<int> ()

// A running total: each firing adds to the total so far.
let total =
    loopWithNoCapturesS (fun l -> s |> snapshotC (l |> holdS 0) (+))

use _ = total |> listenS (printfn "%d")
s |> sendS 1   // 1
s |> sendS 2   // 3
s |> sendS 3   // 6
```

---

Read the C# version from the inside out. `l` is the placeholder for the stream that the block
defines. It is a `LoopedStream<int>`, which is a `Stream<int>` that you can use anywhere a stream
goes. `l.Hold(0)` makes a cell of the running total that starts at zero. Each firing of `s` takes
a snapshot of that cell and adds to it. The result is what `l` stands for, and `WithoutCaptures`
closes the loop with it.

These samples hold the listener in `using` and `use`. A handler runs only while something holds
its listener, and the scope does that here and stops the listener at its end. See
[Listener lifetimes](lifetimes.md).

The block cannot get a loop wrong. The placeholder has no method that closes it, so you cannot
close it twice, forget to close it, or close it in a different transaction. The block's return
value is the definition.

### Capturing extra values

Sometimes the block makes something else that you want next to the looped value. `WithCaptures`
returns both:

```csharp
StreamSink<int> s = Stream.CreateSink<int>();

(Stream<int> total, Stream<int> doubled) = Stream.Loop<int>()
    .WithCaptures(l => (
        Stream: s.Snapshot(l.Hold(0), (n, o) => n + o),
        Captures: s.Map(v => 2 * v)));
```

`Stream` is what the loop resolves to, and `Captures` is anything else you want out. In F#,
`loopS` returns a struct tuple of the looped value and the captures, and `loopWithNoCapturesS` is
the shorter form when there is nothing extra.

### Several loops

Blocks nest, so several loops can be open at once. If you know the number of loops only at run
time, a recursive function can open one block for each call. The innermost call builds what uses
them. When you build an object rather than a single value, use a [forward
reference](#forward-references).

### Passing a placeholder on

Where a placeholder goes to code that wants the plain type, `AsStream`, `AsCell`, and `AsBehavior`
convert it without a cast. The plain types have the same three methods, which return their
receiver. The [loop analyzer](#the-loop-analyzer) reads them as a mark: put the mark at the
argument it is about, as in `new Row(amount.Lift(total, …).AsCell())`. A mark on the placeholder
itself covers every value made from it.

## Reading a looped value

A looped value has no value until its loop closes. Thus, `Sample` on a looped cell in the block
asks for a value that does not exist yet, and throws. Use `SampleLazy` (`sampleLazyC`), which
waits until the loop closes and there is a value to read.

Each operation that takes a starting value has a lazy form, for a starting value that comes out of
the loop. The lazy forms are `HoldLazy`, `AccumLazy`, `CollectLazy`, and `Cell.ConstantLazy`. Each
takes a `LazySample<T>` where the plain form takes a value. The F# names follow the same rule:
`holdLazyS`, `accumLazyS`, and `collectLazyS`.

A `LazySample<T>` is not a `Lazy<T>`, and your code cannot force it. The library reads it once in
the transaction that asked for it. A sample of a cell gives the committed value of the cell, which
is the value that `Sample` gives. Thus, `HoldLazy` works as `Hold` does with `Sample`, and it also
works while the loop is open. Every cell that starts from the sample gets that one value. The
sample keeps it if the transaction fails, so a cell built in a failed transaction starts from the
value at the build, as a `Hold` of `Sample` does. If the transaction failed for another reason and
reading the sample then throws, you get that exception after the first one, in one
`AggregateException`. These make one:

- `SampleLazy`, from a cell.
- `Map`, from another lazy sample.
- `Lift`, from up to eight lazy samples.
- `LazySample.Defer` (`lazySample`), from a function, when the starting value is not a sample of
  the graph.

The library runs a function that you give to any of these when it reads the sample, at a time it
does not promise, and again at the next read if the function throws. Keep it pure, and do not send
from it.

The two often go together. A fold whose start comes from the collection that it folds over needs
both:

```csharp
Cell<ImmutableHashSet<int>> drainable =
    accounts.ItemChangesStream.AccumLazy(
        // The keys already in the collection, read lazily because this is that collection.
        initialState: accounts.SnapshotCell.SampleLazy().Map(/* ... */),
        // The keys each change adds or removes.
        f: static (changes, keys) => /* ... */);
```

That is from the Accounts sample. The set that it accumulates starts from the accounts already
there, which is a read of the collection whose changes it folds.

## Forward references

A loop lets you refer to a cell before it exists. `ForwardReference` is the same idea for one
value rather than a series of values:

# [C#](#tab/csharp)

```csharp
Node node = ForwardReference<Node>.WithoutCaptures(
    reference => new Node(new Child(reference.AsCell())));
```

# [F#](#tab/fsharp)

```fsharp
let node = forwardReferenceWithNoCaptures (fun reference -> Node (Child reference))
```

---

The block gets a `LoopedCell<Node>`, and `AsCell` passes it on as the `Cell<Node>` that the child
wants. The cell has no value until the call returns, and holds the finished node from then on.
Thus, two objects that each need the other at construction can both be complete.

`WithCaptures`, and `forwardReference` in F#, return anything else that the construction makes, as
for a loop. In C#, you give the value type on `ForwardReference<T>` and the compiler infers the
capture type. In F#, the compiler infers both.

A read of the reference in the block throws, as a read of any looped value does.

### An object under construction

Use this form when a factory builds an object whose own graph feeds it. An example is a view model
whose buttons edit the collection of its rows. Do not make a loop for each stream. Build the whole
object in one `ForwardReference<T>`. Keep each looped stream or cell in a private field of the
object, or use the property that already exposes it. Then read it back from the looped object with
`SwitchS` or `SwitchC`:

```csharp
public static IAccountsViewModel Create() =>
    Transaction.Run(static () =>
        ForwardReference<AccountsViewModel>.WithoutCaptures(static viewModelLoop =>
        {
            // The collection is fed from edits that do not exist until the rows do, and the rows
            // come from the collection. Edit is the collection's edit type, shortened here.
            Stream<Edit> depositsLoop = viewModelLoop.Map(static vm => vm.deposits).SwitchS();

            ReactiveCollection<int, AccountIdentity, AccountState> accounts =
                ReactiveCollection.Create(initialItems: AccountSeed.Items, depositsLoop);

            // ... the rest of the graph, ending with the deposits the rows on the page send ...

            return new AccountsViewModel(rows: rows, deposits: deposits);
        }));
```

The forward reference holds the finished object, so `SwitchS` on a field of it is the stream that
the object has at the end. One reference stands for each looped value of the object, however many
streams and cells feed back. In F#, the same shape is `forwardReferenceWithNoCaptures` with
`switchS` or `switchC`.

## The loop analyzer

A read of a looped value before its loop closes throws at run time. The `SodaFlow` package also
has a Roslyn analyzer that finds the common forms of this mistake when a C# project builds. It runs
in every C# project that references `SodaFlow`, directly or through another SodaFlow package, with
no setup. It does not check F#, because a Roslyn analyzer runs only in the C# compiler. In F#, the
exception at run time is the check.

To silence a rule, add its id to `NoWarn` in the project file, or set its severity in
`.editorconfig`. The analyzer still loads. To remove the analyzer from a project, take it out of the
list that the build gives the compiler:

```xml
<Target Name="RemoveSodaFlowAnalyzer" BeforeTargets="CoreCompile">
  <ItemGroup>
    <Analyzer Remove="@(Analyzer)" Condition="'%(Analyzer.NuGetPackageId)' == 'SodaFlow'" />
  </ItemGroup>
</Target>
```

`ExcludeAssets="analyzers"` on the package reference does not remove it: the .NET SDK still gives
the analyzer to the compiler.

The analyzer needs the C# compiler of the .NET 8 SDK or of Visual Studio 2022 17.8, or a later
one. An older compiler does not run it and gives warning `CS9057` instead, which fails a build that
treats warnings as errors. If you build with an older compiler, remove the analyzer with the target
above.

The same analyzer also has `SF2001`, for a listener or an async status that nothing holds.
[Listener lifetimes](lifetimes.md#the-mistake-that-fails-silently) describes it.

The analyzer reads the code that runs while a loop is open: the function that you give a loop
block or a forward reference, and the methods, constructors, local functions, and property getters
of your project that it calls. The function can be a lambda, a method given by name, or a local
that holds one of those. It follows a value made from the placeholder through locals, fields,
collections, and those calls.

### The rules

Each rule is a warning, except `SF1003` and `SF1007`. Those two are infos: you see them in the
editor, and the build stays quiet.

| Rule | Reports | What to do |
| --- | --- | --- |
| `SF1001` | A read of a value made from the placeholder while the loop is open: `Sample()`, the `Value` of a bindable or a write to it, or `CanExecute`, `Execute`, or `Dispose` of a bindable action, also through the `Dispose` of a `DisposableGroup` that holds it. | Use `SampleLazy` or a lazy form, or move the read into a callback. |
| `SF1002` | A loop whose definition depends on its own placeholder with nothing to break the cycle. It throws `DependencyCycleException`. With `ForwardReference`, a member defined by reading that same member back through the reference. | Put a hold that the definition samples, `Operational.Defer`, or a timer in the cycle. |
| `SF1003` | A value made from the placeholder that goes to code the analyzer cannot read, and that could read it. Also a block whose function the analyzer cannot find, such as a delegate from a field or a parameter, or a virtual method. | If that code does not read the value before the close, [mark the argument](#code-the-analyzer-cannot-read). |
| `SF1004` | A method, constructor, local function, or lambda of your project that reads a looped value that it gets from the block. Reported at the argument. | As for `SF1001`, in that code. |
| `SF1005` | A call that reads a member of an object built in the block before that member is ready, or a helper that reads a field that the block set. Reported at the call. | Make the call after the block, or in a callback. |
| `SF1006` | A loop whose initial value reads the loop. With `ForwardReference`, a member whose first read needs its own value. | Give the loop an initial value that does not read the loop. |
| `SF1007` | A read in a run of timers that happens only under a condition the analyzer cannot decide. | Make sure that the condition is false while the loop is open, or move the run after the block. |

### What is not reported

- **A read in a callback.** The function of a `Snapshot`, a `Listen`, or a `Map` of a stream runs
  after the loop closes.
- **A read after the block**, through a capture or a property of the object that it built.
- **A lambda or local function that nothing in the block calls.** The analyzer reads a function
  where it runs, not where you write it.
- **The function of a `Map` or `Lift` of a cell, until something reads the cell.** That function
  runs at the first read of the cell, not when you build it, so a cell that you only keep is
  harmless. The same goes for the predicates, selectors, and sort orders of a collection view.
- **A sample of a `Hold` with a plain initial value.** A read in the block gives the initial value,
  because a firing of the stream lands after the close. The same goes for an `Accum` and for a cell
  sink.
- **A call that the compiler removes**, such as `Debug.WriteLine` in a release build.

### Code the analyzer cannot read

`SF1003` is for code that could read the value and that the analyzer cannot see into: a delegate
from elsewhere, a method in another assembly that uses SodaFlow, or a chain of your own calls
deeper than the analyzer follows. Code that does not know SodaFlow, such as `List<T>` or LINQ,
cannot sample a cell, so a value given to it is not reported.

If you know that the code does not read the value before the close, put `AsCell()`,
`AsBehavior()`, or `AsStream()` on the argument. These methods change nothing at run time. The
analyzer reads them as your promise and stays quiet, unless it can see the callee break the
promise.

To silence a report for a reason of your own, use a pragma with the reason:

```csharp
#pragma warning disable SF1002 // The cycle is the subject of this test.
```

To make `SF1003` a warning, set its severity in your `.editorconfig`:

```ini
dotnet_diagnostic.SF1003.severity = warning
```

### When it is not sure

The analyzer does not replace the check at run time. Where it cannot tell what the code does, it
reports on the careful side, so now and then it reports a read that would not throw. A common case
is a collection that it cannot follow item by item, such as an array made with `new T[n]`: there,
one pending cell counts for every element. Where a report is wrong for your code, use a mark or a
pragma as above. It can also miss a read in code that it does not follow far enough, and the
exception at run time still catches that.
