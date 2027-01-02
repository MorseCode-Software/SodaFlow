3.2.0

Requires SodaFlow.Collections.Core 3.2.0 or later, SodaFlow 6.2.0 or later, and SodaFlow.Functional 4.x, which ship in
the same release. OrderedFold, OrderedFoldByIdentity, CountCell, and CreateMultipleSelection call members that
SodaFlow.Collections.Core 3.2.0 adds. CreateSingleSelection gives the SingleSelection of SodaFlow 6.2.0.

Added: UnorderedFold and UnorderedFoldByIdentity. They are the new names of Fold and FoldByIdentity, and give the same
cells. The new names say that these folds do not follow the order of a view. (#519)

Added: OrderedFold and OrderedFoldByIdentity. They combine the values of the items of a view in the order of the view,
with one function that must be associative and need not be commutative. A maximum, a minimum, the first item that
matches, and text in the order of a view are examples. An edit costs about log n calls of the function. (#549)

Added: CountCell(), a cell of the number of items that fires only when the number changes. (#558)

Added: CreateMultipleSelection makes a selection of several items of a collection by their keys, such as the selected
rows of a grid. An item that leaves the collection leaves the selection in the same transaction. IsSelectedCell gives a
cell for one key, and Selected gives the selected items as a view, for example for a total of the selected rows. (#641)

Added: CreateSingleSelection makes a selection of one item of a collection or of a view by its key. When the item
leaves, the selection becomes empty, or a callback gives the key to select, for example the next row. (#643)

Changed: a Take or a Slice reports only the keys that enter, leave, or move in its window. See
SodaFlow.Collections.Core. (#571)

Changed: the SnapshotCell of a view sends only when the view changes. To hear each edit, listen to the SnapshotCell of
the collection that you edit. See SodaFlow.Collections.Core. (#555)

Changed: a scroll of a Slice or a Take by a few keys reports removals and inserts, and not a reset. See
SodaFlow.Collections.Core. (#654)

Obsolete: Fold and FoldByIdentity. Use UnorderedFold and UnorderedFoldByIdentity, which give the same cells. The next
major version removes the old names. (#599)

3.1.2

Requires SodaFlow.Collections.Core 3.1.2 or later, which ships in the same release, SodaFlow 6.x, and
SodaFlow.Functional 4.x.

Changed: the package requires SodaFlow.Collections.Core 3.1.2 or later. In that version, an update to a state whose
Equals compares only an id reaches each reader, and a sort whose key comparer ranks two different keys equal keeps each
key. After a dispose of the MappedItems of a Map in the function of Lift, Apply, Merge, or SnapshotLatest, the Send no
longer commits its values and then throws. A per-key cell of a view now compares a state or an identity that is a class
by its reference. The notes of SodaFlow.Collections.Core 3.1.2 have the rest. No code has to change.

3.1.1

Requires SodaFlow.Collections.Core 3.1.1 or later, which ships in the same release, SodaFlow 6.x, and SodaFlow.Functional 4.x.

Changed: the package requires SodaFlow.Collections.Core 3.1.1 or later. In that version, a Filter below a sort that
reverses its order reads its members from their end, and does not sort them again. A Fold or a FoldByIdentity below a
view does not read a change that only reorders the view. No code has to change.

3.1.0

Requires SodaFlow.Collections.Core 3.x, SodaFlow 6.x, and SodaFlow.Functional 4.x, which ship in the same release.

This release depends on SodaFlow.Collections.Core 3.1.0 or later, where 3.0.0 took 3.0.0 or later. NuGet takes the
lowest version in the range. Thus, a C# project that installs only this package gets ItemChange.IsReset from this
release on.

Changed: code that gives a null collection, function, comparer, cell, or order to a view, a fold, or a collection
extension method now gets ArgumentNullException at the call. On 3.0.0, some of those calls ran while the view never
needed the null. Others threw NullReferenceException or InvalidOperationException from inside SodaFlow, or failed later,
often at the first change of the collection. Each public member of the views, the folds, and the collection extension
methods now throws ArgumentNullException at the call when a reference argument that must not be null is null, and the
exception names that argument. ReactiveCollection.Create, KeyOrder, and CollectionEdit come from
SodaFlow.Collections.Core, and SodaFlow.Collections.Core 3.1.0 does the same for them. Code that gives no null argument
runs as before. A key, identity, or state, whose type is a type parameter, can still be null where it could before.

Changed: the package does not depend on System.ValueTuple. The ValueTuple types are part of every framework
that this package targets, and on each of them the System.ValueTuple package gives only an empty marker.

An application on .NET Framework 4.6.2 to 4.7 now gets System.ValueTuple.dll from the .NET Standard support files
of the .NET SDK, and not from the System.ValueTuple package. Most applications do nothing about this. If the
app.config of the application has a binding redirect for System.ValueTuple that was written by hand, remove the
redirect, or add a reference to version 4.6.2 of the System.ValueTuple package to the application.

3.0.0

Requires SodaFlow.Collections.Core 3.x, SodaFlow 6.x, and SodaFlow.Functional 4.x, which ship in the same release.

Upgrading from an earlier major version: https://morsecode-software.github.io/SodaFlow/docs/upgrading.html lists each
change to make, for this package and the others.

BREAKING: SortBy, SortByDescending, SortByIdentity, SortByIdentityDescending, SortByKey, and SortByKeyDescending with
no comparer compare a string by ordinal, through SodaFlow.Collections.Core 3.0.0, where they used
Comparer<string>.Default, which reads the culture of the calling thread at each call. This holds for the sort value and
for the key. A view built on a thread with one culture and edited from a thread with another could throw on the edit,
or list a key twice. For the order of a culture, use the overload that takes sortComparer and keyComparer, with one
comparer instance kept in a field.

BREAKING: the onEvicted of Map runs after the transaction that evicted the object, with no transaction open,
through SodaFlow.Collections.Core 3.0.0, where it ran inside that transaction. A transaction that fails evicts no
object that Items holds. onEvicted can send, and each send is a transaction of its own; at a Dispose a send from it no
longer joins the transaction of the Dispose. An onEvicted that throws no longer fails the edit: the edit commits, the
remaining objects are still released, and the exception comes out of the call that made the edit. A Dispose whose
onEvicted throws releases every object once, and the exception comes out of Dispose.

BREAKING: SortBy, SortByDescending, SortByIdentity, and SortByIdentityDescending with no key comparer break a tie by
arrival, through SodaFlow.Collections.Core 3.0.0, where they compared the two keys with the default comparer of the
key type. Two keys with equal sort values stay in the sequence of their arrival, in each direction, and the key type
needs no order. For ties in key order, use the overload that takes a keyComparer. New overloads of SortBy and
SortByIdentity take a sortComparer and a direction, with no keyComparer. SortByKey and SortByKeyDescending with no
comparer throw at the call for a key type that has no order.

BREAKING: Take(int) and Slice(int, int) throw ArgumentOutOfRangeException for a negative count or offset, through
SodaFlow.Collections.Core 3.0.0, where before they clamped it to zero and gave an empty or shifted view with nothing
to show for the error. The Cell<int> overloads still clamp, because a throw there would fail whichever transaction moved
the cell.

BREAKING, through SodaFlow.Collections.Core 3.0.0: ReactiveCollection.Create, the form that takes the key from the
identity, names its initial contents initialItems, where it named them initialEntries. A call that gives the argument by
name must use initialItems.

BREAKING, through SodaFlow.Collections.Core 3.0.0: Item<TIdentity, TState> is a sealed record. Two items are equal when
their identities and their states are equal, so ItemCell(key).Calm() skips an edit that leaves the item equal, where
before each item equaled only itself.

BREAKING: Map has two overloads, where it had one with an optional onEvicted that could be null. One takes no onEvicted,
for a projection whose objects hold nothing to release. The other requires onEvicted, and takes it before
retainedBeyondTheView. A call that gives onEvicted by name compiles as it is, with either overload. A call that gave
onEvicted: null, or default, now goes to the overload that requires a release, and code with nullable annotations warns
on it; drop the argument. A call that gave both arguments by position, as Map(project, limit, release), has to give them
in the new order, Map(project, release, limit), or give them by name. The public surface no longer shows a null for the
release, as the map and mapWith of the F# package already do not. What the two overloads do is what the one did with a
release and without one.

Apart from the two overloads of Map, this package's API does not change. SodaFlow.Collections.Core 3.0.0 brings
SodaFlow.Core 6.0.0, whose SampleLazy and HoldLazy changed shape; that is why this is a major version. In
SodaFlow.Collections.Core 3.0.0, a per-key cell made during a transaction that then fails no longer keeps an item from a
discarded snapshot, a request for a per-key cell from outside a transaction can no longer deadlock with one from inside,
and making a cell for each key of a large collection no longer takes time that grows with the square of the number of
keys. That package's notes have the details.

Changed, through SodaFlow.Collections.Core 3.0.0: an order with three levels or more, from ThenBy and the methods with
it, holds each sort value as an object, where each level made a deeper generic type before. A level whose sort value is
a value type boxes it one time for each key that the order sorts. An order with one level or two levels did not change.
The native AOT compiler stopped at the deeper types, and an app that called ThenBy got IL3054 at its native AOT publish.
That package's notes have the figures.

Fixed, through SodaFlow.Collections.Core 3.0.0: disposing the result of Map now stops the projection. Before, the
next change of the keys built each row in the view again and nothing released those rows. Items now becomes empty in
the transaction of the Dispose, or in the one just after it for a Dispose inside a callback, and the Dispose runs in a
transaction, so it can no longer clear the caches while a transaction on another thread changes them. That package's
notes have the details.

Fixed, through SodaFlow.Collections.Core 3.0.0: Fold and FoldByIdentity built in the same transaction as a collection
made from a cell no longer read the cell early. Before, the collection kept the value of the cell from before the
transaction, and inside a loop that seeded the collection the call threw. That package's notes have the details.

Changed: the public methods of this package no longer carry [MethodImpl(MethodImplOptions.NoInlining)], so the JIT can
inline them into your code. Each is a short method that calls SodaFlow.Collections.Core. The JIT checks the access of an
inlined method as that method sees it, so an internal member that a method reaches does not need the attribute. The
behavior of each method does not change.

Added: a net8.0 build, beside the net472, net6.0, and netstandard2.0 builds. It compiles the same source. A project on
.NET 8 or later now takes it in place of the net6.0 build, and a project on .NET 6 or .NET 7 still takes the net6.0
build.

Added: the net8.0 build is marked as compatible with trimming and native AOT. The build of the package runs the trim,
AOT, and single-file analyzers on it and fails on a report. The assembly carries the metadata IsTrimmable and
IsAotCompatible, so an app that trims only the assemblies so marked, with TrimMode partial, now trims this one too. The
net472, net6.0, and netstandard2.0 builds are not marked, because the SDK has no such analyzers for them.

Added: each assembly in the package carries its PDB, with Source Link to the commit on GitHub. A debugger can step into
the source with no symbol server, and a stack trace on .NET shows line numbers. The package has a readme, and its
metadata gives the URL of the repository.

Fixed: each dependency on a package of this repository now ends its range before the prereleases of the next major, as
in [6.0.0, 7.0.0-0.0), where it ended at the next major, as in [6.0.0, 7.0.0). NuGet sorts a prerelease such as 7.0.0-rc.1
before 7.0.0, so the old range let a restore take a prerelease of the next major with no warning. Such a restore now
gives NU1608, as a restore of the next major itself does. The bound is a SemVer 2.0.0 version, thus the package needs
NuGet 4.3.0 or later.

2.0.0

Adds Fold, an extension method on ReactiveCollection, for a total, a count, or an average that follows the collection.
It takes select, zero, add, and subtract. Each change carries the states before it and the states after it, thus Fold
removes the previous value of each key that the change names and adds the new one. The cost of an edit is the count of
the keys in that edit, and not the count of the items.

Cell<long> total = accounts.Fold (select: static (_, state) => state.Balance, zero: 0L, add: static (a, b) => a + b,
subtract: static (a, b) => a - b);

select takes the identity and the state of an item, as the predicate of Filter and the selector of SortBy do.

Adds FoldByIdentity, to match FilterByIdentity and SortByIdentity. Its select takes the identity alone. An edit of a
state cannot change an identity, thus this fold reads only the changes that add or remove an item. The cell sends no
value at an edit of a state, and that edit costs one test here. A count of the items is the usual example:

Cell<int> count = accounts.FoldByIdentity (select: static _ => 1, zero: 0, add: static (a, b) => a + b, subtract: static
(a, b) => a - b);

A group, and not one combine function, because only an invertible operation can answer an edit with no read of each
item. A sum and a count are groups. A maximum is not one: sort the view and read its first key. The first value is a
read of the store, thus a caller gives no seed. A view folds its own items.

BREAKING: SortByKey (keyComparer) is now SortByKey (keyComparer, isDescending), as each other sort that takes a comparer
also names its direction. Code that passes a comparer stops compiling; add isDescending: false to keep its order, or
call SortByKey () where the comparer was Comparer<TKey>.Default. The same applies to KeyOrder.ByKey (keyComparer), which
is now ByKey (keyComparer, isDescending), in SodaFlow.Collections.Core.

BREAKING: Map answers with a MappedItems<TResult> that is a sealed class, where it was a readonly struct. Source that
reads Items and calls Dispose needs no edit; a recompile does. The notes of SodaFlow.Collections.Core give the details.

Adds SortByKey () and SortByKeyDescending (), with the default comparer, to match SortBy and SortByDescending, and
KeyOrder.ByKey () and ByKeyDescending () to match them. A cell that moves between two key orders with the same comparer
turns the list that the stage holds and does not sort each key again.

Adds ItemCell, which gives the two parts of one item as one optional value. It follows the key as StateCell does, and it
answers for the collection or the view that a caller asks, with the same cache for each key.

Use it for a value that reads the identity and the state together. A lift of IdentityCell against StateCell does the
same work, and it gives two optional values, thus four combinations, of which the store cannot give two: an identity
with no state, and a state with no identity. One cell gives one optional value and removes the two branches that no code
can reach. It also costs one cell and not two cells with a lift above them.

It is not the correct selection for each row. An item holds the state, thus ItemCell sends a value at each edit to the
state of its key. Each value that comes from it is made again at that moment, and that includes a part which reads the
identity alone. Where one binding reads the identity and a different binding reads the state, take the two cells:
IdentityCell sleeps through an edit to the state, and that is what makes it almost free to hold.

Adds two overloads of FilterByIdentity, to match Filter: one that takes a cell of the predicate, and one that takes a
criteria cell and a predicate of the criteria and the identity. A change to the predicate or to the criteria tests each
item again and names what entered and what left. A state edit still does not test the predicate.

Fixed: the documentation of Filter said that a change to the predicate builds the stage again and reports a reset. It
reports the keys that entered and left as inserts and removals, and it builds again and resets only when more keys move
than a list of them is worth.

Fixed: Take and Slice lost an edit to a key that kept its position in the window. A slice compares the window before a
change with the window after it, and it gave only an update to a key that the comparison found in both. A sort above it
reports a key that it files again as a move, and an item that one edit removes and adds again as a removal and an
insert. The slice gave neither of the two, thus a StateCell, an IdentityCell, or a bound row on the window kept the
previous value. A move is now an update below the slice. A replacement is a removal and an insert at the same position,
as the root reports it, because the identity can change.

Requires SodaFlow 5.x, SodaFlow.Collections.Core 2.x and SodaFlow.Functional 3.x. SodaFlow 5.0.0 ships in the same
release, and its own notes list what changed there.

1.0.1

Adds the package icon that nuget.org shows beside this package. No source file changed since 1.0.0.

Every package here ships this release together, so the dependency versions move with it.

1.0.0

First release.

Requires SodaFlow 4.x, SodaFlow.Collections.Core 1.x and SodaFlow.Functional 3.x. Installing this brings the C# API it
extends, so one install gives you the whole surface.

---

About this package

A large keyed collection for cases where the number of items being actively observed is a small fraction of the total -
a hundred thousand accounts behind a list showing twenty rows.

One cell holds the whole snapshot, one stream carries resolved changes, and a per-item observer is a filter over that
stream costing one hash lookup per transaction, independent of collection size. No cell is nested inside another cell's
value, so nothing builds graph nodes inside a fold.

Everything that can change the collection is declared at construction. Create takes the initial contents and every edit
stream; there is no Send, no sink, no method that mutates a live collection.

StateCell (key)      one item, no value while the collection you asked does not hold it - so a filtered view answers for
itself, at the same cost as asking the collection IdentityCell (key)   its immutable half, moving only when that key
enters or leaves the collection you asked - so a view answers for itself here too, and a state edit never wakes one
ShapeCell fires on count or key change only SnapshotCell the whole store, on every change KeysCell the keys in order,
moving only when membership or order does - a state edit that moves no key leaves it KeyChangesStream how the keys
moved: positions, no states ItemChangesStream how the items changed: states, no positions

The last two are a pair rather than one thing in two shapes. Bind a list to the first, because a list has to know where
a row went; fold the second for a total or an average, because it names what changed and so costs what changed rather
than what the collection holds.

A view is a collection, not a handle on one. Filter, SortBy and the rest take a ReactiveCollection and return one, and
what comes back answers for itself: its keys, its changes, its snapshot, its items and its per-item cells all hold what
it holds and nothing else. Nothing on it leads back to what it came from.

There is no interface, and that is deliberate: one implementation, not meant to be substituted or mocked, and concrete
so the language surfaces can reach what they need without a cast.

Map ends a chain: one object per key, in order, kept so the same key gives back the same object. It is what a list binds
to - build each row from StateCell and IdentityCell inside the projection and every row follows its own item, so one
edit moves one row rather than rebuilding the list. What it keeps is bounded, counting keys that have left rather than
keys in the view, and it hands back a MappedItems to dispose the way MapAsync hands back a status.

Views chain and stay incremental. Filter, FilterByIdentity, SortBy, SortByDescending, SortByIdentity,
SortByIdentityDescending, SortByKey, Take and Slice each take a ReactiveCollection and return one, the way Where takes
and returns an IEnumerable, and an item seen through two views is literally the same cell.

SortBy also takes a Cell<KeyOrder<TKey, TIdentity, TState>>, which is how a clickable column header is written. An order
carries its own sort value type inside itself, so one cell holds orders sorting by an int and by a string alike, while
the sort key stays a real generic parameter down to the comparer. Build them with the factories on KeyOrder - By,
ByDescending, ByIdentity, ByIdentityDescending and ByKey - which mirror those sorts one for one.

An order can have more than one level. ThenBy, ThenByDescending, ThenByIdentity and ThenByIdentityDescending refine an
order with a level that decides only between keys it ranks equal, each level in its own direction and with its own sort
value type, so nothing is boxed. SortBy takes a KeyOrder directly as well as in a cell, which is how a multi-level sort
that never changes is written.

A collection keeps its items in the order they arrived rather than sorting them by key: initial items in the order they
were enumerated, additions at the end, and a key removed and added back is a new arrival. Keys are never compared, so
TKey needs no order of its own. SortByKey still orders by key, and SortByArrival and KeyOrder.ByArrival take a sorted
view back to arrival order.

Slice (offset, limit) is the paging window, and Take is the case of it that starts at zero. There is no Skip: a window
with both ends is bounded, which is what keeps the stage at O (limit) per transaction.

An identity that implements IIdentity<TKey> carries its own key, and ReactiveCollection.Create - on the non-generic
companion - takes it from there rather than asking for a selector. Optional; the selector overloads remain.

collection.SortByDescending ((_, s) => s.Balance)
.Filter ((_, s) => !s.IsFrozen)
.Take (10)

Full notes: https://github.com/MorseCode-Software/SodaFlow/releases
