using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow;

/// <summary>
///     Creates an <see cref="SingleSelection{T}" />: a list and its selection in the
///     graph, which is always an item of the list or no selection.
/// </summary>
[PublicAPI]
public static class SingleSelection
{
    /// <summary>
    ///     Creates a list and its valid selection in the graph.
    /// </summary>
    /// <typeparam name="T">The type of an item.</typeparam>
    /// <param name="itemsCell">The list.</param>
    /// <param name="initialSelection">The selection that the selection asks for at the start.</param>
    /// <returns>The selection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="itemsCell" /> is null.
    /// </exception>
    public static SingleSelection<T> Create<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        Maybe<T> initialSelection)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));

        return new SingleSelection<T>(
            itemsCell: itemsCell,
            initialSelection: initialSelection,
            selectionsStream: null,
            chooseSelection: null,
            comparer: null);
    }

    /// <summary>
    ///     Creates a list and its valid selection in the graph.
    /// </summary>
    /// <typeparam name="T">The type of an item.</typeparam>
    /// <param name="itemsCell">The list.</param>
    /// <param name="initialSelection">The selection that the selection asks for at the start.</param>
    /// <param name="comparer">
    ///     Compares two items. Two lists compare by reference. Where the comparer finds a new
    ///     value of the selected item equal to the old one, the selection takes the new value. A
    ///     struct is a new value only where its own Equals finds a difference.
    /// </param>
    /// <returns>The selection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="itemsCell" /> or <paramref name="comparer" /> is null.
    /// </exception>
    public static SingleSelection<T> Create<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        Maybe<T> initialSelection,
        IEqualityComparer<T> comparer)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: comparer, paramName: nameof(comparer));

        return new SingleSelection<T>(
            itemsCell: itemsCell,
            initialSelection: initialSelection,
            selectionsStream: null,
            chooseSelection: null,
            comparer: comparer);
    }

    /// <summary>
    ///     Creates a list and its valid selection in the graph.
    ///     The selection is not empty while the list holds an item.
    /// </summary>
    /// <typeparam name="T">The type of an item.</typeparam>
    /// <param name="itemsCell">The list.</param>
    /// <param name="initialSelection">The selection that the selection asks for at the start.</param>
    /// <param name="chooseSelection">
    ///     Gives the item to select where the selection is not valid. The selection calls
    ///     it only for a list that is not empty, in the transaction of the change. It must
    ///     give an item of the list, or the transaction throws.
    /// </param>
    /// <returns>The selection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="itemsCell" /> or <paramref name="chooseSelection" /> is null.
    /// </exception>
    public static SingleSelection<T> Create<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        Maybe<T> initialSelection,
        Func<SelectionFallback<T>, T> chooseSelection)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: chooseSelection, paramName: nameof(chooseSelection));

        return new SingleSelection<T>(
            itemsCell: itemsCell,
            initialSelection: initialSelection,
            selectionsStream: null,
            chooseSelection: chooseSelection,
            comparer: null);
    }

    /// <summary>
    ///     Creates a list and its valid selection in the graph.
    ///     The selection is not empty while the list holds an item.
    /// </summary>
    /// <typeparam name="T">The type of an item.</typeparam>
    /// <param name="itemsCell">The list.</param>
    /// <param name="initialSelection">The selection that the selection asks for at the start.</param>
    /// <param name="chooseSelection">
    ///     Gives the item to select where the selection is not valid. The selection calls
    ///     it only for a list that is not empty, in the transaction of the change. It must
    ///     give an item of the list, or the transaction throws.
    /// </param>
    /// <param name="comparer">
    ///     Compares two items. Two lists compare by reference. Where the comparer finds a new
    ///     value of the selected item equal to the old one, the selection takes the new value. A
    ///     struct is a new value only where its own Equals finds a difference.
    /// </param>
    /// <returns>The selection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="itemsCell" />, <paramref name="chooseSelection" />, or <paramref name="comparer" /> is null.
    /// </exception>
    public static SingleSelection<T> Create<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        Maybe<T> initialSelection,
        Func<SelectionFallback<T>, T> chooseSelection,
        IEqualityComparer<T> comparer)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: chooseSelection, paramName: nameof(chooseSelection));
        ThrowHelper.ThrowIfNull(argument: comparer, paramName: nameof(comparer));

        return new SingleSelection<T>(
            itemsCell: itemsCell,
            initialSelection: initialSelection,
            selectionsStream: null,
            chooseSelection: chooseSelection,
            comparer: comparer);
    }

    /// <summary>
    ///     Creates a list and its valid selection in the graph. The graph asks for a selection with
    ///     <paramref name="selectionsStream" />.
    /// </summary>
    /// <typeparam name="T">The type of an item.</typeparam>
    /// <param name="itemsCell">The list.</param>
    /// <param name="initialSelection">The selection that the selection asks for at the start.</param>
    /// <param name="selectionsStream">
    ///     The selections that the graph asks for. A selection that a view asks for in
    ///     the same transaction wins.
    /// </param>
    /// <returns>The selection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="itemsCell" /> or <paramref name="selectionsStream" /> is null.
    /// </exception>
    public static SingleSelection<T> Create<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        Maybe<T> initialSelection,
        Stream<Maybe<T>> selectionsStream)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: selectionsStream, paramName: nameof(selectionsStream));

        return new SingleSelection<T>(
            itemsCell: itemsCell,
            initialSelection: initialSelection,
            selectionsStream: selectionsStream,
            chooseSelection: null,
            comparer: null);
    }

    /// <summary>
    ///     Creates a list and its valid selection in the graph. The graph asks for a selection with
    ///     <paramref name="selectionsStream" />.
    /// </summary>
    /// <typeparam name="T">The type of an item.</typeparam>
    /// <param name="itemsCell">The list.</param>
    /// <param name="initialSelection">The selection that the selection asks for at the start.</param>
    /// <param name="selectionsStream">
    ///     The selections that the graph asks for. A selection that a view asks for in
    ///     the same transaction wins.
    /// </param>
    /// <param name="comparer">
    ///     Compares two items. Two lists compare by reference. Where the comparer finds a new
    ///     value of the selected item equal to the old one, the selection takes the new value. A
    ///     struct is a new value only where its own Equals finds a difference.
    /// </param>
    /// <returns>The selection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="itemsCell" />, <paramref name="selectionsStream" />, or <paramref name="comparer" /> is null.
    /// </exception>
    public static SingleSelection<T> Create<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        Maybe<T> initialSelection,
        Stream<Maybe<T>> selectionsStream,
        IEqualityComparer<T> comparer)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: selectionsStream, paramName: nameof(selectionsStream));
        ThrowHelper.ThrowIfNull(argument: comparer, paramName: nameof(comparer));

        return new SingleSelection<T>(
            itemsCell: itemsCell,
            initialSelection: initialSelection,
            selectionsStream: selectionsStream,
            chooseSelection: null,
            comparer: comparer);
    }

    /// <summary>
    ///     Creates a list and its valid selection in the graph. The graph asks for a selection with
    ///     <paramref name="selectionsStream" />.
    ///     The selection is not empty while the list holds an item.
    /// </summary>
    /// <typeparam name="T">The type of an item.</typeparam>
    /// <param name="itemsCell">The list.</param>
    /// <param name="initialSelection">The selection that the selection asks for at the start.</param>
    /// <param name="selectionsStream">
    ///     The selections that the graph asks for. A selection that a view asks for in
    ///     the same transaction wins.
    /// </param>
    /// <param name="chooseSelection">
    ///     Gives the item to select where the selection is not valid. The selection calls
    ///     it only for a list that is not empty, in the transaction of the change. It must
    ///     give an item of the list, or the transaction throws.
    /// </param>
    /// <returns>The selection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="itemsCell" />, <paramref name="selectionsStream" />, or <paramref name="chooseSelection" /> is null.
    /// </exception>
    public static SingleSelection<T> Create<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        Maybe<T> initialSelection,
        Stream<Maybe<T>> selectionsStream,
        Func<SelectionFallback<T>, T> chooseSelection)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: selectionsStream, paramName: nameof(selectionsStream));
        ThrowHelper.ThrowIfNull(argument: chooseSelection, paramName: nameof(chooseSelection));

        return new SingleSelection<T>(
            itemsCell: itemsCell,
            initialSelection: initialSelection,
            selectionsStream: selectionsStream,
            chooseSelection: chooseSelection,
            comparer: null);
    }

    /// <summary>
    ///     Creates a list and its valid selection in the graph. The graph asks for a selection with
    ///     <paramref name="selectionsStream" />.
    ///     The selection is not empty while the list holds an item.
    /// </summary>
    /// <typeparam name="T">The type of an item.</typeparam>
    /// <param name="itemsCell">The list.</param>
    /// <param name="initialSelection">The selection that the selection asks for at the start.</param>
    /// <param name="selectionsStream">
    ///     The selections that the graph asks for. A selection that a view asks for in
    ///     the same transaction wins.
    /// </param>
    /// <param name="chooseSelection">
    ///     Gives the item to select where the selection is not valid. The selection calls
    ///     it only for a list that is not empty, in the transaction of the change. It must
    ///     give an item of the list, or the transaction throws.
    /// </param>
    /// <param name="comparer">
    ///     Compares two items. Two lists compare by reference. Where the comparer finds a new
    ///     value of the selected item equal to the old one, the selection takes the new value. A
    ///     struct is a new value only where its own Equals finds a difference.
    /// </param>
    /// <returns>The selection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="itemsCell" />, <paramref name="selectionsStream" />, <paramref name="chooseSelection" />, or <paramref name="comparer" /> is null.
    /// </exception>
    public static SingleSelection<T> Create<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        Maybe<T> initialSelection,
        Stream<Maybe<T>> selectionsStream,
        Func<SelectionFallback<T>, T> chooseSelection,
        IEqualityComparer<T> comparer)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: selectionsStream, paramName: nameof(selectionsStream));
        ThrowHelper.ThrowIfNull(argument: chooseSelection, paramName: nameof(chooseSelection));
        ThrowHelper.ThrowIfNull(argument: comparer, paramName: nameof(comparer));

        return new SingleSelection<T>(
            itemsCell: itemsCell,
            initialSelection: initialSelection,
            selectionsStream: selectionsStream,
            chooseSelection: chooseSelection,
            comparer: comparer);
    }
}

