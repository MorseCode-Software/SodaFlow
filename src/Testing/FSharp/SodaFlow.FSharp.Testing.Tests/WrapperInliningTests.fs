// The rule for NoInlining on the public functions of SodaFlow.FSharp.Testing, which CONTRIBUTING.md
// states. This package reaches no member that a caller cannot see, thus no function has the
// attribute. WrapperInlining in SodaFlow.FSharp.Tests.Assertions reads the IL of each function.
module SodaFlow.FSharp.Testing.Tests.WrapperInliningTests

open SodaFlow.FSharp.Testing
open SodaFlow.Tests
open TUnit.Core

type ``Wrapper Inlining Tests``() =
    [<Test>]
    member _.``Each Function Has NoInlining If And Only If It Reaches A Member That A Caller Cannot See``() =
        WrapperInlining.EachMethodHasNoInliningIfAndOnlyIfItReachesAHiddenMember typeof<ManualTimerSystem<int>>.Assembly
