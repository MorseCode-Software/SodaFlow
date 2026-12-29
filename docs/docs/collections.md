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
instead of a sequence, with or without a comparer. The transaction that builds the collection
samples the cell at its close, so a collection can be seeded from another part of the graph
without a `Sample` at the call site. F# names those variants with its usual `C` suffix: `createC`,
`createWithC`, `createByIdentityC`, and `createByIdentityWithC`.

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
| How those keys changed | `KeyChangesStream` | Same, as positional operations |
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

The key need not exist yet. A removal fires no value and a later add under the same key fires
one again, so a view bound to a key can outlive its item and can be built before it. Feed it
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
deciding differently about an item the store never touched. A state edit never wakes one.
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
read the culture: give that order a comparer too.

To change what a view sorts by — as clickable column headers need — hold the order in a cell
and pass it to `SortBy`. A `KeyOrder<TKey, TIdentity, TState>` carries its own sort value type
inside itself, so one cell holds orders that sort by an `int` and by a `string` alike. Build them
with the factories on `KeyOrder` itself, which mirror the sort methods one for one:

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
- A `Take` or a `Slice` reports only the keys that enter its window, as inserts, the keys that
  leave it, as removes, and the keys that an edit moved inside it, as moves. A key that only shifts
  because another key entered or left gets no operation: the insert or remove before it already
  changes its index. A list that applies the operations in order has the window, and it keeps the
  row of each key that stays. An edit that does not reach the window reports nothing. The
  `IdentityCell`, `StateCell`, and `ItemCell` of a key that stays in the window with the same item
  do not fire.
- `Filter` after `Take` filters the window, so it yields at most `limit` items. That is what
  the chain says; write `Filter` before `Take` if you meant the other thing. Where the meaning
  allows, put a `Filter` before a `Take` or a `Slice`, for performance.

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

What it keeps is bounded. **The bound counts keys that have left**: everything currently in the
view is kept whatever the bound says. Departed keys go oldest first — oldest meaning longest since
departure — so paging back and forth over the same rows gives back the same objects.

`onEvicted` runs after the transaction that evicted the row, when `Items` no longer holds the row
and no transaction is open. It can therefore send, and each send is a transaction of its own. A
dispose is the same: every row is released after the transaction of the dispose.

`onEvicted` is where anything a row owns gets released, and disposing the `MappedItems` releases
everything still held, including the rows that never left and so were never evicted. A projection
that builds bindables needs both halves of that or it leaks the ones still on screen. After the
dispose, the projection never runs again and `Items` goes empty in the same transaction, so a list
that is still bound to it, such as a view that outlives its view model, shows nothing that was
released. A dispose from inside a callback, such as a listener, the function of a `Lift`, or the
`onEvicted` of another projection, empties `Items` in the transaction just after, and no other
thread sees the released rows in between. Work that the first transaction posted before the dispose,
such as the refresh of a binding, runs first and does see them.

F# has `map`, `mapRetaining`, which takes the bound, and `mapWith`, which takes the bound and the
eviction callback.

### Events from the rows

A row often owns a stream of its own, such as the deposits a row's buttons send, and the screen
wants one stream of all of them. `OrElseStreams` and `MergeStreams` on `Items` give it, and keep the
link of each row's stream while the row stays:

```csharp
Stream<Deposit> deposits = rows.Items.OrElseStreams(static row => row.DepositsStream);
```

