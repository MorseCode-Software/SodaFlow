// The functions fold and foldByIdentity have the attribute Obsolete. This file calls them on purpose,
// and #nowarn covers each line of the file. Thus, these tests are in a file of their own.
#nowarn "44"

module SodaFlow.FSharp.Collections.Tests.PreviousNameTests

open System
open SodaFlow.Collections
open SodaFlow.FSharp
open SodaFlow.FSharp.Collections
open SodaFlow.Tests
open TUnit.Core

type ``Previous Name Tests``() =
    /// fold and foldByIdentity are the previous names of unorderedFold and unorderedFoldByIdentity.
    /// Each gives the same cell as its new name, at the start and after each edit.
    [<Test>]
    member _.``the previous names of the folds give the same cells as the new names``() =
        task {
            let editsStreamSink = sinkS<CollectionEdit<int, int, int>>()
            let collection = create id [ item 1 10; item 2 5 ] [ editsStreamSink ]

            let newTotalCell = collection |> unorderedFold (fun _ state -> state) 0 (+) (-)
            let newNumbersCell = collection |> unorderedFoldByIdentity id 0 (+) (-)
            let oldTotalCell = collection |> fold (fun _ state -> state) 0 (+) (-)
            let oldNumbersCell = collection |> foldByIdentity id 0 (+) (-)

            let read () =
                (oldTotalCell |> sampleC, oldNumbersCell |> sampleC),
                (newTotalCell |> sampleC, newNumbersCell |> sampleC)

            let atStart = read ()
            editsStreamSink |> sendS (CollectionEdit<int, int, int>.Add(item 3 100))
            let afterAdd = read ()
            editsStreamSink |> sendS (CollectionEdit<int, int, int>.Remove(1))
            let afterRemove = read ()

            do! Expect.Equal(((15, 3), (15, 3)), atStart)
            do! Expect.Equal(((115, 6), (115, 6)), afterAdd)
            do! Expect.Equal(((105, 5), (105, 5)), afterRemove)
        }
