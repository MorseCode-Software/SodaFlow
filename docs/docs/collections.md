---
title: Reactive collections
---

# Reactive collections

`ReactiveCollection` is for a large keyed collection where only a small part of it is being
watched at any moment: a hundred thousand accounts behind a list showing twenty rows.

One cell holds the whole snapshot, and one stream carries the resolved changes. An observer of
one key hears only the changes that name that key, so a row bound to one account wakes for that
account alone.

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
an item is observed, and how views chain.

## Everything that can change it is declared at construction

There is no `Send`, no sink, and no method that changes a live collection. `Create` takes the
initial contents and every stream that will ever edit it.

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

A source that sends whole items, such as a server that says "here is account 7", needs no look at
the collection first: `FromSets` lifts it, and a `Set` of a key that is not there adds the item,
while a `Set` of a key that is there sets its state. A source that sends the full list at each
refresh goes through `FromContents`: a `SetContents` also removes each key that the list does not name,
and a list of the items that are already there changes nothing.
A source that sends a batch of items, and not the full list, maps each batch to one `Set`:
`batchesStream.Map(items => CollectionEdit<Guid, AccountId, AccountState>.Set(items))`. A key that
the batch does not name stays.

```csharp
Stream<Item<AccountId, AccountState>> accountFeed = ...;
Stream<IReadOnlyCollection<Item<AccountId, AccountState>>> refreshes = ...;

ReactiveCollection<Guid, AccountId, AccountState> accounts =
    ReactiveCollection<Guid, AccountId, AccountState>.Create(
        static id => id.Value,
        initialAccounts,
        CollectionEdit<Guid, AccountId, AccountState>.FromSets(accountFeed),
        CollectionEdit<Guid, AccountId, AccountState>.FromContents(refreshes));
```

A set compares as the store does, by instance and not by `Equals`: the same state instance changes
nothing, and a new instance is always written, so a state whose `Equals` compares only an id still
gets its update. The identity is compared the same way, and an identity that is a new instance
replaces the item, which is then a new arrival. Keep the identity instance the collection has when
the identity did not change, or give each of the four an `IEqualityComparer<TIdentity>` first, such
as `EqualityComparer<AccountId>.Default` for a feed that deserializes new records: an identity that
the comparer finds equal keeps the item, its identity instance and its place, and only the state is
set. A key that a set names and that another edit names in the same
transaction throws, as two adds of one key do. F# has `setEdit`, `setContentsEdit`, `fromSets` and
`fromContents`.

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
does beside `create`. Neither is required: the selector overloads are the way to do this when the
identity cannot or should not implement an interface.

Both forms also take the initial contents as a `Cell<IEnumerable<Item<TIdentity, TState>>>`
instead of a sequence, with or without a comparer. The collection starts from
the committed value of the cell, so a collection can be seeded from another part of the graph
without a `Sample` at the call site. Items sent to the cell in the same transaction reach the
collection only through an edit stream. F# names those variants with its usual `C` suffix: `createC`,
`createWithC`, `createByIdentityC`, and `createByIdentityWithC`.

### Many keys in one edit

`FromAdds`, `FromRemoves`, and `FromUpdates` each make an edit of one item or one key from each
firing, and `FromStates` replaces the state of one fixed key. An edit can hold any number of keys. To
load a page of items, or to change many keys at once, map a stream of your own to a `CollectionEdit`:

# [C#](#tab/csharp)

```csharp
// A page of items arrives from a server.
Stream<CollectionEdit<Guid, AccountId, AccountState>> loadEditsStream =
    loadedStream.Map(static items => CollectionEdit<Guid, AccountId, AccountState>.Add([.. items]));

// One edit with updates, adds, and removes.
Stream<CollectionEdit<Guid, AccountId, AccountState>> syncEditsStream =
    syncStream.Map(static sync => new CollectionEdit<Guid, AccountId, AccountState>(
        updates: sync.Deposits.ToDictionary(
            static deposit => deposit.Key,
            static deposit => (Func<AccountState, AccountState>)(state =>
                state with { Balance = state.Balance + deposit.Amount })),
        adds: sync.Opened,
        removes: sync.Closed));

ReactiveCollection<Guid, AccountId, AccountState> accounts =
    ReactiveCollection.Create(initialAccounts, loadEditsStream, syncEditsStream);
```

