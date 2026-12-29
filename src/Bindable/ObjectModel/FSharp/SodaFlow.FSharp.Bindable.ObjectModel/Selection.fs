namespace SodaFlow.FSharp.Bindable.ObjectModel

open System
open System.Collections.Generic
open SodaFlow
open SodaFlow.Bindable.ObjectModel
open SodaFlow.FSharp

/// <summary>
///     A list and its selection, as one pair, over an <c>SingleSelection</c>. Bind <c>Items</c> to the
///     list of a selector control, and <c>Selected</c> to its selected item. Each choice of the user
///     goes to the selection as a request. Read the selection in the graph from the
///     <c>SelectedCell</c> of the <c>SingleSelection</c>. The list of the control must be <c>Items</c>
///     itself: put a filter in the graph. Dispose the pair.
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

/// The F# form of the pair. The core package builds the pair, and this type shows it with an option.
[<Sealed>]
type internal BindableSelection<'T> private (core: ISelectionCore<'T, 'T option>) =
    static member Create
        (selection: SingleSelection<'T>, scheduler: IBindingScheduler, handleWriteFailure: Action<BindableWriteFailure>)
        =
        let core =
            BindableCoreExtensionMethods.ToSelectionImpl(
                selection :> ISingleSelectionCore<'T, 'T option>,
                scheduler,
                handleWriteFailure
            )

        new BindableSelection<'T>(core)

    interface IBindableSelection<'T> with
        member _.Items = core.Items
        member _.Selected = core.Selected
        member _.SelectedOption = core.SelectedOption

    interface IDisposable with
        member _.Dispose() = core.Dispose()
