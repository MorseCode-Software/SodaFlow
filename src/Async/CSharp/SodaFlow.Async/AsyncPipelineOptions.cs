using System;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow.Async;

/// <summary>
///     The optional parts of a pipeline that MapAsync makes. Each property has the
///     usual value as its default. Thus, give only the ones that you change.
/// </summary>
/// <typeparam name="TInput">The type of the input values.</typeparam>
[PublicAPI]
public sealed class AsyncPipelineOptions<TInput>
{
    /// <summary>
    ///     Each send cancels each item that the pipeline tracks, Queued or Running.
    ///     The pipeline does not start a canceled Queued item. A Running operation
    ///     stops only if it monitors its CancellationToken, and the pipeline never
    ///     publishes its outcome. The default is null, for no such stream.
    /// </summary>
    /// <remarks>
    ///     After a disposal with <see cref="CancelOnDispose" /> false, a send still
    ///     cancels the items that go on to their ends.
    /// </remarks>
    public Stream<Unit>? CancelAllStream { get; init; }

    /// <summary>
    ///     Each send gives a function, and cancels each tracked item for which that
    ///     function gives true. The rules of <see cref="CancelAllStream" /> apply. The
    ///     default is null, for no such stream.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The function reads the value, the status, and the number of an item. Read
    ///         a key in the value to cancel the items of that key. To cancel one item,
    ///         compare <see cref="AsyncItem{TInput}.Id" /> with that of an item from
    ///         <see cref="AsyncMapStatus{TInput}.ItemsCell" />.
    ///     </para>
    ///     <para>
    ///         The function runs in the transaction of the send, for the items that the
    ///         pipeline tracks at the start of that transaction. A throw from it fails
    ///         that transaction, and cancels nothing.
    ///     </para>
    /// </remarks>
    public Stream<Func<AsyncItem<TInput>, bool>>? CancelWhereStream { get; init; }

    /// <summary>
    ///     True when a disposal of the pipeline also cancels each item that the
    ///     pipeline tracks at that time. The default is true. With false, those items
    ///     go on to their ends, the Queued ones also, and the pipeline publishes their
    ///     outcomes. In each condition, a disposal stops the admission of more values.
    /// </summary>
    public bool CancelOnDispose { get; init; } = true;
}