# [F#](#tab/fsharp)

```fsharp
// A page of items arrives from a server.
let loadEditsStream = loadedStream |> mapS addEdit

// The keys to close, all in one edit.
let closeEditsStream = closedStream |> mapS removeEdit

let accounts = createByIdentity initialAccounts [ loadEditsStream; closeEditsStream ]
```

---

`Remove` takes any number of keys, as `Add` takes any number of items. `Update` takes one key; for
more than one, use the constructor above, which F# has too. The whole edit arrives in one transaction,
so an observer never sees half of it.

### Where the edits come from

Sinks belong to the caller: create them at the edge of the program, where UI events and I/O enter
the graph, and pass them in here as streams. If an edit stream depends on something derived from
the collection, close the circle with `Stream.Loop` at the call site. See
[Feedback loops](loops.md).

## An item is two halves

`Item<TIdentity, TState>` splits an item into an immutable `Identity` and a mutable `State`, and
the key is derived from the identity alone. An update carries a `Func<TState, TState>`, so it
cannot change the identity or the key. To re-key an item, remove it and add it again.

## Observing

| You want | You read | It fires |
| --- | --- | --- |
| One item's state | `StateCell(key)` | When that key changes, in the collection you asked |
| One item's identity | `IdentityCell(key)` | Only when that key enters or leaves the collection you asked |
| One item, both parts | `ItemCell(key)` | Same as `StateCell` — an item carries the state |
| What this collection holds | `SnapshotCell` | On every change |
| Count or key changes | `ShapeCell` | Only on structural change |
| A view's keys, in order | `KeysCell` | When that view's membership or order changes |
| How those keys changed | `KeyChangesStream` | When that view's membership or order changes, or an item in it does, as positional operations |
| How the items changed | `ItemChangesStream` | On every change, as keyed deltas |

`SnapshotCell` answers for whatever you ask. On the root it is the store; on a filtered view it
holds that view's items and nothing else — `Count` counts the view, `ContainsKey` answers for the
view, and a key the filter excluded is simply not there. A view is not a window onto a collection
you can see past; it *is* a collection, the way a `Where` is an `IEnumerable` and not a handle on
the sequence behind it. There is no `Root` to reach through.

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
and `Cell<'TState option>` in F#, and takes its new value from the change itself. If you derive a
value for one key yourself, do the same: a `Sample` of `SnapshotCell` inside the transaction of a
change returns the value from before that transaction.

The key need not exist yet. A removal fires a `Maybe` that holds no value, and a later add under
the same key fires one that does, so a view bound to a key can outlive its item and can be built before it. Feed it
straight into `IOneWayBindableValue<T>` for the bound row; see [Data binding](bindable.md).

Observers of one key share one `StateCell`, which lasts as long as one of them holds it.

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
| `SortByIdentity` / `SortByIdentityDescending` | A selector, a selector with a comparer for the sort value, or a selector with both comparers, over the identity alone — see below |
| `FilterByIdentity` | The same as `Filter`, over the identity alone — see below |
| `SortByKey` / `SortByKeyDescending` | Key order, over any stage, or a key comparer with a direction |
| `SortByArrival` | The order items arrived in — the root's own order — over any stage |
| `Take` | A count, or a `Cell<int>` |
| `Slice` | An offset and a count, or a `Cell<int>` for each — see below |
| `Map` | One object per key, in order — see below |

`StateCell` answers for the collection you ask. On a filtered view it has no value for a key the
filter excluded, and gains one the moment that key scores into the view. Observers of one key
through one view share a cell; two views are two cells, because they are two answers.

`SortByIdentity` and `FilterByIdentity` order and select by the identity alone: their selector and
predicate are handed the identity and not the state. Under a chain of both, a state edit can move
a key neither into the view nor within it. `FilterByIdentity` settles membership only. It keeps the order
of the stage above it, so under a sort that reads the state, a state edit still moves keys within
it. When a view depends only on the identity, such as an account number, a code, or a type, use
them, for performance.

