module SodaFlow.FSharp.Collections.Tests.CollectionsTests

open System
open System.Collections.Generic
open System.Globalization
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Collections
open SodaFlow.FSharp.Collections
open SodaFlow.Tests
open TUnit.Core

/// The immutable part of a test item. The key is its Number.
type ItemIdentity = { Number: int; Code: string }

/// The mutable part of a test item.
type ItemState = { Name: string; Score: int }

/// The same identity, with its own key, for the `create` overloads with no selector.
/// The names of these fields are different from the names in ItemIdentity, and that is deliberate.
/// F# resolves a record expression by its field names and uses the last declaration. Thus, the names
/// Number and Code here move each `{ Number = _; Code = _ }` in this file to this type, with no
/// message.
type SelfKeyedItemIdentity =
    { SelfNumber: int
      SelfCode: string }

    interface IIdentity<int> with
        member this.Key = this.SelfNumber

/// An identity whose key is a string, for the variants of `create` that take a comparer.
type LabeledIdentity =
    { Label: string }

    interface IIdentity<string> with
        member this.Key = this.Label

let private keyOf (identity: ItemIdentity) = identity.Number

/// The item constructor of the library, with a different name because the helper below also has
/// the name `item` and thus hides it. This code writes the parameters, and that makes it
/// generic.
let private ofHalves identity state = item identity state

let private item number name score =
    ofHalves
        { Number = number
          Code = sprintf "C%d" number }
        { Name = name; Score = score }

let private selfKeyedItem number name score : Item<SelfKeyedItemIdentity, ItemState> =
    ofHalves
        { SelfNumber = number
          SelfCode = sprintf "C%d" number }
        { Name = name; Score = score }

