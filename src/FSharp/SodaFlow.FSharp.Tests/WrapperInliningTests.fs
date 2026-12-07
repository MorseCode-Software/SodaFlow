// The rule for NoInlining on the public functions of SodaFlow.FSharp, which CONTRIBUTING.md
// states. WrapperInlining in SodaFlow.FSharp.Tests.Assertions reads the IL of each function.
module SodaFlow.FSharp.Tests.WrapperInliningTests

open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

type ``Wrapper Inlining Tests``() =
    [<Test>]
    member _.``Each Function Has NoInlining If And Only If It Reaches A Member That A Caller Cannot See``() =
        WrapperInlining.EachMethodHasNoInliningIfAndOnlyIfItReachesAHiddenMember typeof<Time.ITimerHandle>.Assembly
