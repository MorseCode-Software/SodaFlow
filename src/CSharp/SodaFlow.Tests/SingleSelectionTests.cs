using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

/// <summary>
///     Tests a list and its selection in the graph, with no bindable and no scheduler.
/// </summary>
public sealed class SingleSelectionTests
{
#pragma warning disable CA1859 // The tests give the list as the type of the cell, and not as an array.
    private static IReadOnlyList<string> List(params string[] items) => items;
#pragma warning restore CA1859 // The tests give the list as the type of the cell, and not as an array.

    [Test]
    public async Task AListWithoutTheSelectionGivesNoSelection()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        SingleSelection<string> selection = SingleSelection.Create(itemsCell: itemsCellSink, initialSelection: Maybe.Some("b"));

        itemsCellSink.Send(List("a", "c"));

        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe<string>.None);
    }

    [Test]
    public async Task AnInitialSelectionThatTheListDoesNotHoldGivesNoSelection()
    {
        SingleSelection<string> selection =
            SingleSelection.Create(itemsCell: Cell.Constant(List("a", "b")), initialSelection: Maybe.Some("z"));

        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe<string>.None);
    }

    // An equal item that is a new object: the selection is the object of the list, which the control
    // shows.
    [Test]
    public async Task TheSelectionIsTheObjectOfTheList()
    {
        string inList = new(['a', 'b']);
        StreamSink<Maybe<string>> requestsStreamSink = Stream.CreateSink<Maybe<string>>();

        SingleSelection<string> selection = SingleSelection.Create(
            itemsCell: Cell.Constant(List(inList, "c")),
            initialSelection: Maybe<string>.None,
            selectionsStream: requestsStreamSink);

        requestsStreamSink.Send(Maybe.Some(new string(['a', 'b'])));

        string? selected = selection.SelectedCell.Sample().Match<string?>(onSome: static v => v, onNone: static () => null);

        await Assert.That(selected).IsSameReferenceAs(inList);
    }

    // A request and a new list in one transaction: the request is judged against the new list.
    [Test]
    public async Task ARequestAndANewListInOneTransactionAreJudgedAgainstTheNewList()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        StreamSink<Maybe<string>> requestsStreamSink = Stream.CreateSink<Maybe<string>>();

        SingleSelection<string> selection = SingleSelection.Create(
            itemsCell: itemsCellSink,
            initialSelection: Maybe.Some("b"),
            selectionsStream: requestsStreamSink);

        List<Maybe<string>> firings = [];
        using IListener listener = selection.SelectedCell.Updates().Listen(firings.Add);

        Transaction.RunVoid(() =>
        {
            requestsStreamSink.Send(Maybe.Some("d"));
            itemsCellSink.Send(List("c", "d"));
        });

        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe.Some("d"));
        await Assert.That(firings.Count).IsEqualTo(1);
    }

    // The cell fires where the selection changes: not for a new list that keeps it, and one time for
    // a list without it.
    [Test]
    public async Task TheSelectedCellFiresOnlyWhereTheSelectionChanges()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        SingleSelection<string> selection = SingleSelection.Create(itemsCell: itemsCellSink, initialSelection: Maybe.Some("b"));
        List<Maybe<string>> firings = [];
        using IListener listener = selection.SelectedCell.Updates().Listen(firings.Add);

        itemsCellSink.Send(List("a", "b", "c"));

        await Assert.That(firings.Count).IsEqualTo(0);

        itemsCellSink.Send(List("a", "c"));

        await Assert.That(firings.Count).IsEqualTo(1);
        await Assert.That(firings[0]).IsEqualTo(Maybe<string>.None);
    }

    [Test]
    public async Task AnEmptyListNeverCallsTheCallback()
    {
        int calls = 0;
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List());

        SingleSelection<string> selection = SingleSelection.Create(
            itemsCell: itemsCellSink,
            initialSelection: Maybe<string>.None,
            chooseSelection: fallback =>
            {
                calls++;

                return fallback.Items[0];
            });

        itemsCellSink.Send(List());

        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe<string>.None);
        await Assert.That(calls).IsEqualTo(0);

        itemsCellSink.Send(List("a"));

        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe.Some("a"));
        await Assert.That(calls).IsEqualTo(1);
    }

    // The usual wish: the neighbor of the row that left. A clear gives -1, thus the callback keeps the
    // index in the list.
    [Test]
    public async Task TheCallbackGetsTheListBeforeAndTheLostSelection()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List("a", "b", "c"));
        StreamSink<Maybe<string>> requestsStreamSink = Stream.CreateSink<Maybe<string>>();
        List<SelectionFallback<string>> calls = [];

        SingleSelection<string> selection = SingleSelection.Create(
            itemsCell: itemsCellSink,
            initialSelection: Maybe.Some("b"),
            selectionsStream: requestsStreamSink,
            chooseSelection: fallback =>
            {
                calls.Add(fallback);

                return fallback.Items[Math.Max(val1: 0, val2: Math.Min(val1: fallback.LostIndex, val2: fallback.Items.Count - 1))];
            });

        itemsCellSink.Send(List("a", "c"));

        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe.Some("c"));
        await Assert.That(calls.Count).IsEqualTo(1);
        await Assert.That(string.Join(separator: ",", values: calls[0].Items)).IsEqualTo("a,c");
        await Assert.That(string.Join(separator: ",", values: calls[0].PreviousItems)).IsEqualTo("a,b,c");
        await Assert.That(calls[0].LostSelection).IsEqualTo(Maybe.Some("b"));
        await Assert.That(calls[0].LostIndex).IsEqualTo(1);

        requestsStreamSink.Send(Maybe<string>.None);

        await Assert.That(calls[1].LostSelection).IsEqualTo(Maybe<string>.None);
        await Assert.That(calls[1].LostIndex).IsEqualTo(-1);
        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe.Some("a"));
    }

    [Test]
    public async Task ACallbackThatGivesAnItemThatTheListDoesNotHoldThrows()
    {
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List("a", "b"));

        SingleSelection<string> selection = SingleSelection.Create(
            itemsCell: itemsCellSink,
            initialSelection: Maybe.Some("a"),
            chooseSelection: static _ => "z");

        InvalidOperationException? e = await Assert.That(() => itemsCellSink.Send(List("b")))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(e?.Message).Contains("z");
        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe.Some("a"));
    }

    // A "next" button reads the selection for its request. Thus, the selection is built in a loop
    // block, before the loop closes.
    [Test]
    public async Task ASelectionCanBeBuiltInALoopBlock()
    {
        string[] items = ["a", "b", "c"];
        StreamSink<Unit> nextStreamSink = Stream.CreateSink<Unit>();

        (Cell<Maybe<string>> selectedCell, SingleSelection<string> made) = Cell.Loop<Maybe<string>>()
            .WithCaptures(selectedCellLoop =>
            {
                Stream<Maybe<string>> nextStream = nextStreamSink.Snapshot(
                    cell: selectedCellLoop,
                    f: (_, current) => Maybe.Some(
                        current.Match(
                            onSome: item => items[(Array.IndexOf(array: items, value: item) + 1) % items.Length],
                            onNone: () => items[0])));

                SingleSelection<string> selection = SingleSelection.Create(
                    itemsCell: Cell.Constant<IReadOnlyList<string>>(items),
                    initialSelection: Maybe.Some("a"),
                    selectionsStream: nextStream);

                return (selection.SelectedCell, selection);
            });

        List<Maybe<string>> firings = [];
        using IListener listener = selectedCell.Updates().Listen(firings.Add);

        nextStreamSink.Send(Unit.Value);
        nextStreamSink.Send(Unit.Value);
        nextStreamSink.Send(Unit.Value);

        Maybe<string>[] expected = [Maybe.Some("b"), Maybe.Some("c"), Maybe.Some("a")];

        await Assert.That(made.SelectedCell).IsSameReferenceAs(selectedCell);
        await Assert.That(firings).IsEquivalentTo(expected);
    }

    // Another thread reads the list and the selection in one transaction. It never finds a selection
    // that the list does not hold.
    [Test]
    public async Task AnotherThreadNeverReadsASelectionThatTheListDoesNotHold()
    {
        const int changes = 3000;
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink(List("0"));
        StreamSink<Maybe<string>> requestsStreamSink = Stream.CreateSink<Maybe<string>>();

        SingleSelection<string> selection = SingleSelection.Create(
            itemsCell: itemsCellSink,
            initialSelection: Maybe.Some("0"),
            selectionsStream: requestsStreamSink);

        int invalid = 0;
        int done = 0;

        Thread reader = new(() =>
        {
            // ReSharper disable once AccessToModifiedClosure - The reader stops when the test thread sets the flag.
            while (Volatile.Read(ref done) == 0)
            {
                (IReadOnlyList<string> list, Maybe<string> selected) =
                    Transaction.Run(() => (itemsCellSink.Sample(), selection.SelectedCell.Sample()));

                if (selected.Match(onSome: item => !list.Contains(item), onNone: static () => false))
                {
                    Interlocked.Increment(ref invalid);
                }
            }
        });

        reader.Start();

        try
        {
            for (int k = 1; k <= changes; k++)
            {
                string item = k.ToString(System.Globalization.CultureInfo.InvariantCulture);

                Transaction.RunVoid(() =>
                {
                    itemsCellSink.Send(List(item));
                    requestsStreamSink.Send(Maybe.Some(item));
                });

                itemsCellSink.Send(List("other"));
            }
        }
        finally
        {
            Volatile.Write(location: ref done, value: 1);
            reader.Join();
        }

        await Assert.That(invalid).IsEqualTo(0);
        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe<string>.None);
    }

    // A comparer by id finds the new value of a struct with the same id. The selection takes the new value, as it takes
    // the object of the list for a class.
    [Test]
    public async Task ANewValueOfASelectedStructComesToTheSelection()
    {
        CellSink<IReadOnlyList<Score>> itemsCellSink = Cell.CreateSink<IReadOnlyList<Score>>([new Score(Id: 1, Value: 0)]);

        SingleSelection<Score> selection = SingleSelection.Create(
            itemsCell: itemsCellSink,
            initialSelection: Maybe.Some(new Score(Id: 1, Value: 0)),
            comparer: new ScoreIdComparer());

        List<Maybe<Score>> updates = [];
        using IDisposable listener = selection.SelectedCell.Updates().Listen(updates.Add);

        itemsCellSink.Send([new Score(Id: 1, Value: 5)]);
        itemsCellSink.Send([new Score(Id: 1, Value: 5)]);

        Maybe<Score>[] expected = [Maybe.Some(new Score(Id: 1, Value: 5))];

        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe.Some(new Score(Id: 1, Value: 5)));

        await Assert.That(selection.SelectedCell.Sample().Match(onSome: static score => score.Value, onNone: static () => -1))
            .IsEqualTo(5);

        await Assert.That(updates).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    // The form with a callback and a comparer uses both. The comparer finds the item of the list that is equal to
    // the initial selection, and the selection takes the object of the list. The callback chooses the item where
    // a new list does not hold the selection.
    [Test]
    public async Task TheFormWithACallbackAndAComparerUsesTheComparer()
    {
        CellSink<IReadOnlyList<Score>> itemsCellSink =
            Cell.CreateSink<IReadOnlyList<Score>>([new Score(Id: 1, Value: 0), new Score(Id: 2, Value: 0)]);

        SingleSelection<Score> selection = SingleSelection.Create(
            itemsCell: itemsCellSink,
            initialSelection: Maybe.Some(new Score(Id: 2, Value: 9)),
            chooseSelection: static fallback => fallback.Items[0],
            comparer: new ScoreIdComparer());

        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe.Some(new Score(Id: 2, Value: 0)));

        itemsCellSink.Send([new Score(Id: 3, Value: 0)]);

        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe.Some(new Score(Id: 3, Value: 0)));
    }

    /// <summary>A value of the tests of a struct.</summary>
    // ReSharper disable once InheritdocConsiderUsage
    private readonly record struct Score(int Id, int Value);

    /// <summary>Compares two values by their id.</summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class ScoreIdComparer : IEqualityComparer<Score>
    {
        public bool Equals(Score x, Score y) => x.Id == y.Id;

        public int GetHashCode(Score obj) => obj.Id;
    }
}
