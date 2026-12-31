using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using SodaFlow.Bindable.ObjectModel;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Samples.Accounts.ViewModels.Tests;

/// <summary>
///     Tests the two view models of the sample. They must operate in the same way,
///     thus each test runs on the two.
/// </summary>
[Arguments(false)]
[Arguments(true)]
public sealed class AccountsViewModelTests(bool hasOptimizedDrain)
{
    private const string TotalLabel = "Total across all accounts: ";

    // ReSharper disable once ReplaceWithPrimaryConstructorParameter - This field is needed so
    // hasOptimizedDrain is not captured into a mutable variable.
    private readonly bool hasOptimizedDrain = hasOptimizedDrain;

    [Test]
    public async Task ADepositChangesOneRowAndTheTotal()
    {
        using IAccountsViewModel viewModel = this.Create();
        IReadOnlyList<IAccountRowViewModel> rows = viewModel.Rows.Value;
        decimal[] balances = [.. rows.Select(Balance)];
        decimal total = Total(viewModel);
        Click(rows[2].Deposit);
        balances[2] += 100m;

        await Assert.That(ReferenceEquals(objA: viewModel.Rows.Value, objB: rows)).IsTrue();
        await Assert.That(rows.Select(Balance).SequenceEqual(balances)).IsTrue();
        await Assert.That(Total(viewModel)).IsEqualTo(total + 100m);
    }

    // The rows change with the page, thus this also tests that the deposits follow the rows.
    [Test]
    public async Task ADepositFromTheSecondPageGoesToItsAccount()
    {
        using IAccountsViewModel viewModel = this.Create();
        Click(viewModel.NextPage);
        IAccountRowViewModel row = viewModel.Rows.Value[0];
        decimal balance = Balance(row);
        Click(row.Deposit);

        await Assert.That(Balance(row)).IsEqualTo(balance + 100m);
    }

    [Test]
    public async Task AFrozenAccountTakesNoDeposit()
    {
        using IAccountsViewModel viewModel = this.Create();
        IAccountRowViewModel row = GoToFrozenRow(viewModel);
        decimal balance = Balance(row);
        Click(row.Deposit);

        await Assert.That(CanClick(row.Deposit)).IsFalse();
        await Assert.That(Balance(row)).IsEqualTo(balance);
    }

    [Test]
    public async Task ADrainEmptiesTheFrozenAccountsAndDisablesItself()
    {
        using IAccountsViewModel viewModel = this.Create();
        IAccountRowViewModel row = GoToFrozenRow(viewModel);
        decimal[] activeBalances = [.. ActiveRows().Select(Balance)];
        decimal total = Total(viewModel);

        await Assert.That(CanClick(viewModel.DrainFrozenAccounts)).IsTrue();

        Click(viewModel.DrainFrozenAccounts);

        await Assert.That(Balance(row)).IsEqualTo(0m);
        await Assert.That(ActiveRows().Select(Balance).SequenceEqual(activeBalances)).IsTrue();
        await Assert.That(Total(viewModel)).IsLessThan(total);
        await Assert.That(CanClick(viewModel.DrainFrozenAccounts)).IsFalse();

        return;

        IEnumerable<IAccountRowViewModel> ActiveRows() =>
            viewModel.Rows.Value.Where(static accountRow => !accountRow.IsFrozen.Value);
    }

    [Test]
    public async Task AHeaderSortsTheListAndThenReversesIt()
    {
        using IAccountsViewModel viewModel = this.Create();
        Click(viewModel.SortByNumber);
        string[] first = Numbers(viewModel);

        await Assert.That(first.Order(StringComparer.Ordinal).SequenceEqual(first)).IsTrue();
        await Assert.That(viewModel.NumberHeader.Value).IsEqualTo("Number \u25b2");

        Click(viewModel.SortByNumber);
        string[] last = Numbers(viewModel);

        await Assert.That(last.OrderDescending(StringComparer.Ordinal).SequenceEqual(last)).IsTrue();
        await Assert.That(last.Intersect(first)).IsEmpty();
        await Assert.That(viewModel.NumberHeader.Value).IsEqualTo("Number \u25bc");
    }

    [Test]
    public async Task TheBalanceHeaderStartsAtTheLargestBalance()
    {
        using IAccountsViewModel viewModel = this.Create();
        Click(viewModel.SortByBalance);
        decimal[] balances = [.. viewModel.Rows.Value.Select(Balance)];

        await Assert.That(balances.OrderDescending().SequenceEqual(balances)).IsTrue();
        await Assert.That(viewModel.BalanceHeader.Value).IsEqualTo("Balance \u25bc");
    }

    [Test]
    public async Task AChangeOfTheFilterGoesBackToTheFirstPage()
    {
        using IAccountsViewModel viewModel = this.Create();
        string firstPage = viewModel.Page.Value;

        await Assert.That(CanClick(viewModel.PreviousPage)).IsFalse();

        Click(viewModel.NextPage);

        await Assert.That(viewModel.Page.Value).IsNotEqualTo(firstPage);
        await Assert.That(CanClick(viewModel.PreviousPage)).IsTrue();

        viewModel.ShowFrozen.Value = true;

        await Assert.That(CanClick(viewModel.PreviousPage)).IsFalse();

        viewModel.ShowFrozen.Value = false;

        await Assert.That(viewModel.Page.Value).IsEqualTo(firstPage);
    }

    [Test]
    public async Task ADisposalReleasesTheRowsAndTheCommands()
    {
        IAccountsViewModel viewModel = this.Create();
        IAccountRowViewModel row = viewModel.Rows.Value[0];
        viewModel.Dispose();

        await Assert.That(CanClick(row.Deposit)).IsFalse();
        await Assert.That(CanClick(viewModel.NextPage)).IsFalse();
        await Assert.That(CanClick(viewModel.DrainFrozenAccounts)).IsFalse();
    }

    // The scheduler is immediate, thus each bindable has its new value when a click returns.
    private IAccountsViewModel Create()
    {
        BindableFactory bindableFactory = new(BindingScheduler.Immediate);

        return this.hasOptimizedDrain
            ? AccountsViewModelOptimizedDrain.Create(bindableFactory)
            : AccountsViewModel.Create(bindableFactory);
    }

    /// <summary>Shows the frozen accounts, and moves to the first page that has one.</summary>
    private static IAccountRowViewModel GoToFrozenRow(IAccountsViewModel viewModel)
    {
        viewModel.ShowFrozen.Value = true;

        while (!viewModel.Rows.Value.Any(static row => row.IsFrozen.Value))
        {
            Click(viewModel.NextPage);
        }

        return viewModel.Rows.Value.First(static row => row.IsFrozen.Value);
    }

    private static string[] Numbers(IAccountsViewModel viewModel) =>
        [.. viewModel.Rows.Value.Select(static row => row.Number.Value)];

    private static decimal Balance(IAccountRowViewModel row) => Dollars(row.Balance.Value);

    private static decimal Total(IAccountsViewModel viewModel) => Dollars(viewModel.Total.Value[TotalLabel.Length..]);

    private static decimal Dollars(string text) =>
        decimal.Parse(s: text, style: NumberStyles.Currency, provider: CultureInfo.GetCultureInfo("en-US"));

    private static void Click(ICommand command) => command.Execute(null);

    private static bool CanClick(ICommand command) => command.CanExecute(null);
}
