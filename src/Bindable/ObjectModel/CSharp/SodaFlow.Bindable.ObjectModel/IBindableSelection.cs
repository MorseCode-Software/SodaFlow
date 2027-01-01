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
///         The pair shows an <see cref="SingleSelection{T}" />. Its selection is always an
///         item of the list, or no selection. Each choice of the user goes to it as a
///         request. Read the selection in the graph from
///         <see cref="SingleSelection{T}.SelectedCell" />.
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
