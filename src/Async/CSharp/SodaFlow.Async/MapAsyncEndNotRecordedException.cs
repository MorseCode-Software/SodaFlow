using System;
using JetBrains.Annotations;

namespace SodaFlow.Async;

/// <summary>
///     The exception that the Task of an Execute call fails with when a MapAsync
///     pipeline cannot record the end of the item of that call.
/// </summary>
/// <inheritdoc cref="MapAsyncEndNotRecordedExceptionBase" path="/remarks" />
[PublicAPI]
public sealed class MapAsyncEndNotRecordedException : MapAsyncEndNotRecordedExceptionBase
{
    /// <summary>Makes an exception with the default message.</summary>
    /// <param name="report">The report that the errors get.</param>
    /// <exception cref="ArgumentNullException"><paramref name="report" /> is null.</exception>
    // ReSharper disable once InheritdocConsiderUsage
    public MapAsyncEndNotRecordedException(MapAsyncDeliveryException report)
        : this(message: DefaultMessage, report: report)
    {
    }

    /// <summary>Makes an exception with a message.</summary>
    /// <param name="message">The message that describes the failure.</param>
    /// <param name="report">The report that the errors get.</param>
    /// <exception cref="ArgumentNullException"><paramref name="report" /> is null.</exception>
    public MapAsyncEndNotRecordedException(string? message, MapAsyncDeliveryException report)
        : base(message: message, innerException: report ?? throw new ArgumentNullException(nameof(report))) =>
        this.Report = report;

    /// <summary>
    ///     The report that the errors get for the same failure. It is also the
    ///     <see cref="Exception.InnerException" />.
    /// </summary>
    /// <remarks>
    ///     The report holds the exception of the listener or of the strategy that
    ///     stopped the first transaction. Where the outcome that the pipeline did not
    ///     send is an exception, the report holds it also.
    /// </remarks>
    public MapAsyncDeliveryException Report { get; }

    // The factory that this package gives to MapAsyncImpl. The pipeline makes the report with
    // MapAsyncDeliveryException.Create, thus the report always has the type of this package.
    internal static MapAsyncEndNotRecordedExceptionBase Create(MapAsyncDeliveryExceptionBase report) =>
        new MapAsyncEndNotRecordedException((MapAsyncDeliveryException)report);
}
