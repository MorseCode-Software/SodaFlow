using System.Collections.Generic;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow;

/// <summary>
///     What the callback of a selection that cannot be empty gets, to choose an item.
///     The selection calls it only for a list that is not empty, where the selection is
///     not valid.
/// </summary>
/// <typeparam name="T">The type of an item.</typeparam>
[PublicAPI]
public readonly struct SelectionFallback<T>
{
    internal SelectionFallback(IReadOnlyList<T> items, IReadOnlyList<T> previousItems, Maybe<T> lostSelection, int lostIndex)
    {
        this.Items = items;
        this.PreviousItems = previousItems;
        this.LostSelection = lostSelection;
        this.LostIndex = lostIndex;
    }

    /// <summary>The new list. It is never empty. The callback must give one of its items.</summary>
    public IReadOnlyList<T> Items { get; }

    /// <summary>The list before the transaction of the change.</summary>
    public IReadOnlyList<T> PreviousItems { get; }

    /// <summary>The selection that the list does not hold. None where the selection was cleared.</summary>
    public Maybe<T> LostSelection { get; }

    /// <summary>
    ///     The index of <see cref="LostSelection" /> in <see cref="PreviousItems" />, or
    ///     -1. A callback that selects the neighbor of the row that left keeps the index
    ///     in the list: <c>Items[Math.Max(0, Math.Min(LostIndex, Items.Count - 1))]</c>.
    /// </summary>
    public int LostIndex { get; }
}
