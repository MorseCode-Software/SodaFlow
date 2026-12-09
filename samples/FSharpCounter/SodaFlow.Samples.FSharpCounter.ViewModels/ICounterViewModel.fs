namespace SodaFlow.Samples.FSharpCounter.ViewModels

open System
open SodaFlow.Bindable.ObjectModel
open SodaFlow.FSharp.Bindable.ObjectModel

/// <summary>
///     The contract that the view binds to.
/// </summary>
/// <remarks>
///     <para>
///         This is the contract of the C# Counter, written in F#. It cannot be
///         the C# interface, because the F# bindable package has its own
///         <c>IBindableAction</c>, over <c>unit</c>.
///     </para>
///     <para>
///         It has only the bound members. <c>CounterViewModel.create</c> is
///         not on it, because a view does not build a view model.
///         <c>IDisposable</c> is part of the contract: the code that built one
///         must release it.
///     </para>
/// </remarks>
type ICounterViewModel =
    inherit IDisposable

    /// <summary>The current count, for code that uses the number.</summary>
    abstract Count: IOneWayBindableValue<int>

    /// <summary>The count as text, in the format of the current culture.</summary>
    abstract CountText: IOneWayBindableValue<string>

    abstract Increment: IBindableAction

    abstract Decrement: IBindableAction

    /// <summary>This is enabled only when the count is not zero.</summary>
    abstract Reset: IBindableAction
