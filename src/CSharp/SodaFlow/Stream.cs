using System;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     Helper methods for creating a <see cref="Stream{T}" />.
/// </summary>
[PublicAPI]
public static class Stream
{
    /// <summary>
    ///     Creates a stream that never fires.
    /// </summary>
    /// <typeparam name="T">
    ///     The type of the values that the stream fires, if it fires
    ///     values.
    /// </typeparam>
    /// <returns>A stream that never fires.</returns>
    public static Stream<T> Never<T>() => StreamInternal.NeverImpl<T>();

    /// <summary>
    ///     Creates a stream that fires one time, in the transaction of this
    ///     call, and never again.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value that the stream fires.</param>
    /// <returns>A stream that fires <paramref name="value" /> in the transaction of this call.</returns>
    /// <exception cref="InvalidOperationException">
    ///     No transaction is open. The firing then has no transaction to occur
    ///     in.
    /// </exception>
    /// <remarks>
    ///     Use it for a first event, such as the command that loads the data of
    ///     a view model. Call it in <see cref="Transaction.Run{T}(Func{T})" />,
    ///     and connect the result to the graph or listen to it in that
    ///     transaction.
    /// </remarks>
    public static Stream<T> Now<T>(T value) => StreamInternal.NowImpl(value);

    /// <summary>
    ///     Creates a StreamSink that throws an exception if
    ///     <see cref="StreamSinkExtensionMethods.Send{T}" /> gets more than one call
    ///     per transaction.
    /// </summary>
    /// <typeparam name="T">The type of values fired by the stream sink.</typeparam>
    public static StreamSink<T> CreateSink<T>() => StreamInternal.CreateSinkImpl<T>();

    /// <summary>
    ///     Makes a StreamSink that uses <paramref name="coalesce" /> to put values
    ///     together when <see cref="StreamSinkExtensionMethods.Send{T}" /> gets more
    ///     than one call in one transaction.
    /// </summary>
    /// <param name="coalesce">
    ///     Function to put values together when
    ///     <see cref="StreamSinkExtensionMethods.Send{T}" /> gets more than one call
    ///     per transaction.
    /// </param>
    /// <typeparam name="T">The type of values fired by the stream sink.</typeparam>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="coalesce" /> is null.
    /// </exception>
    public static StreamSink<T> CreateSink<T>(Func<T, T, T> coalesce)
    {
        ThrowHelper.ThrowIfNull(argument: coalesce, paramName: nameof(coalesce));

        return StreamInternal.CreateSinkImpl(coalesce);
    }

    /// <summary>
    ///     Creates a helper to loop over a stream for the specified type.
    /// </summary>
    /// <typeparam name="T">The type of the stream to loop.</typeparam>
    /// <returns>A <see cref="StreamLooper{T}" /> which completes the loop.</returns>
    [Pure]
    public static StreamLooper<T> Loop<T>() => new();
}

/// <summary>
///     A helper to complete a loop over a stream.
/// </summary>
/// <typeparam name="T">The type of the stream in the loop.</typeparam>
[PublicAPI]
public readonly struct StreamLooper<T>
{
    /// <summary>
    ///     Loop a stream and return a value tuple containing the resulting stream and
    ///     captures.
    /// </summary>
    /// <typeparam name="TCaptures">The type of the captures to return.</typeparam>
    /// <param name="f">
    ///     A function which takes the stream loop and returns a value tuple containing
    ///     the resulting stream and captures.
    /// </param>
    /// <returns>A value tuple containing the resulting stream and captures.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    [Pure]
    public (Stream<T> Stream, TCaptures Captures) WithCaptures<TCaptures>(
        [InstantHandle] Func<LoopedStream<T>, (Stream<T> Stream, TCaptures Captures)> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return TransactionInternal.Apply(
            code: static (transaction, _, f) => WithCaptures(transaction: transaction, f: f),
            state: f);
    }

    private static (Stream<T> Stream, TCaptures Captures) WithCaptures<TCaptures>(
        TransactionInternal transaction,
        [InstantHandle] Func<LoopedStream<T>, (Stream<T> Stream, TCaptures Captures)> f)
    {
        LoopedStream<T> loop = new();
        (Stream<T> Stream, TCaptures Captures) result = f(loop);
        loop.Loop(transaction: transaction, stream: result.Stream);
        return result;
    }

    /// <summary>
    ///     Loop a stream and return the resulting stream.
    /// </summary>
    /// <param name="f">
    ///     A function which takes the stream loop and returns the
    ///     resulting stream.
    /// </param>
    /// <returns>The resulting stream.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    [Pure]
    public Stream<T> WithoutCaptures([InstantHandle] Func<LoopedStream<T>, Stream<T>> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.WithCaptures(l => (Stream: f(l), Captures: UnitInternal.Value)).Stream;
    }
}
