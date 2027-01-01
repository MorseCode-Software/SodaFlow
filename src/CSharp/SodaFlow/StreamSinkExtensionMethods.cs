using System;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow;

/// <summary>
///     The operations available on a <see cref="StreamSink{T}" />.
/// </summary>
/// <remarks>
///     A stream sink puts an event from other code into the FRP graph. These
///     operations are for interfacing I/O to FRP only, and throw if called in a
///     listener handler or in the function of an operator.
/// </remarks>
[PublicAPI]
public static class StreamSinkExtensionMethods
{
    /// <summary>
    ///     Send a value. A caller must not call this method in a handler registered
    ///     with <see cref="StreamExtensionMethods.Listen{T}(Stream{T}, Action{T})" />,
    ///     <see cref="StreamExtensionMethods.ListenOnce{T}(Stream{T}, Action{T})" />,
    ///     or a cell equivalent, or in the function of an operator, such as Map, Lift,
    ///     Merge, or Snapshot. A call there throws, because sinks are only for the
    ///     connection of I/O to FRP. They are not for the definition of a new primitive.
    /// </summary>
    /// <typeparam name="T">The type of the stream sink.</typeparam>
    /// <param name="streamSink">The stream sink.</param>
    /// <param name="value">The value to send.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="streamSink" /> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    ///     The call is in a listener handler, in the function of an operator, or in the
    ///     last phase of a transaction.
    /// </exception>
    public static void Send<T>(this StreamSink<T> streamSink, T value)
    {
        ThrowHelper.ThrowIfNull(argument: streamSink, paramName: nameof(streamSink));

        streamSink.SendImpl(value);
    }

    /// <summary>
    ///     Sends <see cref="Unit.Value" />, for a sink whose firings carry no value,
    ///     such as the clicks of a button. A caller must not call this method in a
    ///     handler of a listener, as for
    ///     <see cref="Send{T}(StreamSink{T}, T)" />.
    /// </summary>
    /// <param name="streamSink">The stream sink.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="streamSink" /> is null.
    /// </exception>
    public static void Send(this StreamSink<Unit> streamSink)
    {
        ThrowHelper.ThrowIfNull(argument: streamSink, paramName: nameof(streamSink));

        streamSink.SendImpl(Unit.Value);
    }

    /// <summary>
    ///     Return a reference to this <see cref="StreamSink{T}" /> as a
    ///     <see cref="Stream{T}" />.
    /// </summary>
    /// <typeparam name="T">The type of the stream sink.</typeparam>
    /// <param name="streamSink">The stream sink.</param>
    /// <returns>
    ///     A reference to this <see cref="StreamSink{T}" /> as a
    ///     <see cref="Stream{T}" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="streamSink" /> is null.
    /// </exception>
    public static Stream<T> AsStream<T>(this StreamSink<T> streamSink)
    {
        ThrowHelper.ThrowIfNull(argument: streamSink, paramName: nameof(streamSink));

        return streamSink;
    }
}
