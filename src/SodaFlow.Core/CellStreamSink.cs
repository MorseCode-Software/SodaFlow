using System;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     A stream sink that a caller holds into a <see cref="Cell{T}" /> with Hold.
///     A cell must have a value from its construction, and the hold gives that
///     value.
/// </summary>
/// <typeparam name="T">The type of values in the cell sink.</typeparam>
[Obsolete(CellStreamSinkMessage.Type)]
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public class CellStreamSink<T> : StreamSink<T>
{
    internal CellStreamSink()
        : base(static (_, right) => right)
    {
    }

    internal CellStreamSink(Func<T, T, T> coalesce)
        : base(coalesce)
    {
    }
}

// The messages of the Obsolete attribute on CellStreamSink<T> and on the C# members that make it.
internal static class CellStreamSinkMessage
{
    internal const string Type =
        "Use StreamSink<T>. A stream sink whose function keeps the last value does the same: "
        + "StreamSink.Create(StreamSink<T>.KeepLatest) in C#, or sinkWithCoalesceS StreamSink.keepLatest in F#. "
        + "The next major version removes CellStreamSink<T>.";

    internal const string Create =
        "Use StreamSink.Create(StreamSink<T>.KeepLatest). The next major version removes this method.";

    internal const string CreateWithCoalesce =
        "Use StreamSink.Create<T>(coalesce). The next major version removes this method.";

    internal const string AsStreamSink =
        "The sink is a StreamSink<T> with no call. The next major version removes this method.";
}
