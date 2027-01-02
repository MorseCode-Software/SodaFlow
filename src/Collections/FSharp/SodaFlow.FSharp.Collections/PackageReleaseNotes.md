3.2.0

Requires SodaFlow.Collections.Core 3.2.0 or later and SodaFlow.FSharp 6.2.0 or later, which ship in the same release.
orderedFold, orderedFoldByIdentity, countCell, the set edits, createMultipleSelection, and selected call members that
SodaFlow.Collections.Core 3.2.0 adds. createSingleSelection and createSingleSelectionWith give the SingleSelection of
SodaFlow.FSharp 6.2.0.

Added: unorderedFold and unorderedFoldByIdentity. They are the new names of fold and foldByIdentity, and give the same
cells. (#519)

Added: orderedFold and orderedFoldByIdentity. They combine the values of the items of a view in the order of the view,
with one function that must be associative and need not be commutative. (#549)

Added: Collections.countCell, a cell of the number of items that fires only when the number changes. (#558)

Added: setEdit, setContentsEdit, fromSets, and fromContents, and the forms with an identity comparer, setEditWith,
setContentsEditWith, fromSetsWith, and fromContentsWith. (#570)

Added: createMultipleSelection and selected do the same as CreateMultipleSelection and Selected of SodaFlow.Collections.
(#641)

Added: createSingleSelection and createSingleSelectionWith do the same as CreateSingleSelection of SodaFlow.Collections.
(#643)

Changed: a Take or a Slice reports only the keys that enter, leave, or move in its window. See
SodaFlow.Collections.Core. (#571)

Changed: the snapshotCell of a view sends only when the view changes. To hear each edit, listen to the snapshotCell of
the collection that you edit. See SodaFlow.Collections.Core. (#555)

Changed: a scroll of a sliceC or a takeC by a few keys reports removals and inserts, and not a reset. See
SodaFlow.Collections.Core. (#654)

Obsolete: fold and foldByIdentity. Use unorderedFold and unorderedFoldByIdentity, which give the same cells. The next
major version removes the old names. (#599)

3.1.2

Requires SodaFlow.Collections.Core 3.1.2 or later, which ships in the same release, and SodaFlow.FSharp 6.x.

Changed: the package requires SodaFlow.Collections.Core 3.1.2 or later. In that version, an update to a state whose
Equals compares only an id reaches each reader, and a sort whose key comparer ranks two different keys equal keeps each
key. After a dispose of the mapped items of a map in the function of lift, apply, merge, or snapshotLatest, the send no
longer commits its values and then throws. A per-key cell of a view now compares a state or an identity that is a class
by its reference. The notes of SodaFlow.Collections.Core 3.1.2 have the rest. No code has to change.

3.1.1

Requires SodaFlow.Collections.Core 3.1.1 or later, which ships in the same release, and SodaFlow.FSharp 6.x.

Changed: the package requires SodaFlow.Collections.Core 3.1.1 or later. In that version, a filter below a sort that
reverses its order reads its members from their end, and does not sort them again. A fold below a view does not read
a change that only reorders the view. No code has to change.

3.1.0

Requires SodaFlow.Collections.Core 3.x and SodaFlow.FSharp 6.x, as 3.0.0 did.

Added:

- filterCriteriaC and filterByIdentityCriteriaC take a cell of criteria and a predicate that reads the criteria and the
  item, as the C# Filter and FilterByIdentity overloads with a Cell<TCriteria> do. filterC and filterByIdentityC need a
  cell of the predicate itself, thus the caller had to map the criteria cell to a function.
- mapRetaining sets the number of keys that left to keep objects for, with no callback at a removal, as the C# Map
  overload with retainedBeyondTheView alone does. Until now, only mapWith set that number, and it also needed onEvicted.
- The active pattern (|ViewInsert|ViewRemove|ViewMove|ViewUpdate|) names the kind of an operation of keyChangesStream,
  with its key and its positions. A match on the four cases is complete, where a match on the types needs a case for
  other types.

Changed:

- createC, createWithC, createByIdentityC, and createByIdentityWithC start from the committed value of the cell, as
  hold from Cell.sample does. Before, the transaction that built the collection read the cell at its end, so the items of
  a send to the cell in that transaction were in the collection. Now those items reach the collection only through an
  edit stream, such as one made from Cell.updates of the cell.

3.0.0

Requires SodaFlow.Collections.Core 3.x and SodaFlow.FSharp 6.x, which ship in the same release.

Upgrading from an earlier major version: https://morsecode-software.github.io/SodaFlow/docs/upgrading.html lists each
change to make, for this package and the others.

BREAKING: the module moves from SodaFlow.Collections to SodaFlow.FSharp.Collections, the name of this package, so open
SodaFlow.FSharp.Collections to call create, sortBy, filter, and the rest. The types of SodaFlow.Collections.Core, such
as Item<'TIdentity, 'TState> and CollectionEdit<'TKey, 'TIdentity, 'TState>, stay in SodaFlow.Collections, where open
SodaFlow.Collections also reached the module before, so a file that names one of them opens both. With this, a C#
project that sees this package and SodaFlow.Collections no longer finds a type with the name of the namespace
SodaFlow.Collections. An F# assembly built on 2.x must be built again.

BREAKING: sortBy, sortByIdentity, sortByKey, orderBy, orderByIdentity, thenBy, thenByIdentity, and the descending form of
each compare a string by ordinal, through SodaFlow.Collections.Core 3.0.0, where they used Comparer<string>.Default,
which reads the culture of the calling thread at each call. This holds for the sort value and for the key. A view
built on a thread with one culture and edited from a thread with another could throw on the edit, or list a key twice.
For the order of a culture, use sortByWith, orderByWith, or thenByWith, with one comparer instance kept in a value.

BREAKING: the onEvicted of mapWith runs after the transaction that evicted the object, with no transaction open,
through SodaFlow.Collections.Core 3.0.0, where it ran inside that transaction. A transaction that fails evicts no
object that the items hold. onEvicted can send, and each send is a transaction of its own; at a Dispose a send from it no
longer joins the transaction of the Dispose. An onEvicted that throws no longer fails the edit: the edit commits, the
remaining objects are still released, and the exception comes out of the call that made the edit. A Dispose whose
onEvicted throws releases every object once, and the exception comes out of Dispose.

BREAKING: sortBy, sortByIdentity, orderBy, orderByIdentity, and the descending form of each break a tie by arrival,
through SodaFlow.Collections.Core 3.0.0, where they compared the two keys with the default comparer of the key type.
Two keys with equal sort values stay in the sequence of their arrival, in each direction, and the key type needs no
order. For ties in key order, use sortByWith or orderByWith with a key comparer. sortByKey and orderByKey, and the
descending form of each, throw at the call for a key type that has no order.

BREAKING: take and slice throw ArgumentOutOfRangeException for a negative count or offset, through
SodaFlow.Collections.Core 3.0.0, where before they clamped it to zero and gave an empty or shifted view with nothing
to show for the error. The takeC and sliceC still clamp, because a throw there would fail whichever transaction moved
the cell.

BREAKING, through SodaFlow.Collections.Core 3.0.0: Item<'TIdentity, 'TState> is a sealed record. Two items are equal
when their identities and their states are equal, so = on two items, and calmC on the cell from itemCell, compare the
parts, where before each item equaled only itself.

Added: sortByComparer, sortByIdentityComparer, orderByComparer, and orderByIdentityComparer, each with a selector, a
comparer for the sort value, and a direction, and no key comparer. Two keys with equal sort values stay in the sequence
of their arrival, as with sortBy, and the key type needs no order. sortByWith and the other functions that end in With
take a key comparer as well.

Added: createWith and createByIdentityWith, each with an IEqualityComparer<'TKey> as its first argument, in the
pipeline order the module uses, so a collection can key on case-insensitive strings or on any other equality. The C#
surface had these overloads and this module did not, so an F# caller had to reach the C# generic class directly, with
a Func around the selector. createByIdentityWith wraps an overload that is new in SodaFlow.Collections.Core 3.0.0. The
1.0.0 notes below name createByIdentityWith as if it shipped then; it did not exist until now.

Added: createC, createWithC, createByIdentityC, and createByIdentityWithC, each the function without the suffix with
the initial contents from a Cell<seq<Item<'TIdentity, 'TState>>> instead of a seq, following the module's convention
that a C suffix names the variant that takes a cell. The transaction that builds the collection samples the cell at
its close. The two identity variants wrap overloads that are new in SodaFlow.Collections.Core 3.0.0.

SodaFlow.Collections.Core 3.0.0 brings SodaFlow.Core 6.0.0, whose SampleLazy and HoldLazy changed shape; that is why
this is a major version. In SodaFlow.Collections.Core 3.0.0, a per-key cell made during a transaction that then fails no
longer keeps an item from a discarded snapshot, a request for a per-key cell from outside a transaction can no longer
deadlock with one from inside, and making a cell for each key of a large collection no longer takes time that grows with
the square of the number of keys. That package's notes have the details.

Changed, through SodaFlow.Collections.Core 3.0.0: an order with three levels or more, from thenBy and the functions with
it, holds each sort value as an object, where each level made a deeper generic type before. A level whose sort value is
a value type boxes it one time for each key that the order sorts. An order with one level or two levels did not change.
That package's notes have the figures.

Fixed, through SodaFlow.Collections.Core 3.0.0: disposing the result of map and mapWith now stops the projection. Before, the
next change of the keys built each row in the view again and nothing released those rows. Items now becomes empty in
the transaction of the Dispose, or in the one just after it for a Dispose inside a callback, and the Dispose runs in a
transaction, so it can no longer clear the caches while a transaction on another thread changes them. That package's
notes have the details.

Fixed, through SodaFlow.Collections.Core 3.0.0: fold and foldByIdentity built in the same transaction as a collection
made from a cell no longer read the cell early. Before, the collection kept the value of the cell from before the
transaction, and inside a loop that seeded the collection the call threw. That package's notes have the details.

Changed: a function of this package that reaches only public members no longer carries
[<MethodImpl(MethodImplOptions.NoInlining)>], so the F# compiler and the JIT can inline it into your code. A function
that reaches a member your code cannot see keeps the attribute, so that the F# compiler never inlines it into your code.
The behavior of each function does not change.

Added: a net8.0 build, beside the net472, net6.0, and netstandard2.0 builds. It compiles the same source. A project on
.NET 8 or later now takes it in place of the net6.0 build, and a project on .NET 6 or .NET 7 still takes the net6.0
build. Unlike the net8.0 builds of the C# packages, it is not marked as compatible with trimming and native AOT. The
analyzers that check that mark do not run on F#, and a native AOT publish that roots the F# packages reports warnings
inside FSharp.Core.

Added: each assembly in the package carries its PDB, with Source Link to the commit on GitHub. A debugger can step into
the source with no symbol server, and a stack trace on .NET shows line numbers. The package has a readme, and its
metadata gives the URL of the repository.

Changed: the package requires FSharp.Core 8.0.100 or later, where it required 11.0.100. An F# project references the
FSharp.Core of its own SDK, so on an SDK before .NET 11 the older requirement was a downgrade: NuGet reported NU1605 as
a warning, the app built, and the first function that needs FSharp.Core threw FileNotFoundException at run time. A
project that added a PackageReference Update for FSharp.Core 11.0.100 to get around that can remove it.

Fixed: each dependency on a package of this repository now ends its range before the prereleases of the next major, as
in [6.0.0, 7.0.0-0.0), where it ended at the next major, as in [6.0.0, 7.0.0). NuGet sorts a prerelease such as 7.0.0-rc.1
before 7.0.0, so the old range let a restore take a prerelease of the next major with no warning. Such a restore now
gives NU1608, as a restore of the next major itself does. The bound is a SemVer 2.0.0 version, thus the package needs
NuGet 4.3.0 or later.

2.0.0

Adds fold, for a total, a count, or an average that follows the collection. It takes select, zero, add, and subtract,
and then the collection, thus it composes with the pipe operator. Each change carries the states before it and the
states after it, thus fold removes the previous value of each key that the change names and adds the new one. The cost
of an edit is the count of the keys in that edit, and not the count of the items.

let total = accounts |> fold (fun _ state -> state.Balance) 0L (+) (-)

select takes the identity and the state of an item, as the predicate of filter and the selector of sortBy do.

Adds foldByIdentity, to match filterByIdentity and sortByIdentity. Its select takes the identity alone. A state edit
cannot change an identity, thus this fold reads only the changes that add or remove an item. The cell sends no value at
a state edit, and that edit costs one test here. A count of the items is the usual example:

let count = accounts |> foldByIdentity (fun _ -> 1) 0 (+) (-)

A group, and not one combine function, because only an invertible operation can answer an edit with no read of each
item. A sum and a count are groups. A maximum is not one: sort the view and read its first key. The first value is a
read of the store, thus a caller gives no seed. A view folds its own items.

BREAKING: sortByKey and orderByKey no longer take a comparer. sortByKey sorts by the default comparer, and orderByKey
takes unit, as orderByArrival does. The comparer and the direction go to the new sortByKeyWith and orderByKeyWith, as
the other With forms take them. A call that passed Comparer.Default becomes sortByKey or orderByKey (); a call with any
other comparer becomes sortByKeyWith comparer false or orderByKeyWith comparer false.

BREAKING: map answers with a MappedItems<'TResult> that is a sealed class, where it was a readonly struct. Source that
reads Items and calls Dispose needs no edit; a recompile does. The notes of SodaFlow.Collections.Core give the details.

Adds sortByKeyDescending and orderByKeyDescending. A cell that moves between two key orders with the same comparer turns
the list that the stage holds and does not sort each key again.

Adds itemCell, which gives the two parts of one item as one optional value. It follows the key as stateCell does, and it
answers for the collection or the view that a caller asks, with the same cache for each key.

Use it for a value that reads the identity and the state together. A lift of identityCell against stateCell does the
same work, and it gives two optional values, thus four combinations, of which the store cannot give two: an identity
with no state, and a state with no identity. One cell gives one optional value and removes the two branches that no code
can reach. It also costs one cell and not two cells with a lift above them.

It is not the correct selection for each row. An item holds the state, thus itemCell sends a value at each edit to the
state of its key. Each value that comes from it is made again at that moment, and that includes a part which reads the
identity alone. Where one binding reads the identity and a different binding reads the state, take the two cells:
identityCell sleeps through an edit to the state, and that is what makes it almost free to hold.

Adds filterByIdentityC, which is filterByIdentity with a predicate in a cell, as filterC is to filter. A change to the
predicate tests each item again and names what entered and what left. A state edit still does not test the predicate.

Fixed: the documentation of filterC said that a change to the predicate builds the stage again and reports a reset. It
reports the keys that entered and left as inserts and removals, and it builds again and resets only when more keys move
than a list of them is worth.

Fixed: take and slice lost an edit to a key that kept its position in the window. A slice compares the window before a
change with the window after it, and it gave only an update to a key that the comparison found in both. A sort above it
reports a key that it files again as a move, and an item that one edit removes and adds again as a removal and an
insert. The slice gave neither of the two, thus a stateCell, an identityCell, or a bound row on the window kept the
previous value. A move is now an update below the slice. A replacement is a removal and an insert at the same position,
as the root reports it, because the identity can change.

Requires SodaFlow.FSharp 5.x and SodaFlow.Collections.Core 2.x. SodaFlow.FSharp 5.0.0 ships in the same release, and its
own notes list what changed there.

1.0.1

Adds the package icon that nuget.org shows beside this package. No source file changed since 1.0.0.

Every package here ships this release together, so the dependency versions move with it.

1.0.0

First release.

Requires SodaFlow.FSharp 4.x and SodaFlow.Collections.Core 1.x. Installing this brings the F# API it extends, so one
install gives you the whole surface. This one reaches the core's internals as well, so the SodaFlow.Core it runs against
has to be 4.0.1 or later; SodaFlow.Collections.Core carries that floor, and NuGet resolves it from there.

Optionality is option, not Maybe, and it brings no more with it than SodaFlow.FSharp does. The core carries no optional
type at all - its lookups are TryGets - so the projection into option happens inside the map a per-item cell already
had, costing no extra graph node.

---

About this package

A large keyed collection for cases where the number of items being actively observed is a small fraction of the total.
Per-item observation costs one hash lookup per observer per transaction, independent of collection size.

The same library as SodaFlow.Collections, with the arguments ordered for the pipeline - the collection comes last, so a
chain reads in the order it runs - and F# functions rather than Func for predicates and selectors.

let accounts = create keyOf initial [ fromAdds opened; fromRemoves closed ]

let topTen = accounts |> sortByDescending (fun _ state -> state.Balance)
|> filter (fun _ state -> not state.IsFrozen)
|> take 10

let selected = accounts |> stateCell selectedKey

sortByOrderC takes a cell of orders rather than a selector, which is how a clickable column header is written: an order
carries its own sort value type inside itself, so one cell holds orders sorting by an int and by a string alike.
orderBy, orderByDescending, orderByIdentity, orderByIdentityDescending, orderByKey and the two With forms build them,
mirroring the sorts one for one.

thenBy, thenByDescending, thenByIdentity, thenByIdentityDescending and their With forms add a level to an order,
deciding only between keys it ranks equal, and sortByOrder sorts by an order that does not change - which is how a
multi-level sort that never changes is written.

A collection keeps its items in the order they arrived rather than by key, and sortByArrival and orderByArrival take a
sorted view back to that order.

slice offset limit is the paging window, and take is the case of it that starts at zero; sliceC takes cells for either
end, so turning the page is one send. There is no skip - a window with both ends is bounded, which is what keeps the
stage at O (limit) per transaction.

map ends a chain: one object per key, in order, kept so the same key gives back the same object - which is what a list
binds to. Build each one from stateCell and identityCell and it follows its own item, so one edit moves one row rather
than rebuilding the list. mapWith chooses how much to keep and hears about what is dropped; disposing the result
releases what is still held.

createByIdentity and createByIdentityWith drop the key selector when the identity implements IIdentity<'TKey> and so
carries its own key.

Everything that can change the collection is declared at construction: create takes the initial contents and every edit
stream, lifted from domain streams by fromAdds, fromRemoves, fromUpdates and fromStates. There is no imperative entry
point.

Full notes: https://github.com/MorseCode-Software/SodaFlow/releases
