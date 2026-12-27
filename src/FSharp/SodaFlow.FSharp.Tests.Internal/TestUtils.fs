namespace SodaFlow.FSharp.Tests.Internal

module internal Async =
    open System.Threading.Tasks

    let internal StartAsVoidTask (a: Async<unit>) : Task = upcast (a |> Async.StartAsTask)

// Queues a delegate in the drain, for a test. The library has no such overload since 7.0.0, because
// only tests called it. The name is the same, thus each call in a test reads as it did.
[<AutoOpen>]
module internal TransactionTestExtensions =
    open System
    open SodaFlow

    type private ActionEntry(node: Node, action: Action<TransactionInternal>) =
        inherit TransactionInternal.Entry(node)
        override _.Execute(transaction) = action.Invoke transaction

    type TransactionInternal with
        member transaction.Prioritized(node: Node, action: Action<TransactionInternal>) =
            transaction.Prioritized(new ActionEntry(node, action))
