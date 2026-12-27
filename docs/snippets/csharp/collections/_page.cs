using System;
using System.Collections.Generic;
using SodaFlow;
using SodaFlow.Collections;

public sealed record AccountId(Guid Value, string Number, string Holder) : IIdentity<Guid>
{
    public Guid Key => this.Value;
}

public sealed record AccountState(long Balance, bool IsFrozen, bool IsOpen);

internal static IEnumerable<Item<AccountId, AccountState>> initialAccounts { get; } = [];

internal static ReactiveCollection<Guid, AccountId, AccountState> accounts { get; } =
    ReactiveCollection.Create<Guid, AccountId, AccountState>(initialAccounts);
