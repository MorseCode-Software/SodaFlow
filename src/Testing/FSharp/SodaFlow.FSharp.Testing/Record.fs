namespace SodaFlow.FSharp.Testing

open SodaFlow

/// <summary>Records the values of a stream for a test.</summary>
/// <remarks>
///     A record replaces a list and a listener that adds to it. The recording holds the listener.
///     Thus, a test cannot drop the listener and lose the values.
/// </remarks>
[<RequireQualifiedAccess>]
module Stream =
    /// <summary>
    ///     Records each value that <paramref name="stream" /> fires, from this call until the disposal
    ///     of the recording.
    /// </summary>
    /// <param name="stream">The stream to record.</param>
    /// <returns>The recording, which gets the values as they come.</returns>
    let record (stream: Stream<'T>) : Recording<'T> =
        new Recording<'T>(fun add -> SodaFlow.FSharp.Stream.listen add stream)

/// <summary>Records the values of a cell for a test.</summary>
/// <remarks>
///     A record replaces a list and a listener that adds to it. The recording holds the listener.
///     Thus, a test cannot drop the listener and lose the values.
/// </remarks>
[<RequireQualifiedAccess>]
module Cell =
    /// <summary>
    ///     Records the value of <paramref name="cell" /> and each update, from this call until the
    ///     disposal of the recording.
    /// </summary>
    /// <param name="cell">The cell to record.</param>
    /// <returns>
    ///     The recording. Its first value is the value of the cell at this call, as with
    ///     <c>Cell.listen</c>.
    /// </returns>
    let record (cell: Cell<'T>) : Recording<'T> =
        new Recording<'T>(fun add -> SodaFlow.FSharp.Cell.listen add cell)
