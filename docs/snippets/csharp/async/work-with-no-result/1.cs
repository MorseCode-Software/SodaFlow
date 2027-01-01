using System;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow;
using SodaFlow.Async;

internal static void ReportSaveFailure(Exception exception)
{
}

internal static Task SaveAsync(Document document, CancellationToken token) => Task.CompletedTask;

Stream<Document> saves = Stream.CreateSink<Document>();
