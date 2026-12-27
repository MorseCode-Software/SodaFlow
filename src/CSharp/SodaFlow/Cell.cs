using System;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     Helper methods for creating a <see cref="Cell{T}" />.
/// </summary>
[PublicAPI]
public static class Cell
{
    /// <summary>
    ///     Creates a cell with a constant value.
    /// </summary>
    /// <typeparam name="T">The type of the value of the cell.</typeparam>
    /// <param name="value">The value of the cell.</param>
    /// <returns>A cell with a constant value.</returns>
    public static Cell<T> Constant<T>(T value) => CellInternal.ConstantImpl(value);

    /// <summary>
    ///     Creates a cell with a lazy constant value.
    /// </summary>
    /// <typeparam name="T">The type of the value of the cell.</typeparam>
    /// <param name="value">The lazy value of the cell.</param>
    /// <returns>A cell with a lazy constant value.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="value" /> is null.
    /// </exception>
    public static Cell<T> ConstantLazy<T>(LazySample<T> value)
    {
        ThrowHelper.ThrowIfNull(argument: value, paramName: nameof(value));

        return CellInternal.ConstantLazyImpl(value);
    }

    /// <summary>
    ///     Makes a writable cell that uses the last value if
    ///     <see cref="CellSinkExtensionMethods.Send{T}" /> gets a call more than one
    ///     time per transaction.
    /// </summary>
    /// <typeparam name="T">The type of the value in the cell sink.</typeparam>
    /// <param name="initialValue">The initial value of the cell.</param>
    public static CellSink<T> CreateSink<T>(T initialValue) => CellInternal.CreateSinkImpl(initialValue);

    /// <summary>
    ///     Makes a writable cell that uses <paramref name="coalesce" /> to put values
    ///     together when
    ///     <see cref="CellSinkExtensionMethods.Send{T}(CellSink{T}, T)" /> gets more
    ///     than one call per transaction.
    /// </summary>
    /// <typeparam name="T">The type of the value in the cell sink.</typeparam>
    /// <param name="initialValue">The initial value of the cell.</param>
    /// <param name="coalesce">
    ///     Function to put values together when
    ///     <see cref="CellSinkExtensionMethods.Send{T}(CellSink{T}, T)" /> gets more
    ///     than one call in each transaction.
    /// </param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="coalesce" /> is null.
    /// </exception>
    public static CellSink<T> CreateSink<T>(T initialValue, Func<T, T, T> coalesce)
    {
        ThrowHelper.ThrowIfNull(argument: coalesce, paramName: nameof(coalesce));

        return CellInternal.CreateSinkImpl(initialValue: initialValue, coalesce: coalesce);
    }

    /// <summary>
    ///     Makes a writable cell stream sink that uses the last value if
    ///     <see cref="StreamSinkExtensionMethods.Send{T}(StreamSink{T}, T)" /> gets
    ///     more than one call in one transaction.
    ///     A caller holds this stream sink into a <see cref="Cell{T}" /> with
    ///     <see cref="StreamExtensionMethods.Hold{T}(Stream{T}, T)" />.
    /// </summary>
    /// <typeparam name="T">The type of the value in the cell stream sink.</typeparam>
    public static CellStreamSink<T> CreateStreamSink<T>() => CellInternal.CreateStreamSinkImpl<T>();

    /// <summary>
    ///     Makes a writable cell stream sink that uses <paramref name="coalesce" /> to
    ///     put values together when
    ///     <see cref="StreamSinkExtensionMethods.Send{T}(StreamSink{T}, T)" /> gets
    ///     more than one time in each transaction. A caller holds this stream sink
    ///     into a <see cref="Cell{T}" /> with the use of
    ///     <see cref="StreamExtensionMethods.Hold{T}(Stream{T}, T)" />.
    /// </summary>
    /// <typeparam name="T">The type of the value in the cell stream sink.</typeparam>
    /// <param name="coalesce">
    ///     Function to put values together when
    ///     <see cref="StreamSinkExtensionMethods.Send{T}(StreamSink{T}, T)" /> gets
    ///     more than one call in each transaction.
    /// </param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="coalesce" /> is null.
    /// </exception>
    public static CellStreamSink<T> CreateStreamSink<T>(Func<T, T, T> coalesce)
    {
        ThrowHelper.ThrowIfNull(argument: coalesce, paramName: nameof(coalesce));

        return CellInternal.CreateStreamSinkImpl(coalesce);
    }

