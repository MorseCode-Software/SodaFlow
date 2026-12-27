using System;
using SodaFlow;
using SodaFlow.Functional;
using SodaFlow.Time;

internal static class Log
{
    public static void Error(Exception exception)
    {
    }
}

Stream<Unit> clicks = Stream.CreateSink<Unit>();
