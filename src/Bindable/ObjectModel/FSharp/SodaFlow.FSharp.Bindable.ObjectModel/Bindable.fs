namespace SodaFlow.FSharp.Bindable.ObjectModel

open System
open SodaFlow
open SodaFlow.Bindable.ObjectModel

/// <summary>
///     A command with no parameter. Its stream fires <c>()</c> one time for each accepted call, and
///     the command ignores its <c>CommandParameter</c>.
/// </summary>
type IBindableAction =
    inherit IBindableAction<unit>

/// The commands that the factory builds for the F# surface.
module internal Bindable =
    type internal BindableAction(firings, isEnabled: Cell<bool> option, scheduler: IBindingScheduler) =
        inherit
            BindableCoreExtensionMethods.BindableAction<unit>(
                firings,
                isEnabled |> Option.defaultValue null,
                scheduler
            )

        // A parameterless command ignores its parameter, so nothing can be mistyped.
        override this.ValidateParameter _ = ()

        override this.SendValue(firings, _) = firings.SendImpl()

        interface IBindableAction

    type internal BindableOptionAction<'T>
        (firings, isEnabled: Cell<bool> option, scheduler: IBindingScheduler) =
        inherit
            BindableCoreExtensionMethods.BindableAction<'T option>(
                firings,
                isEnabled |> Option.defaultValue null,
                scheduler
            )

        static member private GetInvalidTypeException(value: obj) =
            InvalidOperationException(
                "The command parameter must be of type "
                + typeof<'T>.FullName
                + ", "
                + typeof<'T option>.FullName
                + ", or null, but it is "
                + value.GetType().FullName
                + "."
            )

        override this.ValidateParameter value =
            match value with
            | null
            | :? 'T
            | :? ('T option) -> ()
            | _ -> BindableOptionAction<'T>.GetInvalidTypeException value |> raise

        override this.SendValue(firings, value) =
            firings.SendImpl(
                match value with
                | null -> None
                | :? 'T as value -> Some value
                | :? ('T option) as value -> value
                | _ -> BindableOptionAction<'T>.GetInvalidTypeException value |> raise
            )
