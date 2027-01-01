using SodaFlow;

internal sealed record Sensor(Cell<double> Reading);

Stream<Sensor> selection = Stream.CreateSink<Sensor>();
Sensor defaultSensor = new Sensor(Cell.Constant(0.0));
