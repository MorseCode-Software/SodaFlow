using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow.Collections;

/// <summary>
///     The C# surface of a selection in a collection. See
///     <see cref="SingleSelection{T}" /> and <see cref="MultipleSelection{T}" />.
/// </summary>
[PublicAPI]
public static class CollectionSelectionExtensionMethods
{
    /// <summary>
    ///     Makes a selection of one item of a collection, by its key.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="collection">The collection or view to select in.</param>
    /// <param name="initialSelection">
    ///     The key that is selected first, or no value. A key that the collection does not
    ///     have counts as no value.
    /// </param>
    /// <returns>The selection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" /> is null.
    /// </exception>
    /// <remarks>
    ///     An item that leaves <paramref name="collection" /> is no longer selected. Thus, in
    ///     a filtered view, an item that the filter hides loses the selection.
    /// </remarks>
    public static SingleSelection<TKey> CreateSingleSelection<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        Maybe<TKey> initialSelection)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));

        return SingleSelection.Create(
            itemsCell: KeysOf(collection),
            initialSelection: initialSelection);
    }

    /// <summary>
    ///     Makes a selection of one item of a collection, by its key,
    ///     that is not empty while the collection has an item.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="collection">The collection or view to select in.</param>
    /// <param name="initialSelection">
    ///     The key that is selected first, or no value. A key that the collection does not
    ///     have counts as no value.
    /// </param>
    /// <param name="chooseSelection">
    ///     Gives the key to select where the selection would be empty. It runs only for a
    ///     collection that has an item, in the transaction of the change. Its argument has the
    ///     keys in the order of <paramref name="collection" />, before and after the change.
    ///     It must give one of the new keys, or the transaction throws.
    /// </param>
    /// <returns>The selection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" /> or <paramref name="chooseSelection" /> is
    ///     null.
    /// </exception>
    /// <remarks>
    ///     An item that leaves <paramref name="collection" /> is no longer selected. Thus, in
    ///     a filtered view, an item that the filter hides loses the selection.
    /// </remarks>
    public static SingleSelection<TKey> CreateSingleSelection<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        Maybe<TKey> initialSelection,
        Func<SelectionFallback<TKey>, TKey> chooseSelection)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: chooseSelection, paramName: nameof(chooseSelection));

        return SingleSelection.Create(
            itemsCell: KeysOf(collection),
            initialSelection: initialSelection,
            chooseSelection: chooseSelection);
    }

    /// <summary>
    ///     Makes a selection of one item of a collection, by its key.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="collection">The collection or view to select in.</param>
    /// <param name="initialSelection">
    ///     The key that is selected first, or no value. A key that the collection does not
    ///     have counts as no value.
    /// </param>
    /// <param name="selectionsStream">
    ///     The selections that the graph asks for. A selection that a view asks for in the
    ///     same transaction wins.
    /// </param>
    /// <returns>The selection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" /> or <paramref name="selectionsStream" /> is
    ///     null.
    /// </exception>
    /// <remarks>
    ///     An item that leaves <paramref name="collection" /> is no longer selected. Thus, in
    ///     a filtered view, an item that the filter hides loses the selection.
    /// </remarks>
    public static SingleSelection<TKey> CreateSingleSelection<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        Maybe<TKey> initialSelection,
        Stream<Maybe<TKey>> selectionsStream)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: selectionsStream, paramName: nameof(selectionsStream));

        return SingleSelection.Create(
            itemsCell: KeysOf(collection),
            initialSelection: initialSelection,
            selectionsStream: selectionsStream);
    }

    /// <summary>
    ///     Makes a selection of one item of a collection, by its key,
    ///     that is not empty while the collection has an item.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="collection">The collection or view to select in.</param>
    /// <param name="initialSelection">
    ///     The key that is selected first, or no value. A key that the collection does not
    ///     have counts as no value.
    /// </param>
    /// <param name="selectionsStream">
    ///     The selections that the graph asks for. A selection that a view asks for in the
    ///     same transaction wins.
    /// </param>
    /// <param name="chooseSelection">
    ///     Gives the key to select where the selection would be empty. It runs only for a
    ///     collection that has an item, in the transaction of the change. Its argument has the
    ///     keys in the order of <paramref name="collection" />, before and after the change.
    ///     It must give one of the new keys, or the transaction throws.
    /// </param>
    /// <returns>The selection.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" />, <paramref name="selectionsStream" />, or
    ///     <paramref name="chooseSelection" /> is null.
    /// </exception>
    /// <remarks>
    ///     An item that leaves <paramref name="collection" /> is no longer selected. Thus, in
    ///     a filtered view, an item that the filter hides loses the selection.
    /// </remarks>
    public static SingleSelection<TKey> CreateSingleSelection<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        Maybe<TKey> initialSelection,
        Stream<Maybe<TKey>> selectionsStream,
        Func<SelectionFallback<TKey>, TKey> chooseSelection)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: selectionsStream, paramName: nameof(selectionsStream));
        ThrowHelper.ThrowIfNull(argument: chooseSelection, paramName: nameof(chooseSelection));

        return SingleSelection.Create(
            itemsCell: KeysOf(collection),
            initialSelection: initialSelection,
            selectionsStream: selectionsStream,
            chooseSelection: chooseSelection);
    }

    /// <summary>
    ///     Makes a selection of several items of a collection, by their keys, such as the
    ///     selected rows of a grid.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="collection">The collection or view to select in.</param>
    /// <param name="initialSelection">
    ///     The keys that are selected first. A key that the collection does not have is
    ///     left out.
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
    ///     <para>
    ///         An item that leaves <paramref name="collection" /> leaves the selection.
    ///         Thus, the collection that you select in tells what a filter does. In the source
    ///         of the filter, an item that the filter hides stays selected. In the filtered
    ///         view, it does not.
    ///     </para>
    ///     <para>
    ///         An item that one transaction removes and adds again with the same key stays
    ///         selected.
    ///     </para>
    /// </remarks>
    public static MultipleSelection<TKey> CreateMultipleSelection<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        IEnumerable<TKey> initialSelection,
        params Stream<SelectionEdit<TKey>>[] selectionsStreams)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: initialSelection, paramName: nameof(initialSelection));
        ThrowHelper.ThrowIfNull(argument: selectionsStreams, paramName: nameof(selectionsStreams));

        return CollectionViewUtility.CreateMultipleSelectionImpl(
            collection: collection,
            initialSelection: initialSelection,
            selectionsStreams: selectionsStreams);
    }

    /// <summary>
    ///     The selected items, as a view in the order of the collection.
    /// </summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="collection">
    ///     The collection or view of the items. It can be a different one from the
    ///     collection of the selection, such as a filtered view of it. The view then has
    ///     only the items that the two have.
    /// </param>
    /// <param name="selection">The selection.</param>
    /// <returns>The view.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="collection" /> or <paramref name="selection" /> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    ///     The collection and the selection compare their keys with different equality
    ///     comparers.
    /// </exception>
    public static ReactiveCollection<TKey, TIdentity, TState> Selected<TKey, TIdentity, TState>(
        this ReactiveCollection<TKey, TIdentity, TState> collection,
        MultipleSelection<TKey> selection)
        where TKey : notnull
        where TIdentity : notnull
    {
        ThrowHelper.ThrowIfNull(argument: collection, paramName: nameof(collection));
        ThrowHelper.ThrowIfNull(argument: selection, paramName: nameof(selection));

        return CollectionViewUtility.SelectedImpl(upstream: collection, selection: selection);
    }

    // The keys of a collection find a key with no search. The selection asks them because it gets no comparer.
    private static Cell<IReadOnlyList<TKey>> KeysOf<TKey, TIdentity, TState>(
        ReactiveCollection<TKey, TIdentity, TState> collection)
        where TKey : notnull
        where TIdentity : notnull =>
        collection.KeysCell.Map(static IReadOnlyList<TKey> (keys) => keys);
}
