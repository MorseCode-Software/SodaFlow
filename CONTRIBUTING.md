# Contributing to SodaFlow

This file is for people who work on SodaFlow itself: how to build and test it, what the published documentation holds,
how parts of the libraries work inside, and how the packages are released. To use SodaFlow, start with the
[documentation](https://morsecode-software.github.io/SodaFlow/) instead. How to build and test the repository is in
[Building and testing](#building-and-testing) below.

## Building and testing

```bash
dotnet build src/SodaFlow.slnx --configuration Release
dotnet test --project src/CSharp/SodaFlow.Tests/SodaFlow.Tests.csproj --configuration Release
```

Test in Release, as CI does. Some tests check that a call allocates nothing, and that holds only for optimized code.

A test project runs its tests on each framework it targets. To run them on one framework, name the project and the
framework:

```bash
dotnet test --project src/CSharp/SodaFlow.Tests/SodaFlow.Tests.csproj --configuration Release -f net6.0
```

Give `-f` with a project and not with the solution. Not every test project targets every framework: the analyzer tests
target .NET 11 only, so `dotnet test --solution src/SodaFlow.slnx -f net6.0` stops with a build error before any test
runs.

The full CI build — restore, build, test, test the Debug checks, test again with coverage, pack, check the packages
against the published ones, inspect — lives in `build.cake` and runs locally with `dotnet tool restore && dotnet cake`.
GitHub Actions runs the same targets; see `.github/workflows/build.yml`.

Some checks of the priority queue in `SodaFlow.Core` and of the view changes in `SodaFlow.Collections.Core` are compiled
into a Debug build only. A wrong change of that code fails more tests in Debug, and closer to its cause. To run the test
projects that use this code the most in Debug:

```bash
dotnet cake --target=Test-Debug-Checks
```

Do not run the whole solution in Debug: a few tests that count allocations or look for dead objects need optimized code,
and fail there.

Fantomas formats the F#, at the version that `.config/dotnet-tools.json` pins and with the settings in the F# section of
`.editorconfig`. The build fails on a tracked F# file that Fantomas would change, so format the F# before a commit:

```bash
dotnet cake --target=Format-FSharp
```

`dotnet cake --target=Verify-FSharp-Format` runs the check alone. The C# has its formatting in the rule set,
`src/SodaFlow.sln.DotSettings`, and not in `.editorconfig`; ReSharper does not format F#, so the two do not overlap.

A commit that only formats goes in `.git-blame-ignore-revs`. GitHub reads that file on its own. For `git blame`, run
`git config blame.ignoreRevsFile .git-blame-ignore-revs` once in the clone.

A pull request that changes the loop analyzer is also timed against the analyzer on its base branch, on several runners
at once, and fails if the analyzer got slower by the median of those runners; see
`.github/workflows/analyzer-timing.yml`. To run the comparison on one machine locally, use
`dotnet cake --target=Time-Analyzer --baseline=origin/main`. It takes several minutes, and its numbers are only
meaningful on an otherwise idle machine. One machine can disagree with the median by a few points, so a local result
close to the limit does not settle what CI will decide.

To build the documentation site, follow [docs/README.md](docs/README.md). To compile the code blocks of its pages, see
[Code blocks of the documentation](#code-blocks-of-the-documentation).

### Test conventions

- A `Values` stream fires in the transaction that obtains it, so every test of `Values` obtains the stream and listens
  to it inside one `Transaction.Run`.
- The tests hold their listeners with `using` throughout.
- A test on a manual clock does not wait on wall-clock time, so it runs as fast as the processor can walk the graph. A
  test that makes a timer system disposes it; [Time and timers inside the
  library](#time-and-timers-inside-the-library) says why.

## The bar for published documentation

The published documentation is for people who use SodaFlow. It is:

- the pages under `docs/`, which the documentation site publishes;
- the XMLDoc of every public member, which builds the API reference and is what IntelliSense shows;
- the root `README.md`;
- the README of each package, which is its page on NuGet.

A user wants the public API and how to use it in practice, and trusts that the library is correct and optimized. Hold
every change to those files, as its author and as its reviewer, to these rules:

1. **The current state only.** Say what the library does now. No history ("used to", "no longer", "as the package
   already did"), except in the [upgrade guide](docs/docs/upgrading.md), whose purpose it is. The release notes record
   what changed.
2. **No performance characteristics of any kind.** No figures (bytes, microseconds, percentages, "N times", tables),
   and no qualitative claims either: "allocates nothing", "cheap", "per row", "O(log n)", "the most expensive
   construct". They describe an implementation that can change.
3. **Advice that cost motivates stays, briefly.** Give the advice and a short mention that it is for performance, with
   no figure and no mechanism: "For performance, put a `Filter` before a sort."
4. **No design decisions.** No reason a design was chosen, no alternative that was considered or left out, and no
   comparison with another idiom that exists to justify the design. To say that something does not exist is fine
   where a user would look for it ("There is no `Skip`; use `Slice`."), without the reason. Comparisons with Sodium
   stay.
5. **At most one sentence of reason**, and only where it matters to the user: a rule that would otherwise look
   arbitrary.
6. **No internals that a user cannot act on**: internal types and members, how a type is built inside, lock and
   memory-model mechanics, internal limits, and repository, test, CI, and build details. Behavior that a user observes
   stays, within rule 7. A listener that nothing holds stops at the next garbage collection, and that is semantics, not
   cost.
7. **No failure behavior that works as a user would expect.** A failure is not the normal workflow, so do not describe
   what the library does after one, such as what still runs, or what keeps its value, when a block throws. Keep only
   what a user must act on: an exception that a wrong call gives and how to avoid it, a handler that the user supplies,
   and behavior after a failure that a user would not expect.

Keep everything a user acts on: what a call does and guarantees, the threading rules for their own code, what can go
wrong and what to do about it, as rule 7 says, and examples.

What comes out goes to a file that is not published:

- A measured figure goes to the [benchmarks README](src/CSharp/SodaFlow.Benchmarks/README.md), beside the class that
  took it.
- A design reason, an internal mechanism, a qualitative cost, or failure behavior that rule 7 takes out goes to this
  file, in the section on that part of the library, or to the README beside a project that is not a package, such as
  the docs site or the samples.
- A reason in the XMLDoc of a member becomes an ordinary `//` comment beside the code it explains.

Some examples of the split. The Reactive collections page says to put a `Filter` before a sort, for performance; why
that is so is under [A change of order or criteria](#a-change-of-order-or-criteria), and the measurement is in the
benchmarks README. The Reactive collections page says that there is no `Skip`; why is under [Take and
Slice](#take-and-slice). The Transactions page says that a very deep chain of deferred work throws
`DeferredChainLimitException`; the limits are under [Limits on deferred work](#limits-on-deferred-work). What a failed
transaction leaves is under [What a failure leaves](#what-a-failure-leaves), and what a loop block that throws leaves is
under [ForwardReference](#forwardreference), not on the Transactions page.

## Code blocks of the documentation

`dotnet cake --target=Verify-Doc-Snippets` compiles each C# and F# code block of `docs/docs/*.md` and `docs/index.md`,
and the docs workflow runs it on each pull request. It writes each block, with its stub, into one of two projects under
`docs/snippets`, and builds them. The projects reference the projects under `src`, and not the packages. Thus, a pull
request that renames a member that a page uses fails by itself. The loop analyzer runs on the C# blocks, as it does for
a user. The check also runs each block that the manifest gives an output for, and compares the output.

The check writes the key of each problem that it finds. Each fix below is in `docs/snippets`. Do not change a page to
make the check pass, unless the page is wrong.

### Keys

A key is the page, the anchor of the nearest heading, and the position of the block among the blocks of its language in
that section. For example, `collections/views/2` is the second C# block under "Views" on `collections.md`. A block
before the first heading of its page has no anchor in its key, such as `index/1`. The headings of the language tabs,
such as `# [C#](#tab/csharp)`, do not count. C# and F# count apart, thus a section can have a C# block and an F# block
with the same key.

### Stubs

A block uses names that its page does not define, such as `accounts` or `SearchResult`. Its stub gives those names. The
stub of a key is `docs/snippets/csharp/<key>.cs` or `docs/snippets/fsharp/<key>.fs`, with a folder for each slash of the
key, for example `docs/snippets/csharp/collections/views/2.cs`. Keep a stub small. A value that a block only compiles
against can be `null!` in C# or `Unchecked.defaultof<_>` in F#. A block that runs needs real values.

In C#, the check puts the block and its stub into a namespace of their own:

- A using directive goes to the top of the namespace. It applies to the stub and to the block.
- A type goes into the namespace.
- A member, which is a declaration that starts with `public`, `private`, `protected`, or `internal`, goes into the class
  `Snippet`. A `using static` directive for that class makes its static members visible to the types of the block.
- A statement goes into the method `Run` of `Snippet`, before the statements of the block.

In F#, the check puts the block and its stub into a module of their own. The opens and the whole stub go to the top of
the module. The types of the block go after them, and the rest of the block goes into the function `run`.

The types and members that more than one block of a page uses go into a page stub, `<page>/_page.cs` or
`<page>/_page.fs`, for example `docs/snippets/csharp/collections/_page.cs`. Each block of the page sees it. A C# page
stub has types and `internal static` members, and no statements.

A stub can use a block that comes before it, as `async/testing-a-strategy/1` uses the strategy of the section before it.
The name of the namespace or the module of a key is `Snippet_`, and then the key with `__` for each slash and `_` for
each hyphen, for example `Snippet_async__a_strategy_of_your_own__1`.

Fantomas formats the F# stubs, as it formats each tracked F# file. Run `dotnet cake --target=Format-FSharp` after you
add one with `git add`.

### The manifest

`docs/snippets/manifest.json` has an object for `csharp` and an object for `fsharp`, with an entry for each key that
needs one. A block with no stub and no entry fails the check. The members of an entry are these:

- `"stubs": "none"`: the block needs no stub.
- `"skip": "<reason>"`: the check does not compile the block. Use it only for a block that cannot compile, such as an
  excerpt with `...` or a signature with no body. The check writes the reason. A skipped key has no stub.
- `"diagnostics": [ "SF2001" ]`: the ids of the warnings that the build must give for the block, one item for each
  warning. Use it for an example that shows a mistake. Each other warning or error fails the check, and so does an id of
  the list that does not come. The compiler does not run the analyzer when the project has an error, thus the check
  looks for the ids that do not come only when the build has no error.
- `"expect": [ "0", "2", "9" ]`: the check runs the block and compares the lines that it writes. Use it for a block
  whose page states what it writes.
- `"after": [ "x.Send(2);" ]`: lines that the check adds after the block, in `Run` or `run`. Use it to add the rest of a
  program: a listener that writes what the page states, or a line that reads a local that the rest of the program reads,
  such as `System.GC.KeepAlive(status);`.
- `"class": "AccountViewModel"`: C# only. The class of the members of the block, for a block that is the body of a class
  that the page names.
- `"members": true`: C# only. Each part of the block is a member, also a part that does not start with an access
  modifier.
- `"wrap": "task"`: F# only. `run` is a task expression, for a block of lines from inside one, such as `let!`.
  `"wrap": "module"` keeps the whole block at the top of the module, for a block that `run` cannot hold.

### When a key moves

A key moves when its heading changes, or when a block of its language comes or goes before it in its section. The check
then gives two problems: a block with no stub and no entry, and a stub or an entry with no block. Move the stub and the
entry to the new key, with `git mv` for the stub.

### The next step: markers in the pages

The keys are temporary. Many pull requests that change the pages are open, and a marker in each page conflicts with each
of them. After they merge, one follow-up adds a marker that DocFX does not show above each block, such as
`<!-- snippet: loops-running-total -->`. The markers then replace these keys: the stubs and the manifest entries take
the names of the markers, and a block with no marker fails the check. A key then moves only when its marker changes.

## Transactions inside the library

The [Transactions](docs/docs/transactions.md) page gives the guarantees that a user relies on. Everything else in the
library serves the atomicity of a transaction.

Atomicity does not come from the order of the listeners. Each node of the dependency graph has a rank, updates
propagate in rank order within the transaction, and nothing fires until everything it depends on has settled.

A rank only rises. Two streams that take turns as each other's source, through a switch, get higher ranks at each turn,
and the queue of a transaction keeps some memory for each rank, for the life of the process (O72). That is accepted: it
is little memory at the speed of a user, and a rank that can also fall changes the order of a drain, which is a large
change for a rare graph.

There is no `Merge` that fires twice, because two firings in one transaction is what the model forbids. Being made to
state the resolution is the point rather than an inconvenience: it surfaces a decision that the caller was making
implicitly anyway. The `coalesce` argument of `Stream.CreateSink` has the same reason. Without it, a second send in one
transaction is an error rather than a silent last write that wins.

### The lifecycle of a transaction

![The steps of a root transaction: the start hooks and the body under the lock, then Close or Discard, the nested
transactions of posts, splits, and after-failure work, and the after-release actions once the lock is
released.](contributing/transaction-lifecycle.svg)

The diagram follows a root transaction through `src/SodaFlow.Core/Transaction.cs`. Teal marks a step where application
code runs, and purple an internal step. The shaded block is the time that the thread holds the transaction lock. A
darker block inside it is a nested transaction under the same lock, and a stacked block with a loop arrow repeats.
Dashed arrows are the failure path. A change to the steps of `Apply`, `Close`, `Discard`, or `RunAfterFailure` updates
the diagram in the same pull request.

**Where application code runs.** In `Transaction.Run` and `RunVoid`, the `Transaction.OnStart` hooks, the body, `Listen`
handlers, the functions given to operators, `Defer` and `Split`, and `Transaction.Post` actions and their `onFailure`
callbacks. An operator's function runs when its input fires, inside propagation. A derived cell's function also runs the
first time something reads the cell, and that can be the body. The internal steps are reached through public operators:
bindings, `ListenOn`, `MapAsync`, and `ListenAsync` queue after-last actions; switches, list merges, timers, and lazy
samples queue after-failure work; and cells commit their values as last actions.

Two of the internal steps can also run application code. The post function given to `ListenOn` runs as an after-last
action. The function of a lazy sample, from `Defer`, `Map`, or `Lift`, runs in the after-failure work when the
transaction failed before it read the sample.

**How the steps nest.**

- Each post runs in a nested transaction of its own, in order, inside the root's `Close` and under the root's lock. A
  post can post again, and the new post joins the end of the loop. Then the split values run, one transaction for each
  split position. Work that those queue starts the loop again, until no post and no split is left. A posted child runs
  the start hooks; a split does not.
- A child that fails runs its own `Discard` and its own after-failure transaction before the next post. Its own posts
  and splits are dropped, and their `onFailure` callbacks run after the root releases the lock. The loop catches the
  exception and goes on, so the root stays committed, and the exception goes to the caller after the loop.
- The caller gets the value only when nothing threw. A transaction that committed still throws when a last action, an
  after-last action, a post, a split, or an after-release action threw, and its values stay in the graph. A failed
  transaction throws its cause first, then each later exception, joined with `CauseThen`.
- A `Run` inside an open transaction joins it, so none of these steps repeat. `Post` with no transaction open opens one
  and runs the action as its body, so a throw there discards that transaction through `Apply`.

**The last phase reads no value.** From the end of the drain through the loop of after-last actions, the transaction
only commits and publishes the values that the drain computed. A read there would depend on the order of the commits,
and a first read can queue work that nothing runs. The rule binds this library's own last and after-last actions, and
the one piece of user code that runs in this phase, the post function given to `ListenOn`. A send, a sample action, and
the force of a cell's first value throw an `InvalidOperationException` at the call, with the rule in its message. That
throw is a throw of the action that made the call, so the work does not run, the other actions still commit, and the
caller gets the exception after the posts. A prioritized entry is not checked at the call, because that check would sit
on the path of every firing; the check for late work at the end of `Close` fails the transaction instead, and `Discard`
removes the entry. A bindable value reads its first value in the drain and only publishes it in its last action.

**Where `Discard` is called.** There are three callers. `Apply` calls it when the body throws, and `Close` does not run.
The catch of `Close` calls it when anything in `Close` throws and is not caught: a listener or an operator during
propagation, a link action, or the check for late work. `ExecuteInNewTransaction` calls it on a nested transaction when
a posted action or a split throws. A last action or an after-last action that throws does not reach `Discard`: the
others still run, and the exceptions go to the caller after the commit.

The catch covers all of `Close`, although correct code cannot reach it after the link actions, for two reasons. The
check for late work fails only when a last action or an after-last action queued a send, a sample, or a prioritized
entry, which is a library bug; `Discard` then removes that late work, so that it does not run in the next transaction,
and gives the posts that did not run their `onFailure`. The catch is also the safety net for the loop of posts and
splits: that loop catches every throw from a child, and only an internal bug or an out-of-memory error gets past it. A
`try` costs nothing on the path with no throw, so a narrower one would not make `Close` faster.

**What `Discard` reaches.** Only the entries that are still in a queue. An entry leaves its queue before its `Commit`
is called, so an entry whose `Commit` throws gets no `Discard`; the other entries still commit. After a throw before the
last actions, `Discard` discards every last and after-last action, the prioritized entries that did not run, and the
samples, and gives the posts their `onFailure`. Link actions are all or nothing: if one throws, `RunLinkActions` unlinks
those already linked in reverse order, discards the rest, and throws again. They run before any last action, so a link
that throws cannot leave a last action committed.

Each discard runs in a `try` of its own, except the discard of a sample, which must not throw (`ISampleAction.Discard`).
So a discard that throws does not stop the others, and every queue is still emptied. That matters most for the
prioritized queue and the list of link actions, which are static and shared by every transaction: an entry left there
would run in the next transaction. The exception of a discard is kept, and the caller gets the original cause first,
then each discard's exception after it.

**After-failure work.** `RunAfterFailure` runs every repair item that a failure left in one new transaction, then closes
it once, so the repairs commit together. Each item runs in its own `try`, and the others still run when one throws.
`Close` runs also when items threw, so what an item sent before it threw commits. Only a failure of that `Close` before
its last actions discards the repair transaction. Its exceptions follow the original cause. A failed repair is not
repaired: the `finally` of `RunAfterFailure` clears the after-failure work that the repair transaction's own failure
queued, so each failure opens one transaction at most. A repair that throws every time would otherwise loop without
end.

**After-release actions** run on the root's thread once the lock is released, with no transaction open, whether the
transaction committed or failed. They run there for three reasons:

- Some of the work waits for another thread that needs the lock. Disposing a timer system waits for the timer thread to
  end, and an alarm on that thread opens a transaction. Under the lock, the two threads would wait on each other.
- Code that is not the library's does not run under the global lock, which serializes every transaction in the
  process. This covers the cancellation callbacks of `MapAsync`, the disposal of items that `MappedItems` and the
  collection views evict, and the binding refreshes, which hand work to a binding thread that may be waiting for the
  lock.
- The work gets a transaction of its own, so its sends arrive. An `onFailure` callback often sends or posts again, for
  example to retry. Inside a transaction that already drained its sends, or that failed, the send would go nowhere.

An after-release action that opens a transaction runs that transaction's after-release work before the inner `Run`
returns, one level deeper on the stack. That keeps the promise in the documentation of `Transaction.Post`: `onFailure`
runs before the call that opened the transaction returns, and its exception comes out of that call. A trampoline that
handed the inner work to the outermost run would keep the stack flat but break that promise, and would need a note in
the upgrade guide. The depth is capped instead; see [Limits on deferred work](#limits-on-deferred-work). A retry is the
usual way that application code nests:

```csharp
void Attempt() =>
    Transaction.Post(
        action: DoWork,
        onFailure: _ => Attempt());
```

Each failed retry runs one level deeper, and at the limit the next `Post` throws `DeferredChainLimitException` before it
starts. A disposal or a cancellation callback that opens a transaction nests the same way. Listeners, the body, and
posted actions do not: they run under the lock, so what they cause waits for the end of their transaction. Binding
refreshes do not either, because the depth is counted for each thread, and neither does a retry after a delay, which
starts again from a timer thread.

### What a failure leaves

The published pages say that a block that throws sends nothing, and stop there, by [rule
7](#the-bar-for-published-documentation). This is the rest of the contract.

- **The values.** Every cell keeps its previous value. A throw from a listener or an operator during propagation fails
  the transaction in the same way as a throw from its body. In a nested `Run`, the throw reaches the code that opened
  the transaction, with the same result. The state of a `Collect` does not change either.
- **What the block built.** A stream, a cell, or a listener that the block made works in the next transaction. Only its
  sends are undone. The first call of a cell's listener, with the current value, is such a send, and so is the first
  firing of `Values`. Thus, when the block listened to a cell, the listener gets only the later updates.
- **A switch that the block built.** It selects from the committed value of its outer cell or behavior before another
  transaction runs, so it follows that selection in the next transaction. When that selection throws, its exception
  comes after the one that failed the transaction, in one `AggregateException`. When the outer cell reads a loop that
  the failed transaction did not define, the switch has no selection.
- **A lazy sample.** It keeps its value. Thus, a cell that a failed transaction built with `HoldLazy` starts from the
  value at the build, as a cell from `Hold` of `Sample` does. A read that throws gives the sample no value, and the next
  read tries again. When the transaction failed for another reason, SodaFlow reads the sample after the failure, and the
  exception of that read comes after the first one, in one `AggregateException`. A read of a loop that the failed
  transaction did not define gives no exception.
- **Posted actions.** A transaction that fails drops the actions it holds. An action that throws does not stop the ones
  after it, and does not undo the transaction that posted it. When the queue is done, a single exception is thrown again
  as it is, and several come out in one `AggregateException`, in the order of the posts. The elements of
  `Operational.Split` follow the same rule.
- **Work that a failed post deferred.** It goes with the post. The actions that the post itself posted do not run, and
  the release of one of them gets the exception that failed the post. A value that it pushed through `Operational.Defer`
  or `Operational.Split` does not arrive. An element of `Split` whose transaction fails behaves in the same way.
- **A release that throws.** The exception that caused the release comes before the exception of the release in the
  `AggregateException` that the caller gets. The rest of the structure of that exception is not part of the contract.
- **`ListenOn`.** It calls its post function only at the commit, so a value of a failed transaction does not reach the
  queue. A throw from the post function comes after the commit, so it does not fail the transaction. The other listeners
  and the posted actions run, and then the code that ended the transaction gets the exception.
- **`ListenOnceAsync`.** A transaction that fails after the stream fired gives the task its exception and no value. That
  holds also where the transaction fails before the listener runs, for example where an operator below the stream
  throws. A transaction that fails before the stream fires, in its body or in an operator above the stream, gives the
  stream no firing, and the task waits for the next one.

### Limits on deferred work

A chain of deferred work, from `Operational.Defer`, from `Operational.Split`, or from a posted action that posts again,
stops at 100,000 laps with `DeferredChainLimitException`. The limit counts depth, not work, so a list of a million
elements given to `Split` is one lap. The Transactions page says only that a very deep chain throws.

The laps that ran before the limit have committed, so their values stay in the graph. Work that still waits does not
run, and a post that waits gets its release.

Releases, the `onFailure` actions of `Transaction.Post`, may nest 32 levels deep on one thread. At that depth, a new
transaction or post on the thread throws `DeferredChainLimitException` before it starts. That last post runs neither its
action nor its release, the exception comes out of the call that started the first transaction, and every release that
already waits still runs. Nothing real comes close to that depth. `MapAsync` is the one part of SodaFlow that can go
that deep, when each operation calls `Execute` before its first `await`, and it moves that work to the thread pool
before the limit rather than throw; see [Where an operation starts](#where-an-operation-starts).

### Transaction.OnStart

`Transaction.OnStart` is a low-level integration point rather than a debugging aid. Its hook runs at the start of every
transaction in the process, so a hook has a cost for every transaction. Instrumentation is a reasonable secondary use.
The timer system is the user inside the library; see [SodaFlow.Core](#sodaflowcore) under the internal members, and
[Time and timers inside the library](#time-and-timers-inside-the-library).

## Combinators and operations inside the library

The [Core concepts](docs/docs/concepts.md), [Operation reference](docs/docs/operations.md), [Switch and dynamic
graphs](docs/docs/switch.md), and [Feedback loops](docs/docs/loops.md) pages say what each operation does. This is why
some of them have the shape they have.

### Cells and behaviors

The API makes the asymmetry between a cell and a behavior visible on purpose. A behavior is defined at every point in
time, so "the moments at which it changes" is not a question the model answers: an answer would let a caller detect
steps that are meant to be invisible, and that would break the guarantees of the model. Thus, `Behavior<T>` has a much
smaller surface than `Cell<T>`, with no `Listen`, `Updates`, or `Values`. A cell goes anywhere a behavior is expected
with no conversion, because to use a cell as a behavior discards information rather than inventing it.

`Operational.Updates` and `Operational.Value` break that rule. Their XMLDoc says that they are not part of the main
SodaFlow API, and that a caller may use them only inside a function that does not let its own caller detect the steps
of a behavior. In practice, they are fine inside the library and a smell in application code.

### Operations

`Apply` is the primitive that `Lift` is built from.

`Gate` is `Snapshot` plus `Filter`, and `MapTo` is `Map` with a constant, but each specific operator does less work
than the composition. That is why the Operation reference page tells a user to reach for the specific one.

### Switch

`SwitchS` fires, in the transaction where the outer cell changes, the firing of the stream that the cell held at the
start of that transaction. This is the only choice that preserves the model. A transaction is atomic: within it, the
graph has one consistent shape, decided when the transaction opened. If a switch took effect at once, the same
transaction would have two different graph shapes depending on when one looked, and the atomicity guarantee would be
gone.

`Switch` is where an FRP graph starts to allocate and release at run time, and it is the most expensive construct in
the library, both to run and to follow in the code that uses it. That is why the Switch page tells a user to check
whether the shape of the graph really needs to change.

The switch of a merge over a list of rows builds a new merge for each new list, one link per row, and drops every link
of the old one. A page of a thousand rows then pays for a thousand links when one row comes or one row moves.
`OrElseStreams` and `MergeStreams` give the same values and keep the link of each stream that stays. A new list links
only the streams that came, and removes only the streams that left. A stream that stays keeps its link and takes its
new position. The build of `OrElseStreams` costs a little more than its idiom, for the table that keeps each link and
its position. The figures are in the [benchmarks
README](src/CSharp/SodaFlow.Benchmarks/README.md#orelsestreams-and-mergestreams).

Switches can change places in one transaction: one switch can start to follow a second switch while the second stops
following the first. This works for `SwitchC`, `SwitchB`, `SwitchS`, `OrElseStreams`, and `MergeStreams`. Between a
cell switch and a stream switch, the direction matters: a stream switch that leaves a cell switch, in the transaction
where the cell switch starts to follow it, still throws `DependencyCycleException`, as the cycle example of the
[Switch](docs/docs/switch.md) page shows, while the reverse direction commits. When switches that change places
in one transaction make a real cycle, the transaction throws `DependencyCycleException`, and every switch keeps what it
held before the transaction.

Inside, the two kinds of switch link at different times. A new link of `SwitchS`, `OrElseStreams`, or `MergeStreams` is
a link action that runs in the last phase. A link that meets a previous link of another of these switches, which did not
link its new stream yet, stops that previous link (`ICycleBreak`). When a link action throws,
`TransactionInternal.RunLinkActions` removes each new link in the reverse sequence, then each action links again each
previous link that it stopped (`ILinkAction.Reattach`). The previous graph had no cycle, so that link does not throw
`DependencyCycleException`.

`SwitchC` and `SwitchB` link a new selection in the drain, when the switch consumes its outer value on its own node. A
new link in the drain that meets the previous selection of such a switch stops it in two cases. If the switch consumed
in this transaction, its new selection replaces the previous one at the commit. If it did not consume yet, its outer
value can still change, so the switch waits: it selects in an entry on its own node, after each arrival of its outer
value (`SelectionAfterTheBreak`). A switch with no listener links again in the drain when another switch starts to
follow it. Its committed outer value can select a behavior that depends on it, so it waits in the same way. A selection
that still makes a cycle then throws, and the failure gives each switch its previous selection. A demand node that links
again links its inputs only after the new link into it has its rank, so each walk in the drain meets targets that rank
above their nodes (`Node.AddLink`).

The selector of `OrElseStreams` and `MergeStreams` runs in the transaction of the new list. A throw there fails that
transaction, and the merge keeps the list from before. The selector also runs when the merge links again after it had no
listener, and a throw there comes out of the call to `Listen`.

### ForwardReference

Without a forward reference, two objects that each need the other at construction force one of them to be built
half-formed and completed later, through a member that must then stay settable. `ForwardReference<T>` builds the whole
object in one block instead. The [Feedback loops](docs/docs/loops.md) page is the authority on which loop form to
use.

A `Stream.Loop`, `Cell.Loop`, `Behavior.Loop`, or `ForwardReference` block that throws never closes its loop, and
nothing can close it later. An operator that the block built and that reads the loop, such as a `Snapshot` of it, a
`Gate` on it, or a `Lift` with it, gives no value when its input fires. The other listeners of that input still get
every value, and later transactions are not affected. Without this, each later firing of the input fails its
transaction, because no code can define the loop.

A read of a loop with no definition always throws the same exception, and there are two cases.

- **The block still runs.** The read is a mistake in the block, and the caller gets the exception. That is also so
  where the block runs in a function of the drain, such as the function of a `Map` that builds a page: the exception
  fails the transaction, and the next send runs the function again.
- **The block ended.** The loop is dead. `SwitchFailure.LoopNotDefined` records the exception, and
  `SwitchFailure.IsLoopNotDefined` recognizes it. `SendEntry.Execute` and `ReplayEntry.Execute` in `Stream.cs` catch
  only that exception, and the link stops listening. For each other entry of the drain, such as the function of a
  `Lift` or a `Merge`, the catch in `TransactionInternal.Close` goes on with the next entry, and tells the entry that
  threw to stop (`Entry.StopAfterALoopNotDefined`). An operator with more than one input then stops the links of its
  inputs, so it does not throw again at each firing. The sample phase takes such a read as no value too (see
  `TransactionInternal.RunSamples`). A switch whose outer cell reads such a loop does the same (see
  `SwitchFailure.SampleOuter`).

The block forms of a cell and a behavior call `EndBlock` in a `finally`, so a block that returns null, whose close then
throws, also ends. The block forms of a stream do not need it, because only a cell and a behavior read `BlockCanRun`. A
wrapper published before 6.1.2 does not call it. `LoopedStream.BlockCanRun` therefore also compares the transaction:
once the transaction that made the loop is over, its block is too.

A cell that reads a dead loop makes its first value in the sample phase, which gives it no value, and each later read of
that cell throws the same exception. Such a cell comes from a failed block in the transaction that built it, or from a
function that the block left, such as the selector of a switch, in a later transaction.

## Listener lifetimes inside the library

The [Listener lifetimes](docs/docs/lifetimes.md) page gives the rule a user follows. This is the machinery behind it.

Wiring that nothing listens to stops costing anything. It disconnects from its inputs at their next update, so later
sends skip it, and a read of a disconnected cell computes its value from its inputs.

### The machinery behind a combinator

The node holds the handler of a user through a `WeakReference`, so the `IListener` from the call is the only thing that
keeps the handler alive. That is also why a view model does not root a control that listens to it.

`Listen` gives a handle that holds the stream, so the subscription lives exactly as long as the caller keeps the
handle. `ListenOnceAsync` has no handle to give, so it roots its listener in the keep-alive set of each root the stream
has, until the first firing or a cancellation. The listener holds the stream in turn, so the two form a cycle that the
collector reclaims together when the roots go. Neither permanently roots a stream by itself.

A combinator needs one more kind of subscription, and none of it is public. It binds *some other* listener to *a chosen*
stream's lifetime, and has it actively unlistened (its node disconnected from upstream) when that stream is collected,
rather than merely becoming unreachable. That is how a combinator keeps its own wiring alive. `Switch` subscribes to the
outer cell to learn when the branch changes, and to whichever inner stream is currently selected. The caller holds
neither, only the stream `Switch` returns. Both subscriptions are therefore attached to that returned stream, so they
live exactly as long as the result does. `Operational`, `LoopedStream`, and `TimerSystem` do the same thing.

To stop those listeners after the stream is gone, the library keeps a weak view of each one, which can unlisten it
without holding the stream. The inner subscription of `Switch` is replaced on every branch change, but attaching a
fresh listener each time would grow the attached-listener list of the stream without bound, so one listener whose
target can be re-pointed is attached once.

Application code never gets into that situation, which is why this machinery is internal rather than merely discouraged:
building a primitive this way needs the `Listen` overload taking a node, which is `internal`, and a handler that sends,
which throws. A `Send` from a handler throws because the sinks are not meant to be used to build new primitives, as the
XMLDoc of the listen methods says. Earlier versions exposed parts of it: `AttachListener`, the weak view through
`GetListenerWithWeakReference`, `MutableListener`, and `Cleanup`. SodaFlow.Core 6.0.0 removed the last of them from the
public surface.

The order in which an operator attaches its links matters, because the library asks the first one about the whole
operator, and the compiler checks neither of these rules:

- **The first attached link belongs to the operator itself.** Its action and the output stream must hold each other. The
  cleanup thread reads that action to tell whether the stream is still alive. If the output does not hold the action,
  the cleanup disconnects a stream that is still in use. `UnsafeAttachListener` makes the output hold it, and `Retain`
  does so for the updates of a derived cell. If the action does not hold the output, and something else keeps the
  action, the links of a dead output stay.
- **An operator that manages its own links attaches the link to its outer cell first**, as `SwitchS` and `OrElseStreams`
  do. `IDemandNode.Owner` finds the operator through it, to select again when the output links again, and to let go of a
  link when switches change places.

`AliveOperatorStreamsSurviveTheSweep` in `SodaFlow.Tests.Memory` checks, for the operators that it lists, that the
cleanup does not disconnect an output that is in use. Add a new operator to it.

### Verifying it

These invariants are enforced by `SodaFlow.Tests.Memory`, which asserts them using weak references, the listener set
of the node, and the registry count of the manager, with no profiler. If you change cleanup behavior, those tests are
the specification. Among them, they pin for a lift, a merge, and a switch that a `ListenOnceAsync` wait lives while any
root of the stream does.

## Conformance with the denotational semantics

Most reactive libraries define their behavior by what the code happens to do. Edge cases, such as simultaneous events,
a stream that feeds itself, and a `switch` that changes the graph mid-transaction, get whatever the implementation
gives, and the answer can change between releases. A denotational semantics removes that ambiguity, and it is what
makes the guarantees of the Transactions and Switch pages trustworthy rather than aspirational.

The paper and its executable Haskell reference are vendored in this repository under `denotational/`, with their full
history:

| | In this repository |
| --- | --- |
| Paper | `denotational/Denotational Semantics of Sodium - 1.1.pdf` |
| Executable reference | `denotational/sodium.hs` |
| Core definitions | `denotational/Reactive/Sodium/Denotational.hs` |

That material is Copyright © 2015 Stephen Blackheath and is licensed separately from the rest of SodaFlow: see
[`denotational/LICENSE`](denotational/LICENSE) and the [`NOTICE`](NOTICE) file. It is included unmodified, and it
describes Sodium, so the naming inside it is left alone on purpose.

The [Denotational semantics](docs/docs/semantics.md) page says that SodaFlow is tested against the specification.
`DenotationalSemanticsTests` transcribes the Haskell reference cases into both language surfaces, the same cases in
each, case for case, and asserts that SodaFlow produces the specified occurrences:

| | |
| --- | --- |
| C# | `src/CSharp/SodaFlow.Tests/DenotationalSemanticsTests.cs` |
| F# | `src/FSharp/SodaFlow.FSharp.Tests/DenotationalSemanticsTests.fs` |

They cover `Never`, `MapS`, `Snapshot`, `Merge`, `Filter`, `SwitchS`, `Updates`, `Split`, `Constant`, `Hold`, `MapC`,
`Apply`, and `Sample`, the primitives the paper defines, plus the .NET additions `Value`, `ListenC`, `ConstantLazy`,
`SwitchC`, and `SampleLazy`.

Each test drives a simulated timeline: streams are given fixed occurrences at integer times, the transaction at each
time is run, and the observed output list is compared against the value the specification requires.
`Test_Merge_TestCase` in C#, and `Merge: Test Case` in F#, for instance, pins down exactly what simultaneous
occurrences produce, which is the case most libraries leave undefined.

## Time and timers inside the library

The [Time and timers](docs/docs/time.md) page gives what a user does with a timer system. The code behind it is in
`SodaFlow.Core` and shared by both language packages; see [SodaFlow.Core](#sodaflowcore) under the internal members.

A timer system's constructor registers a `Transaction.OnStart` hook that runs at the start of every transaction in the
process, and disposing the timer system removes the hook. Thus, a test that makes a timer system per test and does not
dispose it makes every later transaction in the run pay for its hook.

The hook moves `Time` only when the reading of the clock changes, which is what the updates of a behavior mean
everywhere else in the library. A real clock moves between any two transactions, so without a resolution it never gets
the saving of an unchanged reading. With a resolution of a millisecond, only the first transaction of each millisecond
pays for the update and the listeners on it. A resolution of zero does no arithmetic.

After a disposal inside a transaction, the timer thread and the `Stop` of a custom implementation stop only when that
transaction ends, because an alarm on that thread waits for the lock of the transaction.
`TimerSystemImplementationBase<T>.Start` spins a background thread that waits out the interval to the next alarm.

A `Cancel` of a custom `ITimerHandle` can throw when a deadline moves. The move still commits, and the exception goes to
the handler of the timer system, not to the code that moved the deadline.

`Time` is a behavior with no `Listen` and no `Updates`, which is exactly right, since there is no discrete sequence of
moments; see [Cells and behaviors](#cells-and-behaviors).

There is no `Periodic`. The repeating timer on the Time and timers page is a loop over `At`, and that loop is what
makes it ordinary FRP rather than a callback that sends into a sink. It is short, and written out, its catch-up behavior
is visible instead of hidden behind an interval argument. `Debounce` is the other way round: written by hand, it takes a
cell loop, a deadline cell, a `Hold` for the last value, and care about which side of an `OrElse` wins when a firing and
the alarm share a transaction, so it is in the library.

## Asynchronous pipelines inside the library

The [Asynchronous work](docs/docs/async.md) page gives what a user does with `MapAsync` and `ListenAsync`. This is
why the pipeline is shaped as it is.

### Strategies

`OnCompleted` gets one item and not a list because a stream carries one value per transaction, and the queue edit for
that end happens in the same transaction as its send. Thus, a graph that reads `ItemsCell` and `results` together never
sees two instants where the pipeline made one. `cancelAll` and `cancelMatching` can end several items at one instant,
so those items arrive in one `OnCanceled` call and one `ItemsCell` edit, rather than a sequence of decisions each of
which still sees the others.

`AsyncCompletion` carries no result, which is what lets the pipeline build a result, with the `factory.Construct`
function, only for an item that it is going to publish.

`OnCompleted` and `Admit` can run one after the other in one transaction when a result feeds back into the input. Each
sees the queue edit of the other, and that is what stops a queueing strategy from stalling because both believed that
an item was still running.

Neither `Queue` nor `QueuePerGroup` keeps a queue in its own state, because the pipeline already has one in the right
order. `Queue` starts an item when nothing is `Running` and, when items end, starts the first item still `Queued`, but
only if nothing is `Running`, since a cancellation can end queued items while another is still going. `QueuePerGroup`
does the same test per group, once for each group that an end leaves free. `Parallel(maxConcurrency)` keeps no queue
either: it compares the count of `Running` items with its limit, and the pipeline's queue keeps that count, so a long
queue costs no walk. An end frees one slot, which takes the queue's first `Queued` item without a walk; only a call that
frees more than one slot while items wait walks the queue from its start, and the pipeline does not make such a call
today, because each `Running` item that a cancellation ends comes to `OnCanceled` on its own.

`DropWhileRunning` refuses a value the way that the remarks of `Execute` document: `Admit` calls `Cancel()` on the
incoming item and starts nothing. The item is admitted as `Queued`, the cancel commits with the transaction, and the
pipeline then ends it as canceled, so it appears in `Items` for that one transaction, and its `Execute` task is
canceled. A strategy cannot refuse a value before its admission, because `Admit` has no such answer.

`QueueLatest` replaces the waiting value the same way: `Admit` cancels each `Queued` item. That cancel commits with the
transaction, but the item leaves the queue in a transaction of its own, so an end on another thread can see it in
between. The start after an end therefore takes the newest `Queued` item whose `IsCancelRequested` is false, rather than
the first `Queued` item as `Queue` does.

When a custom strategy throws in `OnCompleted` or after it, or returns a list of items to start that the pipeline
refuses, the item's `Execute` task fails with the `MapAsyncDeliveryException`, because the pipeline cannot deliver the
outcome: a throw leaves no decision about it, and a refused list stops the transaction that carries the decision.

### When an outcome cannot be delivered

The delivery of an outcome is one transaction: it sends the result or the error, and removes the item from `ItemsCell`.
When a listener on `results`, `errors`, or `ItemsCell` throws, it fails as a whole. A listener that ran before the throw
has seen the outcome, but no cell keeps it. The pipeline then does this:

- It ends the item again in a second transaction that publishes nothing, which lets the next item start. That
  transaction calls the hook of the strategy again, with the state from before the first call, because the state that
  the first call returned went with its transaction.
- It sends a `MapAsyncDeliveryException` on `errors`, in a transaction of its own, and the `Execute` task of the item
  fails with the same exception. An item that a cancellation ended still has its task canceled.
- When a listener on `errors` throws on that report too, the pipeline carries on, and both exceptions go to
  `handleException` in one `AggregateException`.

The second transaction can fail as well. `errors` still gets the report. The item stays in `ItemsCell`, `IsRunningCell`
stays true, and the pipeline tries the end again after each later transaction of the pipeline: an admission, a
cancellation, the end of another item, or `Dispose`. Each try gives the hook the state of the last transaction that
committed. The `Execute` task does not wait for a retry: it fails at once with a `MapAsyncEndNotRecordedException` whose
`Report` is the report that `errors` gets, also where the strategy did not publish the outcome. A retry publishes
nothing, so when the failure clears, the next one only frees the item. `handleException` gets at most three exceptions
for one such item, the first failure and the first two failed retries, so an item that never ends does not flood it.
`Dispose` makes one last attempt and then drops the item.

`Admit` runs in the transaction of the input. When that transaction fails after the call, the value is not admitted: the
queue goes back, no operation starts, no hook runs for that value again, and the state that `Admit` returned is
discarded.

Each language package has its own sealed `MapAsyncDeliveryException` and `MapAsyncEndNotRecordedException`, because
`UndeliveredError` is a `Maybe<Exception>` in C# and an `exn option` in F#. A pipeline always gives the ones of the
package that built it. The pipeline never leaves an exception in a task that nobody observes.

### Where an operation starts

An operation starts after the transaction that started it releases its lock, on the same thread. If the synchronous
work at the start of an operation ran inside the transaction, it would hold the lock that every thread needs to start a
transaction, so slow work there would stall all of them, and waiting there on another thread that needs a transaction
would deadlock.

A chain of operations that each call `Execute` before their first `await` goes one level deeper on that thread with
each call. After 24 levels, the pipeline starts the inner operation on the thread pool instead, so the chain goes on at
any depth. The eight levels before the nesting limit are room for the operation itself: its send can release work that
sends again, one level deeper, as a `PropertyChanged` handler does with `BindingScheduler.Immediate`. An operation that
calls `Execute` with no end never stops on its own: it moves to the pool every 24 levels. That is why the Asynchronous work page says that an item which starts as
soon as it is admitted "normally" starts on the thread that sent its value. The limit is the nesting limit of releases
under [Limits on deferred work](#limits-on-deferred-work).

With a transaction open, `Execute` defers the value into the post queue of that transaction, and a transaction that
fails discards the queue, so the value never arrives. `Execute` registers a cancellation for exactly that case, so the
task ends as canceled.

It makes no difference how that transaction fails: a throw from its body, a throw while it propagates, and the failure
of a posted action that called `Execute` all end in the same way. With no transaction open, `Execute` opens one to admit
the value. When it fails, for example because a listener on `ItemsCell` throws, `handleException` gets the exception
first, and then the task is canceled. When it commits and something after the commit throws, such as a posted action,
the value is admitted: `handleException` gets the exception, and the task finishes with the item.

### Cancellation and status

A cancellation takes effect in two steps. At the commit, the pipeline records the cancellation, so a running item does
not publish even when its operation has returned and its result is only waiting for the lock. The tokens are canceled
after the lock is released, which is what makes a cancellation safe to react to. The cost is small: an operation that
polls its token sees the cancellation just after the commit rather than at it.

A cancellation from a stream, or from `Cancel()` in a hook, waits for the commit of its transaction, so a transaction
that fails cancels nothing: a running operation keeps its token, and a queued item stays queued. A throw from the
comparer of `cancelMatching` fails the transaction of the send in the same way. A callback on a token that throws does
not stop the others: the other items are still canceled, and the exception goes to `handleException`.

A disposal is not undone. With `cancelOnDispose`, a disposal inside a transaction cancels what is in flight also when
that transaction then fails. Only in that case can a transaction on another thread run between the end of the
transaction and the cancellation. When the transaction that `Dispose` opens fails before the disposal starts, for
example because a start hook throws, the pipeline is not disposed, and the next call tries again. Until the disposal
starts, an end whose two transactions fail is kept and tried again, as on a live pipeline, so a `Queue` pipeline does
not stop behind it.

A `foreach` over `AsyncItemsSnapshot<TInput>` itself allocates nothing, which is why the page says to use the snapshot
type itself, for performance. Disposing the status unlinks the pipeline from the source stream, so a later send of the
source does no work in the pipeline.

## Bindables inside the library

The [Data binding](docs/docs/bindable.md) page gives what a user binds and how. This is why the bindables behave as
they do.

A two-way setter updates its cached value at once, because a setter that waited for a round trip through the graph
would fight the caret of the user. After the graph settles, a reconciliation pass reads the cell and corrects the
cached value if the graph changed or rejected the write.

That pass reads the value of the newest update when the transaction of that update committed. Each change of a cell is
an update, thus that value is the value of the cell. Before the first update, after a failed transaction, and while an
update of another thread is still open, the pass samples the cell. A sample opens a transaction, because posted work
runs after the transaction of the send closes. `TwoWayNewestUpdateTests` holds each of these cases.

A two-way setter posts an exception from the graph to the binding scheduler rather than throw it. The caller of the
setter is the binding engine, and binding engines catch what a setter throws. Avalonia turns it into a validation
error, which the two-way refresh clears a moment later, or, for a property without data validation, discards it
outright. Either way, the bug disappears, and the control is left showing a value that the graph never took.

The exception of a write can still reach a caller:

- With `BindingScheduler.Immediate`, the post runs at once, so the setter throws it.
- A setter that runs in a handler of the scheduler posts behind that handler. The exception comes out of the call that
  started the chain, and a handler of failed writes runs at that point.
- A setter inside an open transaction, which happens when a nested message loop delivers the write from a callback,
  holds its write until that transaction ends and releases its lock. The write then runs in a transaction of its own,
  also when the open one failed. Its exception comes out of the code that opened the transaction, together with the
  exception of that transaction, if it had one. `Execute` of a command waits in the same way.
- The context can refuse the post of the refresh, as a WinForms control does after its handle is gone. The setter then
  throws. With no handler of failed writes, it throws an `AggregateException` that holds the exception of the graph
  first and the refusal second. With a handler, the setter is on the binding thread, thus the handler gets the
  exception of the graph at once, and the setter throws only the refusal.

One throw does not stop the rest. The schedulers run every action of a job or a chain, and `DisposableGroup` disposes
every object. The exception comes out after the last one, and two or more come out in one `AggregateException`, in
order. `SynchronizationContextBindingScheduler` throws at the end of the job, `Immediate` throws out of the call that
started the chain or opened the transaction, and `DisposableGroup` throws out of `Dispose`.

A bindable that nothing is bound to still costs a little time on the UI thread at each change of its cell. That is what
keeps every bindable at the same point as the ones on screen. For most views the cost does not matter. It matters for
thousands of bindables behind a view that is often closed while its data changes quickly.

Before `SodaFlow.Bindable.ObjectModel.Core` 5.0, a chain of notifications under `BindingScheduler.Immediate` threw at
the 33rd step. A chain of any length runs now. The upgrade guide does not give the old depth.

## Reactive collections

What the [Reactive collections](docs/docs/collections.md) page promises a user rests on the design below, and the
measurements behind its advice are in the [benchmarks
README](src/CSharp/SodaFlow.Benchmarks/README.md#reactive-collections-orelsestreams-and-mergestreams). None of it is
public.

### Why a collection, and why it is declared whole

Two obvious shapes both scale with the collection rather than with the screen.

- A cell holding a dictionary or a list. `Cell<IReadOnlyDictionary<K, V>>` fires on every edit, so every observer wakes
  for every change, whether or not the change concerns it, and a list bound to it rebuilds every row on every edit.
  That is right for a search result, which is one answer that changes as a whole, and wrong for a hundred thousand
  accounts behind a page of six.
- A cell per field per item. That fans out correctly, but it builds graph nodes for every item whether or not anything
  reads them, and those cells cannot be fed from a stream. A sink is how an event from outside the graph gets in, and
  that is enforced: `Send` throws `Send may not be called inside a callback` when it is reached from within a
  transaction. Thus, a cell per field fed by sinks holds only while every mutable value arrives whole from outside, with
  no logic between the source and the value. Derive one field from another, such as a balance from a running total,
  and it can no longer be sent.

A reactive collection is neither. One cell holds the whole snapshot, one stream carries resolved changes, and a change
reaches only the cells of the keys it names, through the index under [What a stage holds](#what-a-stage-holds). Each
stage of a view keeps itself current rather than being rebuilt. The split of identity from state, and a `Map` that ends
the chain, are what decide whether that pays for a given view.

`Create` takes every stream that will ever edit a collection, so what the collection can do is fully defined before it
exists and readable in one place.

Nothing in the update path can reach the identity, because an update carries `Func<TState, TState>`. Thus, key
stability is structural rather than checked at run time, and re-keying is a remove plus an add: a structural edit, which
is where it belongs.

There is no `Root` on a view to reach through, because there is nothing a view should need it for.

Merge order is arbitrary in SodaFlow. That is safe for the edits of a collection because their union is commutative, and
the cases that depend on order throw rather than resolve in an undefined order: two transforms for one key, two adds of
one key, and an update and a removal of one key, in one transaction.

### What a stage holds

Each stage of a view keeps its own snapshot current with one graph node, and each change makes one small object, which
holds the two maps behind the visible keys of that stage, and the edit of the transaction. The items themselves are
never copied by a stage. The order of the root is built lazily: a collection that nobody lists never builds its ordered
key set.

Each collection and each view keeps one index from key to cell, and a change looks its keys up there. That is what makes
an edit of one row cost the same whether a hundred rows are bound or ten thousand. The index holds each cell weakly. A
cell that nothing holds any more still runs its projection for a change that names its key, until the garbage collector
reclaims it. The index is paid for when a cell is made: a few hundred bytes for each cell.

`StateCell` takes its new value straight off the change event rather than sampling `SnapshotCell`, because a cell
sampled during a transaction still holds its value from before the transaction. `ItemCell` costs one cell, where
lifting `IdentityCell` and `StateCell` together costs two cells plus a lift.

The weak cache of `StateCell` is the one member where the split between the core and the language surfaces could
have cost something. The cache stays in the core and takes the projection from the wrapper, so neither surface pays
for an extra graph node. It is keyed by the projection as well as the key. Each language surface holds one projection
per cell type, and a cache belongs to the projection that filled it, so the C# and F# surfaces over one collection
cannot be handed each other's cells.

### How the chain stays incremental

Each stage keeps its own ordered key set and applies the operations from above.

| Stage | On upstream insert or remove | On upstream update | On upstream move |
| --- | --- | --- | --- |
| `Filter` | Test, add or drop | May enter, leave, or move | May enter, leave, or move |
| `SortBy` | Add or drop | Re-file, O(log n) | Re-file, O(log n) |
| `Take` | Re-window | Forwarded if inside the window | Re-window |

A re-file is one add of the key at its new sort value, with no removal first. When the comparer finds the new value
equal to the one filed, the add returns the key set it was given, so the usual update, one that leaves the sort value
alone, copies neither tree and needs no second position lookup.

`ViewUpdate` is what makes chaining work. A stage that saw no positional consequence still has to tell the stage below
that an item changed, because that stage may sort or filter on exactly the state that just moved.

An upstream move says the same thing, which is why it is re-filed rather than ignored. A re-file that moves a key
reports the move alone, so the move is the only operation carrying the new sort value of the key, and a stage below
has to file against it exactly as it would against an update. The `StateCell` of the row fires on one too, for the
same reason: the value is what moved the row.

That is the only thing a move ever means. A move caused by the order itself changing would break a filter below it,
which re-files a moved key under the order it already holds and so would keep the old one. It would also cost everything
else below it: every stage would re-file each moved key, and the `StateCell` of every moved row would fire, for values
that did not change. Thus, a stage whose order changes resets instead, and the stages below re-file what they hold under
the new order.

`Filter` preserves upstream order without tracking positions in the upstream list: it asks the key set of the upstream
for a new set under *the same order*, holding the members it kept. That keeps it O(log n) per changed key instead of
needing rank queries over a subsequence.

Re-filing a key on update stores the sort value it was filed under, so the old entry is removed with the comparison
that placed it. Otherwise, you are hunting a sorted set for an entry whose sort position has already moved underneath
it.

A state edit can never move a key in an order that makes its sort value from the key or from the identity. The order of
the root, the order of arrival, is such an order, and so is each filter directly above it. In such an order, a stage
skips the removal and the add that would find that out, which is worth about a tenth of an edit and a fifth of its
allocation, as `KeyedCollectionViewBenchmarks` measured it.

### Orders

The default comparer of `string` reads the culture of the current thread on every call. A sorted view keeps its keys in
a tree, so a view built on one thread and edited from a thread with another culture would be searched in an order it
was not filed in. That is why a sort with no comparer compares a `string` by ordinal.

A `KeyOrder<TKey, TIdentity, TState>` hides the type of its sort value, but inside it the sort value stays a real
generic parameter down to the comparer, so its sort values are not boxed. An order with one level or two keeps each
sort value in its own type. From the third level on, the order holds each sort value as an object: a level whose value
is a value type boxes it once for each key the order files, and a comparison still allocates nothing. That keeps the
type of an order from growing with every level, which matters under native AOT, where the compiler builds every generic
type ahead of time and gives up past a fixed depth. The two typed levels have a cost of their own under native AOT; see
[Trimming and native AOT](#trimming-and-native-aot).

### A change of order or criteria

An order, a criteria, and an offset are each a cell, so a change of one re-files the stage already there instead of
building a second chain to choose between.

A new order rebuilds that stage and reports `IsReset`. Three cases cost less than a rebuild:

- An order equivalent to the one already held is no change at all, and reports nothing.
- The same order reversed reads the set that the stage already holds from its end, through a view that costs nothing
  to make, rather than filing or sorting any key again. An order with more than one level counts as reversed when every
  level changes direction; flipping one level of several is a new order. It still reports `IsReset`.
- A reorder with nothing else in the transaction lets the stages below do less than rebuild. A filter already holds the
  right members, because its predicate reads nothing that changed, so it neither walks the stage above nor tests a
  single item. It files its members under the new order, or, when the new order is the order of its members reversed,
  reads them from their end through the same view as the sort. A sort below keeps its list outright, because neither
  its members nor its own order moved. Both still report `IsReset` and pass on that it was only a reorder, so the same
  holds a stage further down. One step on each stage makes the item change of each change and sends it to
  `ItemChangesStream` and `ItemEditsStream`, so a fold and a reader of the same stage share it. A fold reads
  `ItemEditsStream`, which leaves such a change out. `ItemChangesStream` still reports it. While `ItemEditsStream` has a
  listener and `ItemChangesStream` has none, the step makes no item change for it, so a fold below alone does no work
  for it.

A slice is where that stops. Reordering what is above a window changes which keys fall inside it, so the slice rebuilds
and the stages under it rebuild too. An edit or another criteria change in the same transaction makes it an ordinary
reset, all the way down.

None of that has to be communicated downward. A filter files under the order of its upstream, whatever that order has
become, so a stage below re-files under the new one without being told anything about it.

A sort above a filter files every key in the collection under the new order, where below a filter it files only the
keys that the filter kept. That is the reason for the advice of the Reactive collections page to put a `Filter` before a
sort.

Changing a criteria costs a pass over the upstream of the stage however it is applied, because every key has to be
tested against the new criteria. A predicate is the expensive end: the filter re-tests every upstream key and files the
ones that moved, reporting them as inserts and removes rather than as `IsReset`, so the stages below adjust rather than
rebuild. Move enough keys and a rebuild is worth more than listing them, and then the filter rebuilds and reports a
reset like any other stage. The offset of a slice is the cheap end by a wide margin: an offset cannot reorder anything,
so the rebuild is one lazy window over an ordering that did not move.

A new predicate loses to deriving the view again. A rebuild files every surviving key into a fresh ordered set, so the
chain builds a persistent tree where deriving again sorts an array, and a tree costs an allocation per node where an
array sort costs none. That gap is the data structure rather than a constant waiting to be shaved: the tree is what
makes every other operation of the chain cheap. Both are Θ(n), so no work on the chain will beat deriving again at a
new predicate; the ceiling is parity. If a predicate changes as often as the data does, a plain `Lift` is the right
shape. That is why the page tells a user to debounce a predicate that a keystroke drives.

### Take and Slice

`Take(limit)` is a slice whose offset is zero.

A slice keeps its window current by diffing the old window against the new one rather than by translating the
operations it is handed: O(limit) per transaction. That is why a reorder inside the window reports as removes and
inserts from the first differing position rather than as moves. For a top-n, that is the cheap direction to be wrong
in. It is also why a slice always pays for its window on an edit, even an edit of a key that the window does not hold:
the diff is how it finds that the edit did not concern it. A `Filter` in front avoids work, and a `Slice` does not,
which is the reason for the advice to put a `Filter` before a `Take` or a `Slice`.

The per-key cells of a window do not pay for those removes and inserts. A key that a removal and then an insert of one
change both name gets the test that a key of a reset gets, so a key that only shifts in the window, with the same item,
fires no cell.

That test asks the edit, and not the `Equals` of the state or the identity. Each change of a view carries the
`ItemChange` of the root, which every stage hands to the stage below it. When the two sides of a change do not share
their maps, that edit is the whole difference between them, and a debug build checks it at each change. So a key the
edit does not name is unchanged, at the cost of one lookup. A key it does name is unchanged only when the edit wrote
the same instance, or, on .NET 6 and later, a value type with no references and the same bytes. `Equals` cannot decide,
because a type whose `Equals` compares only an id tells that an updated state is equal, and the cell then keeps the old
one.

There is no `Skip`. Under the strategy above, a skip has no limit, so it would materialize the whole remainder of the
collection twice on every edit. Translating operations instead would bound that: an insert above the window pushes
exactly one key into it, and a remove above it pops exactly one out. Thus, a `Skip` can be implemented, and the argument
for one is that it composes. What it cannot do is stop being a view whose size follows the collection, which is the one
property this design exists to avoid. Paging wants both ends of the window anyway, and that is `Slice`.

A negative offset or count on the constant overloads of `Slice` is almost always an arithmetic slip in the caller, and
clamping it silently would hide that, so those overloads throw. The overloads of `Take` and `Slice` that take a cell
count a negative value as zero, because a throw there would fail the transaction that moved the cell.

### Observing through a view

Observing through a view costs nothing over observing the collection directly, and that is only because of how it is
built. The natural implementation, lifting the cell of the collection against the keys of the view, costs about twice
an ordinary edit, because every observer becomes a node the propagation walks whenever the view moves at all, and a
reorder counts as moving. Holding membership per observer and calming it wins back about a quarter of that. The
library does neither. A view keeps its own index from key to cell, exactly as the collection does, so a change of the
view reaches only the cells of the keys it names and goes no further.

An edit of many keys in one transaction is the other case. Each cell that a change reaches asks the change whether an
operation names its key, and a change that names more keys than have cells reaches every cell. A scan of the
operations would make a wide edit against many observers pay for every observer against every operation, with almost
every comparison finding nothing. Thus, a `CollectionViewChange` with at least
`MinimumOperationsForIndex` operations builds a dictionary of its keys once it has answered `LookupsBeforeIndex` lookups
by a scan. Both constants are 8. A wide edit through a view therefore costs close to the same edit on the collection,
where the item change always answers from a dictionary.

A state edit wakes an `IdentityCell` only when it moves the key into the view or out of it, and never on the root, which
is what makes one nearly free to hold for the life of a row.

### Optionality

`SodaFlow.Collections.Core` has no optional type of its own, and depends on neither `SodaFlow.Functional` nor anything
else beyond `SodaFlow.Core`. It answers in `TryGetItem`, `TryGetState`, `TryGetNewState`, and an internal index lookup
returning `-1`, and each language surface puts its own optional type back on top: `SodaFlow.Collections` adds
`Maybe<T>`, and `SodaFlow.FSharp.Collections` adds `option`. The sentinel does not escape: the only `IndexOf` either
surface exposes is the one answering `Maybe<int>` or `int option`.

It is the same reason `SodaFlow.FSharp` does not depend on `SodaFlow.Functional`, applied one layer down: nothing that
installs the F# collections package acquires `Maybe<T>`, which F# has no use for. See [SodaFlow.Functional inside the
library](#sodaflowfunctional-inside-the-library).

### Storage

`StateMap<TKey, TState>` is the seam where the storage strategy is chosen. `ImmutableStateMap` is the default: an
`ImmutableDictionary`, which is an AVL tree of hash buckets. An update is O(log n) and allocates only the path from
the root, about seventeen nodes per edit at 100k items. Measure before replacing it.

The contract an implementation must honor is that **a value returned by an instance never changes for the lifetime of
that instance**. SodaFlow reads the pre-transaction value of a cell during a transaction, so a snapshot that aliases
storage you have since mutated will silently report the future. An in-place strategy therefore has to version its
storage and serve older instances from a log, rather than handing back the live map.

### UnorderedFold

A total depends on every item, which makes it the real test of whether a collection is good for anything but windows.
`UnorderedFold` takes a group rather than one combining function, and that is the whole design: an edit replaces the
value of a key, so the fold subtracts what the key contributed before and adds what it contributes now. The cost of an
edit is the number of keys in that edit, whatever the size of the collection. What `UnorderedFold` avoids is a cell over
the store, a `Map` of `SnapshotCell` that reads the whole collection on every edit.

A balance edit costs `UnorderedFoldByIdentity` one check and sends nothing, where `UnorderedFold` with the same `select`
would subtract and re-add every key in the edit and send the unchanged count again. For the same reason as
`FilterByIdentity` and `SortByIdentity`, its `select` cannot read the state that it says it does not read.

A reset is the one change that costs a fold more. A filter resets when its predicate moved more keys than listing them
would be worth. `UnorderedFold` stays correct across a reset, at Θ(view) for that one change rather than Θ(keys edited).

`UnorderedFold` reads `Pairs` for its first value, not `Keys` with a lookup for each, which measured three times slower
at every size.

On the root, the `Before` of a change is the same object as the `After` of the change before it, so following a
sequence of changes retains no more than following their `After` alone would.

### OrderedFold

`OrderedFold` takes one associative `combine` and no inverse, so it cannot subtract an old value. It keeps an immutable
AVL tree over the positions of the view instead, in `CollectionOrderedFoldUtility.cs`. Each node holds the value of one
item and the combined value of its branch, left branch first. The value of the cell is the combined value of the root,
or `empty` for a tree with no nodes. Thus, `combine` never gets `empty`, and `empty` need not be its identity.

The tree has no keys. `KeyChangesStream` gives each insert, removal, move, and update with its position, in sequence,
and the fold applies them in that sequence: an insert and a removal at an index, a move as a removal and an insert, an
update as a new value on one path. Each costs a new node and up to two `combine` calls at each level, about 2·log₂ n.
`OrderedFoldByIdentity` reads only the changes with `MovesKeys`, skips updates, and moves the old value of a moved key
without calling `select`.

A reset has no operations, so it builds the tree again from `change.Keys` and `change.After`: one `select` for each
item and a balanced build. A change whose operations times the height of the tree is more than the size of the view
builds again also, because those paths cost more than a build. A filter or a window that moves many keys sends such a
change.

The first value is a lazy sample of `KeysCell`, which reads the store of the root, as the cells for one item of a view
do. On the root, that makes the root build its ordered key set, which nothing else may need: a maximum over a large
collection that no code lists pays that memory once.

The tree is immutable, so a failed transaction leaves the committed tree, and a later transaction starts from it. The
tree holds one node for each item of the view. At 10,000 items under a sort, an edit that moves one item allocated
about 9.8 KB with a maximum, 8.8 KB with an `UnorderedFold` sum, and 7.9 KB with no fold.

### Map

What `Map` keeps is bounded, or a projection over a hundred thousand items would hold an object for every key ever
shown. The bound counts keys that have left, so a bound smaller than the view cannot evict rows that it is about to be
asked for again. Departed keys go oldest first, which makes paging back and forth over the same rows free.

A dispose of a `MappedItems` from inside a callback, such as a listener or the function of a `Lift`, empties `ItemsCell`
in the transaction just after. SodaFlow does not let a callback send into the transaction it runs in. That transaction
runs before the lock is let go, so no other thread sees the released rows.

A transaction that fails evicts no row that `ItemsCell` still shows. An `onEvicted` that throws runs after the commit,
so the edit that evicted the row stands, and the rows after it are still released. The exception comes out of the call
that made the edit. A dispose follows the same rule: every row is released, then the exception comes out of `Dispose`,
and two or more come out in one `AggregateException`. A dispose whose transaction fails empties `ItemsCell` in a
transaction after the failure, and a transaction on another thread can run before that one.

## SodaFlow.Functional inside the library

The [Maybe, Either and Unit](docs/docs/functional.md) page gives what a user does with `SodaFlow.Functional`. This is
why it is shaped as it is.

F# already has `option`, `Result`, and `unit`, which is why `SodaFlow.FSharp` does not depend on `SodaFlow.Functional`.
The collections packages follow the same rule one layer down; see [Optionality](#optionality).

`Maybe<T>` orders, with no value before every value, but it has no `<` and `>` operators on purpose. `Nullable<T>` has
them, and they answer `false` in both directions when either side is absent, so `!(a < b)` stops meaning `a >= b`.

A lambda that reads a local variable captures it, and the compiled code makes a closure and a delegate for it each time
the call runs. .NET 10 can keep some of that off the heap for a small match in fully optimized code. .NET Framework
never does. With the local passed as the `state` and the lambdas marked `static`, the call allocates nothing. In code
that does not run often, the allocation does not matter, and the plain overloads read better.

`MatchAsync` and `BindAsync` give back the task of the function that ran, and not a wrapper. Thus, a function that
throws before it gives a task throws from the call, and a later failure is on the task. `CompareTo` of two values uses
`Comparer<T>.Default`, so it throws for a `T` with no order at the same point as a comparison of the bare values does.

`SomeNotNull` is not what `Some` does, on purpose. It is the bridge from the older convention where `null` is the
absence.

On the empty path, the asynchronous operators of `Maybe<T>` return one cached completed task per type rather than
allocate one per miss. There is no conversion from `Maybe<Task<T>>` to `Task<Maybe<T>>`, on purpose. That shape almost
always means that `Map` was used where `MapAsync` was meant, and a conversion that repairs it would make the mistake
easier to keep.

The `OrNone` operators exist because `FirstOrDefault` over an `IEnumerable<int>` returns zero both for an empty
sequence and for one whose first element is zero, and because `Min` and the seedless `Aggregate` throw rather than
answer. `SingleOrNone` still throws when there is more than one element, as `SingleOrDefault` does: that is not a
missing answer, it is a contradicted assumption. `MinOrNone` and `MaxOrNone` skip `null` elements because
`Comparer<T>.Default` sorts `null` before everything, so without the skip one null element would be the answer for each
sequence of a reference type.

A framework `TryParse` method, which returns a `bool` and an `out` parameter, cannot be composed. Each parsing helper
wraps one and answers with a `Maybe<T>` instead.

With three or more cases there is no single exchange to make, and to name one of the several reorderings `Swap` would
make the others look unavailable rather than unnamed. That is why `Swap` stops at two cases.

## Packages and releases

The [Which package do I install?](docs/docs/packages.md) page tells a user which packages to take and how their
versions relate. This is how the repository produces them.

### Why a wrapper and its core move together

`SodaFlow.Core` exposes its real work through `internal` members. Every wrapper, `SodaFlow`, `SodaFlow.FSharp`, and each
async, bindable, and collections assembly, reaches them through `InternalsVisibleTo`, which
`src/SodaFlow.Core/AssemblyInfo.cs` lists. Thus, a change to those internals binds the wrappers to one particular core
even when no public API moved. When that happens, the whole group takes a major version together, and the version
range on each dependency is what keeps an old wrapper off a newer core. The packing gives each dependency on a package
of this repository the range from the version it was built against up to, but not including, the next major of that
package or any prerelease of it, such as `[6.1.0, 7.0.0-0.0)`. A dependency on a prerelease gets only that one version,
such as `[7.0.0-beta.1]`, because the internals can change between two prereleases and no check compares them. So the
packages of a prerelease go out together, and a user moves all of them together. The
`AddUpperBoundToProjectReferenceVersions` target in `src/Directory.Build.props` writes the range, and its comment gives
the reason.

The range works in one direction only. It keeps an old wrapper off the next major core, but it lets an old wrapper load
on any later minor or patch core of the same major. So inside a major, an internal member that a published wrapper
calls keeps its signature. To change one in a minor release, add the new overload and keep the old one as a forwarder
to it until the next major, with a comment that names the published wrappers that call it.
`PublishedWrapperOverloadTests`, in `SodaFlow.Tests.Internal`, calls the forwarders that 6.x keeps for
`SodaFlow 6.0.0` and `SodaFlow.FSharp 6.0.0`, so that the inspection sees a caller and the tests check what they do.

The build enforces the rule. After Pack, `Verify-Binary-Compatibility` downloads from nuget.org every stable version of
each package in the major of its next release. It resolves each reference that their assemblies make into an assembly of
this repository against the assemblies the build just packed, for the same target framework, with Mono.Cecil. A
reference to a type or member that is gone, a method that changed between static and instance, or a type or member that
the published assembly can no longer see fails the build. The failure names the published package, its version, the
framework, and the member. CI runs it on every build, after the Pack step, so a pull request that breaks a published
package fails before it merges. Locally, `dotnet cake --target=Verify-Binary-Compatibility` packs first; add
`--exclusive` to check the packages already in `artifacts`. It sees signatures only, not a change of behavior.

- Published packages also have types that implement an internal interface of another package, such as `ILastAction`, or
  that derive from one of its classes, such as `ScheduledTimer<T>`. When such an interface or class gets a new abstract
  member, no reference shows it, and the published type fails to load. So the check also fails for each abstract member
  that a published type does not implement, and for a base class that is now sealed. Inside a major, put a new member
  on a new interface, and look for that interface where the member is needed.
- It checks every stable version of the major, not only the newest, because each one can be paired with the next
  release. A prerelease on nuget.org is not checked.
- The major is that of the next release, not of the packed version. A build without a tag packs each package at the
  version of its last tag, so the check takes the higher of that and the version on the first line of the package's
  `PackageReleaseNotes.md`. To make a change for the next major, start the section for that major in the notes of the
  package that changes and of each package that the check names. The check then reads no published version of the
  earlier major for them.
- A published package whose own dependency range leaves out the next release of a package of this build is not
  checked against it, because NuGet does not pair them. When that next release is past the end of the range, the check
  fails and names the published package, because it stays in a major that the dependency leaves. So a section for the
  next major of `SodaFlow.Core` makes the check name each package that must start its next major with it. A dependency
  that a published package only gets through another package is checked.
- A published assembly is compared with the packed assembly for the same target framework. If the build no longer
  packs an assembly that it refers to for that framework, the check fails: a consumer on that framework then gets the
  assembly of another framework, and NuGet's rules decide which. A framework that the build adds is not compared with
  the published assemblies.

Each `PackageReleaseNotes.md` opens its newest section with one line that names the major of each package of this
repository it depends on, in one form: `Requires SodaFlow.Core 6.x and SodaFlow.Functional 4.x, which ship in the same
release.`

An F# function that reaches one of those internal members, or any other member a caller cannot see, carries
`[<MethodImpl(MethodImplOptions.NoInlining)>]` so that the F# compiler never inlines it into code that cannot see that
member, and no other public method of a wrapper, F# or C#, carries it. Any other method of an F# wrapper that reaches
such a member without the attribute must be one that a caller cannot inline: a constructor, or a method that a caller
cannot name, such as an interface implementation. `WrapperInliningTests` holds these rules for each wrapper package, in
that package's own test project: `SodaFlow`, `SodaFlow.Collections`, `SodaFlow.Async`, `SodaFlow.Bindable.ObjectModel`,
`SodaFlow.FSharp`, `SodaFlow.FSharp.Collections`, `SodaFlow.FSharp.Async`, and `SodaFlow.FSharp.Bindable.ObjectModel`.
The F# test projects share the IL reader in `WrapperInlining`, in `SodaFlow.FSharp.Tests.Assertions`.

In the C# wrappers `SodaFlow`, `SodaFlow.Async`, `SodaFlow.Bindable.ObjectModel`, and `SodaFlow.Collections`, and in the
core add-ons `SodaFlow.Async.Core` and `SodaFlow.Collections.Core`, each public member checks each reference argument
that must not be null before it does any other work, with `ThrowHelper.ThrowIfNull`, or with `?? throw` where the check
must be in an expression. Thus, a null fails at the call with an `ArgumentNullException` that names the argument, and
not later inside the core. A constructor that chains to another constructor passes the argument on, and the constructor
that it reaches checks it under the same name. Where the argument does not reach such a constructor, the chaining
constructor checks it in its initializer with `?? throw`, because the chained constructor runs before its body. An
argument whose type is a type parameter is not checked, because null can be a correct value of it. `NullArgumentTests`,
in the test project of each of these packages, calls each public member with each such argument null in turn. The test
projects share that check in `src/TestNullArguments.cs`.

A list argument whose elements are cells, streams, behaviors, or listeners is also checked for a null element, with
`Elements` in `SodaFlow.Core`. The member then throws an `ArgumentException` that names the argument and the index. The
operation in Core copies the list at the call and checks the copy, so the member still reads a sequence only once and
makes no second copy. Each `Impl` method in Core that takes such a list from a public member takes a `paramName` for the
check. `MergeImpl` also has an overload without one, which does not check. Only SodaFlow calls it, with lists that it
makes itself. `NullElementTests` covers each such C# member, and the F# tests cover `liftAll`, `mergeAll`, and
`orElseAll`.

`SodaFlow.Functional` follows the same rule, with a `ThrowHelper` of its own, because it does not use `SodaFlow.Core`.
Its `async` members check in a member that is not `async`, and await in a static local function, so the exception comes
at the call and not in the returned task. `FunctionalNullArgumentTests`, in `SodaFlow.Tests`, runs the check for it.

### Breaks of the public API

A minor or a patch version breaks no caller, and a major version explains each break in
[Upgrading](docs/docs/upgrading.md). After Pack, `Verify-Public-Api` compares each packed package with its last release
on nuget.org, which is the highest stable version that is not later than the next release of the package. The comparison
is the package validation of the .NET SDK, run by its tool, `apicompat`. The check fails for each break that
`src/ApiBreaks.txt` does not record, and for each line of that file whose break is gone. CI runs it on every build, after
the check of the binary compatibility. Locally, `dotnet cake --target=Verify-Public-Api` packs first; add `--exclusive`
to check the packages already in `artifacts`.

- To make a break on purpose, start the section for the next version in the package's `PackageReleaseNotes.md`, pack,
  and run `dotnet cake --target=Record-Api-Breaks --exclusive`. It writes `src/ApiBreaks.txt`, and the pull request
  commits it. The file has a section for each package and version, so a reviewer sees each break as a line of the diff.
  It does not exist while no package has a break.
- A section has no effect after its version is on nuget.org, and the next run of `Record-Api-Breaks` removes it.
- For a new major version, the upgrade guide must have the row that gives the version of the package, and the name of
  each type or member in the file. Where the guide covers a break under another name, write that text at the end of the
  line, as in `CP0001 T:SodaFlow.CellStreamSinkExtensionMethods -> CellStreamSink`. `Record-Api-Breaks` keeps that text.
  What the guide leaves out is a warning in each build, and it fails the tag build of the stable version. The guide
  covers renamed parameters (CP0017) as one group, so the check does not look for each one.
- When one target framework of a package lacks a member that another one has, and a consumer can compile against the one
  and run on the other, the check fails, and the file cannot accept it.

The check reads the names of parameters, because a C# call can name an argument. It does not see a new overload that
makes a call ambiguous, a changed default value of a parameter, an attribute such as `[Obsolete]`, a nullable annotation,
an F# type abbreviation, or a change of behavior. Those need a reviewer.

### Versions and tags

Each package versions independently from its own git tag prefix, via [MinVer](https://github.com/adamralph/minver).
Each packable project sets its own `MinVerTagPrefix`. Pushing `sodaflow-async-1.1.0` releases `SodaFlow.Async` at 1.1.0
and leaves every other package exactly where its own last tag put it.

| Package | Tag prefix |
| --- | --- |
| `SodaFlow` | `sodaflow-` |
| `SodaFlow.Core` | `sodaflow-core-` |
| `SodaFlow.Functional` | `sodaflow-functional-` |
| `SodaFlow.FSharp` | `sodaflow-fsharp-` |
| `SodaFlow.Async` | `sodaflow-async-` |
| `SodaFlow.Async.Core` | `sodaflow-async-core-` |
| `SodaFlow.FSharp.Async` | `sodaflow-fsharp-async-` |
| `SodaFlow.Bindable.ObjectModel` | `sodaflow-bindable-objectmodel-` |
| `SodaFlow.Bindable.ObjectModel.Core` | `sodaflow-bindable-objectmodel-core-` |
| `SodaFlow.FSharp.Bindable.ObjectModel` | `sodaflow-fsharp-bindable-objectmodel-` |
| `SodaFlow.Collections` | `sodaflow-collections-` |
| `SodaFlow.Collections.Core` | `sodaflow-collections-core-` |
| `SodaFlow.FSharp.Collections` | `sodaflow-fsharp-collections-` |

The analyzer and its code fixes are not packages, so they are not in the table. They ship inside `SodaFlow`, take its
`sodaflow-` prefix, and get the full version of each release as their assembly version, so that an IDE sees each release
of the analyzer as a different assembly. The fourth number of that version is 0 for a stable release, and comes from the
label for a prerelease: 1000 plus the number of an `alpha.N`, 2000 for a `beta.N`, and 3000 for an `rc.N`. The build
fails for a `sodaflow-` tag with any other label.

A package with no tag on the commit being built keeps the version its last tag gave it, so a release only publishes
what actually moved.

### Trimming and native AOT

The `net8.0` build of each C# package runs the .NET trim, AOT, and single-file analyzers and fails on any warning, so
code that needs reflection can't reach a release unnoticed.

Only the `net8.0` builds of the C# packages are marked as compatible with trimming and native AOT, because the .NET
trim and AOT analyzers do not exist for the other targets. The F# packages are not marked, because the analyzers do not
run on F#.

The native AOT compiler builds the code of every generic type before the app runs. Where a type nests inside itself
with no limit that the compiler can prove, it stops at a fixed depth and reports IL3054, and code that needed an
expansion past that depth throws at run time. That is why an order of a reactive collection holds its sort values as
objects from the third level on; see [Orders](#orders).

The target `Verify-Native-Aot` of `build.cake` publishes the app in `src/CSharp/SodaFlow.NativeAotCheck` with native
AOT, and then runs it. The Build workflow runs this target. The compiler makes only the code that the app reaches.
Thus, when you add an operation with generic types of its own, add a check that uses it to the app. On Linux, publish
the app with `-r linux-x64`, and do not commit the changes that this restore makes to the lock files of the libraries.

The two typed levels of an order have a cost of their own under native AOT, and only there. The compiler cannot tell
which level will meet which at run time, so it builds a pair for every combination: each sort value type that the app
uses for a level, with each one that it gives to `ThenBy`. All reference types share one form. Every value type counts
separately, including each enum and each nullable type. The size of the app therefore grows with the square of the
number of value types the app sorts by, and the time of the compiler grows a little faster than that. A selector that
returns an enum as an `int` makes all of those levels one type, which is the advice that the Which package do I install?
and Reactive collections pages give. A third level and beyond adds nothing here, because those levels hold their sort
values as objects, and an app on the JIT pays none of it. The publish times and sizes are in the [benchmarks
README](src/CSharp/SodaFlow.Benchmarks/README.md#sodaflowcollectionscore-300), in the paragraph on the pair of sort
values at a native AOT publish.

### How to release

A release pushes one tag for each package that changed, and the tag build of each tag publishes that one package to
nuget.org. The push is the release: nuget.org lets a version be unlisted, but never deleted or used again, so the checks
below come before it.

#### Before the first tag

1. Choose one commit on `main` whose build on GitHub is green, and tag every package of the release on that commit. A
   package declares each dependency at the version that the dependency has on the same commit, so tags on different
   commits can pair a package with a dependency that was built from other source. A patch of an earlier major comes
   from a maintenance branch in place of `main`; see [A patch of an earlier major](#a-patch-of-an-earlier-major).
2. Run `dotnet cake --target=Pack` on that commit. It builds and tests first. It fails for a package whose newest
   section of release notes is longer than nuget.org accepts, and for any warning from the pack. It also lists each
   package with a stable version that depends on a prerelease. Without `--tag`, that list is a warning, because a build
   with no tag publishes nothing, so read it: a package on the list cannot be released until its dependency is. With
   `--tag`, and in a tag build, the check fails, and it covers only the package of the tag, which is the one package
   that the tag build publishes.
3. Run `dotnet cake --target=List-Unreleased-Packages`. It lists each package that changed after its last tag, in the
   order to release them in, and gives the tag that the newest section of its release notes asks for. It says so when
   the notes have no section for the next version. It also lists a package that did not change, when a package that it
   depends on is in the list or has a later release than the one its last release brings in. NuGet takes the lowest
   version that a range allows, so a project that references only `SodaFlow.Collections` gets a fix in
   `SodaFlow.Core` only when `SodaFlow.Collections` has a release too. When a dependency starts its next major, the
   list says that the package needs its next major. A change to a Markdown file does not count. A change to
   `src/Directory.Build.props` or `src/Directory.Build.targets` can be in every package, so the target only warns about
   it: decide by hand which packages such a change releases.
4. For each tag, run `dotnet cake --target=Verify-Release-Order --exclusive --tag=<tag>`. It fails for a tag that names
   no package, for a tag whose version is not the first line of the package's `PackageReleaseNotes.md`, and for a
   package that compiles against a package here whose folder changed after that package's last tag. For the last of
   these it lists the packages to release first, in order. Every prerelease of a version uses the section of that
   version, so `sodaflow-7.0.0-beta.1` needs a section `7.0.0`. The build of each tag runs this check too. It never
   names a package that no other package compiles against, which is each package of wave 3 below, so only the list of
   step 3 shows that such a package needs a tag.
5. Rehearse in a separate clone, and never push from it. Put every tag of the release on the commit there, run
   `dotnet cake --target=Pack`, and then, for each tag in the order below,
   `dotnet cake --target=Publish --tag=<tag> --nuget-source=<folder>`. Publish refuses a URL for a rehearsal, so
   nothing reaches nuget.org. Before each push into the folder, `Verify-Published-Dependencies` checks that the folder
   already has each dependency of the package from this repository, as it checks nuget.org in a real release.

#### The order

The tag of a package must be on GitHub before the tag of a package that compiles against it is pushed, because the tag
build reads the tags when it checks out, and `Verify-Release-Order` fails it when a dependency changed after the last
tag that it can see. The package must also be on nuget.org before the dependent publishes, because the
`Verify-Published-Dependencies` step fails the publish job otherwise. The project references give these waves:

- Wave 1, which compiles against no package of this repository: `SodaFlow.Core` and `SodaFlow.Functional`.
- Wave 2, which compiles against wave 1: `SodaFlow`, `SodaFlow.FSharp`, `SodaFlow.Async.Core`,
  `SodaFlow.Bindable.ObjectModel.Core`, and `SodaFlow.Collections.Core`.
- Wave 3, which compiles against waves 1 and 2: `SodaFlow.Async`, `SodaFlow.Bindable.ObjectModel`,
  `SodaFlow.Collections`, `SodaFlow.FSharp.Async`, `SodaFlow.FSharp.Bindable.ObjectModel`, and
  `SodaFlow.FSharp.Collections`.

A new reference between two packages can change the waves, and step 3 above shows it.

Push at most three tags at a time, with `git push origin <tag> <tag> <tag>`. GitHub creates no push event when more than
three tags are pushed at once ([Events that trigger
workflows](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#push)), so
`git push --tags` with more than three new tags starts no build and publishes nothing. This rule comes from GitHub's
documentation and was not tested here. A wave with more than three packages therefore takes more than one push. Each
Publish job waits for an approval in the `release` environment before it starts: open the run and choose "Review
deployments". Before the next wave, wait until each Publish job of the wave is green and nuget.org lists each version.
nuget.org validates and indexes a package for some minutes after it accepts the push.

#### When a tag build fails

The publish job is the last job, and it runs only when the build, the tests with coverage, and the inspection pass.
Thus, a run that went red before its Publish step published nothing, and the version is still free.

- A red "Verify release order" step lists the packages to release first. Tag them on the same commit, push those tags
  and wait for them as above, and then run the failed jobs again. For a tag that names no package, delete the tag and
  push the right one. For a tag whose version has no section at the top of the release notes, delete the tag, add the
  section on `main`, and tag a commit that has it.
- A red "Verify the tagged commit is on main or on a maintenance branch" step means that the tag is on a commit that
  neither `main` nor a maintenance branch contains. Nothing was published. Delete the tag from GitHub and from your
  clone, and tag a commit of `main`. The step runs from the workflow file of the tagged commit, so it only stops a tag
  on a branch that already has the step. For a branch cut before 2026-12-08 and not updated from `main` since, the
  `release` environment is the guard; see [The settings that guard a release](#the-settings-that-guard-a-release).
- A red "NuGet login" step means that nuget.org refused to trade the job's token for a key, so nothing was published.
  The trusted publishing policy and the job disagree: the workflow file of the tagged commit does not name the
  `release` environment, or the policy names another one. For a tag on an old commit that is the guard at work, and
  the tag is the mistake. Otherwise correct the policy on nuget.org and run the failed jobs again.
- A red "Verify dependencies are published" step names each dependency that is not on nuget.org yet. Wait until
  nuget.org lists it, and run the failed jobs again.
- A red "Publish" step that names two versions pushed nothing: the package has a version that the tag does not name.
  That comes from a second tag of the same package on the same commit. Delete the tag that is wrong. A tag whose
  version is not a SemVer version, such as `6.0.2.0`, stops earlier, at "Verify release order": delete it, and push
  the right one.
- A red "Create GitHub Release" step comes after the push: the package is on nuget.org, and only its GitHub Release
  is missing. Run the failed jobs again. Publish skips the version that nuget.org already has, and the step makes the
  release.
- A red "Verify binary compatibility" step names each member of a published package that this commit removed, changed,
  or hid. Nothing was published. Treat it as a red build: put the forwarder back, or release the change as a major; see
  [Why a wrapper and its core move together](#why-a-wrapper-and-its-core-move-together).
- A red build, test, or inspection means that the commit needs a fix. Fix it on `main`, and move only the tags that did
  not publish: delete each one from GitHub and from your clone, tag the new commit, and push again in order. A tag that
  published stays where it is, and its fix goes into the next version of that package. `Verify-Release-Order` checks
  the moved tags against the tags that stay.

Running a publish job again after it pushed its package does no harm: Publish skips a version that nuget.org already
has.

#### After the release

- Run `git fetch --tags` and `dotnet cake --target=List-Unreleased-Packages` on the commit of the release. It must list
  no package. A package that it lists changed and did not get a tag, or it depends on a package of the release and was
  left out. The one case that needs no tag is a dependency whose new version has nothing for a user of the listed
  package, such as a change of its documentation only.
- Check that nuget.org lists each version of the release.
- Check that the documentation site shows the release: the Documentation run of the `sodaflow-` tag publishes it. See
  [Publishing the documentation site](#publishing-the-documentation-site).
- When nuget.org has indexed the new versions, move the samples to them in a change of their own: the pinned versions
  in the `ViewModels` project of each sample, the lock files that a restore of each sample rewrites, and the changes to
  the source of the samples that the breaking changes of the release need. `samples/Directory.Build.props` says why the
  lock file must go with the version. Also update each sample README that quotes a version.
- Move the `Release` form of `SodaFlow.Benchmarks.Blotter` to the new versions, in its project file and in its
  `packages.release.lock.json`, so that its comparison is against the new release.
- The next change to a package starts a new section at the top of its `PackageReleaseNotes.md`, with the next version on
  a line of its own. The pack takes the notes from the first line of the file to the next line that holds only a
  version.

#### A patch of an earlier major

A fix for a major that `main` has moved past cannot be a commit of `main`, so it is released from a maintenance
branch. Name the branch `release/` followed by a name that ends in `.x`: `release/5.x` for the packages as they were
at `SodaFlow.Core` 5, or `release/collections-2.x` for one package. The ending matters. The tag build accepts a tagged
commit only when it is on `main` or on a branch that matches `release/*.x`, and the other branches that start with
`release/` do not match.

- Cut the branch from the last tag of that major, push it, and send each fix to it through a pull request, as for
  `main`.
- Tag and release from a commit of the branch, with the same checks and in the same order as above.
  `Verify-Release-Order` and MinVer read the tags that the tagged commit can reach, which on the branch are the tags of
  the earlier major.
- A branch cut from a commit older than the `release` environment has a workflow file that does not name it, and
  nuget.org then gives its tag build no key. In the first pull request to the branch, bring
  `.github/workflows/build.yml`, and the targets of `build.cake` that it calls, up to those of `main`.
- The "Latest" mark stays on the later major; see [GitHub Releases](#github-releases).

No maintenance branch exists yet, so this path has not been used. Rehearse it in a separate clone, as in step 5 above,
before the first tag.

#### GitHub Releases

The publish job makes a GitHub Release for each tag, after nuget.org takes the package, so a release needs no step by
hand. The title is the package and its version, such as `SodaFlow.Core 6.0.0`, and the text is the release notes in the
package that the job pushed. A version with a prerelease label makes a prerelease. GitHub marks one release "Latest",
and that is the newest stable release of `SodaFlow`, the package that a new user installs. The releases of the other
packages are not marked, because each package releases on its own schedule. A stable release of `SodaFlow` takes the
mark only when its version is higher than that of the release that has it, so a patch of an earlier major leaves the
mark on the later major. If someone has moved the mark to a release of another package, the next release of
`SodaFlow` takes it back.

The tags from before the job made releases get theirs one time, from `Backfill-GitHub-Releases`. Run it on a clone of
`main` with every tag fetched and `gh` logged in with write access to the repository:

```bash
git fetch --tags origin
dotnet cake --target=Backfill-GitHub-Releases --exclusive
dotnet cake --target=Backfill-GitHub-Releases --exclusive --create=true
```

The first run makes nothing. It lists each release that it would make, with its title, its kind, and the length of its
text, and the tags that would get no release. The text of each release is the section of its version in the
`PackageReleaseNotes.md` of its package, found as the pack finds the newest section. A tag whose version has no
section gets no release. The second run makes the releases, in the order of the dates of their tags, and skips a tag
that already has its release, so a run again does no harm.

#### Publishing the documentation site

The [documentation site](https://morsecode-software.github.io/SodaFlow/) describes the newest release of `SodaFlow`.
The push of a stable `sodaflow-<version>` tag builds the site from the tagged commit and publishes it, with
`.github/workflows/docs.yml`. A prerelease tag, a tag of another package, and a patch of an earlier major publish
nothing. A push to `main` builds the site to check it and does not publish it, because `main` can have public members
that no package has yet.

To publish the site between two releases of `SodaFlow`, for a correction of a page or for a release of another package
alone, run the workflow by hand: `gh workflow run docs.yml --ref main`. It publishes the pages of `main` as they are, so
do it only while nothing on `main` describes an unreleased member. When something does, wait for the release.

#### The publish job between releases

The publish job runs only for a tag, so a change to it, or to an action that it uses, is not tried until a release.
Before a release that follows such a change, a prerelease tag of `SodaFlow.Functional`, such as
`sodaflow-functional-<version>-rc.1`, runs the whole job, the exchange of the publishing key with nuget.org included.
The release notes of the package must start with the section of `<version>` on the commit of the tag.
`SodaFlow.Functional` depends on no package of this repository, so its checks have nothing to wait for. The packages
that depend on it pack at their stable versions in the same build. A tag build checks only the tagged package for a
dependency on a prerelease, so they do not stop it. Before the push, put the tag on the commit and run
`dotnet cake --target=Pack --tag=<tag>`, which makes the check of the tag build. Without `--tag`, Pack checks every
package and lists, as a warning, the stable ones that now depend on the prerelease. The cost is a prerelease version
that stays on nuget.org, where it can be unlisted but not deleted.

#### The settings that guard a release

A pushed tag is the release, and the checks in the workflow file only run where the tagged commit has them: GitHub
runs the workflow file of the tagged commit, so a tag on an old commit runs an old file. These settings live outside
the files of the repository, so they hold for every commit. A repository admin makes them once, and nothing in the tree
shows whether they exist, which is why they are listed here.

1. **The `release` environment, with a required reviewer.** The publish job names it (`environment: release` in
   `build.yml`). In the repository's Settings, under Environments, create `release`, select "Required reviewers", and
   add the person who releases. Leave "Prevent self-review" off, or the person who pushed the tag cannot approve the
   job. Each publish job then waits for that approval before it starts. Create the environment before the first tag
   build from a workflow file that names it: GitHub creates an environment that a workflow names and that does not
   exist, and the one it creates has no protection rules. To also refuse any ref that is not a release tag, choose
   "Selected branches and tags" under "Deployment branches and tags" and add a tag rule for `sodaflow-*`.
2. **The environment in the trusted publishing policy.** On nuget.org, in the policy of the account that the "NuGet
   login" step names, set "Environment" to `release`. The policy then holds only for a job in that environment. This is
   what stops a tag on an old commit: its workflow file has no `environment` line, so it gets no key, whatever else
   that file lacks. Set it when the change that names the environment is on `main`, and not before: until then a tag
   build of `main` has no environment either.
3. **The tag rule of the `github-pages` environment.** The job that publishes the documentation site runs in it, and
   the environment allows only the branches and tags that its settings name. Under Environments, `github-pages`,
   "Deployment branches and tags", add a tag rule for `sodaflow-*` beside the rule for `main`. Without it, GitHub
   refuses the deploy of a release tag. The site then stays at the earlier release until someone runs the workflow by
   hand from `main`.
4. **A ruleset for the release tags.** A tag ruleset that targets `sodaflow-*` and restricts who may create, update,
   and delete a matching tag, with the person who releases on its bypass list. Then no other account can start a
   release or move a tag that published.

The first release after a change to any of these is its test, because only a tag runs the publish job. Do it with a
prerelease tag, as in [The publish job between releases](#the-publish-job-between-releases).

## Internal members the language packages build on

`SodaFlow.Core` and `SodaFlow.Collections.Core` give their work to the language packages through `internal` members, as
[Why a wrapper and its core move together](#why-a-wrapper-and-its-core-move-together) says. A consumer of a package
cannot call the members below, so the release notes of the packages do not describe them.

### SodaFlow.Core

`SodaFlow.Core` holds the timer system that the C# and F# packages give: the hook that sends `Time` and the alarms at
the start of each transaction, the scheduling with its timer thread, and the clocks. All of it is internal. Each package
keeps its public types and passes their members to it, with its own optional type for `At`, as `Debounce` does. Thus,
the two packages share one copy, and they cannot drift.

A one-shot listener gives the outcome of the transaction of its firing, and `ListenOnceAsync` and `listenOnceAsync` use
it. It gives the value once that transaction has committed, and the exception of a transaction that fails after the
stream fired, also where the transaction fails before the listener runs. For that, a transaction that fails tells each
queued step that it discards which exception failed it, and a step that carried a firing passes that on to a listener
that asks for it. Only this listener asks.

`TransactionInternal.AfterLast` takes an action that runs after every last action, with an alternative for a transaction
that fails that runs after every discard. `TransactionInternal.Outcome` is a small object a transaction allocates on
first request, with three states: unknown until the transaction has run its last actions or started its failure path,
committed once the last actions have run with no throw, and failed from the start of the failure path, before any
release or discard runs. A last action that throws can leave its cell without the value that the transaction computed,
so a committed transaction whose last action threw is failed too, including a last action that an after-last action
queued, which can change the outcome after it was read. A throw from an after-last action or a post leaves it committed,
because neither commits a value. Together they let an action that a transaction hands to another thread learn, when it
runs there, whether the transaction committed, and read the cell when it cannot yet know.
`SodaFlow.Bindable.ObjectModel.Core` uses them so that a one-way bindable value never shows a value from a transaction
that failed.

`ListenOnceImpl`, which the language packages give as `ListenOnce`, and the one-shot listener under `ListenOnceAsync`
get their handle inside the transaction that attaches them, so no firing on another thread can come between the two. The
handler ignores a second firing in one transaction, as `OnceImpl` does. No stream in the public API fires twice in one
transaction, so that part guards against a defect in this library rather than anything a caller can do.

`ListenOnceRootableImpl` gives an `IRootableListener`. It is a one-shot listener that is weak until `Root` is called and
is held by the stream after that, until its first firing or its `Dispose`. A `Root` after either of those does nothing.
The `listenOnceAsync` of `SodaFlow.FSharp` uses it so that an async that never runs leaves no listener behind.

`TransactionInternal.AfterReleaseImpl` runs an action on the calling thread once the outermost transaction has released
the transaction lock, including when that transaction failed. Outside a transaction it runs the action at once. Actions
that throw do not stop the ones after them, and their exceptions come after the transaction's own, so no failure is
lost. Every outermost transaction checks for such actions as it releases the lock. `SodaFlow.Async.Core` uses it to
start its operations outside the lock.

`ChooseInternal` maps and filters in one node, where a map followed by a `FilterSome` builds two. The `FilterSome` and
`Choose` of `SodaFlow` and the `filterSome` and `choose` of `SodaFlow.FSharp` use it, and so do the per-key cells of
`SodaFlow.Collections.Core`, where it takes about a kilobyte off each cell. A language package turns its own optional
type into `MaybeInternal` in the function it passes, which reads the value with no callback, so the node allocates
nothing at a firing. `FilterSomeInternal`, which takes this library's own optional type, allocates no closure at a
firing.

`MutableListener.SetListener` stops the listener that it replaces. A set of the listener that is already the target
stops nothing.

A last action runs after the transaction has drained its queues, so a prioritized step that it queued would have nothing
left to run it. A send or a sample from a last action or an after-last action throws at the call, as the rule of the
last phase above says. A transaction whose last action or after-last action queues a prioritized step fails with an
`InvalidOperationException` that says so, and the failure discards the step, so the next transaction starts clean. The
same check also tests the queues of sends and samples, as a second check behind the throw at the call. Nothing in this
library's own last actions does this; the checks are there to make the mistake loud rather than silent. A last action
can queue a last action, which runs in the same loop, and a post, which runs after it.

The invariant checks of the internal priority queue, which no caller can reach, throw `InvalidOperationException`.
Nothing in the library throws a bare `Exception`.

### SodaFlow.Collections.Core

`StateCellImpl`, `IdentityCellImpl`, and `ItemCellImpl` take a `CellProjection`, which holds the two functions that make
a cell's value and is the key of its cache. Thus, the per-key cell caches are keyed by the projection that fills them,
not by the projected type alone, and two callers that project to one type with different functions do not share a cache.
The language packages each hold one projection per cell type.
