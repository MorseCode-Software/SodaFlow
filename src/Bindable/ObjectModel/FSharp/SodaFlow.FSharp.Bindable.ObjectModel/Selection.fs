namespace SodaFlow.FSharp.Bindable.ObjectModel

open System
open System.Collections.Generic
open SodaFlow
open SodaFlow.Bindable.ObjectModel

/// <summary>
///     A list and its selection, as one pair. Bind <c>Items</c> to the list of a selector control,
///     and <c>Selected</c> to its selected item. The graph never holds a selection that the list
///     does not hold: the cell of <c>SelectedOption</c> has no selection in the transaction of such
///     a list. The pair then sends the correction to the sink of the selection, in a transaction
///     right after it, before another thread can come between. A listener of the sink sees the two
///     updates. The list of the control must be <c>Items</c> itself: put a filter in the graph.
///     Dispose the pair.
/// </summary>
type IBindableSelection<'T> =
    inherit IBindable

    /// The list, for the items of the control.
    abstract Items: IOneWayBindableValue<IReadOnlyList<'T>>

    /// The selection, for the selected item of the control: null, or an item. A write of an object
    /// that is not a 'T is no selection.
    abstract Selected: ITwoWayBindableValue<obj>

    /// The same selection as an option, for a control that takes one, or through a converter. Its
    /// cell is the valid selection of the graph.
    abstract SelectedOption: ITwoWayBindableValue<'T option>

/// What the callback of a selection that cannot be empty gets, to choose an item. The pair calls it
/// only for a list that is not empty, where the selection is not valid.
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

/// The F# form of the pair. The core package builds the pair, and this type shows it with an option.
[<Sealed>]
type internal BindableSelection<'T> private (core: ISelectionCore<'T, 'T option>) =
    static let optionKind =
        SelectionOptionKind<'T, 'T option>(
            None,
            Func<'T, 'T option>(Some),
            Func<'T option, struct (bool * 'T)>(fun option ->
                match option with
                | Some value -> struct (true, value)
                | None -> struct (false, Unchecked.defaultof<'T>))
        )

    static member Create
        (
            itemsCell: Cell<IReadOnlyList<'T>>,
            selectedCell: Cell<'T option>,
            write: Action<'T option>,
            scheduler: IBindingScheduler,
            comparer: IEqualityComparer<'T> option,
            handleWriteFailure: Action<BindableWriteFailure>,
            chooseSelection: (SelectionFallback<'T> -> 'T) option
        ) =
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
            BindableCoreExtensionMethods.ToSelectionImpl(
                itemsCell,
                selectedCell,
                write,
                optionKind,
                scheduler,
                comparer |> Option.defaultValue null,
                handleWriteFailure,
                choose
            )

        new BindableSelection<'T>(core)

    interface IBindableSelection<'T> with
        member _.Items = core.Items
        member _.Selected = core.Selected
        member _.SelectedOption = core.SelectedOption

    interface IDisposable with
        member _.Dispose() = core.Dispose()
