using System;
using System.Collections.Generic;
using System.Linq;

namespace SodaFlow;

/// <summary>Makes a selection of several items of a list, for the two language packages.</summary>
internal static class ListSelection
{
    internal static MultipleSelection<T> CreateMultipleSelectionImpl<T>(
        this Cell<IReadOnlyList<T>> itemsCell,
        IEnumerable<T> initialSelection,
        IEqualityComparer<T> comparer,
        IEnumerable<Stream<SelectionEdit<T>>> selectionsStreams)
        where T : notnull =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                MultipleSelection<T>.CreateImpl(
                    transaction: transaction,
                    source: new ListSelectionSource<T>(itemsCell: state.ItemsCell, comparer: state.Comparer),
                    equalityComparer: state.Comparer,
                    initialSelection: state.InitialSelection,
                    selectionsStreams: state.SelectionsStreams),
            state: (
                ItemsCell: itemsCell,
                Comparer: comparer,
                // A copy, as each request keeps one. The first read of the selection comes after the call.
                InitialSelection: initialSelection.ToArray(),
                SelectionsStreams: selectionsStreams));
}

/// <summary>The selected items of a list.</summary>
/// <typeparam name="T">The type of an item.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The summary says what this set holds, which the base does not.
file sealed class SelectedItems<T>(in Dictionary<T, T> items) : SelectedValues<T>
    where T : notnull
{
    public override int Count => this.Items.Count;

    /// <summary>
    ///     Each item, as the object of the list, with itself as its value. A set finds an
    ///     equal object, and not each target of this package lets it give that object.
    ///     Nothing changes this after the construction.
    /// </summary>
    internal Dictionary<T, T> Items { get; } = items;

    public override bool Contains(T value) => this.Items.ContainsKey(value);

    public override IEnumerator<T> GetEnumerator() => this.Items.Keys.GetEnumerator();
}

