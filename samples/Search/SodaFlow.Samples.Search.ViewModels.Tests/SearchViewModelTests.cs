using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows.Input;
using SodaFlow.Bindable.ObjectModel;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Samples.Search.ViewModels.Tests;

public sealed class SearchViewModelTests
{
    private readonly ConcurrentQueue<Exception> exceptionsWithNoCaller = new();

    [After(HookType.Test)]
    public async Task NoExceptionHasNoCaller() => await Assert.That(this.exceptionsWithNoCaller).IsEmpty();

    [Test]
    public async Task ASearchShowsItsResults()
    {
        ManualCatalog catalog = new(obeysCancellation: true);
        using ISearchViewModel viewModel = this.Create(catalog);
        viewModel.Query.Value = "par";

        await Assert.That(viewModel.IsBusy.Value).IsTrue();
        await Assert.That(viewModel.Summary.Value).IsEqualTo("Searching...");
        await Assert.That(CanExecute(viewModel.Cancel)).IsTrue();

        catalog.Reply(query: "par", "Paris");
        await WaitUntil(() => IsIdle(viewModel) && viewModel.Results.Value.Count == 1);

        await Assert.That(viewModel.Results.Value).IsEquivalentTo(["Paris"]);
        await Assert.That(viewModel.Summary.Value).IsEqualTo("1 result(s)");
        await Assert.That(CanExecute(viewModel.Cancel)).IsFalse();
    }

    [Test]
    public async Task ANewSearchReplacesTheSearchInOperation()
    {
        ManualCatalog catalog = new(obeysCancellation: false);
        using ISearchViewModel viewModel = this.Create(catalog);
        viewModel.Query.Value = "par";
        viewModel.Query.Value = "lon";
        catalog.Reply(query: "lon", "London");
        catalog.Reply(query: "par", "Paris");
        await WaitUntil(() => IsIdle(viewModel) && viewModel.Results.Value.Count == 1);

        await Assert.That(viewModel.Results.Value).IsEquivalentTo(["London"]);
    }

    [Test]
    public async Task ANewSearchClearsTheError()
    {
        ManualCatalog catalog = new(obeysCancellation: true);
        using ISearchViewModel viewModel = this.Create(catalog);
        viewModel.Query.Value = "fail";
        catalog.Fail(query: "fail", message: "unavailable");
        await WaitUntil(() => IsIdle(viewModel) && viewModel.HasError.Value);

        await Assert.That(viewModel.Error.Value).IsEqualTo("unavailable");
        await Assert.That(viewModel.HasError.Value).IsTrue();

        viewModel.Query.Value = "par";

        await Assert.That(viewModel.Error.Value).IsEqualTo(string.Empty);
        await Assert.That(viewModel.HasError.Value).IsFalse();
    }

    [Test]
    [Arguments("", true)]
    [Arguments("", false)]
    [Arguments("  ", true)]
    public async Task AnEmptyBoxCancelsTheSearchInOperation(string empty, bool obeysCancellation)
    {
        ManualCatalog catalog = new(obeysCancellation);
        using ISearchViewModel viewModel = this.Create(catalog);
        viewModel.Query.Value = "par";
        viewModel.Query.Value = empty;
        catalog.Reply(query: "par", "Paris");
        await WaitUntil(() => IsIdle(viewModel));

        await Assert.That(viewModel.Results.Value).IsEmpty();
        await Assert.That(viewModel.Summary.Value).IsEqualTo("0 result(s)");
    }

    [Test]
    [Arguments("")]
    [Arguments("  ")]
    public async Task AnEmptyBoxClearsTheResultsAndTheError(string empty)
    {
        ManualCatalog catalog = new(obeysCancellation: true);
        using ISearchViewModel viewModel = this.Create(catalog);
        viewModel.Query.Value = "par";
        catalog.Reply(query: "par", "Paris");
        await WaitUntil(() => IsIdle(viewModel) && viewModel.Results.Value.Count == 1);
        viewModel.Query.Value = "fail";
        catalog.Fail(query: "fail", message: "unavailable");
        await WaitUntil(() => IsIdle(viewModel) && viewModel.HasError.Value);

        // A search that fails keeps the results before it, thus there are two values to clear.
        await Assert.That(viewModel.Results.Value).IsEquivalentTo(["Paris"]);
        await Assert.That(viewModel.HasError.Value).IsTrue();

        viewModel.Query.Value = empty;

        await Assert.That(viewModel.Results.Value).IsEmpty();
        await Assert.That(viewModel.HasError.Value).IsFalse();
    }

    [Test]
    public async Task CancelStopsTheSearchAndKeepsTheLastResults()
    {
        ManualCatalog catalog = new(obeysCancellation: true);
        using ISearchViewModel viewModel = this.Create(catalog);
        viewModel.Query.Value = "par";
        catalog.Reply(query: "par", "Paris");
        await WaitUntil(() => IsIdle(viewModel) && viewModel.Results.Value.Count == 1);
        viewModel.Query.Value = "lon";
        viewModel.Cancel.Execute(null);
        catalog.Reply(query: "lon", "London");
        await WaitUntil(() => IsIdle(viewModel));

        await Assert.That(viewModel.Results.Value).IsEquivalentTo(["Paris"]);
        await Assert.That(viewModel.HasError.Value).IsFalse();
    }

    private static bool CanExecute(ICommand command) => command.CanExecute(null);

    // True when no search runs and each bindable that depends on it shows that.
    private static bool IsIdle(ISearchViewModel viewModel) =>
        !viewModel.IsBusy.Value
        && !CanExecute(viewModel.Cancel)
        && viewModel.Summary.Value != "Searching...";

    // A search completes on a pool thread and the bindables change there one after the other. Thus,
    // a test waits for the values that it expects. The limit is only for a value that does not come.
    private static async Task WaitUntil(Func<bool> condition)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();

        while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(30))
        {
            await Task.Delay(5);
        }

        await Assert.That(condition()).IsTrue();
    }

    // The scheduler is immediate, thus each bindable has its new value when a call returns.
    private ISearchViewModel Create(ManualCatalog catalog) =>
        SearchViewModel.Create(
            bindableFactory: new BindableFactory(BindingScheduler.Immediate),
            search: catalog.SearchAsync,
            handleException: this.exceptionsWithNoCaller.Enqueue);
}
