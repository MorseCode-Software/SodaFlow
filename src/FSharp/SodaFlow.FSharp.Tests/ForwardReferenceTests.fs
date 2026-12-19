module SodaFlow.FSharp.Tests.ForwardReference

open System
open System.Collections.Generic
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

type Node(child: Child) =
    member _.Child = child

and Child(parent: Cell<Node>) =
    member _.Parent = parent

/// Builds the node whose child holds a reference back to it, which is the cycle that this test measures.
let private nodeHolding referenceCell = Node(Child referenceCell)

type ``Forward Reference Tests``() =

    [<Test>]
    member _.``Test Create With No Captures Resolves The Reference``() =
        task {
            let node = forwardReferenceWithNoCaptures nodeHolding

            do! Expect.Same(node, node.Child.Parent |> sampleC)
        }

    [<Test>]
    member _.``Test Create With No Captures Returns What The Function Produced``() =
        task {
            let produced = obj ()

            let result = forwardReferenceWithNoCaptures (fun _ -> produced)

            do! Expect.Same(produced, result)
        }

    [<Test>]
    member _.``Test Create With No Captures Runs The Function Once``() =
        task {
            let mutable calls = 0

            forwardReferenceWithNoCaptures (fun _ ->
                calls <- calls + 1
                1)
            |> ignore

            do! Expect.Equal(1, calls)
        }

    [<Test>]
    member _.``Test Create With No Captures Reference Never Changes``() =
        task {
            // The cell loop with one value. The reference resolves one time and stays.
            let node = forwardReferenceWithNoCaptures nodeHolding
            let out = List<_>()
            let listener = node.Child.Parent |> listenC out.Add
            listener |> unlistenL

            do! Expect.Sequence([ node ], out)
        }

    [<Test>]
    member _.``Test Create Resolves The Reference And Returns The Captures``() =
        task {
            let struct (node, streamSink) =
                forwardReference (fun reference -> struct (nodeHolding reference, sinkS ()))

            do! Expect.Same(node, node.Child.Parent |> sampleC)
            do! Expect.NotNull(streamSink)
        }

    [<Test>]
    member _.``Test Create Runs The Function Once``() =
        task {
            let mutable calls = 0

            forwardReference (fun _ ->
                calls <- calls + 1
                struct (1, 2))
            |> ignore

            do! Expect.Equal(1, calls)
        }

    [<Test>]
    member _.``Test Two Objects Can Refer To Each Other``() =
        task {
            // At the construction of each one, the other one is not available. This is the cycle that this
            // code breaks.
            let struct (node, child) =
                forwardReference (fun reference -> struct (nodeHolding reference, Child reference))

            do! Expect.Same(node, child.Parent |> sampleC)
            do! Expect.Same(node, node.Child.Parent |> sampleC)
        }

    [<Test>]
    member _.``Test Works Inside An Existing Transaction``() =
        task {
            let node = runT (fun () -> forwardReferenceWithNoCaptures nodeHolding)

            do! Expect.Same(node, node.Child.Parent |> sampleC)
        }

    [<Test>]
    member _.``Test Reference Cannot Be Read During Construction``() =
        task {
            // The reference is a promise about the value, and not the value. A read of it before the
            // construction function returns has no answer.
            do! Expect.Throws<InvalidOperationException>(fun () -> forwardReferenceWithNoCaptures sampleC |> ignore)
        }
