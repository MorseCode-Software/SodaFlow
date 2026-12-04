namespace SodaFlow.Async.Tests;

// The type that the pipelines in these tests give to the Task of a kept end. Each language package
// has its own type. This one keeps the report as the pipeline gives it.
internal sealed class TestEndNotRecordedException(in MapAsyncDeliveryExceptionBase report)
    : MapAsyncEndNotRecordedExceptionBase(message: DefaultMessage, innerException: report)
{
    public MapAsyncDeliveryExceptionBase Report { get; } = report;

    public static MapAsyncEndNotRecordedExceptionBase Create(MapAsyncDeliveryExceptionBase report) =>
        new TestEndNotRecordedException(report);
}
