// The rule for NoInlining on the public functions of SodaFlow.FSharp.Collections, which
// CONTRIBUTING.md states. WrapperInlining in SodaFlow.FSharp.Tests.Assertions reads the IL of each
// function.
module SodaFlow.Collections.Tests.WrapperInliningTests

open Microsoft.FSharp.Quotations.Patterns
open SodaFlow.Collections
open SodaFlow.Tests
open TUnit.Core

// The package has no public type. It has only the module SodaFlow.Collections, and typeof cannot
// name a module. Thus, the assembly comes from a quotation of a call of one function of the
// module. The compiler checks the name of the function.
let private package =
    match <@ fun (collection: ReactiveCollection<int, int, int>) -> snapshotCell collection @> with
    | Lambda(_, Call(_, method, _)) -> method.Module.Assembly
    | _ -> failwith "The quotation is not a lambda with one call."

type ``Wrapper Inlining Tests``() =
    [<Test>]
    member _.``Each Function Has NoInlining If And Only If It Reaches A Member That A Caller Cannot See``() =
        WrapperInlining.EachMethodHasNoInliningIfAndOnlyIfItReachesAHiddenMember package