`ItemCell` gives both parts as one `Maybe<Item<TIdentity, TState>>`. Reach for it when a value
needs the identity *and* the state — a label built from an account number and its balance, say.
Lifting `IdentityCell` and `StateCell` together does the same job, but hands you two optionals and
so four combinations, two of which the store cannot produce: there is never an identity without a
state or a state without an identity. `ItemCell` removes those two dead branches.

Two items are equal when their identities are equal and their states are equal, each compared with
the default equality comparer of its type. So `ItemCell(key).Calm()` skips an edit that leaves the
item equal, as `StateCell(key).Calm()` does, and an assertion that compares two items compares their
parts. `Calm` makes that comparison on each edit of the key; the cell without it does not
compare.

`ItemCell` is not the default for a row. Because an item carries the state, `ItemCell` fires on
every state edit — so anything derived from it recomputes then, including the parts that only depend
on the identity. When one binding reads the identity and another reads the state, take the two
cells, so that the identity binding does not recompute at a state edit.

`IdentityCell` answers the same way and moves even less: an identity cannot change while its key
stays put, so only the key entering or leaving reaches it — on a view, that includes a criteria
deciding differently about an item the store never touched. On the root, a state edit never wakes
one. On a view, it does when it moves the key into the view or out of it.
Observers of one key through one view share one, as they share a state cell.

Membership questions belong to `KeysCell`.

The root keeps its items in the order they arrived: the initial items in the order they were
enumerated, then additions at the end, in the order each edit lists them. Edits from several
streams in one transaction count in the order the streams were given to `Create`. An update
never moves anything, and a key removed and added back — even within one edit, which is how an
item is replaced — is a new arrival. Keys are never compared, so `TKey` needs no order of its
own. `SortByKey` is there when key order is what you want, and `SortByArrival`, or
`KeyOrder.ByArrival()` in a cell, takes a sorted view back to arrival order: the third state of
a column header that cycles ascending, descending and off.

A sort by a value compares two keys only when you give it a key comparer. Without one, items with
equal sort values stay in the order they arrived, in both directions, the way a stable sort leaves
them. So `TKey` needs no order of its own for `SortBy` either, and a key removed and added back
goes after the others it ties with. Pass a `keyComparer` when ties should fall in key order
instead. Two different keys that the key comparer ranks equal, such as `"Readme"` and `"README"`
under `StringComparer.OrdinalIgnoreCase`, stay in the order they arrived. `SortByKey` with no
comparer is the one call that needs the key type to have an order: for a key type that has none it
throws at the call, and the message names the type.

A sort that is given no comparer uses the default comparer of the type, with one exception: a
`string` is compared by ordinal, `StringComparer.Ordinal`, whether it is the sort value or the key
of a `SortByKey`. The default comparer of `string` reads the culture of the current thread, and an
order must not change with the thread that makes an edit. For the order of a culture, make one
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
read the culture: give that order a comparer too. For F#, see [Sorting by a tuple](#sorting-by-a-tuple).

To change what a view sorts by — as clickable column headers need — hold the order in a cell
and pass it to `SortBy`. A `KeyOrder<TKey, TIdentity, TState>` carries its own sort value type
inside itself, so one cell holds orders that sort by an `int` and by a `string` alike. Build them
with the factories on `KeyOrder` itself, which mirror the sort methods one for one:

```csharp
// An alias sees no other using directive, so each type in it is written with its namespace.
// In your own file, AccountId and AccountState need theirs too.
using Orders = SodaFlow.Collections.KeyOrder<System.Guid, AccountId, AccountState>;

CellSink<KeyOrder<Guid, AccountId, AccountState>> order =
    CellSink.Create(Orders.ByDescending(static (_, state) => state.Balance));

ReactiveCollection<Guid, AccountId, AccountState> page = accounts.SortBy(order).Slice(0, 20);

order.Send(Orders.By(static (identity, _) => identity.Holder));
```

In F# the orders come from `orderBy`, `orderByIdentity`, `orderByKey`, `orderByArrival` and their siblings, further
levels from `thenBy` and its siblings, and the stage from `sortByOrderC` for a cell or `sortByOrder`
for an order that does not change.

