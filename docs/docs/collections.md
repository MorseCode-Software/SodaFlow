---
title: Reactive collections
---

# Reactive collections

`ReactiveCollection` is for a large keyed collection where only a small part of it is being
watched at any moment: a hundred thousand accounts behind a list showing twenty rows.

## The problem it solves

Two obvious shapes both scale with the collection rather than with the screen.

- **A cell holding a dictionary.** `Cell<IReadOnlyDictionary<K, V>>` fires on every edit, so
  every observer wakes for every change, whether or not the change concerns it.
- **A cell per field per item.** That fans out correctly, but it builds graph nodes for every
  item whether or not anything reads them, and you cannot feed those cells from a stream —
  `Send` throws inside a transaction, so this shape only works when every value arrives whole
  from outside the graph.

A reactive collection is neither. One cell holds the whole snapshot, one stream carries resolved
changes, and each collection keeps an index from key to the cells that watch that key. A change
looks up only the keys it names, so a watched item that the change does not touch costs nothing,
and nothing is built for the items nobody is looking at.

That property is measured rather than asserted. One edit of one key in a collection of ten
thousand items takes 1.6 to 1.8 µs on .NET 10, whether a hundred, a thousand, or ten thousand rows
are bound. [Measuring it](#measuring-it) compares the collection with the shapes people reach for
instead.

It lives in a separate package; see [Which package do I install?](packages.md).

```bash
dotnet add package SodaFlow.Collections
```

## At a glance

```csharp
// A collection of accounts, edited by a stream of deposits.
ReactiveCollection<Guid, AccountId, AccountState> accounts = ReactiveCollection.Create(
    initialAccounts,
    CollectionEdit<Guid, AccountId, AccountState>.FromUpdates(deposits));

// A view: the unfrozen accounts, richest first, top twenty.
ReactiveCollection<Guid, AccountId, AccountState> topTwenty = accounts
    .Filter(static (_, state) => !state.IsFrozen)
    .SortByDescending(static (_, state) => state.Balance)
    .Take(20);

// One row's balance. A deposit into a different account does not wake this.
Cell<Maybe<AccountState>> oneAccount = topTwenty.StateCell(someKey);
```

The rest of this page is the detail behind those three steps: how a collection is created, how
an item is observed, how views chain, and what each of those costs.

## Everything that can change it is declared at construction

There is no `Send`, no sink, no method that mutates a live collection. `Create` takes the
initial contents and every stream that will ever edit it, so what the collection can do is
fully defined before it exists and readable in one place.

```csharp
using SodaFlow;
using SodaFlow.Collections;

// Domain streams, however they are produced.
Stream<Item<AccountId, AccountState>> opened = ...;
Stream<Guid> closed = ...;
Stream<(Guid Key, Func<AccountState, AccountState> Transform)> deposits = ...;

ReactiveCollection<Guid, AccountId, AccountState> accounts =
    ReactiveCollection<Guid, AccountId, AccountState>.Create(
        static id => id.Value,
        initialAccounts,
        CollectionEdit<Guid, AccountId, AccountState>.FromAdds(opened),
        CollectionEdit<Guid, AccountId, AccountState>.FromRemoves(closed),
        CollectionEdit<Guid, AccountId, AccountState>.FromUpdates(deposits));
```

When the identity already carries its key, implement `IIdentity<TKey>` and the selector goes
away — `ReactiveCollection.Create` on the non-generic companion takes the key from the identity
itself:

```csharp
public sealed record AccountId(Guid Value, string Number) : IIdentity<Guid>
{
    public Guid Key => this.Value;
}

ReactiveCollection<Guid, AccountId, AccountState> accounts =
    ReactiveCollection.Create(
        initialAccounts,
        CollectionEdit<Guid, AccountId, AccountState>.FromAdds(opened));
```

`TKey` is inferred from the edit streams rather than from the interface, because C# type
inference does not read constraints — so a collection created with no edit streams at all has to
name its three type arguments, or use the selector overloads. F# has `createByIdentity` and
`createByIdentityWith` for the same thing; the second takes a key comparer first, as `createWith`
does beside `create`. Neither is required: the selector overloads stay the way to do this when the
identity cannot or should not implement an interface.

Both forms also take the initial contents as a `Cell<IEnumerable<Item<TIdentity, TState>>>`
instead of a sequence, with or without a comparer. The transaction that builds the collection
samples the cell at its close, so a collection can be seeded from another part of the graph
without a `Sample` at the call site. F# names those variants with its usual `C` suffix: `createC`,
`createWithC`, `createByIdentityC`, and `createByIdentityWithC`.

Sinks still belong at the edge of the program — that is how UI events and I/O enter the graph
at all — but they are the caller's, created at the boundary and passed in here as streams. If
an edit stream depends on something derived from the collection, close the circle with
`Stream.Loop` at the call site. See [Feedback loops](loops.md).

## An item is two halves

`Item<TIdentity, TState>` splits an item into an immutable `Identity` and a mutable `State`, and
the key is derived from the identity alone. Nothing in the update path can reach the identity
— an update carries `Func<TState, TState>` — so key stability is structural rather than
checked at run time. Re-keying is therefore a remove plus an add, which is a structural edit,
which is where you wanted it.

## Observing

| You want | You read | It fires |
| --- | --- | --- |
| One item's state | `StateCell(key)` | When that key changes, in the collection you asked |
| One item's identity | `IdentityCell(key)` | Only when that key enters or leaves the collection you asked |
| One item, both parts | `ItemCell(key)` | Same as `StateCell` — an item carries the state |
| What this collection holds | `SnapshotCell` | On every change |
| Count or key changes | `ShapeCell` | Only on structural change |
| A view's keys, in order | `KeysCell` | When that view's membership or order changes |
| How those keys changed | `KeyChangesStream` | Same, as positional operations |
| How the items changed | `ItemChangesStream` | On every change, as keyed deltas |

`SnapshotCell` answers for whatever you ask. On the root it is the store; on a filtered view it
holds that view's items and nothing else — `Count` counts the view, `ContainsKey` answers for the
view, and a key the filter excluded is simply not there. A view is not a window onto a collection
you can see past; it *is* a collection, the way a `Where` is an `IEnumerable` and not a handle on
the sequence behind it. There is no `Root` to reach through, because there is nothing a view should
need it for.

Each stage pays for that with one graph node and one small object per change. The items
themselves are never copied.

The last two rows are a pair, and picking the wrong one is the easy mistake:

| | `KeyChangesStream` | `ItemChangesStream` |
| --- | --- | --- |
| Carries | positions, no states | states, no positions |
| Says | which key entered, left or moved, and to where | which keys were added, removed or altered, and what they hold now |
| Scope | this view's keys | this collection's items |
| Lives on | every collection | every collection |
| Bind it to | a list, which has to know where a row went | a total, an average, a count — anything that follows values rather than order |

Neither is the other rearranged. An item whose state changed without moving arrives on
`KeyChangesStream` as an update carrying an index and nothing else; what the new state *is* has to
be read from the snapshot. A list can ignore an update, because the row's own `StateCell` already
reports the value.

`ItemChangesStream` answers for whichever collection you ask, the same way everything else here
does. On a filtered view it reports that view's items: an edit to something the filter excludes is
not a change to the view, a key scoring into the view reads as an item arriving, and a key scoring
out reads as one leaving — even though the store still holds it. So a total over a filtered view
folds the view's own stream, and there is no way to reach past it to a broader one.

`StateCell` is the one that matters for a bound row. It returns `Cell<Maybe<TState>>` in C#
and `Cell<'TState option>` in F#, and takes the new value straight off the change event rather
than sampling `SnapshotCell` — a cell sampled *during* a transaction still holds its
pre-transaction value, which is exactly wrong here.

A change reaches only the cells of the keys it names, so an edit of one row costs the same
whether a hundred rows are bound or ten thousand.

The key need not exist yet. A removal fires no value and a later add under the same key fires
one again, so a view bound to a key can outlive its item and can be built before it. Feed it
straight into `IOneWayBindableValue<T>` for the bound row; see [Data binding](bindable.md).

`StateCell` caches weakly per key, so N observers of one key share a node and the node goes
away when the last observer does.

## Views

A collection is two separable things: an item store, and a sequence of keys into it. The root
owns the store; a view differs only in which keys it holds and in what order. So both are
`ReactiveCollection<TKey, TIdentity, TState>`, and `Filter` and `SortBy` take one and return one, the
way `Where` takes and returns an `IEnumerable`.

```csharp
ReactiveCollection<Guid, AccountId, AccountState> topTen = accounts
    .SortByDescending(static (_, state) => state.Balance)
    .Filter(static (_, state) => !state.IsFrozen)
    .Take(10);
```

| Operation | Overloads |
| --- | --- |
| `Filter` | A predicate, a `Cell<Func<TIdentity, TState, bool>>`, or a criteria cell plus a predicate |
| `SortBy` / `SortByDescending` | A selector, a selector with a comparer for the sort value, a selector with both comparers, a `KeyOrder<…>`, or a `Cell<KeyOrder<…>>` — see below |
| `SortByIdentity` / `SortByIdentityDescending` | The same, over the identity alone — see below |
| `FilterByIdentity` | A predicate over the identity alone — see below |
| `SortByKey` / `SortByKeyDescending` | Key order, over any stage, or a key comparer with a direction |
| `SortByArrival` | The order items arrived in — the root's own order — over any stage |
| `Take` | A count, or a `Cell<int>` |
| `Slice` | An offset and a count, or a `Cell<int>` for each — see below |
| `Map` | One object per key, in order — see below |

`StateCell` answers for the collection you ask. On a filtered view it has no value for a key the
filter excluded, and gains one the moment that key scores into the view. Observers of one key
through one view share a cell; two views are two cells, because they are two answers.

Observing through a view costs nothing over observing the collection directly: at twenty
observers and ten thousand items, 14.1 microseconds through a view against 14.2 without one. An
edit of many keys in one transaction costs close to the same through a view as on the
collection.

`ItemCell` gives both parts as one `Maybe<Item<TIdentity, TState>>`. Reach for it when a value
needs the identity *and* the state — a label built from an account number and its balance, say.
Lifting `IdentityCell` and `StateCell` together does the same job, but hands you two optionals and
so four combinations, two of which the store cannot produce: there is never an identity without a
state or a state without an identity. `ItemCell` removes those two dead branches, and costs one
cell rather than two plus a lift.

Two items are equal when their identities are equal and their states are equal, each compared with
the default equality comparer of its type. So `ItemCell(key).Calm()` skips an edit that leaves the
item equal, as `StateCell(key).Calm()` does, and an assertion that compares two items compares their
parts. `Calm` pays for that comparison on each edit of the key; the cell without it does not
compare.

`ItemCell` is not the default for a row. Because an item carries the state, `ItemCell` fires on
every state edit — so anything derived from it recomputes then, including the parts that only depend
on the identity. When one binding reads the identity and another reads the state, take the two
cells: that is what lets the identity side sleep, which is the whole point of the paragraph below.

`IdentityCell` answers the same way and moves even less: an identity cannot change while its key
stays put, so only the key entering or leaving reaches it — on a view, that includes a criteria
deciding differently about an item the store never touched. A state edit never wakes one, which is
what makes it near-free to hold for the life of a row, and holding twenty of them through a state
edit measures the same as holding none. It is cached per key per view, as the state cell is.

Membership questions belong to `KeysCell`.

The root keeps its items in the order they arrived: the initial items in the order they were
enumerated, then additions at the end, in the order each edit lists them. Edits from several
streams in one transaction count in the order the streams were given to `Create`. An update
never moves anything, and a key removed and added back — even within one edit, which is how an
item is replaced — is a new arrival. Keys are never compared, so `TKey` needs no order of its
own. `SortByKey` is there when key order is what you want, and `SortByArrival`, or
`KeyOrder.ByArrival()` in a cell, takes a sorted view back to arrival order: the third state of
a column header that cycles ascending, descending and off.

Ordering the root is still lazy — a collection nobody lists never builds its ordered key set —
and the keyed, unordered deltas remain available as `ItemChangesStream`.

A sort by a value compares two keys only when you give it a key comparer. Without one, items with
equal sort values stay in the order they arrived, in both directions, the way a stable sort leaves
them. So `TKey` needs no order of its own for `SortBy` either, and a key removed and added back
goes after the others it ties with. Pass a `keyComparer` when ties should fall in key order
instead. `SortByKey` with no comparer is the one call that needs the key type to have an order: for
a key type that has none it throws at the call, and the message names the type.

A sort that is given no comparer uses the default comparer of the type, with one exception: a
`string` is compared by ordinal, `StringComparer.Ordinal`, whether it is the sort value or the key
of a `SortByKey`.
The default comparer of `string` reads the culture of the current thread on every call. A sorted
view keeps its keys in a tree, so a view built on one thread and edited from a thread with another
culture would be searched in an order it was not filed in. For the order of a culture, make one
comparer, keep it, and pass it:

```csharp
private static readonly StringComparer HolderOrder =
    StringComparer.Create(culture: CultureInfo.GetCultureInfo("sv-SE"), ignoreCase: true);

ReactiveCollection<Guid, AccountId, AccountState> byHolder = accounts.SortBy(
    selector: static (identity, _) => identity.Holder,
    sortComparer: HolderOrder,
    keyComparer: Comparer<Guid>.Default,
    isDescending: false);
```

Keep the comparer in a field, because two orders are the same order only when they hold the same
comparer instances, and a view that is handed a different order sorts again. A sort value that
contains a string, such as a tuple or a record, is compared by its own `IComparable`, which does
read the culture: give that order a comparer too.

To change what a view sorts by — as clickable column headers need — hold the order in a cell
and pass it to `SortBy`. A `KeyOrder<TKey, TIdentity, TState>` carries its own sort value type
inside itself, so one cell holds orders that sort by an `int` and by a `string` alike, while the
sort key stays a real generic parameter down to the comparer and its sort values are not boxed.
Build them with the factories on `KeyOrder` itself, which mirror the sort methods one for one:

```csharp
// An alias sees no other using directive, so each type in it is written with its namespace.
// In your own file, AccountId and AccountState need theirs too.
using Orders = SodaFlow.Collections.KeyOrder<System.Guid, AccountId, AccountState>;

CellSink<KeyOrder<Guid, AccountId, AccountState>> order =
    Cell.CreateSink(Orders.ByDescending(static (_, state) => state.Balance));

ReactiveCollection<Guid, AccountId, AccountState> page = accounts.SortBy(order).Slice(0, 20);

order.Send(Orders.By(static (identity, _) => identity.Holder));
```

In F# the orders come from `orderBy`, `orderByIdentity`, `orderByKey`, `orderByArrival` and their siblings, further
levels from `thenBy` and its siblings, and the stage from `sortByOrderC` for a cell or `sortByOrder`
for an order that does not change.

A new order is a criteria change like any other: it rebuilds that stage and reports `IsReset`, at
the cost the table below gives for a sort's rebuild. Three cases are cheaper than that:

- **An order equivalent to the one already held** is no change at all, and reports nothing.
- **The same order reversed** reads the set the stage already holds from its end, through a view
  that costs nothing to make, rather than filing or sorting any key again. An order with more than
  one level counts as reversed when every level changes direction; flipping one level of several is
  a new order. It still reports `IsReset`.
- **A reorder with nothing else in the transaction** lets the stages *below* do less than
  rebuild. A filter already holds the right members, because its predicate reads nothing that
  changed, so it files them under the new order without walking the stage above or testing a
  single item. A sort below keeps its list outright, because neither its members nor its own
  order moved. Both still report `IsReset` and pass on that it was only a reorder, so the same
  holds a stage further down.

A slice is where that stops. Reordering what is above a window changes which keys fall inside
it, so the slice rebuilds and the stages under it rebuild too. An edit or another criteria change
landing in the same transaction makes it an ordinary reset, all the way down.

None of that has to be communicated downward. A filter files under its upstream's own order,
whatever that order has become, so a stage below re-files under the new one without being told
anything about it.

A sort above a filter is still not as cheap to reorder as a filter above a sort: the sort files
every key in the collection under the new order, where below a filter it files only the ones the
filter kept. At 100,000 items with a filter keeping 5%, reversing the order took 30 ms sorted
first and under 1 ms filtered first.

A change of order is always a reset, never a sequence of moves, however few keys it would move.
`ViewMove` is kept for one thing: a key whose value changed, under an order that reads that
value. A move therefore carries a new value as an update does, and the row's `StateCell` fires on
one.

An order can have more than one level. `ThenBy`, `ThenByDescending`, `ThenByIdentity` and
`ThenByIdentityDescending` return the order refined by another level, which decides only between
keys the order ranks equal — a holder's name under a balance. What comes back is one order like
any other, so a fixed one goes straight to `SortBy` and a changing one goes in the same cell:

```csharp
// An alias sees no other using directive, so each type in it is written with its namespace.
// In your own file, AccountId and AccountState need theirs too.
using Orders = SodaFlow.Collections.KeyOrder<System.Guid, AccountId, AccountState>;

ReactiveCollection<Guid, AccountId, AccountState> page = accounts
    .SortBy(Orders.ByDescending(static (_, state) => state.Balance)
        .ThenBy(static (identity, _) => identity.Holder))
    .Slice(0, 20);
```

Each level runs in its own direction and compares with its own comparer. An order with one level
or two keeps each sort value in its own type, so nothing is boxed. From the third level on, the
order holds each sort value as an object: a level whose value is a value type boxes it once for
each key the order files, and a comparison still allocates nothing. That keeps the type of an order
from growing with every level, which matters under native AOT, where the compiler builds every
generic type ahead of time and gives up past a fixed depth.

The two typed levels have a cost of their own under native AOT, and only there. The compiler can't
tell which level will meet which at run time, so it builds a pair for every combination: each sort
value type the app uses for a level, with each one it gives to `ThenBy`. All reference types share
one form. Every value type counts separately, and that includes each enum and each nullable type.
The size of the app therefore grows with the square of the number of value types the app sorts by,
and the compiler's time grows a little faster than that. Measured on the app this repository
publishes for its native AOT check, with sort value types added to it, the compiler took about 5
seconds with 6 value types, 13 with 12, 35 with 20, and more than 6 minutes with 50. Everything but
the pairs is about 3.5 seconds of that. An app that sorts by many enums can have each selector
return the enum as an `int`, which makes all of those levels one type. A third level and beyond
adds nothing here, because those levels are held as objects, and an app on the JIT pays none of it.

The last tie is still broken the way the first level says: by arrival when it was given no key
comparer, or ascending by key with the comparer it was given. And an
order is over the identity alone only if every level is: one level that reads the state is enough
for a state edit to re-file a key.

## Costs worth knowing

- **Changing a criteria** costs a pass over the stage's upstream however it is applied, because
  every key has to be tested against the new criteria. A *predicate* is the expensive end: the
  filter re-tests every upstream key and files the ones that moved, reporting them as inserts and
  removes rather than as `IsReset`, so the stages below adjust rather than rebuild. Move enough
  keys and a rebuild is worth more than listing them, and then it rebuilds and reports a reset
  like any other stage. A rebuild files every surviving key into a fresh ordered set; at ten
  thousand items that measured about sixteen times the cost of re-deriving the same view with
  LINQ. So debounce keystroke-driven predicates upstream, and do not drive a filter from
  something that changes every frame. A **slice's offset** is the cheap end by a wide margin: an
  offset cannot reorder anything, so the rebuild is one lazy window over an ordering that did not
  move. See [Paging](#paging-and-why-there-is-no-skip).
- `Take` diffs its old and new windows rather than translating operations: O(limit) per
  transaction, and a reorder inside the window reports as removes and inserts from the first
  differing position rather than as moves. For a top-n that is the cheap direction to be wrong
  in.
- `Filter` after `Take` filters the window, so it yields at most `limit` items. That is what
  the chain says; write `Filter` before `Take` if you meant the other thing.

### Binding a list

`Map` is what turns a view into something a list binds to: one object per key, in the view's order,
kept so that the same key gives back the same object.

```csharp
MappedItems<IAccountRowViewModel> rows = page.Map(
    key => new AccountRowViewModel(
        bindableFactory.CreateOneWay(page.IdentityCell(key).Map(...)),
        bindableFactory.CreateOneWay(page.StateCell(key).Map(...))),
    onEvicted: static row => row.Dispose());
```

Build each row's bindings from `StateCell` and `IdentityCell` *inside* the projection and every row
follows its own item — so an edit to one account moves that row and leaves the list, and the other
rows, alone. Bind to `rows.Items`; put `rows` itself in whatever the caller disposes, the way
`MapAsync`'s status is handled.

It is the end of a chain rather than a stage of one. What comes back is objects, and an object has
no identity and no state for a later `Filter` or `SortBy` to work on.

What it keeps is bounded, or a projection over a hundred thousand items would hold an object for
every key ever shown. **The bound counts keys that have left**: everything currently in the view is
kept whatever it says, so a bound smaller than the view cannot evict rows it is about to be asked
for again. Departed keys go oldest first — oldest meaning longest since departure — which makes
paging back and forth over the same rows free.

`onEvicted` runs after the transaction that evicted the row, when `Items` no longer holds the row
and no transaction is open. It can therefore send, and each send is a transaction of its own. A
transaction that fails evicts no row that `Items` still shows. If `onEvicted` throws, the edit that
evicted the row stands and the rows after it are still released; the exception comes out of the
call that made the edit. A dispose is the same: every row is released after the transaction of the
dispose, and the exception comes out of `Dispose`.

`onEvicted` is where anything a row owns gets released, and disposing the `MappedItems` releases
everything still held, including the rows that never left and so were never evicted. A projection
that builds bindables needs both halves of that or it leaks the ones still on screen. After the
dispose, the projection never runs again and `Items` goes empty in the same transaction, so a list
that is still bound to it, such as a view that outlives its view model, shows nothing that was
released. A dispose from inside a callback, such as a listener or the `onEvicted` of another
projection, empties `Items` in the transaction just after, because SodaFlow does not let a callback
send into the transaction it runs in. That transaction runs before the lock is let go, so no other
thread sees the released rows. Work that the first transaction posted before the dispose, such as
the refresh of a binding, runs first and does see them. A dispose whose transaction fails also
empties `Items` after the failure, and there a transaction on another thread can come first.

F# has `map`, `mapRetaining`, which takes the bound, and `mapWith`, which takes the bound and the
eviction callback.

### Events from the rows

A row often owns a stream of its own, such as the deposits a row's buttons send, and the screen
wants one stream of all of them. `MergeStreams` gives it:

```csharp
Stream<Deposit> deposits = rows.MergeStreams(static row => row.DepositsStream);
```

It gives what the switch of a merge gives,
`rows.Items.Map(items => items.Select(row => row.DepositsStream).OrElse()).SwitchS()`, at a lower
cost. That switch builds a new merge for each new list, one link per row, and drops every link of
the old one, so a page of a thousand rows pays a thousand links when one row comes or one row moves.
`MergeStreams` keeps the link of each stream that stays, gives it its new position, and links only
the streams that came. The timing is the switch's: a new list takes effect when its transaction
commits, so a row that leaves still gives its firing of that transaction and a row that arrives
gives none. When two rows fire in one transaction, the row earlier in the list wins, as with
`OrElse`. The selector runs for each row of each new list, inside that transaction, so give it the
stream the row already holds rather than building one there. It also runs for each row each time
the merge links again after it had no listener, and a throw there comes out of the `Listen` call.

Measured on .NET 10: a page of rows sorted by score, each row with a stream sink of its own. The
figures are the bytes allocated per operation beyond what a listener of the list of rows alone
allocates:

| Rows | Build and first listen, merge / switch | One row leaves or comes, merge / switch | One row moves, merge / switch |
| ---: | -------------------------------------: | --------------------------------------: | ----------------------------: |
|   10 |                        3.4 KB / 4.4 KB |                      116 bytes / 4.0 KB |      about 120 bytes / 4.2 KB |
|  100 |                      31.4 KB / 30.8 KB |                        0.8 KB / 38.5 KB |     about 120 bytes / 39.0 KB |
| 1000 |                        308 KB / 277 KB |                         8.0 KB / 294 KB |      about 120 bytes / 294 KB |

A move costs the merge about 120 bytes at each size. That is less than the listener of the list
itself allocates for the change, so the table gives the merge's own figure there. These are the
steady figures. The first change of the list after the build costs more, because the collections of
the merge grow to their size: 384 bytes, 3.0 KB, and 24.6 KB for a row that leaves, and 192 bytes,
2.1 KB, and 16.5 KB for a row that moves, at ten, a hundred, and a thousand rows. That is about
three times the steady figure at a thousand rows.

What is left of the cost of a row that leaves or comes is one array of the roots of the rows'
streams, which keep the merge's listeners alive. The merge builds that array again when a root comes
or goes. Rows whose streams come from one shared root share it, and the array then does not change.

Right after the build, a live merge holds about 85 bytes a row more than the switch does, for the
table that keeps each link and its position. After one row has left and come back, the switch holds
about 240 bytes a row more than the merge.

F# has `mergeStreams`.

### Paging, and why there is no `Skip`

`Slice(offset, limit)` is the window `Take` is a special case of — a take being a slice whose
offset is zero, which is literally how it is built. With a `Cell<int>` for the offset, turning
the page is one send:

```csharp
CellSink<int> pageNumber = Cell.CreateSink(0);

ReactiveCollection<Guid, AccountId, AccountState> rows = accounts
    .SortByDescending(static (_, state) => state.Balance)
    .Slice(pageNumber.Map(static p => p * 20), Cell.Constant(20));

pageNumber.Send(1);
```

A negative offset or count on the constant overloads throws `ArgumentOutOfRangeException` when the
view is built. It is almost always an arithmetic slip in the caller, and clamping it silently hid
that. The `Cell<int>` overloads clamp a negative value to zero instead, because a throw there would
fail whichever transaction moved the cell. An offset past the end gives an empty page on both.

There is no `Skip`, and the omission is deliberate rather than an oversight. This stage keeps
its window current by diffing the old one against the new one rather than by translating the
operations it is handed, which is what holds it to O(limit) per transaction and what makes a
reorder inside the window report as removes and inserts rather than as moves. A skip has no
limit, so the same strategy would materialize the whole remainder of the collection twice on
every edit.

Translating operations instead would bound that — an insert above the window pushes exactly one
key into it, a remove above it pops exactly one out — so a `Skip` is implementable, and if you
want one the argument to make is that it composes. What it cannot do is stop being a view whose
size follows the collection, which is the one property this design exists to avoid. Paging wants
both ends of the window anyway, and that is `Slice`.

### What turning a page costs

Turning a page is a criteria change, and a criteria change is where a chain has the least to
work with. This one is the cheapest of them, measured against re-deriving the same page from a
cell with `OrderByDescending`, `Skip`, and `Take`, on .NET 10:

| Items | Re-derived | Chained | Chained allocates |
| --- | --- | --- | --- |
| 1,000 | 66.7 µs, 17.6 KB | 2.62 µs, 3.2 KB | 5.6× less |
| 10,000 | 713 µs, 158 KB | 2.65 µs, 3.2 KB | 50× less |
| 100,000 | 10,737 µs, 1,564 KB | 2.67 µs, 3.2 KB | 495× less |

The chained column is flat — 2.62 microseconds to 2.67 for a hundred times the items — and the
allocation does not move at all. That is not an optimization, it is the shape of the operation:
an offset cannot reorder anything, so the rebuild constructs one lazy window over the ordering
the sort above it already holds and touches nothing else. Re-deriving has to sort the collection
again to discover what is on the page.

It is worth being precise about why this differs so completely from the threshold change above.
Both are criteria changes, and what separates them is what each stage has to do to answer one. A
filter has to test every upstream key against the new predicate and file the ones that moved; a
slice has nothing to test and nothing to file, because an offset cannot reorder anything — its
rebuild constructs one lazy window and stops. The cost of a criteria change is a property of the
stage, not of criteria changes.

A page turn is also cheaper than an *edit* through the same chain, which is not a contradiction:
a slice rebuilds and reports a reset, and a reset carries no operations, so the stages below have
nothing to process.

### What an edit costs inside a page

The same chain, editing one item rather than moving the window — a field that is not the sort key,
so nothing can move and what is measured is the window's own per-edit cost:

| Items | In the page, re-derived | In the page, chained | Outside the page, chained |
| --- | --- | --- | --- |
| 1,000 | 65.6 µs | 8.9 µs | 9.0 µs |
| 10,000 | 705 µs | 10.4 µs | 9.6 µs |
| 100,000 | 10,662 µs | 11.0 µs | 10.9 µs |

Flat again, and 971 times a re-derivation at a hundred thousand items. The third column is the one
worth reading twice: **editing an item the page does not hold costs the same as editing one it
does**, and the difference has no consistent direction across sizes.

That is not true of a filter, where an edit to an excluded key costs about half an edit to an
included one, because the filter rejects the key and the stages below it never run. A slice cannot
do that. It keeps its window current by diffing the old one against the new one, and that diff is
*how* it discovers the edit was irrelevant — so it always pays O(limit), about two microseconds at
a twenty-row window. Put a `Filter` in front to avoid work; a `Slice` is not a place work gets
avoided.

## Totals and other aggregates

Everything above depends on a screenful. A total depends on every item, which makes it the honest
test of whether this collection is good for anything but windows.

It is, and `Fold` is the operation:

```csharp
Cell<long> total = accounts.Fold(
    select: static (_, state) => state.Balance,
    zero: 0L,
    add: static (a, b) => a + b,
    subtract: static (a, b) => a - b);
```

It takes a group rather than one combining function — `zero`, `add`, and its inverse `subtract` —
and that is the whole design. An edit replaces the value of a key, so the fold subtracts what the
key contributed before and adds what it contributes now. The cost of an edit is the number of keys
*in that edit*, whatever the size of the collection. The first value comes from reading the store
once, when the transaction that builds the fold closes, so nothing has to supply a seed. A collection
made from a cell in that same transaction already has the cell's items by then, and so does one that a
loop seeds. `select` receives the identity and the state of each item, as the predicate of `Filter` and
the selector of `SortBy` do.

The group is also the limit. A maximum is not one — nothing subtracts a value from a maximum — so
`Fold` cannot express it. Sort the view and read its first key instead. Neither can it express
anything order-dependent (first, last), string concatenation (not commutative), or a product where a
value might be zero.

Inside the limit there is more room than a sum, because the accumulated type is yours. Carry a tuple
and divide at the end for an average:

```csharp
Cell<(long Sum, int Count)> parts = accounts.Fold(
    select: static (_, state) => (Sum: state.Balance, Count: 1),
    zero: (Sum: 0L, Count: 0),
    add: static (a, b) => (Sum: a.Sum + b.Sum, Count: a.Count + b.Count),
    subtract: static (a, b) => (Sum: a.Sum - b.Sum, Count: a.Count - b.Count));

Cell<double> average = parts.Map(static p => p.Count == 0 ? 0 : (double)p.Sum / p.Count);
```

Carry `(n, Σx, Σx²)` the same way for a variance, or several unrelated totals to get them in one
pass. Carry a map for group-by counts, where `add` increments a bucket and `subtract` decrements it,
dropping a bucket that reaches zero — an update that moves an item between buckets falls out of
subtracting its old contribution and adding its new one. `select: (_, state) => state.IsOpen ? 1 : 0`
counts matching items with no `Filter` stage at all. And where `add` and `subtract` are the *same*
function, as with exclusive or, you get an order-independent fingerprint of the states, which answers
"are these the same?" without comparing them.

The requirement behind all of these is that the group be commutative. The fold applies `subtract` and
`add` in whatever order a change enumerates its keys, so an operation whose result depends on that
order — matrix products, say — would give answers that depend on the sequence of the edits.

When the value depends only on the immutable part of each item, use `FoldByIdentity`, whose `select`
receives the identity alone:

```csharp
Cell<int> count = accounts.FoldByIdentity(
    select: static _ => 1,
    zero: 0,
    add: static (a, b) => a + b,
    subtract: static (a, b) => a - b);
```

An edit to a state cannot change an identity, so this fold looks only at changes that add or remove
an item. A balance edit costs it one check and sends nothing, where `Fold` with the same `select`
would subtract and re-add every key in the edit and send the unchanged count again. It is to `Fold`
what `FilterByIdentity` and `SortByIdentity` are to `Filter` and `SortBy`, and for the same reason
the `select` cannot read the state it says it does not read.

Two kinds of change still reach it without changing its value. A `Take` or `Slice` whose window a
state edit reordered reports the keys that moved as removed and inserted again, and a view that
resets makes it read every key in the view. In both, the cell sends a value equal to the one it
had.

What `Fold` avoids is a cell over the store:

```csharp
// Reads the whole collection on every edit. Don't.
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

The folded column is flat — 2.15 to 2.56 microseconds for a hundred times the items — against a
re-derivation that follows the collection, so 1,933 times at a hundred thousand. Allocation is
*identical* between them and near-constant in the collection, which is the one way this differs
from every other table here: summing builds nothing per item, so this is a pure processor win with
no allocation story at all.

Floating point deserves one warning. A group that loses precision is still a group, but each edit
adds an operation to the running value, so a long sequence of edits can drift from the sum of the
items. Fold a `decimal`, or an integer of the smallest unit — the Accounts sample keeps balances in
cents for exactly this reason.

### A total over a view

`Fold` on a view totals that view. A view is a collection, and its `ItemChangesStream` is scoped to
it: an item arrives when the filter accepts it, leaves when the filter refuses it, and an edit to
an item the view does not hold reports nothing at all. So the same call reads however far down the
chain you put it.

```csharp
Cell<long> visibleTotal = accounts.Filter(static (_, state) => state.IsOpen).Fold(/* ... */);
```

A reset is the one change that costs more. A stage that rebuilt rather than adjusted — a sort given
a new order, a slice whose offset moved, a filter whose predicate moved more keys than listing them
would be worth, or any stage under one that reset — reports a reset, and the item change built from
it names every key in the view. `Fold` stays correct across that, at Θ(view) for that one change
rather than Θ(keys edited).

If you need an aggregate `Fold` cannot express, fold `KeyChangesStream` yourself. It carries exactly
the four cases that can move a view-scoped value. `ViewMove` counts the same way `ViewUpdate` does,
and for the same reason: a re-file that moved a key reports the move alone, so it is the operation
carrying the new value. Treating a move as position-only drops that edit from the total.

| Operation | Contribution |
| --- | --- |
| `ViewInsert` | `+ new` — the key entered the view |
| `ViewRemove` | `− old` — it left |
| `ViewUpdate` | `+ new − old` — it stayed and changed |
| `ViewMove` | `+ new − old` — it stayed and changed, and the change moved it |

Both values are on the change. `CollectionViewChange` carries `Before` and `After` — this
collection's content as the transaction found it and as it left it — so a delta needs nothing kept
alongside and no second stream to correlate against. A key that is not on one side counts nothing
there:

```csharp
long DeltaOf(CollectionViewChange<Guid, AccountId, AccountState> change, Guid key)
{
    long was = change.Before.States.TryGetState(key, out AccountState? before) ? before.Balance : 0;
    long now = change.After.States.TryGetState(key, out AccountState? after) ? after.Balance : 0;

    return now - was;
}
```

`Before` and `After` are this collection's content on the two sides of the change: the store on the
root, the view on a view; `change.Keys` lists the view's keys in order. On the root, `Before` is the
same object as the previous change's `After`, so following a sequence of changes retains no more
than following their `After` alone would, and a transaction that moved only a criteria leaves the
two the same instance. A hand-rolled fold also has to handle `IsReset` itself, which carries no
operations: recompute from `change.Keys`.

A fold by hand over `ItemChangesStream` reads `ItemChange.IsReset` the same way: on a reset, it reads
each key of `NewStates`, and not only `Added` and `Removed`. A view can also name one key in `Added`
and in `Removed`, for a replacement or for a key that moves through a window. `NewStates` then has
that key, and the fold must not count its removal.

Use `StateMap`'s `Pairs` rather than `Keys` with a lookup for each. Both answer the same question; the second
costs an O(log n) search of the tree from its root per item rather than one walk of it in storage
order, which measured three times slower at every size and made summing one field cost more than
sorting the whole collection.

## Measuring it

The claim above — that the cost of an edit follows neither the size of the collection nor the
number of rows that watch other keys — is measured against the two shapes people reach for
instead: a cell sink per mutable value per object, and the same cells fed from one shared edit
stream. The benchmarks behind the tables on this page, and how to run them, are in
[`src/CSharp/SodaFlow.Benchmarks`](https://github.com/MorseCode-Software/SodaFlow/tree/main/src/CSharp/SodaFlow.Benchmarks)
in the repository.

Sinks per field win on the time an individual edit takes, and the benchmark says so. What they
cost is everything the build benchmark shows — `items × fields` graph nodes whether or not
anything reads them.

They also describe a collection most applications do not have, which is the more important
caveat. A sink is how an event from *outside* the graph gets in, and that is enforced rather
than advised: `Send` throws `Send may not be called inside a callback` when it is reached from
within a transaction. So a cell per field fed by sinks holds only while every mutable value in
the collection arrives whole from the outside world, with no logic anywhere between the source
and the value. Derive one field from another — a balance from a running total, a status from two
other fields — and you cannot send it any more. Read that column as the floor a collection would
hit if none of its data were computed, rather than as the alternative you are choosing against.

The alternative you are actually choosing against is the next column. Wire those same cells to a
stream of edits so that they compose, and every edit in the collection evaluates one filter per
item — a cost proportional to the collection rather than to what is on screen.

What the numbers look like is machine-specific and will drift; what they are *shaped* like is
the point. One edit to a key nothing is watching, twenty rows bound, on .NET 10 on one
developer machine:

| Items | Sinks per field | Cells per field from a stream | Reactive collection |
| --- | --- | --- | --- |
| 1,000 | 0.70 µs | 108 µs | 5.9 µs |
| 10,000 | 0.71 µs | 3,010 µs | 6.3 µs |

Ten times the items costs the stream-fed cells twenty-eight times the work and the collection
seven percent. That is the property the design is for: the cost of an edit does not follow the
size of the collection. Sinks per field are flat too, and faster — they are also the shape you
cannot feed from a stream.

The collection's figures in this table are from before it kept an index from key to cell, so they
overstate what an edit costs now. The opening of this page gives the current cost.

Standing the same collections up, on the same machine:

| Items | Sinks per field | Cells per field from a stream | Reactive collection |
| --- | --- | --- | --- |
| 1,000 | 4.6 ms, 3.8 MB | 15.3 ms, 5.5 MB | 0.44 ms, 0.55 MB |
| 10,000 | 115 ms, 36.9 MB | 217 ms, 54.4 MB | 7.3 ms, 4.5 MB |

A cell per mutable value is `items × fields` graph nodes, and at ten thousand items that is a
hundred and fifteen milliseconds and thirty-seven megabytes spent before anything is on screen.
The collection is sixteen times less of the first and eight times less of the second, because
the only per-item graph nodes it builds are the twenty a view actually asked for.

### What the view chain costs

Keeping "the top twenty unfrozen items by score" current, against re-deriving it from a cell
holding the whole collection with `Where`, `OrderByDescending` and `Take`:

| Operation | Items | Re-derived | Chained | Chained, identity only |
| --- | --- | --- | --- | --- |
| Edit one item | 1,000 | 68 µs | 11.5 µs | 10.1 µs |
| Edit one item | 10,000 | 725 µs | 12.9 µs | 10.4 µs |
| Add and remove an item | 1,000 | 136 µs | 28 µs | |
| Add and remove an item | 10,000 | 1,428 µs | 30 µs | |
| Change the threshold | 1,000 | 68 µs | 666 µs | 627 µs |
| Change the threshold | 10,000 | 718 µs | 11,069 µs | 10,308 µs |

Read the three rows separately, because they do not agree.

An **edit** is what the chain is for, and it is flat: eleven microseconds at a thousand items
and thirteen at ten thousand, against a re-derivation that grows with the collection. At ten
thousand that is fifty-six times.

Part of that is a stage knowing it has nothing to do. A state edit can never move a key in the
root's own order, the order of arrival, so a stage sitting directly on a collection does not
re-file the key at all.

`SortByIdentity` and `FilterByIdentity` are how you say the same thing about a sort or a filter of your own:
order or select by something in the identity — an account number, a code, a type — and a state
edit can move a key neither into the view nor within it. The last column is a chain of both.

The two halves are separate claims. `FilterByIdentity` settles membership, but it keeps whatever
order its upstream has, so under a sort that reads the state a state edit still moves keys within
it, and it re-files them as any stage would. Only under an order that reads no state does it get
to skip that.

They are not equal contributors. Of that column at ten thousand items, `SortByIdentity` accounts for
almost all of it — 12.9 µs to 10.9 µs, and every byte of the allocation, because what it skips
is re-filing, which copies tree paths. `FilterByIdentity` barely registers here, and that is the wrong
place to look at it.

Where it earns its place is a key the view does not hold. An update for one costs the ordinary
filter a membership test and a predicate test to conclude there is nothing to do; the identity
one settles it with a single failed index lookup. The floor below is the same edit with no view
stages at all, and the chain's own cost is each excluded column minus that floor:

| Items | Floor, no chain | Excluded, state | Excluded, identity | Chain cost, state | Chain cost, identity |
| --- | --- | --- | --- | --- | --- |
| 10,000 | 2.79 µs | 6.46 µs | 6.22 µs | 3.67 µs | 3.44 µs |
| 100,000 | 3.16 µs | 6.85 µs | 6.74 µs | 3.69 µs | 3.57 µs |
| 1,000,000 | 3.33 µs | 7.20 µs | 7.07 µs | 3.87 µs | 3.74 µs |

The identity filter saves three to six percent of what the chain costs, and the saving does not
grow with the collection.

The same table says something better about the collection than it does about `FilterByIdentity`. A
hundred times the items costs an edit nineteen percent more: 2.79 µs to 3.33 µs with no chain,
from ten thousand items to a million.

Do not read the column as a reason to sort or filter by identity when you meant to use the
state. It is worth having when the view was going to be over the identity anyway, which is
common — and the selector and the predicate are handed the identity and not the state, so it is
a claim the signature keeps rather than one you make.

**Adding and removing** is flat too — twenty-eight microseconds and thirty — which is fifty
times a re-derivation at ten thousand items.

**Changing the threshold** loses, by ten times at a thousand items and fifteen at ten
thousand. A rebuild files every surviving key into a fresh ordered set, so the chain builds a
persistent tree where re-deriving sorts an array — and a tree costs an allocation per node where
an array sort costs none. That gap is the data structure rather than a constant waiting to be
shaved: the tree is what makes every *other* row of this table cheap.

Both are Θ(n), so no amount of work on the chain will beat re-deriving *this*  — the honest
ceiling is parity, and this is not at it. If your predicate changes as often as your data does, a
chain is the wrong shape and a plain `Lift` is the right one. If it changes on a keystroke,
debounce it.

Read that as a claim about predicates rather than about criteria in general, because a slice's
offset is a criteria too and it goes the other way by three orders of magnitude — see below.

## Simultaneous edits

Edits arriving from different input streams in the same transaction merge into one change
event and one cell update. Merge order is arbitrary in SodaFlow, which is safe here because
the union is commutative and the two order-dependent cases throw rather than resolving in an
undefined order: two transforms for the same key in one transaction, and two adds of the same
key in one transaction. Combine the transforms into a single transform before firing, and add
each key once. Both checks use the collection's key comparer, so under
`StringComparer.OrdinalIgnoreCase` an update of `"a"` and an update of `"A"` are two transforms
for one key. Whichever spelling an edit uses, a key keeps the spelling its item arrived with: an
update or a removal of `"A"` for an item added as `"a"` reports `"a"` in the item change, in the
snapshot, and in every view. A remove of `"a"` and an add of `"A"` in one transaction replaces the
item, and the replacement is a new arrival: the new item is `"A"`, and the removal of the old one
reports `"a"`.

An update against a key that is not there throws `KeyNotFoundException`; an add of a key that
is already there throws `InvalidOperationException`; and an edit that resolves to no change at
all fires nothing.

## Optionality

Never null, and each language gets its own optional type. In C# that is `Maybe<T>` —
`StateCell`, `IdentityCell`, `snapshot.Lookup`, `states.Lookup` and `IndexOf` all answer
with one. See [Maybe, Either and Unit](functional.md). In F# it is `option`.

The shared `SodaFlow.Collections.Core` answers with `TryGet` methods such as `TryGetState`
instead, so the F# collections package brings no `Maybe<T>` with it.

`ChangeFor` returns `Maybe<Maybe<TState>>` in C# and `'TState option option` in F#, and the
nesting carries real information. The outer level is whether the key moved at all — no value
meaning no event for this observer — and the inner is whether it is present afterwards, so a
removal arrives as a value containing no value. The core says the same thing as two questions:
`WasChanged(key)` and `TryGetNewState(key, out state)`.

## Storage

The states of a snapshot are a `StateMap<TKey, TState>`, an `ImmutableDictionary`, which is an AVL
tree of hash buckets: an update costs O(log n) and allocates only the path from the root, about
seventeen nodes per edit at 100k items. A `StateMap` never changes once you hold it, so a snapshot
you keep, such as the `Before` of a change, reads the same later.

## F#

The same library, with the arguments ordered for the pipeline — the collection comes last, so
a chain reads in the order it runs — and F# functions rather than `Func` for predicates and
selectors.

```fsharp
open SodaFlow.FSharp.Collections

let accounts = create keyOf initialAccounts [ fromAdds opened; fromRemoves closed ]

let topTen =
    accounts
    |> sortByDescending (fun _ state -> state.Balance)
    |> filter (fun _ state -> not state.IsFrozen)
    |> take 10

let selected = accounts |> stateCell selectedKey
```

A predicate that reads a criteria from a cell, such as the text of a search box, takes the cell and
the predicate apart, as the C# overload does: `filterCriteriaC` and `filterByIdentityCriteriaC`.
`filterC` and `filterByIdentityC` take a cell of the predicate itself.

```fsharp
let matching = accounts |> filterCriteriaC searchText (fun text identity _ -> identity.Name.Contains text)
```

An operation of `keyChangesStream` matches on four cases, and the match is complete:

```fsharp
let describe operation =
    match operation with
    | ViewInsert(key, index) -> $"{key} entered at {index}"
    | ViewRemove(key, index) -> $"{key} left from {index}"
    | ViewMove(key, fromIndex, toIndex) -> $"{key} changed and moved from {fromIndex} to {toIndex}"
    | ViewUpdate(key, index) -> $"{key} changed at {index}"
```

A match through these cases allocates the case and its tuple, which holds the key: for an `int`
key, 56 bytes for each operation and 64 for a move, on .NET 10, and for a `Guid` key, 72 bytes for
each. A type test such as `:? ViewInsert<_> as insert` allocates nothing, so use one in a loop over
the operations of a large change.

Optionality is `option`, not `Maybe`, and it costs nothing to get it: the projection into
`option` happens inside the same map the per-item cell already had, so there is no extra graph
node and no second cache. `SodaFlow.FSharp.Collections` brings no more with it than
`SodaFlow.FSharp` does.
