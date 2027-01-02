using System;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     Helper methods for creating a <see cref="BehaviorSink{T}" />.
/// </summary>
[PublicAPI]
public static class BehaviorSink
{
    /// <summary>
    ///     Creates a behavior that code can send values into. Where one transaction has more
    ///     than one send, the last value counts.
    /// </summary>
    /// <typeparam name="T">The type of the value in the behavior sink.</typeparam>
    /// <param name="initialValue">The initial value of the behavior.</param>
    /// <returns>A behavior sink that holds <paramref name="initialValue" />.</returns>
    public static BehaviorSink<T> Create<T>(T initialValue) => BehaviorInternal.CreateSinkImpl(initialValue);

    /// <summary>
    ///     Creates a behavior that code can send values into, and that uses
    ///     <paramref name="coalesce" /> to put values together where one transaction
    ///     has more than one send.
    /// </summary>
    /// <typeparam name="T">The type of the value in the behavior sink.</typeparam>
    /// <param name="initialValue">The initial value of the behavior.</param>
    /// <param name="coalesce">
    ///     Puts two values of one transaction together. The value that code sent
    ///     first is the first argument.
    /// </param>
    /// <returns>A behavior sink that holds <paramref name="initialValue" />.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="coalesce" /> is null.
    /// </exception>
    public static BehaviorSink<T> Create<T>(T initialValue, Func<T, T, T> coalesce)
    {
        ThrowHelper.ThrowIfNull(argument: coalesce, paramName: nameof(coalesce));

        return BehaviorInternal.CreateSinkImpl(initialValue: initialValue, coalesce: coalesce);
    }
}
