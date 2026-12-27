using SodaFlow;
using SodaFlow.Functional;

internal sealed record Form(bool IsValid);

Cell<Form> form = Cell.Constant(new Form(IsValid: true));
Stream<Unit> clicks = Stream.CreateSink<Unit>();
