using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Tests the construction and the disposal of a pair of a list and its
///     selection. Each test runs with <see cref="BindingScheduler.Immediate" />.
/// </summary>
public sealed class BindableSelectionTests
{
    private static IBindableSelection<string> Pair(
        Cell<IReadOnlyList<string>> itemsCell,
        GraphSelection graph) =>
        itemsCell.Pair(graph: graph, scheduler: BindingScheduler.Immediate);

    [Test]
    public async Task ThePairShowsTheListAndTheSelectionOfTheGraph()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        GraphSelection graph = new("b");

        using IBindableSelection<string> pair = Pair(itemsCell: itemsCellSink, graph: graph);

        string?[] first = ["a", "b"];

        await Assert.That(pair.Items.Value).IsEquivalentTo(expected: first, ordering: CollectionOrdering.Matching);
        await Assert.That(pair.Selected.Value).IsEqualTo("b");

        itemsCellSink.Send(["c", "d"]);
        graph.Send("d");

        string?[] second = ["c", "d"];

        await Assert.That(pair.Items.Value).IsEquivalentTo(expected: second, ordering: CollectionOrdering.Matching);
        await Assert.That(pair.Selected.Value).IsEqualTo("d");
    }

    [Test]
    public async Task AWriteOutsideBothRaisesGoesToTheGraph()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        GraphSelection graph = new("a");

        using IBindableSelection<string> pair = Pair(itemsCell: itemsCellSink, graph: graph);

        pair.Selected.Value = "b";

        await Assert.That(graph.Sample()).IsEqualTo("b");
        await Assert.That(pair.Selected.Value).IsEqualTo("b");
    }

    [Test]
    public async Task ACodeClearOutsideTheWindowGoesToTheGraph()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        GraphSelection graph = new("a");

        using IBindableSelection<string> pair = Pair(itemsCell: itemsCellSink, graph: graph);

        pair.Selected.Value = null;

        await Assert.That(graph.Sample()).IsNull();
        await Assert.That(pair.Selected.Value).IsNull();
    }

    // More than one pair can show one selection, for more than one view. A write of either pair goes
    // to the selection, and the other pair shows it.
    [Test]
    public async Task TwoPairsOfOneSelectionShowOneSelection()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        GraphSelection graph = new("a");

        using IBindableSelection<string> first = Pair(itemsCell: itemsCellSink, graph: graph);
        IBindableSelection<string> second = new BindableFactory(BindingScheduler.Immediate).CreateSelection(graph.Selection);

        int secondRaises = 0;
        second.Selected.PropertyChanged += (_, _) => secondRaises++;

        first.Selected.Value = "b";

        await Assert.That(graph.Sample()).IsEqualTo("b");
        await Assert.That(second.Selected.Value).IsEqualTo("b");
        await Assert.That(secondRaises).IsEqualTo(1);

        second.Dispose();
        first.Selected.Value = "a";

        await Assert.That(graph.Sample()).IsEqualTo("a");
        await Assert.That(first.Selected.Value).IsEqualTo("a");
    }

    [Test]
    public async Task TwoListsCompareByReference()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        GraphSelection graph = new("a");

        using IBindableSelection<string> pair = Pair(itemsCell: itemsCellSink, graph: graph);

        IReadOnlyList<string> before = pair.Items.Value;
        int raises = 0;
        pair.Items.PropertyChanged += (_, _) => raises++;

        IReadOnlyList<string> equalList = ["a", "b"];
        itemsCellSink.Send(equalList);

        await Assert.That(raises).IsEqualTo(1);
        await Assert.That(pair.Items.Value).IsSameReferenceAs(equalList);
        await Assert.That(pair.Items.Value).IsNotSameReferenceAs(before);
    }

    [Test]
    public async Task TheComparerOfThePairComparesTheSelection()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        GraphSelection graph = new("a");

        using IBindableSelection<string> pair = itemsCellSink.Pair(
            graph: graph,
            scheduler: BindingScheduler.Immediate,
            comparer: StringComparer.OrdinalIgnoreCase);

        object? before = pair.Selected.Value;
        int raises = 0;
        pair.Selected.PropertyChanged += (_, _) => raises++;

        graph.Send("A");

        await Assert.That(raises).IsEqualTo(0);
        await Assert.That(pair.Selected.Value).IsEqualTo(before);
    }

    [Test]
    public async Task DisposeOfThePairDisposesItsTwoValues()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        GraphSelection graph = new("a");
        IBindableSelection<string> pair = Pair(itemsCell: itemsCellSink, graph: graph);

        pair.Dispose();

        await Assert.That(() => pair.Selected.Value = "b").ThrowsExactly<ObjectDisposedException>();
        await Assert.That(graph.Sample()).IsEqualTo("a");
    }

    [Test]
    public async Task DisposeOfThePairStopsItsListenerOfTheItemsCell()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        GraphSelection graph = new("a");
        IBindableSelection<string> pair = Pair(itemsCell: itemsCellSink, graph: graph);
        IReadOnlyList<string> before = pair.Items.Value;
        int raises = 0;
        pair.Items.PropertyChanged += (_, _) => raises++;
        pair.Selected.PropertyChanged += (_, _) => raises++;

        pair.Dispose();
        itemsCellSink.Send(["c"]);
        graph.Send("c");

        await Assert.That(raises).IsEqualTo(0);
        await Assert.That(pair.Items.Value).IsSameReferenceAs(before);
    }

    [Test]
    public async Task ASecondDisposeOfThePairDoesNothing()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a"]);
        GraphSelection graph = new("a");
        IBindableSelection<string> pair = Pair(itemsCell: itemsCellSink, graph: graph);

        pair.Dispose();

        await Assert.That(pair.Dispose).ThrowsNothing();
    }

    [Test]
    public async Task TwoPairsOnOneSchedulerAreIndependent()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        GraphSelection firstGraph = new("a");
        GraphSelection secondGraph = new("a");

        using IBindableSelection<string> first = Pair(itemsCell: itemsCellSink, graph: firstGraph);
        using IBindableSelection<string> second = Pair(itemsCell: itemsCellSink, graph: secondGraph);

        first.Selected.Value = "b";

        await Assert.That(firstGraph.Sample()).IsEqualTo("b");
        await Assert.That(secondGraph.Sample()).IsEqualTo("a");
        await Assert.That(second.Selected.Value).IsEqualTo("a");
    }
}
