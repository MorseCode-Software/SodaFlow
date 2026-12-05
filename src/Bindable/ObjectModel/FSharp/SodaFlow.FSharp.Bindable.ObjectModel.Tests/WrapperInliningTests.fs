// The rule for NoInlining on the public functions of SodaFlow.FSharp.Bindable.ObjectModel, which
// CONTRIBUTING.md states. WrapperInlining in SodaFlow.FSharp.Tests.Assertions reads the IL of each
// function.
module SodaFlow.FSharp.Bindable.ObjectModel.Tests.WrapperInliningTests

open SodaFlow.Bindable.ObjectModel
open SodaFlow.FSharp.Bindable.ObjectModel
open SodaFlow.Tests
open TUnit.Core

type ``Wrapper Inlining Tests``() =
    [<Test>]
    member _.``Each Function Has NoInlining If And Only If It Reaches A Member That A Caller Cannot See``() =
        WrapperInlining.EachMethodHasNoInliningIfAndOnlyIfItReachesAHiddenMember typeof<BindableFactory>.Assembly

