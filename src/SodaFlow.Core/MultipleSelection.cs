using System.Collections.Generic;
using System.Linq;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     The values that a user selected in a list or in a reactive collection, such as
///     the selected rows of a grid.
/// </summary>
/// <typeparam name="T">
///     The type of the selected values. For a selection in a reactive collection,
///     it is the type of the keys.
/// </typeparam>
/// <remarks>
///     <para>
///         The selection has only values that its list or its collection has. A value that
///         leaves the collection leaves the selection in the same transaction. If it comes
///         back in a different transaction, it is not selected.
///     </para>
///     <para>
///         No member here changes the selection. The construction gets the streams of the
///         requests that change it. See <see cref="SelectionEdit{T}" />.
///     </para>
/// </remarks>
[PublicAPI]
public sealed class MultipleSelection<T>
    where T : notnull
{
    private readonly object cacheGate = new();

    private readonly StreamSink<SelectionEdit<T>> editsStreamSink;

    private readonly ProjectedCellCache<T, bool> isSelectedCells;

    // The first cell of a value makes it. See KeyedRouter.
    private SelectionRouter<T>? router;

    private MultipleSelection(
        IEqualityComparer<T> equalityComparer,
        Cell<SelectedValues<T>> selectedCell,
        Stream<SelectionChange<T>> changesStream,
        StreamSink<SelectionEdit<T>> editsStreamSink)
    {
        this.EqualityComparer = equalityComparer;
        this.SelectedCell = selectedCell;
        this.ChangesStream = changesStream;
        this.editsStreamSink = editsStreamSink;
        this.isSelectedCells = new ProjectedCellCache<T, bool>(equalityComparer);
    }

    /// <summary>The selected values.</summary>
    public Cell<SelectedValues<T>> SelectedCell { get; }

    /// <summary>
    ///     The changes of the selection. Each one is in the transaction of the value of
    ///     <see cref="SelectedCell" /> that it gives.
    /// </summary>
    internal Stream<SelectionChange<T>> ChangesStream { get; }

    /// <summary>The comparer that finds a value in the selection.</summary>
    internal IEqualityComparer<T> EqualityComparer { get; }

    /// <summary>The number of values with a cell. The tests read this.</summary>
    internal int RoutedValueCount => this.router?.KeyCount ?? 0;

    /// <summary>
    ///     A cell that is true while one value is selected. It sends a value only when
    ///     that changes.
    /// </summary>
    /// <param name="value">
    ///     The value. The list or the collection does not have to have it.
    /// </param>
    /// <returns>The cell.</returns>
    public Cell<bool> IsSelectedCell(T value)
    {
        lock (this.cacheGate)
        {
            Cell<bool>? cachedCell = this.isSelectedCells.Get(value);

            if (cachedCell is not null)
            {
                return cachedCell;
            }
        }

        return TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.CreateIsSelectedCell(transaction: transaction, value: state.Value),
            state: (Self: this, Value: value));
    }

    /// <summary>
    ///     Makes a selection. A list and a collection each have a source of their own,
    ///     which finds the values.
    /// </summary>
    /// <typeparam name="TChange">The type of the changes of the source.</typeparam>
    /// <typeparam name="TContent">The type of the values of the source.</typeparam>
    /// <param name="transaction">The transaction of the construction.</param>
    /// <param name="source">Reads the source.</param>
    /// <param name="equalityComparer">Compares two values.</param>
    /// <param name="initialSelection">
    ///     The first selection. A value that the source does not have is left out.
    /// </param>
    /// <param name="selectionsStreams">The requests of the graph.</param>
    internal static MultipleSelection<T> CreateImpl<TChange, TContent>(
        TransactionInternal transaction,
        SelectionSource<T, TChange, TContent> source,
        IEqualityComparer<T> equalityComparer,
        T[] initialSelection,
        IEnumerable<Stream<SelectionEdit<T>>> selectionsStreams)
    {
        StreamSink<SelectionEdit<T>> editsStreamSink = new(static (first, second) => first.Then(second));

        // The requests of the user come last. Thus, a click has its result also where the graph changes the selection in
        // the same transaction.
        Stream<SelectionEdit<T>> selectionsStream =
            selectionsStreams.Append(editsStreamSink)
                .MergeImpl<SelectionEdit<T>, Stream<SelectionEdit<T>>>(
                    f: static (first, second) => first.Then(second),
                    paramName: nameof(selectionsStreams));

        // The transaction forces this at its close. Thus, a loop block can make a selection before the loop closes.
        LazySample<SelectedValues<T>> initial =
            source.ContentCell.SampleLazyMapped(
                transaction: transaction,
                f: content => source.First(content: content, initialSelection: initialSelection));

        (Cell<SelectedValues<T>> selectedCell, Stream<SelectionChange<T>> changesStream) =
            LoopedCell<SelectedValues<T>>.WithCapturesImpl(
                transaction: transaction,
                state: (Source: source, SelectionsStream: selectionsStream, Initial: initial),
                f: static (selectedLoopCell, state) =>
                {
                    SelectionSource<T, TChange, TContent> source = state.Source;

                    Stream<SelectionChange<T>> changesStream =
                        source.ChangesStream
                            .MergeMaybesImpl(
                                secondStream: state.SelectionsStream,
                                f: static (change, edit) => (Change: change, Edit: edit))
                            .SnapshotImpl(
                                firstBehavior: selectedLoopCell,
                                secondBehavior: source.ContentCell,
                                f: (input, selected, contentBefore) =>
                                    source.Next(
                                        before: selected,
                                        contentBefore: contentBefore,
                                        change: input.Change,
                                        edit: input.Edit.TryGetValue(out SelectionEdit<T> edit) ? edit : null))
                            .FilterSomeInternal();

                    Cell<SelectedValues<T>> selectedCell =
                        changesStream.MapImpl(static change => change.After).HoldLazyImpl(state.Initial);

                    return (Cell: selectedCell, Captures: changesStream);
                });

        return new MultipleSelection<T>(
            equalityComparer: equalityComparer,
            selectedCell: selectedCell,
            changesStream: changesStream,
            editsStreamSink: editsStreamSink);
    }

    /// <summary>
    ///     Sends a request of the user. In a transaction with more requests, it applies
    ///     after those of the graph. Only the bindable packages use this. An application
    ///     gives its requests to the construction.
    /// </summary>
    internal void Select(SelectionEdit<T> edit) => this.editsStreamSink.SendImpl(edit);

    private Cell<bool> CreateIsSelectedCell(TransactionInternal transaction, T value)
    {
        lock (this.cacheGate)
        {
            Cell<bool>? cachedCell = this.isSelectedCells.Get(value);

            if (cachedCell is not null)
            {
                return cachedCell;
            }

            this.router ??=
                new SelectionRouter<T>(
                    transaction: transaction,
                    sourceStream: this.ChangesStream,
                    comparer: this.EqualityComparer);

            // The router can visit a cell whose value did not change, when a change names more values than have cells.
            Cell<bool> createdCell =
                this.router
                    .StreamFor(
                        transaction: transaction,
                        key: value,
                        project: change =>
                        {
                            bool isSelected = change.After.Contains(value);

                            return isSelected == change.Before.Contains(value)
                                ? MaybeInternal<bool>.None
                                : MaybeInternal.Some(isSelected);
                        })
                    .HoldLazyImpl(
                        this.SelectedCell.SampleLazyMapped(
                            transaction: transaction,
                            f: selected => selected.Contains(value)));

            this.isSelectedCells.Set(key: value, cell: createdCell);

            return createdCell;
        }
    }
}

