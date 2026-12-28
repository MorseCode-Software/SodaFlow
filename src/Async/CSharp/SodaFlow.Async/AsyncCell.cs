using System;
using JetBrains.Annotations;

namespace SodaFlow.Async;

/// <summary>
///     An asynchronous function of a cell. <c>MapAsync</c> of a cell makes it.
/// </summary>
/// <remarks>
///     Keep it, or a part of the graph that comes from <see cref="ValueCell" />.
///     When no code holds one of them, the next garbage collection stops it.
/// </remarks>
/// <typeparam name="TResult">The type that the operation gives.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public sealed class AsyncCell<TResult> : IDisposable
{
    private readonly IDisposable pipeline;

    internal AsyncCell(Cell<AsyncValue<TResult>> valueCell, IDisposable pipeline)
    {
        this.ValueCell = valueCell;
        this.pipeline = pipeline;
    }

    /// <summary>
    ///     The state for the current value of the input cell. It becomes Loading in
    ///     the transaction that changes the input. Thus, no reader finds an input
    ///     together with the value or the failure of a different input.
    /// </summary>
    public Cell<AsyncValue<TResult>> ValueCell { get; }

    /// <summary>
    ///     Stops this function. It cancels the operation that runs, and starts no more
    ///     operations. <see cref="ValueCell" /> keeps its state. A second call does
    ///     nothing.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    public void Dispose() => this.pipeline.Dispose();
}
