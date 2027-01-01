open System
open SodaFlow.FSharp

let opened = sinkS<SodaFlow.Collections.Item<AccountId, AccountState>>()
let closed = sinkS<Guid>()
let selectedKey = Guid.Empty
