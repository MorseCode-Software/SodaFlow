using System;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     The operations available on a <see cref="CellStreamSink{T}" />.
/// </summary>
[Obsolete(CellStreamSinkMessage.AsStreamSink)]
[PublicAPI]
public static class CellStreamSinkExtensionMethods
{
    /// <summary>
    ///     Return a reference to this <see cref="CellStreamSink{T}" /> as a
    ///     <see cref="StreamSink{T}" />.
    /// </summary>
    /// <typeparam name="T">The type of the cell stream sink.</typeparam>
    /// <param name="cellStreamSink">The cell stream sink.</param>
    /// <returns>
    ///     A reference to this <see cref="CellStreamSink{T}" /> as a
    ///     <see cref="StreamSink{T}" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="cellStreamSink" /> is null.
    /// </exception>
    public static StreamSink<T> AsStreamSink<T>(this CellStreamSink<T> cellStreamSink)
    {
        ThrowHelper.ThrowIfNull(argument: cellStreamSink, paramName: nameof(cellStreamSink));

        return cellStreamSink;
    }
}
