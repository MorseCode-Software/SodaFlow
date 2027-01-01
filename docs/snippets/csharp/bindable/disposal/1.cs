using System;
using SodaFlow;
using SodaFlow.Bindable.ObjectModel;

internal sealed partial class AccountViewModel : IDisposable
{
}

internal sealed class Account
{
    public Cell<string> NameCell { get; } = Cell.Constant("name");

    public StreamSink<decimal> Deposits { get; } = Stream.CreateSink<decimal>();
}
