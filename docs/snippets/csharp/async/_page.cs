using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

public sealed record SearchResult(string Text);

public sealed record SaveRequest(int DocumentId);

public sealed record SaveReceipt(int DocumentId);

public sealed record Batch(IReadOnlyList<SaveRequest> Requests);

public sealed record BatchReceipt(IReadOnlyList<SaveReceipt> Receipts);

public sealed record Document(string Text);

internal static void ReportUnhandled(Exception exception)
{
}

internal static Task<SearchResult> SearchAsync(string query, CancellationToken token) =>
    Task.FromResult(new SearchResult(query));

internal static Task<SaveReceipt> SaveAsync(SaveRequest request, CancellationToken token) =>
    Task.FromResult(new SaveReceipt(request.DocumentId));
