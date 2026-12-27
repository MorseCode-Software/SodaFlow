open System
open SodaFlow
open SodaFlow.Collections

type AccountId =
    { Value: Guid
      Name: string }

    interface IIdentity<Guid> with
        member this.Key = this.Value

type AccountState = { Balance: int64; IsFrozen: bool }

let keyOf (identity: AccountId) = identity.Value

let initialAccounts: Item<AccountId, AccountState> list = []
