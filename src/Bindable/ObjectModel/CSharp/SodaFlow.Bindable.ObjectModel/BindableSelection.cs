using System.Collections.Generic;
using SodaFlow.Functional;

namespace SodaFlow.Bindable.ObjectModel;

/// <summary>
///     The C# form of the bindable pair of a list and its selection. The core package
///     builds the pair over an <see cref="SingleSelection{T}" />, and this type shows it
///     with <see cref="Maybe{T}" />.
/// </summary>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class BindableSelection<T> : IBindableSelection<T>
{
    private readonly ISelectionCore<T, Maybe<T>> core;

    internal BindableSelection(
        SingleSelection<T> selection,
        IBindingScheduler scheduler,
        System.Action<BindableWriteFailure>? handleWriteFailure) =>
        this.core = selection.ToSelectionImpl(
            scheduler: scheduler,
            handleWriteFailure: handleWriteFailure);

    /// <inheritdoc />
    public IOneWayBindableValue<IReadOnlyList<T>> Items => this.core.Items;

    /// <inheritdoc />
    public ITwoWayBindableValue<object?> Selected => this.core.Selected;

    /// <inheritdoc />
    public ITwoWayBindableValue<Maybe<T>> SelectedMaybe => this.core.SelectedOption;

    /// <inheritdoc />
    public void Dispose() => this.core.Dispose();
}
