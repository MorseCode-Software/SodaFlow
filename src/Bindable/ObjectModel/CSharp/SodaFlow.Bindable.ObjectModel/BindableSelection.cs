using System;
using System.Collections.Generic;
using SodaFlow.Functional;

namespace SodaFlow.Bindable.ObjectModel;

/// <summary>
///     The C# form of the pair of a list and its selection. The core package builds
///     the pair, and this type shows it with <see cref="Maybe{T}" />.
/// </summary>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class BindableSelection<T> : IBindableSelection<T>
{
    /// <summary>How a <see cref="Maybe{T}" /> shows a selection to the core package.</summary>
    // ReSharper disable once StaticMemberInGenericType - Each T gets one instance. It is read-only, thus that is safe.
    private static readonly SelectionOptionKind<T, Maybe<T>> MaybeKind = new(
        none: Maybe<T>.None,
        some: Maybe<T>.Some,
        // ReSharper disable once NullableWarningSuppressionIsUsed - The kind never reads the value of a None.
        read: static maybe => maybe.Match(onSome: static value => (true, value), onNone: static () => (false, default(T)!)));

    private readonly ISelectionCore<T, Maybe<T>> core;

    private BindableSelection(ISelectionCore<T, Maybe<T>> core) => this.core = core;

    /// <inheritdoc />
    public IOneWayBindableValue<IReadOnlyList<T>> Items => this.core.Items;

    /// <inheritdoc />
    public ITwoWayBindableValue<object?> Selected => this.core.Selected;

    /// <inheritdoc />
    public ITwoWayBindableValue<Maybe<T>> SelectedMaybe => this.core.SelectedOption;

    /// <inheritdoc />
    public void Dispose() => this.core.Dispose();

    internal static BindableSelection<T> Create(
        Cell<IReadOnlyList<T>> itemsCell,
        Cell<Maybe<T>> selectedCell,
        Action<Maybe<T>> write,
        IBindingScheduler scheduler,
        IEqualityComparer<T>? comparer,
        Action<BindableWriteFailure>? handleWriteFailure,
        Func<SelectionFallback<T>, T>? chooseSelection) =>
        new(
            itemsCell.ToSelectionImpl(
                selectedCell: selectedCell,
                write: write,
                kind: MaybeKind,
                scheduler: scheduler,
                comparer: comparer,
                handleWriteFailure: handleWriteFailure,
                chooseSelection: chooseSelection == null
                    ? null
                    : (items, previousItems, lostSelection, lostIndex) => chooseSelection(
                        new SelectionFallback<T>(
                            items: items,
                            previousItems: previousItems,
                            lostSelection: lostSelection,
                            lostIndex: lostIndex))));
}
