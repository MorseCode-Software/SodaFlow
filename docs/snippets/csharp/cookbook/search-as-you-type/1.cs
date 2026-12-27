using System;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow;
using SodaFlow.Async;

internal sealed record SearchResult(string Text);

internal static void ReportUnhandled(Exception exception)
{
}

internal static Task<SearchResult> SearchAsync(string query, CancellationToken token) =>
    Task.FromResult(new SearchResult(query));

Stream<string> queries = Stream.CreateSink<string>();
