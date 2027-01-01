open System
open System.Threading
open System.Threading.Tasks

type SearchResult = { Text: string }

type SaveRequest = { DocumentId: int }

type SaveReceipt = { DocumentId: int }

type Document = { Text: string }

let reportUnhandled (error: exn) = ()

let searchAsync (query: string) (token: CancellationToken) =
    Task.FromResult { SearchResult.Text = query }
