using System;
using System.Collections.Generic;
using System.Globalization;
using JetBrains.Annotations;
using SodaFlow.Async;
using SodaFlow.Bindable.ObjectModel;
using SodaFlow.Functional;

namespace SodaFlow.Samples.Search.ViewModels;

/// <summary>
///     A search at each keystroke. Each keystroke starts a search, a new search
///     replaces the search in operation, and the results, the busy state, and the
///     error message are functions of the same graph.
/// </summary>
/// <remarks>
///     <para>
///         This condition is difficult to write manually. A user that types faster
///         than Catalog replies makes some searches operate at the same time. The
///         usual defects are a previous reply that replaces a new reply, a spinner
///         that does not stop because a canceled search did not decrease a
///         counter, a previous error on the screen after a subsequent search gave
///         results, and results below a box that is now empty. None of those
///         defects is possible here. SwitchLatest lets only the newest search
///         publish. The graph calculates IsRunning and does not count it. Each
///         change of the text removes the error. An empty box cancels the search
///         and removes the results.
///     </para>
///     <para>
///         Type "fail" to see the error path. Type slowly and then quickly to see
///         a new search replace a previous search.
///     </para>
/// </remarks>
// ReSharper disable once InheritdocConsiderUsage
public sealed class SearchViewModel : ISearchViewModel
{
    private static readonly IReadOnlyList<string> NoResults = [];

    private readonly IReadOnlyList<IDisposable> disposables;

    #region Constructor

    private SearchViewModel(
        AsyncMapStatus<string> status,
        ITwoWayBindableValue<string> query,
        IOneWayBindableValue<IReadOnlyList<string>> results,
        IOneWayBindableValue<string> summary,
        IOneWayBindableValue<string> error,
        IOneWayBindableValue<bool> hasError,
        IOneWayBindableValue<bool> isBusy,
        IBindableAction cancel)
    {
        this.Query = query;
        this.Results = results;
        this.Summary = summary;
        this.Error = error;
        this.HasError = hasError;
        this.IsBusy = isBusy;
        this.Cancel = cancel;

        // Each bindable holds a subscription into the graph, and the status is the async
        // pipeline. Disposal of the pipeline removes it and cancels each operation in it. The two
        // types are different, but the disposal of each is the same, thus one list holds the two
        // types.
        this.disposables = [query, results, summary, error, hasError, isBusy, cancel, status];
    }

    #endregion

    /// <inheritdoc />
    public ITwoWayBindableValue<string> Query { get; }

    /// <inheritdoc />
    public IOneWayBindableValue<IReadOnlyList<string>> Results { get; }

    /// <inheritdoc />
    public IOneWayBindableValue<string> Summary { get; }

    /// <inheritdoc />
    public IOneWayBindableValue<string> Error { get; }

    /// <inheritdoc />
    public IOneWayBindableValue<bool> HasError { get; }

    /// <inheritdoc />
    [UsedImplicitly] // Both views bind this property in XAML, which the inspection of this project does not read.
    public IOneWayBindableValue<bool> IsBusy { get; }

    /// <inheritdoc />
    public IBindableAction Cancel { get; }

    /// <inheritdoc />
    /// <remarks>
    ///     Each entry holds a subscription into the graph, and its disposal releases
    ///     that subscription.
    ///     <para />
    ///     The remarks of the counter sample name this condition. The list holds the
    ///     status of the async pipeline and the bindables, thus its type is
    ///     <see cref="IDisposable" />. The constructor gives the result of the
    ///     disposal of the status.
    /// </remarks>
    public void Dispose()
    {
        foreach (IDisposable disposable in this.disposables)
        {
            disposable.Dispose();
        }
    }

