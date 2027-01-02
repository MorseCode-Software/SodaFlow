# Benchmarks

Microbenchmarks of the libraries under `src/`, written with BenchmarkDotNet. The project references the projects, not
the published packages, so a run measures the working tree. Each class asks one question, and its XMLDoc says what it
compares against and how to read the result.

## Running

Release is required: BenchmarkDotNet refuses to measure a debug build. `Program` hands its arguments to a
`BenchmarkSwitcher`, so a new class needs no registration, and `--filter` chooses what runs. Everything, which takes a
while:

```bash
dotnet run -c Release -f net10.0 --project src/CSharp/SodaFlow.Benchmarks -- --filter '*'
```

One class:

```bash
dotnet run -c Release -f net10.0 --project src/CSharp/SodaFlow.Benchmarks -- --filter '*BindableValue*'
```

The project targets `net472` and `net10.0`, so `dotnet run` needs `-f net10.0` to choose the framework of the host.
Each benchmark class declares a job on each runtime, so one run from that host still reports both.

## Reactive collections, OrElseStreams, and MergeStreams

These classes measure a `ReactiveCollection` against the shapes people reach for instead, and `OrElseStreams` and
`MergeStreams` against the switch idioms they replace. Their results are in the subsections below the table. The
[Reactive collections](../../../docs/docs/collections.md) and [Switch and dynamic graphs](../../../docs/docs/switch.md)
pages give only the advice that follows from them, and the reasons behind that advice are in
[CONTRIBUTING.md](../../../CONTRIBUTING.md#reactive-collections).

| Class | What it measures |
| --- | --- |
| `KeyedCollectionEditBenchmarks` | One edit to a key nothing is watching, with twenty rows bound, against a cell sink per mutable value per object and against the same cells fed from one shared edit stream. This is the claim that per-item observation does not follow the size of the collection. Its figures under [Edits and builds](#edits-and-builds) are from before the index from key to cell, when each of the twenty bound rows still tested every change, and they have not been taken again. |
| `KeyedCollectionBuildBenchmarks` | What each of those shapes costs to stand up. |
| `KeyedCollectionObservationBenchmarks` | What a per-item observer costs, which changes with what it is bound to: the collection, a view, or the membership of a view, and `IdentityCell` through a state edit. |
| `KeyedCollectionViewBenchmarks` | The view chain, `Filter`, `SortBy`, and `Take`, against re-deriving the same view from a cell that holds the whole collection. |
| `KeyedCollectionPagingBenchmarks` | Turning the page of a `Slice`, and editing within one, against re-deriving those with `OrderByDescending`, `Skip`, and `Take`. |
| `KeyedCollectionAggregateBenchmarks` | A total over the whole collection folded from the change stream, against one read again from the store. |
| `PerKeyEditBenchmarks` | One edit of one key in ten thousand items, against the number of per-key cells on the collection or on a view: a hundred, a thousand, or ten thousand. Its figures are in the 3.0.0 notes of SodaFlow.Collections.Core below. Before each collection kept an index from key to cell, each bound row filtered every change, and the same edit took 7.2 µs, 61 µs, and 0.75 to 0.79 ms. |
| `WindowShiftBenchmarks` | An add and a removal before a `Slice` of 4, 20, or 200 keys, which move the window by one position and back, and an update of each key in the window. Each key in the window has a state, identity, or item cell. Its figures are in the 3.1.0 notes of SodaFlow.Collections.Core below. |
| `ViewResetRoutingBenchmarks` | A reset of a view of ten thousand items with per-key cells on it: a page turn of fifty keys on a sort, and a switch of a filter between two tenths that share no key. The cells are on 1, 2, 4, or 10 times the keys of one side. Its figures are in the 3.1.0 notes of SodaFlow.Collections.Core below. |
| `ViewReorderRoutingBenchmarks` | A new direction of a sort of ten thousand items, a reset that only changes the order, with 0, 100, 1,000, or 10,000 state cells on it. Its figures are in the 3.1.0 notes of SodaFlow.Collections.Core below. |
| `SortReversedWindowBenchmarks` | An edit of a score and a page turn through a `Slice` of fifty below a sort, and an edit with the sort alone, at 10,000 and 160,000 items, with scores from a range of a million or of ten, in the direction the sort was built and in the opposite direction. Its figures are in the 3.1.0 notes of SodaFlow.Collections.Core below. |
| `KeyedCollectionScaleBenchmarks` | One question, what a selective filter costs per edit, up to a million items. |
| `MergeStreamsBenchmarks` | `OrElseStreams` and `MergeStreams` against their idioms, the switch of an `OrElse` and the switch of a `Merge` with a concatenation, over the rows' streams: the build, a row that leaves or comes, a row that moves, and a firing, at ten, a hundred, and a thousand rows. The figures under [OrElseStreams and MergeStreams](#orelsestreams-and-mergestreams) come from one BenchmarkDotNet run on .NET 10: each arm's allocation minus that of the arm `None`, a listener of the list of rows alone. Measure a move apart, with a listener of the list in both arms: `None` allocates more for a change than `OrElseStreams` does, and the difference reads about -104 bytes. The idioms' figures depend on the runtime settings: at a thousand rows, a row that leaves or comes reads 294 KB for the switch of an `OrElse` with the defaults, and 372 to 377 KB with TieredPGO and concurrent collection off. |
| `SeveralMergesBenchmarks` | A change of one list under one or four `OrElseStreams` or `MergeStreams`, at ten and a thousand rows. A merge must be able to undo its link if another link later in the same transaction throws. Compare one merge with four to see whether several merges in one transaction cost more per merge than one does. |

Run them all with:

```bash
dotnet run -c Release -f net10.0 --project src/CSharp/SodaFlow.Benchmarks -- --filter '*KeyedCollection*'
```

### Edits and builds

`KeyedCollectionEditBenchmarks` and `KeyedCollectionBuildBenchmarks` test the claim that the cost of an edit follows
neither the size of the collection nor the number of rows that watch other keys. They measure it against the two shapes
people reach for instead: a cell sink per mutable value per object, and the same cells fed from one shared edit stream.

Sinks per field win on the time that one edit takes, and the benchmark says so. What they cost is everything the build
benchmark shows: `items × fields` graph nodes whether or not anything reads them. They also cannot be fed from a stream
(see [Why a collection, and why it is declared
whole](../../../CONTRIBUTING.md#why-a-collection-and-why-it-is-declared-whole) in CONTRIBUTING.md), so read that column
as the floor a collection would hit if none of its data were computed, rather than as the alternative being chosen
against. The real alternative is the next column: the same cells wired to a stream of edits so that they compose, where
every edit in the collection evaluates one filter per item.

The figures are machine-specific and will drift; their shape is the point. One edit to a key nothing is watching, with
twenty rows bound, on .NET 10 on one developer machine. The collection's figures are from before the index from key to
cell, so they overstate what an edit costs now:

| Items | Sinks per field | Cells per field from a stream | Reactive collection |
| --- | --- | --- | --- |
| 1,000 | 0.70 µs | 108 µs | 5.9 µs |
| 10,000 | 0.71 µs | 3,010 µs | 6.3 µs |

Ten times the items costs the stream-fed cells twenty-eight times the work and the collection seven percent. Sinks per
field are flat too, and faster, but they are the shape that cannot be fed from a stream.

Standing the same collections up, on the same machine:

| Items | Sinks per field | Cells per field from a stream | Reactive collection |
| --- | --- | --- | --- |
| 1,000 | 4.6 ms, 3.8 MB | 15.3 ms, 5.5 MB | 0.44 ms, 0.55 MB |
| 10,000 | 115 ms, 36.9 MB | 217 ms, 54.4 MB | 7.3 ms, 4.5 MB |

A cell per mutable value is `items × fields` graph nodes, and at ten thousand items that is 115 ms and 37 MB spent
before anything is on screen. The collection is sixteen times less of the first and eight times less of the second,
because the only per-item graph nodes it builds are the twenty that a view asked for.

### Observing through a view

In `KeyedCollectionObservationBenchmarks`, observing through a view measures the same as observing the collection
directly: at twenty observers and ten thousand items, 14.1 µs through a view against 14.2 µs without one. Holding
twenty identity cells through a state edit measures the same as holding none, because a state edit never wakes an
`IdentityCell`. An edit of many keys in one transaction measures close to the same through a view as on the
collection; `ViewChangeProjectionBenchmarks`, in the 3.0.0 notes of SodaFlow.Collections.Core below, has the figures.
[Observing through a view](../../../CONTRIBUTING.md#observing-through-a-view) in CONTRIBUTING.md says how a view is
built so that this holds.

### The view chain

`KeyedCollectionViewBenchmarks` keeps "the top twenty unfrozen items by score" current, against deriving it again from
a cell that holds the whole collection with `Where`, `OrderByDescending`, and `Take`:

| Operation | Items | Re-derived | Chained | Chained, identity only |
| --- | --- | --- | --- | --- |
| Edit one item | 1,000 | 68 µs | 11.5 µs | 10.1 µs |
| Edit one item | 10,000 | 725 µs | 12.9 µs | 10.4 µs |
| Add and remove an item | 1,000 | 136 µs | 28 µs | |
| Add and remove an item | 10,000 | 1,428 µs | 30 µs | |
| Change the threshold | 1,000 | 68 µs | 666 µs | 627 µs |
| Change the threshold | 10,000 | 718 µs | 11,069 µs | 10,308 µs |

Read the three operations separately, because they do not agree.

An edit is what the chain is for, and it is flat: eleven microseconds at a thousand items and thirteen at ten thousand,
against a re-derivation that grows with the collection. At ten thousand, that is fifty-six times. Part of that is a
stage knowing it has nothing to do: a state edit can never move a key in the root's own order, the order of arrival, so
a stage directly on a collection does not re-file the key at all. `SortByIdentity` and `FilterByIdentity` say the same
thing about a sort or a filter of the user's own. The last column is a chain of both.

`FilterByIdentity` settles membership but keeps the order of its upstream, so under a sort that reads the state, a state
edit still moves keys within it, and it re-files them as any stage would. Only under an order that reads no state does
it skip that. The two are not equal contributors. Of the last column at ten thousand items, `SortByIdentity` accounts
for almost all of it, 12.9 µs to 10.9 µs and every byte of the allocation, because what it skips is re-filing, which
copies tree paths. `FilterByIdentity` barely registers there. Where it counts is a key the view does not hold, which
[Reading the scale benchmark](#reading-the-scale-benchmark) measures.

Adding and removing is flat too, twenty-eight microseconds and thirty, which is fifty times faster than deriving again
at ten thousand items.

Changing the threshold loses, by ten times at a thousand items and fifteen at ten thousand. Measured separately, a
filter that rebuilds at a new predicate cost about sixteen times as much as deriving the same view again with LINQ, at
ten thousand items. [A change of order or criteria](../../../CONTRIBUTING.md#a-change-of-order-or-criteria) in
CONTRIBUTING.md gives the reason. The Reactive collections page gives only the advice: debounce a predicate that a
keystroke drives, and derive with a `Lift` when the predicate changes about as often as the data, for performance.

The offset of a slice is a criteria too, and it goes the other way by three orders of magnitude; see
[Paging](#paging).

### Reading the scale benchmark

`KeyedCollectionScaleBenchmarks` compares a filter over the state with `FilterByIdentity`, for a key the view does not
hold. An update for such a key costs the ordinary filter a membership test and a predicate test to conclude that there
is nothing to do, and the identity filter settles it with one failed index lookup. Most of what an edit costs is spent
before any stage is consulted, so a saving inside one stage disappears into it. The benchmark therefore has a third arm
with no view stages at all, the floor, and the table below gives the cost of the chain as each arm minus that floor:

| Items | Floor, no chain | Excluded, state | Excluded, identity | Chain cost, state | Chain cost, identity |
| --- | --- | --- | --- | --- | --- |
| 10,000 | 2.79 µs | 6.46 µs | 6.22 µs | 3.67 µs | 3.44 µs |
| 100,000 | 3.16 µs | 6.85 µs | 6.74 µs | 3.69 µs | 3.57 µs |
| 1,000,000 | 3.33 µs | 7.20 µs | 7.07 µs | 3.87 µs | 3.74 µs |

On that measure the identity filter costs three to six percent less than the filter over the state, consistently. It
was ahead in every paired measurement, on both runtimes, and the gap does not grow with the collection. It is largest
at ten thousand items and flat above that. Both things it skips are lookups in an `ImmutableDictionary`, which is a
balanced binary tree, so each costs O(log n): a depth of about fourteen at ten thousand items and twenty at a million.
Six more nodes to read on each lookup are small beside an edit of seven microseconds, so there was never much room for
the gap to open.

Allocation is identical to the byte at every size. What the identity filter skips is reading, and reading allocates
nothing.

The table says more about the collection than about `FilterByIdentity`: a hundred times the items costs an edit
nineteen percent more, 2.79 µs to 3.33 µs with no chain, from ten thousand items to a million. Do not read the identity
column as a reason to sort or filter by identity when the state was meant. It is worth having when the view was going
to be over the identity anyway.

### Paging

`KeyedCollectionPagingBenchmarks` turns the page of a `Slice`, measured against deriving the same page again from a cell
with `OrderByDescending`, `Skip`, and `Take`, on .NET 10:

| Items | Re-derived | Chained | Chained allocates |
| --- | --- | --- | --- |
| 1,000 | 66.7 µs, 17.6 KB | 2.62 µs, 3.2 KB | 5.6× less |
| 10,000 | 713 µs, 158 KB | 2.65 µs, 3.2 KB | 50× less |
| 100,000 | 10,737 µs, 1,564 KB | 2.67 µs, 3.2 KB | 495× less |

The chained column is flat, 2.62 µs to 2.67 µs for a hundred times the items, and the allocation does not move at
all. An offset cannot reorder anything, so the rebuild of the slice constructs one lazy window over the ordering that
the sort above it already holds and touches nothing else. Deriving the page again has to sort the collection again to
find what is on the page.

This differs completely from a change of the predicate of a filter, though both are criteria changes. A filter has to
test every upstream key against the new predicate and file the ones that moved; a slice has nothing to test and
nothing to file. The cost of a criteria change is a property of the stage, not of criteria changes. A page turn also
costs less than an edit through the same chain. A slice rebuilds and reports a reset, and a reset carries no
operations, so the stages below have nothing to process. A scroll by a few keys is not a reset: see
[SodaFlow.Collections.Core 3.2.0](#sodaflowcollectionscore-320).

The same chain, editing one item rather than moving the window. The edit changes a field that is not the sort key, so
nothing can move, and what is measured is the cost of the window for each edit:

| Items | In the page, re-derived | In the page, chained | Outside the page, chained |
| --- | --- | --- | --- |
| 1,000 | 65.6 µs | 8.9 µs | 9.0 µs |
| 10,000 | 705 µs | 10.4 µs | 9.6 µs |
| 100,000 | 10,662 µs | 11.0 µs | 10.9 µs |

Flat again, and 971 times faster than deriving again at a hundred thousand items. Editing an item that the page does
not hold costs the same as editing one it does, and the difference has no consistent direction across sizes. That is
not true of a filter, where an edit to an excluded key costs about half an edit to an included one, because the filter
rejects the key and the stages below it never run. A slice finds that an edit did not concern it by diffing its old
window against its new one, so it always pays for its window: about two microseconds at a twenty-row window. The
Reactive collections page gives only the advice: put a `Filter` before a `Take` or a `Slice`, for performance.

### Totals

`KeyedCollectionAggregateBenchmarks` compares `Fold` with this cell over the store, which reads the whole collection on
every edit:

```csharp
Cell<long> total = accounts.SnapshotCell.Map(static snapshot =>
{
    long sum = 0;

    foreach (KeyValuePair<Guid, AccountState> pair in snapshot.States.Pairs)
    {
        sum += pair.Value.Balance;
    }

    return sum;
});
```

| Items | Re-derived | Folded |
| --- | --- | --- |
| 1,000 | 28.2 µs | 2.15 µs |
| 10,000 | 293 µs | 2.26 µs |
| 100,000 | 4,955 µs | 2.56 µs |

The folded column is flat, 2.15 µs to 2.56 µs for a hundred times the items, against a re-derivation that follows the
collection: 1,933 times at a hundred thousand. Allocation is identical between the two and nearly constant in the
collection, which is the one way this differs from the other tables: summing builds nothing for each item, so the gain
is processor time alone.

Reading `Keys` with a lookup for each item, rather than `Pairs`, made summing one field cost more than sorting the whole
collection. [Storage](../../../CONTRIBUTING.md#storage) in CONTRIBUTING.md has the comparison of the two.

### Figures that no class here takes

No class in this project measures the figures below, so they cannot be taken again from here.

A sort above a filter files every key of the collection under a new order, where a sort below a filter files only the
keys that the filter kept. At 100,000 items, with a filter that keeps 5% of them, reversing the order took 30 ms with
the sort first and under 1 ms with the filter first.

In F#, a match through the cases of a `keyChangesStream` operation allocates the case and its tuple, which holds the
key: for an `int` key, 56 bytes for each operation and 64 for a move, on .NET 10, and for a `Guid` key, 72 bytes for
each. A type test such as `:? ViewInsert<_> as insert` allocates nothing. The Reactive collections page gives only the
advice to use a type test in a loop over the operations of a large change, for performance.

### OrElseStreams and MergeStreams

`MergeStreamsBenchmarks`, on .NET 10 at a thousand rows, each row with a stream of its own. Each figure is the bytes
allocated beyond a graph without the merge, against the idiom that the operator replaces: the switch of an `OrElse` for
`OrElseStreams`, and the switch of a `Merge` with a concatenation for `MergeStreams`. 1 KB is 1,000 bytes.

| | Build and first listen | A row leaves or arrives | A row moves | One item fires |
| --- | ---: | ---: | ---: | ---: |
| `OrElseStreams` / its idiom | 308 KB / 277 KB | 8.0 KB / 295 KB | about 120 bytes / 294 KB | 224 / 304 bytes |
| `MergeStreams` / its idiom | 308 KB / 614 KB | 8.0 KB / 622 KB | about 120 bytes / 621 KB | 280 / 408 bytes |

A row that leaves or arrives takes about 115 µs with either operator. The switch of an `OrElse` takes 660 µs, and the
switch of a `Merge` 1,513 µs. A move costs about 120 bytes. That is less than the graph without the merge allocates for
the change, so the table gives the operator's own figure there. The build of `OrElseStreams` costs about a tenth more
than its idiom, for the table that keeps each link and its position. Each other figure on .NET 10 is lower than the
idiom's.

On .NET Framework 4.7.2, the build costs more. At a thousand rows, it allocates 432 KB, which is 55 percent more than
the 278 KB of the switch of an `OrElse`. [Switch](../../../CONTRIBUTING.md#switch) in CONTRIBUTING.md says how the two
operators keep their links.

## The bindable packages

`BindableRefreshBenchmarks` measures one change delivered to a one-way value, a two-way value, and a command through a
scheduler that queues, and to a one-way value through `SynchronizationContextBindingScheduler`. `OneWayScaleBenchmarks`
measures many one-way values updated in one transaction. The allocations in the 5.0.0 notes of
SodaFlow.Bindable.ObjectModel.Core are of these paths and of the same paths with `BindingScheduler.Immediate`.

## Measurements behind the release notes

The release notes of a package give only the headline results of the changes that made something cost less. The
paragraphs below are the measurements behind them, as they were written with each change, in the sequence the notes had
them. Each paragraph compares the code just before one change with the code just after it, so the figures of two
paragraphs do not share a baseline. Where a paragraph says "above" or "below", it means another paragraph of this
section. A paragraph that opens with a sentence in bold is the measured part of a longer release note, and that sentence
says what the note is about.

### SodaFlow.Core 6.0.0

This release removed the strong listener. Where a paragraph below names ListenStrong in a measurement, the measurement
is from before this removal, and the benchmark of that name now attaches the listener that is left.

**A derived stream or cell that nothing observes disconnects from its inputs.** Measured on .NET 10: a send into a cell
with a hundred maps that were listened to and released 25.6 µs and 56,288 bytes to 175 ns and 536 bytes, and 58.1 to
0.42 µs on .NET Framework 4.7.2; a send and then a sample of such a map 469 to 214 ns and 1,168 to 640 bytes; a bind and
an unbind of a map, a lift, a merge, or a sink within 4 percent, with the same bytes; a send into the source of a map
before each bind and unbind, the case that disconnects and connects it again each time, 731 to 910 ns and 1,472 to 1,538
bytes; building a switch of a constant cell of one cell 8.36 to 3.77 ms and 2,765 to 2,210 KB; and building a constant
cell 8.1 to 9.1 µs and 70.4 to 93.8 KB, for the three version fields each behavior now carries.

A map or a lift of a cell or a behavior is its own node, where it was a hold of an output stream: the operator sent into
a stream, and the behavior listened to it. The value now arrives at the behavior directly, the initial value comes from
the operator without a lazy sample, and the stream of the updates is made only when something asks for it: a listener, a
lift or other operator on top, or Updates and Values. What a caller sees does not change, including the value a listener
gets when it asks for the updates in the transaction that changed them. Measured on building a thousand, .NET 10: a map
of one cell 900 to 625 KB and 1.20 to 0.79 ms, a lift of two cells 1,469 to 1,163 KB and 2.13 to 1.51 ms, and a lift of
six cells 3,184 to 2,824 KB and 6.54 to 5.00 ms. A send through a lift allocates what it did.

A firing no longer takes a lock that the whole process shares to read the listeners of each stream it reaches. Each node
keeps a snapshot of its listeners, which changes only when a listener is added or removed. A send now reads the snapshot
without the lock, and takes the lock only to build a new one after a change. Measured on .NET 10: a send to a sink with
one listener 171 to 162 ns, through a chain of eight maps 699 to 627 ns, to a fan-out of eight maps 1,045 to 964 ns, and
to one input of a lift of two cells 443 to 422 ns. On .NET Framework 4.7.2 the chain goes from 1,867 to 1,776 ns. A send
allocates what it did.

A send on a sink from outside a transaction allocates two objects fewer: the transaction's send queue holds an entry
with the sink and the value as fields, where it held a closure and a delegate, and the send enters the transaction
through a static function with a state, where it captured the sink and the value in a second closure. Measured on a
send to a sink with one listener, .NET 10: 192 to 183 ns and 680 to 544 bytes.

A transaction that commits gives the queues it used for sends, last actions, and samples, and its list of nodes to
activate, to the next transaction, which uses them in place of new ones. Each goes back empty, and only if it never held
more than 64 entries, so a large transaction does not keep a large queue alive. A transaction that fails gives nothing
back. Measured on .NET 10, time and bytes allocated: a send to a sink with one listener 245 to 190 ns and 536 to 288
bytes, to a fan-out of eight maps 1,370 to 1,147 ns and 2,360 to 1,488 bytes, through a chain of eight maps 880 to 686
ns and 1,800 to 928 bytes, and through a chain of 32 maps 2,618 to 2,077 ns and 6,072 to 2,848 bytes. A collection with
a state cell for each of 1,000 keys builds for 1,610 KB where it built for 1,980 KB, and for each of 10,000 keys for
15,997 KB where it built for 19,484 KB. An empty transaction allocates what it did.

The queue of the actions that run after the last actions goes to the next transaction in the same way. A binding
scheduler uses it in each transaction that gives a batch to its context, and so does each item that MapAsync starts.
Measured on .NET 10: a send that a binding scheduler delivers one way on a synchronization context, 408 to 383 ns and
792 to 632 bytes. Each admission to a MapAsync pipeline allocates 160 bytes less.

A transaction whose first entry in the priority queue has a deep rank no longer walks every empty bucket below that
rank. The queue starts each transaction empty with its floor at zero, so a send whose only listener sat at rank one
thousand, as the second source of a merge with a deep stream does, walked a thousand buckets before it ran. The empty
floor is now above the ceiling, and the first entry sets it. Measured on such a send with the merge's chain at 10,
100, and 1000 maps, .NET 10: 409, 852, and 4965 ns to 341, 347, and 352 ns. A send to a sink with one listener does
not change.

Merge and OrElse on a list of streams, and mergeAll and orElseAll in F#, now go through one node. Each input keeps
its value of the transaction in a slot of its own, and one action at the output, queued when the first value of the
transaction arrives, folds the slots in list order and sends once. Before, the list became a balanced tree of pairwise
merges, each a coalesce node, so a value crossed about log2 n nodes on its way out. The rule for simultaneous values
does not change: the value from the stream earlier in the list is the left argument of the function, whatever the
order the inputs fired in, and a stream that fires more than once in a transaction folds its own firings first, in
their order. Measured on an edit through the first of 1, 2, 8, and 32 edit streams of a collection, which merges them
this way from SodaFlow.Collections.Core 3.0.0, .NET 10: 1.52, 1.71, 2.10, and 2.58 µs with the tree, and 1.51, 1.65,
1.70, and 1.67 µs with the node.

Lift of two to eight cells or behaviors, Lift of a list, Apply, SnapshotLatest, MergeMaybes, and Merge of two streams
with a function each go through one node. Before, the inputs of each sent into a pulse stream, a coalesce on that
stream made the one firing of the transaction, and a listener on the coalesce sent to the output, so an update
crossed three nodes and three listener hops for one piece of work. Apply brought each input in through Value, which
is itself a stream and a coalesce, and had a coalesce of its own on the output, six nodes in all. Now each input
listens into the output node, and a gate queues one action there at the first update of the transaction; the action
reads what each input captured and sends once. The lift of a list also stops allocating per update: it sent a
closure for each input that updated and combined them into one delegate, and it now keeps a slot for each input.
Nothing a caller can see changes: one firing per transaction, the captured value of each input that updated and the
current value of each that did not, and a transaction that fails discards the queued action. Measured on a send to
one input, .NET 10, time and bytes allocated: Lift of two 627 to 430 ns and 1,304 to 928 bytes, Lift of six 640 to
445 ns, both inputs of a Lift of two in one transaction 922 to 694 ns, Lift of a list of six 697 to 475 ns and 1,496
to 976 bytes, Apply 760 to 442 ns on the argument and 769 to 463 ns on the function, Merge of two with a function
326 to 276 ns, SnapshotLatest 421 to 280 ns on the stream and 405 to 265 ns on the cell, and Merge of two types 457
to 309 ns. On .NET Framework the figures are about twice those and move the same way.

**The wait of ListenOnceAsync is held by every root of its stream.** The cost is one small object per such stream and
one entry per root per wait. Measured on .NET 10, a lift of two cells builds for 2,746 bytes where it built for 2,682, a
lift of six for 4,482 where 4,258, a merge of two streams for 1,694 where 1,590, and a switch for 56 bytes more.

**The keep-alive set of a loop goes to its roots at the first wait in the set.** Measured in the blotter benchmarks on
.NET 10, with four runs on each side, by the fastest run of each side. At 10,000 orders, a reverse of the sort took
2,250 µs and takes 2,020 µs. A page forward and back took 2,311 µs and takes 2,089 µs, and the life of an order took
2,038 µs and takes 1,934 µs. For a tick, a search, and a change of the sort column, the two sides differ less than two
runs of one side. The build of a blotter of 1,000 orders allocated 2,765 KB, and allocates 2,714 KB. A change of the
view allocates what it did.

Building a graph costs less. A stream kept two lists from its construction, one of the listeners attached to it and
one in the cleanup registry, and a stream in a chain has exactly one of each; both now hold the first listener in a
field and make the list only at the second. A node did the same with the hash set of its listeners, which was a set
object and two arrays for the one listener a node in a chain has; it now holds its first listener in a field and makes
the set at the second link. The internal Listen that every single-input operator calls once passes its arguments to
the transaction as a state instead of capturing them in a closure. Measured in a new benchmark, GraphBuildBenchmarks,
per thousand nodes built in one transaction, in one session, .NET 10: a chain of maps 1.57 ms and 909 KB before, 1.06
ms and 488 KB after; a map with a hold 2.23 ms and 1,442 KB to 1.90 ms and 1,200 KB; a lift of two cells 4.82 ms and
3,089 KB to 3.90 ms and 2,935 KB; a constant cell 793 to 645 µs; a sink alone 442 to 388 µs. .NET Framework 4.7.2
moves in proportion: the chain 1.52 to 1.25 ms over the node and the Listen change alone. The benchmark has an arm for
each common shape, so a later change to construction can be measured against this one.

A hold, a lazy hold, and the state under Accum, Collect, and Calm no longer allocate delegates for the actions a
transaction runs at its end. A behavior, a stream, a lazy sample, and that state are their own commit, discard, and
sample actions, which the transaction holds as objects where it held delegates, and the state under Accum, Collect, and
Calm, which also allocated a delegate in every transaction that fired, now allocates nothing for the protocol. A lazy
sample of a behavior reads the behavior itself in the sample phase, and a sample of a behavior through a function, which
Map, Calm, and the switches take as their initial value, is one object where it was two samples with a closure each.
Value, which is under Cell.Listen, Cell.Values, and both switches, is one stream: its updates
arrive at a bare node that links into the output, and the right-wins coalesce runs on the output node, where before a
second stream with its own listener did that one node later. Measured in GraphBuildBenchmarks, per thousand, .NET 10: a
map of one cell 2.22 ms and 2,078 KB to 1.78 ms and 1,340 KB, an accum 2.30 ms and 2,191 KB to 1.94 ms and 1,585 KB,
ListenStrong on one cell 4.84 ms and 2,880 KB to 3.41 ms and 2,224 KB, a switch of a constant cell 36.2 ms and 10,019 KB
to 27.9 ms and 7,491 KB, a lift of two cells 3.68 ms and 2,750 KB to 3.21 ms and 2,441 KB, and a filter view of a
collection of ten 75.5 ms and 17,160 KB to 66.0 ms and 15,483 KB. A send that switches the outer cell of a switch costs
3.79 µs and 4,345 B to 3.03 µs and 3,260 B, and a send into a lift of two is unchanged at 437 ns and 928 B.

A switch builds for half of what it did and switches for less than two thirds. The value of a behavior is a listener
object that delivers to a consumer, and Value is that object with its output stream as the consumer, so Cell.Listen
and Cell.Values no longer allocate a delegate for the send in each transaction that fires. SwitchB
and SwitchC are that object on the outer behavior, and each behavior they select gets one whose consumer sends into the
output, where before the switch built a Value and a listener on it for the outer behavior and again for every selection,
with a closure and two delegates for the commit. SwitchC selects the behavior of each cell through a function on the
switch, where before it mapped the outer cell to a cell of behaviors that only the switch read. Measured in
GraphBuildBenchmarks, per thousand, .NET 10: a switch of a constant cell 27.9 ms and 7,491 KB to 11.9 ms and 3,756 KB,
and ListenStrong on one cell 3.41 ms and 2,224 KB to 3.27 ms and 2,010 KB. In LiftBenchmarks, a send that switches the
outer cell of a switch costs 3.03 µs and 3,260 B to 1.16 µs and 1,858 B on .NET 10 and 4.41 µs and 3,329 B to 1.92 µs
and 1,890 B on .NET Framework.

A link is two objects and a stream is three. The target that a node holds for each link is also the weak view of the
listener that made the link: it holds its source node and removes itself from it, where before a third object held the
node and the target for that. The node of a stream holds the registry entry of the stream, the weak handle and the views
of the attached listeners, where before an object of its own held them and the registry held that; the registry now
holds the nodes. A node registers when the first listener is attached to its stream, because the registry exists to stop
the attached listeners of a dead stream, and a stream with none has nothing to stop: a sink takes no weak handle and no
registry slot at all. Measured in the scratch harness on .NET 10, a map in a chain is 465 to 417 bytes, and a full
garbage collection with 100,000 live map nodes takes 32.7 ms to 26.6 ms, because each map is two objects fewer. In
GraphBuildBenchmarks, per thousand, .NET 10: a chain of maps 1.04 ms and 481 KB to 0.95 ms and 435 KB, ListenStrong on
one stream 371 µs and 579 KB to 347 µs and 555 KB, and a sink 395 µs and 437 KB to 52 µs and 367 KB.

The registry sweep after a young collection no longer walks the live graph. The sweep ran after every collection and
read every entry under the registry lock, whether or not anything had died, which was 1.1 ms at 75,000 live streams and
4.2 ms at 300,000 on .NET 10, about a hundred times a second under load, and every stream that registered waited on that
lock. The registry now keeps its entries by garbage collector generation. A stream in generation N can die only in a
collection of generation N or higher, so the sweep after a collection of generation N examines generations 0 to N, and a
sweep after a young collection takes about a microsecond at any size. A full sweep costs what it did. A loop that builds
a map and sends, with 300,000 live streams in the registry, runs 24,000 pairs a second before and 52,000 after.

Transaction.Run and Transaction.RunVoid allocate nothing of their own. Run wrapped its function in a closure and a
delegate for the state-passing Apply, and RunVoid wrapped its action in a second closure and delegate before that, so
an empty RunVoid inside an open transaction cost 176 bytes for nothing. Both now pass the caller's delegate as the
state. Measured in the scratch harness on .NET 10: an empty RunVoid from outside a transaction 55 ns and 288 bytes to
36 ns and 112 bytes, a Run that returns a value 42 ns and 200 bytes to 35 ns and 112 bytes, and an empty RunVoid
inside an open transaction 27 ns and 176 bytes to 6 ns and nothing. The 112 bytes that remain are the transaction.
The F# Transaction.run goes through the same path.

A list lift copies its inputs once. The enumerable overload copied them to an array and then the overload it called
copied that array again, and the cell overloads went through the same path with a Select in front, so a lift of
cells paid two copies and a lift of behaviors from a collection one. Every overload now hands one array to the lift,
which is 8 bytes per input less: a lift of 1,000 cells from an array is 532 KB to 524 KB on .NET 10, and one of 4,000
is 2,120 KB to 2,088 KB.

A merge of two streams, and so OrElse, no longer goes through the list merge. The list merge is one node for n inputs,
which was right for n, but it allocates the input array, a slots array, a closure and a delegate for each input
because the index is captured, and a closure for the fold, and a merge of two is the common case. A new MergeTwo holds
the two slots in fields and gives its methods as the delegates, with the same semantics: the left value goes to the
left of the function when both fire, an input that fires more than once in a transaction folds into its own slot in
order, and a failed transaction clears the slots. The list merge routes two inputs to it as well. Measured in the
scratch harness on .NET 10: a merge of two with a function 1,562 bytes to 1,362, OrElse 1,642 to 1,442, and a list
merge of two 1,726 to 1,638, against 425 for a map; a list merge of three or four is unchanged. The second link, the
gate, and their delegates are what remains, so a merge stays about three maps.

A merge of two streams of different types, the Merge overload that gives a tuple of two Maybe values, takes the same
step. It went through the merge of maybes for n inputs, which captures each input in an object of its own and adds an
array of them, a closure that makes the array, and a closure that reads them. A new MergeTwoMaybes holds the two slots
in fields and gives its methods as the delegates, with the same semantics: each slot keeps the last value its input
sent in the transaction, the gate reads the two once, and a slot a failed transaction filled gives no value. Measured
in the scratch harness on .NET 10: 1,559 bytes to 1,287. A merge of three or four streams of different types is
unchanged.

Cell.Calm opens one transaction when called outside one, where it opened four: one each for the two samples, the
updates, the calm, and the hold, so four lock acquisitions, four runs of every start hook, and four transaction
objects for one calm. The steps now share one transaction, and Accum's hold and a stream's Calm no longer open a
nested Apply that found the transaction open and allocated a closure for nothing. Nothing observable changes, since
the samples are captured at the end of whichever transaction closes them either way, and a calm built from outside is
now atomic with respect to a send from another thread. Measured in the scratch harness on .NET 10, built from outside
a transaction: a cell calm 4 transactions to 1, 3,085 bytes to 1,733, and 3,320 ns to 2,030; an accum 1,673 bytes to
1,577; a stream calm 1,209 bytes to 1,121. A cell's Listen goes through one transaction as before and
allocates the same.

Transaction.Post allocates nothing of its own when no transaction is open, where it allocated four objects: two to
wrap the action in the delegate type of the post queue, and two to capture it for the transaction it opened. The
action runs in that transaction as before. When a transaction is open, the post still queues one closure, where it
queued the same two wrappers and the closure. Measured in the scratch harness on .NET 10: a post from outside a
transaction 296 bytes to 152, which is the transaction itself; a post from inside one 536 bytes to 456. The bindable
values build on this, and SodaFlow.Bindable.ObjectModel.Core 5.0.0 says what it saves there.

Sample on a cell or a behavior from outside a transaction allocates no delegate, where it allocated one of 64 bytes
for the lambda that captured the behavior; the transaction it opens is what remains. A two-way bindable value's
refresh is such a sample on every change. Measured in the scratch harness on .NET 10: 176 bytes to 112 and about 118
ns to 105 per sample.

Every operation that opens a transaction when none is open now does so through a static lambda with its values as the
state, where it captured them in a closure: a display class and a delegate per call, also when a transaction was
already open and the lambda ran at once. That covers each lift, snapshot, merge, calm, accum, collect, switch, hold
with a lazy sample, and listen on a cell, the loop builders, the collection root, and the async map. Nothing
observable changes. Measured in the scratch harness on .NET 10, bytes per construction inside one transaction, before
and after: a hold 369 to 305, an accum 1,294 to 1,142, a collect 835 to 747, a merge of two with a function 1,362 to
1,258, a cell map 1,310 to 1,150, a cell lift of two 2,355 to 2,195 and of six 4,030 to 3,869, a cell calm 2,235 to
2,075, a switch 3,757 to 3,541; from outside a transaction, a lift 2,321 to 2,161 and an accum 1,577 to 1,425.

A link to a node with no listeners no longer takes the listeners lock to walk its descendants, which it has none of.
Every link in a chain had that lock, because the target of a link is the fresh output node. The node keeps a flag
that the lock sets. A chain of maps measures the same within the noise of the harness, so this removes a lock, not a
measured cost.

A constant costs about a hundred bytes. Cell.Constant built a never stream and a behavior that listened to it, with
the node, the registry entry, the link, and the listener of a real hold, for a stream that cannot fire: 627 µs and
957 KB per thousand constants on .NET 10. A constant behavior now holds only its value, and Updates makes the never
stream at the first ask, in the transaction: 12 µs and 102 KB per thousand. Nothing observable changes; a constant's
Updates is still a stream that never fires.

A lift allocates less. Each input of a lift, a snapshot of the latest values, or a merge of maybes had two closures
and two delegates between its stream and the shared gate; it now has one object that holds its slot and is its own
listener action. A lift's output is built through one object in place of three delegates, an array, and a second
lambda for the lazy initial value. GraphBuildBenchmarks, per thousand two-cell lifts, .NET 10: 3.81 ms and 2,998 KB
before, 3.61 ms and 2,688 KB after; .NET Framework 4.7.2: 5.27 to 4.61 ms and 3,036 to 2,721 KB. A lift of six
cells, which the benchmark now has an arm for, gains more: 11.15 ms and 5,010 KB to 10.27 ms and 4,470 KB on .NET 10,
and 12.91 to 11.88 ms on .NET Framework 4.7.2.

A link is one object where it was three, and an operator's output stream takes no weak handle. The action of a link was
a lambda, which is a closure and a delegate, and a listener object held the delegate alive because the node holds the
action through a weak reference. An operator's action is now one object that holds what the lambda captured, is the
action, and is the listener that the output attaches; a handler given to Listen goes behind such an
object too, and a behavior is the action of its own link. The registry, which stopped the links of a collected stream
through a weak handle to that stream, asks the weak reference that the first attached link already holds, because that
link's action holds the stream, so no operator stream allocates a handle. Nothing observable changes. Measured in
GraphBuildBenchmarks, per thousand, before and after, .NET 10 then .NET Framework 4.7.2: a chain of maps 1.14 ms and 442
KB to 0.68 ms and 362 KB, and 1.12 ms to 0.83 ms; a fan-out of maps 1.02 to 0.89 ms and 586 to 495 KB, and 1.64 to 0.99
ms; a map with a hold 1.62 to 1.78 ms and 919 to 726 KB, and 2.25 to 1.94 ms, where the .NET 10 time is inside the noise
of an arm that spends two thirds of its time in collections: runs of it with memory randomization swing by forty percent
on the same code, and the scratch harness, which separates the pauses with GC.GetTotalPauseDuration, puts the work
outside the pauses at 640 to 790 ns per node on the branch against 720 to 890 ns on main; a map of one cell 1.49 to 1.22
ms and 1,127 to 922 KB, and 2.01 to 1.65 ms; an accum 1.55 to 1.31 ms and 1,288 to 1,094 KB, and 2.04 to 1.67 ms; a
merge of two streams 2.59 to 1.73 ms and 1,522 to 1,420 KB, and 2.55 to 2.26 ms; a lift of two cells 3.20 to 2.39 ms and
2,199 to 1,919 KB, and 3.80 to 3.29 ms; a lift of six 8.33 to 7.35 ms and 4,268 to 3,634 KB, and 10.57 to 8.75 ms; a
switch of a constant cell 13.97 to 8.87 ms and 3,455 to 3,171 KB, and 12.49 to 9.41 ms; ListenStrong on one stream 388
to 330 µs and 555 to 469 KB, and 463 to 441 µs; ListenStrong on one cell 3.79 to 2.88 ms and 1,875 to 1,693 KB, and 4.17
to 3.56 ms; a filter view of a collection of ten 49.6 to 37.7 ms and 10,133 to 9,200 KB, and 41.2 to 34.0 ms. In the
scratch harness on .NET 10, a full collection over 100,000 live maps takes 25.6 ms to 19.2 ms, because each map is two
objects fewer.

A value listener's initial value and a switch's first selection queue on one shared rank-zero node. Each queued through
an entry on a new node of its own, so that the entry sat at rank zero, and an entry registers with its node, which
allocates the node's entry list at the first registration: a node, a list, and the list's array, about 150 bytes, for a
rank that nothing can raise because nothing links into a node that nothing holds. The one shared node takes those
entries now, and an entry on it goes into no list. A switch makes two value listeners, and Cell.Listen,
Cell.Values, and every bindable value make one. Nothing observable changes. Measured in
GraphBuildBenchmarks, per thousand, before and after, .NET 10 then .NET Framework 4.7.2: a switch of a constant cell
8.87 to 9.14 ms and 3,171 to 2,877 KB, and 9.41 to 9.09 ms; ListenStrong on one cell 2.88 to 2.67 ms and 1,693 to 1,546
KB, and 3.56 to 3.46 ms. The switch's .NET 10 time moves inside its error of 0.18 ms either way. In the scratch probe on
.NET 10, a switch of a constant cell is 3,106 to 2,799 bytes, and ListenStrong on a cell 1,648 to 1,496.

An operator that reads all of its inputs before it sends is its own gate, and a lift, a SnapshotLatest, and a merge of
maybes are one object for each arity. The gate that queues such an operator once in a transaction was an object that
held the operator's step and discard as delegates, wrapped each in a closure, and held none of the operator's state:
about 280 bytes in every lift, merge of two or more streams, merge of maybes, list lift, and SnapshotLatest. The
operator now derives from the gate. A lift also kept its recombine step and its initial value as two delegates on a
closure, and SnapshotLatest and a merge of maybes for three or more streams built their captures through closures and an
array; the object for each arity holds the inputs and the function as fields and gives those steps as methods, and a
lift's object is the source of the lazy sample its hold starts from. Nothing observable changes. Measured in
GraphBuildBenchmarks, per thousand, before and after, .NET 10 then .NET Framework 4.7.2: a lift of two cells 2.38 to
2.13 ms and 1,920 to 1,492 KB, and 3.30 to 2.84 ms; a lift of six 7.38 to 6.40 ms and 3,639 to 3,205 KB, and 8.75 to
7.99 ms; a merge of two streams 1.70 to 1.57 ms and 1,420 to 1,086 KB, and 2.25 to 2.00 ms. In the scratch probe on .NET
10, per item: a SnapshotLatest of one cell is 1,380 to 929 bytes, a merge of maybes of three streams 1,886 to 1,394, and
a list merge of three 1,943 to 1,553.

Changed: the start hook of a timer system allocates nothing in a transaction with no alarm due while the clock has not
moved, as the C# and F# notes say. Two functions in the hook kept a variable of the hook, and C# makes the object that
holds such a variable when the code reaches the variable, not when the function runs. Thus, the hook allocated 56 bytes
at the start of every transaction in the process, also with no alarm due. A clock that moved makes the hook send the new
time, and that send allocates, as before. Measured on .NET 10, an empty transaction with a SecondsTimerSystem alive,
whose clock moves at each transaction: 343 to 321 ns and 448 to 392 bytes. On .NET Framework 4.7.2, 597 to 584 ns and
449 to 393 bytes. Of the 392 bytes, 104 are the empty transaction itself and 288 are the send of the new time.

Changed: the queue behind Defer and Split is a list in order of arrival, sorted by position when a round of it runs,
where it was a dictionary from a position to one delegate that joined every split at that position. The splits at one
position still run in one transaction, in the order they were made, and the positions still run in order. That is what
lets a failed child's splits be cut off the end, and it allocates less: no dictionary and key array for each round, and
no delegate that grows when several splits share a position. A transaction also no longer keeps a reference to the one
it defers into, which makes each transaction 8 bytes smaller. DeferredWorkBenchmarks in SodaFlow.Benchmarks measures the
paths where nothing fails. Allocated on .NET 10: a post from a transaction 456 B to 440 B, a post from a posted action
672 to 648, a defer 1,376 to 1,208, a defer after a defer 2,208 to 1,880, and a defer from each of 8 split elements
8,720 to 7,208. The empty transaction that an entry above measured at 112 bytes is 104. Time on .NET Framework 4.7.2,
where the runs were steady: the three split cases 1,002 ns to 950 ns, 1,599 to 1,468, and 7,381 to 6,365, and the two
posts within 3% of what they were. On .NET 10 every case is the same or faster within the noise of the run.

**A chain of deferred work that has no end throws DeferredChainLimitException.** The deepest chain in the tests of the
whole solution is 11 laps. The counts are locals in the drain and nothing on a queued entry, so a post and a split are
the size they were. DeferredWorkBenchmarks allocates the same with the limit and without it: to a hundredth of a byte in
each of its five cases on .NET Framework 4.7.2, and 440, 648, 1,208, 1,880, and 7,208 B on .NET 10. The .NET 10 JIT
removes a 32-byte object from some of these paths when its profile lets it, so a run can read 32 or 64 B more, with the
limit or without it; with dynamic PGO off, the defer case reads 1,240 B both ways. The times do not show the limit: on a
machine that was busy, the runs with it are inside the spread of the runs without it on both runtimes.

**The one-shot listener that gives the outcome of the transaction of its firing.** Nothing changes for any other
listener, and the path of a transaction that commits is the same, with one allocation fewer where a listener attaches to
a stream that already fired in the same transaction.

**Each input slot of Lift, Apply, SnapshotLatest, and the Merge of two streams of different types records the
transaction that filled it.** The record costs 8 bytes per transaction, the id on the transaction object, and no
measurable time on .NET 10. On .NET Framework 4.7.2, measured back to back against the code before this change, a send
to one input of a lift of two cells went from 1,241 to 1,265 ns and of six cells from 1,262 to 1,306 ns; a send into a
SnapshotLatest or a Merge of two types is unchanged within 12 ns. LiftBenchmarks in SodaFlow.Benchmarks measures it.

**ListenOnce gets its handle inside the transaction that attaches it.** A stress test that attached a one-shot listener
over and over on a sink while another thread sent to it saw the handler run twice 726 times in 163,783 calls. The
listener now gets its handle inside the transaction that attaches it, so nothing can fire in between, and the same test
saw no double call in 137,524 calls. It also costs less: Listen now runs in that one transaction rather than opening a
nested one, so each call allocates 112 bytes less on .NET 10 and 176 to 177 bytes less on .NET Framework 4.7.2, and
takes the same time or less. ListenOnceBenchmarks in SodaFlow.Benchmarks measures it.

**The walk that gives a higher rank to each node downstream of a link keeps its own stack on the heap.** The stack is
one array that every walk reuses, kept only while it holds 1,024 levels or fewer, so a chain of that depth or less
allocates nothing for it. RankPropagationBenchmarks in SodaFlow.Benchmarks measures the walk, and a chain of up to 1,000
maps costs the same time and memory as before, within the noise of the runs.

**TransactionInternal.AfterReleaseImpl runs an action once the outermost transaction has released the transaction
lock.** Every outermost transaction now checks for such actions as it releases the lock. On .NET 10 that has no
measurable cost. On .NET Framework 4.7.2, measured back to back against the code before this change, an empty
transaction went from 92.1 to 100.0 ns and a send to a sink with one listener from 337.2 to 358.6 ns. Allocation is
unchanged on both. TransactionBenchmarks in SodaFlow.Benchmarks measures it.

Removed: the internal FilterSomeImpl, which took the optional type of a language package as a match delegate. Each
firing gave that delegate a new closure and a new delegate to send the value, 96 bytes on .NET 10, so FilterSome cost
that much more per firing than a Filter of the same shape. The language packages now use ChooseInternal in its place.

Changed: queuing a step of the graph no longer takes the node rank lock. Every step that an operation queues in a
transaction, which is one per map, filter, or listener that a firing reaches, took and released that lock, and
nothing it guarded could be touched by any thread but the one holding the transaction lock: the queue is read, drained,
and reordered only on that thread, and a rank changes only inside a transaction. Measured back to back against the
code before this change, a send through a chain of 32 maps went from 3,828 to 3,734 ns on .NET 10 and from 5,415 to
5,036 ns on .NET Framework 4.7.2, and a send to a sink with one listener from 210 to 201 ns and from 347 to 322 ns.
Allocation is unchanged. TransactionBenchmarks measures the chain. The lock itself is gone: linking a node to its
target, the one other place that took it, runs under the transaction lock for the same reason.

### SodaFlow.Core 6.1.0

**A transaction finds the next rank that holds an entry from a bitmap of the ranks.** A transaction keeps its entries
in a bucket for each rank. When a bucket emptied, it looked at each rank after it until it found an entry, so a
transaction with one entry at a low rank and one at a deep rank looked at every rank between them. The bitmap has a bit
for each rank and a bit for each word of 64 ranks, so the search reads words rather than buckets.
DeepSecondEntryBenchmarks in SodaFlow.Benchmarks sends to a sink whose targets are a map and a merge after a chain of
maps, so the rank of the merge is about the length of the chain. The figures below are the median of four rounds in
rotated order of the change against main and a placebo build of main, on .NET 10 and .NET Framework 4.7.2.

With a chain of 1,000, 10,000, and 100,000 maps, the send takes 354 ns, 359 ns, and 374 ns on .NET 10, where it took
1,415 ns, 11,030 ns, and 105,868 ns, and 916 ns, 918 ns, and 929 ns on .NET Framework 4.7.2, where it took 2,448 ns,
16,443 ns, and 155,359 ns. With a chain of 10 it takes 355 ns and 906 ns, where it took 363 ns and 905 ns. Allocation
is unchanged. A chain of 100,000 costs 20 ns more than a chain of 1,000 on .NET 10, so the bitmap has no third level.

A first version kept each bit equal to the state of its bucket, and set or cleared a bit each time a bucket filled or
emptied. On .NET 10 that made a transaction with all of its entries at one rank 2 to 5 percent slower, against at most
1.5 percent for the placebo: a send to a sink with one listener and a send through a Choose 5.1 percent, and a send
through a chain of eight maps 3.7 percent. Those transactions search nothing, so the cost was all in the upkeep of the
bits. Now a transaction sets a bit only for a rank after its lowest rank, and a search clears the bit of a bucket that
it finds empty. With that change, no row of TransactionBenchmarks, StreamSendBenchmarks, DeepFirstEntryBenchmarks,
RankPropagationBenchmarks, or the two shallow targets of DeepSecondEntryBenchmarks on .NET 10 is more than 0.8 percent
slower than the placebo. The largest difference from main is 2.1 percent, two shallow targets with a chain of 1,000, on
a row where the placebo moved 2.0 percent. On .NET Framework 4.7.2 the largest rise is 1.6 percent, a send to a sink
with one listener.

### SodaFlow.Collections.Core 3.0.0

**The weak cache of per-key cells sweeps again only after it has doubled in size.** In a benchmark that makes a state
cell for each key of a collection and keeps every cell, the cells for 10,000 keys took 127 ms where they took 449 ms on
.NET 10, and 149 ms where they took 726 ms on .NET Framework 4.7.2. PerKeyCellBenchmarks in SodaFlow.Benchmarks measures
it.

Changed: each per-key cell, from StateCell, IdentityCell, and ItemCell on a collection or a view, builds one node
fewer. The cell was a map that projects the change for its key, a filter that drops the changes for other keys, and a
hold; the map and the filter are now one node. A cell allocates about 930 bytes less, which is 23 percent of what it
allocated, and in the benchmark above the cells for 10,000 keys take 79 ms where they took 128 ms on .NET 10, and
104 ms where they took 146 ms on .NET Framework 4.7.2. What a cell fires is unchanged.

The cost per cell in that benchmark looked as if it grew with the number of keys, from about 8 µs at 1,000 keys to
about 13 µs at 10,000 on .NET 10, and the earlier entry said the reason was not found. It is the garbage collector: the
benchmark keeps every cell, so every object a cell is made of survives every collection and is copied forward, and
that copying starts once the cells outgrow the budget of the youngest generation. With collections suppressed, the
cost is flat at about 4 µs per cell from 2,000 to 20,000 keys, and what a cell allocates is the same at every size.
Fewer objects per cell is the lever, which is what the change above pulls.

Changed: an edit of many keys in one transaction, with many per-key cells on a view, no longer costs every cell a scan
of every operation. A per-key cell on a view asks the change at each transaction whether an operation names its key,
and the change answered with a linear scan of its operations, so n updated keys against m cells cost n × m key
comparisons, almost all of which found nothing. A single-key edit is one comparison per cell, and a change too wide
for a list of operations is a reset, which answers from the store; the cost lived between the two. A change with eight
or more operations now builds a dictionary from each key to whether an insert or a removal names it, at its first
lookup after eight scans, and the three projections answer from it after that. One observer on a wide change still
pays a scan, and nothing pays more than a constant multiple of the cheaper path. The lookups run in the transaction
that sends the change, so the index needs no lock. Nothing public changes.

In a new benchmark, ViewChangeProjectionBenchmarks, an edit of 1,000 keys in one transaction through a filter with 100
state cells on it takes 731 µs where it took 868 µs on .NET 10, against 690 µs for the same cells on the collection;
on .NET Framework 4.7.2 it takes 1,402 µs where it took 1,903 µs, against 1,361 µs on the collection. At 100 keys and
100 cells it takes 80 µs where it took 97 µs on .NET 10, equal to the collection; and at 10 keys the two arms measure
the same as before. The index costs about 22 KB for a change of 1,000 operations.

**A change of a collection or a view reaches only the per-key cells of the keys it names.** In a new benchmark,
PerKeyEditBenchmarks, one edit of one key of a collection of 10,000 items takes 1.6 to 1.8 µs on .NET 10 with 100,
1,000, or 10,000 state cells on it, where it took 7.2 µs, 61 µs, and 0.75 to 0.79 ms; on .NET Framework 4.7.2 it takes
4.6 to 4.9 µs where it took 20 µs, 166 to 169 µs, and 1.9 ms. Cells held with no listener take a little less. On .NET
10, at each of the three counts, the edit takes 3.8 to 4.0 µs with the cells on a filter, 5.3 to 5.9 µs on a sort that
the edit moves the key in, and 8.9 to 9.4 µs for one edit of ten keys. In the Blotter sample's benchmarks on .NET 10, at
1,000 and 10,000 orders, a fill on the page and an amendment take about half the time they took and the whole lifecycle
of an order about two thirds; a tick, a fill off the page, and a page turn measure the same as before.

The router costs something when a cell is made. In PerKeyCellBenchmarks, a state cell allocates 90 to 125 bytes
more, about an eighth of the 930 bytes the change above saved. A collection with a state cell for each key takes the
same time to build at 100 and 1,000 keys, within 4 percent either way on both runtimes. At 10,000 keys it takes up to
6 percent more on .NET Framework 4.7.2 and 8 to 22 percent more on .NET 10, where the runs also vary the most.
The share does not grow with the number of keys. At 100,000 keys the cells take up to 17 percent more on .NET 10 and 4
percent more on .NET Framework 4.7.2, and at 1,000,000 keys up to 7 percent and 5 percent: on .NET 10, 4.9 s where they
took 4.6 s. Cells on a filter view take within 2 percent of the time before at both sizes. At 1,000,000 keys, an edit of
one key with a state cell on each key takes 2.7 µs on .NET 10 and 6.2 µs on .NET Framework 4.7.2, where it took 416 ms
and 516 ms. Thus, at that size the extra time to make the cells is less than one edit took before.

The edit streams of a collection now merge through the one node that a list merge gets in SodaFlow.Core 6.0.0. Before,
they were folded into a chain of pairwise merges that started from a never-firing stream, so an edit crossed one node
for each stream before it, and a collection with one edit stream, the usual shape, paid a merge with that never-firing
stream on every edit. Edits from several streams in one transaction still combine in the order of the streams.
Measured on one edit of one key, on a collection of a thousand items with one observed key, .NET 10: through the first
of 1, 2, 8, and 32 edit streams, 1.71, 1.95, 3.12, and 7.92 µs before and 1.51, 1.65, 1.70, and 1.67 µs after; through
the last stream, which the chain served in one hop, 1.76, 1.74, 1.69, and 1.72 µs before and 1.52, 1.65, 1.71, and
1.69 µs after.

A change of direction on a sort no longer copies the sorted set. A sort stage that receives the same sort value in the
opposite direction did not sort every key again, but it did copy the set it held into a new sorted set, which sorted the
entries once more and allocated a node for each. The stage now reads the set it holds from its end through a view that
costs nothing to make, and a change back to the original direction drops the view. The view keeps the documented rule
for ties: the key still breaks a tie in ascending order in both directions, so a run of keys with equal sort values
keeps its sequence, as a fresh build in the new order would have it. A read of one position through the view costs
O(log² n) rather than O(log n), because it has to find the ends of the run that holds the position; a read of all the
keys stays O(n), and an edit after the change allocates what it allocated before plus one small object. A Take or Slice
below the sort reads its window through the view at each edit that moves a key and at each page turn, so there an edit
and a page turn take several times as long as below a sort built in that direction, until the sort builds its set again.
Measured in a new benchmark, SortReverseBenchmarks, on a collection of 100,000 items sorted by an order cell with a
listener on the view, .NET 10: the toggle took 13.3 ms and allocated 6.7 MB before, of which the copy alone was 11.3 ms,
and takes 2.1 µs and 4.2 KB after. On .NET Framework 4.7.2 it took 25.7 ms before and takes 4.0 µs after. The toggle
followed by a read of every key, which is what a bound list does at a reset, took 19.5 ms before and takes 4.5 ms after
on .NET 10, and 34.3 ms before and 11.0 ms after on .NET Framework, so the walk through the runs costs less than the
copy it replaced even for a consumer that reads the whole list.

**An order with more than one level, when every level changes direction.** Measured in the same benchmark on a two-level
order over 100,000 items: the toggle took 84.5 ms and allocated 13.7 MB before and takes 2.3 µs and 4.2 KB after on .NET
10, and took 182.3 ms before and takes 4.0 µs after on .NET Framework 4.7.2.

An update under a sort that reads the state costs less, and costs least when it leaves the sort value alone, as a price
change on a list sorted by name does. The sort stage removed the key and added it again at every such update, which
copied a path through each of its two trees twice. It now adds the key once at its new sort value, and when the comparer
finds that value equal to the one filed, it keeps the set it holds and copies nothing; the reversed view and the window
of Take and Slice keep themselves in the same case. What the stage reports is unchanged. Measured in
PerKeyEditBenchmarks, one edit of one key in 10,000 items with 100 to 10,000 per-key cells listened to: an edit that
does not move the key took 5.2 to 5.7 µs and 7.7 KB before and takes 3.7 to 4.1 µs and 4.8 KB after on .NET 10, and took
14.2 to 14.4 µs and 8.5 KB before and takes 10.3 to 10.6 µs and 5.5 KB after on .NET Framework 4.7.2. An edit that moves
the key allocates 0.8 KB less and is 4 to 8 percent faster on both.

Changed: a view stage, which is what Filter, SortBy, Take, and the other view operations build, is made of two nodes
fewer and allocates about 3.5 KB less, 16 percent of what it allocated. The stage lifted the criteria, the keys above
it, and the store into one cell and read that cell in its snapshot; the snapshot now reads the three cells itself. The
stage also mapped a change from above and a new criteria into one shape each and merged the two; one merge now takes the
two as they are, and that merge is the one-node merge of two types that SodaFlow.Core 6.0.0 adds. What a stage fires is
unchanged. Measured on .NET 10 on a ten-item collection, bytes and time to build inside one transaction: a filter 22,064
to 18,607 bytes and 129 to 113 µs, a sort 23,790 to 20,633 bytes and 140 to 112 µs, a take 23,235 to 20,072 bytes and
115 to 104 µs, and a filter, a sort, and a take chained 54,411 to 43,363 bytes and 251 to 205 µs. The first view on a
collection also pays, once, for the collection's own order of arrival, which is built at the first read of its keys: 8.6
KB and about 35 µs of the figures above.

A cell for one key, from StateCell, IdentityCell, or ItemCell, allocates about 310 bytes less to make, and a request
that finds the cell in the cache now allocates nothing. The builder of each cell runs in the transaction that the cache
opens, where it opened one of its own, and takes its first value through one lazy sample, where it took a sample and a
map on it. A request that found its cell still paid for the closure of a transaction it never opened, about 56 bytes,
because that closure captured the arguments as the method began. The folds and the lazy parts of a view stage now hand
their values to the transaction rather than capture them. Measured in PerKeyCellBenchmarks, a collection and a state
cell for each of its keys, .NET 10: at 1,000 keys 2,124 to 1,809 KB and 2.58 to 2.41 ms, at 10,000 keys 21.3 to 18.1 MB
and 52.0 to 45.0 ms, and through a filter view at 1,000 keys 2,426 to 2,114 KB. On .NET Framework 4.7.2 the 10,000 keys
take 70.8 ms before and 61.7 ms after.

A view stage is two nodes smaller, and a change crosses two fewer nodes on its way through it. The keys that a stage
gives to other code, and the changes that it fires, each came from a filter and a map: two streams, each with its own
node and link. Each is now one node that tests and maps in one step, and the change stream tests a result before it
builds the change, so a result that is dropped builds nothing. The shape cell of a view, built at its first read, and
the shape cell of the collection itself take the same single node. Measured on .NET 10, one run on each side: a filter
view of a ten-item collection 8.8 to 8.1 KB and 35.0 to 31.4 µs to build; through a filter, a sort, and a take chained
on 1,000 items, an edit 7.25 to 6.90 µs and 13.3 to 12.7 KB, an edit that the filter excludes 3.14 to 2.99 µs, and an
add and a remove 23.1 to 20.7 µs and 38.6 to 37.2 KB.

**An order with three levels or more holds each sort value as an object.** Measured with the new SortLevelsBenchmarks,
on an order of three levels of which two are int levels. A sort of the full set of 100,000 keys allocates 23.4 MB where
it allocated 15.6 MB. It takes 153 ms where it took 125 ms on .NET 10, and 263 ms where it took 260 ms on .NET
Framework. A state edit that moves one key did not change, at about 9 microseconds and 10.8 KB on .NET 10. Orders with
one level and with two levels did not change. With two levels also held as objects, the same sort of a two-level order
took 124 ms and 22.7 MB on .NET 10, where the pair takes 88 ms and 14.1 MB, and that is why two levels keep the pair.

**The pair of sort values that an order with two levels holds, at a native AOT publish. The app is the one that the
build of the repository publishes with native AOT, which sorts a collection with one to seven levels.** Measured in the
compiler step of the publish of the app above, with more value types as sort values: 5.3 s with 6, 13.3 s with 12, 35.4
s with 20, 91 s with 30, and 398 s with 50. With no pair, that step takes 3.5 s. The machine code of the app is 0.95 MB
with 6 and 10.9 MB with 50.

Changed: a filter at a new criteria finds the keys that change sides before it edits its key set. Filter and
FilterByIdentity over a criteria cell test each key when the criteria change. The limit of a stage is 1,000 keys, or a
tenth of the keys that it holds. Up to the limit, the stage moves each key that changed sides and reports one operation
for each. Over the limit, it builds its set again and reports a reset. Before, the stage edited its set key by key as it
tested. For each key up to the limit, a change over the limit made a version of an immutable set and of an immutable
dictionary. Then the stage discarded each version and built the set again. The stage also looked up the position of each
key that it tested, where it needed only to know if it held the key. The stage now tests first, and edits after that
only when the count is in the limit. A stage reports what it reported before: the same keys and the same operations,
with the same positions in the same sequence. A reset comes at the same count. New tests hold each of those at the limit
and one key over it, which no test did before.

Measured in a new benchmark, FilterCriteriaBenchmarks, which sends a criteria and then the first criteria again. The
figures are for 10,000 items on .NET 10, with one run on each side. Through Filter, a change that moves a quarter of the
keys took 14.4 ms and 5,505 KB, and takes 10.3 ms and 2,484 KB. Through FilterByIdentity, it took 10.6 ms and takes 7.8
ms, with the same bytes. A change that moves no key took 5.7 ms through Filter and takes 4.5 ms, and through
FilterByIdentity 4.9 ms and 2.5 ms. A change that moves 100 keys took 6.3 ms and takes 5.1 ms, and 4.5 ms and 2.6 ms.
Those two allocate what they did. At 100,000 items the quarter allocates 24.2 MB where it allocated 55.1 MB. On .NET
Framework 4.7.2, at 10,000 items, the quarter allocates 2,496 KB where it allocated 5,529 KB. Through FilterByIdentity
there, it took 28.1 ms and takes 23.7 ms. Through Filter there, 33.4 ms and 31.4 ms are inside the noise of the two
runs. BlotterSendBenchmarks has a search and its clear over about 7,000 orders, through two filters, a sort, and a page.
That took 28.8 ms and 8,819 KB, and takes 22.2 ms and 5,687 KB.

Changed: a filter that builds its set again takes the entries of the stage above, and makes no entry of its own. A
filter keeps the order of the stage above. Thus, each entry that it keeps is the same entry as in the set above, with
the same key and sort value. When no key fails, the set of the filter is the set above. Then a filter that is off costs
one test for each key at a reset. When at most 40 percent of the keys fail, the filter removes them from the set above,
with one builder for each tree. When more keys fail, the filter builds a set of the entries that pass, with no new entry
and no lookup of a sort value. A filter below a slice, or below a sort that reads its set from the end, builds as
before. A comparison of the two forms set the line at 40 percent. It used 7,000 and 100,000 entries, with the failed
keys spread through the order. Up to a third of the keys, the removal cost less time and less memory, and from a half it
cost more. A filter reports what it reported before. New tests check the keys of each form, and check that a filter that
keeps each key holds the set above.

Measured against the change above, on 10,000 items on .NET 10, with one run on each side. The keys that a search drops
are spread through the order. Thus, FilterCriteriaBenchmarks now also has arms that drop each fourth key and each second
key. Through Filter, a change that moves a quarter of the keys took 10.6 ms and 2,484 KB, and takes 4.0 ms and 225 KB. A
change that moves each fourth key took 10.3 ms and 2,484 KB, and takes 5.1 ms and 634 KB. A change that moves each
second key took 8.7 ms and 2,133 KB, and takes 5.1 ms and 698 KB. FilterByIdentity allocates the same bytes. It takes
3.1 ms where it took 8.0, 5.2 ms where it took 8.4, and 5.1 ms where it took 6.9. At 100,000 items, each fourth key
through Filter took 176.6 ms and 24.2 MB, and takes 66.5 ms and 6.0 MB. On .NET Framework 4.7.2 at 10,000 items, each
fourth key through Filter took 26.4 ms and takes 12.5 ms. Its bytes are within 4 KB of those on .NET 10. The changes
that move no key or 100 keys do not build, and allocate what they did. Their times moved by up to a third in each
direction between the two runs, which is the noise of those runs. BlotterSendBenchmarks has a search and its clear over
about 7,000 orders. That took 27.9 ms and 5,687 KB, and takes 11.2 ms and 2,716 KB.

Changed: a sort below a filter keeps its list at a reset from the filter, in a transaction that edited no item. A change
of criteria that moves more keys than the limit of the filter is a reset. Before, the sort below the filter built its
set again from nothing at that reset. No item changed in that transaction, thus each key that stays has its sort value.
The sort now removes the keys that left and adds the keys that came, with one builder for each tree. It does this when
the keys that leave, and two for each key that comes, are at most the number of keys above. Over that count, it builds
as before. A comparison on 7,000 and on 100,000 entries set that count, because a key that comes cost about two keys
that leave. The test for an edited item compares the identity map and the state map before and after the transaction, as
objects. A sort that reads its set from the end edits the set in its first direction, which the view reads. A sort
reports what it reported before. New tests take a sort on the state and a sort on the identity through each kind of
change. A test does the same with a sort that reads its set from the end. One more test edits a score in the transaction
that changes the criteria, where the sort must build.

Measured against the change above, in BlotterSendBenchmarks on .NET 10, with one run on each side. A search and its
clear over about 7,000 orders took 11.2 ms and 2,715 KB, and takes 10.4 ms and 2,123 KB. A run of the two builds in turn
gave 11.3 ms and 10.8 ms in the fastest runs. In KeyedCollectionViewBenchmarks, a change of the threshold moves one key,
which is no reset, and allocates what it did. Its times in the two runs were up to a third apart. The times of the arm
with no view were also that far apart. A run of the two builds in turn gave the same times.

### SodaFlow.Collections.Core 3.1.0

**A per-key cell in a window that moves compares its key with no scope test.** This has no entry in the release notes,
because no released version had the cost: 3.0.0 fired each of these cells and compared nothing. A window that moves
reports a removal and then an insert for each key that stays in it, and the cell of such a key compares the two sides of
the change. That comparison was the one a reset needs, which first asks the scope of each side whether it admits the
key. The two operations already answer that, so the comparison now reads only the parts that the cell projects.

The figures are medians of three rounds in rotated order, from WindowShiftBenchmarks, against main and a placebo build
of main. One operation is an add before the window and its removal, so the window moves twice:

| Keys in the window | Cells | .NET 10 before | .NET 10 after | .NET Framework 4.7.2 before | .NET Framework 4.7.2 after |
| --- | --- | --- | --- | --- | --- |
| 4 | state | 18.9 µs | 18.0 µs | 49.3 µs | 46.7 µs |
| 4 | identity | 18.7 µs | 18.2 µs | 48.6 µs | 46.1 µs |
| 4 | item | 19.1 µs | 18.2 µs | 50.2 µs | 47.7 µs |
| 20 | state | 31.0 µs | 23.8 µs | 79.8 µs | 61.5 µs |
| 20 | identity | 29.9 µs | 24.1 µs | 75.7 µs | 61.8 µs |
| 20 | item | 32.2 µs | 26.6 µs | 81.5 µs | 66.7 µs |
| 200 | state | 230.4 µs | 106.3 µs | 396.2 µs | 206.9 µs |
| 200 | identity | 192.2 µs | 107.1 µs | 358.9 µs | 207.5 µs |
| 200 | item | 239.7 µs | 147.1 µs | 405.0 µs | 262.8 µs |

The placebo was within 2.4 percent of main on these rows. The rounds ran before the comparison checked the result of
each lookup. With that check, three of the rows were timed again on .NET 10, over eight processes for each build: 20
keys with item cells were 18 percent faster than main, and 200 keys with state and item cells were 54 and 43 percent
faster.

An update of each key in the window measures as before. One of those rows on .NET 10, item cells on 20 keys, moves by
several percent from one process to the next, also in a build of main, so compare it over many processes with the builds
interleaved. Over 24 processes for each build, the median was 0.5 percent slower than main, with a 95 percent interval
from 0.7 percent faster to 1.3 percent slower.

**A reset of a view costs less where many per-key cells are on the view.** A reset names no key, so the router of a view
visited each key with a cell, and each cell asked the reset whether its key changed. The figures below are the mean of
two rounds in rotated order of the change against main and a placebo build of main, on .NET 10 and .NET Framework 4.7.2.

A reset that only changes the order now visits no key: its two sides hold the same keys over the same store, so no cell
can change. In ViewReorderRoutingBenchmarks, a new direction of a sort of 10,000 items with 100, 1,000, or 10,000 state
cells takes 1.3 µs on .NET 10, where it took 15 µs, 153 µs, and 1.2 ms, and 3.2 µs on .NET Framework 4.7.2, where it
took 25 µs, 228 µs, and 2.0 ms. With no cell it takes 1.2 µs and 3.0 µs, as before.

A reset that changes the members walks the keys of its two sides when they hold at most half the keys with a cell, and
visits each key with a cell otherwise. A walked key costs more than a visited one: its cell still asks the reset, and
the walk adds a step through the sorted keys and a lookup of the key. A first version walked when the two sides held no
more keys than had a cell, and at equal counts a page turn was 5.8 percent slower on .NET 10. In
ViewResetRoutingBenchmarks, with cells on 1, 2, 4, and 10 times the fifty keys of a page, a page turn takes 26.7 µs,
57.0 µs, 61.0 µs, and 62.1 µs on .NET 10, where it took 26.7 µs, 57.0 µs, 71.1 µs, and 111.2 µs, and 55 µs, 108 µs, 114
µs, and 112 µs on .NET Framework 4.7.2, where it took 55 µs, 108 µs, 133 µs, and 203 µs. A switch of a filter of 10,000
items between two tenths, with cells on 1, 2, 4, and 10 times the thousand keys of a side, is 17.3 percent faster on
.NET 10 and 15.8 percent faster on .NET Framework 4.7.2 at 10 times. At the other three counts it is within 3 percent of
main on .NET 10 and up to 1.9 percent faster on .NET Framework 4.7.2; the placebo moved those counts by up to 3.5
percent. The usual shape, about one cell for each key in view, does not take the walk. A walk allocates two enumerators,
80 to 290 bytes on resets that allocate 39 KB to 905 KB.

The walk reads the scope of each side through a property of the snapshot. An earlier version of the change made the
field of that scope an auto-property, and each read in the snapshot went through it, the scope test of each cell
included. A page turn with one cell for each key of the page was then 5.5 percent slower on .NET 10 in four rounds of
four; with the field back it was 1.0 percent slower, against 1.4 percent for the placebo.

**A read of one position through a reversed sort costs O(log n).** After a change of direction, a sort reads the set it
holds from its end, and a read of one position finds the run of equal sort values that holds the mirrored position. That
search ran two binary searches over the whole set, and each step read one entry at a cost of O(log n), so a read cost
O(log² n). A Take or Slice below the sort reads each position of its window at each edit that moves a key and at each
page turn. The search now reads the two neighbors of the position, and where a neighbor is in the run it finds that end
of the run with one lookup of a probe entry in the sorted set. The probe has the sort value of the run and an arrival
number of long.MinValue or long.MaxValue, and the entry comparer now compares two different arrivals before two keys, so
a probe goes before or after every entry of the run in an order that compares keys too.

The figures are medians of four rounds in rotated order on .NET 10, from SortReversedWindowBenchmarks, of three builds
of main 1be78588: main, the change, and the neighbors followed by main's two binary searches. With a Slice of fifty
below a sort of 10,000 items and scores from a range of a million, where most runs hold one item, a page turn takes 9.8
µs where it took 68.0 µs, and an edit 20.2 µs where it took 101.3 µs. At 160,000 items they take 17.2 µs and 34.0 µs
where they took 172.1 µs and 175.4 µs. With scores from a range of ten, where each run holds a tenth of the items, a
page turn takes 17.5 µs where it took 66.0 µs at 10,000 items and 27.9 µs where it took 155.2 µs at 160,000, and an edit
35.8 µs and 50.2 µs where it took 92.5 µs and 156.2 µs. An edit with the sort alone is 28 to 50 percent faster. Every
round of every reversed case was faster than main. In the direction of the build, where only the comparer change can
act, the medians were 0.9 to 3.9 percent faster than main and -3.5 to +0.6 percent against the neighbors build, which
does not change the comparer and so is a placebo there. A read inside a run longer than one allocates the two probes: a
page turn with scores from a range of ten allocates 5.18 KB where it allocated 2.06 KB.

Two forms of the search were timed first and left out, because each was slower than main where sort values repeat. The
neighbors followed by main's binary searches was 2.7 to 6.5 percent slower than main on the page turns and edits with a
page with scores from a range of ten. A search outward from the neighbors at distances that double, with a binary search
in the last step, read more entries than main's searches in a run of thousands: in three rounds it was 29 to 50 percent
slower than main on those cases.

### SodaFlow.Collections.Core 3.2.0

A new offset or limit of a `Slice` or a `Take` that keeps most keys of the window reports the keys that enter and
leave, and a larger change reports a reset. The figures are from a scratch harness on .NET 10 on Linux: 20,000 items,
`SortByKey().Slice(offsetCell, Cell.Constant(W))`, and a scroll by k keys and back at each step. Each figure is the
median of interleaved runs of separate processes, with a control copy of the branch before the change and a placebo
build of that copy with one unused method, and each interval is a 95% bootstrap interval over the runs.

The time of a scroll as operations divided by its time as a reset, from a build with no limit (8 runs). The time of
the reset is in brackets:

| Window | Below the slice | k = 1 | k = W/50 | k = W/10 | k = W/4 | k = W/2 |
| --- | --- | --- | --- | --- | --- | --- |
| 50 | a list that applies the operations | 0.81 (3.6 µs) | — | 0.93 (2.9 µs) | 1.20 (2.9 µs) | 1.70 (2.9 µs) |
| 50 | a filter | 0.23 (30.4 µs) | — | 0.31 (30.6 µs) | 0.54 (30.4 µs) | 1.06 (29.8 µs) |
| 50 | a fold | 0.08 (67.4 µs) | — | 0.12 (70.3 µs) | 0.23 (74.0 µs) | 0.48 (76.7 µs) |
| 50 | a state cell on each key | 0.24 (20.2 µs) | — | 0.37 (25.4 µs) | 0.52 (36.7 µs) | 0.74 (55.3 µs) |
| 500 | a list that applies the operations | 0.17 (19.9 µs) | 0.17 (20.4 µs) | 0.47 (20.8 µs) | 1.20 (20.8 µs) | 2.25 (21.3 µs) |
| 500 | a filter | 0.02 (336 µs) | 0.05 (342 µs) | 0.25 (345 µs) | 0.61 (349 µs) | 1.21 (341 µs) |
| 500 | a fold | 0.01 (692 µs) | 0.02 (680 µs) | 0.10 (697 µs) | 0.24 (737 µs) | 0.46 (792 µs) |
| 500 | a state cell on each key | 0.02 (216 µs) | 0.07 (227 µs) | 0.29 (293 µs) | 0.50 (443 µs) | 0.77 (619 µs) |
| 5,000 | a list that applies the operations | 0.01 (261 µs) | 0.14 (259 µs) | 0.67 (262 µs) | 1.54 (267 µs) | 2.67 (270 µs) |
| 5,000 | a filter | 0.00 (3.7 ms) | 0.05 (3.9 ms) | 0.26 (3.9 ms) | 1.57 (3.8 ms) | 1.47 (3.8 ms) |
| 5,000 | a fold | 0.00 (7.7 ms) | 0.02 (7.9 ms) | 0.09 (8.0 ms) | 0.23 (8.2 ms) | 0.46 (8.7 ms) |
| 5,000 | a state cell on each key | 0.00 (4.1 ms) | 0.03 (5.3 ms) | 0.18 (5.6 ms) | 0.43 (6.8 ms) | 0.67 (11.9 ms) |

At a window of 50, k = W/50 is k = 1, and the k = W/10 column is k = 5. A list that applies the operations stops
gaining at about a fifth of the window, because it moves its rows for each operation. A filter stops gaining at a
quarter of the window, and at 5,000 keys it stops at 1,000 moved keys, because a change over the limit of operations
of the filter builds it again. Thus, `GetMaxNumberOfMovedKeys` allows a quarter of the larger window, at most
`GetMaxNumberOfOperations` of it, and two keys for any window: a scroll of up to W/8, or 500 keys at a window of 5,000.

The operations of a scroll with no change from above come at the first read of `Operations`. Thus, a reader of
`KeysCell`, or a listener that does not read `Operations`, does not pay for them. With the limit, the final build
against the control copy, at a scroll of one key and at the limit (8 runs):

| Window | Below the slice | k = 1 | k at the limit |
| --- | --- | --- | --- |
| 50 | a list that applies the operations | 0.805 [0.705–0.881] | 0.947 [0.928–1.013] |
| 500 | a list that applies the operations | 0.165 [0.143–0.169] | 0.450 [0.441–0.462] |
| 500 | a filter | 0.025 [0.024–0.026] | 0.308 [0.299–0.321] |
| 500 | a fold | 0.008 [0.008–0.008] | 0.129 [0.123–0.134] |
| 500 | a state cell on each key | 0.022 [0.020–0.025] | 0.342 [0.325–0.361] |
| 5,000 | a list that applies the operations | 0.014 [0.012–0.015] | 0.655 [0.632–0.666] |
| 5,000 | a listener of `KeysCell` that reads each key | 0.979 [0.949–1.028] | 0.984 [0.955–1.021] |

Each reader that does not read the operations, a page turn, and an edit in the window with a filter or a fold below
it, in 48 runs. A third build, the final one with a limit of zero, does what the control does at each new bound, and
the bounds arithmetic before it:

| Window | Step | Final ÷ control | Limit of zero ÷ control | Placebo ÷ control |
| --- | --- | --- | --- | --- |
| 50 | a scroll by 6, nothing below | 1.017 [0.994–1.080] | 1.004 [0.979–1.036] | 0.986 [0.963–1.011] |
| 50 | a scroll by 6, a reader of the count | 1.012 [0.982–1.047] | 1.004 [0.979–1.031] | 0.993 [0.968–1.013] |
| 50 | a page turn, nothing below | 1.035 [0.882–1.151] | 1.017 [0.891–1.155] | 1.048 [0.862–1.151] |
| 50 | a page turn, a list | 1.037 [0.988–1.146] | 1.004 [0.971–1.065] | 1.011 [0.959–1.097] |
| 50 | an edit, a filter below | 1.061 [0.992–1.185] | 1.028 [0.981–1.062] | 0.972 [0.938–1.018] |
| 50 | an edit, a fold below | 1.004 [0.955–1.048] | 0.982 [0.941–1.012] | 0.973 [0.933–1.002] |
| 500 | a scroll by 62, nothing below | 1.028 [1.008–1.055] | 1.020 [1.003–1.036] | 1.019 [0.996–1.029] |
| 500 | a scroll by 62, a reader of the count | 1.003 [0.979–1.022] | 0.999 [0.979–1.022] | 0.988 [0.967–1.012] |
| 500 | a page turn, nothing below | 1.011 [0.900–1.113] | 1.017 [0.954–1.117] | 1.005 [0.869–1.107] |
| 500 | a page turn, a list | 1.002 [0.982–1.020] | 0.994 [0.972–1.020] | 0.994 [0.972–1.013] |
| 500 | an edit, a filter below | 0.971 [0.819–1.110] | 0.933 [0.805–1.030] | 0.956 [0.802–1.080] |
| 500 | an edit, a fold below | 0.967 [0.936–1.009] | 1.012 [0.957–1.108] | 0.978 [0.935–1.012] |

Each interval includes 1.0 but one: a scroll by 62 of 500 with nothing below, at 1.028. The build with a limit of zero
does the same work there as the control, and gives 1.020 on that row, thus the operations of the scroll cost less
than one percent of that step.

The change makes those operations from its two windows, and holds no list until the first read. Thus, a scroll that
nothing reads as operations allocates what the reset did: an exact count over 200,000 steps with nothing below gives
2,112 bytes for each scroll and each page turn, at 50, 500, and 5,000 keys, in the two builds. The same count below a
filter at 500 and 5,000 keys gives 39,704 and 363,704 bytes for each page turn in the two builds. `StageOutcome` is now
a struct, thus each step of each stage allocates 40 bytes less.
