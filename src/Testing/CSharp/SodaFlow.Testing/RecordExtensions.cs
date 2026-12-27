using JetBrains.Annotations;

namespace SodaFlow.Testing;

/// <summary>
///     Records the values of a stream or a cell for a test.
/// </summary>
/// <remarks>
///     A record replaces a list and a listener that adds to it. The recording
///     holds the listener. Thus, a test cannot drop the listener and lose the
///     values.
/// </remarks>
[PublicAPI]
public static class RecordExtensions
{
    /// <summary>
    ///     Records each value that <paramref name="stream" /> fires, from this call
    ///     until the disposal of the recording.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream to record.</param>
    /// <returns>The recording, which gets the values as they come.</returns>
    /// <exception cref="System.ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    public static Recording<T> Record<T>(this Stream<T> stream)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        return new Recording<T>(listen: stream.Listen);
    }

    /// <summary>
    ///     Records the value of <paramref name="cell" /> and each update, from this
    ///     call until the disposal of the recording.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <param name="cell">The cell to record.</param>
    /// <returns>
    ///     The recording. Its first value is the value of the cell at this call, as
    ///     with <c>Listen</c>.
    /// </returns>
    /// <exception cref="System.ArgumentNullException">
    ///     <paramref name="cell" /> is null.
    /// </exception>
    public static Recording<T> Record<T>(this Cell<T> cell)
    {
        ThrowHelper.ThrowIfNull(argument: cell, paramName: nameof(cell));

        return new Recording<T>(listen: cell.Listen);
    }
}
