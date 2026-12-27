using SodaFlow;
using SodaFlow.Collections;

internal sealed record Deposit(long Amount);

internal interface IAccountRowViewModel
{
    Stream<Deposit> DepositsStream { get; }
}

MappedItems<IAccountRowViewModel> rows = null!;
