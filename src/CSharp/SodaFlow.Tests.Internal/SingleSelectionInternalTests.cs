using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Tests the requests of the user, which only the bindable packages send, through
///     the internal interface of a selection.
/// </summary>
public sealed class SingleSelectionInternalTests
{
    // A request of the user and a request of the graph in one transaction: the user wins.
    [Test]
    public async Task ARequestOfTheUserWinsOverARequestOfTheGraph()
    {
        StreamSink<Maybe<string>> requestsStreamSink = Stream.CreateSink<Maybe<string>>();

        SingleSelection<string> selection = SingleSelection.Create(
            itemsCell: Cell.Constant<IReadOnlyList<string>>(["a", "b", "c"]),
            initialSelection: Maybe.Some("a"),
            selectionsStream: requestsStreamSink);

        ISingleSelectionCore<string, Maybe<string>> core = selection;

        Transaction.RunVoid(() =>
        {
            requestsStreamSink.Send(Maybe.Some("b"));
            core.Select(Maybe.Some("c"));
        });

        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe.Some("c"));

        core.Select(Maybe.Some("z"));

        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe<string>.None);
    }

    // Two requests of the user in one transaction: the later request wins.
    [Test]
    public async Task TheLaterOfTwoRequestsOfTheUserInOneTransactionWins()
    {
        SingleSelection<string> selection = SingleSelection.Create(
            itemsCell: Cell.Constant<IReadOnlyList<string>>(["a", "b", "c"]),
            initialSelection: Maybe.Some("a"));

        ISingleSelectionCore<string, Maybe<string>> core = selection;

        Transaction.RunVoid(() =>
        {
            core.Select(Maybe.Some("b"));
            core.Select(Maybe.Some("c"));
        });

        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe.Some("c"));
    }

    // The members of the interface give what the selection was made with.
    [Test]
    public async Task TheInterfaceGivesTheCellsAndTheFallback()
    {
        Cell<IReadOnlyList<string>> itemsCell = Cell.Constant<IReadOnlyList<string>>(["a"]);

        ISingleSelectionCore<string, Maybe<string>> plain =
            SingleSelection.Create(itemsCell: itemsCell, initialSelection: Maybe<string>.None);

        ISingleSelectionCore<string, Maybe<string>> withFallback = SingleSelection.Create(
            itemsCell: itemsCell,
            initialSelection: Maybe<string>.None,
            chooseSelection: static fallback => fallback.Items[0]);

        await Assert.That(plain.ItemsCell).IsSameReferenceAs(itemsCell);
        await Assert.That(plain.HasFallback).IsFalse();
        await Assert.That(withFallback.HasFallback).IsTrue();
        await Assert.That(withFallback.SelectedCell.Sample()).IsEqualTo(Maybe.Some("a"));
    }

    // A list that finds an item with no search answers the selection itself, where the caller gave no
    // comparer. With a comparer, the selection searches with it.
    [Test]
    public async Task AnIndexedListAnswersWhereNoComparerWasGiven()
    {
        IndexedList list = new("a", "b", "c");
        StreamSink<Maybe<string>> requestsStreamSink = Stream.CreateSink<Maybe<string>>();

        SingleSelection<string> selection = SingleSelection.Create(
            itemsCell: Cell.Constant<IReadOnlyList<string>>(list),
            initialSelection: Maybe<string>.None,
            selectionsStream: requestsStreamSink);

        requestsStreamSink.Send(Maybe.Some("c"));

        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe.Some("c"));
        await Assert.That(list.IndexOfCalls).IsGreaterThan(0);
        await Assert.That(list.ItemReads).IsEqualTo(1);

        await Assert.That(SelectionIndex.IndexOf(list: list, item: "b", givenComparer: System.StringComparer.Ordinal))
            .IsEqualTo(1);

        await Assert.That(list.ItemReads).IsGreaterThan(1);
    }

    /// <summary>A list that counts how the code finds an item in it.</summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class IndexedList : IReadOnlyList<string>, IIndexedItems<string>
    {
        private readonly string[] items;

        internal IndexedList(params string[] items) => this.items = items;

        internal int IndexOfCalls { get; private set; }

        internal int ItemReads { get; private set; }

        public int Count => this.items.Length;

        public string this[int index]
        {
            get
            {
                this.ItemReads++;

                return this.items[index];
            }
        }

        public int IndexOf(string value)
        {
            this.IndexOfCalls++;

            return System.Array.IndexOf(array: this.items, value: value);
        }

        public IEnumerator<string> GetEnumerator() => ((IEnumerable<string>)this.items).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
    }
}
