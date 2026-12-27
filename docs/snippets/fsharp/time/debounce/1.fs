open System
open SodaFlow.FSharp
open SodaFlow.FSharp.Time

let timers: ITimerSystem<DateTime> = Unchecked.defaultof<_>
let query = constantC ""
