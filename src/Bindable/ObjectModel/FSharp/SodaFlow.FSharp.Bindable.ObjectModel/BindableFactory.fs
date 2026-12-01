namespace SodaFlow.Bindable.ObjectModel

open System
open System.Collections.Generic
open SodaFlow

type IBindableFactory =
    abstract CreateOneWay<'T> : cell: Cell<'T> * ?comparer: IEqualityComparer<'T> -> IOneWayBindableValue<'T>

    abstract CreateTwoWay<'T> :
        cell: Cell<'T> * editsStreamSink: StreamSink<'T> * ?comparer: IEqualityComparer<'T> -> ITwoWayBindableValue<'T>

    abstract CreateTwoWay<'T> : sink: CellSink<'T> * ?comparer: IEqualityComparer<'T> -> ITwoWayBindableValue<'T>

    abstract CreateBindableAction<'T> :
        firingsStreamSink: StreamSink<'T> * ?isEnabledCell: Cell<bool> -> IBindableAction<'T>

    abstract CreateBindableAction: firingsStreamSink: StreamSink<unit> * ?isEnabledCell: Cell<bool> -> IBindableAction

    /// A command whose CommandParameter can be null, a 'T, or a 'T option.
    abstract CreateBindableOptionAction<'T> :
        firingsStreamSink: StreamSink<'T option> * ?isEnabledCell: Cell<bool> -> IBindableAction<'T option>

/// The one way to build a bindable. It holds one scheduler and gives that scheduler to each
/// object that it creates. An application captures the scheduler on the UI thread at its start,
/// with SynchronizationContextBindingScheduler.Capture, and gives the factory to each view model.
/// A test supplies BindingScheduler.Immediate.
[<Sealed>]
type BindableFactory(scheduler: IBindingScheduler) =
    do
        if isNull (box scheduler) then
            raise (ArgumentNullException(nameof scheduler))

    interface IBindableFactory with
        member this.CreateOneWay(cell, comparer) =
            BindableCoreExtensionMethods.ToOneWayImpl(cell, scheduler, comparer |> Option.defaultValue null)

        member this.CreateTwoWay(cell, editsStreamSink, comparer) =
            BindableCoreExtensionMethods.ToTwoWayImpl(
                cell,
                editsStreamSink,
                scheduler,
                comparer |> Option.defaultValue null
            )

        member this.CreateTwoWay(sink, comparer) =
            BindableCoreExtensionMethods.ToTwoWayImpl(sink, scheduler, comparer |> Option.defaultValue null)

        member this.CreateBindableAction(firingsStreamSink, isEnabledCell: Cell<bool> option) =
            BindableCoreExtensionMethods.ToBindableActionImpl(
                firingsStreamSink,
                scheduler,
                isEnabledCell |> Option.defaultValue null
            )

        member this.CreateBindableAction(firingsStreamSink, isEnabledCell: Cell<bool> option) : IBindableAction =
            new Bindable.BindableAction(firingsStreamSink, isEnabledCell, scheduler)

        member this.CreateBindableOptionAction(firingsStreamSink, isEnabledCell: Cell<bool> option) =
            new Bindable.BindableOptionAction<_>(firingsStreamSink, isEnabledCell, scheduler)

/// The functions that make a BindableFactory.
[<RequireQualifiedAccess>]
[<CompilationRepresentation(CompilationRepresentationFlags.ModuleSuffix)>]
module BindableFactory =
    /// <summary>
    ///     Makes a factory that gives <paramref name="scheduler" /> to each bindable that it creates.
    ///     F# implements an interface explicitly, thus a <c>BindableFactory</c> has no member that a
    ///     caller can use until it is cast to <c>IBindableFactory</c>. This function gives that
    ///     interface, and the caller writes no cast.
    /// </summary>
    /// <param name="scheduler">The scheduler that each bindable posts its changes to.</param>
    /// <returns>The factory, as an <c>IBindableFactory</c>.</returns>
    let create (scheduler: IBindingScheduler) : IBindableFactory = BindableFactory(scheduler) :> IBindableFactory
