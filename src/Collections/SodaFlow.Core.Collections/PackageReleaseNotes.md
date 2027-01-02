3.2.0

Requires SodaFlow.Core 6.2.0 or later, which ships in the same release.

Added: StateMap<TKey, TState> is an IReadOnlyDictionary<TKey, TState>, so snapshot.States[key], TryGetValue, and Values
work. CollectionSnapshot.Items gives each key with its identity and state together.
ReactiveCollection.Create(keySelector, initialItems, addsStream, removesStream, updatesStream) creates a collection from
typed streams of adds, removes, and updates, and infers the types. (#558)

Added: CollectionEdit.Set, SetContents, FromSets, and FromContents. A Set adds an item, or sets the state of a key that
is there, so a feed of whole items needs no test of whether the key exists. A SetContents also removes each key that it
does not name, for a full refresh. An overload of each takes an IEqualityComparer<TIdentity>, so a feed that makes a new
identity instance at each message keeps the items in place. Set takes an array of items or an IReadOnlyCollection, for a
source that sends a batch. (#570)

Added: Between of OrderedKeys gives the keys from one key to a different one in the order of the set. A list that a user
extends with a Shift click selects these keys. (#641)

Changed: on a view, the StateCell, IdentityCell, and ItemCell of a key fire for each edit that writes the key, as those
cells of the collection do. A cell of a view no longer compares the old value and the new value. Before, a replacement
of an item that kept the same state object did not fire StateCell of a view, and one that kept the same identity object
did not fire IdentityCell. An update that gave the same object did not fire the cells of a view where a new order,
predicate, or page came in the same transaction. A key that no edit writes, or that only moves in a view, fires nothing,
as before. Use Calm on the cell to skip a value that is equal to the last one. (#521, #652)

Changed: a CollectionViewChange that your code keeps now also keeps the edit of its transaction in memory. (#521)

Changed: a Take or a Slice reports only the keys that enter its window, leave it, or move in it. A key that only shifts
gets no operation, and an edit that does not reach the window reports nothing. At Take(5000) over 20,000 items, an edit
drops from about 250 KB to about 9 KB and from about 700 µs to about 13 µs. (#571)

Changed: the SnapshotCell of a view sends only when the view changes. An edit of an item that the view does not hold no
longer reaches it, nor any stage that reads it. To hear each edit, listen to the SnapshotCell of the collection that you
edit. While the view does not change, its snapshot keeps the version of the store of its last change alive. (#555)

Changed: a new offset or limit of a Slice or a Take that keeps most keys of the window reports the keys that enter and
leave as removals and inserts, and not a reset. A key that stays gets no operation, and its cells do not fire. A page
turn is still a reset. (#654)

Fixed: with a key comparer that finds two spellings of a key equal, an edit that replaced an item in another spelling
and kept its state object left the previous spelling in States. Each other part of the snapshot had the new spelling.
States now has the new spelling too. (#514)

Fixed: a projection function of Map that disposed its own MappedItems left the row that it gave, and each row after it
in the same change, with no call of onEvicted. Each row that the projection builds is now released, and the projection
builds no more rows after the disposal. (#514)

Fixed: a per-key cell of a view, such as StateCell, IdentityCell, or ItemCell, now shows each state and each identity
that an edit writes, for every type. Before, a cell of a value type that holds a reference could keep the old value, and
so could a cell of any value type on .NET Framework. That occurred when Equals told that the old value and the new value
were equal, in two cases. In one case, the edit also moved the key in a window. In the other case, the edit came in the
transaction of a new order, predicate, or page. (#521)

Fixed: a Slice or a Take whose offset or limit cell sends the bounds that it has sends nothing. (#571)

Obsolete: Items of MappedItems<TResult>. Use ItemsCell, which gives the same cell. The next major version removes it.
(#599)

3.1.2

Requires SodaFlow.Core 6.1.2 or later, which ships in the same release.

Fixed: an update to a state whose Equals compares only an id now reaches each reader. Before, the store kept the old
state, because the new one was equal to it. SnapshotCell, each view, and each new StateCell or fold then showed the old
state, and an existing StateCell showed the new one. A filter and a sort also used the old state. An add that replaces
an item with an equal identity had the same problem with the identity. The store now keeps each new state and each new
identity that an edit gives. An edit that gives the same instance writes nothing to the store, as before. On .NET 6
and later, an edit that gives a value type with no references and the same bytes also writes nothing to the store.

Changed: a per-key cell of a view now compares a state or an identity that is a class by its reference, and not with
its Equals. The cell compares the two sides of a change in two cases. One case is a change that removes the key and
inserts it again. The other case is an edit in the transaction of a new order, predicate, or page. Before, a cell that
found the two sides equal in those cases kept the old value. Now, it fires for a new instance, and it does not fire for
the same instance. On .NET 6 and later, a state or an identity that is a value type with no references compares by its
bytes. The cell then fires for new bytes, also when Equals tells that the two values are equal. For a value type that
holds a reference, and for each value type on .NET Framework, the cell still asks Equals in those two cases. Thus, it
can keep the old value when Equals does not see the change.

Fixed: a transaction that failed while a collection or a view sent a change to its per-key cells could make a later
cell stop. When the change found the key of a cell that no code held, and then failed, the router kept that key in a
list of keys to remove. A cell made later for the same key then went out of the router at the next change. It kept its
value and got no more changes. The router now clears that list at the start of each change.

Fixed: a sort whose key comparer ranks two different keys equal now keeps each key. An example is a comparer that
ignores case, over keys that the collection compares with their case. Before, the sort kept only one key of such a tie
when the keys had equal sort values. Now, the keys of such a tie stay in the sequence of their arrival, as a stable sort
leaves them. Only a tie reads the arrival numbers, thus a sort with no tie costs the same as before.

Fixed: after a dispose of the MappedItems of a Map in the function of Lift, Apply, Merge, or SnapshotLatest, the
transaction committed its values, and then threw InvalidOperationException with a message about a last action. Items
kept the released rows. Now the items go empty in the transaction just after, as after a dispose in a listener.

3.1.1

Requires SodaFlow.Core 6.1.1 or later, which ships in the same release.

Changed: a Filter below a sort that changes to the same order in the opposite direction reads its members from their
end, as the sort does. Before, it filed each member under the new order, which read the sort value of each member and
built a new sorted set. A new predicate after such a change keeps the members from the set of the sort, and reads no
sort value either. The members and their order are as before.

Changed: Fold and FoldByIdentity below a view do not read a change that only reorders the view, such as a sort given a
new order with no edit in the same transaction. Before, such a change reached the fold as a reset, and the fold read
each item of the view and sent a value equal to the one it had. ItemChangesStream still reports the change.

3.1.0

Requires SodaFlow.Core 6.x, which ships in the same release.

ItemChange.IsReset is public. It tells a fold written by hand over ItemChangesStream that the change rebuilt the stage.
The fold then reads each key of NewStates, and not only Added and Removed. A reset puts a key in Added only when the
view did not hold it before. Thus, a key that stays in the view, and that an edit replaced with a new item in the same
transaction, is in NewStates alone, with a new identity. A fold that reads only Added and Removed misses that
replacement, and its total stays wrong, also after later changes of that key. A view can also name one key in Added and
in Removed, for a replacement or for a key that moves through a window. NewStates then has that key, and a fold must not
count its removal. FoldByIdentity already read the flag. A fold written outside this package could not.

Changed: code that gives a null argument to ReactiveCollection.Create, to a KeyOrder factory or Then method, or to
CollectionEdit now gets ArgumentNullException at the call. On 3.0.0, many of those calls kept the null, and failed only
when the collection used it. Others threw NullReferenceException from inside SodaFlow. A null list of initial items to
Create threw when the collection was built. A null editStreams array threw ArgumentNullException that named collection,
and it now names editStreams. Each public member of this package now throws ArgumentNullException at the call when a
reference argument that must not be null is null, and the exception names that argument. Code that gives no null
argument runs as before. A key, identity, or state, whose type is a type parameter, can still be null where it could
before. A null element of a list, such as a null item or a null stream, is not checked.

Changed: an edit that changes many keys in one transaction allocates less. In 3.0.0, the root kept a set of each key
that an edit updated, to find two updates of one key in two spellings under the comparer of the collection. It now
finds them with the states that the edit already holds, and keeps a set only for a key that the same edit adds and
then updates. A filter that rebuilds its view after many changes kept a list of each key that failed, which grew to
the size of its upstream when no key passed. It now keeps a list of at most 8,192 failed keys and only the positions of
the others, as a short list or as one bit for each key, and gives an empty view at once when no key passes. In the
Accounts sample, a drain of 25,335 accounts out of 100,000 allocated 15.3 MB, against 12.1 MB on 2.0.0. It now
allocates 12.2 MB, 1.3 percent more than 2.0.0.

Changed: a reset of a view costs less where many per-key cells are on the view. A reset that only changes the order,
such as a new direction of a sort, changes the value of no cell, and it no longer visits each key with a cell. A reset
that changes the members, such as a page turn or a new filter criteria, visits only the keys that the view held before
and after it, where those are at most half the keys with a cell. On .NET 10, a new direction of a sort of 10,000 items
with 1,000 state cells takes 1.3 µs where it took 153 µs, and a page turn of fifty with 500 state cells takes 62 µs
where it took 111 µs. What a cell fires is unchanged.

Changed: after a change of direction on a sort, a read of one position through the sort looks for the items that share
the sort value of that position. That search now reads the neighbors of the position, and finds each end of a longer run
of such items with one lookup in the sorted set, where it did a binary search over the whole collection. A Take or Slice
below such a sort reads each position of its window at each edit that moves a key and at each page turn. On .NET 10,
with a Slice of 50 below a sort of 10,000 items, a page turn takes 9.8 µs where it took 68 µs, and an edit takes 20 µs
where it took 101 µs. At 160,000 items, a page turn takes 17 µs where it took 172 µs. Where the items have only ten
distinct sort values, a page turn takes 17 µs where it took 66 µs at 10,000 items, and 28 µs where it took 155 µs at
160,000. What each stage holds and fires is unchanged.

Changed: the package does not depend on System.ValueTuple. The ValueTuple types are part of every framework
that this package targets, and on each of them the System.ValueTuple package gives only an empty marker.

An application on .NET Framework 4.6.2 to 4.7 now gets System.ValueTuple.dll from the .NET Standard support files
of the .NET SDK, and not from the System.ValueTuple package. Most applications do nothing about this. If the
app.config of the application has a binding redirect for System.ValueTuple that was written by hand, remove the
redirect, or add a reference to version 4.6.2 of the System.ValueTuple package to the application.

Fixed: a Filter or another view below a SortBy could put a key in the wrong position. When an edit changed the sort
value of a key and did not move it, a view that was then built below the sort, or that built again for a new criteria,
used the sort value from before the edit. A key that arrived after that took its position from the old value. Now such
a view takes the current sort values of the view above it.

Changed: each count that this package keeps throws OverflowException when it passes the largest value of a long,
where it went back to the smallest value. After that wrap, an order by arrival put each new key first. No process gets
near this limit.

Fixed: when a view built again, the IdentityCell, StateCell, and ItemCell of each key in the view fired, also for a key
that the view kept with the same identity and state. A new order, a new page of a Slice, or an edit that moves many keys
builds a view again. Now those cells fire only for a key that enters the view, leaves it, or has an identity or a state
that is not equal to the one before. The default equality comparer of each type decides, also in a collection that has
its own key equality comparer. Thus, a record or a value type compares by value, and a class that does not override
Equals compares by reference.

Fixed: on a view, the IdentityCell, StateCell, and ItemCell of a key that one change removed and inserted again fired,
also when the key stayed in the view with an equal identity and state. The window of a Take or a Slice reports such a
removal and insert for each key from the first position that moves, at an add or a removal above the window or at an
edit that moves a key inside it, and a view below the window gets the same operations. An edit that replaces an item
reaches a view in the same way. Now each of those cells fires only when the part that it reads is not equal to the one
before, as at a rebuild: the identity for IdentityCell, the state for StateCell, and either of the two for ItemCell. On
the collection itself, the cells of a replaced item fire as before. KeyChangesStream reports the same operations as
before.

Changed: ReactiveCollection.Create with a cell of initial items starts from the committed value of the cell, as a Hold
from Sample does. Before, the transaction that built the collection read the cell at its end, so the items of a send to
the cell in that transaction were in the collection. Now those items reach the collection only through an edit stream,
such as one made from the Updates of the cell.

3.0.0

Requires SodaFlow.Core 6.x, which ships in the same release.

Upgrading from an earlier major version: https://morsecode-software.github.io/SodaFlow/docs/upgrading.html lists each
change to make, for this package and the others.

The major version is for that move: a consumer that moves to this version moves to that SodaFlow.Core, whose SampleLazy
and HoldLazy changed shape. In that release, a per-key cell made during a transaction that then fails no longer keeps an
item from the snapshot the failure discarded, which the cache of per-key cells made visible: the cell stayed cached, and
each later reader saw the phantom item until that key changed again. The seed of the root snapshot now builds its state
inside the function that SodaFlow can run again after such a failure.

BREAKING: an order that is given no comparer compares a string by ordinal, with StringComparer.Ordinal, where it used
Comparer<string>.Default, which reads the culture of the calling thread at each call. This holds for the sort value and
for the key, in KeyOrder.By, ByDescending, ByIdentity, ByIdentityDescending, ByKey, ByKeyDescending, and the ThenBy
family. A sorted view keeps its keys in a tree, so a view built on a thread with one culture and edited from a thread
with another was searched in an order it was not filed in: the edit threw, or the key was filed a second time. Each
other type still compares with Comparer<T>.Default. For the order of a culture, pass one comparer instance, such as a
StringComparer.Create(culture, ignoreCase) kept in a field. A tuple or a record that holds a string still compares it
with the culture, so give such an order a comparer too.

BREAKING: the eviction callback of a projection (MappedItems, from Map) runs after the transaction that evicted the
object, with no transaction open, where it ran inside the projection, in a function of the graph. A transaction that
failed after its projection had already evicted: the items kept the list from before, with an object that the callback
had released, until the keys changed again. Now a failed transaction evicts no object that the items hold. The callback
can send, and each send is a transaction of its own, where a send at an eviction threw and failed the edit. A callback
that throws no longer fails the edit that evicted the object: the edit commits, the callbacks after it still run, and
the exception comes out of the call that opened the transaction. At a disposal the callbacks also run after the
transaction of the disposal, where they ran inside it and a send from one joined it.

BREAKING: an order by a value that is given no key comparer breaks a tie by arrival, where it compared the two keys
with the default comparer of the key type. This holds for KeyOrder.By, ByDescending, ByIdentity, and
ByIdentityDescending with one argument, and for each order that ThenBy makes from one of them. Two keys with equal sort
values stay in the sequence of their arrival, in each direction, as a stable sort keeps them, and a key that an edit
removes and then adds is a new arrival. Such an order compares no two keys, thus the type of the keys needs no order.
Before, a key type that implements no comparison threw at the first tie of two sort values, in the transaction of an
edit. The order of tied keys changes for code that relied on key order: give such an order a keyComparer, which keeps
the key as the last level.

BREAKING: Take(int) and Slice(int, int) throw ArgumentOutOfRangeException for a negative count or offset, where before
they clamped it to zero and gave an empty or shifted view with nothing to show for the error. A negative constant is
almost always an arithmetic slip in the caller, and the view is built where the slip is. The Cell<int> overloads still
clamp, because a throw there would fail whichever transaction moved the cell; the documentation now says so. An offset
past the end still gives an empty page on both.

BREAKING: two adds of one key in one transaction throw InvalidOperationException, whether they come in one edit or from
two edit streams. Before, both were accepted: the add that the merge of the edit streams put last won, and the arrival
counter skipped a number. SodaFlow gives no sequence to that merge, and the collection already refused every other edit
whose result depends on it, such as two updates of one key. A remove and an add of one key in one transaction is still a
re-key, as before. For the same reason, two updates of one key now throw when the collection's key comparer makes their
keys one, as "a" and "A" are under StringComparer.OrdinalIgnoreCase; before, they composed in the order of the merge.
The check for two adds comes before the check for a key already in the store, so a remove and two adds of a key in the
store now report the two adds and not that the key already exists.

BREAKING: ReactiveCollection.Create, the form that takes the key from the identity, names its initial contents
initialItems, as the selector form does, where it named them initialEntries. A call that gives the argument by name must
use initialItems.

BREAKING: Item<TIdentity, TState> is a sealed record. Two items are equal when their identities and their states are
equal, each with its default equality comparer, where before each item equaled only itself. ToString shows the two
parts, and Deconstruct gives them. Thus, ItemCell(key).Calm() skips an edit that leaves the item equal. Code that keeps
items in a set or a dictionary, or that compares them, now compares their parts.

Added: KeyOrder.By and KeyOrder.ByIdentity with a selector, a sortComparer, and a direction, and no keyComparer. They
break a tie by arrival.

Changed: KeyOrder.ByKey and ByKeyDescending with no comparer throw InvalidOperationException at the call for a key type
that implements neither IComparable<TKey> nor IComparable, and the message names the type. Before, the default
comparer threw at the first comparison of two keys, in the transaction that built the view or edited it.

Fixed: a disposal of a projection whose eviction callback throws releases every object once and leaves the projection
released. Before, the throw left every object in the cache, the projection ran again at the next change of the keys,
and a second disposal called the callback again for the first objects. The exception comes out of Dispose after the
last callback, and two or more come out in an AggregateException.

Fixed: under a key comparer that makes several spellings one key, such as StringComparer.OrdinalIgnoreCase, an update or
a removal that named a key in a spelling other than the one its item arrived with carried the spelling of the edit. The
identity map kept the spelling of the arrival, but the state map, the item change, the operations of each view, and the
keys of a sort view after a move took the spelling of the edit. The two maps of one snapshot then disagreed, and a sort
built afresh gave a different string from the sort already built. A lookup through the comparer of the collection could
not tell the difference, and no value was ever wrong. Now each key that an update or a removal names takes the spelling
that the store already has. An update of a key that the same edit adds keeps the spelling of that add, because the add
is the arrival. A replace, which is a remove and an add of one key in one transaction, is an arrival too, and its new
item keeps the spelling of the add. But the removal of the old item also took the spelling of the add, in the operations
of the root and of each view and in the Removed of each view's item change, so a consumer that kept the key it got with
the insert could not match it. The removal now names the spelling of the item that leaves.

Fixed: disposing a MappedItems did not stop the projection. Dispose released every object the projection held and
emptied its cache, but Items was still a map of the keys, so the next change of the keys ran the projection again for
every key in the view and kept the new objects where nothing would release them. A list still bound to Items, such as a
view that outlives its view model, went on rebuilding rows for a view model that was gone. Now the projection never runs
after Dispose, and Items becomes empty in the transaction of the Dispose, so a list still bound to it shows nothing that
was released. Dispose also runs in a transaction, the open one or a new one, where before it cleared the caches with no
lock while a transaction on another thread could be changing them. The eviction callback for the objects it releases
therefore runs inside that transaction, so a send it makes joins that transaction rather than starting one of its own. A
Dispose inside a callback, such as a listener, a map, or the eviction callback of another projection, empties Items in
the transaction just after it instead, because a callback cannot send into its own transaction; until then Items still
holds the released objects. That transaction runs before the transaction lock is released, so a transaction on another
thread never sees them. A Dispose whose transaction fails also empties Items after the failure, where it would otherwise
keep the released objects for good; there a transaction on another thread can run first.

Fixed: the cache of per-key cells compares keys as the collection does. It used the default comparer, so on a collection
keyed with a comparer such as StringComparer.OrdinalIgnoreCase, a key asked for in two spellings got two cells, each
with its own node chain and subscription; both were correct, but the sharing the cache exists to give was lost between
the spellings. One key now gives one cell, on the collection and on each view of it.

Added: ReactiveCollection.Create, the form that takes the key from an identity that implements IIdentity<TKey>, has an
overload with an IEqualityComparer<TKey> before the initial items. The selector forms already had one; the identity
form had the default comparer only, so an identity that carries its own key forced strict equality on it.

Added: the same identity form has two overloads that take the initial items as a Cell<IEnumerable<Item<TIdentity,
TState>>>, with and without a comparer, as the selector form already did. The transaction that builds the collection
samples the cell at its close.

Fixed: a request for a per-key cell from outside a transaction could deadlock with a request from inside one. StateCell,
IdentityCell, and ItemCell took the gate of their cache first and, on a miss, the transaction lock inside the creation
of the cell. A projection that runs in a transaction, such as every row that MappedItems builds, holds the transaction
lock and then waits for the gate. A UI thread asking for a row's cell while an edit propagated on another thread could
stop both threads for good. A miss now takes the transaction lock first and the gate inside it, and looks the cache up
again under both locks, so one key still gets one cell. A hit takes only the gate, as before, and opens no transaction.

Fixed: making a cell for each key of a large collection took time that grew with the square of the number of keys. Each
cell is kept in a weak cache, and once that cache held 64 entries, every add first swept all of it for cells the garbage
collector had removed. With every cell still in use, the sweep found nothing and ran again on the next add. The cache
now sweeps again only after it has doubled in size since its last sweep, so on average the sweeps cost the same for each
add however large the cache gets. A cell the garbage collector removed still leaves the cache at the next sweep. With
every cell kept, the cells for 10,000 keys took 127 ms where they took 449 ms on .NET 10.

Fixed: Fold and FoldByIdentity read the store when they were built. A collection made from a cell takes its first items
when the transaction that builds it closes. A fold built in that same transaction forced those items early, with the
value that the cell had before the transaction, and the collection kept that stale value as its content. In a loop,
where the cell has no value until the loop closes, the call threw InvalidOperationException. The first value of a fold
is now a lazy sample of the store, as each other reader of the store already was. The fold and the collection get the
items of the cell at the close, and a fold built in a loop that seeds the collection works. A fold built from a
collection that already has its items gives the same values as before, also with an edit in the same transaction.

Changed: the per-key cell caches are keyed by the projection that fills them, not by the projected type alone. What the
language packages return is unchanged. Only the internal surface moved, so SodaFlow.Collections and
SodaFlow.FSharp.Collections need this version of the core, which their dependency range gives them.

Changed: a change of a collection or a view now reaches only the per-key cells of the keys it names. Each per-key cell,
from StateCell, IdentityCell, and ItemCell, was a filter on the whole change stream of its collection or view, so an
edit of one row cost in proportion to the number of cells, observed or only held, and live or waiting for the garbage
collector. Each collection and each view stage now has one router, made with its first per-key cell, which listens once
on the change stream and keeps the per-key streams of each key weakly. A change visits only the keys it names, a view
reset visits all of them, and a cell that nothing holds any more is skipped before the garbage collector reclaims it. A
per-key cell made later in a transaction that already changed still gets that change. What a cell fires is unchanged.
Within one transaction, cells of different keys now fire in the order of the keys in the change rather than in the order
the cells were made, which nothing defined. One edit of one key of a collection of 10,000 items takes 1.6 to 1.8 µs on
.NET 10 with 100, 1,000, or 10,000 state cells on it, where it took 7.2 µs, 61 µs, and 0.75 to 0.79 ms. The router costs
something when a cell is made: a state cell allocates 90 to 125 bytes more, and a collection with a state cell for each
of 10,000 keys takes 8 to 22 percent more time to build on .NET 10.

A per-key cell costs less. Each cell, from StateCell, IdentityCell, and ItemCell on a collection or a view, builds one
node fewer and allocates about 930 bytes less, which is 23 percent of what it allocated. A separate change makes a cell
allocate about 310 bytes less to make, and a request that finds the cell in the cache now allocates nothing. What a cell
fires is unchanged. An edit of many keys in one transaction, with many per-key cells on a view, no longer costs every
cell a scan of every operation: an edit of 1,000 keys through a filter with 100 state cells on it takes 731 µs where it
took 868 µs on .NET 10, against 690 µs for the same cells on the collection.

An edit and a view stage cost less. The edit streams of a collection merge through the one node that a list merge gets
in SodaFlow.Core 6.0.0, and edits from several streams in one transaction still combine in the order of the streams: on
.NET 10, an edit through the first of 1, 2, 8, and 32 edit streams took 1.71, 1.95, 3.12, and 7.92 µs before and 1.51,
1.65, 1.70, and 1.67 µs after. A view stage, which is what Filter, SortBy, Take, and the other view operations build, is
made of two nodes fewer and allocates about 3.5 KB less, 16 percent of what it allocated, and a change crosses two fewer
nodes on its way through it. What a stage fires is unchanged.

A sort costs less. A change of direction on a sort no longer copies the sorted set: the stage reads the set it holds
from its end, and the key still breaks a tie in ascending order in both directions. A read of one position through that
view costs O(log² n) rather than O(log n), a read of all the keys stays O(n), and an edit after the change allocates
what it allocated before plus one small object. A Take or Slice below the sort reads its window through the view at each
edit that moves a key and at each page turn, so there an edit and a page turn take several times as long as below a sort
built in that direction, until the sort builds its set again. On a collection of 100,000 items on .NET 10, the toggle
took 13.3 ms and allocated 6.7 MB before, and takes 2.1 µs and 4.2 KB after. An update under a sort that reads the state
adds the key once at its new sort value, where it removed the key and added it again, and copies nothing when the
comparer finds that value equal to the one filed: with 10,000 items on .NET 10, an edit that does not move the key took
5.2 to 5.7 µs and 7.7 KB before and takes 3.7 to 4.1 µs and 4.8 KB after.

An order with more than one level now takes the same path when every level changes direction, and setting such an order
again is now a no-op. Before, two orders built with `ThenBy` were never recognized as the same order or as each other's
reverse, because the combined comparer was a new instance at each construction, so a toggle of every level sorted every
key again and a repeat of an equal order rebuilt the stage. An order now keeps the selector, the comparer, and the
direction of each level and compares them level by level: all the same is the same order, all opposite is the reverse,
and anything else, such as one level of two flipped, is a different order and builds again, as it must, because keys
tied on the first level keep their second-level sequence. On a two-level order over 100,000 items, the toggle took 84.5
ms and allocated 13.7 MB before and takes 2.3 µs and 4.2 KB after on .NET 10.

A change of the criteria of a filter costs less. A filter finds the keys that change sides before it edits its key set.
A filter that builds its set again takes the entries of the stage above, and makes no entry of its own. A sort below a
filter keeps its list at a reset from the filter, in a transaction that edited no item. Each reports what it reported
before: up to a limit of 1,000 keys, or a tenth of the keys that the stage holds, one operation for each key that
changed sides, and over the limit a reset. On .NET 10, through Filter on 10,000 items, a change of criteria that moves a
quarter of the keys took 14.4 ms and 5,505 KB, and takes 10.3 ms and 2,484 KB with the first of these changes; with the
second, it took 10.6 ms and 2,484 KB, and takes 4.0 ms and 225 KB. The README of the benchmarks project in the
repository gives every measurement behind these paragraphs.

Added: a net8.0 build, beside the net472, net6.0, and netstandard2.0 builds. It compiles the same source. A project on
.NET 8 or later now takes it in place of the net6.0 build, and a project on .NET 6 or .NET 7 still takes the net6.0
build.

Added: the net8.0 build is marked as compatible with trimming and native AOT. The build of the package runs the trim,
AOT, and single-file analyzers on it and fails on a report. The assembly carries the metadata IsTrimmable and
IsAotCompatible, so an app that trims only the assemblies so marked, with TrimMode partial, now trims this one too. The
net472, net6.0, and netstandard2.0 builds are not marked, because the SDK has no such analyzers for them. The analyzers
cannot see a generic type that nests in itself, which the native AOT compiler stops at a depth and reports as IL3054. So
the build of the repository also publishes an app with native AOT, with each warning as an error, and runs it. The app
sorts a collection with one to seven levels.

Fixed: an order with more than one level made a deeper generic type at each level, because each ThenBy put the sort
value in one more pair. The native AOT compiler makes the code of each generic type before the app runs, and it stops at
a depth. An app that called ThenBy one time got six IL3054 warnings at its native AOT publish. The compiler made the
orders of up to five levels, so by the text of the warning an order with six levels or more throws in such an app. An
order with two levels still holds a pair of the two sort value types and boxes nothing. An order with three levels or
more now holds each sort value as an object, so its type is the same at each count of levels. A level whose sort value
is a value type boxes it one time for each key that the order sorts, and a comparison allocates nothing. On an order of
three levels of which two are int levels, a sort of the full set of 100,000 keys allocates 23.4 MB where it allocated
15.6 MB, and takes 153 ms where it took 125 ms on .NET 10. A state edit that moves one key did not change, and orders
with one level and with two levels did not change.

The pair has a cost at a native AOT publish, and only there. The compiler cannot know which two levels meet at run time,
so it makes one pair type for each sort value type of the app with each type that the app gives to ThenBy. The reference
types share one form. Each value type counts, and each enum and each nullable type is one. In the compiler step of the
publish, with more value types as sort values: 5.3 s with 6, 13.3 s with 12, 35.4 s with 20, 91 s with 30, and 398 s
with 50. With no pair, that step takes 3.5 s. A selector that returns an int for an enum makes that level an int level,
which lowers the count. An order of three levels or more adds no type. An app on the JIT has no such cost.

Added: each assembly in the package carries its PDB, with Source Link to the commit on GitHub. A debugger can step into
the source with no symbol server, and a stack trace on .NET shows line numbers. The package has a readme, and its
metadata gives the URL of the repository.

Fixed: each dependency on a package of this repository now ends its range before the prereleases of the next major, as
in [6.0.0, 7.0.0-0.0), where it ended at the next major, as in [6.0.0, 7.0.0). NuGet sorts a prerelease such as 7.0.0-rc.1
before 7.0.0, so the old range let a restore take a prerelease of the next major with no warning. Such a restore now
gives NU1608, as a restore of the next major itself does. The bound is a SemVer 2.0.0 version, thus the package needs
NuGet 4.3.0 or later.

Changed: on a view, TryGetValue of Identities and TryGetState of States give the default value for a key that is out of
the view, with false. They gave the value from the store, with false. A caller that reads the value only after true sees
no change. The XMLDoc of CollectionViewChange and the page on reactive collections now say that on a view, Before and
After hold the items of that view, and the delta helper on that page counts a key that is on one side only.

2.0.0

Adds the fold of a collection, which CollectionFoldUtility.FoldImpl gives to each language surface. A total, a count of
a view, or an average had no operation here, thus each caller wrote the delta of a change by hand. The fold takes a
group: a function that reads the identity and the state of one item, a zero, an add, and a subtract. Each change carries
the states before it and the states after it, thus the fold removes the previous value of each key that the change names
and adds the new one. The cost of an edit is the count of the keys in that edit.

CollectionFoldUtility.FoldByIdentityImpl gives the fold of the identities. It reads only the item changes that add or
remove a key, and each reset. A reset puts a key in Added only when the view did not have it before, thus it does not
name a key that one edit replaced and that stays in the view. The fold reads each key of a reset for that cause.
ItemChange has an internal IsReset for it, and its constructor takes that value.

A group, and not one combine function, because only an invertible operation can answer an edit with no read of each
item. A sum and a count are groups. A maximum is not one, and this operation cannot give one.

The first value is a read of the store at the construction, thus a caller gives no seed. A view folds its own items,
because the States of a scoped snapshot hold the keys of that view alone. A change from a reset names each key of the
view, thus the fold stays correct at a cost of the size of the view for that one change.

BREAKING: KeyOrder.ByKey (keyComparer) is now ByKey (keyComparer, isDescending), as each other factory that takes a
comparer also names its direction. Add isDescending: false to keep an existing order, or call ByKey () where the
comparer was Comparer<TKey>.Default. Adds ByKey () and ByKeyDescending (), with the default comparer.

BREAKING: MappedItems<TResult> is a sealed class, where it was a readonly struct, as the status of MapAsync is. A struct
with a Dispose is a handle that each copy duplicates, and its default value threw at a disposal. Source that reads Items
and calls Dispose needs no edit. Anything compiled against 1.x does, because a struct and a class are not the same type
to the runtime. default (MappedItems<T>) is null now. A second Dispose never releases an object that the first one
released.

BREAKING for the two language surfaces: SortByKeyImpl takes the direction, and FilterByIdentityImpl takes a cell of the
predicate in place of the predicate. A SodaFlow.Collections or SodaFlow.FSharp.Collections built against 1.x does not
run against this; take the 2.x of each with it.

Adds the internal members that the two language surfaces need for ItemCell:
ItemCellImpl and CreateItemCell on ReactiveCollection, and the projection for one item on an item change and on a view
change.

Fixed: the stage of a slice lost an edit to a key that kept its position in the window. The stage compares the window
before a change with the window after it, and it gave only a ViewUpdate to a key that the comparison found in both. A
ViewMove from a sort above carries a new state, and a replacement arrives as a ViewRemove and a ViewInsert. The stage
now gives a ViewUpdate for the first, and a ViewRemove and a ViewInsert at the same index for the second.

Requires SodaFlow.Core 5.x, which ships in the same release.

1.0.1

Adds the package icon that nuget.org shows beside this package. No source file changed since 1.0.0.

Every package here ships this release together, so the dependency versions move with it.

1.0.0

First release.

Requires SodaFlow.Core 4.0.1 or later, and nothing else from this repository. 4.0.1 is the release that grants this
assembly access to the core's internals, which it reaches throughout; against 4.0.0 it builds from source but throws
MethodAccessException at run time, so the dependency floor is 4.0.1 rather than 4.0.0.

StateMap exposes Pairs as well as Keys, for anything that reads the whole collection - a total, an average, a count.
Iterating Keys and looking up each one answers the same question and costs an O(log n) search per item; on a hundred
thousand items that measured three times slower.

OrderedKeys and StateMap are abstract classes with internal constructors rather than interfaces, so what a snapshot
answers with is closed: one storage strategy and one filtered face of it, and two kinds of key set. What builds the next
version of either is not on them - that is the protocol between stages, and a version built by anyone else would be one
the collection had never heard of. The Create overloads that took a state map are gone with it, since nothing outside
could supply one.

IIdentity is the one interface left, and it is the one meant to be implemented:
say an identity carries its own key and Create will take it from there.

There is no optional type in this API. Lookups are TryGetItem, TryGetState and TryGetNewState, and IndexOf answers -1,
so that each language surface can put its own optional type on top - Maybe in SodaFlow.Collections, option in
SodaFlow.FSharp.Collections - and neither pays for the other's.

---

About this package

The engine behind SodaFlow.Collections and SodaFlow.FSharp.Collections. It declares the types a consumer holds - Item,
CollectionSnapshot, ItemChange, CollectionEdit, StateMap, OrderedKeys, KeyOrder, CollectionViewChange and the
ViewOperation hierarchy - along with ReactiveCollection itself and the view chain the language wrappers expose.

Install one of those two rather than this. On its own this package gives you types whose operations are internal,
reached only through the wrappers.

Full notes: https://github.com/MorseCode-Software/SodaFlow/releases
