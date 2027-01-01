open System.Threading
open SodaFlow
open SodaFlow.FSharp

let prices = sinkS<decimal>()
let chart = ResizeArray<decimal>()
