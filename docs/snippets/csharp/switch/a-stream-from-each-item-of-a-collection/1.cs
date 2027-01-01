using System.Collections.Generic;
using SodaFlow;

internal sealed record Deposit(long Amount);

internal sealed record Row(Stream<Deposit> DepositsStream);

Cell<IReadOnlyList<Row>> rows = Cell.Constant<IReadOnlyList<Row>>([]);
