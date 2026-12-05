using System;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     A stream sink that a caller holds into a <see cref="Cell{T}" /> with Hold.
///     A cell must have a value from its construction, and the hold gives that
///     value.
/// </summary>
/// <typeparam name="T">The type of values in the cell sink.</typeparam>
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
