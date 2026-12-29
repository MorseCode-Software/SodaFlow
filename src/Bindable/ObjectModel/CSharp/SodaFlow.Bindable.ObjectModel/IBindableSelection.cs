using System.Collections.Generic;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow.Bindable.ObjectModel;

/// <summary>
///     A list and its selection, as one pair. Bind <see cref="Items" /> to the list
///     of a selector control, and <see cref="Selected" /> to its selected item.
/// </summary>
/// <remarks>
///     <para>
///         The graph never holds a selection that the list does not hold. Where a
///         new list does not hold the selection, the cell of
///         <see cref="SelectedMaybe" /> has no selection in that transaction. The pair
///         then sends the correction to the sink of the selection, in a transaction
///         right after it, before another thread can come between. A listener of the
///         sink sees the two updates. Read the valid selection from the cell of
///         <see cref="SelectedMaybe" />.
///     </para>
///     <para>
///         The control's list must be <see cref="Items" /> itself. Put a filter, a
///         sort, or a projection in the graph, in the cell of the list, and not in a
///         converter or a collection view.
///     </para>
///     <para>
///         Dispose the pair. A dispose of one of its values also disposes the pair.
///     </para>
/// </remarks>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public interface IBindableSelection<T> : IBindable
{
    /// <summary>The list, for the items of the control.</summary>
    IOneWayBindableValue<IReadOnlyList<T>> Items { get; }

    /// <summary>
    ///     The selection, for the selected item of the control: null, or an item. A
    ///     write of an object that is not a <typeparamref name="T" /> is no selection.
    /// </summary>
    ITwoWayBindableValue<object?> Selected { get; }

    /// <summary>
    ///     The same selection as a <see cref="Maybe{T}" />, for a control that takes
    ///     one, or through a converter. Its cell is the valid selection of the graph.
    /// </summary>
    ITwoWayBindableValue<Maybe<T>> SelectedMaybe { get; }
}
