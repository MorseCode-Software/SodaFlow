namespace SodaFlow.Bindable.ObjectModel

open System
open System.Collections.Generic
open SodaFlow

type IBindableFactory =
    abstract ToOneWay<'T> : cell: Cell<'T> * ?comparer: IEqualityComparer<'T> -> IOneWayBindableValue<'T>

    abstract ToTwoWay<'T> :
        cell: Cell<'T> * editsStreamSink: StreamSink<'T> * ?comparer: IEqualityComparer<'T> -> ITwoWayBindableValue<'T>

    abstract ToTwoWay<'T> : sink: CellSink<'T> * ?comparer: IEqualityComparer<'T> -> ITwoWayBindableValue<'T>

    abstract ToBindableAction<'T> :
        firingsStreamSink: StreamSink<'T> * ?isEnabledCell: Cell<bool> -> IBindableAction<'T>

    abstract ToBindableAction: firingsStreamSink: StreamSink<unit> * ?isEnabledCell: Cell<bool> -> IBindableAction

    /// A command whose CommandParameter can be null, a 'T, or a 'T option.
    abstract ToBindableOptionAction<'T> :
        firingsStreamSink: StreamSink<'T option> * ?isEnabledCell: Cell<bool> -> IBindableAction<'T option>

/// The one way to build a bindable. It holds one scheduler and gives that scheduler to each
/// object that it creates. An application captures the scheduler on the UI thread at its start,
/// with SynchronizationContextBindingScheduler.Capture, and gives the factory to each view model.
/// A test supplies BindingScheduler.Immediate.
type BindableFactory private (scheduler: IBindingScheduler, handleWriteFailure: Action<BindableWriteFailure> option) =
    do
        if isNull (box scheduler) then
            raise (ArgumentNullException(nameof scheduler))

    // A null keeps the throw of a write that failed on the binding thread.
    let handler = handleWriteFailure |> Option.toObj

    static let requireHandler (handleWriteFailure: BindableWriteFailure -> unit) =
        if isNull (box handleWriteFailure) then
            raise (ArgumentNullException(nameof handleWriteFailure))

        Action<BindableWriteFailure>(handleWriteFailure)

    /// Builds bindable objects with the given scheduler.
    new(scheduler: IBindingScheduler) = BindableFactory(scheduler, None)

    /// Builds bindable objects with the given scheduler. Each write from the view that the graph
    /// throws on in a two-way value goes to handleWriteFailure, on the binding thread. When the
    /// handler returns, the application continues. When it throws, the exception goes to the
    /// binding thread, as with no handler. Without a handler, the scheduler throws each such write
    /// on the binding thread. On a dispatcher, the exception then goes to the unhandled-exception
    /// event with each other throw. A throw from a handler of PropertyChanged or
    /// CanExecuteChanged does not come here. See BindableWriteFailure.
    new(scheduler: IBindingScheduler, handleWriteFailure: BindableWriteFailure -> unit) =
        BindableFactory(scheduler, Some(requireHandler handleWriteFailure))

    interface IBindableFactory with
        member this.ToOneWay(cell, comparer) =
            BindableCoreExtensionMethods.ToOneWayImpl(cell, scheduler, comparer |> Option.defaultValue null)

        member this.ToTwoWay(cell, editsStreamSink, comparer) =
            BindableCoreExtensionMethods.ToTwoWayImpl(
                cell,
                editsStreamSink,
                scheduler,
                comparer |> Option.defaultValue null,
                handler
            )

        member this.ToTwoWay(sink, comparer) =
            BindableCoreExtensionMethods.ToTwoWayImpl(sink, scheduler, comparer |> Option.defaultValue null, handler)

        member this.ToBindableAction(firingsStreamSink, isEnabledCell: Cell<bool> option) =
            BindableCoreExtensionMethods.ToBindableActionImpl(
                firingsStreamSink,
                scheduler,
                isEnabledCell |> Option.defaultValue null
            )

        member this.ToBindableAction(firingsStreamSink, isEnabledCell: Cell<bool> option) : IBindableAction =
            new Bindable.BindableAction(firingsStreamSink, isEnabledCell, scheduler)

        member this.ToBindableOptionAction(firingsStreamSink, isEnabledCell: Cell<bool> option) =
            new Bindable.BindableOptionAction<_>(firingsStreamSink, isEnabledCell, scheduler)
