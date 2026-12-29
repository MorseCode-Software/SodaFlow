using System.Collections.Generic;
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
public abstract class MultipleSelection<T>
    where T : notnull
{
    // Each implementation is in this library, and the one for a collection is in a different package. NuGet can put a
    // later minor of this package under it. Thus, a member that this class gets after its first release must have a
    // body. The type of the other package does not load with an abstract member that it does not implement.
    internal MultipleSelection()
    {
    }

    /// <summary>The selected values.</summary>
    public abstract Cell<SelectedValues<T>> SelectedCell { get; }

    /// <summary>
    ///     The changes of the selection. Each one is in the transaction of the value of
    ///     <see cref="SelectedCell" /> that it gives.
    /// </summary>
    internal abstract Stream<SelectionChange<T>> ChangesStream { get; }

    /// <summary>The comparer that finds a value in the selection.</summary>
    internal abstract IEqualityComparer<T> EqualityComparer { get; }

    /// <summary>
    ///     A cell that is true while one value is selected. It sends a value only when
    ///     that changes.
    /// </summary>
    /// <param name="value">
    ///     The value. The list or the collection does not have to have it.
    /// </param>
    /// <returns>The cell.</returns>
    public abstract Cell<bool> IsSelectedCell(T value);

    /// <summary>
    ///     Sends a request of the user. In a transaction with more requests, it applies
    ///     after those of the graph. Only the bindable packages use this. An application
    ///     gives its requests to the construction.
    /// </summary>
    internal abstract void Select(SelectionEdit<T> edit);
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
