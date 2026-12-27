using System;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow;
using SodaFlow.Async;

internal sealed record DocumentRequest(int Id);

internal sealed class DocumentViewModel
{
    public DocumentViewModel(Document document)
    {
    }
}

internal static Task<Document> LoadAsync(DocumentRequest request, CancellationToken token) =>
    Task.FromResult(new Document("text"));

Stream<DocumentRequest> requests = Stream.CreateSink<DocumentRequest>();
