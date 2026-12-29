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
}