/// <summary>A selection of several items of a list.</summary>
/// <typeparam name="T">The type of an item.</typeparam>
/// <remarks>
///     <para>
///         A new list gives each item again, and nothing tells which items left. Thus, a
///         new list costs one walk of it, and an item that a request adds costs a second
///         one. A walk stops when it found each item that it looks for. With no selected
///         item, a new list costs no walk.
///     </para>
///     <para>
///         The selection has the objects of the list, as a selection of one item has.
///         Equal items of a list are one item here.
///     </para>
/// </remarks>
// ReSharper disable once InheritdocConsiderUsage - The summary says what the source is, which the base does not.
file sealed class ListSelectionSource<T>(in Cell<IReadOnlyList<T>> itemsCell, in IEqualityComparer<T> comparer)
    : SelectionSource<T, IReadOnlyList<T>, IReadOnlyList<T>>
    where T : notnull
{
    private readonly IEqualityComparer<T> comparer = comparer;

    internal override Stream<IReadOnlyList<T>> ChangesStream { get; } = itemsCell.UpdatesImpl;

    internal override Cell<IReadOnlyList<T>> ContentCell { get; } = itemsCell;

    /// <inheritdoc />
    internal override SelectedValues<T> First(IReadOnlyList<T> content, IEnumerable<T> initialSelection) =>
        new SelectedItems<T>(
            this.ItemsOf(
                list: content,
                // ReSharper disable once UseCollectionExpression - The constructor makes the set with room for each item of a collection, and a spread makes it grow.
                wanted: new HashSet<T>(collection: initialSelection, comparer: this.comparer)));

    /// <inheritdoc />
    internal override MaybeInternal<SelectionChange<T>> Next(
        SelectedValues<T> before,
        IReadOnlyList<T> contentBefore,
        MaybeInternal<IReadOnlyList<T>> change,
        SelectionEdit<T>? edit)
    {
        Dictionary<T, T> itemsBefore = ((SelectedItems<T>)before).Items;
        bool hasNewList = change.TryGetValue(out IReadOnlyList<T> newList);

        if (edit is null && itemsBefore.Count == 0)
        {
            return MaybeInternal<SelectionChange<T>>.None;
        }

        IReadOnlyList<T> list = hasNewList ? newList : contentBefore;
        HashSet<T> wanted = this.Apply(list: list, itemsBefore: itemsBefore, edit: edit);

        // The items from before are in the list from before. Thus, without a new list, only the others need a walk.
        Dictionary<T, T> items =
            hasNewList
                ? this.ItemsOf(list: list, wanted: wanted)
                : this.ItemsOf(
                    list: list,
                    wanted: [with(comparer: this.comparer), .. wanted.Where(item => !itemsBefore.ContainsKey(item))]);

        if (!hasNewList)
        {
            foreach (KeyValuePair<T, T> pair in itemsBefore.Where(pair => wanted.Contains(pair.Key)))
            {
                items.Add(key: pair.Key, value: pair.Value);
            }
        }

        List<T> changedItems =
        [
            .. itemsBefore.Keys.Where(item => !items.ContainsKey(item)),
            .. items.Keys.Where(item => !itemsBefore.ContainsKey(item))
        ];

        return changedItems.Count == 0 && items.All(pair => IsSame(first: itemsBefore[pair.Key], second: pair.Value))
            ? MaybeInternal<SelectionChange<T>>.None
            : MaybeInternal.Some(
                new SelectionChange<T>(
                    before: before,
                    after: new SelectedItems<T>(items),
                    changedValues: changedItems));
    }

    // The comparer of the caller can find two different values equal. A new object of the list, and a struct with a
    // different field, are then a new value of the selection.
    private static bool IsSame(T first, T second) =>
        typeof(T).IsValueType
            ? EqualityComparer<T>.Default.Equals(x: first, y: second)
            : ReferenceEquals(objA: first, objB: second);

    /// <summary>
    ///     The items that the requests ask for. An item that the list does not have can be
    ///     here. A step only adds it, removes it, or toggles it. Thus, the walk after the
    ///     last step gives the same result as a walk after each one.
    /// </summary>
    private HashSet<T> Apply(IReadOnlyList<T> list, Dictionary<T, T> itemsBefore, SelectionEdit<T>? edit)
    {
        // ReSharper disable once UseCollectionExpression - The constructor makes the set with room for each item, and a spread makes it grow.
        HashSet<T> wanted = new(collection: itemsBefore.Keys, comparer: this.comparer);

        for (int index = 0; index < (edit?.StepCount ?? 0); index++)
        {
            // ReSharper disable once NullableWarningSuppressionIsUsed - The loop has no step with no request.
            SelectionEdit<T> step = edit!.Step(index);

            switch (step.Kind)
            {
                case SelectionStepKind.Select:
                    wanted.UnionWith(step.Values);

                    break;

                case SelectionStepKind.Deselect:
                    wanted.ExceptWith(step.Values);

                    break;

                case SelectionStepKind.Toggle:
                    // ReSharper disable once LoopCanBePartlyConvertedToQuery - Each toggle changes the set for the next one.
                    foreach (T value in step.Values)
                    {
                        if (!wanted.Remove(value))
                        {
                            wanted.Add(value);
                        }
                    }

                    break;

                case SelectionStepKind.Replace:
                    wanted.Clear();
                    wanted.UnionWith(step.Values);

                    break;

                case SelectionStepKind.SelectAll:
                    wanted.Clear();
                    wanted.UnionWith(list);

                    break;

                default:
                    throw new InvalidOperationException("Unhandled step of a selection edit: " + step.Kind);
            }
        }

        return wanted;
    }

    /// <summary>The first object of the list for each item that a set has.</summary>
    private Dictionary<T, T> ItemsOf(
        IReadOnlyList<T> list,
        // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the class, which each caller gives.
        HashSet<T> wanted)
    {
        Dictionary<T, T> items = new(this.comparer);

        for (int index = 0; index < list.Count && items.Count < wanted.Count; index++)
        {
            T item = list[index];

            // ReSharper disable once CanSimplifyDictionaryLookupWithTryAdd - netstandard2.0 and net472 have no TryAdd.
            if (wanted.Contains(item) && !items.ContainsKey(item))
            {
                items.Add(key: item, value: item);
            }
        }

        return items;
    }
}