A new order is a criteria change like any other: the stage reports `IsReset`, and so does each
stage below it. An order equivalent to the one already held is no change at all, and reports
nothing. For performance, put a `Filter` before a sort.

A change of order is always a reset, never a sequence of moves, however few keys it would move.
`ViewMove` means one thing: a key whose value changed, under an order that reads that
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

Each level runs in its own direction and compares with its own comparer. For publish performance
under native AOT, have the selectors of an order with more than one level return an enum as an
`int`.

The last tie is broken the way the first level says: by arrival when it was given no key comparer,
or ascending by key with the comparer it was given, and then by arrival. An order is over the
identity alone only if every level is: one level that reads the state is enough for a state edit to
be able to move a key.

## Chaining views

- **A new predicate** on a `Filter` tests every key of the stage above against it. The filter
  reports the keys that moved as inserts and removes, or, when many keys move, as `IsReset`. For
  performance, debounce a predicate that a keystroke drives, and do not drive a filter from
  something that changes every frame. When a predicate changes about as often as the data does,
  derive the view with a `Lift` over the snapshot rather than with a `Filter`, for performance.
- A reorder inside the window of a `Take` reports as removes and inserts from the first position
  that differs, not as moves. The `IdentityCell`, `StateCell`, and `ItemCell` of a key that stays
  in the window with the same item do not fire.
- `Filter` after `Take` filters the window, so it yields at most `limit` items. That is what
  the chain says; write `Filter` before `Take` if you meant the other thing. Where the meaning
  allows, put a `Filter` before a `Take` or a `Slice`, for performance.

### Binding a list

`Map` is what turns a view into something a list binds to: one object per key, in the view's order,
kept so that the same key gives back the same object.

```csharp
MappedItems<AccountRowViewModel> rows = page.Map(
    key => new AccountRowViewModel(
        bindableFactory.CreateOneWay(page.IdentityCell(key).Map(...)),
        bindableFactory.CreateOneWay(page.StateCell(key).Map(...))),
    onEvicted: static row => row.Dispose());

// The view binds to the interface of a row.
Cell<IReadOnlyList<IAccountRowViewModel>> rowsCell =
    rows.ItemsCell.Widen<IReadOnlyList<IAccountRowViewModel>>();
```

Build each row's bindings from `StateCell` and `IdentityCell` *inside* the projection and every row
follows its own item — so an edit to one account moves that row and leaves the list, and the other
rows, alone. Bind to `rowsCell`, or to `rows.ItemsCell` when the view takes the class; put `rows`
itself in whatever the caller disposes, the way
`MapAsync`'s status is handled.

It is the end of a chain rather than a stage of one. What comes back is objects, and an object has
no identity and no state for a later `Filter` or `SortBy` to work on.

What it keeps is bounded. **The bound counts keys that have left**: everything currently in the
view is kept whatever the bound says. Departed keys go oldest first — oldest meaning longest since
departure — so paging back and forth over the same rows gives back the same objects. For
performance, put a `Take` or a `Slice` before a `Map` of a large view.

`onEvicted` runs after the transaction that evicted the row, when `ItemsCell` no longer holds the
row and no transaction is open. It can therefore send, and each send is a transaction of its own. A
dispose is the same: every row is released after the transaction of the dispose.

`onEvicted` is where anything a row owns gets released, and disposing the `MappedItems` releases
everything still held, including the rows that never left and so were never evicted. A projection
that builds bindables needs both halves of that or it leaks the ones still on screen. After the
dispose, the projection never runs again and `ItemsCell` goes empty in the same transaction, so a
list that is still bound to it, such as a view that outlives its view model, shows nothing that was
released. A dispose from inside a callback, such as a listener, the function of a `Lift`, or the
`onEvicted` of another projection, empties `ItemsCell` in the transaction just after, and no other
thread sees the released rows in between. Work that the first transaction posted before the dispose,
such as the refresh of a binding, runs first and does see them.

F# has `map`, `mapRetaining`, which takes the bound, and `mapWith`, which takes the bound and the
eviction callback.