/// <summary>What a selection reads of the list or of the collection that it is in.</summary>
/// <typeparam name="T">The type of the values.</typeparam>
/// <typeparam name="TChange">The type of the changes.</typeparam>
/// <typeparam name="TContent">The type of the content, which has the values.</typeparam>
internal abstract class SelectionSource<T, TChange, TContent>
    where T : notnull
{
    internal abstract Stream<TChange> ChangesStream { get; }

    internal abstract Cell<TContent> ContentCell { get; }

    /// <summary>The first selection: the values of a list that the content has.</summary>
    internal abstract SelectedValues<T> First(TContent content, IEnumerable<T> initialSelection);

    /// <summary>
    ///     The selection after a transaction, or nothing when it did not change.
    /// </summary>
    /// <param name="before">The selection before the transaction.</param>
    /// <param name="contentBefore">The content before the transaction.</param>
    /// <param name="change">The change of the content, when it changed.</param>
    /// <param name="edit">The requests as one request, or null.</param>
    /// <remarks>
    ///     The change of the content applies first, and each request then reads the
    ///     content after the transaction. Thus, no value of the cell has a value that the
    ///     source does not have in the same transaction.
    /// </remarks>
    internal abstract MaybeInternal<SelectionChange<T>> Next(
        SelectedValues<T> before,
        TContent contentBefore,
        MaybeInternal<TChange> change,
        SelectionEdit<T>? edit);
}

/// <summary>Sends each change of a selection only to the cells of the values that it names.</summary>
/// <typeparam name="T">The type of the selected values.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The summary says what the router does, which the base action does not.
internal sealed class SelectionRouter<T>(
    in TransactionInternal transaction,
    in Stream<SelectionChange<T>> sourceStream,
    in IEqualityComparer<T> comparer)
    : KeyedRouter<T, SelectionChange<T>>(
        transaction: transaction,
        sourceStream: sourceStream,
        comparer: comparer)
    where T : notnull
{
    private protected override int NamedKeyCost(SelectionChange<T> change) => change.ChangedValues.Count;

    private protected override void RouteNamedKeys(TransactionInternal transaction, SelectionChange<T> change)
    {
        // ReSharper disable once ForCanBeConvertedToForeach - An index does not box an enumerator of the interface.
        for (int index = 0; index < change.ChangedValues.Count; index++)
        {
            this.RouteKey(transaction: transaction, change: change, key: change.ChangedValues[index]);
        }
    }
}

/// <summary>A change of a <see cref="MultipleSelection{T}" />.</summary>
/// <typeparam name="T">The type of the selected values.</typeparam>
internal sealed class SelectionChange<T>(
    in SelectedValues<T> before,
    in SelectedValues<T> after,
    in IReadOnlyList<T> changedValues)
    where T : notnull
{
    internal SelectedValues<T> After { get; } = after;

    internal SelectedValues<T> Before { get; } = before;

    /// <summary>
    ///     The values that entered or left, each one time, and no other value. This is
    ///     empty when a value only got a different spelling.
    /// </summary>
    internal IReadOnlyList<T> ChangedValues { get; } = changedValues;
}
