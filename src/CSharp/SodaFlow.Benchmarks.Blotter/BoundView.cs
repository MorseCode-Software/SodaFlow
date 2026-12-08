using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Input;

namespace SodaFlow.Benchmarks.Blotter;

/// <summary>
///     The handlers that a view attaches: one on each bindable of the blotter, and
///     one on each bindable of each row on the page. A bindable follows its cell only
///     while a handler is attached. Without these, a send reaches no bindable, and a
///     read samples the cell. A new list of rows detaches the rows that left and
///     attaches the rows that came, as a list control does.
/// </summary>
// ReSharper disable once InheritdocConsiderUsage - The summary says what the view attaches, which IDisposable does not.
internal sealed class BoundView : IDisposable
{
    private static readonly PropertyChangedEventHandler OnPropertyChanged = static (_, _) => { };
    private static readonly EventHandler OnCanExecuteChanged = static (_, _) => { };

    private readonly IBlotterViewModel blotter;
    private readonly PropertyChangedEventHandler onRows;
    private IReadOnlyList<IOrderRowViewModel> rows = [];

    internal BoundView(IBlotterViewModel blotter)
    {
        this.blotter = blotter;
        this.onRows = (_, _) => this.BindRows();

        Attach(values: Values(blotter), commands: Commands(blotter));
        blotter.Rows.PropertyChanged += this.onRows;
        this.BindRows();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        this.blotter.Rows.PropertyChanged -= this.onRows;

        foreach (IOrderRowViewModel row in this.rows)
        {
            Detach(values: Values(row), commands: Commands(row));
        }

        this.rows = [];
        Detach(values: Values(this.blotter), commands: Commands(this.blotter));
    }

    // ReSharper disable ParameterTypeCanBeEnumerable.Local - A loop over an array allocates no enumerator in a measured operation.
    private static void Attach(INotifyPropertyChanged[] values, ICommand[] commands)
    {
        foreach (INotifyPropertyChanged value in values)
        {
            value.PropertyChanged += OnPropertyChanged;
        }

        foreach (ICommand command in commands)
        {
            command.CanExecuteChanged += OnCanExecuteChanged;
        }
    }

    private static void Detach(INotifyPropertyChanged[] values, ICommand[] commands)
    {
        foreach (INotifyPropertyChanged value in values)
        {
            value.PropertyChanged -= OnPropertyChanged;
        }

        foreach (ICommand command in commands)
        {
            command.CanExecuteChanged -= OnCanExecuteChanged;
        }
    }
    // ReSharper restore ParameterTypeCanBeEnumerable.Local

    private static INotifyPropertyChanged[] Values(IBlotterViewModel blotter) =>
    [
        blotter.IdHeader, blotter.SymbolHeader, blotter.RemainingHeader, blotter.LimitHeader, blotter.Search,
        blotter.WorkingOnly, blotter.Page, blotter.WorkingCount, blotter.BuyExposure, blotter.SellExposure,
        blotter.LastFill, blotter.SelectedOrder, blotter.EntrySymbol, blotter.EntryQuantity, blotter.EntryLimit,
        blotter.EntryIsBuy, blotter.EntryError
    ];

    private static ICommand[] Commands(IBlotterViewModel blotter) =>
    [
        blotter.SortById, blotter.SortBySymbol, blotter.SortByRemaining, blotter.SortByLimit, blotter.NextPage,
        blotter.PreviousPage, blotter.CancelSelected, blotter.Submit, blotter.ClearInactive
    ];

    private static INotifyPropertyChanged[] Values(IOrderRowViewModel row) =>
    [
        row.Id, row.Symbol, row.Side, row.Trader, row.Quantity, row.Filled, row.Remaining, row.Limit, row.LastPrice,
        row.Notional, row.Edge, row.Status, row.IsWorking
    ];

    private static ICommand[] Commands(IOrderRowViewModel row) => [row.Cancel, row.AmendUp, row.AmendDown, row.Select];

    private void BindRows()
    {
        IReadOnlyList<IOrderRowViewModel> before = this.rows;
        IReadOnlyList<IOrderRowViewModel> after = this.blotter.Rows.Value;
        HashSet<IOrderRowViewModel> kept = [.. after];

        // ReSharper disable once LoopCanBePartlyConvertedToQuery - The test removes each row that stays from kept, and a query in a measured operation allocates.
        foreach (IOrderRowViewModel row in before)
        {
            if (!kept.Remove(row))
            {
                Detach(values: Values(row), commands: Commands(row));
            }
        }

        // What is left in kept came with this list.
        // ReSharper disable once LoopCanBePartlyConvertedToQuery - A query in a measured operation allocates.
        foreach (IOrderRowViewModel row in after)
        {
            if (kept.Contains(row))
            {
                Attach(values: Values(row), commands: Commands(row));
            }
        }

        this.rows = after;
    }
}