    /// <param name="bindableFactory">The bindable factory.</param>
    /// <param name="search">
    ///     Gives the entries that contain the text of a query. Each head gives
    ///     <see cref="Catalog.SearchAsync" />, and a test can give a function that
    ///     replies immediately.
    /// </param>
    /// <param name="handleException">
    ///     Gets each exception of the search pipeline that has no caller and that
    ///     the errors stream cannot get. It must not throw. Each head logs the
    ///     exception.
    /// </param>
    public static ISearchViewModel Create(
        IBindableFactory bindableFactory,
        CatalogSearch search,
        Action<Exception> handleException) =>
        Transaction.Run(() =>
        {
            CellSink<string> query = Cell.CreateSink(string.Empty);
            StreamSink<Unit> cancel = Stream.CreateSink<Unit>();

            // MapAsync publishes into these two streams, and the code after them reads the two
            // streams. This code divides the successes from the failures at the source, thus no
            // result needs a test for an error.
            StreamSink<IReadOnlyList<string>> found =
                Stream.CreateSink<IReadOnlyList<string>>();

            StreamSink<Exception> failed = Stream.CreateSink<Exception>();

            // Calm is first. A key that stays down, or a move of the caret, sends the same text
            // again, and a second search for that text has no value. This code uses Updates and
            // not Values, because a round-trip is not necessary for the empty initial query.
            Stream<string> textChangesStream = query.Calm().Updates();

            Stream<string> searches = textChangesStream.Filter(static q => !string.IsNullOrWhiteSpace(q));

            // An empty box starts no search. Thus, it needs a stream of its own that cancels the
            // search in operation and removes the results of the text before it.
            Stream<Unit> clearedStream =
                textChangesStream.Filter(string.IsNullOrWhiteSpace).MapTo(Unit.Value);

            AsyncMapStatus<string> searchStatus =
                searches.MapAsync(
                    results: found,
                    errors: failed,
                    handleException: handleException,
                    operation: async (query, factory, token) =>
                        factory.FromValue(await search(query: query, cancellationToken: token)),

                    // The full concurrency policy is in one argument. A new keystroke replaces
                    // the search in operation, and the search that it replaces cannot publish.
                    // That is the race condition that makes this screen difficult to write
                    // manually.
                    strategy: AsyncConcurrencyStrategy.SwitchLatest(),
                    cancelAll: cancel.OrElse(clearedStream));

            // The results stay until the next search replaces them or the box becomes empty. Thus,
            // after a cancellation and after a failure, the list shows the last results that came.
            Cell<IReadOnlyList<string>> results = found.OrElse(clearedStream.MapTo(NoResults)).Hold(NoResults);

            // Each change of the text removes the error, thus a previous message cannot stay after
            // its text. A failure has priority when the two streams fire together, because OrElse
            // uses its left argument first.
            Cell<string> error =
                failed
                    .Map(static e => e.Message)
                    .OrElse(textChangesStream.MapTo(string.Empty))
                    .Hold(string.Empty);

            // The graph calculates this and does not count it. There is no += 1 that can become
            // incorrect.
            Cell<bool> busy = searchStatus.IsRunning;

            Cell<string> summary =
                results.Lift(
                    cell2: busy,
                    f: static (r, isBusy) =>
                        isBusy
                            ? "Searching..."
                            : r.Count.ToString(CultureInfo.CurrentCulture) + " result(s)");

            return new SearchViewModel(
                status: searchStatus,
                query:
                bindableFactory.CreateTwoWay(query), // Two-way: the view writes here, and the cell stays authoritative.
                results: bindableFactory.CreateOneWay(results),
                summary: bindableFactory.CreateOneWay(summary),
                error: bindableFactory.CreateOneWay(error),
                hasError: bindableFactory.CreateOneWay(error.Map(static e => e.Length > 0)),
                isBusy: bindableFactory.CreateOneWay(busy),
                cancel: bindableFactory.CreateBindableAction(
                    firingsStreamSink: cancel,
                    isEnabledCell: busy)); // Cancel is offered only while something is actually running.
        });
}
