using System;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     A cell that lets a caller send values into it. It connects the world of I/O
///     to the world of FRP. To give read access only, give the
///     <see cref="CellSink{T}" /> as a <see cref="Cell{T}" />. That is a conversion
///     to the base type, which AsCell does in C#.
/// </summary>
/// <typeparam name="T">The type of values in the cell sink.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public class CellSink<T> : Cell<T>
{
    private readonly CellStreamSink<T> streamSink;

    internal CellSink(T initialValue)
        : this(streamSink: new CellStreamSink<T>(), initialValue: initialValue)
    {
    }

    internal CellSink(T initialValue, Func<T, T, T> coalesce)
        : this(streamSink: new CellStreamSink<T>(coalesce), initialValue: initialValue)
    {
    }

    private CellSink(CellStreamSink<T> streamSink, T initialValue)
        : base(stream: streamSink, initialValue: initialValue) =>
        this.streamSink = streamSink;

    internal void SendImpl(T a) => this.streamSink.SendImpl(a);
}
