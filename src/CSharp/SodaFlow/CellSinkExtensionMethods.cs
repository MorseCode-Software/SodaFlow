using System;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     The operations available on a <see cref="CellSink{T}" />.
/// </summary>
/// <remarks>
///     A cell sink puts a value from other code into the FRP graph. These
///     operations are for interfacing I/O to FRP only, and throw if called in a
///     listener handler or in the function of an operator.
/// </remarks>
[PublicAPI]
public static class CellSinkExtensionMethods
{
    /// <summary>
    ///     Send a value, modifying the value of the cell. A caller must not call this
    ///     method in a handler registered with
    ///     <see cref="StreamExtensionMethods.Listen{T}(Stream{T}, Action{T})" />,
    ///     <see cref="StreamExtensionMethods.ListenOnce{T}(Stream{T}, Action{T})" />,
    ///     or a cell equivalent, or in the function of an operator, such as Map, Lift,
    ///     Merge, or Snapshot. A call there throws, because sinks are only for the
    ///     connection of I/O to FRP. They are not for the definition of a new primitive.
    /// </summary>
    /// <typeparam name="T">The type of the cell sink.</typeparam>
    /// <param name="cellSink">The cell sink.</param>
    /// <param name="value">The value to send.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="cellSink" /> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    ///     The call is in a listener handler, in the function of an operator, or in the
    ///     last phase of a transaction.
    /// </exception>
    public static void Send<T>(this CellSink<T> cellSink, T value)
    {
        ThrowHelper.ThrowIfNull(argument: cellSink, paramName: nameof(cellSink));

        cellSink.SendImpl(value);
    }

    /// <summary>
    ///     Return a reference to this <see cref="CellSink{T}" /> as a
    ///     <see cref="Cell{T}" />.
    /// </summary>
    /// <typeparam name="T">The type of the cell sink.</typeparam>
    /// <param name="cellSink">The cell sink.</param>
    /// <returns>
    ///     A reference to this <see cref="CellSink{T}" /> as a
    ///     <see cref="Cell{T}" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="cellSink" /> is null.
    /// </exception>
    public static Cell<T> AsCell<T>(this CellSink<T> cellSink)
    {
        ThrowHelper.ThrowIfNull(argument: cellSink, paramName: nameof(cellSink));

        return cellSink;
    }
}
