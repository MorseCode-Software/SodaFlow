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
    private static ISelectionCore<string, string?> Pair(
        Cell<IReadOnlyList<string>> itemsCell,
        CellSink<string?> selectedCellSink) =>
        itemsCell.Pair(sink: selectedCellSink, scheduler: BindingScheduler.Immediate);

    [Test]
    public async Task ThePairShowsTheListAndTheSelectionOfTheGraph()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using ISelectionCore<string, string?> pair = Pair(itemsCell: itemsCellSink, selectedCellSink: selectedCellSink);

        string?[] first = ["a", "b"];

        await Assert.That(pair.Items.Value).IsEquivalentTo(expected: first, ordering: CollectionOrdering.Matching);
        await Assert.That(pair.SelectedOption.Value).IsEqualTo("b");

        itemsCellSink.Send(["c", "d"]);
        selectedCellSink.Send("d");

        string?[] second = ["c", "d"];

        await Assert.That(pair.Items.Value).IsEquivalentTo(expected: second, ordering: CollectionOrdering.Matching);
        await Assert.That(pair.SelectedOption.Value).IsEqualTo("d");
    }

    [Test]
    public async Task AWriteOutsideBothRaisesGoesToTheGraph()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("a");

        using ISelectionCore<string, string?> pair = Pair(itemsCell: itemsCellSink, selectedCellSink: selectedCellSink);

        pair.SelectedOption.Value = "b";

        await Assert.That(selectedCellSink.Sample()).IsEqualTo("b");
        await Assert.That(pair.SelectedOption.Value).IsEqualTo("b");
    }

    [Test]
    public async Task ACodeClearOutsideTheWindowGoesToTheGraph()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("a");

        using ISelectionCore<string, string?> pair = Pair(itemsCell: itemsCellSink, selectedCellSink: selectedCellSink);

        pair.SelectedOption.Value = null;

        await Assert.That(selectedCellSink.Sample()).IsNull();
        await Assert.That(pair.SelectedOption.Value).IsNull();
    }

    [Test]
    public async Task ThePairWithAnEditsStreamSinkSendsTheWritesOfTheView()
    {
        Cell<IReadOnlyList<string>> itemsCell = Cell.Constant<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("a");
        StreamSink<string?> editsStreamSink = Stream.CreateSink<string?>();
        List<string?> written = [];

        using ISelectionCore<string, string?> pair = itemsCell.ToSelectionImpl(
            selectedCell: selectedCellSink,
            write: editsStreamSink.Send,
            kind: SelectionTestPairs.NullKind,
            scheduler: BindingScheduler.Immediate);

        using IListener listener = editsStreamSink.Listen(written.Add);

        pair.SelectedOption.Value = "b";

        // No code sends the edit to the cell. Thus, the pair shows the value of the cell.
        await Assert.That(pair.SelectedOption.Value).IsEqualTo("a");
        string?[] expected = ["b"];

        await Assert.That(written).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    // The comparer of the pair applies to the items. A new list object with the same items is a new
    // list, thus the list raises.
    [Test]
    public async Task TwoListsCompareByReference()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("a");

        using ISelectionCore<string, string?> pair = Pair(itemsCell: itemsCellSink, selectedCellSink: selectedCellSink);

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
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("a");

        using ISelectionCore<string, string?> pair = itemsCellSink.Pair(
            sink: selectedCellSink,
            scheduler: BindingScheduler.Immediate,
            comparer: StringComparer.OrdinalIgnoreCase);

        string? before = pair.SelectedOption.Value;
        int raises = 0;
        pair.SelectedOption.PropertyChanged += (_, _) => raises++;

        selectedCellSink.Send("A");

        await Assert.That(raises).IsEqualTo(0);
        await Assert.That(pair.SelectedOption.Value).IsEqualTo(before);
    }

    [Test]
    public async Task DisposeOfThePairDisposesItsTwoValues()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("a");
        ISelectionCore<string, string?> pair = Pair(itemsCell: itemsCellSink, selectedCellSink: selectedCellSink);

        pair.Dispose();

        await Assert.That(() => pair.SelectedOption.Value = "b").ThrowsExactly<ObjectDisposedException>();
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("a");
    }

    [Test]
    public async Task DisposeOfThePairStopsItsListenerOfTheItemsCell()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("a");
        ISelectionCore<string, string?> pair = Pair(itemsCell: itemsCellSink, selectedCellSink: selectedCellSink);
        IReadOnlyList<string> before = pair.Items.Value;
        int raises = 0;
        pair.Items.PropertyChanged += (_, _) => raises++;
        pair.SelectedOption.PropertyChanged += (_, _) => raises++;

        pair.Dispose();
        itemsCellSink.Send(["c"]);
        selectedCellSink.Send("c");

        await Assert.That(raises).IsEqualTo(0);
        await Assert.That(pair.Items.Value).IsSameReferenceAs(before);
    }

    [Test]
    public async Task ASecondDisposeOfThePairDoesNothing()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("a");
        ISelectionCore<string, string?> pair = Pair(itemsCell: itemsCellSink, selectedCellSink: selectedCellSink);

        pair.Dispose();

        await Assert.That(pair.Dispose).ThrowsNothing();
    }

    [Test]
    public async Task TwoPairsOnOneSchedulerAreIndependent()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        CellSink<string?> firstCellSink = Cell.CreateSink<string?>("a");
        CellSink<string?> secondCellSink = Cell.CreateSink<string?>("a");

        using ISelectionCore<string, string?> first = Pair(itemsCell: itemsCellSink, selectedCellSink: firstCellSink);
        using ISelectionCore<string, string?> second = Pair(itemsCell: itemsCellSink, selectedCellSink: secondCellSink);

        first.SelectedOption.Value = "b";

        await Assert.That(firstCellSink.Sample()).IsEqualTo("b");
        await Assert.That(secondCellSink.Sample()).IsEqualTo("a");
        await Assert.That(second.SelectedOption.Value).IsEqualTo("a");
    }

    [Test]
    public async Task EachFormOfThePairRejectsANullArgument()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a"]);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("a");
        StreamSink<string?> editsStreamSink = Stream.CreateSink<string?>();
        IBindingScheduler scheduler = BindingScheduler.Immediate;

        SelectionOptionKind<string, string?> kind = SelectionTestPairs.NullKind;

        // ReSharper disable NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(() => ((Cell<IReadOnlyList<string>>)null!).ToSelectionImpl(
                selectedCell: selectedCellSink,
                write: editsStreamSink.Send,
                kind: kind,
                scheduler: scheduler))
            .ThrowsExactly<ArgumentNullException>();

        await Assert.That(() => itemsCellSink.ToSelectionImpl(
                selectedCell: null!,
                write: editsStreamSink.Send,
                kind: kind,
                scheduler: scheduler))
            .ThrowsExactly<ArgumentNullException>();

        await Assert.That(() => itemsCellSink.ToSelectionImpl(
                selectedCell: selectedCellSink,
                write: null!,
                kind: kind,
                scheduler: scheduler))
            .ThrowsExactly<ArgumentNullException>();

        await Assert.That(() => itemsCellSink.ToSelectionImpl(
                selectedCell: selectedCellSink,
                write: editsStreamSink.Send,
                kind: null!,
                scheduler: scheduler))
            .ThrowsExactly<ArgumentNullException>();

        await Assert.That(() => itemsCellSink.ToSelectionImpl(
                selectedCell: selectedCellSink,
                write: editsStreamSink.Send,
                kind: kind,
                scheduler: null!))
            .ThrowsExactly<ArgumentNullException>();
        // ReSharper restore NullableWarningSuppressionIsUsed
    }
}
