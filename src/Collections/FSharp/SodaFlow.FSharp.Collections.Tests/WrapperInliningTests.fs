// The rule for NoInlining on the public functions of SodaFlow.FSharp.Collections, which
// CONTRIBUTING.md states. WrapperInlining in SodaFlow.FSharp.Tests.Assertions reads the IL of each
// function.
module SodaFlow.FSharp.Collections.Tests.WrapperInliningTests

open Microsoft.FSharp.Quotations.Patterns
open SodaFlow.Collections
open SodaFlow.FSharp.Collections
open SodaFlow.Tests
open TUnit.Core

// The package has no public type. It has only the module SodaFlow.FSharp.Collections, and
// typeof cannot name a module. Thus, the assembly comes from a quotation of a call of one function
// of the module. The compiler checks the name of the function. The quotation gives the assembly of
// the function that the name resolves to. If the function moves to a different assembly, or an
// open hides it, the quotation gives a different assembly. Thus, the test checks the name of the
// assembly before it reads the IL.
let private package =
    match <@ fun (collection: ReactiveCollection<int, int, int>) -> snapshotCell collection @> with
    | Lambda(_, Call(_, method, _)) -> method.Module.Assembly
    | _ -> failwith "The quotation is not a lambda with one call."

type ``Wrapper Inlining Tests``() =
    [<Test>]
    member _.``Each Function Has NoInlining If And Only If It Reaches A Member That A Caller Cannot See``() =
        task {
            do!
                Expect.Equal(
                    "SodaFlow.FSharp.Collections",
                    package.GetName().Name,
                    "the quotation must name a function of the package that this project checks"
                )

            do! WrapperInlining.EachMethodHasNoInliningIfAndOnlyIfItReachesAHiddenMember package
        }
