open System.Threading
open System.Threading.Tasks
open SodaFlow.FSharp
open SodaFlow.FSharp.Async

let saves = sinkS<Document>()

let reportSaveFailure (error: exn) = ()

let saveAsync (document: Document) (token: CancellationToken) : Task = Task.CompletedTask
