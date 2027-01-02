using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SodaFlow.Samples.Search.ViewModels.Tests;

/// <summary>
///     A catalog that replies only when a test tells it to reply. Thus, a test
///     selects the sequence of the replies, and it does not wait for a slow
///     service.
/// </summary>
/// <param name="obeysCancellation">
///     True when a cancellation stops a search, as in <see cref="Catalog" />. When
///     it is false, a canceled search still gets its reply.
/// </param>
internal sealed class ManualCatalog(bool obeysCancellation)
{
    // The search and the reply can each be the first to ask for the entry of a query.
    private readonly ConcurrentDictionary<string, TaskCompletionSource<IReadOnlyList<string>>> replies = new();

    // ReSharper disable once ReplaceWithPrimaryConstructorParameter - This field is needed so
    // obeysCancellation is not captured into a mutable variable.
    private readonly bool obeysCancellation = obeysCancellation;

    internal Task<IReadOnlyList<string>> SearchAsync(string query, CancellationToken cancellationToken) =>
        this.obeysCancellation
            ? this.ReplyTo(query).Task.WaitAsync(cancellationToken)
            : this.ReplyTo(query).Task;

    internal void Reply(string query, params string[] entries) => this.ReplyTo(query).SetResult(entries);

    internal void Fail(string query, string message) =>
        this.ReplyTo(query).SetException(new InvalidOperationException(message));

    // The continuations do not run in the reply, thus they run on a pool thread, as they do after a
    // true call.
    private TaskCompletionSource<IReadOnlyList<string>> ReplyTo(string query) =>
        this.replies.GetOrAdd(
            key: query,
            valueFactory: static _ =>
                new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously));
}
