namespace SodaFlow.FSharp.Bindable.ObjectModel

open System
open System.Collections.Generic
open SodaFlow
open SodaFlow.Bindable.ObjectModel

// The command of the general CreateBindableAction for each type of sink. A unit and an option are
// null at run time. A binding gives a null or a value of the inner type as its CommandParameter. A
// command whose parameter must be a 'T throws for each of those. Thus, a sink of unit gets the
// command that ignores its parameter. A sink of an option gets the command that accepts a null, a
// value, or an option.
//
// The correct call for an option sink is CreateBindableOptionAction, and for a unit sink the
// overload with no type parameter. This selection is for a caller that comes to the general member
// with one of those sinks. That occurs by accident, or from a function that is generic in 'T. Such
// a function can call no other member. An option has a method with its own name because F# cannot
// select between an overload for StreamSink<'T> and one for StreamSink<'T option>. It reports
// FS0041 for a sink of an option.
module private ActionOfASink =
    let private optionActionType = typedefof<Bindable.BindableOptionAction<_>>

    let make<'T> (streamSink: StreamSink<'T>) (isEnabledCell: Cell<bool> option) (scheduler: IBindingScheduler) =
        let parameterType = typeof<'T>

        if parameterType = typeof<unit> then
            let command =
                new Bindable.BindableAction(unbox<StreamSink<unit>>(box streamSink), isEnabledCell, scheduler)

            unbox<IBindableAction<'T>>(box command)
        elif
            parameterType.IsGenericType
            && parameterType.GetGenericTypeDefinition() = typedefof<option<_>>
        then
            // The inner type is known only here, thus reflection makes the command, one time for
            // each command.
            let commandType =
                optionActionType.MakeGenericType(parameterType.GetGenericArguments())

            let command =
                Activator.CreateInstance(commandType, [| box streamSink; box isEnabledCell; box scheduler |])

            unbox<IBindableAction<'T>> command
        else
            BindableCoreExtensionMethods.ToBindableActionImpl(
                streamSink,
                scheduler,
                isEnabledCell |> Option.defaultValue null
            )