[Switch](switch.md#a-stream-from-each-item-of-a-collection) describes both, and their timing. F#
has `Cell.orElseStreams` and `Cell.mergeStreams`.

### Paging

`Slice(offset, limit)` is a window, and `Take(limit)` is the same as `Slice(0, limit)`. With a
`Cell<int>` for the offset, turning the page is one send:

```csharp
CellSink<int> pageNumber = Cell.CreateSink(0);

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

## A collection with a different state

`MapStates` gives a collection with the same keys and identities, and a state that a function makes from each item. The
type of the state can be different:

```csharp
ReactiveCollection<Guid, AccountId, string> labels =
    accounts.MapStates(static (identity, state) => $"{identity.Holder}: {state.Balance}");
```

The result is a collection like any other. It has its own cells and streams, and `Filter`, `SortBy`, `Take`, `Map`, and
`UnorderedFold` work on it. Each change of the source reaches it in the same transaction.

It lists its items in the order in which they arrived in the source, also when the source is a sorted view. Put the sort
after it, where it can read the new state:

```csharp
ReactiveCollection<Guid, AccountId, string> firstTen = labels.SortBy(static (_, label) => label).Take(10);
```

`MapStates` on a view has the items of that view only. In F#, it is `mapStates`.

## A join of two collections

`LeftJoin` gives each item of a collection a state that also reads an item of a second collection. The first function
gives the key that an item names there, and the second one makes the new state:

```csharp
ReactiveCollection<int, PositionId, decimal> values = positions
    .LeftJoin(
        other: instruments,
        otherKeySelector: static (identity, _) => identity.Symbol,
        f: static (_, position, instrument) =>
            instrument.Match(onSome: item => position.Quantity * item.State.Price, onNone: static () => 0m))
    .SortByDescending(static (_, value) => value);
```

- The result has the keys and the identities of the first collection. An item stays when the item that it names is not
  there, and `f` then gets no value. When that item comes later, the state follows.
- A change of one instrument changes each position that names it. A transaction that changes both collections gives one
  change of the result, and `f` reads both as that transaction leaves them.
- The result lists its items in the order in which they arrived in the first collection, also when that is a sorted
  view. Put the sort after the join, where it can read the joined state.
- The function that gives the key must give the same key for the same item each time. If it reads something else that
  changes, an edit can throw an `InvalidOperationException` that says so.

Some items name nothing, such as an order with no customer yet. An overload takes a function that gives a `Maybe` of the
key:

```csharp
ReactiveCollection<int, OrderId, OrderRow> rows = orders.LeftJoin(
    other: customers,
    otherKeySelector: static (_, order) => order.CustomerId, // A Maybe<Guid>.
    f: static (_, order, customer) => new OrderRow(order, customer.Map(static item => item.Identity.Name)));
```

To keep only the items that found something, filter the result on its state. To join with a total of a group, join with
the fold of [`GroupBy`](#a-total-for-each-group). In F#, the functions are `leftJoin` and `leftJoinOption`, with
`option`.

## Two collections in one

`Union` gives the items of two collections with the same types. A key can be in both, so it takes a function that gets
the two items and gives the one to show:

```csharp
// The open account wins.
ReactiveCollection<Guid, AccountId, AccountState> all = open.Union(archived, static (first, _) => first);
```

The function can give the first item, the second one, or a new item that combines them. It can also throw where no key
may be in both, and then the transaction that caused it fails:

```csharp
// The sum of both balances.
open.Union(archived, static (first, second) => new Item<AccountId, AccountState>(
    first.Identity, first.State with { Balance = first.State.Balance + second.State.Balance }));

// No key may be in both.
open.Union(archived, static (first, _) => throw new InvalidOperationException($"{first.Identity} is open and archived."));
```

- For a key that only one collection has, the result has its item, and the function does not run. For a key in both, it
  runs again when an edit of either one names that key.
- The identity that it gives must have the same key. With another key, an `InvalidOperationException` fails the
  transaction, as a throw from the function does. Give the identity of one of the two items where you can. A new
  identity at each run replaces the item each time, so an `IdentityCell` sends a value at each edit of its state.
- The result lists the items of the first collection and then the others, in the order in which they arrived. A key that
  comes later goes to the end. A key keeps its place while one of the collections has it.
- Both collections must compare their keys with the same equality comparer. Otherwise, the call throws an
  `ArgumentException`.

To put together two collections with different states, give them one type of state with `MapStates` first. In F#, it is
`union`, with the function first.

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
what it contributes now. The first value comes from reading the store once, when the transaction
that builds the fold closes, so nothing has to supply a seed. A collection made from a cell in that
same transaction already has the cell's items by then, and so does one that a loop seeds. `select`
receives the identity and the state of each item, as the predicate of `Filter` and the selector of
`SortBy` do.

`Fold` and `FoldByIdentity`, and `fold` and `foldByIdentity` in F#, are the previous names of
`UnorderedFold` and `UnorderedFoldByIdentity`. They give the same cells. Use the new names.

The group is also the limit. A maximum is not one — nothing subtracts a value from a maximum — so
`UnorderedFold` cannot express it. Sort the view and read its first key instead. Neither can it
express anything order-dependent (first, last), string concatenation (not commutative), or a product
where a value might be zero.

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
fold. For a value for each group, such as a count for each region, use
[`GroupBy`](#a-total-for-each-group). `select: (_, state) => state.IsOpen ? 1 :
0` counts matching items with no `Filter` stage at all. And where `add` and `subtract` are the
*same* function, as with exclusive or, you get an order-independent fingerprint of the states, which
answers "are these the same?" without comparing them.

The requirement behind all of these is that the group be commutative. The fold applies `subtract`
and `add` in whatever order a change enumerates its keys, so an operation whose result depends on
that order — matrix products, say — would give answers that depend on the sequence of the edits.

`UnorderedFold` does not follow the order of a view. For a value that depends on the order, such as
a comparison of each item with the one before it, use `Lift` on the view's `KeysCell` and
`SnapshotCell`.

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

One kind of change still reaches it without changing its value. A view that resets for a new
predicate or a page turn makes it read every key in the view, and the cell then sends a value equal
to the one it had. A reset that only reorders the view, such as a sort given a new order with no
edit in the same transaction, does not reach it.

For performance, use `UnorderedFold` rather than a `Map` of `SnapshotCell` that reads every item.

Floating point deserves one warning. A group that loses precision is still a group, but each edit
adds an operation to the running value, so a long sequence of edits can drift from the sum of the
items. Fold a `decimal`, or an integer of the smallest unit — the Accounts sample keeps balances in
cents for exactly this reason.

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

If you need an aggregate `UnorderedFold` cannot express, fold `KeyChangesStream` yourself. It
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
and in `Removed`, for a replacement. `NewStates` then has that key, and the fold must not count its
removal.

Prefer the `Pairs` of a `StateMap` to its `Keys` with a lookup for each, for performance.

### A total for each group

`GroupBy` puts each item into the group that a function gives, and `UnorderedFold` of the groups gives a collection with
one item for each group. Its key and its identity are the group, and its state is the total:

```csharp
CollectionGroups<string, Guid, AccountId, AccountState> byBranch =
    accounts.GroupBy(static (_, state) => state.Branch);

ReactiveCollection<string, string, long> branchTotals = byBranch
    .UnorderedFold(
        select: static (_, state) => state.Balance,
        zero: 0L,
        add: static (a, b) => a + b,
        subtract: static (a, b) => a - b)
    .SortByDescending(static (_, total) => total);

Cell<Maybe<long>> northTotal = branchTotals.StateCell("North");
```

The result is a collection like any other, so it can be sorted, filtered, paged, and mapped to rows.

- A group is there while it has at least one member, also when its total is zero. When the last member leaves, the group
  leaves, and its `StateCell` has no value until a member comes back.
- An edit that moves an item to another group changes both groups in one change.
- The groups are in the order in which each one got its first member. A group that left and comes back goes to the end.
- The function must give the same group for the same item each time. If it reads something else that changes, an edit can
  throw an `InvalidOperationException` that says so.

An overload takes an equality comparer for the groups. With one that ignores case, `"north"` and `"North"` are one group,
and it keeps the spelling of its first member while it has one.

In F#, the functions are `groupBy`, `groupByWith` for the comparer, and `unorderedFoldGroups`:

```fsharp
let branchTotals =
    accounts
    |> groupBy (fun _ state -> state.Branch)
    |> unorderedFoldGroups (fun _ state -> state.Balance) 0L (+) (-)
    |> sortByDescending (fun _ total -> total)
```

### The members of one group

`Group` of the same groups gives the members of one group as a view, in the order of the collection. With a cell of the
group, the view follows a selection, such as a master list of branches with the accounts of the selected one:

```csharp
CellSink<Maybe<string>> selectedBranch = Cell.CreateSink(Maybe<string>.None);

ReactiveCollection<Guid, AccountId, AccountState> branchAccounts = byBranch
    .Group(selectedBranch)
    .SortByDescending(static (_, state) => state.Balance);

ReactiveCollection<Guid, AccountId, AccountState> north = byBranch.Group("North");
```

- The view is empty while the cell has no value, and while the group has no member. It fills when a member comes.
- An edit that moves an item to another group takes it out of the one view and puts it into the other in the same
  transaction.
- A different group in the cell resets the view. The same group again does nothing.

A `Filter` with the selection as its criteria gives the same view. For performance, use the `Filter` for one selection
that changes now and then, and `Group` for a selection that changes often or for the members of many groups at the same
time. In F#, the functions are `group` and `groupC`.

## The selected item

`CreateSingleSelection` keeps one selected item of a collection in the graph, by its key. It gives a `SingleSelection`,
which [Lists and their selection](selection.md) describes:

```csharp
SingleSelection<Guid> openAccount = visible.CreateSingleSelection(
    initialSelection: Maybe<Guid>.None,
    selectionsStream: openRequestsStream,
    chooseSelection: static fallback =>
        fallback.Items[Math.Max(0, Math.Min(fallback.LostIndex, fallback.Items.Count - 1))]);

Cell<Maybe<Guid>> openAccountKeyCell = openAccount.SelectedCell;
```

- The selection is always the key of an item that the collection has, or nothing. When the item leaves, the selection
  becomes nothing.
- With `chooseSelection`, the selection is not empty while the collection has an item. Its argument has the keys in the
  order of the collection, before and after the change, so this one selects the row that took the place of the one that
  left. `selectionsStream` and `chooseSelection` are both optional.
- In a filtered view, an item that the filter hides loses the selection. Select in the source of the filter to keep it.

## Several selected items

A grid lets the user select several rows. `CreateMultipleSelection` keeps that selection in the graph, by the keys of the
items:

```csharp
Stream<SelectionEdit<Guid>> editsStream = ...;

MultipleSelection<Guid> selection = accounts.CreateMultipleSelection(
    initialSelection: [],
    editsStream);

// Is this row selected? Another row's click does not wake it.
Cell<bool> isSelectedCell = selection.IsSelectedCell(accountKey);

// The selected keys: a count, Contains, and an enumeration.
Cell<int> selectedCountCell = selection.SelectedCell.Map(static selected => selected.Count);
```

As with the collection itself, nothing sends to a selection. It gets the streams of its requests at construction. A
request is a `SelectionEdit`:

| Request | What it does |
| --- | --- |
| `Select(keys)` | adds the keys |
| `Deselect(keys)` | removes the keys |
| `Toggle(keys)` | adds each key that is not selected, and removes each one that is |
| `Replace(keys)` | selects these keys and no others |
| `Clear()` | selects nothing |
| `SelectAll()` | selects every item of the collection that has the selection |

- The selection never has a key that its collection does not have. When an item leaves, its key leaves the selection in
  the same transaction, and it is not selected if it comes back later.
- An item that is removed and added again under the same key in one transaction stays selected.
- A key that the collection does not have is ignored, and the rest of the request applies.
- Several requests in one transaction apply one after the other, in the order in which `CreateMultipleSelection` got the
  streams. `first.Then(second)` makes one request of two.

### The selected rows as a collection

`Selected` gives the selected items as a view, in the order of the collection. It can do what every view can, such as
give a total of the selected rows:

```csharp
Cell<long> selectedTotalCell = accounts.Selected(selection).UnorderedFold(
    select: static (_, state) => state.Balance,
    zero: 0L,
    add: static (a, b) => a + b,
    subtract: static (a, b) => a - b);
```

A command on the selected rows reads the selection when it fires:

```csharp
Stream<CollectionEdit<Guid, AccountId, AccountState>> removalsStream = deleteClickedStream.Snapshot(
    selection.SelectedCell,
    static (_, selected) => CollectionEdit<Guid, AccountId, AccountState>.Remove([.. selected]));
```

These edits go into the collection that the selection is in, so build the two in a [loop block](loops.md).

### A check box in each row

`CreateIsSelected` of the `BindableFactory` makes a two-way property for one row. Bind it to a check box in the
row. See [Data binding](bindable.md) for the factory.

```csharp
MappedItems<AccountRow> rows = visible.Map(
    key => new AccountRow(factory.CreateIsSelected(selection, key)),
    static row => row.Dispose());
```

A check selects the row, and an uncheck deselects it. The property of each other row does not change.

**Do not bind it to the selected state of the row itself**, such as `IsSelected` of a WPF `DataGridRow` or
`ListBoxItem`. Such a control makes only the rows near the screen, and a row that it did not make writes nothing. After
the user picks one row, a selected row that is out of view stays selected in the graph, and a command on the selected
rows includes it. In the same way, Ctrl+A selects only the rows that the control made.

The control also has a list of selected items of its own, such as `SelectedItems` of a WPF `DataGrid`. That list is not
a property that a binding can set, and this property does not fill it.

### A filter that hides a selected row

You decide what happens to a selected row that a filter hides. It depends on the collection that you select in:

```csharp
ReactiveCollection<Guid, AccountId, AccountState> visible =
    accounts.Filter(searchTextCell, static (text, identity, _) => identity.Name.Contains(text));

// A hidden row stays selected, and shows as selected when the filter lets it in again.
MultipleSelection<Guid> keepsHidden = accounts.CreateMultipleSelection([], editsStream);

// A hidden row is no longer selected.
MultipleSelection<Guid> dropsHidden = visible.CreateMultipleSelection([], editsStream);
```

`Selected` works with any view of the same items, so the first form can also tell how many selected rows the user does
not see:

```csharp
Cell<int> hiddenCountCell = keepsHidden.SelectedCell.Lift(
    visible.Selected(keepsHidden).KeysCell,
    static (all, shown) => all.Count - shown.Count);
```

Do not select in a page or another window (`Take`, `Slice`). A row that scrolls out of the window leaves the collection,
so it would also leave the selection. Select in the collection that the window is over.

### Select all, and a range with Shift

`SelectAll()` selects the whole collection that has the selection. To select only the rows that the user sees, give the
keys of the view:

```csharp
Stream<SelectionEdit<Guid>> selectAllVisibleStream = selectAllClickedStream.Snapshot(
    visible.KeysCell,
    static (_, keys) => SelectionEdit<Guid>.Select(keys));
```

A Shift click selects the rows between the last plain click and this one, in the order on the screen. `Between` gives
those keys:

```csharp
// Stream<(Guid Key, bool Shift, bool Control)> clicksStream
Cell<Maybe<Guid>> anchorCell = clicksStream
    .Filter(static click => !click.Shift)
    .Map(static click => Maybe.Some(click.Key))
    .Hold(Maybe<Guid>.None);

Stream<SelectionEdit<Guid>> editsStream = clicksStream.Snapshot(
    anchorCell,
    visible.KeysCell,
    static (click, anchor, keys) =>
        click.Shift ? SelectionEdit<Guid>.Replace(keys.Between(anchor.ValueOr(click.Key), click.Key))
        : click.Control ? SelectionEdit<Guid>.Toggle(click.Key)
        : SelectionEdit<Guid>.Replace(click.Key));
```

If the filter hides the row of the last plain click, `Between` gives only the clicked row.

In F#, the functions are `createSingleSelection`, `createSingleSelectionWith` for the callback, `createMultipleSelection`,
and `selected`. The requests are the same type:

```fsharp
let openAccount = visible |> createSingleSelection None openRequestsStream

let selection = accounts |> createMultipleSelection [] [ editsStream ]

let selectedTotalCell =
    accounts
    |> selected selection
    |> unorderedFold (fun _ state -> state.Balance) 0L (+) (-)

let togglesStream = clicksStream |> mapS (fun key -> SelectionEdit<_>.Toggle(key))
```

## Simultaneous edits

Edits arriving from different input streams in the same transaction merge into one change
event and one cell update. The two cases that would depend on the order of the edits throw: two
transforms for the same key in one transaction, and two adds of the same key in one transaction.
Combine the transforms into a single transform before firing, and add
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
