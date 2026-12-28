using System;
using System.Collections.Generic;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>The kind of one <see cref="ListOperation{T}" />.</summary>
[PublicAPI]
public enum ListOperationKind
{
    /// <summary>An item entered the list at <see cref="ListOperation{T}.Index" />.</summary>
    Insert,

    /// <summary>An item left the list from <see cref="ListOperation{T}.Index" />.</summary>
    Remove,

    /// <summary>
    ///     An item moved from <see cref="ListOperation{T}.OldIndex" /> to
    ///     <see cref="ListOperation{T}.Index" />.
    /// </summary>
    Move,

    /// <summary>
    ///     A different item took the position <see cref="ListOperation{T}.Index" />.
    /// </summary>
    Replace
}

// This is a struct. Thus, a change with one operation allocates one small array,
// and no object for each operation.
/// <summary>One change of a list at one position.</summary>
/// <remarks>
///     The index is correct for a consumer that applies the operations of one
///     <see cref="ListChange{T}" /> in sequence, each to the list that the one
///     before it left. This is the contract of <c>INotifyCollectionChanged</c>.
/// </remarks>
/// <typeparam name="T">The type of the items.</typeparam>
[PublicAPI]
public readonly struct ListOperation<T>
{
    private ListOperation(ListOperationKind kind, int index, int oldIndex, T item, T oldItem)
    {
        this.Kind = kind;
        this.Index = index;
        this.OldIndex = oldIndex;
        this.Item = item;
        this.OldItem = oldItem;
    }

    /// <summary>What this operation does.</summary>
    public ListOperationKind Kind { get; }

    /// <summary>
    ///     The position of <see cref="Item" />: where it entered, where it left,
    ///     where it moved to, or where it replaced <see cref="OldItem" />.
    /// </summary>
    public int Index { get; }

    /// <summary>
    ///     For a move, the position the item left. For each other kind,
    ///     <see cref="Index" />.
    /// </summary>
    public int OldIndex { get; }

    /// <summary>The item that entered, left, moved, or took the position.</summary>
    public T Item { get; }

    /// <summary>
    ///     For a replacement, the item that left the position. For each other kind,
    ///     the default.
    /// </summary>
    public T OldItem { get; }

    internal static ListOperation<T> Insert(int index, T item) =>
        new(kind: ListOperationKind.Insert, index: index, oldIndex: index, item: item, oldItem: default!);

    internal static ListOperation<T> Remove(int index, T item) =>
        new(kind: ListOperationKind.Remove, index: index, oldIndex: index, item: item, oldItem: default!);

    internal static ListOperation<T> Move(int oldIndex, int index, T item) =>
        new(kind: ListOperationKind.Move, index: index, oldIndex: oldIndex, item: item, oldItem: default!);

    internal static ListOperation<T> Replace(int index, T oldItem, T item) =>
        new(kind: ListOperationKind.Replace, index: index, oldIndex: index, item: item, oldItem: oldItem);
}

/// <summary>
///     The changes of a list in one transaction, as operations at positions, or as
///     a reset.
/// </summary>
/// <typeparam name="T">The type of the items.</typeparam>
[PublicAPI]
public sealed class ListChange<T>
{
    private ListChange(bool isReset, IReadOnlyList<ListOperation<T>> operations, IReadOnlyList<T> resetItems, int count)
    {
        this.IsReset = isReset;
        this.Operations = operations;
        this.ResetItems = resetItems;
        this.Count = count;
    }

    /// <summary>
    ///     The list has new content, in <see cref="ResetItems" />, and
    ///     <see cref="Operations" /> is empty.
    /// </summary>
    public bool IsReset { get; }

    /// <summary>
    ///     The operations to apply, in sequence, to the list from before. Empty on a
    ///     reset.
    /// </summary>
    public IReadOnlyList<ListOperation<T>> Operations { get; }

    /// <summary>
    ///     On a reset, the whole content after the change. Empty on each other
    ///     change.
    /// </summary>
    public IReadOnlyList<T> ResetItems { get; }

    /// <summary>The number of items after the change.</summary>
    public int Count { get; }

    /// <summary>
    ///     Applies this change to a list that holds the content from before it: the
    ///     operations in sequence, or a clear and an add of each item on a reset.
    /// </summary>
    /// <param name="list">The list to change.</param>
    /// <exception cref="ArgumentNullException"><paramref name="list" /> is null.</exception>
    public void ApplyTo(IList<T> list)
    {
        ThrowHelper.ThrowIfNull(argument: list, paramName: nameof(list));

        if (this.IsReset)
        {
            list.Clear();

            // A for loop makes no enumerator. ResetItems has an interface type, and a foreach on one boxes
            // an enumerator.
            // ReSharper disable once ForCanBeConvertedToForeach
            for (int index = 0; index < this.ResetItems.Count; index++)
            {
                list.Add(this.ResetItems[index]);
            }

            return;
        }

        // ReSharper disable once ForCanBeConvertedToForeach
        for (int index = 0; index < this.Operations.Count; index++)
        {
            ListOperation<T> operation = this.Operations[index];

            switch (operation.Kind)
            {
                case ListOperationKind.Insert:
                    list.Insert(index: operation.Index, item: operation.Item);
                    break;
                case ListOperationKind.Remove:
                    list.RemoveAt(operation.Index);
                    break;
                case ListOperationKind.Move:
                    list.RemoveAt(operation.OldIndex);
                    list.Insert(index: operation.Index, item: operation.Item);
                    break;
                case ListOperationKind.Replace:
                    list[operation.Index] = operation.Item;
                    break;
                default:
                    throw new InvalidOperationException("A list operation has a kind that this code does not know.");
            }
        }
    }

    /// <summary>A change by operations, which the caller applied to its own list.</summary>
    /// <param name="operations">The operations, in sequence. The caller does not change them after this call.</param>
    /// <param name="count">The number of items after the operations.</param>
    internal static ListChange<T> FromOperations(IReadOnlyList<ListOperation<T>> operations, int count) =>
        new(isReset: false, operations: operations, resetItems: [], count: count);

    /// <summary>A reset to new content.</summary>
    /// <param name="resetItems">The content. The caller does not change it after this call.</param>
    internal static ListChange<T> Reset(IReadOnlyList<T> resetItems) =>
        new(isReset: true, operations: [], resetItems: resetItems, count: resetItems.Count);
}
