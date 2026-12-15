// A SodaFlow transaction takes one lock for the full process. Thus, these tests do not run in
// parallel. TUnit runs tests in parallel by default, so this attribute says it.
module SodaFlow.Samples.FSharpCounter.ViewModels.Tests.AssemblyInfo

open TUnit.Core

[<assembly: NotInParallel>]
do ()
