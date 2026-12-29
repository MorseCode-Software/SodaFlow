using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow.Functional;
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
        GraphSelection graph = new("b");

        using IBindableSelection<string> pair =
            itemsCellSink.Pair(graph: graph, scheduler: BindingScheduler.Immediate);

        itemsCellSink.Send(List("a", "c"));

        await Assert.That(graph.Sample()).IsNull();
        await Assert.That(pair.Selected.Cell.Sample()).IsNull();
    }

    [Test]
    public async Task AGivenSelectionThatTheFirstListDoesNotHoldIsCleared()
    {
        GraphSelection graph = new("z");

        using IBindableSelection<string> pair =
            Cell.Constant(List("a", "b")).Pair(graph: graph, scheduler: BindingScheduler.Immediate);

        await Assert.That(graph.Sample()).IsNull();
        await Assert.That(pair.Selected.Value).IsNull();
    }

    // An equal item that is a new object: the graph takes the object of the list, which the control
    // shows.
    [Test]
    public async Task TheGraphGivesTheObjectOfTheList()
    {
        string inList = new(['a', 'b']);
        string given = new(['a', 'b']);
        GraphSelection graph = new(null);

        using IBindableSelection<string> pair =
            Cell.Constant(List(inList, "c")).Pair(graph: graph, scheduler: BindingScheduler.Immediate);

        graph.Send(given);

        await Assert.That(graph.Sample()).IsSameReferenceAs(inList);
        await Assert.That(pair.Selected.Cell.Sample()).IsSameReferenceAs(inList);
    }

    // The correction of the given sink runs in a child transaction, before the lock is free. A read of
    // another thread, in a transaction, never finds a selection that the list does not hold.
    [Test]
    public async Task AnotherThreadNeverReadsASelectionThatTheListDoesNotHold()
    {
        const int changes = 3000;
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List("0"));
        GraphSelection graph = new("0");
        int invalid = 0;
        int done = 0;

        using IBindableSelection<string> pair =
            itemsCellSink.Pair(graph: graph, scheduler: BindingScheduler.Immediate);

        Thread reader = new(() =>
        {
            // ReSharper disable once AccessToModifiedClosure - The reader stops when the test thread sets the flag.
            while (Volatile.Read(ref done) == 0)
            {
                (IReadOnlyList<string> items, string? selected) =
                    Transaction.Run(() => (itemsCellSink.Sample(), graph.Sample()));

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
                graph.Send(item);
            });

            // The selected row leaves. The pair clears the selection.
            itemsCellSink.Send(List("other"));
        }

        Volatile.Write(location: ref done, value: 1);
        reader.Join();

        await Assert.That(invalid).IsEqualTo(0);
        await Assert.That(graph.Sample()).IsNull();
    }

    // "Select the new row after the list has it": a listener of the list posts a send of the new row.
    // That post and the correction of the pair run in the same root, in either order. The
    // correction tests the state again in its own transaction, thus it does not write over the row.
    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task ACorrectionDoesNotWriteOverASelectionThatAnotherPostSends(bool withCallback, bool listenerFirst)
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        GraphSelection graph = new("b");
        IListener? selectNewRow = null;

        if (listenerFirst)
        {
            selectNewRow = itemsCellSink.Updates().Listen(_ => Transaction.Post(() => graph.Send("e")));
        }

        using IBindableSelection<string> pair = itemsCellSink.Pair(
            graph: graph,
            scheduler: BindingScheduler.Immediate,
            chooseSelection: withCallback ? static (items, _, _, _) => items[0] : null);

        selectNewRow ??= itemsCellSink.Updates().Listen(_ => Transaction.Post(() => graph.Send("e")));

        itemsCellSink.Send(List("a", "e"));
        selectNewRow.Dispose();

        await Assert.That(graph.Sample()).IsEqualTo("e");
        await Assert.That(pair.Selected.Cell.Sample()).IsEqualTo("e");
    }

    // A listener that acts on "the selection changed" runs one time for a correction, and not at
    // all for a new list that keeps the selection. The two cells of the selection fire alike.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TheCellOfTheSelectionFiresOnlyWhereTheSelectionChanges(bool withCallback)
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        GraphSelection graph = new("b");

        using IBindableSelection<string> pair = itemsCellSink.Pair(
            graph: graph,
            scheduler: BindingScheduler.Immediate,
            chooseSelection: withCallback ? static (items, _, _, _) => items[0] : null);

        List<object?> optionFirings = [];
        List<object?> objectFirings = [];
        using IListener optionListener = pair.Selected.Cell.Updates().Listen(optionFirings.Add);
        using IListener objectListener = pair.Selected.Cell.Updates().Listen(objectFirings.Add);

        itemsCellSink.Send(List("a", "b", "c"));

        await Assert.That(optionFirings.Count).IsEqualTo(0);
        await Assert.That(objectFirings.Count).IsEqualTo(0);

        itemsCellSink.Send(List("a", "c"));

        string? expected = withCallback ? "a" : null;

        await Assert.That(optionFirings.Count).IsEqualTo(1);
        await Assert.That(optionFirings[0]).IsEqualTo(expected);
        await Assert.That(objectFirings.Count).IsEqualTo(1);
        await Assert.That(graph.Sample()).IsEqualTo(expected);
    }

    // An equal item that is a new object of the list is a change, thus the cell gives the object of
    // the list.
    [Test]
    public async Task TheCellOfTheSelectionFiresForANewObjectOfTheList()
    {
        string first = new(['a', 'b']);
        string second = new(['a', 'b']);
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List(first, "c"));
        GraphSelection graph = new(first);

        using IBindableSelection<string> pair =
            itemsCellSink.Pair(graph: graph, scheduler: BindingScheduler.Immediate);

        List<object?> firings = [];
        using IListener listener = pair.Selected.Cell.Updates().Listen(firings.Add);

        itemsCellSink.Send(List(second, "c"));

        await Assert.That(firings.Count).IsEqualTo(1);
        await Assert.That(firings[0]).IsSameReferenceAs(second);
        await Assert.That(graph.Sample()).IsSameReferenceAs(second);
    }

    [Test]
    public async Task AWriteOfEitherPropertyReachesTheOther()
    {
        GraphSelection graph = new("a");

        using IBindableSelection<string> pair =
            Cell.Constant(List("a", "b")).Pair(graph: graph, scheduler: BindingScheduler.Immediate);

        int objectRaises = 0;
        int optionRaises = 0;
        pair.Selected.PropertyChanged += (_, _) => objectRaises++;
        pair.SelectedMaybe.PropertyChanged += (_, _) => optionRaises++;

        pair.Selected.Value = "b";

        await Assert.That(pair.SelectedMaybe.Value).IsEqualTo(Maybe.Some("b"));
        await Assert.That(graph.Sample()).IsEqualTo("b");

        pair.SelectedMaybe.Value = Maybe<string>.None;

        await Assert.That(pair.Selected.Value).IsNull();
        await Assert.That(objectRaises).IsEqualTo(2);
        await Assert.That(optionRaises).IsEqualTo(2);
    }

    // The placeholder of the new row of a WPF DataGrid is such an object.
    [Test]
    public async Task AWriteOfAnObjectThatIsNotAnItemIsNoSelection()
    {
        GraphSelection graph = new("a");

        using IBindableSelection<string> pair =
            Cell.Constant(List("a", "b")).Pair(graph: graph, scheduler: BindingScheduler.Immediate);

        pair.Selected.Value = new object();

        await Assert.That(graph.Sample()).IsNull();
        await Assert.That(pair.Selected.Value).IsNull();
    }

    [Test]
    public async Task AnEmptyListNeverCallsTheCallback()
    {
        int calls = 0;
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List());
        GraphSelection graph = new(null);

        using IBindableSelection<string> pair = itemsCellSink.Pair(
            graph: graph,
            scheduler: BindingScheduler.Immediate,
            chooseSelection: (items, _, _, _) =>
            {
                calls++;

                return items[0];
            });

        graph.Send("z");
        itemsCellSink.Send(List());

        await Assert.That(calls).IsEqualTo(0);
        await Assert.That(graph.Sample()).IsNull();

        itemsCellSink.Send(List("a"));

        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(graph.Sample()).IsEqualTo("a");
    }

    // The usual wish: the neighbor of the row that left.
    [Test]
    public async Task TheCallbackGetsTheListBeforeAndTheLostSelection()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List("a", "b", "c"));
        GraphSelection graph = new("b");
        List<(string[] Items, string[] Previous, string? Lost, int Index)> calls = [];

        using IBindableSelection<string> pair = itemsCellSink.Pair(
            graph: graph,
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
        await Assert.That(graph.Sample()).IsEqualTo("c");
    }

    [Test]
    public async Task ACallbackThatGivesAnItemThatTheListDoesNotHoldThrows()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        GraphSelection graph = new("a");

        using IBindableSelection<string> pair = itemsCellSink.Pair(
            graph: graph,
            scheduler: BindingScheduler.Immediate,
            chooseSelection: static (_, _, _, _) => "z");

        InvalidOperationException? e = await Assert.That(() => itemsCellSink.Send(List("b")))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(e?.Message).Contains("z");
        await Assert.That(graph.Sample()).IsEqualTo("a");
    }

    // A control that selects its first item for each new list. With the callback, each write in the
    // raise of the list stays out, and the control gets the selection of the graph after the raise.
    [Test]
    public async Task AFirstItemBoxStaysWithTheGraph()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        GraphSelection graph = new("b");

        using IBindableSelection<string> pair = itemsCellSink.Pair(
            graph: graph,
            scheduler: BindingScheduler.Immediate,
            // ReSharper disable once UseIndexFromEndExpression - net472 has no System.Index.
            chooseSelection: static (items, _, _, _) => items[items.Count - 1]);

        string? shown = pair.Selected.Value as string;

        // ReSharper disable AccessToDisposedClosure - The handlers run in the transaction below, before the dispose.
        pair.Selected.PropertyChanged += (_, _) => shown = pair.Selected.Value as string;

        pair.Items.PropertyChanged += (_, _) =>
        {
            shown = pair.Items.Value[0];
            pair.Selected.Value = shown;
        };
        // ReSharper restore AccessToDisposedClosure

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(List("c", "d", "e"));
            graph.Send("d");
        });

        await Assert.That(graph.Sample()).IsEqualTo("d");
        await Assert.That(shown).IsEqualTo("d");
    }

    // The user clears, and the callback gives the item that was selected. The graph does not change,
    // and the control still gets the selection again.
    [Test]
    public async Task AClearThatTheCallbackUndoesRaisesTheSelectionAgain()
    {
        GraphSelection graph = new("c");

        using IBindableSelection<string> pair = Cell.Constant(List("a", "c")).Pair(
            graph: graph,
            scheduler: BindingScheduler.Immediate,
            // ReSharper disable once UseIndexFromEndExpression - net472 has no System.Index.
            chooseSelection: static (items, _, _, _) => items[items.Count - 1]);

        int raises = 0;
        pair.Selected.PropertyChanged += (_, _) => raises++;

        pair.Selected.Value = null;

        await Assert.That(graph.Sample()).IsEqualTo("c");
        await Assert.That(pair.Selected.Value).IsEqualTo("c");
        await Assert.That(raises).IsGreaterThanOrEqualTo(1);
    }

    [Test]
    public async Task AWriteOfAnObjectThatIsNotAnItemCallsTheCallback()
    {
        GraphSelection graph = new("a");
        int calls = 0;

        using IBindableSelection<string> pair = Cell.Constant(List("a", "b")).Pair(
            graph: graph,
            scheduler: BindingScheduler.Immediate,
            chooseSelection: (items, _, _, _) =>
            {
                calls++;

                // ReSharper disable once UseIndexFromEndExpression - net472 has no System.Index.
                return items[items.Count - 1];
            });

        pair.Selected.Value = new object();

        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(graph.Sample()).IsEqualTo("b");
    }
}