let private keysOf (view: ReactiveCollection<int, 'TIdentity, ItemState>) = List<int>(view |> keysCell |> sampleC)

// The two cultures put these names in two different sequences, and neither one is the ordinal sequence.
let private cultureNames = [ "z"; "ä"; "a"; "B"; "å"; "y"; "b"; "ö"; "A" ]

/// Nine elements for a sort value, of the types that compare in different ways. A string can be null, and a float can be
/// nan.
type SortElements =
    { E1: string
      E2: float
      E3: int
      E4: string
      E5: DateTime
      E6: float
      E7: string
      E8: string
      E9: float }

/// A base value, and values that differ from it in one element only. The last two are the base value again.
let private sortElements =
    let day = DateTime(2026, 12, 28)

    let start =
        { E1 = "b"
          E2 = 1.0
          E3 = 1
          E4 = "b"
          E5 = day
          E6 = 1.0
          E7 = "b"
          E8 = "b"
          E9 = 1.0 }

    let strings = [ null; ""; "a"; "B"; "ä"; "z" ]
    let floats = [ nan; -infinity; 0.0; 2.0; infinity ]

    [ yield start
      for value in strings do
          yield { start with E1 = value }
          yield { start with E4 = value }
          yield { start with E7 = value }
          yield { start with E8 = value }
      for value in floats do
          yield { start with E2 = value }
          yield { start with E6 = value }
          yield { start with E9 = value }
      for value in [ 0; 2 ] do
          yield { start with E3 = value }

          yield
              { start with
                  E5 = day.AddDays(float (value - 1)) }
      yield start
      yield start ]

let private inCulture (name: string) (action: unit -> 'T) =
    let culture = CultureInfo.CurrentCulture

    try
        CultureInfo.CurrentCulture <- CultureInfo.GetCultureInfo name
        action ()
    finally
        CultureInfo.CurrentCulture <- culture

type ``Collections Tests``() =

    [<Test>]
    member _.``create holds its initial items``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 1 "one" 10; item 2 "two" 20 ] [ editsStreamSink ]

            let snapshot = collection |> snapshotCell |> sampleC

            do! Expect.Equal(2, snapshot.Count)

            // This is an `option` and not a Maybe. The core answers with a TryGet, thus each
            // language surface can add its own optional type above it.
            do! Expect.Equal(Some "one", snapshot |> lookup 1 |> Option.map (fun e -> e.State.Name))
        }

    [<Test>]
    member _.``an add edit reaches the shape cell and the state cell``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()
            let collection = create keyOf [] [ editsStreamSink ]

            // This code builds the cell before the key is in the collection. Code can make a bound
            // view before its item, and that view can continue after the item, because this is a
            // cell of `option` and not a value that throws an exception.
            let sevenCell = collection |> stateCell 7
            let seen = List<string>()

            let listener =
                sevenCell
                |> updatesC
                |> listenS (fun state ->
                    seen.Add(
                        match state with
                        | Some s -> s.Name
                        | None -> "gone"
                    ))

            editsStreamSink |> sendS (addEdit [ item 7 "seven" 70 ])
            editsStreamSink |> sendS (removeEdit [ 7 ])

            listener |> unlistenL

            do! Expect.Sequence([ "seven"; "gone" ], seen)
            do! Expect.Equal(0, (collection |> shapeCell |> sampleC).Count)
        }

    [<Test>]
    member _.``the item cell gives the two parts as one option``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()
            let collection = create keyOf [] [ editsStreamSink ]

            let sevenCell = collection |> itemCell 7
            let seen = List<string>()

            let listener =
                sevenCell
                |> updatesC
                |> listenS (fun item ->
                    seen.Add(
                        match item with
                        | Some i -> i.Identity.Code + ":" + i.State.Name
                        | None -> "gone"
                    ))

            editsStreamSink |> sendS (addEdit [ item 7 "seven" 70 ])

            // An item holds the state, thus a state edit gives a new item. The identity cell
            // sleeps through this one.
            editsStreamSink
            |> sendS (updateEdit 7 (fun state -> { state with Name = "renamed" }))

            editsStreamSink |> sendS (removeEdit [ 7 ])

            listener |> unlistenL

            do! Expect.Sequence([ "C7:seven"; "C7:renamed"; "gone" ], seen)
        }

    [<Test>]
    member _.``fromUpdates lifts a domain stream into edits``() =
        task {
            let scoresStreamSink = sinkS<int * (ItemState -> ItemState)>()

            let collection = create keyOf [ item 1 "one" 10 ] [ fromUpdates scoresStreamSink ]

            scoresStreamSink |> sendS (1, (fun state -> { state with Score = 99 }))

            let snapshot = collection |> snapshotCell |> sampleC

            do! Expect.Equal(Some 99, snapshot |> lookup 1 |> Option.map (fun e -> e.State.Score))
        }

    [<Test>]
    member _.``the root keeps the order items arrived in``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 3 "three" 30; item 1 "one" 10; item 2 "two" 20 ] [ editsStreamSink ]

            // This is the sequence of the enumeration of the initial items, and not the sequence
            // of their keys.
            do! Expect.Sequence([ 3; 1; 2 ], keysOf collection)

            editsStreamSink |> sendS (addEdit [ item 0 "zero" 0 ])

            do! Expect.Sequence([ 3; 1; 2; 0 ], keysOf collection)

            // An update is not an arrival.
            editsStreamSink |> sendS (updateEdit 3 (fun state -> { state with Score = 99 }))

            do! Expect.Sequence([ 3; 1; 2; 0 ], keysOf collection)
        }

    [<Test>]
    member _.``orderByArrival takes a sort back to the order items arrived in``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 3 "three" 30; item 1 "one" 10; item 2 "two" 20 ] [ editsStreamSink ]

            let orderCellSink = sinkC (orderBy (fun _ (state: ItemState) -> state.Score))
            let sorted = collection |> sortByOrderC orderCellSink

            do! Expect.Sequence([ 1; 2; 3 ], keysOf sorted)

            orderCellSink |> sendC (orderByArrival ())

            do! Expect.Sequence([ 3; 1; 2 ], keysOf sorted)

            let sortedThenUnsorted =
                collection |> sortBy (fun _ (state: ItemState) -> state.Score) |> sortByArrival

            do! Expect.Sequence([ 3; 1; 2 ], keysOf sortedThenUnsorted)
        }

    [<Test>]
    member _.``a chain runs in the order it is written``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create
                    keyOf
                    [ item 1 "one" 50
                      item 2 "two" 40
                      item 3 "three" 30
                      item 4 "four" 20
                      item 5 "five" 10 ]
                    [ editsStreamSink ]

            let topTwoOfTheEvens =
                collection
                |> sortByDescending (fun _ state -> state.Score)
                |> filter (fun identity _ -> identity.Number % 2 = 0)
                |> take 2

            do! Expect.Sequence([ 2; 4 ], keysOf topTwoOfTheEvens)

            // The filter is above the window, thus an odd item with the highest score changes
            // nothing.
            editsStreamSink |> sendS (updateEdit 1 (fun state -> { state with Score = 99 }))

            do! Expect.Sequence([ 2; 4 ], keysOf topTwoOfTheEvens)
        }

    [<Test>]
    member _.``filterByIdentityC follows a predicate that changes``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 1 "one" 10; item 2 "two" 20; item 3 "three" 30 ] [ editsStreamSink ]

            let predicateCellSink =
                sinkC (fun (identity: ItemIdentity) -> identity.Number % 2 = 0)

            let view = collection |> filterByIdentityC predicateCellSink

            do! Expect.Sequence([ 2 ], keysOf view)

            predicateCellSink |> sendC (fun identity -> identity.Number % 2 = 1)

            do! Expect.Sequence([ 1; 3 ], keysOf view)
        }

    [<Test>]
    member _.``filterCriteriaC reads its criteria from a cell``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 1 "one" 10; item 2 "two" 20; item 3 "three" 30 ] [ editsStreamSink ]

            let minimumCellSink = sinkC 15

            let view =
                collection
                |> filterCriteriaC minimumCellSink (fun least _ state -> state.Score >= least)

            do! Expect.Sequence([ 2; 3 ], keysOf view)

            minimumCellSink |> sendC 25

            do! Expect.Sequence([ 3 ], keysOf view)

            // A state edit tests the item against the criteria in force.
            editsStreamSink |> sendS (updateEdit 1 (fun state -> { state with Score = 40 }))

            do! Expect.Sequence([ 1; 3 ], keysOf view)
        }

    [<Test>]
    member _.``filterByIdentityCriteriaC reads its criteria from a cell``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 1 "one" 10; item 2 "two" 20; item 3 "three" 30 ] [ editsStreamSink ]

            let remainderCellSink = sinkC 0

            let view =
                collection
                |> filterByIdentityCriteriaC remainderCellSink (fun wanted identity -> identity.Number % 2 = wanted)

            do! Expect.Sequence([ 2 ], keysOf view)

            remainderCellSink |> sendC 1

            do! Expect.Sequence([ 1; 3 ], keysOf view)
        }

    [<Test>]
    member _.``sortByKey orders by key in either direction``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 2 "two" 10; item 3 "three" 30; item 1 "one" 20 ] [ editsStreamSink ]

            do! Expect.Sequence([ 1; 2; 3 ], keysOf (collection |> sortByKey))
            do! Expect.Sequence([ 3; 2; 1 ], keysOf (collection |> sortByKeyDescending))
            do! Expect.Sequence([ 3; 2; 1 ], keysOf (collection |> sortByKeyWith Comparer<int>.Default true))

            let orderCellSink = sinkC (orderByKey ())
            let sorted = collection |> sortByOrderC orderCellSink

            do! Expect.Sequence([ 1; 2; 3 ], keysOf sorted)

            orderCellSink |> sendC (orderByKeyDescending ())

            do! Expect.Sequence([ 3; 2; 1 ], keysOf sorted)

            orderCellSink |> sendC (orderByKeyWith Comparer<int>.Default false)

            do! Expect.Sequence([ 1; 2; 3 ], keysOf sorted)
        }

    [<Test>]
    member _.``createByIdentity takes the key from the identity``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, SelfKeyedItemIdentity, ItemState>>()

            // There is no keyOf, because the identity is an IIdentity<int>.
            let collection =
                createByIdentity [ selfKeyedItem 1 "one" 10; selfKeyedItem 2 "two" 20 ] [ editsStreamSink ]

            do! Expect.Sequence([ 1; 2 ], keysOf collection)

            // A subsequent add also uses the derived selector, and not only the initial contents.
            editsStreamSink |> sendS (addEdit [ selfKeyedItem 3 "three" 30 ])

            do! Expect.Sequence([ 1; 2; 3 ], keysOf collection)
        }

    [<Test>]
    member _.``createWith matches keys with the given comparer``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<string, LabeledIdentity, ItemState>>()

            let collection =
                createWith
                    StringComparer.OrdinalIgnoreCase
                    (fun (identity: LabeledIdentity) -> identity.Label)
                    [ ofHalves { Label = "ABC" } { Name = "one"; Score = 1 } ]
                    [ editsStreamSink ]

            let scoreOf key =
                collection |> stateCell key |> sampleC |> Option.map (fun state -> state.Score)

            do! Expect.Equal(Some 1, scoreOf "abc")

            // The update names another spelling, and the store keeps the spelling of the arrival.
            editsStreamSink
            |> sendS (updateEdit "aBc" (fun state -> { state with Score = 2 }))

            do! Expect.Equal(Some 2, scoreOf "ABC")

            // The comparer of the collection cannot see a spelling. Thus, this compares the strings.
            let stateKeys = (collection |> snapshotCell |> sampleC).States.Keys |> List.ofSeq

            do! Expect.Sequence([ "ABC" ], stateKeys)
        }

    [<Test>]
    member _.``createByIdentityWith takes the key from the identity and matches it with the comparer``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<string, LabeledIdentity, ItemState>>()

            let collection =
                createByIdentityWith
                    StringComparer.OrdinalIgnoreCase
                    [ ofHalves { Label = "ABC" } { Name = "one"; Score = 1 } ]
                    [ editsStreamSink ]

            let scoreOf key =
                collection |> stateCell key |> sampleC |> Option.map (fun state -> state.Score)

            do! Expect.Equal(Some 1, scoreOf "abc")

            editsStreamSink
            |> sendS (updateEdit "aBc" (fun state -> { state with Score = 2 }))

            do! Expect.Equal(Some 2, scoreOf "ABC")
        }

    // Each variant with the C suffix takes its initial contents from a cell. The collection starts
    // from the committed value of the cell, as a hold of a sample does. Thus, a send to the cell in
    // the building transaction is not in the initial contents, and a send after it is not either.
    [<Test>]
    member _.``createC reads its initial items from the committed value of a cell``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()
            let initialEntriesCellSink = sinkC (Seq.ofList [ item 1 "one" 10 ])

            let collection =
                runT (fun () ->
                    let built = createC keyOf initialEntriesCellSink [ editsStreamSink ]

                    initialEntriesCellSink
                    |> sendC (Seq.ofList [ item 1 "one" 10; item 2 "two" 20 ])

                    built)

            do! Expect.Sequence([ 1 ], keysOf collection)

            initialEntriesCellSink |> sendC (Seq.ofList [ item 9 "nine" 90 ])
            editsStreamSink |> sendS (addEdit [ item 3 "three" 30 ])

            do! Expect.Sequence([ 1; 3 ], keysOf collection)
        }

    [<Test>]
    member _.``createWithC reads its initial items from a cell and matches keys with the comparer``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<string, LabeledIdentity, ItemState>>()

            let initialEntriesCellSink =
                sinkC (Seq.ofList [ ofHalves { Label = "ABC" } { Name = "one"; Score = 1 } ])

            let collection =
                createWithC
                    StringComparer.OrdinalIgnoreCase
                    (fun (identity: LabeledIdentity) -> identity.Label)
                    initialEntriesCellSink
                    [ editsStreamSink ]

            let scoreOf key =
                collection |> stateCell key |> sampleC |> Option.map (fun state -> state.Score)

            do! Expect.Equal(Some 1, scoreOf "abc")

            editsStreamSink
            |> sendS (updateEdit "aBc" (fun state -> { state with Score = 2 }))

            do! Expect.Equal(Some 2, scoreOf "ABC")
        }

    [<Test>]
    member _.``createByIdentityC reads its initial items from a cell and takes the key from the identity``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, SelfKeyedItemIdentity, ItemState>>()
            let initialEntriesCellSink = sinkC (Seq.ofList [ selfKeyedItem 1 "one" 10 ])

            let collection =
                runT (fun () ->
                    let built = createByIdentityC initialEntriesCellSink [ editsStreamSink ]

                    initialEntriesCellSink
                    |> sendC (Seq.ofList [ selfKeyedItem 1 "one" 10; selfKeyedItem 2 "two" 20 ])

                    built)

            do! Expect.Sequence([ 1 ], keysOf collection)

            editsStreamSink |> sendS (addEdit [ selfKeyedItem 3 "three" 30 ])

            do! Expect.Sequence([ 1; 3 ], keysOf collection)
        }

    [<Test>]
    member _.``createByIdentityWithC reads its initial items from a cell and matches keys with the comparer``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<string, LabeledIdentity, ItemState>>()

            let initialEntriesCellSink =
                sinkC (Seq.ofList [ ofHalves { Label = "ABC" } { Name = "one"; Score = 1 } ])

            let collection =
                createByIdentityWithC StringComparer.OrdinalIgnoreCase initialEntriesCellSink [ editsStreamSink ]

            let scoreOf key =
                collection |> stateCell key |> sampleC |> Option.map (fun state -> state.Score)

            do! Expect.Equal(Some 1, scoreOf "abc")

            editsStreamSink
            |> sendS (updateEdit "aBc" (fun state -> { state with Score = 2 }))

            do! Expect.Equal(Some 2, scoreOf "ABC")
        }

    // The cache of per-key cells compares keys as the collection does. Thus, one key in two
    // spellings gives one cell.
    [<Test>]
    member _.``per-key cells are shared across spellings of one key``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<string, LabeledIdentity, ItemState>>()

            let collection =
                createByIdentityWith
                    StringComparer.OrdinalIgnoreCase
                    [ ofHalves { Label = "ABC" } { Name = "one"; Score = 1 } ]
                    [ editsStreamSink ]

            let sameStateCell =
                obj.ReferenceEquals(collection |> stateCell "abc", collection |> stateCell "ABC")

            let sameItemCell =
                obj.ReferenceEquals(collection |> itemCell "abc", collection |> itemCell "ABC")

            do! Expect.True(sameStateCell, "state cells")
            do! Expect.True(sameItemCell, "item cells")
        }

    [<Test>]
    member _.``map keeps an object per key and releases them all``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 1 "one" 10; item 2 "two" 20 ] [ editsStreamSink ]

            let projections = ref 0
            let released = ResizeArray<string>()

            let mapped =
                collection
                |> mapWith 0 released.Add (fun key ->
                    incr projections
                    sprintf "row %d" key)

            do! Expect.Sequence([ "row 1"; "row 2" ], List<string>(mapped.Items |> sampleC))
            do! Expect.Equal(2, projections.Value)

            // An edit that moves no key makes no new object.
            editsStreamSink
            |> sendS (updateEdit 1 (fun state -> { state with Name = "renamed" }))

            do! Expect.Equal(2, projections.Value)
            do! Expect.Equal(0, released.Count)

            // A removal of one key removes its object, because the key left and this limit keeps
            // none.
            editsStreamSink |> sendS (removeEdit [ 2 ])

            do! Expect.Sequence([ "row 2" ], released)

            // A disposal releases each object whose key stayed, and an eviction never reaches
            // those.
            (mapped :> System.IDisposable).Dispose()

            do! Expect.Sequence([ "row 2"; "row 1" ], released)
        }

    [<Test>]
    member _.``Cell.orElseStreams on the items of a map follows the stream of each object as a switch of a merge does``
        ()
        =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()
            let sinks = Dictionary<int, StreamSink<string>>()

            let sinkFor key =
                match sinks.TryGetValue key with
                | true, streamSink -> streamSink
                | _ ->
                    let streamSink = sinkS<string>()
                    sinks.Add(key, streamSink)
                    streamSink

            let mapped =
                create keyOf [ item 1 "one" 10; item 2 "two" 20; item 3 "three" 30 ] [ editsStreamSink ]
                |> map (fun key -> (key, sinkFor key))

            let selector (_: int, streamSink: StreamSink<string>) : Stream<string> = streamSink

            let merged = ResizeArray<string>()
            let switched = ResizeArray<string>()
            use _ = mapped.Items |> Cell.orElseStreams selector |> listenS merged.Add

            use _ =
                mapped.Items
                |> mapC (Seq.map selector >> orElseAllS)
                |> Cell.switchS
                |> listenS switched.Add

            sinkFor 2 |> sendS "two"

            // The row earlier in the list wins a transaction.
            runT (fun () ->
                sinkFor 3 |> sendS "three"
                sinkFor 1 |> sendS "one")

            // The row that leaves gives its firing of the transaction, and the row that comes gives
            // none.
            runT (fun () ->
                editsStreamSink |> sendS (removeEdit [ 1 ])
                sinkFor 1 |> sendS "one as it leaves")

            runT (fun () ->
                editsStreamSink |> sendS (addEdit [ item 4 "four" 40 ])
                sinkFor 4 |> sendS "four as it comes")

            sinkFor 1 |> sendS "one after it left"
            sinkFor 4 |> sendS "four"

            do! Expect.Sequence([ "two"; "one"; "one as it leaves"; "four" ], merged)
            do! Expect.Sequence(switched, merged)

            (mapped :> IDisposable).Dispose()
        }

    [<Test>]
    member _.``mapRetaining keeps the object of a key that left and comes back``() =
        task {
            let limitCellSink = sinkC 2

            let collection =
                create keyOf [ item 1 "one" 10; item 2 "two" 20; item 3 "three" 30 ] []

            let projections = ref 0

            use mapped =
                collection
                |> sortByKey
                |> takeC limitCellSink
                |> mapRetaining 1 (fun key ->
                    incr projections
                    sprintf "row %d" key)

            let first = List<string>(mapped.Items |> sampleC)

            do! Expect.Sequence([ "row 1"; "row 2" ], first)

            // Key 2 leaves the window, and this limit keeps the object of one key that left.
            limitCellSink |> sendC 1
            limitCellSink |> sendC 2

            let second = List<string>(mapped.Items |> sampleC)

            do! Expect.Equal(2, projections.Value)
            do! Expect.True(Object.ReferenceEquals(first[1], second[1]), "the same object for key 2")

            // Key 3 enters, and then key 2 and key 3 leave together. This limit keeps the object of
            // one of them, thus the return of both builds one object again.
            limitCellSink |> sendC 3
            limitCellSink |> sendC 1
            limitCellSink |> sendC 3

            do! Expect.Equal(4, projections.Value)
        }

    [<Test>]
    member _.``the view operation pattern names each kind of operation``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 1 "one" 10; item 2 "two" 20; item 3 "three" 30 ] [ editsStreamSink ]

            let view = collection |> sortBy (fun _ state -> state.Score)
            let seen = ResizeArray<string>()

            let describe operation =
                match operation with
                | ViewInsert(key, index) -> sprintf "insert %d at %d" key index
                | ViewRemove(key, index) -> sprintf "remove %d from %d" key index
                | ViewMove(key, fromIndex, toIndex) -> sprintf "move %d from %d to %d" key fromIndex toIndex
                | ViewUpdate(key, index) -> sprintf "update %d at %d" key index

            use _ =
                view
                |> keyChangesStream
                |> listenS (fun change -> change.Operations |> Seq.map describe |> seen.AddRange)

            editsStreamSink |> sendS (addEdit [ item 4 "four" 15 ])
            editsStreamSink |> sendS (removeEdit [ 2 ])
            editsStreamSink |> sendS (updateEdit 3 (fun state -> { state with Score = 5 }))

            editsStreamSink
            |> sendS (updateEdit 1 (fun state -> { state with Name = "renamed" }))

            do! Expect.Sequence([ "insert 4 at 1"; "remove 2 from 2"; "move 3 from 2 to 0"; "update 1 at 1" ], seen)
        }

    [<Test>]
    member _.``slice windows the middle of the upstream``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create
                    keyOf
                    [ item 1 "one" 10
                      item 2 "two" 20
                      item 3 "three" 30
                      item 4 "four" 40
                      item 5 "five" 50 ]
                    [ editsStreamSink ]

            let page = collection |> slice 1 2

            do! Expect.Sequence([ 2; 3 ], keysOf page)

            // A removal of a key before the window moves each key after it one position earlier,
            // thus the window holds different items and its limits do not change.
            editsStreamSink |> sendS (removeEdit [ 1 ])

            do! Expect.Sequence([ 3; 4 ], keysOf page)
        }

    [<Test>]
    member _.``sliceC turns the page when the offset changes``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()
            let offsetCellSink = sinkC 0

            let collection =
                create
                    keyOf
                    [ item 1 "one" 10
                      item 2 "two" 20
                      item 3 "three" 30
                      item 4 "four" 40
                      item 5 "five" 50 ]
                    [ editsStreamSink ]

            let page = collection |> sliceC offsetCellSink (constantC 2)

            do! Expect.Sequence([ 1; 2 ], keysOf page)

            offsetCellSink |> sendC 2

            do! Expect.Sequence([ 3; 4 ], keysOf page)

            // The last page has fewer keys and no fill values, and an offset above the end gives an
            // empty page.
            offsetCellSink |> sendC 4

            do! Expect.Sequence([ 5 ], keysOf page)

            offsetCellSink |> sendC 99

            do! Expect.Sequence([], keysOf page)
        }

    [<Test>]
    member _.``sortBy re-files an item whose sort value moved``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 1 "one" 30; item 2 "two" 10; item 3 "three" 20 ] [ editsStreamSink ]

            let byScore = collection |> sortBy (fun _ state -> state.Score)

            do! Expect.Sequence([ 2; 3; 1 ], keysOf byScore)

            editsStreamSink |> sendS (updateEdit 1 (fun state -> { state with Score = 5 }))

            do! Expect.Sequence([ 1; 2; 3 ], keysOf byScore)
        }

    [<Test>]
    member _.``thenBy breaks the ties the first level leaves``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 1 "b" 10; item 2 "a" 10; item 3 "c" 5; item 4 "a" 5 ] [ editsStreamSink ]

            let sorted =
                collection
                |> sortByOrder (
                    orderByDescending (fun _ (state: ItemState) -> state.Score)
                    |> thenBy (fun _ (state: ItemState) -> state.Name)
                )

            do! Expect.Sequence([ 2; 1; 4; 3 ], keysOf sorted)
        }

    [<Test>]
    member _.``sortByOrderC follows whichever order the cell holds``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 1 "one" 30; item 2 "two" 10; item 3 "three" 20 ] [ editsStreamSink ]

            // One order gives an int and the other gives a string, and one cell holds the two. An
            // order holds its own sort value type, and that type is not in the type of the
            // order.
            let byScore = orderBy (fun _ state -> state.Score)
            let byName = orderBy (fun _ (state: ItemState) -> state.Name)

            let orderCellSink = sinkC byScore
            let sorted = collection |> sortByOrderC orderCellSink

            do! Expect.Sequence([ 2; 3; 1 ], keysOf sorted)

            orderCellSink |> sendC byName

            do! Expect.Sequence([ 1; 3; 2 ], keysOf sorted)
        }

    [<Test>]
    member _.``a fold starts from the store and follows each edit``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 1 "one" 10; item 2 "two" 5 ] [ editsStreamSink ]

            // The fold reads the store at its construction, thus it does not wait for an edit.
            let totalCell = collection |> fold (fun _ state -> state.Score) 0 (+) (-)

            do! Expect.Equal(15, totalCell |> sampleC)

            editsStreamSink |> sendS (addEdit [ item 3 "three" 100 ])
            do! Expect.Equal(115, totalCell |> sampleC)

            // An update replaces the value of its key, thus this is 115 - 5 + 7 and not 115 + 7.
            editsStreamSink |> sendS (updateEdit 2 (fun state -> { state with Score = 7 }))
            do! Expect.Equal(117, totalCell |> sampleC)

            editsStreamSink |> sendS (removeEdit [ 1; 3 ])
            do! Expect.Equal(7, totalCell |> sampleC)
        }

    [<Test>]
    member _.``the select of a fold reads the identity and the state``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 1 "one" 10; item 2 "two" 5 ] [ editsStreamSink ]

            let weightedCell =
                collection
                |> fold (fun identity state -> identity.Number * 100 + state.Score) 0 (+) (-)

            do! Expect.Equal(315, weightedCell |> sampleC)

            editsStreamSink |> sendS (updateEdit 2 (fun state -> { state with Score = 7 }))
            do! Expect.Equal(317, weightedCell |> sampleC)
        }

    [<Test>]
    member _.``a fold by identity sends no value at a state edit``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 1 "one" 10; item 2 "two" 5 ] [ editsStreamSink ]

            let numbersCell =
                collection |> foldByIdentity (fun identity -> identity.Number) 0 (+) (-)

            let seen = ResizeArray<int>()
            use _ = numbersCell |> updatesC |> listenS seen.Add

            do! Expect.Equal(3, numbersCell |> sampleC)

            editsStreamSink |> sendS (updateEdit 2 (fun state -> { state with Score = 7 }))
            do! Expect.Equal(0, seen.Count)

            editsStreamSink |> sendS (addEdit [ item 3 "three" 100 ])
            do! Expect.Equal(6, numbersCell |> sampleC)
            do! Expect.Equal(1, seen.Count)
        }

    [<Test>]
    member _.``a fold of a view follows that view``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 1 "one" 10; item 2 "two" 1 ] [ editsStreamSink ]

            let high = collection |> filter (fun _ state -> state.Score >= 5)
            let totalCell = high |> fold (fun _ state -> state.Score) 0 (+) (-)

            do! Expect.Equal(10, totalCell |> sampleC)

            // An item that the filter refuses, and that stays refused, adds nothing.
            editsStreamSink |> sendS (updateEdit 2 (fun state -> { state with Score = 2 }))
            do! Expect.Equal(10, totalCell |> sampleC)

            // The same item enters the view, and then leaves it.
            editsStreamSink |> sendS (updateEdit 2 (fun state -> { state with Score = 6 }))
            do! Expect.Equal(16, totalCell |> sampleC)

            editsStreamSink |> sendS (updateEdit 2 (fun state -> { state with Score = 0 }))
            do! Expect.Equal(10, totalCell |> sampleC)
        }

    [<Test>]
    member _.``a view answers for itself, not for the store behind it``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 1 "one" 10; item 2 "two" 20 ] [ editsStreamSink ]

            let passing = collection |> filter (fun _ state -> state.Score >= 20)

            do! Expect.False((passing |> keysCell |> sampleC).Contains 1)

            // The view has no value for a key that it does not hold, and the collection has one.
            // This test asserted that the two were the same cell before a view became a
            // collection.
            do! Expect.Equal(None, passing |> stateCell 1 |> sampleC |> Option.map (fun s -> s.Name))

            do! Expect.Equal(Some "one", collection |> stateCell 1 |> sampleC |> Option.map (fun s -> s.Name))

            // Two observers share a cell because this code never copies one, in one view, which is
            // where that result is important.
            do! Expect.Same(passing |> stateCell 2, passing |> stateCell 2)
        }

    [<Test>]
    member _.``a negative constant count or offset throws``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 1 "one" 10; item 2 "two" 20 ] [ editsStreamSink ]

            // A negative count or offset is an error in the arithmetic of the caller. The constant
            // functions throw at the call, where the clamp hid it.
            do! Expect.Throws<ArgumentOutOfRangeException>(fun () -> collection |> take (-1) |> ignore)
            do! Expect.Throws<ArgumentOutOfRangeException>(fun () -> collection |> slice (-1) 1 |> ignore)
            do! Expect.Throws<ArgumentOutOfRangeException>(fun () -> collection |> slice 0 (-1) |> ignore)

            // Zero is a window with nothing in it, and not an error.
            do! Expect.Sequence(([]: int list), keysOf (collection |> take 0))
        }

    [<Test>]
    member _.``a negative count or offset in a cell counts as zero``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let collection =
                create keyOf [ item 1 "one" 10; item 2 "two" 20 ] [ editsStreamSink ]

            let limitCellSink = sinkC 1
            let offsetCellSink = sinkC 1
            let window = collection |> takeC limitCellSink
            let page = collection |> sliceC offsetCellSink (Cell.constant 1)

            do! Expect.Sequence([ 1 ], keysOf window)
            do! Expect.Sequence([ 2 ], keysOf page)

            // A cell can move to a negative value in a transaction, and a throw there fails that
            // transaction. Thus, the cell functions count a negative value as zero.
            limitCellSink |> sendC (-1)
            offsetCellSink |> sendC (-1)

            do! Expect.Sequence(([]: int list), keysOf window)
            do! Expect.Sequence([ 1 ], keysOf page)
        }

    [<Test>]
    member _.``a sort with no comparer orders a string by ordinal``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            // In ordinal order an uppercase letter comes before each lowercase letter. In the order
            // of a culture, "a" and "b" come before "C".
            let collection =
                create keyOf [ item 1 "b" 0; item 2 "C" 0; item 3 "a" 0 ] [ editsStreamSink ]

            let byName = collection |> sortBy (fun _ (state: ItemState) -> state.Name)

            let byNameDescending =
                collection |> sortByDescending (fun _ (state: ItemState) -> state.Name)

            let byOrder =
                collection |> sortByOrder (orderBy (fun _ (state: ItemState) -> state.Name))

            do! Expect.Sequence([ 2; 3; 1 ], keysOf byName)
            do! Expect.Sequence([ 1; 3; 2 ], keysOf byNameDescending)
            do! Expect.Sequence([ 2; 3; 1 ], keysOf byOrder)
        }

    [<Test>]
    member _.``a sort with no key comparer keeps tied keys in the sequence of their arrival``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            // The sequence of the items is 3, 1, 2, 4. The items 3, 1, and 4 have the same score.
            let collection =
                create keyOf [ item 3 "c" 10; item 1 "a" 10; item 2 "b" 5; item 4 "d" 10 ] [ editsStreamSink ]

            let byScore = collection |> sortBy (fun _ (state: ItemState) -> state.Score)

            let byScoreDescending =
                collection |> sortByDescending (fun _ (state: ItemState) -> state.Score)

            let byIdentity =
                collection
                |> sortByIdentity (fun (identity: ItemIdentity) -> identity.Number % 2)

            let byOrder =
                collection
                |> sortByOrder (orderByDescending (fun _ (state: ItemState) -> state.Score))

            do! Expect.Sequence([ 2; 3; 1; 4 ], keysOf byScore)
            do! Expect.Sequence([ 3; 1; 4; 2 ], keysOf byScoreDescending)
            do! Expect.Sequence([ 2; 4; 3; 1 ], keysOf byIdentity)
            do! Expect.Sequence([ 3; 1; 4; 2 ], keysOf byOrder)
        }

    [<Test>]
    member _.``a sort with a sort comparer and no key comparer uses that comparer and keeps ties by arrival``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            // The sequence of the items is 3, 1, 2, 4. The items 3, 1, and 4 have the same score. The
            // comparer reverses the order of the integers, thus a sort without a direction puts the
            // higher value first. In key order, 1 comes before 3.
            let reversed = Comparer<int>.Create(fun a b -> compare b a)

            let collection =
                create keyOf [ item 3 "c" 10; item 1 "a" 10; item 2 "b" 5; item 4 "d" 10 ] [ editsStreamSink ]

            let score = fun _ (state: ItemState) -> state.Score
            let parity = fun (identity: ItemIdentity) -> identity.Number % 2

            do! Expect.Sequence([ 3; 1; 4; 2 ], keysOf (collection |> sortByComparer score reversed false))
            do! Expect.Sequence([ 2; 3; 1; 4 ], keysOf (collection |> sortByComparer score reversed true))
            do! Expect.Sequence([ 3; 1; 2; 4 ], keysOf (collection |> sortByIdentityComparer parity reversed false))
            do! Expect.Sequence([ 2; 4; 3; 1 ], keysOf (collection |> sortByIdentityComparer parity reversed true))

            do!
                Expect.Sequence(
                    [ 3; 1; 4; 2 ],
                    keysOf (collection |> sortByOrder (orderByComparer score reversed false))
                )

            do!
                Expect.Sequence(
                    [ 2; 3; 1; 4 ],
                    keysOf (collection |> sortByOrder (orderByComparer score reversed true))
                )

            do!
                Expect.Sequence(
                    [ 3; 1; 2; 4 ],
                    keysOf (collection |> sortByOrder (orderByIdentityComparer parity reversed false))
                )

            do!
                Expect.Sequence(
                    [ 2; 4; 3; 1 ],
                    keysOf (collection |> sortByOrder (orderByIdentityComparer parity reversed true))
                )
        }

    // Each view starts from a different sequence of arrival. A comparer with no total order puts equal values apart, or
    // loses a key. nan is equal to itself and comes before each other float, and null comes before each other string.
    member private _.HasTheOrderOfCompare(selector: SortElements -> 'TSortKey) =
        task {
            let numbered = sortElements |> List.indexed
            let half = numbered.Length / 2

            for items in
                [ numbered
                  List.rev numbered
                  List.skip half numbered @ List.take half numbered ] do
                let editsStreamSink = sinkS<CollectionEdit<int, int, SortElements>>()
                let selectorOfBoth _ elements = selector elements

                let collection =
                    create
                        id
                        (items |> List.map (fun (number, elements) -> ofHalves number elements))
                        [ editsStreamSink ]

                let sorted = collection |> sortBy selectorOfBoth
                let sortedDescending = collection |> sortByDescending selectorOfBoth

                let numbersOf view =
                    view |> keysCell |> sampleC |> List.ofSeq

                let expected = items |> List.sortBy (snd >> selector) |> List.map fst

                let expectedDescending =
                    items |> List.sortByDescending (snd >> selector) |> List.map fst

                let first, firstDescending =
                    inCulture "sv-SE" (fun () -> numbersOf sorted, numbersOf sortedDescending)

                do! Expect.Sequence(expected, first)
                do! Expect.Sequence(expectedDescending, firstDescending)

                // Each edit looks for its key by its sort value, in a different culture.
                use _ = sorted |> snapshotCell |> listenC ignore

                for number, _ in items do
                    inCulture "en-US" (fun () -> editsStreamSink |> sendS (removeEdit [ number ]))

                    do!
                        Expect.Sequence(
                            expected
                            |> List.filter (fun other -> (collection |> stateCell other |> sampleC).IsSome),
                            numbersOf sorted
                        )

                do! Expect.Equal(0, (numbersOf sorted).Length)
        }

    [<Test>]
    member this.``a struct tuple of each length has the order of compare, with null and nan``() =
        task {
            do! this.HasTheOrderOfCompare(fun e -> struct (e.E1, e.E2))
            do! this.HasTheOrderOfCompare(fun e -> struct (e.E1, e.E2, e.E3))
            do! this.HasTheOrderOfCompare(fun e -> struct (e.E1, e.E2, e.E3, e.E4))
            do! this.HasTheOrderOfCompare(fun e -> struct (e.E1, e.E2, e.E3, e.E4, e.E5))
            do! this.HasTheOrderOfCompare(fun e -> struct (e.E1, e.E2, e.E3, e.E4, e.E5, e.E6))
            do! this.HasTheOrderOfCompare(fun e -> struct (e.E1, e.E2, e.E3, e.E4, e.E5, e.E6, e.E7))
            do! this.HasTheOrderOfCompare(fun e -> struct (e.E1, e.E2, e.E3, e.E4, e.E5, e.E6, e.E7, e.E8))
            do! this.HasTheOrderOfCompare(fun e -> struct (e.E1, e.E2, e.E3, e.E4, e.E5, e.E6, e.E7, e.E8, e.E9))
            do! this.HasTheOrderOfCompare(fun e -> struct (e.E4, struct (e.E1, e.E2), e.E6))
        }

    [<Test>]
    member this.``a tuple of each length has the order of compare, with null and nan``() =
        task {
            do! this.HasTheOrderOfCompare(fun e -> e.E1, e.E2)
            do! this.HasTheOrderOfCompare(fun e -> e.E1, e.E2, e.E3)
            do! this.HasTheOrderOfCompare(fun e -> e.E1, e.E2, e.E3, e.E4)
            do! this.HasTheOrderOfCompare(fun e -> e.E1, e.E2, e.E3, e.E4, e.E5)
            do! this.HasTheOrderOfCompare(fun e -> e.E1, e.E2, e.E3, e.E4, e.E5, e.E6)
            do! this.HasTheOrderOfCompare(fun e -> e.E1, e.E2, e.E3, e.E4, e.E5, e.E6, e.E7)
            do! this.HasTheOrderOfCompare(fun e -> e.E1, e.E2, e.E3, e.E4, e.E5, e.E6, e.E7, e.E8)
            do! this.HasTheOrderOfCompare(fun e -> e.E1, e.E2, e.E3, e.E4, e.E5, e.E6, e.E7, e.E8, e.E9)
            do! this.HasTheOrderOfCompare(fun e -> e.E4, (e.E1, e.E2), struct (e.E6, e.E7))

            // The tuple itself can be null, where code that is not F# makes it.
            do!
                this.HasTheOrderOfCompare(fun e ->
                    if isNull e.E1 || e.E2 = 2.0 then
                        Unchecked.defaultof<string * float>
                    else
                        e.E1, e.E2)
        }

    [<Test>]
    member this.``a list, an array, and a record have the order of compare, with null and nan``() =
        task {
            do! this.HasTheOrderOfCompare(fun e -> [ e.E1; e.E4; e.E7 ])
            do! this.HasTheOrderOfCompare(fun e -> [| e.E2; e.E6; e.E9 |])
            do! this.HasTheOrderOfCompare(fun e -> e.E1)
            do! this.HasTheOrderOfCompare(fun e -> e.E2)
            do! this.HasTheOrderOfCompare(fun e -> e)
        }

    // The .NET comparer of a tuple compares a string by the culture of the thread. Before 7.0.0, these functions used it.
    [<Test>]
    [<Arguments("sv-SE")>]
    [<Arguments("en-US")>]
    member _.``each sort by a tuple with no comparer has the order of List.sortBy``(culture: string) =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()

            let items =
                cultureNames
                |> List.mapi (fun i name -> ofHalves { Number = i; Code = name } { Name = name; Score = i % 2 })

            let collection = create keyOf items [ editsStreamSink ]

            let byName =
                items
                |> List.sortBy (fun item -> item.State.Name)
                |> List.map (fun item -> item.Identity.Number)

            let stateValue _ (state: ItemState) = struct (state.Name, state.Score)
            let stateTuple _ (state: ItemState) = state.Name, state.Score
            let stateArray _ (state: ItemState) = [| state.Name |]
            let stateTriple _ (state: ItemState) = struct (0, state.Name, state.Score)

            let stateNested _ (state: ItemState) =
                struct (0, struct (state.Name, state.Score))

            let stateInterface _ (state: ItemState) = state.Name :> IComparable
            let identityValue (identity: ItemIdentity) = struct (identity.Code, identity.Number)
            let same _ _ = 0
            let sameIdentity _ = 0

            let ascending =
                inCulture culture (fun () ->
                    [ "sortBy", collection |> sortBy stateValue |> keysOf
                      "sortBy of a reference tuple", collection |> sortBy stateTuple |> keysOf
                      "sortBy of an array", collection |> sortBy stateArray |> keysOf
                      "sortBy of three", collection |> sortBy stateTriple |> keysOf
                      "sortBy of a nested tuple", collection |> sortBy stateNested |> keysOf
                      "sortBy of an interface", collection |> sortBy stateInterface |> keysOf
                      "sortByIdentity", collection |> sortByIdentity identityValue |> keysOf
                      "orderBy", collection |> sortByOrder (orderBy stateValue) |> keysOf
                      "orderByIdentity", collection |> sortByOrder (orderByIdentity identityValue) |> keysOf
                      "thenBy", collection |> sortByOrder (orderBy same |> thenBy stateValue) |> keysOf
                      "thenByIdentity",
                      collection
                      |> sortByOrder (orderByIdentity sameIdentity |> thenByIdentity identityValue)
                      |> keysOf ])

            let descending =
                inCulture culture (fun () ->
                    [ "sortByDescending", collection |> sortByDescending stateValue |> keysOf
                      "sortByIdentityDescending", collection |> sortByIdentityDescending identityValue |> keysOf
                      "orderByDescending", collection |> sortByOrder (orderByDescending stateValue) |> keysOf
                      "orderByIdentityDescending",
                      collection |> sortByOrder (orderByIdentityDescending identityValue) |> keysOf
                      "thenByDescending",
                      collection
                      |> sortByOrder (orderBy same |> thenByDescending stateValue)
                      |> keysOf
                      "thenByIdentityDescending",
                      collection
                      |> sortByOrder (orderByIdentity sameIdentity |> thenByIdentityDescending identityValue)
                      |> keysOf ])

            // Each text names its function, thus a failure shows which one it is.
            let texts (views: (string * List<int>) list) =
                views |> List.map (fun (name, keys) -> $"%s{name}: %A{List.ofSeq keys}")

            let expected (keys: int list) (views: (string * List<int>) list) =
                views |> List.map (fun (name, _) -> $"%s{name}: %A{keys}")

            do! Expect.Sequence(expected byName ascending, texts ascending)
            do! Expect.Sequence(expected (List.rev byName) descending, texts descending)
        }

    [<Test>]
    [<Arguments("sv-SE")>]
    [<Arguments("en-US")>]
    member _.``each sort by a key that is a tuple has the order of List.sort``(culture: string) =
        task {
            let editsStreamSink =
                sinkS<CollectionEdit<struct (string * int), ItemIdentity, ItemState>>()

            let keyOfBoth (identity: ItemIdentity) = struct (identity.Code, identity.Number)

            let items =
                cultureNames
                |> List.mapi (fun i name -> ofHalves { Number = i; Code = name } { Name = name; Score = 0 })

            let collection = create keyOfBoth items [ editsStreamSink ]
            let expected = items |> List.map (fun item -> keyOfBoth item.Identity) |> List.sort

            let keys view =
                view |> keysCell |> sampleC |> List.ofSeq

            let byKey, byKeyDescending, byOrder, byOrderDescending =
                inCulture culture (fun () ->
                    collection |> sortByKey |> keys,
                    collection |> sortByKeyDescending |> keys,
                    collection |> sortByOrder (orderByKey ()) |> keys,
                    collection |> sortByOrder (orderByKeyDescending ()) |> keys)

            do! Expect.Sequence(expected, byKey)
            do! Expect.Sequence(List.rev expected, byKeyDescending)
            do! Expect.Sequence(expected, byOrder)
            do! Expect.Sequence(List.rev expected, byOrderDescending)
        }

    // The adds run in one culture and the removes in a different one. Before 7.0.0, a remove looked for its item in the
    // sequence of the second culture, did not find it, and threw.
    [<Test>]
    member _.``an edit in a different culture finds its item in a sort by a struct tuple``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, ItemIdentity, ItemState>>()
            let collection = create keyOf [] [ editsStreamSink ]

            let sorted =
                collection
                |> sortBy (fun _ (state: ItemState) -> struct (state.Name, state.Score))

            use _ = sorted |> snapshotCell |> listenC ignore

            inCulture "sv-SE" (fun () ->
                cultureNames
                |> List.iteri (fun i name -> editsStreamSink |> sendS (addEdit [ item i name 0 ])))

            let failures =
                inCulture "en-US" (fun () ->
                    cultureNames
                    |> List.mapi (fun i _ ->
                        try
                            editsStreamSink |> sendS (removeEdit [ i ])
                            None
                        with e ->
                            Some e.Message)
                    |> List.choose id)

            do! Expect.Sequence([], failures)
            do! Expect.Equal(0, (keysOf sorted).Count)
        }

    // Two orders are equal only when they hold the same comparer instance. A view that gets an equal order does not reset.
    [<Test>]
    member _.``an order with no comparer is equal to a second one``() =
        task {
            let editsStreamSink =
                sinkS<CollectionEdit<struct (string * int), ItemIdentity, ItemState>>()

            let collection =
                create
                    (fun (identity: ItemIdentity) -> struct (identity.Code, identity.Number))
                    [ item 2 "b" 0; item 1 "a" 0 ]
                    [ editsStreamSink ]

            let orderCellSink = sinkC (orderByKey ())
            let resets = List<bool>()

            use _ =
                collection
                |> sortByOrderC orderCellSink
                |> keyChangesStream
                |> listenS (fun change -> resets.Add change.IsReset)

            orderCellSink |> sendC (orderByKey ())
            do! Expect.Equal(0, resets.Count)

            orderCellSink |> sendC (orderByKeyDescending ())
            do! Expect.Equal(1, resets.Count)
        }
