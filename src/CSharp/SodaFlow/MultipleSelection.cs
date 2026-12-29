using System;
using System.Collections.Generic;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     Creates a <see cref="MultipleSelection{T}" /> of several items of a list. For the
///     items of a reactive collection, use <c>CreateMultipleSelection</c> of the
///     collections package.
/// </summary>
[PublicAPI]
public static class MultipleSelection
{
    /// <summary>
    ///     Makes a selection of several items of a list. Two items are the same item when
    ///     the default comparer finds them equal.
    /// </summary>
    /// <typeparam name="T">The type of an item.</typeparam>
    /// <param name="itemsCell">The list.</param>
    /// <param name="initialSelection">
    ///     The items that are selected first. An item that the list does not have is left
    ///     out.
    /// </param>
    /// <param name="selectionsStreams">
    ///     The requests that change the selection. In one transaction, they apply in the
    ///     sequence of these streams.
    /// </param>
    /// <returns>The selection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     An argument is null.
    /// </exception>
    /// <remarks>
    ///     An item that changes, and is then not equal to the old one, is a different item
    ///     and is not selected. Give a comparer of an id to keep it selected.
    /// </remarks>
    public static MultipleSelection<T> Create<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        IEnumerable<T> initialSelection,
        params Stream<SelectionEdit<T>>[] selectionsStreams)
        where T : notnull =>
        Create(
            itemsCell: itemsCell,
            initialSelection: initialSelection,
            comparer: EqualityComparer<T>.Default,
            selectionsStreams: selectionsStreams);

    /// <summary>
    ///     Makes a selection of several items of a list, with a comparer of the items.
    /// </summary>
    /// <typeparam name="T">The type of an item.</typeparam>
    /// <param name="itemsCell">The list.</param>
    /// <param name="initialSelection">
    ///     The items that are selected first. An item that the list does not have is left
    ///     out.
    /// </param>
    /// <param name="comparer">
    ///     Tells if two items are the same item. For a new list with an equal item, the
    ///     selection has the object of the new list.
    /// </param>
    /// <param name="selectionsStreams">
    ///     The requests that change the selection. In one transaction, they apply in the
    ///     sequence of these streams.
    /// </param>
    /// <returns>The selection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     An argument is null.
    /// </exception>
    public static MultipleSelection<T> Create<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        IEnumerable<T> initialSelection,
        IEqualityComparer<T> comparer,
        params Stream<SelectionEdit<T>>[] selectionsStreams)
        where T : notnull
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: initialSelection, paramName: nameof(initialSelection));
        ThrowHelper.ThrowIfNull(argument: comparer, paramName: nameof(comparer));
        ThrowHelper.ThrowIfNull(argument: selectionsStreams, paramName: nameof(selectionsStreams));

        return itemsCell.CreateMultipleSelectionImpl(
            initialSelection: initialSelection,
            comparer: comparer,
            selectionsStreams: selectionsStreams);
    }
}
