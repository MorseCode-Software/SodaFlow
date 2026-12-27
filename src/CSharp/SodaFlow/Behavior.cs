using System;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     Helper methods for creating a <see cref="Behavior{T}" />.
/// </summary>
[PublicAPI]
public static class Behavior
{
    /// <summary>
    ///     Creates a behavior with a constant value.
    /// </summary>
    /// <typeparam name="T">The type of the value of the behavior.</typeparam>
    /// <param name="value">The value of the behavior.</param>
    /// <returns>A behavior with a constant value.</returns>
    public static Behavior<T> Constant<T>(T value) => BehaviorInternal.ConstantImpl(value);

    /// <summary>
    ///     Creates a behavior with a lazily computed constant value.
    /// </summary>
    /// <typeparam name="T">The type of the value of the behavior.</typeparam>
    /// <param name="value">The lazily computed value of the behavior.</param>
    /// <returns>A behavior with a lazily computed constant value.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="value" /> is null.
    /// </exception>
    public static Behavior<T> ConstantLazy<T>(LazySample<T> value)
    {
        ThrowHelper.ThrowIfNull(argument: value, paramName: nameof(value));

        return BehaviorInternal.ConstantLazyImpl(value);
    }

    /// <summary>
    ///     Creates a writable behavior that uses the last value if
    ///     <see cref="BehaviorSinkExtensionMethods.Send{T}" /> gets more than one call
    ///     per transaction.
    /// </summary>
    /// <param name="initialValue">The initial value of the behavior.</param>
    /// <typeparam name="T">The type of values in the behavior sink.</typeparam>
    public static BehaviorSink<T> CreateSink<T>(T initialValue) => BehaviorInternal.CreateSinkImpl(initialValue);

    /// <summary>
    ///     Creates a writable behavior that uses <paramref name="coalesce" /> to put
    ///     values together when <see cref="BehaviorSinkExtensionMethods.Send{T}" />
    ///     gets more than one call in one transaction.
    /// </summary>
    /// <param name="initialValue">The initial value of the behavior.</param>
    /// <param name="coalesce">
    ///     Function to put values together when
    ///     <see cref="BehaviorSinkExtensionMethods.Send{T}" /> gets a call more than
    ///     one time per transaction.
    /// </param>
    /// <typeparam name="T">The type of values in the behavior sink.</typeparam>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="coalesce" /> is null.
    /// </exception>
    public static BehaviorSink<T> CreateSink<T>(T initialValue, Func<T, T, T> coalesce)
    {
        ThrowHelper.ThrowIfNull(argument: coalesce, paramName: nameof(coalesce));

        return BehaviorInternal.CreateSinkImpl(initialValue: initialValue, coalesce: coalesce);
    }

    /// <summary>
    ///     Creates a helper to loop over a behavior for the specified type.
    /// </summary>
    /// <typeparam name="T">The type of the behavior to loop.</typeparam>
    /// <returns>A <see cref="BehaviorLooper{T}" /> which completes the loop.</returns>
    [Pure]
    public static BehaviorLooper<T> Loop<T>() => new();
}

/// <summary>
///     A helper to complete a loop over a behavior.
/// </summary>
/// <typeparam name="T">The type of the behavior in the loop.</typeparam>
[PublicAPI]
public readonly struct BehaviorLooper<T>
{
    /// <summary>
    ///     Loop a behavior and return a value tuple containing the resulting behavior
    ///     and captures.
    /// </summary>
    /// <typeparam name="TCaptures">The type of the captures to return.</typeparam>
    /// <param name="f">
    ///     A function which takes the behavior loop and returns a value tuple
    ///     containing the resulting behavior and captures.
    /// </param>
    /// <returns>A value tuple containing the resulting behavior and captures.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    [Pure]
    public (Behavior<T> Behavior, TCaptures Captures) WithCaptures<TCaptures>(
        [InstantHandle] Func<LoopedBehavior<T>, (Behavior<T> Behavior, TCaptures Captures)> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return TransactionInternal.Apply(
            code: static (transaction, _, f) => WithCaptures(transaction: transaction, f: f),
            state: f);
    }

    private static (Behavior<T> Behavior, TCaptures Captures) WithCaptures<TCaptures>(
        TransactionInternal transaction,
        [InstantHandle] Func<LoopedBehavior<T>, (Behavior<T> Behavior, TCaptures Captures)> f)
    {
        LoopedBehavior<T> loop = new();

        try
        {
            (Behavior<T> Behavior, TCaptures Captures) result = f(loop);
            loop.Loop(transaction: transaction, behavior: result.Behavior);
            return result;
        }
        finally
        {
            loop.EndBlock();
        }
    }

    /// <summary>
    ///     Loop a behavior and return the resulting behavior.
    /// </summary>
    /// <param name="f">
    ///     A function which takes the behavior loop and returns the
    ///     resulting behavior.
    /// </param>
    /// <returns>The resulting behavior.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    [Pure]
    public Behavior<T> WithoutCaptures([InstantHandle] Func<LoopedBehavior<T>, Behavior<T>> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

#pragma warning disable SF1003 // The function is the block of the caller, which the analyzer cannot see into.
        return this.WithCaptures(l => (Behavior: f(l), Captures: UnitInternal.Value)).Behavior;
#pragma warning restore SF1003 // The function is the block of the caller, which the analyzer cannot see into.
    }
}
