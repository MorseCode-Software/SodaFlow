using System;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     Helper methods for creating a <see cref="StreamSink{T}" />.
/// </summary>
[PublicAPI]
public static class StreamSink
{
    /// <summary>
    ///     Creates a stream that code can send values into. A second send in one
    ///     transaction throws an exception.
    /// </summary>
    /// <typeparam name="T">The type of values fired by the stream sink.</typeparam>
    /// <returns>A stream sink.</returns>
    public static StreamSink<T> Create<T>() => StreamInternal.CreateSinkImpl<T>();

    /// <summary>
    ///     Creates a stream that code can send values into, and that uses
    ///     <paramref name="coalesce" /> to put values together where one transaction
    ///     has more than one send.
    /// </summary>
    /// <typeparam name="T">The type of values fired by the stream sink.</typeparam>
    /// <param name="coalesce">
    ///     Puts two values of one transaction together. The value that code sent
    ///     first is the first argument.
    /// </param>
    /// <returns>A stream sink.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="coalesce" /> is null.
    /// </exception>
    public static StreamSink<T> Create<T>(Func<T, T, T> coalesce)
    {
        ThrowHelper.ThrowIfNull(argument: coalesce, paramName: nameof(coalesce));

        return StreamInternal.CreateSinkImpl(coalesce);
    }
}
