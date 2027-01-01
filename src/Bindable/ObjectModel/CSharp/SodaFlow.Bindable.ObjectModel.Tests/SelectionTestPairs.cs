using System;
using System.Collections.Generic;
using SodaFlow.Functional;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     The selection of the graph in the tests of the pair. The graph asks for a
///     selection with <see cref="Send" />, and <see cref="Sample" /> reads the valid
///     selection. A null string is no selection.
/// </summary>
internal sealed class GraphSelection(string? initialSelection)
{
    private SingleSelection<string>? selection;

    internal string? InitialSelection { get; } = initialSelection;

    /// <summary>The requests of the graph.</summary>
    internal StreamSink<Maybe<string>> RequestsStreamSink { get; } = Stream.CreateSink<Maybe<string>>();

    internal SingleSelection<string> Selection =>
        this.selection ?? throw new InvalidOperationException("The test makes the pair before it reads the selection.");

    internal static Maybe<string> ToMaybe(string? value) => value == null ? Maybe<string>.None : Maybe.Some(value);

    internal static string? FromMaybe(Maybe<string> value) => value.Match<string?>(onSome: static v => v, onNone: static () => null);

    internal void Send(string? value) => this.RequestsStreamSink.Send(ToMaybe(value));

    internal string? Sample() => FromMaybe(this.Selection.SelectedCell.Sample());

    internal Stream<string?> Updates() => this.Selection.SelectedCell.Updates().Map(FromMaybe);

    internal void Attach(SingleSelection<string> made) => this.selection = made;
}

/// <summary>Builds a pair for the tests, with the public members only.</summary>
internal static class SelectionTestPairs
{
    internal static IBindableSelection<string> Pair(
        this Cell<IReadOnlyList<string>> itemsCell,
        GraphSelection graph,
        IBindingScheduler scheduler,
        IEqualityComparer<string>? comparer = null,
        Func<IReadOnlyList<string>, IReadOnlyList<string>, string?, int, string>? chooseSelection = null)
    {
        Maybe<string> initial = GraphSelection.ToMaybe(graph.InitialSelection);
        IEqualityComparer<string> itemComparer = comparer ?? EqualityComparer<string>.Default;

        SingleSelection<string> selection = chooseSelection == null
            ? SingleSelection.Create(
                itemsCell: itemsCell,
                initialSelection: initial,
                selectionsStream: graph.RequestsStreamSink,
                comparer: itemComparer)
            : SingleSelection.Create(
                itemsCell: itemsCell,
                initialSelection: initial,
                selectionsStream: graph.RequestsStreamSink,
                chooseSelection: fallback => chooseSelection(
                    arg1: fallback.Items,
                    arg2: fallback.PreviousItems,
                    arg3: GraphSelection.FromMaybe(fallback.LostSelection),
                    arg4: fallback.LostIndex),
                comparer: itemComparer);

        graph.Attach(selection);

        return new BindableFactory(scheduler).CreateSelection(selection);
    }
}
