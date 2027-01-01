using SodaFlow;

internal sealed record Command(string Name);

Stream<Command> fromKeyboard = Stream.CreateSink<Command>();
Stream<Command> fromMouse = Stream.CreateSink<Command>();
Stream<Command> fromNetwork = Stream.CreateSink<Command>();