    /// <summary>
    ///     Starts the accumulation of a state that events of more than one type
    ///     change.
    /// </summary>
    /// <typeparam name="TState">The type of the accumulated state.</typeparam>
    /// <param name="initialState">The initial state.</param>
    /// <returns>
    ///     A builder. Give each stream to <see cref="AccumBuilder{TState}.On{T}" />,
    ///     and get the cell from <see cref="AccumBuilder{TState}.ToCell" />.
    /// </returns>
    /// <remarks>
    ///     For one stream, use
    ///     <see
    ///         cref="StreamExtensionMethods.Accum{T, TReturn}(Stream{T}, TReturn, Func{T, TReturn, TReturn})" />
    ///     .
    /// </remarks>
    [Pure]
    public static AccumBuilder<TState> AccumFrom<TState>(TState initialState) =>
        new(stepsStream => stepsStream.Accum(initialState: initialState, f: static (step, state) => step(state)));

    /// <summary>
    ///     Starts the accumulation of a state that events of more than one type
    ///     change, with a lazily evaluated initial state.
    /// </summary>
    /// <typeparam name="TState">The type of the accumulated state.</typeparam>
    /// <param name="initialState">The lazily evaluated initial state.</param>
    /// <returns>
    ///     A builder. Give each stream to <see cref="AccumBuilder{TState}.On{T}" />,
    ///     and get the cell from <see cref="AccumBuilder{TState}.ToCell" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="initialState" /> is null.
    /// </exception>
    /// <remarks>
    ///     For one stream, use
    ///     <see
    ///         cref="StreamExtensionMethods.AccumLazy{T, TReturn}(Stream{T}, LazySample{TReturn}, Func{T, TReturn, TReturn})" />
    ///     .
    /// </remarks>
    [Pure]
    public static AccumBuilder<TState> AccumFromLazy<TState>(LazySample<TState> initialState)
    {
        ThrowHelper.ThrowIfNull(argument: initialState, paramName: nameof(initialState));

        return new AccumBuilder<TState>(stepsStream =>
            stepsStream.AccumLazy(initialState: initialState, f: static (step, state) => step(state)));
    }

    /// <summary>
    ///     Creates a helper to loop over a cell for the specified type.
    /// </summary>
    /// <typeparam name="T">The type of the cell to loop.</typeparam>
    /// <returns>A <see cref="CellLooper{T}" /> which completes the loop.</returns>
    [Pure]
    public static CellLooper<T> Loop<T>() => new();
}

/// <summary>
///     A helper to complete a loop over a cell.
/// </summary>
/// <typeparam name="T">The type of the cell in the loop.</typeparam>
[PublicAPI]
public readonly struct CellLooper<T>
{
    /// <summary>
    ///     Loop a cell and return a value tuple containing the resulting cell and
    ///     captures.
    /// </summary>
    /// <typeparam name="TCaptures">The type of the captures to return.</typeparam>
    /// <param name="f">
    ///     A function which takes the cell loop and returns a value tuple containing
    ///     the resulting cell and captures.
    /// </param>
    /// <returns>A value tuple containing the resulting cell and captures.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    [Pure]
    public (Cell<T> Cell, TCaptures Captures) WithCaptures<TCaptures>(
        [InstantHandle] Func<LoopedCell<T>, (Cell<T> Cell, TCaptures Captures)> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return TransactionInternal.Apply(
            code: static (transaction, _, f) => WithCaptures(transaction: transaction, f: f),
            state: f);
    }

    private static (Cell<T> Cell, TCaptures Captures) WithCaptures<TCaptures>(
        TransactionInternal transaction,
        [InstantHandle] Func<LoopedCell<T>, (Cell<T> Cell, TCaptures Captures)> f)
    {
        LoopedCell<T> loop = new();

        try
        {
            (Cell<T> Cell, TCaptures Captures) result = f(loop);
            loop.Loop(transaction: transaction, cell: result.Cell);
            return result;
        }
        finally
        {
            loop.EndBlock();
        }
    }

    /// <summary>
    ///     Loop a cell and return the resulting cell.
    /// </summary>
    /// <param name="f">
    ///     A function which takes the cell loop and returns the resulting
    ///     cell.
    /// </param>
    /// <returns>The resulting cell.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    [Pure]
    public Cell<T> WithoutCaptures([InstantHandle] Func<LoopedCell<T>, Cell<T>> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

#pragma warning disable SF1003 // The function is the block of the caller, which the analyzer cannot see into.
        return this.WithCaptures(l => (Cell: f(l), Captures: UnitInternal.Value)).Cell;
#pragma warning restore SF1003 // The function is the block of the caller, which the analyzer cannot see into.
    }
}