### Events from the rows

A row often owns a stream of its own, such as the deposits a row's buttons send, and the screen
wants one stream of all of them. `OrElseStreams` and `MergeStreams` on `ItemsCell` give it, and keep
the link of each row's stream while the row stays:

```csharp
Stream<Deposit> deposits = rows.ItemsCell.OrElseStreams(static row => row.DepositsStream);
```

[Switch](switch.md#a-stream-from-each-item-of-a-collection) describes both, and their timing. F#
has `orElseStreamsC` and `mergeStreamsC`.

### Paging

`Slice(offset, limit)` is a window, and `Take(limit)` is the same as `Slice(0, limit)`. With a
`Cell<int>` for the offset, turning the page is one send:

```csharp
CellSink<int> pageNumber = CellSink.Create(0);

ReactiveCollection<Guid, AccountId, AccountState> rows = accounts
    .SortByDescending(static (_, state) => state.Balance)
    .Slice(pageNumber.Map(static p => p * 20), Cell.Constant(20));

pageNumber.Send(1);
```

A negative offset or count on the constant overloads throws `ArgumentOutOfRangeException` when the
view is built. The `Cell<int>` overloads clamp a negative value to zero instead, because a throw
there would fail whichever transaction moved the cell. An offset past the end gives an empty page
on both.

There is no `Skip`; use `Slice` to page.

A page turn reports `IsReset`.

## Totals and other aggregates

`UnorderedFold` keeps a total of a collection current:

```csharp
Cell<long> total = accounts.UnorderedFold(
    select: static (_, state) => state.Balance,
    zero: 0L,
    add: static (a, b) => a + b,
    subtract: static (a, b) => a - b);
```

It takes a group rather than one combining function: `zero`, `add`, and its inverse `subtract`. An
edit replaces the value of a key, so the fold subtracts what the key contributed before and adds
what it contributes now. The first value comes from the items that the collection already
holds, so nothing has to supply a seed, even when the same transaction builds the collection.
`select` receives the identity and the state of each item, as the predicate of `Filter` and the selector of
`SortBy` do.

`Fold` and `FoldByIdentity`, and `fold` and `foldByIdentity` in F#, are the previous names of
`UnorderedFold` and `UnorderedFoldByIdentity`. They give the same cells. Use the new names.

The group is also the limit. A maximum is not one — nothing subtracts a value from a maximum — so
`UnorderedFold` cannot express it. Neither can it express anything order-dependent (first, last),
string concatenation (not commutative), or a product where a value might be zero. Use
[`OrderedFold`](#a-value-in-the-order-of-the-view) for those.

Inside the limit there is more room than a sum, because the accumulated type is yours. Carry a tuple
and divide at the end for an average:

```csharp
Cell<(long Sum, int Count)> parts = accounts.UnorderedFold(
    select: static (_, state) => (Sum: state.Balance, Count: 1),
    zero: (Sum: 0L, Count: 0),
    add: static (a, b) => (Sum: a.Sum + b.Sum, Count: a.Count + b.Count),
    subtract: static (a, b) => (Sum: a.Sum - b.Sum, Count: a.Count - b.Count));

Cell<double> average = parts.Map(static p => p.Count == 0 ? 0 : (double)p.Sum / p.Count);
```

Carry `(n, Σx, Σx²)` the same way for a variance, or several unrelated totals to get them in one
fold. Carry a map for group-by counts, where `add` increments a bucket and `subtract` decrements it,
dropping a bucket that reaches zero — an update that moves an item between buckets falls out of
subtracting its old contribution and adding its new one. `select: (_, state) => state.IsOpen ? 1 :
0` counts matching items with no `Filter` stage at all. And where `add` and `subtract` are the
*same* function, as with exclusive or, you get an order-independent fingerprint of the states, which
answers "are these the same?" without comparing them.

The requirement behind all of these is that the group be commutative. The fold applies `subtract`
and `add` in whatever order a change enumerates its keys, so an operation whose result depends on
that order — matrix products, say — would give answers that depend on the sequence of the edits.

`UnorderedFold` does not follow the order of a view. For a value that depends on the order, such as
a comparison of each item with the one before it, use `OrderedFold`.

When the value depends only on the immutable part of each item, use `UnorderedFoldByIdentity`, whose
`select` receives the identity alone:

```csharp
Cell<int> count = accounts.UnorderedFoldByIdentity(
    select: static _ => 1,
    zero: 0,
    add: static (a, b) => a + b,
    subtract: static (a, b) => a - b);
```

An edit to a state cannot change an identity, so this fold looks only at changes that add or remove
an item. A balance edit sends nothing, where `UnorderedFold` with the same `select` would send the
unchanged count again. It is to `UnorderedFold` what `FilterByIdentity` and `SortByIdentity` are to
`Filter` and `SortBy`.

Two kinds of change still reach it without changing its value. A `Take` or `Slice` whose window a
state edit reordered reports the keys that moved as removed and inserted again, and a view that
resets for a new predicate or a page turn makes it read every key in the view. In both, the cell
sends a value equal to the one it had. A reset that only reorders the view, such as a sort given a
new order with no edit in the same transaction, does not reach it.

For performance, use `UnorderedFold` rather than a `Map` of `SnapshotCell` that reads every item.

Floating point deserves one warning. A group that loses precision is still a group, but each edit
adds an operation to the running value, so a long sequence of edits can drift from the sum of the
items. Fold a `decimal`, or an integer of the smallest unit — the Accounts sample keeps balances in
cents for exactly this reason.

### A value in the order of the view

`OrderedFold` combines the values of the items in the order of the view, with one function in place
of a group:

```csharp
Cell<long?> largest = accounts.OrderedFold<Guid, AccountId, AccountState, long?>(
    select: static (_, state) => state.Balance,
    empty: null,
    combine: static (a, b) => a > b ? a : b);
```

For the items 1, 2, and 3 of the view, the value is `combine(combine(v1, v2), v3)`. The one rule is
that **`combine` must be associative**: `combine(combine(a, b), c)` must equal
`combine(a, combine(b, c))`. It need not be commutative, because the fold keeps the order, and
nothing has to undo it. A maximum, a minimum, the first item that matches, and text in the order of
the view all qualify. The order does not matter for a maximum or a minimum. They use `OrderedFold`
because it does not need to undo a value.

`empty` is the value of a view with no items, and nothing more. The fold combines only the values
of items. Thus, `empty` need not be an identity of `combine`. Above, `null` means "no accounts", and
the fold never compares it with a balance.

The value follows the view: its filter, its sort, and its window, also when a new sort order or new
filter criteria rebuild the view. Text in the order of a short view is an example:

```csharp
Cell<string> names = accounts
    .SortByDescending(static (_, state) => state.Balance)
    .Take(5)
    .OrderedFold(select: static (identity, _) => identity.Number, empty: "", combine: static (a, b) => a + ", " + b);
```

Use it for a value of a fixed size. Text or a list of every item in a large view grows with the
view, and each edit copies it again. A comparison of neighbors fits in a fixed size: carry the first
item, the last item, and the result so far, and compare the last item of the left part with the
first item of the right part when two parts combine.

`OrderedFoldByIdentity` is to `OrderedFold` what `UnorderedFoldByIdentity` is to `UnorderedFold`:
its `select` receives the identity alone, a state edit that moves no item sends nothing, and a move
keeps the value it had and does not call `select`.

For a sum or a count, use `UnorderedFold`, which keeps one value where `OrderedFold` keeps one for
each item of the view.

### A total over a view

`UnorderedFold` on a view totals that view. A view is a collection, and its `ItemChangesStream` is
scoped to it: an item arrives when the filter accepts it, leaves when the filter refuses it, and an
edit to an item the view does not hold reports nothing at all. So the same call reads however far
down the chain you put it.

```csharp
Cell<long> visibleTotal = accounts.Filter(static (_, state) => state.IsOpen).UnorderedFold(/* ... */);
```

A stage that resets — a sort given a new order, a slice whose offset moved, a filter whose new
predicate moved many keys, or any stage under one that reset — makes an item change that names every
key in the view. `UnorderedFold` stays correct across it. A reset that only reorders the view, such
as a sort given a new order with no edit in the same transaction, changes no item, and
`UnorderedFold` and `UnorderedFoldByIdentity` do not read it. `ItemChangesStream` still reports it.

If you need an aggregate that neither fold can express, fold `KeyChangesStream` yourself. It
carries exactly the four cases that can move a view-scoped value. `ViewMove` counts the same way
`ViewUpdate` does: a key whose change moved it reports the move alone, so the move carries the new
value. Treating a move as position-only drops that edit from the total.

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
same object as the previous change's `After`, and a transaction that moved only a criteria leaves
the two the same instance. A hand-rolled fold also has to handle `IsReset` itself, which carries no
operations: recompute from `change.Keys`.

A fold by hand over `ItemChangesStream` reads `ItemChange.IsReset` the same way: on a reset, it reads
each key of `NewStates`, and not only `Added` and `Removed`. A view can also name one key in `Added`
and in `Removed`, for a replacement or for a key that moves through a window. `NewStates` then has
that key, and the fold must not count its removal.

Prefer the `Pairs` of a `StateMap` to its `Keys` with a lookup for each, for performance.

## Simultaneous edits

Edits arriving from different input streams in the same transaction merge into one change
event and one cell update. The cases that would depend on the order of the edits throw
`InvalidOperationException`: two transforms for the same key in one transaction, two adds of the same
key, and an update and a removal of the same key. Combine the transforms into a single transform
before firing, add each key once, and leave a key that you remove out of the updates. These checks
use the collection's key comparer, so under
`StringComparer.OrdinalIgnoreCase` an update of `"a"` and an update of `"A"` are two transforms
for one key. Whichever spelling an edit uses, a key keeps the spelling its item arrived with: an
update or a removal of `"A"` for an item added as `"a"` reports `"a"` in the item change, in the
snapshot, and in every view. A remove of `"a"` and an add of `"A"` in one transaction replaces the
item, and the replacement is a new arrival: the new item is `"A"`, and the removal of the old one
reports `"a"`.

An update against a key that is not there throws `KeyNotFoundException`, and an add of a key that
is already there throws `InvalidOperationException`. A removal of a key that is not there does
nothing. An edit that names no key, or that only removes keys that are not there, fires nothing. An
update always fires, even when its transform gives back an equal state.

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

The states of a snapshot are a `StateMap<TKey, TState>`. A `StateMap` never changes once you hold
it, so a snapshot you keep, such as the `Before` of a change, reads the same later.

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

The folds are `unorderedFold`, `unorderedFoldByIdentity`, `orderedFold`, and `orderedFoldByIdentity`,
with the collection last:

```fsharp
let best = accounts |> orderedFold (fun _ state -> Some state.Balance) None max
```

### Sorting by a tuple

`sortBy`, `sortByKey`, and the rest of the sorts with no comparer compare a tuple with the comparison
of .NET, not with the `compare` of F#. A string in the tuple is then compared by the culture of the
thread, where `List.sortBy` compares it by ordinal, and an edit from a thread with a different
culture can throw. Give such an order the F# comparer:

```fsharp
let byNameThenAge =
    people
    |> sortByComparer (fun _ state -> struct (state.Name, state.Age)) LanguagePrimitives.FastGenericComparer false
```

A sort value that is a plain string, a record, a union, a list, or an option is compared as `compare`
does.

### Matching the operations of a change

An operation of `keyChangesStream` matches on four cases, and the match is complete:

```fsharp
let describe operation =
    match operation with
    | ViewInsert(key, index) -> $"{key} entered at {index}"
    | ViewRemove(key, index) -> $"{key} left from {index}"
    | ViewMove(key, fromIndex, toIndex) -> $"{key} changed and moved from {fromIndex} to {toIndex}"
    | ViewUpdate(key, index) -> $"{key} changed at {index}"
```

In a loop over the operations of a large change, use a type test such as
`:? ViewInsert<_> as insert` rather than a match through these cases, for performance.

Optionality is `option`, not `Maybe`. `SodaFlow.FSharp.Collections` brings no more with it than
`SodaFlow.FSharp` does.
