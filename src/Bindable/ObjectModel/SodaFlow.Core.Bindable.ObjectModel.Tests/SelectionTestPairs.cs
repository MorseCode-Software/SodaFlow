using System;
using System.Collections.Generic;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Builds a pair for the tests of the core package. A null string is no
///     selection, as the option types of the language packages give it.
/// </summary>
internal static class SelectionTestPairs
{
    internal static readonly SelectionOptionKind<string, string?> NullKind = new(
        none: null,
        some: static value => value,
        read: static value => (value != null, value ?? string.Empty));

    internal static ISelectionCore<string, string?> Pair(
        this Cell<IReadOnlyList<string>> itemsCell,
        CellSink<string?> sink,
        IBindingScheduler scheduler,
        IEqualityComparer<string>? comparer = null,
        Func<IReadOnlyList<string>, IReadOnlyList<string>, string?, int, string>? chooseSelection = null) =>
        itemsCell.ToSelectionImpl(
            selectedCell: sink,
            write: sink.Send,
            kind: NullKind,
            scheduler: scheduler,
            comparer: comparer,
            chooseSelection: chooseSelection);
}
