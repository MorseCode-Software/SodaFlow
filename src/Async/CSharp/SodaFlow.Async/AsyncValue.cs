using System;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow.Async;

/// <summary>
///     The state of an asynchronous function of a cell: Loading, Loaded, or
///     Failed. <see cref="AsyncCell{TResult}.ValueCell" /> holds one.
/// </summary>
/// <remarks>
///     Read it with <see cref="Match{TResult}" /> or <see cref="MatchVoid" />. Two
///     states are equal when they are the same case with equal values.
/// </remarks>
/// <typeparam name="T">The type of the value.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public sealed class AsyncValue<T> : IEquatable<AsyncValue<T>>
{
    private readonly Exception? exception;
    private readonly bool isLoading;
    private readonly Maybe<T> value;

    private AsyncValue(bool isLoading, Maybe<T> value, Exception? exception)
    {
        this.isLoading = isLoading;
        this.value = value;
        this.exception = exception;
    }

    /// <summary>
    ///     Makes the state of an operation that runs for the current input.
    /// </summary>
    /// <param name="lastValue">
    ///     The value of the last operation that succeeded, or None. That operation was
    ///     for a different input.
    /// </param>
    /// <returns>The state.</returns>
    public static AsyncValue<T> Loading(Maybe<T> lastValue) => new(isLoading: true, value: lastValue, exception: null);

    /// <summary>Makes the state with the value for the current input.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The state.</returns>
    public static AsyncValue<T> Loaded(T value) => new(isLoading: false, value: Maybe.Some(value), exception: null);

    /// <summary>
    ///     Makes the state where the operation for the current input failed.
    /// </summary>
    /// <param name="exception">The exception.</param>
    /// <returns>The state.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception" /> is null.</exception>
    public static AsyncValue<T> Failed(Exception exception)
    {
        ThrowHelper.ThrowIfNull(argument: exception, paramName: nameof(exception));

        return new AsyncValue<T>(isLoading: false, value: Maybe<T>.None, exception: exception);
    }

    /// <summary>Runs the function for this case, and returns its value.</summary>
    /// <typeparam name="TResult">The type that each function returns.</typeparam>
    /// <param name="onLoading">
    ///     Gets the value of the last operation that succeeded, or None.
    /// </param>
    /// <param name="onLoaded">Gets the value.</param>
    /// <param name="onFailed">Gets the exception.</param>
    /// <returns>The value that the function returned.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onLoading" />, <paramref name="onLoaded" />, or
    ///     <paramref name="onFailed" /> is null.
    /// </exception>
    public TResult Match<TResult>(
        [InstantHandle] Func<Maybe<T>, TResult> onLoading,
        [InstantHandle] Func<T, TResult> onLoaded,
        [InstantHandle] Func<Exception, TResult> onFailed)
    {
        ThrowHelper.ThrowIfNull(argument: onLoading, paramName: nameof(onLoading));
        ThrowHelper.ThrowIfNull(argument: onLoaded, paramName: nameof(onLoaded));
        ThrowHelper.ThrowIfNull(argument: onFailed, paramName: nameof(onFailed));

        return this.isLoading
            ? onLoading(this.value)
            : this.exception is not null
                ? onFailed(this.exception)
                : this.value.Match(
                    onSome: onLoaded,
                    onNone: static () => throw new InvalidOperationException("A loaded state has a value."));
    }

    /// <summary>Runs the action for this case.</summary>
    /// <param name="onLoading">
    ///     Gets the value of the last operation that succeeded, or None.
    /// </param>
    /// <param name="onLoaded">Gets the value.</param>
    /// <param name="onFailed">Gets the exception.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onLoading" />, <paramref name="onLoaded" />, or
    ///     <paramref name="onFailed" /> is null.
    /// </exception>
    public void MatchVoid(
        [InstantHandle] Action<Maybe<T>> onLoading,
        [InstantHandle] Action<T> onLoaded,
        [InstantHandle] Action<Exception> onFailed)
    {
        ThrowHelper.ThrowIfNull(argument: onLoading, paramName: nameof(onLoading));
        ThrowHelper.ThrowIfNull(argument: onLoaded, paramName: nameof(onLoaded));
        ThrowHelper.ThrowIfNull(argument: onFailed, paramName: nameof(onFailed));

        this.Match(
            onLoading: last =>
            {
                onLoading(last);

                return Unit.Value;
            },
            onLoaded: loaded =>
            {
                onLoaded(loaded);

                return Unit.Value;
            },
            onFailed: error =>
            {
                onFailed(error);

                return Unit.Value;
            });
    }

    /// <inheritdoc />
    public bool Equals(AsyncValue<T>? other) =>
        other is not null
        && this.isLoading == other.isLoading
        && this.value.Equals(other.value)
        && ReferenceEquals(objA: this.exception, objB: other.exception);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is AsyncValue<T> other && this.Equals(other);

    /// <summary>
    ///     Gives true when two states are the same case with equal values.
    /// </summary>
    /// <param name="x">The first state.</param>
    /// <param name="y">The second state.</param>
    /// <returns>
    ///     <see langword="true" /> if the two are equal, or if the two are null.
    ///     Otherwise, <see langword="false" />.
    /// </returns>
    public static bool operator ==(AsyncValue<T>? x, AsyncValue<T>? y) => x?.Equals(y) ?? y is null;

    /// <summary>
    ///     Gives true when two states are different. This negates
    ///     <see cref="op_Equality" />.
    /// </summary>
    /// <param name="x">The first state.</param>
    /// <param name="y">The second state.</param>
    /// <returns>
    ///     <see langword="true" /> if the two are different. Otherwise,
    ///     <see langword="false" />.
    /// </returns>
    public static bool operator !=(AsyncValue<T>? x, AsyncValue<T>? y) => !(x == y);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        unchecked
        {
            int hashCode = this.isLoading ? 1 : 0;
            hashCode = (hashCode * 397) ^ this.value.GetHashCode();

            return (hashCode * 397) ^ (this.exception?.GetHashCode() ?? 0);
        }
    }

    /// <summary>Gives the name of the case and its value.</summary>
    /// <returns>The text.</returns>
    public override string ToString() =>
        this.Match(
            onLoading: static last =>
                last.Match(onSome: static v => $"Loading (last {v})", onNone: static () => "Loading"),
            onLoaded: static v => $"Loaded ({v})",
            onFailed: static e => $"Failed ({e.Message})");
}
