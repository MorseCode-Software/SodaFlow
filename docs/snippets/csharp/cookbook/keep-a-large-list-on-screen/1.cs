using System;
using System.Collections.Generic;
using System.Globalization;
using SodaFlow;
using SodaFlow.Bindable.ObjectModel;
using SodaFlow.Collections;

internal sealed record AccountIdentity(int Number) : IIdentity<int>
{
    public int Key => this.Number;
}

internal sealed record AccountState(long Balance, bool IsFrozen);

internal sealed class AccountRowViewModel : IDisposable
{
    public AccountRowViewModel(IOneWayBindableValue<string> number, IOneWayBindableValue<long> balance)
    {
    }

    public void Dispose()
    {
    }
}

internal const int PageSize = 20;

IEnumerable<Item<AccountIdentity, AccountState>> seed = [];
Stream<CollectionEdit<int, AccountIdentity, AccountState>> deposits =
    Stream.CreateSink<CollectionEdit<int, AccountIdentity, AccountState>>();
Cell<int> offset = Cell.Constant(0);
IBindableFactory bindableFactory = null!;
