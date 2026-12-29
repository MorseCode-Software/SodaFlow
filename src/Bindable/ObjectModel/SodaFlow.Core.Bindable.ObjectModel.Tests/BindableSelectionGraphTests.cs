using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Tests what the graph holds for a pair: never a selection that the list does
///     not hold, and the callback of the form that is not empty.
/// </summary>
public sealed class BindableSelectionGraphTests
{
#pragma warning disable CA1859 // The tests give the list as the type of the cell, and not as an array.
    private static IReadOnlyList<string> List(params string[] items) => items;
#pragma warning restore CA1859 // The tests give the list as the type of the cell, and not as an array.

    [Test]
    public async Task AListWithoutTheSelectionClearsTheSelectionInTheGraph()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using ISelectionCore<string, string?> pair =
            itemsCellSink.Pair(sink: selectedCellSink, scheduler: BindingScheduler.Immediate);

        itemsCellSink.Send(List("a", "c"));

        await Assert.That(selectedCellSink.Sample()).IsNull();
        await Assert.That(pair.SelectedOption.Cell.Sample()).IsNull();
    }

    [Test]
    public async Task AGivenSelectionThatTheFirstListDoesNotHoldIsCleared()
    {
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("z");

        using ISelectionCore<string, string?> pair =
            Cell.Constant(List("a", "b")).Pair(sink: selectedCellSink, scheduler: BindingScheduler.Immediate);

        await Assert.That(selectedCellSink.Sample()).IsNull();
        await Assert.That(pair.SelectedOption.Value).IsNull();
    }

    // An equal item that is a new object: the graph takes the object of the list, which the control
    // shows.
    [Test]
    public async Task TheGraphGivesTheObjectOfTheList()
    {
        string inList = new(['a', 'b']);
        string given = new(['a', 'b']);
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>(null);

        using ISelectionCore<string, string?> pair =
            Cell.Constant(List(inList, "c")).Pair(sink: selectedCellSink, scheduler: BindingScheduler.Immediate);

        selectedCellSink.Send(given);

        await Assert.That(selectedCellSink.Sample()).IsSameReferenceAs(inList);
        await Assert.That(pair.SelectedOption.Cell.Sample()).IsSameReferenceAs(inList);
    }

    // The correction of the given sink runs in a child transaction, before the lock is free. A read of
    // another thread, in a transaction, never finds a selection that the list does not hold.
    [Test]
    public async Task AnotherThreadNeverReadsASelectionThatTheListDoesNotHold()
    {
        const int changes = 3000;
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List("0"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("0");
        int invalid = 0;
        int done = 0;

        using ISelectionCore<string, string?> pair =
            itemsCellSink.Pair(sink: selectedCellSink, scheduler: BindingScheduler.Immediate);

        Thread reader = new(() =>
        {
            // ReSharper disable once AccessToModifiedClosure - The reader stops when the test thread sets the flag.
            while (Volatile.Read(ref done) == 0)
            {
                (IReadOnlyList<string> items, string? selected) =
                    Transaction.Run(() => (itemsCellSink.Sample(), selectedCellSink.Sample()));

                if (selected != null && !items.Contains(selected))
                {
                    Interlocked.Increment(ref invalid);
                }
            }
        });

        reader.Start();

        for (int k = 1; k <= changes; k++)
        {
            string item = k.ToString(System.Globalization.CultureInfo.InvariantCulture);

            Transaction.RunVoid(() =>
            {
                itemsCellSink.Send(List(item));
                selectedCellSink.Send(item);
            });

            // The selected row leaves. The pair clears the selection.
            itemsCellSink.Send(List("other"));
        }

        Volatile.Write(location: ref done, value: 1);
        reader.Join();

        await Assert.That(invalid).IsEqualTo(0);
        await Assert.That(selectedCellSink.Sample()).IsNull();
    }

    [Test]
    public async Task AWriteOfEitherPropertyReachesTheOther()
    {
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("a");

        using ISelectionCore<string, string?> pair =
            Cell.Constant(List("a", "b")).Pair(sink: selectedCellSink, scheduler: BindingScheduler.Immediate);

        int objectRaises = 0;
        int optionRaises = 0;
        pair.Selected.PropertyChanged += (_, _) => objectRaises++;
        pair.SelectedOption.PropertyChanged += (_, _) => optionRaises++;

        pair.Selected.Value = "b";

        await Assert.That(pair.SelectedOption.Value).IsEqualTo("b");
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("b");

        pair.SelectedOption.Value = null;

        await Assert.That(pair.Selected.Value).IsNull();
        await Assert.That(objectRaises).IsEqualTo(2);
        await Assert.That(optionRaises).IsEqualTo(2);
    }

    // The placeholder of the new row of a WPF DataGrid is such an object.
    [Test]
    public async Task AWriteOfAnObjectThatIsNotAnItemIsNoSelection()
    {
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("a");

        using ISelectionCore<string, string?> pair =
            Cell.Constant(List("a", "b")).Pair(sink: selectedCellSink, scheduler: BindingScheduler.Immediate);

        pair.Selected.Value = new object();

        await Assert.That(selectedCellSink.Sample()).IsNull();
        await Assert.That(pair.Selected.Value).IsNull();
    }

    [Test]
    public async Task AnEmptyListNeverCallsTheCallback()
    {
        int calls = 0;
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List());
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>(null);

        using ISelectionCore<string, string?> pair = itemsCellSink.Pair(
            sink: selectedCellSink,
            scheduler: BindingScheduler.Immediate,
            chooseSelection: (items, _, _, _) =>
            {
                calls++;

                return items[0];
            });

        selectedCellSink.Send("z");
        itemsCellSink.Send(List());

        await Assert.That(calls).IsEqualTo(0);
        await Assert.That(selectedCellSink.Sample()).IsNull();

        itemsCellSink.Send(List("a"));

        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("a");
    }

    // The usual wish: the neighbor of the row that left.
    [Test]
    public async Task TheCallbackGetsTheListBeforeAndTheLostSelection()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List("a", "b", "c"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");
        List<(string[] Items, string[] Previous, string? Lost, int Index)> calls = [];

        using ISelectionCore<string, string?> pair = itemsCellSink.Pair(
            sink: selectedCellSink,
            scheduler: BindingScheduler.Immediate,
            chooseSelection: (items, previous, lost, index) =>
            {
                calls.Add(([.. items], [.. previous], lost, index));

                return items[Math.Min(val1: Math.Max(val1: index, val2: 0), val2: items.Count - 1)];
            });

        itemsCellSink.Send(List("a", "c"));

        await Assert.That(calls.Count).IsEqualTo(1);
        await Assert.That(string.Join(separator: ",", values: (IEnumerable<string>)calls[0].Items)).IsEqualTo("a,c");
        await Assert.That(string.Join(separator: ",", values: (IEnumerable<string>)calls[0].Previous)).IsEqualTo("a,b,c");
        await Assert.That(calls[0].Lost).IsEqualTo("b");
        await Assert.That(calls[0].Index).IsEqualTo(1);
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("c");
    }

    [Test]
    public async Task ACallbackThatGivesAnItemThatTheListDoesNotHoldThrows()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("a");

        using ISelectionCore<string, string?> pair = itemsCellSink.Pair(
            sink: selectedCellSink,
            scheduler: BindingScheduler.Immediate,
            chooseSelection: static (_, _, _, _) => "z");

        InvalidOperationException? e = await Assert.That(() => itemsCellSink.Send(List("b")))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(e?.Message).Contains("z");
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("a");
    }

    // A control that selects its first item for each new list. With the callback, each write in the
    // raise of the list stays out, and the control gets the selection of the graph after the raise.
    [Test]
    public async Task AFirstItemBoxStaysWithTheGraph()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using ISelectionCore<string, string?> pair = itemsCellSink.Pair(
            sink: selectedCellSink,
            scheduler: BindingScheduler.Immediate,
            // ReSharper disable once UseIndexFromEndExpression - net472 has no System.Index.
            chooseSelection: static (items, _, _, _) => items[items.Count - 1]);

        string? shown = pair.SelectedOption.Value;

        // ReSharper disable AccessToDisposedClosure - The handlers run in the transaction below, before the dispose.
        pair.SelectedOption.PropertyChanged += (_, _) => shown = pair.SelectedOption.Value;

        pair.Items.PropertyChanged += (_, _) =>
        {
            shown = pair.Items.Value[0];
            pair.SelectedOption.Value = shown;
        };
        // ReSharper restore AccessToDisposedClosure

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(List("c", "d", "e"));
            selectedCellSink.Send("d");
        });

        await Assert.That(selectedCellSink.Sample()).IsEqualTo("d");
        await Assert.That(shown).IsEqualTo("d");
    }

    // The user clears, and the callback gives the item that was selected. The graph does not change,
    // and the control still gets the selection again.
    [Test]
    public async Task AClearThatTheCallbackUndoesRaisesTheSelectionAgain()
    {
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("c");

        using ISelectionCore<string, string?> pair = Cell.Constant(List("a", "c")).Pair(
            sink: selectedCellSink,
            scheduler: BindingScheduler.Immediate,
            // ReSharper disable once UseIndexFromEndExpression - net472 has no System.Index.
            chooseSelection: static (items, _, _, _) => items[items.Count - 1]);

        int raises = 0;
        pair.SelectedOption.PropertyChanged += (_, _) => raises++;

        pair.SelectedOption.Value = null;

        await Assert.That(selectedCellSink.Sample()).IsEqualTo("c");
        await Assert.That(pair.SelectedOption.Value).IsEqualTo("c");
        await Assert.That(raises).IsGreaterThanOrEqualTo(1);
    }

    [Test]
    public async Task AWriteOfAnObjectThatIsNotAnItemCallsTheCallback()
    {
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("a");
        int calls = 0;

        using ISelectionCore<string, string?> pair = Cell.Constant(List("a", "b")).Pair(
            sink: selectedCellSink,
            scheduler: BindingScheduler.Immediate,
            chooseSelection: (items, _, _, _) =>
            {
                calls++;

                // ReSharper disable once UseIndexFromEndExpression - net472 has no System.Index.
                return items[items.Count - 1];
            });

        pair.Selected.Value = new object();

        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("b");
    }
}
