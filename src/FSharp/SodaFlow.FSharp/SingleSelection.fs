namespace SodaFlow.FSharp

open System
open System.Collections.Generic
open System.Runtime.CompilerServices
open SodaFlow

/// What the callback of a selection that cannot be empty gets, to choose an item. The selection
/// calls it only for a list that is not empty, where the selection is not valid. A callback that
/// selects the neighbor of the row that left keeps the index in the list:
/// <c>x.Items[max 0 (min x.LostIndex (x.Items.Count - 1))]</c>.
[<Struct; NoEquality; NoComparison>]
type SelectionFallback<'T> =
    {
        /// The new list. It is never empty. The callback must give one of its items.
        Items: IReadOnlyList<'T>
        /// The list before the transaction of the change.
        PreviousItems: IReadOnlyList<'T>
        /// The selection that the list does not hold. None where the selection was cleared.
        LostSelection: 'T option
        /// The index of LostSelection in PreviousItems, or -1.
        LostIndex: int
    }

/// <summary>
///     A list and its selection in the graph. The selection is always an item of the list, or
///     None. A view model shows it to a view through a bindable selection of the bindable
///     packages, which writes the choices of the user. A change of the list and a request of a
///     selection in the same transaction make one new selection, against the new list.
///     <c>SelectedCell</c> fires only where the selection changes.
/// </summary>
[<Sealed>]
type SingleSelection<'T> internal (core: SingleSelectionCore<'T, 'T option>) =
    /// The list.
    member val ItemsCell: Cell<IReadOnlyList<'T>> = core.ItemsCell

    /// The selection: always an item of the list, or None.
    member val SelectedCell: Cell<'T option> = core.SelectedCell

    interface ISingleSelectionCore<'T, 'T option> with
        member _.ItemsCell = core.ItemsCell
        member _.SelectedCell = core.SelectedCell
        member _.Kind = core.Kind
        member _.GivenComparer = core.GivenComparer
        member _.HasFallback = core.HasFallback
        member _.Select selection = core.Select selection

/// Creates an SingleSelection: a list and its selection in the graph.
[<Sealed; AbstractClass>]
type SingleSelection =
    static member private OptionKind<'T>() =
        SelectionOptionKind<'T, 'T option>(
            None,
            Func<'T, 'T option>(Some),
            Func<'T option, struct (bool * 'T)>(fun option ->
                match option with
                | Some value -> struct (true, value)
                | None -> struct (false, Unchecked.defaultof<'T>))
        )

    /// <summary>
    ///     Creates a list and its valid selection in the graph. <c>selectionsStream</c> has the
    ///     selections that the graph asks for. A selection that a view asks for in the same
    ///     transaction wins. <c>chooseSelection</c> keeps the selection from going empty: it gives
    ///     the item to select where the selection is not valid, only for a list that is not empty,
    ///     in the transaction of the change. It must give an item of the list, or the transaction
    ///     throws. The comparer compares two items. Where it finds a new value of the selected
    ///     item equal to the old one, the selection takes the new value. A struct is a new value
    ///     only where its own Equals finds a difference.
    /// </summary>
    [<MethodImpl(MethodImplOptions.NoInlining)>]
    static member Create<'T>
        (
            itemsCell: Cell<IReadOnlyList<'T>>,
            initialSelection: 'T option,
            ?selectionsStream: Stream<'T option>,
            ?chooseSelection: SelectionFallback<'T> -> 'T,
            ?comparer: IEqualityComparer<'T>
        ) : SingleSelection<'T> =
        if isNull (box itemsCell) then
            raise (ArgumentNullException(nameof itemsCell))

        let choose =
            match chooseSelection with
            | None -> null
            | Some choose ->
                Func<IReadOnlyList<'T>, IReadOnlyList<'T>, 'T option, int, 'T>(fun items previousItems lost lostIndex ->
                    choose
                        { Items = items
                          PreviousItems = previousItems
                          LostSelection = lost
                          LostIndex = lostIndex })

        let core =
            SingleSelectionCore<'T, 'T option>(
                itemsCell,
                initialSelection,
                selectionsStream |> Option.toObj,
                SingleSelection.OptionKind<'T>(),
                comparer |> Option.toObj,
                choose
            )

        SingleSelection<'T>(core)