/// <summary>
///     A list and its selection in the graph. The selection is always an item of the
///     list, or no selection. A view model shows it to a view through a bindable
///     selection of the bindable packages, which writes the choices of the user.
/// </summary>
/// <remarks>
///     <para>
///         A change of the list and a request of a selection in the same transaction
///         make one new selection, against the new list. A request of an item that the
///         list does not hold gives no selection, or the item of the callback. Where the
///         list holds an equal item, the selection is the object of the list.
///     </para>
///     <para>
///         <see cref="SelectedCell" /> fires only where the selection changes. It does
///         not fire for a new list that keeps the selection.
///     </para>
/// </remarks>
/// <typeparam name="T">The type of an item.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public sealed class SingleSelection<T> : ISingleSelectionCore<T, Maybe<T>>
{
    /// <summary>How a <see cref="Maybe{T}" /> shows a selection to the core package.</summary>
    // ReSharper disable once StaticMemberInGenericType - Each T gets one instance. It is read-only, thus that is safe.
    private static readonly SelectionOptionKind<T, Maybe<T>> MaybeKind = new(
        none: Maybe<T>.None,
        some: Maybe<T>.Some,
        // ReSharper disable once NullableWarningSuppressionIsUsed - The kind never reads the value of a None.
        read: static maybe => maybe.Match(onSome: static value => (true, value), onNone: static () => (false, default(T)!)));

    private readonly SingleSelectionCore<T, Maybe<T>> core;

    internal SingleSelection(
        Cell<IReadOnlyList<T>> itemsCell,
        Maybe<T> initialSelection,
        Stream<Maybe<T>>? selectionsStream,
        Func<SelectionFallback<T>, T>? chooseSelection,
        IEqualityComparer<T>? comparer) =>
        this.core = new SingleSelectionCore<T, Maybe<T>>(
            itemsCell: itemsCell,
            initialSelection: initialSelection,
            selectionsStream: selectionsStream,
            kind: MaybeKind,
            comparer: comparer,
            chooseSelection: chooseSelection == null
                ? null
                : (items, previousItems, lostSelection, lostIndex) => chooseSelection(
                    new SelectionFallback<T>(
                        items: items,
                        previousItems: previousItems,
                        lostSelection: lostSelection,
                        lostIndex: lostIndex)));

    /// <inheritdoc />
    public Cell<IReadOnlyList<T>> ItemsCell => this.core.ItemsCell;

    /// <inheritdoc />
    public Cell<Maybe<T>> SelectedCell => this.core.SelectedCell;

    SelectionOptionKind<T, Maybe<T>> ISingleSelectionCore<T, Maybe<T>>.Kind => this.core.Kind;

    IEqualityComparer<T>? ISingleSelectionCore<T, Maybe<T>>.GivenComparer => this.core.GivenComparer;

    bool ISingleSelectionCore<T, Maybe<T>>.HasFallback => this.core.HasFallback;

    void ISingleSelectionCore<T, Maybe<T>>.Select(Maybe<T> selection) => this.core.Select(selection);
}
