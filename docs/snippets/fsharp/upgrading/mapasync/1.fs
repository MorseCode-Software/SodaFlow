open System.Threading
open System.Threading.Tasks
open SodaFlow.FSharp
open SodaFlow.FSharp.Async

type SearchResult = { Text: string }

let searchAsync (query: string) (token: CancellationToken) = Task.FromResult { Text = query }

let queries = sinkS<string>()
let results = sinkS<SearchResult>()
let errors = sinkS<exn>()
