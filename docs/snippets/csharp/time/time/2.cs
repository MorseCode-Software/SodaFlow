using SodaFlow;
using SodaFlow.Functional;

Stream<Unit> clicks = Stream.CreateSink<Unit>();
Behavior<double> now = Behavior.Constant(0.0);
