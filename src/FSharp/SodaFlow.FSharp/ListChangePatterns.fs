namespace SodaFlow.FSharp

open SodaFlow

/// <summary>
///     The patterns that read a change of a list, such as the <c>ListChangesStream</c> of the result of
///     <c>map</c>. An open of <c>SodaFlow.FSharp</c> puts them in scope.
/// </summary>
[<AutoOpen>]
module ListChangePatterns =
    /// <summary>Names the kind of one operation of a list change, with its item and positions.</summary>
    /// <param name="operation">An operation from <c>Operations</c> of a list change.</param>
    /// <returns>
    ///     <c>ListInsert (item, index)</c>, <c>ListRemove (item, index)</c>,
    ///     <c>ListMove (item, oldIndex, index)</c>, or <c>ListReplace (oldItem, item, index)</c>.
    /// </returns>
    let (|ListInsert|ListRemove|ListMove|ListReplace|) (operation: ListOperation<'T>) =
        match operation.Kind with
        | ListOperationKind.Insert -> ListInsert(operation.Item, operation.Index)
        | ListOperationKind.Remove -> ListRemove(operation.Item, operation.Index)
        | ListOperationKind.Move -> ListMove(operation.Item, operation.OldIndex, operation.Index)
        | _ -> ListReplace(operation.OldItem, operation.Item, operation.Index)

    /// <summary>A reset with the new content, or the operations to apply in sequence.</summary>
    /// <param name="change">A change of a list.</param>
    /// <returns><c>ListReset items</c>, or <c>ListOperations operations</c>.</returns>
    let (|ListReset|ListOperations|) (change: ListChange<'T>) =
        if change.IsReset then
            ListReset change.ResetItems
        else
            ListOperations change.Operations
