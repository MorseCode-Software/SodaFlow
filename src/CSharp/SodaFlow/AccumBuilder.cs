using System;
using System.Collections.Generic;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     Accumulates a state that events of more than one type change. Start with
///     <see cref="Cell.AccumFrom{TState}(TState)" />, give each stream to
///     <see cref="On{T}" />, and get the cell of the state from
///     <see cref="ToCell" />.
/// </summary>
/// <typeparam name="TState">The type of the accumulated state.</typeparam>
/// <remarks>
///     A builder does not change. Each call to <see cref="On{T}" /> gives a new
///     builder.
/// </remarks>
[PublicAPI]
public sealed class AccumBuilder<TState>
{
    // Gives the cell of the state from the merged steps. It holds the initial state, which is a value
    // or a lazy sample.
    private readonly Func<Stream<Func<TState, TState>>, Cell<TState>> accumulate;
    private readonly IReadOnlyList<Stream<Func<TState, TState>>> stepStreams;

    internal AccumBuilder(Func<Stream<Func<TState, TState>>, Cell<TState>> accumulate)
        : this(accumulate: accumulate, stepStreams: [])
    {
    }

    private AccumBuilder(
        Func<Stream<Func<TState, TState>>, Cell<TState>> accumulate,
        IReadOnlyList<Stream<Func<TState, TState>>> stepStreams)
    {
        this.accumulate = accumulate;
        this.stepStreams = stepStreams;
    }

    /// <summary>
    ///     Adds a stream whose events change the state.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="f">
    ///     Gives the new state from the value of the event and the current state. It
    ///     can make FRP logic or use <see cref="CellExtensionMethods.Sample{T}" />.
    ///     Apart from this the function must be pure.
    /// </param>
    /// <returns>A builder with this stream after the streams of this builder.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="f" /> is null.
    /// </exception>
    [Pure]
    public AccumBuilder<TState> On<T>(Stream<T> stream, Func<T, TState, TState> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return new AccumBuilder<TState>(
            accumulate: this.accumulate,
            stepStreams:
            [
                .. this.stepStreams,
                stream.Map<T, Func<TState, TState>>(value => state => f(arg1: value, arg2: state))
            ]);
    }

    /// <summary>
    ///     Gives the cell of the accumulated state.
    /// </summary>
    /// <returns>
    ///     A cell that holds the initial state, and updates one time in each
    ///     transaction in which one or more of the streams fire.
    /// </returns>
    /// <remarks>
    ///     Where two or more of the streams fire in one transaction, each event
    ///     changes the state, in the order of the calls to <see cref="On{T}" />.
    ///     Each function gets the state that the function before it gave.
    /// </remarks>
    [Pure]
    public Cell<TState> ToCell() =>
        this.accumulate(this.stepStreams.Merge(static (first, second) => state => second(first(state))));
}