/// <summary>
///     The functions that give you a bindable. A caller supplies an <c>IBindingScheduler</c> through
///     the constructor of <c>BindableFactory</c>, thus a test can replace it.
/// </summary>
type IBindableFactory =
    /// <summary>Shows a cell as a bindable property that a caller cannot write.</summary>
    abstract CreateOneWay<'T> : cell: Cell<'T> * ?comparer: IEqualityComparer<'T> -> IOneWayBindableValue<'T>

    /// <summary>
    ///     Shows a cell as a two-way bindable property, and sends the writes of the view into
    ///     <c>editsStreamSink</c>.
    /// </summary>
    abstract CreateTwoWay<'T> :
        cell: Cell<'T> * editsStreamSink: StreamSink<'T> * ?comparer: IEqualityComparer<'T> -> ITwoWayBindableValue<'T>

    /// <summary>
    ///     Shows a cell sink as a two-way bindable property. This is the simplest condition. The view
    ///     is the only writer, and the sink holds the value that is the authority.
    /// </summary>
    abstract CreateTwoWay<'T> : cellSink: CellSink<'T> * ?comparer: IEqualityComparer<'T> -> ITwoWayBindableValue<'T>

    /// <summary>
    ///     Shows a cell as a two-way bindable property with its errors, and sends the writes of the view into
    ///     <c>editsStreamSink</c>. The default equality comparer of <c>'T</c> tells if a value changed.
    /// </summary>
    /// <remarks>
    ///     The graph decides the errors. A wrong value stays in the cell, unless the graph refuses it. The errors
    ///     arrive in a job after the job of the value. That is a second job for the transaction, where each other
    ///     bindable gives one job for each transaction and scheduler. Thus, a handler of <c>PropertyChanged</c> of
    ///     <c>Value</c> that reads the errors gets the errors from before that transaction. Use one errors cell for
    ///     each validated property. A rule over two fields puts its error in the errors cell of the property that
    ///     shows it.
    /// </remarks>
    abstract CreateTwoWay<'T> :
        cell: Cell<'T> * editsStreamSink: StreamSink<'T> * errorsCell: Cell<IReadOnlyList<string>> ->
            IValidatedBindableValue<'T>

    /// <summary>
    ///     Shows a cell as a two-way bindable property with its errors, and sends the writes of the view into
    ///     <c>editsStreamSink</c>. The comparer tells if a value changed.
    /// </summary>
    /// <remarks>
    ///     The graph decides the errors. A wrong value stays in the cell, unless the graph refuses it. The errors
    ///     arrive in a job after the job of the value. That is a second job for the transaction, where each other
    ///     bindable gives one job for each transaction and scheduler. Thus, a handler of <c>PropertyChanged</c> of
    ///     <c>Value</c> that reads the errors gets the errors from before that transaction. Use one errors cell for
    ///     each validated property. A rule over two fields puts its error in the errors cell of the property that
    ///     shows it.
    /// </remarks>
    abstract CreateTwoWay<'T> :
        cell: Cell<'T> *
        editsStreamSink: StreamSink<'T> *
        comparer: IEqualityComparer<'T> *
        errorsCell: Cell<IReadOnlyList<string>> ->
            IValidatedBindableValue<'T>

    /// <summary>
    ///     Shows a cell sink as a two-way bindable property with its errors. The view is the only writer, and the
    ///     sink holds the value that is the authority. The default equality comparer of <c>'T</c> tells if a value
    ///     changed.
    /// </summary>
    /// <remarks>
    ///     The graph decides the errors. A wrong value stays in the cell, unless the graph refuses it. The errors
    ///     arrive in a job after the job of the value. That is a second job for the transaction, where each other
    ///     bindable gives one job for each transaction and scheduler. Thus, a handler of <c>PropertyChanged</c> of
    ///     <c>Value</c> that reads the errors gets the errors from before that transaction. Use one errors cell for
    ///     each validated property. A rule over two fields puts its error in the errors cell of the property that
    ///     shows it.
    /// </remarks>
    abstract CreateTwoWay<'T> :
        cellSink: CellSink<'T> * errorsCell: Cell<IReadOnlyList<string>> -> IValidatedBindableValue<'T>

    /// <summary>
    ///     Shows a cell sink as a two-way bindable property with its errors. The view is the only writer, and the
    ///     sink holds the value that is the authority. The comparer tells if a value changed.
    /// </summary>
    /// <remarks>
    ///     The graph decides the errors. A wrong value stays in the cell, unless the graph refuses it. The errors
    ///     arrive in a job after the job of the value. That is a second job for the transaction, where each other
    ///     bindable gives one job for each transaction and scheduler. Thus, a handler of <c>PropertyChanged</c> of
    ///     <c>Value</c> that reads the errors gets the errors from before that transaction. Use one errors cell for
    ///     each validated property. A rule over two fields puts its error in the errors cell of the property that
    ///     shows it.
    /// </remarks>
    abstract CreateTwoWay<'T> :
        cellSink: CellSink<'T> * comparer: IEqualityComparer<'T> * errorsCell: Cell<IReadOnlyList<string>> ->
            IValidatedBindableValue<'T>

    /// <summary>
    ///     Shows a list, such as the result of <c>map</c>, to a list control. The control gets each
    ///     change by position, on the binding thread. Bind <c>ItemsSource</c> to it, with no <c>.Value</c>.
    /// </summary>
    abstract CreateList<'T> : list: ReactiveList<'T> -> IBindableList<'T>

    /// A command that carries its CommandParameter, which must be a 'T. A sink of an option or of
    /// unit that comes here gets the command of CreateBindableOptionAction, or a command that ignores
    /// its parameter. A function that is generic in 'T comes here with each type of sink.
    abstract CreateBindableAction<'T> :
        firingsStreamSink: StreamSink<'T> * ?isEnabledCell: Cell<bool> -> IBindableAction<'T>

    /// A command with no parameter. It ignores its CommandParameter.
    abstract CreateBindableAction: firingsStreamSink: StreamSink<unit> * ?isEnabledCell: Cell<bool> -> IBindableAction

    /// A command whose CommandParameter can be null, a 'T, or a 'T option.
    abstract CreateBindableOptionAction<'T> :
        firingsStreamSink: StreamSink<'T option> * ?isEnabledCell: Cell<bool> -> IBindableAction<'T option>

