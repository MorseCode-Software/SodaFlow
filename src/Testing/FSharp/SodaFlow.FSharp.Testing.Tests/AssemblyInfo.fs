// SodaFlow puts each transaction in sequence behind one lock for the full process, and a timer
// system installs a hook that runs at the start of each transaction. Thus, these tests cannot run
// at the same time. TUnit runs tests at the same time by default, thus this code must give the
// constraint.
module SodaFlow.FSharp.Testing.Tests.AssemblyInfo

open TUnit.Core

[<assembly: NotInParallel>]
do ()
