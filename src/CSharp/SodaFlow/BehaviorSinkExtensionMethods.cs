using System;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     The operations available on a <see cref="BehaviorSink{T}" />.
/// </summary>
/// <remarks>
///     A behavior sink puts a value from other code into the FRP graph. These
///     operations are for interfacing I/O to FRP only, and throw if called in a
///     listener handler or in the function of an operator.
/// </remarks>
[PublicAPI]
public static class BehaviorSinkExtensionMethods
{
    /// <summary>
    ///     Send a value, modifying the value of the behavior. A caller must not call
    ///     this method in a handler registered with
    ///     <see cref="StreamExtensionMethods.Listen{T}(Stream{T}, Action{T})" />,
    ///     <see cref="StreamExtensionMethods.ListenOnce{T}(Stream{T}, Action{T})" />,
    ///     or a cell equivalent, or in the function of an operator, such as Map, Lift,
    ///     Merge, or Snapshot. A call there throws, because sinks are only for the
    ///     connection of I/O to FRP. They are not for the definition of a new primitive.
    /// </summary>
    /// <typeparam name="T">The type of the behavior sink.</typeparam>
    /// <param name="behaviorSink">The behavior sink.</param>
    /// <param name="value">The value to send.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behaviorSink" /> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    ///     The call is in a listener handler, in the function of an operator, or in the
    ///     last phase of a transaction.
    /// </exception>
    public static void Send<T>(this BehaviorSink<T> behaviorSink, T value)
    {
        ThrowHelper.ThrowIfNull(argument: behaviorSink, paramName: nameof(behaviorSink));

        behaviorSink.SendImpl(value);
    }

    /// <summary>
    ///     Return a reference to this <see cref="BehaviorSink{T}" /> as a
    ///     <see cref="Behavior{T}" />.
    /// </summary>
    /// <typeparam name="T">The type of the behavior sink.</typeparam>
    /// <param name="behaviorSink">The behavior sink.</param>
    /// <returns>
    ///     A reference to this <see cref="BehaviorSink{T}" /> as a
    ///     <see cref="Behavior{T}" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behaviorSink" /> is null.
    /// </exception>
    public static Behavior<T> AsBehavior<T>(this BehaviorSink<T> behaviorSink)
    {
        ThrowHelper.ThrowIfNull(argument: behaviorSink, paramName: nameof(behaviorSink));

        return behaviorSink;
    }
}