/// The one way to build a bindable. It holds one scheduler and gives that scheduler to each
/// object that it creates. An application captures the scheduler on the UI thread at its start,
/// with SynchronizationContextBindingScheduler.Capture, and gives the factory to each view model.
/// A test supplies BindingScheduler.Immediate.
[<Sealed>]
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
        member this.CreateOneWay(cell, comparer) =
            BindableCoreExtensionMethods.ToOneWayImpl(cell, scheduler, comparer |> Option.defaultValue null)

        member this.CreateTwoWay
            (cell: Cell<'T>, editsStreamSink: StreamSink<'T>, comparer: IEqualityComparer<'T> option)
            : ITwoWayBindableValue<'T> =
            BindableCoreExtensionMethods.ToTwoWayImpl(
                cell,
                editsStreamSink,
                scheduler,
                comparer |> Option.defaultValue null,
                handler
            )

        member this.CreateTwoWay
            (cellSink: CellSink<'T>, comparer: IEqualityComparer<'T> option)
            : ITwoWayBindableValue<'T> =
            BindableCoreExtensionMethods.ToTwoWayImpl(
                cellSink,
                scheduler,
                comparer |> Option.defaultValue null,
                handler
            )

        member this.CreateTwoWay
            (cell: Cell<'T>, editsStreamSink: StreamSink<'T>, errorsCell: Cell<IReadOnlyList<string>>)
            : IValidatedBindableValue<'T> =
            BindableCoreExtensionMethods.ToValidatedTwoWayImpl(
                cell,
                editsStreamSink,
                errorsCell,
                scheduler,
                null,
                handler
            )

        member this.CreateTwoWay
            (
                cell: Cell<'T>,
                editsStreamSink: StreamSink<'T>,
                comparer: IEqualityComparer<'T>,
                errorsCell: Cell<IReadOnlyList<string>>
            ) : IValidatedBindableValue<'T> =
            BindableCoreExtensionMethods.ToValidatedTwoWayImpl(
                cell,
                editsStreamSink,
                errorsCell,
                scheduler,
                comparer,
                handler
            )

        member this.CreateTwoWay
            (cellSink: CellSink<'T>, errorsCell: Cell<IReadOnlyList<string>>)
            : IValidatedBindableValue<'T> =
            BindableCoreExtensionMethods.ToValidatedTwoWayImpl(cellSink, errorsCell, scheduler, null, handler)

        member this.CreateTwoWay
            (cellSink: CellSink<'T>, comparer: IEqualityComparer<'T>, errorsCell: Cell<IReadOnlyList<string>>)
            : IValidatedBindableValue<'T> =
            BindableCoreExtensionMethods.ToValidatedTwoWayImpl(cellSink, errorsCell, scheduler, comparer, handler)

        member this.CreateList(list) =
            BindableCoreExtensionMethods.ToBindableListImpl(list, scheduler)

        member this.CreateBindableAction<'T>
            (firingsStreamSink: StreamSink<'T>, isEnabledCell: Cell<bool> option)
            : IBindableAction<'T> =
            ActionOfASink.make firingsStreamSink isEnabledCell scheduler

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
    let create (scheduler: IBindingScheduler) : IBindableFactory =
        BindableFactory(scheduler) :> IBindableFactory

    /// <summary>
    ///     Makes a factory that gives <paramref name="scheduler" /> to each bindable that it creates,
    ///     and gives each write that failed in a two-way value to <paramref name="handleWriteFailure" />.
    ///     It gives the factory as an <c>IBindableFactory</c>, as <c>create</c> does.
    /// </summary>
    /// <param name="scheduler">The scheduler that each bindable posts its changes to.</param>
    /// <param name="handleWriteFailure">
    ///     Gets each write from the view that the graph threw on, on the binding thread. See the
    ///     constructor of <c>BindableFactory</c> that takes it.
    /// </param>
    /// <returns>The factory, as an <c>IBindableFactory</c>.</returns>
    let createWithWriteFailureHandler
        (scheduler: IBindingScheduler)
        (handleWriteFailure: BindableWriteFailure -> unit)
        : IBindableFactory =
        BindableFactory(scheduler, handleWriteFailure) :> IBindableFactory
