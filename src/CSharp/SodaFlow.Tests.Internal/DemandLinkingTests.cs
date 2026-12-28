using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Functional;
using SodaFlow.Time;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Tests the nodes that link to their inputs only while their output has a
///     listener. See <see cref="DemandStreamNode{T}" />.
/// </summary>
public sealed class DemandLinkingTests
{
    // The unlink is lazy. After an unlisten and a transaction, the links stay. The first firing of an
    // input with no listener unlinks them.
    [Test]
    public async Task AMergeWithNoListenerUnlinksItsInputsWhenAnInputFires()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        Stream<int> mergedStream = firstStreamSink.OrElse(secondStreamSink);

        IListener listener = mergedStream.Listen(static _ => { });
        int linkedBefore = firstStreamSink.Node.GetListenersCopy().Count;
        listener.Dispose();
        Transaction.RunVoid(static () => { });
        bool unlinkedBeforeTheFiring = ((DemandStreamNode<int>)mergedStream.Node).IsUnlinked;
        int linkedBeforeTheFiring = firstStreamSink.Node.GetListenersCopy().Count;
        firstStreamSink.Send(1);

        await Assert.That(linkedBefore).IsEqualTo(1);
        await Assert.That(unlinkedBeforeTheFiring).IsFalse();
        await Assert.That(linkedBeforeTheFiring).IsEqualTo(1);
        await Assert.That(((DemandStreamNode<int>)mergedStream.Node).IsUnlinked).IsTrue();
        await Assert.That(firstStreamSink.Node.GetListenersCopy().Count).IsEqualTo(0);
        await Assert.That(secondStreamSink.Node.GetListenersCopy().Count).IsEqualTo(0);
    }

    [Test]
    public async Task AListenerAfterTheUnlinkLinksTheInputsAgain()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        Stream<int> mergedStream = firstStreamSink.OrElse(secondStreamSink);
        List<int> received = [];

        mergedStream.Listen(static _ => { }).Dispose();
        firstStreamSink.Send(0);
        bool unlinked = ((DemandStreamNode<int>)mergedStream.Node).IsUnlinked;

        using IListener listener = mergedStream.Listen(received.Add);
        firstStreamSink.Send(5);
        secondStreamSink.Send(6);

        await Assert.That(unlinked).IsTrue();
        await Assert.That(((DemandStreamNode<int>)mergedStream.Node).IsUnlinked).IsFalse();
        await Assert.That(firstStreamSink.Node.GetListenersCopy().Count).IsEqualTo(1);
        await Assert.That(received).IsEquivalentTo(expected: [5, 6], ordering: CollectionOrdering.Matching);
    }

    // The unlink waits for the end of the transaction. Thus, a listener that comes back in the same
    // transaction finds the links that it left, and the merge folds each input one time.
    [Test]
    public async Task AListenerThatLeavesAndComesBackInOneTransactionGetsOneFold()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        Stream<int> sumStream = firstStreamSink.Merge(stream2: secondStreamSink, f: static (x, y) => x + y);
        List<int> received = [];
        IListener firstListener = sumStream.Listen(static _ => { });
        IListener? secondListener = null;

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(1);
            secondStreamSink.Send(2);
            firstListener.Dispose();
            secondListener = sumStream.Listen(received.Add);
        });

        secondListener?.Dispose();

        await Assert.That(received).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
    }

    // A link again in a transaction after the inputs fired gives the merge their firings of that
    // transaction, as a first link did.
    [Test]
    public async Task ALinkAgainAfterTheInputsFiredGetsTheirFirings()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        Stream<int> sumStream = firstStreamSink.Merge(stream2: secondStreamSink, f: static (x, y) => x + y);
        List<int> received = [];
        IListener? listener = null;

        sumStream.Listen(static _ => { }).Dispose();
        firstStreamSink.Send(0);
        bool unlinked = ((DemandStreamNode<int>)sumStream.Node).IsUnlinked;

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(1);
            secondStreamSink.Send(2);
            listener = sumStream.Listen(received.Add);
        });

        listener?.Dispose();

        await Assert.That(unlinked).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
    }

    // The shape of the Blotter: a switch over the merge of a list of rows. The merge that the switch
    // leaves unlinks, thus a row in it gets no work from it.
    [Test]
    public async Task TheMergeThatASwitchLeavesUnlinks()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        StreamSink<int> thirdStreamSink = Stream.CreateSink<int>();
        StreamSink<int> fourthStreamSink = Stream.CreateSink<int>();

        CellSink<IReadOnlyList<Stream<int>>> rowsCellSink =
            Cell.CreateSink<IReadOnlyList<Stream<int>>>([firstStreamSink, secondStreamSink, thirdStreamSink]);

        Stream<int> editsStream = rowsCellSink.Map(static list => list.OrElse()).SwitchS();
        List<int> received = [];

        using IListener listener = editsStream.Listen(received.Add);
        int r1Before = firstStreamSink.Node.GetListenersCopy().Count;

        rowsCellSink.Send([secondStreamSink, thirdStreamSink, fourthStreamSink]);
        secondStreamSink.Send(7);

        await Assert.That(r1Before).IsEqualTo(1);
        await Assert.That(firstStreamSink.Node.GetListenersCopy().Count).IsEqualTo(0);
        await Assert.That(secondStreamSink.Node.GetListenersCopy().Count).IsEqualTo(1);
        await Assert.That(received).IsEquivalentTo(expected: [7], ordering: CollectionOrdering.Matching);
    }

    // A binding listens to the coalesce of the updates of a cell, which is UpdatesImpl.
    // In this project the internal Updates() of a behavior hides the public extension, and gives
    // the updates of the derivation itself.
    [Test]
    public async Task AMapWithNoListenerUnlinksAndReadsItsSource()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        int calls = 0;

        Cell<int> doubledCell = sourceCellSink.Map(x =>
        {
            calls++;
            return x * 2;
        });

        IListener listener = doubledCell.UpdatesImpl.Listen(static _ => { });
        int linkedBefore = sourceCellSink.Updates().Node.GetListenersCopy().Count;
        listener.Dispose();
        sourceCellSink.Send(3);
        int linkedAfter = sourceCellSink.Updates().Node.GetListenersCopy().Count;
        bool unlinked = ((DemandStreamNode<int>)doubledCell.Updates().Node).IsUnlinked;

        int callsBeforeSend = calls;
        sourceCellSink.Send(5);
        int callsAfterSend = calls;
        int first = doubledCell.Sample();
        int callsAfterFirst = calls;
        int second = doubledCell.Sample();
        int callsAfterSecond = calls;

        await Assert.That(unlinked).IsTrue();
        await Assert.That(linkedBefore - linkedAfter).IsEqualTo(1);
        await Assert.That(callsAfterSend).IsEqualTo(callsBeforeSend);
        await Assert.That(first).IsEqualTo(10);
        await Assert.That(callsAfterFirst).IsEqualTo(callsAfterSend + 1);
        await Assert.That(second).IsEqualTo(10);
        await Assert.That(callsAfterSecond).IsEqualTo(callsAfterFirst);
    }

    [Test]
    public async Task ALiftWithNoListenerUnlinksAndReadsItsInputs()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);
        int calls = 0;

        Cell<int> sumCell = firstCellSink.Lift(cell2: secondCellSink, f: (x, y) =>
        {
            calls++;
            return x + y;
        });

        sumCell.UpdatesImpl.Listen(static _ => { }).Dispose();
        firstCellSink.Send(1);
        bool unlinked = ((DemandStreamNode<int>)sumCell.Updates().Node).IsUnlinked;

        int callsBeforeSends = calls;
        firstCellSink.Send(2);
        secondCellSink.Send(20);
        int callsAfterSends = calls;
        int first = sumCell.Sample();
        int second = sumCell.Sample();
        int callsAfterSamples = calls;
        secondCellSink.Send(30);
        int third = sumCell.Sample();

        await Assert.That(unlinked).IsTrue();
        await Assert.That(callsAfterSends).IsEqualTo(callsBeforeSends);
        await Assert.That(first).IsEqualTo(22);
        await Assert.That(second).IsEqualTo(22);
        await Assert.That(callsAfterSamples).IsEqualTo(callsAfterSends + 1);
        await Assert.That(third).IsEqualTo(32);
    }

    [Test]
    public async Task AMapLinksAgainWithItsValueAndItsChanges()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        Cell<int> doubledCell = sourceCellSink.Map(static x => x * 2);
        List<int> received = [];

        doubledCell.UpdatesImpl.Listen(static _ => { }).Dispose();
        sourceCellSink.Send(5);
        bool unlinkedBefore = ((DemandStreamNode<int>)doubledCell.Updates().Node).IsUnlinked;

        using IListener listener = doubledCell.UpdatesImpl.Listen(received.Add);
        bool unlinked = ((DemandStreamNode<int>)doubledCell.Updates().Node).IsUnlinked;
        int afterLink = doubledCell.Sample();
        sourceCellSink.Send(6);

        await Assert.That(unlinkedBefore).IsTrue();
        await Assert.That(unlinked).IsFalse();
        await Assert.That(afterLink).IsEqualTo(10);
        await Assert.That(received).IsEquivalentTo(expected: [12], ordering: CollectionOrdering.Matching);
        await Assert.That(doubledCell.Sample()).IsEqualTo(12);
    }

    // A switch with no listener unlinks when its inner cell fires. A listener in a later
    // transaction links it again, and that link selects with no initial value. Thus, the listen
    // gives nothing, as the updates of a switch give nothing for its value in the transaction that
    // builds it, and the next update fires.
    [Test]
    public async Task ASwitchThatLinksAgainGivesNoUpdateForItsValue()
    {
        CellSink<int> innerCellSink = Cell.CreateSink(1);
        Cell<int> switchCell = Cell.Constant<Cell<int>>(innerCellSink).SwitchC();
        List<int> received = [];

        switchCell.UpdatesImpl.Listen(static _ => { }).Dispose();
        innerCellSink.Send(5);
        bool unlinked = ((DemandStreamNode<int>)switchCell.Updates().Node).IsUnlinked;

        using IListener listener = Transaction.Run(() => switchCell.UpdatesImpl.Listen(received.Add));
        bool linked = !((DemandStreamNode<int>)switchCell.Updates().Node).IsUnlinked;

        await Assert.That(received).IsEmpty();

        innerCellSink.Send(6);

        await Assert.That(unlinked).IsTrue();
        await Assert.That(linked).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: [6], ordering: CollectionOrdering.Matching);
        await Assert.That(switchCell.Sample()).IsEqualTo(6);
    }

    // A link again in a transaction after the source fired gives the map that firing, and the
    // listener gets the new value one time.
    [Test]
    public async Task AMapThatLinksAgainAfterItsSourceFiredGetsTheChange()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        Cell<int> doubledCell = sourceCellSink.Map(static x => x * 2);
        List<int> received = [];
        IListener? listener = null;

        doubledCell.UpdatesImpl.Listen(static _ => { }).Dispose();
        sourceCellSink.Send(2);
        bool unlinked = ((DemandStreamNode<int>)doubledCell.Updates().Node).IsUnlinked;

        Transaction.RunVoid(() =>
        {
            sourceCellSink.Send(7);
            listener = doubledCell.UpdatesImpl.Listen(received.Add);
        });

        int after = doubledCell.Sample();
        listener?.Dispose();

        await Assert.That(unlinked).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: [14], ordering: CollectionOrdering.Matching);
        await Assert.That(after).IsEqualTo(14);
    }

    [Test]
    public async Task AChainOfMapsUnlinksToItsSource()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        Cell<int> innerCell = sourceCellSink.Map(static x => x + 1);
        Cell<int> outerCell = innerCell.Map(static x => x * 10);

        // One firing unlinks all of the chain. The unlink of the outer map unlinks the inner one.
        IListener listener = outerCell.UpdatesImpl.Listen(static _ => { });
        int linkedBefore = sourceCellSink.Updates().Node.GetListenersCopy().Count;
        listener.Dispose();
        sourceCellSink.Send(4);
        int linkedAfter = sourceCellSink.Updates().Node.GetListenersCopy().Count;

        await Assert.That(((DemandStreamNode<int>)innerCell.Updates().Node).IsUnlinked).IsTrue();
        await Assert.That(((DemandStreamNode<int>)outerCell.Updates().Node).IsUnlinked).IsTrue();
        await Assert.That(linkedBefore - linkedAfter).IsEqualTo(1);
        await Assert.That(outerCell.Sample()).IsEqualTo(50);
    }

    // A snapshot reads the value from before the transaction, also from a map that is not linked.
    [Test]
    public async Task ASnapshotOfAnUnlinkedMapReadsTheValueBeforeTheTransaction()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        Cell<int> doubledCell = sourceCellSink.Map(static x => x * 2);
        StreamSink<int> ticksStreamSink = Stream.CreateSink<int>();
        List<int> received = [];

        doubledCell.UpdatesImpl.Listen(static _ => { }).Dispose();
        sourceCellSink.Send(2);
        bool unlinked = ((DemandStreamNode<int>)doubledCell.Updates().Node).IsUnlinked;
        using IListener listener = ticksStreamSink.Snapshot(doubledCell).Listen(received.Add);

        sourceCellSink.Send(3);
        ticksStreamSink.Send(0);

        Transaction.RunVoid(() =>
        {
            sourceCellSink.Send(4);
            ticksStreamSink.Send(0);
        });

        await Assert.That(unlinked).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: [6, 6], ordering: CollectionOrdering.Matching);
        await Assert.That(doubledCell.Sample()).IsEqualTo(8);
    }

    // A map that no code listened to works for one firing of its source, and then unlinks.
    [Test]
    public async Task AMapThatNoCodeListensToUnlinksAfterOneFiring()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        int calls = 0;

        Cell<int> doubledCell = sourceCellSink.Map(x =>
        {
            calls++;
            return x * 2;
        });

        int callsBefore = calls;
        sourceCellSink.Send(2);
        int callsAfterFirst = calls;
        sourceCellSink.Send(3);
        int callsAfterSecond = calls;

        await Assert.That(callsAfterFirst).IsEqualTo(callsBefore + 1);
        await Assert.That(callsAfterSecond).IsEqualTo(callsAfterFirst);
        await Assert.That(doubledCell.Sample()).IsEqualTo(6);
        await Assert.That(((DemandStreamNode<int>)doubledCell.Updates().Node).IsUnlinked).IsTrue();
    }

    // Nothing above a sink can unlink. Thus, the coalesce of the updates of a sink stays linked, and a
    // bind on a sink does not link again.
    [Test]
    public async Task TheUpdatesOfASinkStayLinked()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        int linkedBefore = sourceCellSink.Updates().Node.GetListenersCopy().Count;

        sourceCellSink.UpdatesImpl.Listen(static _ => { }).Dispose();
        sourceCellSink.Send(2);

        // The coalesce adds one link to the updates of the sink, and keeps it after the send.
        await Assert.That(sourceCellSink.UpdatesImpl.Node is DemandStreamNode<int>).IsFalse();
        await Assert.That(sourceCellSink.Updates().Node.GetListenersCopy().Count - linkedBefore).IsEqualTo(1);
    }

    // Each pure stream operator unlinks after one firing of its input with no listener. This also
    // applies to a filter that drops the value, which never sends.
    [Test]
    public async Task EachPureStreamOperatorUnlinksAfterOneFiringWithNoListener()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        StreamSink<int> thirdStreamSink = Stream.CreateSink<int>();
        CellSink<int> cellSink = Cell.CreateSink(10);

        Stream<int>[] operators =
        [
            sourceStreamSink.Map(static x => x + 1),
            sourceStreamSink.Filter(static _ => true),
            sourceStreamSink.Filter(static _ => false),
            sourceStreamSink.Snapshot(cellSink),
            sourceStreamSink.Snapshot(cell: cellSink, f: static (x, y) => x + y),
            sourceStreamSink.Choose(static x => Maybe.Some(x)),
            sourceStreamSink.Choose(static _ => Maybe<int>.None),
            sourceStreamSink.Merge(secondStreamSink).Map(static _ => 0),
            sourceStreamSink.Merge(stream2: secondStreamSink, stream3: thirdStreamSink).Map(static _ => 0)
        ];

        foreach (Stream<int> stream in operators)
        {
            stream.Listen(static _ => { }).Dispose();
        }

        int linkedBefore = sourceStreamSink.Node.GetListenersCopy().Count;
        sourceStreamSink.Send(1);

        await Assert.That(linkedBefore).IsEqualTo(operators.Length);
        await Assert.That(sourceStreamSink.Node.GetListenersCopy().Count).IsEqualTo(0);
        await Assert.That(secondStreamSink.Node.GetListenersCopy().Count).IsEqualTo(0);
        await Assert.That(thirdStreamSink.Node.GetListenersCopy().Count).IsEqualTo(0);

        foreach (Stream<int> stream in operators)
        {
            await Assert.That(IsUnlinked(stream)).IsTrue();
        }
    }

    [Test]
    public async Task FilterSomeUnlinksWhenItsInputFires()
    {
        StreamSink<Maybe<int>> sourceStreamSink = Stream.CreateSink<Maybe<int>>();
        Stream<int> someStream = sourceStreamSink.FilterSome();

        someStream.Listen(static _ => { }).Dispose();
        sourceStreamSink.Send(Maybe<int>.None);

        await Assert.That(IsUnlinked(someStream)).IsTrue();
        await Assert.That(sourceStreamSink.Node.GetListenersCopy().Count).IsEqualTo(0);
    }

    // One firing unlinks a chain of stream operators. The unlink of the last unlinks the ones above it.
    [Test]
    public async Task AChainOfStreamOperatorsUnlinksAfterOneFiring()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        Stream<int> firstStream = sourceStreamSink.Map(static x => x + 1);
        Stream<int> secondStream = firstStream.Filter(static x => x > 0);
        Stream<int> thirdStream = secondStream.Map(static x => x * 2);

        thirdStream.Listen(static _ => { }).Dispose();
        sourceStreamSink.Send(1);

        await Assert.That(IsUnlinked(firstStream)).IsTrue();
        await Assert.That(IsUnlinked(secondStream)).IsTrue();
        await Assert.That(IsUnlinked(thirdStream)).IsTrue();
        await Assert.That(sourceStreamSink.Node.GetListenersCopy().Count).IsEqualTo(0);
    }

    // A map that links again in a transaction after its input fired gets that firing.
    [Test]
    public async Task AStreamMapThatLinksAgainGetsTheFiringsOfItsTransaction()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        Stream<int> doubledStream = sourceStreamSink.Map(static x => x * 2);
        List<int> received = [];
        IListener? listener = null;

        doubledStream.Listen(static _ => { }).Dispose();
        sourceStreamSink.Send(1);
        bool unlinked = IsUnlinked(doubledStream);

        Transaction.RunVoid(() =>
        {
            sourceStreamSink.Send(5);
            listener = doubledStream.Listen(received.Add);
        });

        sourceStreamSink.Send(6);
        listener?.Dispose();

        await Assert.That(unlinked).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: [10, 12], ordering: CollectionOrdering.Matching);
    }

    // A snapshot that links again reads the value of its cell at that time, also after the cell
    // changed while the snapshot was unlinked.
    [Test]
    public async Task ASnapshotThatLinksAgainReadsTheCellAsItIsNow()
    {
        StreamSink<int> ticksStreamSink = Stream.CreateSink<int>();
        CellSink<int> cellSink = Cell.CreateSink(1);
        Cell<int> doubledCell = cellSink.Map(static x => x * 2);
        Stream<int> sampledStream = ticksStreamSink.Snapshot(doubledCell);
        List<int> received = [];

        sampledStream.Listen(static _ => { }).Dispose();
        ticksStreamSink.Send(0);
        bool unlinked = IsUnlinked(sampledStream);
        cellSink.Send(4);

        using IListener listener = sampledStream.Listen(received.Add);
        ticksStreamSink.Send(0);
        cellSink.Send(5);
        ticksStreamSink.Send(0);

        await Assert.That(unlinked).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: [8, 10], ordering: CollectionOrdering.Matching);
    }

    // Listen on a cell goes through the stream of its value. After the listener goes, the next update
    // unlinks that stream, and with it the map below it.
    [Test]
    public async Task AMapThatAListenerLeftUnlinksAfterItsNextUpdate()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        Cell<int> doubledCell = sourceCellSink.Map(static x => x * 2);
        List<int> received = [];

        doubledCell.Listen(static _ => { }).Dispose();
        int linkedBefore = sourceCellSink.Updates().Node.GetListenersCopy().Count;
        sourceCellSink.Send(2);
        int linkedAfter = sourceCellSink.Updates().Node.GetListenersCopy().Count;
        bool unlinked = ((DemandStreamNode<int>)doubledCell.Updates().Node).IsUnlinked;

        using IListener listener = doubledCell.Listen(received.Add);
        sourceCellSink.Send(3);

        await Assert.That(linkedBefore - linkedAfter).IsEqualTo(1);
        await Assert.That(unlinked).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: [4, 6], ordering: CollectionOrdering.Matching);
    }

    // The lift of a list is a derivation. With no listener, it unlinks after one update of an input.
    // A read then runs the function on the inputs, one time for each change.
    [Test]
    public async Task AListLiftWithNoListenerUnlinksAndReadsItsInputs()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);
        CellSink<int> thirdCellSink = Cell.CreateSink(100);
        int calls = 0;

        Cell<int> sumCell = new Cell<int>[] { firstCellSink, secondCellSink, thirdCellSink }.Lift(values =>
        {
            calls++;

            return values.Sum();
        });

        int linkedBefore =
            firstCellSink.Updates().Node.GetListenersCopy().Count
            + secondCellSink.Updates().Node.GetListenersCopy().Count;

        sumCell.UpdatesImpl.Listen(static _ => { }).Dispose();
        firstCellSink.Send(2);
        bool unlinked = ((DemandStreamNode<int>)sumCell.Updates().Node).IsUnlinked;

        int linkedAfter =
            firstCellSink.Updates().Node.GetListenersCopy().Count
            + secondCellSink.Updates().Node.GetListenersCopy().Count;

        int callsBeforeSends = calls;
        secondCellSink.Send(20);
        thirdCellSink.Send(200);
        int callsAfterSends = calls;
        int first = sumCell.Sample();
        int second = sumCell.Sample();
        int callsAfterSamples = calls;

        await Assert.That(unlinked).IsTrue();
        await Assert.That(linkedBefore - linkedAfter).IsEqualTo(2);
        await Assert.That(callsAfterSends).IsEqualTo(callsBeforeSends);
        await Assert.That(first).IsEqualTo(222);
        await Assert.That(second).IsEqualTo(222);
        await Assert.That(callsAfterSamples).IsEqualTo(callsAfterSends + 1);
    }

    // A list lift that links again takes its value from its inputs, and then gets each change.
    [Test]
    public async Task AListLiftLinksAgainWithItsValueAndItsChanges()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(2);

        Cell<int> productCell =
            new Cell<int>[] { firstCellSink, secondCellSink }.Lift(static values => values[0] * values[1]);

        List<int> received = [];

        productCell.UpdatesImpl.Listen(static _ => { }).Dispose();
        firstCellSink.Send(3);
        secondCellSink.Send(4);

        using IListener listener = productCell.UpdatesImpl.Listen(received.Add);
        int afterLink = productCell.Sample();
        firstCellSink.Send(5);

        await Assert.That(afterLink).IsEqualTo(12);
        await Assert.That(received).IsEquivalentTo(expected: [20], ordering: CollectionOrdering.Matching);
        await Assert.That(productCell.Sample()).IsEqualTo(20);
    }

    // A lift of no cells has no input to link. It keeps the value of the function.
    [Test]
    public async Task AListLiftOfNoCellsGivesTheValueOfTheFunction()
    {
        Cell<int> noneCell = Array.Empty<Cell<int>>().Lift(static values => values.Count + 7);
        List<int> received = [];

        using IListener listener = noneCell.Listen(received.Add);

        await Assert.That(noneCell.Sample()).IsEqualTo(7);
        await Assert.That(received).IsEquivalentTo(expected: [7], ordering: CollectionOrdering.Matching);
    }

    // A switch of streams with no listener unlinks from its inner stream and its outer cell after one
    // firing of the inner stream.
    [Test]
    public async Task ASwitchOfStreamsWithNoListenerUnlinks()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> outerCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        Stream<int> switchedStream = outerCellSink.SwitchS();

        switchedStream.Listen(static _ => { }).Dispose();
        int outerBefore = outerCellSink.Updates().Node.GetListenersCopy().Count;
        firstStreamSink.Send(1);

        await Assert.That(IsUnlinked(switchedStream)).IsTrue();
        await Assert.That(firstStreamSink.Node.GetListenersCopy().Count).IsEqualTo(0);
        await Assert.That(outerBefore - outerCellSink.Updates().Node.GetListenersCopy().Count).IsEqualTo(1);
    }

    // A switch that links again selects the stream that the outer cell holds then, also after the
    // outer cell changed while the switch was unlinked.
    [Test]
    public async Task ASwitchOfStreamsThatLinksAgainSelectsTheStreamOfNow()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> outerCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        Stream<int> switchedStream = outerCellSink.SwitchS();
        List<int> received = [];

        switchedStream.Listen(static _ => { }).Dispose();
        firstStreamSink.Send(1);
        outerCellSink.Send(secondStreamSink);

        using IListener listener = switchedStream.Listen(received.Add);
        firstStreamSink.Send(2);
        secondStreamSink.Send(3);
        outerCellSink.Send(firstStreamSink);
        firstStreamSink.Send(4);

        await Assert.That(received).IsEquivalentTo(expected: [3, 4], ordering: CollectionOrdering.Matching);
    }

    // The inner stream fires with no listener, which queues the unlink. In the same transaction, the
    // outer cell selects a new stream, which queues the selection after the unlink. The selection must
    // not link the new stream to the unlinked switch.
    [Test]
    public async Task ASelectionAfterTheUnlinkInOneTransactionLinksNothing()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> outerCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        Stream<int> switchedStream = outerCellSink.SwitchS();

        switchedStream.Listen(static _ => { }).Dispose();

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(1);
            outerCellSink.Send(secondStreamSink);
        });

        await Assert.That(IsUnlinked(switchedStream)).IsTrue();
        await Assert.That(firstStreamSink.Node.GetListenersCopy().Count).IsEqualTo(0);
        await Assert.That(secondStreamSink.Node.GetListenersCopy().Count).IsEqualTo(0);
    }

    // The switch selects the updates of a cell that nothing listens to, in a transaction that also
    // changes the source of that cell. The cell must then hold the value of this transaction, in each
    // sequence of the two sends. A cell that disconnected before links again at the selection. A cell
    // that is linked fires with no listener before the selection, which queues its unlink before the
    // commit of the selection. The pin must stop that unlink.
    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task ASelectionOfACellWithNoListenerGivesTheCellTheValueOfItsTransaction(
        bool disconnectedBefore,
        bool sourceFirst)
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        Cell<int> mappedCell = sourceCellSink.Map(static x => x * 10);
        Stream<int> updatesStream = mappedCell.Updates();
        CellSink<Stream<int>> outerCellSink = Cell.CreateSink(Stream.Never<int>());
        List<int> received = [];
        using IListener listener = outerCellSink.SwitchS().Listen(received.Add);

        if (disconnectedBefore)
        {
            sourceCellSink.Send(2);
        }

        bool unlinkedBefore = IsUnlinked(updatesStream);

        Transaction.RunVoid(() =>
        {
            if (sourceFirst)
            {
                sourceCellSink.Send(3);
            }

            outerCellSink.Send(updatesStream);

            if (!sourceFirst)
            {
                sourceCellSink.Send(3);
            }
        });

        int afterTheSelection = mappedCell.Sample();
        sourceCellSink.Send(4);

        await Assert.That(unlinkedBefore).IsEqualTo(disconnectedBefore);
        await Assert.That(afterTheSelection).IsEqualTo(30);
        await Assert.That(mappedCell.Sample()).IsEqualTo(40);
        await Assert.That(received).IsEquivalentTo(expected: [40], ordering: CollectionOrdering.Matching);
    }

    // The same for a stream whose source fires in the transaction of the selection. The link must
    // queue nothing after the drain. Otherwise, the transaction throws after its values committed, and
    // its posts do not run.
    [Test]
    public async Task ASelectionOfADisconnectedStreamKeepsTheWorkOfItsTransaction()
    {
        StreamSink<int> triggerStreamSink = Stream.CreateSink<int>();
        Stream<int> sourceStream = triggerStreamSink.Map(static x => x + 1);
        using IListener keepListener = sourceStream.Listen(static _ => { });
        Cell<int> heldCell = sourceStream.Hold(0);
        Stream<int> mappedStream = sourceStream.Map(static x => x * 2);
        CellSink<Stream<int>> outerCellSink = Cell.CreateSink(Stream.Never<int>());
        List<int> received = [];
        using IListener listener = outerCellSink.SwitchS().Listen(received.Add);
        List<int> deferred = [];
        using IListener deferredListener = Operational.Defer(sourceStream).Listen(deferred.Add);
        bool posted = false;

        triggerStreamSink.Send(1);
        bool unlinkedBefore = IsUnlinked(mappedStream);
        deferred.Clear();

        Transaction.RunVoid(() =>
        {
            outerCellSink.Send(mappedStream);
            triggerStreamSink.Send(2);
            Transaction.Post(() => posted = true);
        });

        int heldAfterTheSelection = heldCell.Sample();
        triggerStreamSink.Send(3);

        await Assert.That(unlinkedBefore).IsTrue();
        await Assert.That(heldAfterTheSelection).IsEqualTo(3);
        await Assert.That(posted).IsTrue();
        await Assert.That(deferred).IsEquivalentTo(expected: [3, 4], ordering: CollectionOrdering.Matching);
        await Assert.That(received).IsEquivalentTo(expected: [8], ordering: CollectionOrdering.Matching);
    }

    // The link of a selection runs the function of a cell that disconnected. A function that throws
    // there must fail the full transaction. Each cell then keeps its value, no post runs, and the
    // switch keeps its stream.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASelectionWhoseLinkThrowsFailsItsTransactionAsAWhole(bool sourceFirst)
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        Cell<int> mappedCell = sourceCellSink.Map(static x => 10 / x);
        Stream<int> updatesStream = mappedCell.Updates();
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> outerCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        List<int> received = [];
        using IListener listener = outerCellSink.SwitchS().Listen(received.Add);
        bool posted = false;
        bool threw = false;

        sourceCellSink.Send(2);
        int sourceAfterTheFailure = 0;

        try
        {
            Transaction.RunVoid(() =>
            {
                if (sourceFirst)
                {
                    sourceCellSink.Send(0);
                }

                outerCellSink.Send(updatesStream);

                if (!sourceFirst)
                {
                    sourceCellSink.Send(0);
                }

                Transaction.Post(() => posted = true);
            });
        }
        catch (DivideByZeroException)
        {
            threw = true;
            sourceAfterTheFailure = sourceCellSink.Sample();
        }

        firstStreamSink.Send(7);

        // The selection that threw added no pin. Thus, the cell disconnects again when nothing listens.
        updatesStream.Listen(static _ => { }).Dispose();
        sourceCellSink.Send(5);

        await Assert.That(threw).IsTrue();
        await Assert.That(sourceAfterTheFailure).IsEqualTo(2);
        await Assert.That(ReferenceEquals(objA: outerCellSink.Sample(), objB: firstStreamSink)).IsTrue();
        await Assert.That(posted).IsFalse();
        await Assert.That(received).IsEquivalentTo(expected: [7], ordering: CollectionOrdering.Matching);
        await Assert.That(IsUnlinked(updatesStream)).IsTrue();
        await Assert.That(mappedCell.Sample()).IsEqualTo(2);
    }

    // The pin links the inputs of a cell that disconnected, which runs the function of the cell on
    // the committed value of its source. A function that throws there must add no pin. Thus, the cell
    // disconnects again when it fires with no listener.
    [Test]
    public async Task ASelectionWhoseLinkOfTheInputsThrowsLeavesNoPin()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        Cell<int> mappedCell = sourceCellSink.Map(static x => 10 / x);
        Stream<int> updatesStream = mappedCell.Updates();
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> outerCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        using IListener listener = outerCellSink.SwitchS().Listen(static _ => { });
        bool threw = false;

        sourceCellSink.Send(2);
        sourceCellSink.Send(0);

        try
        {
            outerCellSink.Send(updatesStream);
        }
        catch (DivideByZeroException)
        {
            threw = true;
        }

        sourceCellSink.Send(4);
        updatesStream.Listen(static _ => { }).Dispose();
        sourceCellSink.Send(5);

        await Assert.That(threw).IsTrue();
        await Assert.That(ReferenceEquals(objA: outerCellSink.Sample(), objB: firstStreamSink)).IsTrue();
        await Assert.That(IsUnlinked(updatesStream)).IsTrue();
        await Assert.That(mappedCell.Sample()).IsEqualTo(2);
    }

    // The new stream can fire after its selection in the same transaction. The output must get the
    // firings of that transaction from the previous stream only.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASelectedStreamSendsNothingInTheTransactionOfItsSelection(bool selectionFirst)
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Stream<int> secondStream = streamSink.Map(static x => x + 1).Map(static x => x + 1).Map(static x => x + 1);
        CellSink<Stream<int>> outerCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        List<int> received = [];
        using IListener listener = outerCellSink.SwitchS().Listen(received.Add);

        Transaction.RunVoid(() =>
        {
            if (selectionFirst)
            {
                outerCellSink.Send(secondStream);
            }

            streamSink.Send(1);
            firstStreamSink.Send(7);

            if (!selectionFirst)
            {
                outerCellSink.Send(secondStream);
            }
        });

        streamSink.Send(10);
        firstStreamSink.Send(8);

        await Assert.That(received).IsEquivalentTo(expected: [7, 13], ordering: CollectionOrdering.Matching);
    }

    // A transaction that fails in the drain, after the selection pinned the new stream, removes the
    // pin. The switch keeps the previous stream, and the new stream disconnects when it fires with no
    // listener.
    [Test]
    public async Task ASelectionInATransactionThatFailsKeepsThePreviousStream()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        Stream<int> secondStream = sourceStreamSink.Map(static x => x + 1);
        StreamSink<int> failingStreamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> outerCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        List<int> received = [];
        using IListener listener = outerCellSink.SwitchS().Listen(received.Add);

        using IListener throwerListener = failingStreamSink.Map(static x => x + 1)
            .Map(static x => x + 1)
            .Map(static x => x + 1)
            .Listen(static _ => throw new InvalidOperationException("fail"));

        bool threw = false;

        try
        {
            Transaction.RunVoid(() =>
            {
                outerCellSink.Send(secondStream);
                failingStreamSink.Send(1);
            });
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }

        sourceStreamSink.Send(1);
        firstStreamSink.Send(2);

        await Assert.That(threw).IsTrue();
        await Assert.That(ReferenceEquals(objA: outerCellSink.Sample(), objB: firstStreamSink)).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
        await Assert.That(IsUnlinked(secondStream)).IsTrue();
        await Assert.That(sourceStreamSink.Node.GetListenersCopy().Count).IsEqualTo(0);
    }

    // The pin of a selection stops at the commit. The new stream then has one link, which is the link
    // into the output. A stream that the switch leaves disconnects when it fires with no listener.
    [Test]
    public async Task ASelectionLeavesOneLinkAndNoPinOnTheNewStream()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        Stream<int> secondStream = sourceStreamSink.Map(static x => x + 1);
        CellSink<Stream<int>> outerCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        using IListener listener = outerCellSink.SwitchS().Listen(static _ => { });

        outerCellSink.Send(secondStream);
        int linksOfTheFirst = firstStreamSink.Node.GetListenersCopy().Count;
        int linksOfTheSecond = secondStream.Node.GetListenersCopy().Count;
        outerCellSink.Send(firstStreamSink);
        sourceStreamSink.Send(1);

        await Assert.That(linksOfTheFirst).IsEqualTo(0);
        await Assert.That(linksOfTheSecond).IsEqualTo(1);
        await Assert.That(IsUnlinked(secondStream)).IsTrue();
    }

    // A later selection of the transaction makes a cycle, and its link throws. The transaction then
    // discards that selection, and the discard removes its pin. The earlier selection removed its pin
    // at its link, and its undo adds no pin. Thus, each new stream disconnects when it fires with no
    // listener.
    [Test]
    public async Task ASelectionWhoseLinkMakesACycleLeavesNoPin()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        Stream<int> secondStream = sourceStreamSink.Map(static x => x + 1);
        CellSink<Stream<int>> outerCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        CellSink<Stream<int>> cyclicOuterCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        Stream<int> cyclicOutputStream = cyclicOuterCellSink.SwitchS();
        Stream<int> cyclicStream = cyclicOutputStream.Map(static x => x + 100);
        using IListener listener = outerCellSink.SwitchS().Listen(static _ => { });
        using IListener cyclicListener = cyclicOutputStream.Listen(static _ => { });
        bool threw = false;

        try
        {
            Transaction.RunVoid(() =>
            {
                outerCellSink.Send(secondStream);
                cyclicOuterCellSink.Send(cyclicStream);
            });
        }
        catch (DependencyCycleException)
        {
            threw = true;
        }

        sourceStreamSink.Send(1);
        firstStreamSink.Send(2);

        await Assert.That(threw).IsTrue();
        await Assert.That(IsUnlinked(secondStream)).IsTrue();
        await Assert.That(IsUnlinked(cyclicStream)).IsTrue();
    }

    // The link of the second selection throws. The link of the third selection does not run, and the
    // transaction discards it. The discard removes the pin of its new stream. Thus, that stream
    // disconnects when it fires with no listener.
    [Test]
    public async Task ASelectionAfterALinkThatThrowsLeavesNoPin()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        Stream<int> secondStream = sourceStreamSink.Map(static x => x + 1);
        Stream<int> thirdStream = sourceStreamSink.Map(static x => x + 2);
        CellSink<Stream<int>> outerCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        CellSink<Stream<int>> cyclicOuterCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        CellSink<Stream<int>> lastOuterCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        Stream<int> cyclicOutputStream = cyclicOuterCellSink.SwitchS();
        using IListener listener = outerCellSink.SwitchS().Listen(static _ => { });
        using IListener cyclicListener = cyclicOutputStream.Listen(static _ => { });
        using IListener lastListener = lastOuterCellSink.SwitchS().Listen(static _ => { });
        bool threw = false;

        try
        {
            Transaction.RunVoid(() =>
            {
                outerCellSink.Send(secondStream);
                cyclicOuterCellSink.Send(cyclicOutputStream.Map(static x => x + 100));
                lastOuterCellSink.Send(thirdStream);
            });
        }
        catch (DependencyCycleException)
        {
            threw = true;
        }

        sourceStreamSink.Send(1);

        await Assert.That(threw).IsTrue();
        await Assert.That(ReferenceEquals(objA: lastOuterCellSink.Sample(), objB: firstStreamSink)).IsTrue();
        await Assert.That(IsUnlinked(thirdStream)).IsTrue();
    }

    // A merge of item streams pins each new stream of its list until its link, as a switch does. An
    // earlier merge removes its pins at its link, and its undo adds none. The later merge makes a
    // cycle, and the discard of its list removes its pins. Thus, each new stream disconnects when it
    // fires with no listener.
    [Test]
    public async Task AListWhoseLinkMakesACycleLeavesNoPin()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        Stream<int> secondStream = sourceStreamSink.Map(static x => x + 1);

        CellSink<IReadOnlyList<Stream<int>>> listCellSink =
            Cell.CreateSink<IReadOnlyList<Stream<int>>>([firstStreamSink]);

        CellSink<IReadOnlyList<Stream<int>>> cyclicListCellSink =
            Cell.CreateSink<IReadOnlyList<Stream<int>>>([firstStreamSink]);

        Stream<int> cyclicOutputStream = cyclicListCellSink.OrElseStreams(static stream => stream);
        Stream<int> cyclicStream = cyclicOutputStream.Map(static x => x + 100);
        using IListener listener = listCellSink.OrElseStreams(static stream => stream).Listen(static _ => { });
        using IListener cyclicListener = cyclicOutputStream.Listen(static _ => { });
        bool threw = false;

        try
        {
            Transaction.RunVoid(() =>
            {
                listCellSink.Send([secondStream]);
                cyclicListCellSink.Send([cyclicStream]);
            });
        }
        catch (DependencyCycleException)
        {
            threw = true;
        }

        sourceStreamSink.Send(1);
        firstStreamSink.Send(2);

        await Assert.That(threw).IsTrue();
        await Assert.That(IsUnlinked(secondStream)).IsTrue();
        await Assert.That(IsUnlinked(cyclicStream)).IsTrue();
    }

    // The link of a switch throws, thus the link of the merge after it does not run. The transaction
    // discards the list, and the discard removes the pin of its new stream. Thus, that stream
    // disconnects when it fires with no listener.
    [Test]
    public async Task AListAfterALinkThatThrowsLeavesNoPin()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        Stream<int> thirdStream = sourceStreamSink.Map(static x => x + 2);
        CellSink<Stream<int>> cyclicOuterCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);

        CellSink<IReadOnlyList<Stream<int>>> lastListCellSink =
            Cell.CreateSink<IReadOnlyList<Stream<int>>>([firstStreamSink]);

        Stream<int> cyclicOutputStream = cyclicOuterCellSink.SwitchS();
        using IListener cyclicListener = cyclicOutputStream.Listen(static _ => { });
        using IListener lastListener = lastListCellSink.OrElseStreams(static stream => stream).Listen(static _ => { });
        bool threw = false;

        try
        {
            Transaction.RunVoid(() =>
            {
                cyclicOuterCellSink.Send(cyclicOutputStream.Map(static x => x + 100));
                lastListCellSink.Send([thirdStream]);
            });
        }
        catch (DependencyCycleException)
        {
            threw = true;
        }

        sourceStreamSink.Send(1);

        await Assert.That(threw).IsTrue();
        await Assert.That(ReferenceEquals(objA: lastListCellSink.Sample()[0], objB: firstStreamSink)).IsTrue();
        await Assert.That(IsUnlinked(thirdStream)).IsTrue();
    }

    // The selection links the output in the last phase, and not in the drain. The new stream here
    // has a higher rank than the output. Thus, the link increases the rank of the output and of the
    // merge after it. In the drain, the merge can be in the middle of its entries at that time. The
    // change of rank then loses their sequence, and the merge sent 62 and then 826. The graph is
    // from a seed of a random test, and its ranks cause the condition.
    [Test]
    public async Task ASelectionOfAStreamOfHigherRankDoesNotFireAMergeAfterTheSwitchTwoTimes()
    {
        StreamSink<int> zerothStreamSink = Stream.CreateSink<int>();
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        StreamSink<int> thirdStreamSink = Stream.CreateSink<int>();

        Stream<int> threeStream =
            firstStreamSink.Merge(stream2: secondStreamSink, stream3: zerothStreamSink)
                .Map(static p => Sum(a: p.Item1, b: p.Item2, c: p.Item3));

        Stream<int> twoStream = thirdStreamSink.Merge(stream2: firstStreamSink, f: static (x, y) => (x + 2 * y) % 1009);
        Stream<int> mappedStream = threeStream.Map(static x => (x * 3 + 1) % 1009);

        Stream<int> highStream =
            new List<Stream<int>> { threeStream, thirdStreamSink, twoStream, thirdStreamSink }.OrElse();

        Cell<int> sumCell = twoStream.Accum(initialState: 0, f: static (x, s) => (s + x) % 1009);
        Stream<int>[] pool = [firstStreamSink, threeStream, highStream];
        Stream<int> switchedStream = sumCell.Map(v => pool[v % pool.Length]).SwitchS();

        Stream<int> otherStream = thirdStreamSink.Filter(static x => x % 2 != 0)
            .Merge(stream2: thirdStreamSink, stream3: zerothStreamSink)
            .Map(static p => Sum(a: p.Item1, b: p.Item2, c: p.Item3));

        Stream<int> mergedStream =
            new List<Stream<int>>
            {
                twoStream,
                mappedStream,
                thirdStreamSink,
                switchedStream,
                otherStream
            }.OrElse();

        List<int> received = [];
        IListener? listener = null;

        Transaction.RunVoid(() =>
        {
            thirdStreamSink.Send(16);
            firstStreamSink.Send(23);
            zerothStreamSink.Send(34);
            listener = mergedStream.Listen(received.Add);
        });

        listener?.Dispose();

        await Assert.That(received).IsEquivalentTo(expected: [62], ordering: CollectionOrdering.Matching);
    }

    // A switch of cells is a derivation. With no listener, it unlinks from the outer cell and from
    // the selection after one value. A read then selects from the outer cell as it is now.
    // The initial value of a new switch is such a value. Thus, the counts are from before the switch.
    [Test]
    public async Task ASwitchOfCellsWithNoListenerUnlinksAndReadsTheSelectionOfNow()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);
        CellSink<Cell<int>> outerCellSink = Cell.CreateSink<Cell<int>>(firstCellSink);
        int outerBefore = outerCellSink.Updates().Node.GetListenersCopy().Count;
        int firstBefore = firstCellSink.Updates().Node.GetListenersCopy().Count;
        Cell<int> switchedCell = outerCellSink.SwitchC();

        IListener listener = switchedCell.Updates().Listen(static _ => { });
        int outerLinked = outerCellSink.Updates().Node.GetListenersCopy().Count;
        int firstLinked = firstCellSink.Updates().Node.GetListenersCopy().Count;
        listener.Dispose();
        firstCellSink.Send(2);
        bool unlinked = ((DemandStreamNode<int>)switchedCell.Updates().Node).IsUnlinked;
        int outerAfter = outerCellSink.Updates().Node.GetListenersCopy().Count;
        int firstAfter = firstCellSink.Updates().Node.GetListenersCopy().Count;

        int afterFirst = switchedCell.Sample();
        outerCellSink.Send(secondCellSink);
        secondCellSink.Send(20);
        int afterSecond = switchedCell.Sample();

        await Assert.That(unlinked).IsTrue();
        await Assert.That(outerLinked - outerBefore).IsEqualTo(1);
        await Assert.That(firstLinked - firstBefore).IsEqualTo(1);
        await Assert.That(outerAfter).IsEqualTo(outerBefore);
        await Assert.That(firstAfter).IsEqualTo(firstBefore);
        await Assert.That(afterFirst).IsEqualTo(2);
        await Assert.That(afterSecond).IsEqualTo(20);
    }

    // A switch of cells that links again has the value of the cell that the outer cell holds now.
    // Then it gets each change of that cell only. The link again gives no update of its own.
    [Test]
    public async Task ASwitchOfCellsThatLinksAgainSelectsTheCellOfNow()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);
        CellSink<Cell<int>> outerCellSink = Cell.CreateSink<Cell<int>>(firstCellSink);
        Cell<int> switchedCell = outerCellSink.SwitchC();
        List<int> received = [];

        switchedCell.Updates().Listen(static _ => { }).Dispose();
        firstCellSink.Send(2);
        outerCellSink.Send(secondCellSink);

        using IListener listener = switchedCell.Updates().Listen(received.Add);
        int afterLink = switchedCell.Sample();
        firstCellSink.Send(3);
        secondCellSink.Send(30);
        outerCellSink.Send(firstCellSink);
        firstCellSink.Send(4);

        await Assert.That(afterLink).IsEqualTo(10);
        await Assert.That(received).IsEquivalentTo(expected: [30, 3, 4], ordering: CollectionOrdering.Matching);
        await Assert.That(switchedCell.Sample()).IsEqualTo(4);
    }

    // The selection fires with no listener, which queues the unlink, and the outer cell selects a new
    // cell in the same transaction. That selection must not keep a link to the unlinked switch.
    [Test]
    public async Task ASwitchOfCellsKeepsNoLinkFromASelectionInTheTransactionOfTheUnlink()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);
        CellSink<Cell<int>> outerCellSink = Cell.CreateSink<Cell<int>>(firstCellSink);
        Cell<int> switchedCell = outerCellSink.SwitchC();
        int secondBefore = secondCellSink.Updates().Node.GetListenersCopy().Count;

        switchedCell.Updates().Listen(static _ => { }).Dispose();

        Transaction.RunVoid(() =>
        {
            firstCellSink.Send(2);
            outerCellSink.Send(secondCellSink);
        });

        await Assert.That(((DemandStreamNode<int>)switchedCell.Updates().Node).IsUnlinked).IsTrue();
        await Assert.That(secondCellSink.Updates().Node.GetListenersCopy().Count).IsEqualTo(secondBefore);
        await Assert.That(switchedCell.Sample()).IsEqualTo(10);
    }

    // SwitchB uses the same switch as SwitchC. A behavior has no updates of its own, thus a snapshot
    // reads it.
    [Test]
    public async Task ASwitchOfBehaviorsWithNoListenerReadsTheSelectionOfNow()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);
        CellSink<Behavior<int>> outerCellSink = Cell.CreateSink(firstCellSink.AsBehavior());
        Behavior<int> switchedBehavior = outerCellSink.SwitchB();

        switchedBehavior.Updates().Listen(static _ => { }).Dispose();
        firstCellSink.Send(2);
        bool unlinked = ((DemandStreamNode<int>)switchedBehavior.Updates().Node).IsUnlinked;
        outerCellSink.Send(secondCellSink.AsBehavior());
        secondCellSink.Send(20);

        await Assert.That(unlinked).IsTrue();
        await Assert.That(switchedBehavior.Sample()).IsEqualTo(20);
    }

    // A listen in a transaction that fails stays, as each link that the body made does. Thus, a
    // switch that links again in that transaction must keep its new selection.
    [Test]
    public async Task ASwitchOfCellsThatLinksAgainInAFailedTransactionFollowsItsSelection()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<Cell<int>> outerCellSink = Cell.CreateSink<Cell<int>>(firstCellSink);
        Cell<int> switchedCell = outerCellSink.SwitchC();
        List<int> received = [];
        IListener? listener = null;

        switchedCell.Updates().Listen(static _ => { }).Dispose();
        firstCellSink.Send(2);

        try
        {
            Transaction.RunVoid(() =>
            {
                listener = switchedCell.Updates().Listen(received.Add);
                throw new InvalidOperationException("fail");
            });
        }
        catch (InvalidOperationException)
        {
        }

        firstCellSink.Send(3);
        listener?.Dispose();

        await Assert.That(received).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
    }

    // The same for a switch of streams, which selects again at rank zero.
    [Test]
    public async Task ASwitchOfStreamsThatLinksAgainInAFailedTransactionFollowsItsSelection()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> outerCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        Stream<int> switchedStream = outerCellSink.SwitchS();
        List<int> received = [];
        IListener? listener = null;

        switchedStream.Listen(static _ => { }).Dispose();
        firstStreamSink.Send(1);

        try
        {
            Transaction.RunVoid(() =>
            {
                listener = switchedStream.Listen(received.Add);
                throw new InvalidOperationException("fail");
            });
        }
        catch (InvalidOperationException)
        {
        }

        firstStreamSink.Send(2);
        listener?.Dispose();

        await Assert.That(received).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
    }

    // A map that unlinks keeps its committed value for the version of its source. Thus, a read does
    // not run the function again. Otherwise, a function that makes a cell makes a second cell.
    [Test]
    public async Task AMapThatUnlinksKeepsTheValueOfItsFunction()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        int calls = 0;

        Cell<int> mappedCell = sourceCellSink.Map(v =>
        {
            calls++;
            return v * 10;
        });

        mappedCell.Updates().Listen(static _ => { }).Dispose();
        sourceCellSink.Send(2);
        int callsAfterUnlink = calls;
        int first = mappedCell.Sample();
        int second = mappedCell.Sample();

        await Assert.That(((DemandStreamNode<int>)mappedCell.Updates().Node).IsUnlinked).IsTrue();
        await Assert.That(first).IsEqualTo(20);
        await Assert.That(second).IsEqualTo(20);
        await Assert.That(calls).IsEqualTo(callsAfterUnlink);
    }

    // A lazy sample reads the committed value of its cell. An unlinked cell calculates this value
    // from its inputs. Each type of derived cell must give the value of a copy with a listener.
    // The test sends into each input alone, because an input that the check of updates does not read
    // gives the previous value.
    [Test]
    public async Task ALazySampleOfAnUnlinkedCellGivesTheValueOfACopyWithAListener()
    {
        CellSink<int>[] s = [.. Enumerable.Range(start: 1, count: 8).Select(static i => Cell.CreateSink(i))];
        Cell<int>[] inputs = [.. s];
        CellSink<Cell<int>> outerCellSink = Cell.CreateSink<Cell<int>>(s[0]);

        Func<Cell<int>>[] kinds =
        [
            () => s[0].Map(static a => a * 3),
            () => s[0].Map(static a => a + 1).Map(static a => a * 2),
            () => s[0].Lift(cell2: s[1], f: static (a, b) => a + 2 * b),
            () => s[0].Lift(cell2: s[1], cell3: s[2], f: static (a, b, c) => a + 2 * b + 3 * c),
            () => s[0].Lift(
                cell2: s[1],
                cell3: s[2],
                cell4: s[3],
                f: static (a, b, c, d) => a + 2 * b + 3 * c + 4 * d),
            () => s[0].Lift(
                cell2: s[1],
                cell3: s[2],
                cell4: s[3],
                cell5: s[4],
                f: static (a, b, c, d, e) => a + 2 * b + 3 * c + 4 * d + 5 * e),
            () => s[0].Lift(
                cell2: s[1],
                cell3: s[2],
                cell4: s[3],
                cell5: s[4],
                cell6: s[5],
                f: static (a, b, c, d, e, f) => a + 2 * b + 3 * c + 4 * d + 5 * e + 6 * f),
            () => s[0].Lift(
                cell2: s[1],
                cell3: s[2],
                cell4: s[3],
                cell5: s[4],
                cell6: s[5],
                cell7: s[6],
                f: static (a, b, c, d, e, f, g) =>
                    a + 2 * b + 3 * c + 4 * d + 5 * e + 6 * f + 7 * g),
            () => s[0].Lift(
                cell2: s[1],
                cell3: s[2],
                cell4: s[3],
                cell5: s[4],
                cell6: s[5],
                cell7: s[6],
                cell8: s[7],
                f: static (a, b, c, d, e, f, g, h) =>
                    a + 2 * b + 3 * c + 4 * d + 5 * e + 6 * f + 7 * g + 8 * h),
            () => inputs.Lift(static values => values.Select(static (v, i) => (i + 1) * v).Sum()),
            outerCellSink.SwitchC,
            () => outerCellSink.SwitchC().Map(static a => a - 1)
        ];

        Cell<int>[] listened = [.. kinds.Select(static k => k())];
        Cell<int>[] unlistened = [.. kinds.Select(static k => k())];
        List<IListener> listeners = [.. listened.Select(static cell => cell.UpdatesImpl.Listen(static _ => { }))];

        foreach (Cell<int> cell in unlistened)
        {
            cell.UpdatesImpl.Listen(static _ => { }).Dispose();
        }

        for (int i = 0; i < s.Length; i++)
        {
            s[i].Send(i + 11);
        }

        bool unlinkedBefore = unlistened.All(static cell => ((DemandStreamNode<int>)cell.Updates().Node).IsUnlinked);

        Action[] rounds =
        [
            .. Enumerable.Range(start: 0, count: s.Length).Select(i => (Action)(() => s[i].Send(100 * (i + 1)))),
            () => outerCellSink.Send(s[1]),
            () =>
            {
                outerCellSink.Send(s[2]);
                s[2].Send(999);
            }
        ];

        LazySample<int>[][] lazies =
        [
            .. rounds.Select(send => Transaction.Run(() =>
            {
                send();
                return listened.Concat(unlistened).Select(static cell => cell.SampleLazy()).ToArray();
            }))
        ];

        int[] expected = [.. lazies.SelectMany(l => l.Take(kinds.Length)).Select(static l => l.Force())];
        int[] actual = [.. lazies.SelectMany(l => l.Skip(kinds.Length)).Select(static l => l.Force())];

        bool unlinkedAfter = unlistened.All(static cell => ((DemandStreamNode<int>)cell.Updates().Node).IsUnlinked);
        int[] sampledAfter = [.. unlistened.Select(static cell => cell.Sample())];
        int[] listenedAfter = [.. listened.Select(static cell => cell.Sample())];

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }

        await Assert.That(unlinkedBefore).IsTrue();
        await Assert.That(unlinkedAfter).IsTrue();
        await Assert.That(actual).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
        await Assert.That(sampledAfter).IsEquivalentTo(expected: listenedAfter, ordering: CollectionOrdering.Matching);
    }

    // The function of a derived cell runs when the first listener links the cell again. A function
    // that throws there fails the listen, and the caller gets no listener to dispose. Before, the
    // target of that listen stayed in the set of the node. No subsequent listen was then the first
    // one, and the node did not link its inputs again. Each listener got a first value and no
    // update after it. Sample stayed correct, which hid the defect.
    [Test]
    [Arguments("map")]
    [Arguments("lift")]
    [Arguments("updates of a map")]
    public async Task AListenThatFailsInTheFunctionOfACellLeavesTheCellAbleToLinkAgain(string shape)
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        CellSink<int> otherCellSink = Cell.CreateSink(0);

        Cell<int> derivedCell =
            shape == "lift"
                ? sourceCellSink.Lift(cell2: otherCellSink, f: static (x, y) => 100 / x + y)
                : sourceCellSink.Map(static x => 100 / x);

        Func<Action<int>, IListener> listen =
            shape == "updates of a map"
                ? derivedCell.Updates().Listen
                : derivedCell.Listen;

        // The cell has no listener, thus it is not linked, and the zero commits.
        sourceCellSink.Send(2);
        sourceCellSink.Send(0);

        await Assert.That(() => listen(static _ => { })).ThrowsExactly<DivideByZeroException>();

        int targetsAfterTheFailure = derivedCell.Updates().Node.GetListenersCopy().Count;
        sourceCellSink.Send(5);
        List<int> got = [];

        using IListener listener = listen(got.Add);
        sourceCellSink.Send(10);
        sourceCellSink.Send(20);

        int[] expected = shape == "updates of a map" ? [10, 5] : [20, 10, 5];

        await Assert.That(targetsAfterTheFailure).IsEqualTo(0);
        await Assert.That(got).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
        await Assert.That(derivedCell.Sample()).IsEqualTo(5);
    }

    // A stream with no owner sets its flag to linked, and then links its inputs again. When an input
    // is the stream of a derived cell, that link runs the function of the cell, which can throw
    // there. Before, the flag then stayed at linked, with links to some inputs or to none. Each
    // subsequent listen was a first listen, but the stream did not link its inputs again. Thus, a
    // listener got no value from the inputs that the failure left out.
    [Test]
    [Arguments("merge, the cell first")]
    [Arguments("merge, the cell second")]
    [Arguments("filter")]
    public async Task AListenThatFailsInTheLinkOfAnInputLeavesTheStreamAbleToLinkAgain(string shape)
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        Cell<int> derivedCell = sourceCellSink.Map(static x => 100 / x);
        StreamSink<int> plainStreamSink = Stream.CreateSink<int>();

        Stream<int> stream =
            shape switch
            {
                "merge, the cell first" => derivedCell.Updates().OrElse(plainStreamSink),
                "merge, the cell second" => plainStreamSink.OrElse(derivedCell.Updates()),
                _ => derivedCell.Updates().Filter(static _ => true)
            };

        // The stream and the updates of the cell unlink at the first firing with no listener. Thus,
        // the zero commits, and the next listen links them again.
        sourceCellSink.Send(2);
        sourceCellSink.Send(0);
        bool unlinkedBefore = IsUnlinked(stream) && IsUnlinked(derivedCell.Updates());

        await Assert.That(() => stream.Listen(static _ => { })).ThrowsExactly<DivideByZeroException>();

        bool unlinkedAfter = IsUnlinked(stream) && IsUnlinked(derivedCell.Updates());
        int linksOfThePlainStream = plainStreamSink.Node.GetListenersCopy().Count;
        sourceCellSink.Send(5);
        List<int> got = [];

        using IListener listener = stream.Listen(got.Add);
        plainStreamSink.Send(7);
        sourceCellSink.Send(10);

        int[] expected = shape == "filter" ? [10] : [7, 10];

        await Assert.That(unlinkedBefore).IsTrue();
        await Assert.That(unlinkedAfter).IsTrue();
        await Assert.That(linksOfThePlainStream).IsEqualTo(0);
        await Assert.That(got).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    // An operator links to its input and attaches that link in one transaction. A send on a different
    // thread between the two unlinks a demand node before it has an attached link. The node then
    // stays linked with no listener. A node throws if it attaches with no transaction open. Thus, this
    // test fails for each operator that links and attaches in two transactions. Each Snapshot reaches
    // a different overload of SnapshotImpl. Once, Split, and Defer have a node that does not unlink,
    // and they keep the same rule.
    [Test]
    [Arguments("Map", 20)]
    [Arguments("MapTo", 7)]
    [Arguments("Filter", 2)]
    [Arguments("FilterSome", 2)]
    [Arguments("Choose", 3)]
    [Arguments("Gate", 2)]
    [Arguments("Snapshot", 1)]
    [Arguments("Snapshot1", 3)]
    [Arguments("Snapshot2", 4)]
    [Arguments("Snapshot3", 5)]
    [Arguments("Snapshot4", 6)]
    [Arguments("Snapshot5", 7)]
    [Arguments("Snapshot6", 8)]
    [Arguments("Snapshot7", 9)]
    [Arguments("Snapshot8", 10)]
    [Arguments("Once", 2)]
    [Arguments("Split", 3)]
    [Arguments("Defer", 2)]
    public async Task AnOperatorLinksAndAttachesInOneTransaction(string op, int expected)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<int> cellSink = Cell.CreateSink(1);
        CellSink<bool> openCellSink = Cell.CreateSink(true);
        bool transactionOpen = Transaction.IsActive();

        Stream<int> builtStream = op switch
        {
            "Map" => streamSink.Map(static x => x * 10),
            "MapTo" => streamSink.MapTo(7),
            "Filter" => streamSink.Filter(static x => x > 0),
            "FilterSome" => streamSink.Map(Maybe.Some).FilterSome(),
            "Choose" => streamSink.Choose(static x => Maybe.Some(x + 1)),
            "Gate" => streamSink.Gate(openCellSink),
            "Snapshot" => streamSink.Snapshot(cellSink),
            "Snapshot1" => streamSink.Snapshot(cell: cellSink, f: static (x, v1) => x + v1),
            "Snapshot2" => streamSink.Snapshot(cell1: cellSink, cell2: cellSink, f: static (x, v1, v2) => x + v1 + v2),
                "Snapshot3" => streamSink.Snapshot(
                    cell1: cellSink,
                    cell2: cellSink,
                    cell3: cellSink,
                    f: static (x, v1, v2, v3) => x + v1 + v2 + v3),
            "Snapshot4" => streamSink.Snapshot(
                cell1: cellSink,
                cell2: cellSink,
                cell3: cellSink,
                cell4: cellSink,
                f: static (x, v1, v2, v3, v4) => x + v1 + v2 + v3 + v4),
            "Snapshot5" => streamSink.Snapshot(
                cell1: cellSink,
                cell2: cellSink,
                cell3: cellSink,
                cell4: cellSink,
                cell5: cellSink,
                f: static (x, v1, v2, v3, v4, v5) => x + v1 + v2 + v3 + v4 + v5),
            "Snapshot6" => streamSink.Snapshot(
                cell1: cellSink,
                cell2: cellSink,
                cell3: cellSink,
                cell4: cellSink,
                cell5: cellSink,
                cell6: cellSink,
                f: static (x, v1, v2, v3, v4, v5, v6) => x + v1 + v2 + v3 + v4 + v5 + v6),
            "Snapshot7" => streamSink.Snapshot(
                cell1: cellSink,
                cell2: cellSink,
                cell3: cellSink,
                cell4: cellSink,
                cell5: cellSink,
                cell6: cellSink,
                cell7: cellSink,
                f: static (x, v1, v2, v3, v4, v5, v6, v7) => x + v1 + v2 + v3 + v4 + v5 + v6 + v7),
            "Snapshot8" => streamSink.Snapshot(
                cell1: cellSink,
                cell2: cellSink,
                cell3: cellSink,
                cell4: cellSink,
                cell5: cellSink,
                cell6: cellSink,
                cell7: cellSink,
                cell8: cellSink,
                f: static (x, v1, v2, v3, v4, v5, v6, v7, v8) => x + v1 + v2 + v3 + v4 + v5 + v6 + v7 + v8),
            "Once" => streamSink.Once(),
            "Split" => Operational.Split<int, int[]>(streamSink.Map(static x => new[] { x + 1 })),
            "Defer" => Operational.Defer(streamSink),
            _ => throw new ArgumentOutOfRangeException(paramName: nameof(op))
        };

        List<int> got = [];
        IListener listener = builtStream.Listen(got.Add);
        streamSink.Send(2);
        listener.Dispose();

        await Assert.That(transactionOpen).IsFalse();
        await Assert.That(got).IsEquivalentTo(expected: [expected], ordering: CollectionOrdering.Matching);
    }

    // The alarm of a timer system attaches the listener of its deadline. It keeps the rule of the
    // operators above.
    [Test]
    public async Task AnAlarmLinksAndAttachesInOneTransaction()
    {
        using SystemClockTimerSystem timers = new(
            now: static () => new DateTime(year: 2026, month: 1, day: 1),
            handleException: static _ => { });

        bool transactionOpen = Transaction.IsActive();

        Stream<DateTime> alarmStream = timers.At(Cell.Constant(Maybe<DateTime>.None));
        List<DateTime> got = [];
        IListener listener = alarmStream.Listen(got.Add);
        listener.Dispose();

        await Assert.That(transactionOpen).IsFalse();
        await Assert.That(got).IsEmpty();
    }

    // An unlinked derived cell has no value at the end of a transaction. The drain reads only a
    // linked cell, and the last phase reads no value. Thus, there is no such path, and a read
    // throws. Each type of derived cell has its own pull.
    [Test]
    public async Task AReadOfTheValueAtTheEndOfATransactionOfAnUnlinkedCellThrows()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(2);
        CellSink<Cell<int>> outerCellSink = Cell.CreateSink<Cell<int>>(firstCellSink);

        Cell<int>[] unlinkedCells =
        [
            firstCellSink.Map(static a => a * 3),
            firstCellSink.Lift(cell2: secondCellSink, f: static (a, b) => a + 2 * b),
            new Cell<int>[] { firstCellSink, secondCellSink }.Lift(static values => values.Sum()),
            outerCellSink.SwitchC()
        ];

        foreach (Cell<int> unlinkedCell in unlinkedCells)
        {
            unlinkedCell.Listen(static _ => { }).Dispose();
        }

        firstCellSink.Send(11);
        secondCellSink.Send(12);

        foreach (Cell<int> unlinkedCell in unlinkedCells)
        {
            await Assert.That(IsUnlinked(unlinkedCell.Updates())).IsTrue();

            await Assert.That(() =>
                    TransactionInternal.Apply((_, _) => unlinkedCell.PendingOrCurrent()))
                .ThrowsExactly<InvalidOperationException>()
                .WithMessage(BehaviorInternal.NoPendingPathForAnUnlinkedDerivation);
        }
    }

    // B110: a last action read an unlinked switch whose selection builds a cell. The pull selected
    // in the last phase, and the cell queued work there. Now the read throws before it selects. The
    // outer cell changes while the switch is unlinked. A throw from a last action does not stop the
    // transaction, thus its send commits. The switch then gives the value from that send.
    [Test]
    public async Task ALastActionThatReadsAnUnlinkedSwitchThrows()
    {
        CellSink<int> innerCellSink = Cell.CreateSink(5);
        CellSink<int> outerCellSink = Cell.CreateSink(0);
        Cell<int> switchCell = outerCellSink.Map(o => innerCellSink.Map(a => a + o)).SwitchC();

        switchCell.Listen(static _ => { }).Dispose();
        innerCellSink.Send(6);
        outerCellSink.Send(10);
        bool unlinked = IsUnlinked(switchCell.Updates());

        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((transaction, created) =>
                {
                    innerCellSink.Send(7);
                    transaction.Last(() => _ = switchCell.PendingOrCurrent());
                    return UnitInternal.Value;
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage(BehaviorInternal.NoPendingPathForAnUnlinkedDerivation);

        await Assert.That(unlinked).IsTrue();
        await Assert.That(innerCellSink.Sample()).IsEqualTo(7);
        await Assert.That(switchCell.Sample()).IsEqualTo(17);
    }

    private static bool IsUnlinked<T>(Stream<T> stream) => ((DemandStreamNode<T>)stream.Node).IsUnlinked;

    private static int Sum(Maybe<int> a, Maybe<int> b, Maybe<int> c) =>
        (a.Match(onSome: static v => v, onNone: static () => 500) +
         3 * b.Match(onSome: static v => v, onNone: static () => 700) +
         5 * c.Match(onSome: static v => v, onNone: static () => 900)) % 1009;
}
