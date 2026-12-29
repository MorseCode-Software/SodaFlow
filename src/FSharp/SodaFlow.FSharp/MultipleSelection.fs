namespace SodaFlow.FSharp

open System
open System.Collections.Generic
open System.Runtime.CompilerServices
open SodaFlow

/// <summary>
///     Creates a selection of several items of a list. For the items of a reactive collection, use
///     <c>createMultipleSelection</c> of the collections package.
/// </summary>
[<Sealed; AbstractClass>]
type MultipleSelection =
    /// <summary>
    ///     Makes a selection of several items of a list. <c>initialSelection</c> has the items that are
    ///     selected first, and an item that the list does not have is left out. <c>selectionsStreams</c>
    ///     has the requests that change the selection. In one transaction, they apply in the sequence of
    ///     these streams. The comparer tells if two items are the same item. For a new list with an equal
    ///     item, the selection has the object of the new list.
    /// </summary>
    /// <remarks>
    ///     With no comparer, an item that changes, and is then not equal to the old one, is a different
    ///     item and is not selected. Give a comparer of an id to keep it selected.
    /// </remarks>
    [<MethodImpl(MethodImplOptions.NoInlining)>]
    static member Create<'T>
        (
            itemsCell: Cell<IReadOnlyList<'T>>,
            initialSelection: seq<'T>,
            selectionsStreams: seq<Stream<SelectionEdit<'T>>>,
            ?comparer: IEqualityComparer<'T>
        ) : MultipleSelection<'T> =
        if isNull (box itemsCell) then
            raise (ArgumentNullException(nameof itemsCell))

        if isNull (box initialSelection) then
            raise (ArgumentNullException(nameof initialSelection))

        if isNull (box selectionsStreams) then
            raise (ArgumentNullException(nameof selectionsStreams))

        ListSelection.CreateMultipleSelectionImpl(
            itemsCell,
            initialSelection,
            (match comparer with
             | Some comparer -> comparer
             | None -> EqualityComparer<'T>.Default :> IEqualityComparer<'T>),
            selectionsStreams
        )
