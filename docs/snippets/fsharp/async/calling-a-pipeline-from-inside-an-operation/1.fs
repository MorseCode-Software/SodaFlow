open SodaFlow
open SodaFlow.Async
open SodaFlow.FSharp
open SodaFlow.FSharp.Async

let saver: AsyncMapStatus<SaveRequest, SaveReceipt> = Unchecked.defaultof<_>
let request = { SaveRequest.DocumentId = 1 }
let currentRequest = constantC request
let pendingRequest = constantC (Some request)
