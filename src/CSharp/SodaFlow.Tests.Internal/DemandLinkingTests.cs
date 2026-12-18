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
        StreamSink<int> a = Stream.CreateSink<int>();
        StreamSink<int> b = Stream.CreateSink<int>();
        Stream<int> merged = a.OrElse(b);

        IListener listener = merged.Listen(static _ => { });
        int linkedBefore = a.Node.GetListenersCopy().Count;
        listener.Dispose();
        Transaction.RunVoid(static () => { });
        bool unlinkedBeforeTheFiring = ((DemandStreamNode<int>)merged.Node).IsUnlinked;
        int linkedBeforeTheFiring = a.Node.GetListenersCopy().Count;
        a.Send(1);

        await Assert.That(linkedBefore).IsEqualTo(1);
        await Assert.That(unlinkedBeforeTheFiring).IsFalse();
        await Assert.That(linkedBeforeTheFiring).IsEqualTo(1);
        await Assert.That(((DemandStreamNode<int>)merged.Node).IsUnlinked).IsTrue();
        await Assert.That(a.Node.GetListenersCopy().Count).IsEqualTo(0);
        await Assert.That(b.Node.GetListenersCopy().Count).IsEqualTo(0);
    }

    [Test]
    public async Task AListenerAfterTheUnlinkLinksTheInputsAgain()
    {
        StreamSink<int> a = Stream.CreateSink<int>();
        StreamSink<int> b = Stream.CreateSink<int>();
        Stream<int> merged = a.OrElse(b);
        List<int> received = [];

        merged.Listen(static _ => { }).Dispose();
        a.Send(0);
        bool unlinked = ((DemandStreamNode<int>)merged.Node).IsUnlinked;

        using IListener listener = merged.Listen(received.Add);
        a.Send(5);
        b.Send(6);

        await Assert.That(unlinked).IsTrue();
        await Assert.That(((DemandStreamNode<int>)merged.Node).IsUnlinked).IsFalse();
        await Assert.That(a.Node.GetListenersCopy().Count).IsEqualTo(1);
        await Assert.That(received).IsEquivalentTo(expected: [5, 6], ordering: CollectionOrdering.Matching);
    }

    // The unlink waits for the end of the transaction. Thus, a listener that comes back in the same
    // transaction finds the links that it left, and the merge folds each input one time.
    [Test]
    public async Task AListenerThatLeavesAndComesBackInOneTransactionGetsOneFold()
    {
        StreamSink<int> a = Stream.CreateSink<int>();
        StreamSink<int> b = Stream.CreateSink<int>();
        Stream<int> sum = a.Merge(stream2: b, f: static (x, y) => x + y);
        List<int> received = [];
        IListener first = sum.Listen(static _ => { });
        IListener? second = null;

        Transaction.RunVoid(() =>
        {
            a.Send(1);
            b.Send(2);
            first.Dispose();
            second = sum.Listen(received.Add);
        });

        second?.Dispose();

        await Assert.That(received).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
    }

    // A link again in a transaction after the inputs fired gives the merge their firings of that
    // transaction, as a first link did.
    [Test]
    public async Task ALinkAgainAfterTheInputsFiredGetsTheirFirings()
    {
        StreamSink<int> a = Stream.CreateSink<int>();
        StreamSink<int> b = Stream.CreateSink<int>();
        Stream<int> sum = a.Merge(stream2: b, f: static (x, y) => x + y);
        List<int> received = [];
        IListener? listener = null;

        sum.Listen(static _ => { }).Dispose();
        a.Send(0);
        bool unlinked = ((DemandStreamNode<int>)sum.Node).IsUnlinked;

        Transaction.RunVoid(() =>
        {
            a.Send(1);
            b.Send(2);
            listener = sum.Listen(received.Add);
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
        StreamSink<int> r1 = Stream.CreateSink<int>();
        StreamSink<int> r2 = Stream.CreateSink<int>();
        StreamSink<int> r3 = Stream.CreateSink<int>();
        StreamSink<int> r4 = Stream.CreateSink<int>();
        CellSink<IReadOnlyList<Stream<int>>> rows = Cell.CreateSink<IReadOnlyList<Stream<int>>>([r1, r2, r3]);
        Stream<int> edits = rows.Map(static list => list.OrElse()).SwitchS();
        List<int> received = [];

        using IListener listener = edits.Listen(received.Add);
        int r1Before = r1.Node.GetListenersCopy().Count;

        rows.Send([r2, r3, r4]);
        r2.Send(7);

        await Assert.That(r1Before).IsEqualTo(1);
        await Assert.That(r1.Node.GetListenersCopy().Count).IsEqualTo(0);
        await Assert.That(r2.Node.GetListenersCopy().Count).IsEqualTo(1);
        await Assert.That(received).IsEquivalentTo(expected: [7], ordering: CollectionOrdering.Matching);
    }

    // A binding listens to the coalesce of the updates of a cell, which is UpdatesImpl.
    // In this project the internal Updates() of a behavior hides the public extension, and gives
    // the updates of the derivation itself.
    [Test]
    public async Task AMapWithNoListenerUnlinksAndReadsItsSource()
    {
        CellSink<int> source = Cell.CreateSink(1);
        int calls = 0;

        Cell<int> doubled = source.Map(x =>
        {
            calls++;
            return x * 2;
        });

        IListener listener = doubled.UpdatesImpl.Listen(static _ => { });
        int linkedBefore = source.Updates().Node.GetListenersCopy().Count;
        listener.Dispose();
        source.Send(3);
        int linkedAfter = source.Updates().Node.GetListenersCopy().Count;
        bool unlinked = ((DemandStreamNode<int>)doubled.Updates().Node).IsUnlinked;

        int callsBeforeSend = calls;
        source.Send(5);
        int callsAfterSend = calls;
        int first = doubled.Sample();
        int callsAfterFirst = calls;
        int second = doubled.Sample();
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
        CellSink<int> a = Cell.CreateSink(1);
        CellSink<int> b = Cell.CreateSink(10);
        int calls = 0;

        Cell<int> sum = a.Lift(cell2: b, f: (x, y) =>
        {
            calls++;
            return x + y;
        });

        sum.UpdatesImpl.Listen(static _ => { }).Dispose();
        a.Send(1);
        bool unlinked = ((DemandStreamNode<int>)sum.Updates().Node).IsUnlinked;

        int callsBeforeSends = calls;
        a.Send(2);
        b.Send(20);
        int callsAfterSends = calls;
        int first = sum.Sample();
        int second = sum.Sample();
        int callsAfterSamples = calls;
        b.Send(30);
        int third = sum.Sample();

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
        CellSink<int> source = Cell.CreateSink(1);
        Cell<int> doubled = source.Map(static x => x * 2);
        List<int> received = [];

        doubled.UpdatesImpl.Listen(static _ => { }).Dispose();
        source.Send(5);
        bool unlinkedBefore = ((DemandStreamNode<int>)doubled.Updates().Node).IsUnlinked;

        using IListener listener = doubled.UpdatesImpl.Listen(received.Add);
        bool unlinked = ((DemandStreamNode<int>)doubled.Updates().Node).IsUnlinked;
        int afterLink = doubled.Sample();
        source.Send(6);

        await Assert.That(unlinkedBefore).IsTrue();
        await Assert.That(unlinked).IsFalse();
        await Assert.That(afterLink).IsEqualTo(10);
        await Assert.That(received).IsEquivalentTo(expected: [12], ordering: CollectionOrdering.Matching);
        await Assert.That(doubled.Sample()).IsEqualTo(12);
    }

    // A switch with no listener unlinks when its inner cell fires. A listener in a later
    // transaction links it again, and that link selects with no initial value. Thus, the listen
    // gives nothing, as the updates of a switch give nothing for its value in the transaction that
    // builds it, and the next update fires.
    [Test]
    public async Task ASwitchThatLinksAgainGivesNoUpdateForItsValue()
    {
        CellSink<int> inner = Cell.CreateSink(1);
        Cell<int> @switch = Cell.Constant<Cell<int>>(inner).SwitchC();
        List<int> received = [];

        @switch.UpdatesImpl.Listen(static _ => { }).Dispose();
        inner.Send(5);
        bool unlinked = ((DemandStreamNode<int>)@switch.Updates().Node).IsUnlinked;

        using IListener listener = Transaction.Run(() => @switch.UpdatesImpl.Listen(received.Add));
        bool linked = !((DemandStreamNode<int>)@switch.Updates().Node).IsUnlinked;

        await Assert.That(received).IsEmpty();

        inner.Send(6);

        await Assert.That(unlinked).IsTrue();
        await Assert.That(linked).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: [6], ordering: CollectionOrdering.Matching);
        await Assert.That(@switch.Sample()).IsEqualTo(6);
    }

    // A link again in a transaction after the source fired gives the map that firing, and the
    // listener gets the new value one time.
    [Test]
    public async Task AMapThatLinksAgainAfterItsSourceFiredGetsTheChange()
    {
        CellSink<int> source = Cell.CreateSink(1);
        Cell<int> doubled = source.Map(static x => x * 2);
        List<int> received = [];
        IListener? listener = null;

        doubled.UpdatesImpl.Listen(static _ => { }).Dispose();
        source.Send(2);
        bool unlinked = ((DemandStreamNode<int>)doubled.Updates().Node).IsUnlinked;

        Transaction.RunVoid(() =>
        {
            source.Send(7);
            listener = doubled.UpdatesImpl.Listen(received.Add);
        });

        int after = doubled.Sample();
        listener?.Dispose();

        await Assert.That(unlinked).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: [14], ordering: CollectionOrdering.Matching);
        await Assert.That(after).IsEqualTo(14);
    }

    [Test]
    public async Task AChainOfMapsUnlinksToItsSource()
    {
        CellSink<int> source = Cell.CreateSink(1);
        Cell<int> inner = source.Map(static x => x + 1);
        Cell<int> outer = inner.Map(static x => x * 10);

        // One firing unlinks all of the chain. The unlink of the outer map unlinks the inner one.
        IListener listener = outer.UpdatesImpl.Listen(static _ => { });
        int linkedBefore = source.Updates().Node.GetListenersCopy().Count;
        listener.Dispose();
        source.Send(4);
        int linkedAfter = source.Updates().Node.GetListenersCopy().Count;

        await Assert.That(((DemandStreamNode<int>)inner.Updates().Node).IsUnlinked).IsTrue();
        await Assert.That(((DemandStreamNode<int>)outer.Updates().Node).IsUnlinked).IsTrue();
        await Assert.That(linkedBefore - linkedAfter).IsEqualTo(1);
        await Assert.That(outer.Sample()).IsEqualTo(50);
    }

    // A snapshot reads the value from before the transaction, also from a map that is not linked.
    [Test]
    public async Task ASnapshotOfAnUnlinkedMapReadsTheValueBeforeTheTransaction()
    {
        CellSink<int> source = Cell.CreateSink(1);
        Cell<int> doubled = source.Map(static x => x * 2);
        StreamSink<int> ticks = Stream.CreateSink<int>();
        List<int> received = [];

        doubled.UpdatesImpl.Listen(static _ => { }).Dispose();
        source.Send(2);
        bool unlinked = ((DemandStreamNode<int>)doubled.Updates().Node).IsUnlinked;
        using IListener listener = ticks.Snapshot(doubled).Listen(received.Add);

        source.Send(3);
        ticks.Send(0);

        Transaction.RunVoid(() =>
        {
            source.Send(4);
            ticks.Send(0);
        });

        await Assert.That(unlinked).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: [6, 6], ordering: CollectionOrdering.Matching);
        await Assert.That(doubled.Sample()).IsEqualTo(8);
    }

    // A map that no code listened to works for one firing of its source, and then unlinks.
    [Test]
    public async Task AMapThatNoCodeListensToUnlinksAfterOneFiring()
    {
        CellSink<int> source = Cell.CreateSink(1);
        int calls = 0;

        Cell<int> doubled = source.Map(x =>
        {
            calls++;
            return x * 2;
        });

        int callsBefore = calls;
        source.Send(2);
        int callsAfterFirst = calls;
        source.Send(3);
        int callsAfterSecond = calls;

        await Assert.That(callsAfterFirst).IsEqualTo(callsBefore + 1);
        await Assert.That(callsAfterSecond).IsEqualTo(callsAfterFirst);
        await Assert.That(doubled.Sample()).IsEqualTo(6);
        await Assert.That(((DemandStreamNode<int>)doubled.Updates().Node).IsUnlinked).IsTrue();
    }

    // Nothing above a sink can unlink. Thus, the coalesce of the updates of a sink stays linked, and a
    // bind on a sink does not link again.
    [Test]
    public async Task TheUpdatesOfASinkStayLinked()
    {
        CellSink<int> source = Cell.CreateSink(1);
        int linkedBefore = source.Updates().Node.GetListenersCopy().Count;

        source.UpdatesImpl.Listen(static _ => { }).Dispose();
        source.Send(2);

        // The coalesce adds one link to the updates of the sink, and keeps it after the send.
        await Assert.That(source.UpdatesImpl.Node is DemandStreamNode<int>).IsFalse();
        await Assert.That(source.Updates().Node.GetListenersCopy().Count - linkedBefore).IsEqualTo(1);
    }

    // Each pure stream operator unlinks after one firing of its input with no listener. This also
    // applies to a filter that drops the value, which never sends.
    [Test]
    public async Task EachPureStreamOperatorUnlinksAfterOneFiringWithNoListener()
    {
        StreamSink<int> source = Stream.CreateSink<int>();
        StreamSink<int> second = Stream.CreateSink<int>();
        StreamSink<int> third = Stream.CreateSink<int>();
        CellSink<int> cell = Cell.CreateSink(10);

        Stream<int>[] operators =
        [
            source.Map(static x => x + 1),
            source.Filter(static _ => true),
            source.Filter(static _ => false),
            source.Snapshot(cell),
            source.Snapshot(cell: cell, f: static (x, y) => x + y),
            source.Choose(static x => Maybe.Some(x)),
            source.Choose(static _ => Maybe<int>.None),
            source.Merge(second).Map(static _ => 0),
            source.Merge(stream2: second, s3: third).Map(static _ => 0)
        ];

        foreach (Stream<int> s in operators)
        {
            s.Listen(static _ => { }).Dispose();
        }

        int linkedBefore = source.Node.GetListenersCopy().Count;
        source.Send(1);

        await Assert.That(linkedBefore).IsEqualTo(operators.Length);
        await Assert.That(source.Node.GetListenersCopy().Count).IsEqualTo(0);
        await Assert.That(second.Node.GetListenersCopy().Count).IsEqualTo(0);
        await Assert.That(third.Node.GetListenersCopy().Count).IsEqualTo(0);

        foreach (Stream<int> s in operators)
        {
            await Assert.That(IsUnlinked(s)).IsTrue();
        }
    }

    [Test]
    public async Task FilterSomeUnlinksWhenItsInputFires()
    {
        StreamSink<Maybe<int>> source = Stream.CreateSink<Maybe<int>>();
        Stream<int> some = source.FilterSome();

        some.Listen(static _ => { }).Dispose();
        source.Send(Maybe<int>.None);

        await Assert.That(IsUnlinked(some)).IsTrue();
        await Assert.That(source.Node.GetListenersCopy().Count).IsEqualTo(0);
    }

    // One firing unlinks a chain of stream operators. The unlink of the last unlinks the ones above it.
    [Test]
    public async Task AChainOfStreamOperatorsUnlinksAfterOneFiring()
    {
        StreamSink<int> source = Stream.CreateSink<int>();
        Stream<int> first = source.Map(static x => x + 1);
        Stream<int> second = first.Filter(static x => x > 0);
        Stream<int> third = second.Map(static x => x * 2);

        third.Listen(static _ => { }).Dispose();
        source.Send(1);

        await Assert.That(IsUnlinked(first)).IsTrue();
        await Assert.That(IsUnlinked(second)).IsTrue();
        await Assert.That(IsUnlinked(third)).IsTrue();
        await Assert.That(source.Node.GetListenersCopy().Count).IsEqualTo(0);
    }

    // A map that links again in a transaction after its input fired gets that firing.
    [Test]
    public async Task AStreamMapThatLinksAgainGetsTheFiringsOfItsTransaction()
    {
        StreamSink<int> source = Stream.CreateSink<int>();
        Stream<int> doubled = source.Map(static x => x * 2);
        List<int> received = [];
        IListener? listener = null;

        doubled.Listen(static _ => { }).Dispose();
        source.Send(1);
        bool unlinked = IsUnlinked(doubled);

        Transaction.RunVoid(() =>
        {
            source.Send(5);
            listener = doubled.Listen(received.Add);
        });

        source.Send(6);
        listener?.Dispose();

        await Assert.That(unlinked).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: [10, 12], ordering: CollectionOrdering.Matching);
    }

    // A snapshot that links again reads the value of its cell at that time, also after the cell
    // changed while the snapshot was unlinked.
    [Test]
    public async Task ASnapshotThatLinksAgainReadsTheCellAsItIsNow()
    {
        StreamSink<int> ticks = Stream.CreateSink<int>();
        CellSink<int> cell = Cell.CreateSink(1);
        Cell<int> doubled = cell.Map(static x => x * 2);
        Stream<int> sampled = ticks.Snapshot(doubled);
        List<int> received = [];

        sampled.Listen(static _ => { }).Dispose();
        ticks.Send(0);
        bool unlinked = IsUnlinked(sampled);
        cell.Send(4);

        using IListener listener = sampled.Listen(received.Add);
        ticks.Send(0);
        cell.Send(5);
        ticks.Send(0);

        await Assert.That(unlinked).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: [8, 10], ordering: CollectionOrdering.Matching);
    }

    // Listen on a cell goes through the stream of its value. After the listener goes, the next update
    // unlinks that stream, and with it the map below it.
    [Test]
    public async Task AMapThatAListenerLeftUnlinksAfterItsNextUpdate()
    {
        CellSink<int> source = Cell.CreateSink(1);
        Cell<int> doubled = source.Map(static x => x * 2);
        List<int> received = [];

        doubled.Listen(static _ => { }).Dispose();
        int linkedBefore = source.Updates().Node.GetListenersCopy().Count;
        source.Send(2);
        int linkedAfter = source.Updates().Node.GetListenersCopy().Count;
        bool unlinked = ((DemandStreamNode<int>)doubled.Updates().Node).IsUnlinked;

        using IListener listener = doubled.Listen(received.Add);
        source.Send(3);

        await Assert.That(linkedBefore - linkedAfter).IsEqualTo(1);
        await Assert.That(unlinked).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: [4, 6], ordering: CollectionOrdering.Matching);
    }

    // The lift of a list is a derivation. With no listener, it unlinks after one update of an input.
    // A read then runs the function on the inputs, one time for each change.
    [Test]
    public async Task AListLiftWithNoListenerUnlinksAndReadsItsInputs()
    {
        CellSink<int> a = Cell.CreateSink(1);
        CellSink<int> b = Cell.CreateSink(10);
        CellSink<int> c = Cell.CreateSink(100);
        int calls = 0;

        Cell<int> sum = new Cell<int>[] { a, b, c }.Lift(values =>
        {
            calls++;

            return values.Sum();
        });

        int linkedBefore = a.Updates().Node.GetListenersCopy().Count + b.Updates().Node.GetListenersCopy().Count;
        sum.UpdatesImpl.Listen(static _ => { }).Dispose();
        a.Send(2);
        bool unlinked = ((DemandStreamNode<int>)sum.Updates().Node).IsUnlinked;
        int linkedAfter = a.Updates().Node.GetListenersCopy().Count + b.Updates().Node.GetListenersCopy().Count;

        int callsBeforeSends = calls;
        b.Send(20);
        c.Send(200);
        int callsAfterSends = calls;
        int first = sum.Sample();
        int second = sum.Sample();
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
        CellSink<int> a = Cell.CreateSink(1);
        CellSink<int> b = Cell.CreateSink(2);
        Cell<int> product = new Cell<int>[] { a, b }.Lift(static values => values[0] * values[1]);
        List<int> received = [];

        product.UpdatesImpl.Listen(static _ => { }).Dispose();
        a.Send(3);
        b.Send(4);

        using IListener listener = product.UpdatesImpl.Listen(received.Add);
        int afterLink = product.Sample();
        a.Send(5);

        await Assert.That(afterLink).IsEqualTo(12);
        await Assert.That(received).IsEquivalentTo(expected: [20], ordering: CollectionOrdering.Matching);
        await Assert.That(product.Sample()).IsEqualTo(20);
    }

    // A lift of no cells has no input to link. It keeps the value of the function.
    [Test]
    public async Task AListLiftOfNoCellsGivesTheValueOfTheFunction()
    {
        Cell<int> none = Array.Empty<Cell<int>>().Lift(static values => values.Count + 7);
        List<int> received = [];

        using IListener listener = none.Listen(received.Add);

        await Assert.That(none.Sample()).IsEqualTo(7);
        await Assert.That(received).IsEquivalentTo(expected: [7], ordering: CollectionOrdering.Matching);
    }

    // A switch of streams with no listener unlinks from its inner stream and its outer cell after one
    // firing of the inner stream.
    [Test]
    public async Task ASwitchOfStreamsWithNoListenerUnlinks()
    {
        StreamSink<int> first = Stream.CreateSink<int>();
        CellSink<Stream<int>> outer = Cell.CreateSink<Stream<int>>(first);
        Stream<int> switched = outer.SwitchS();

        switched.Listen(static _ => { }).Dispose();
        int outerBefore = outer.Updates().Node.GetListenersCopy().Count;
        first.Send(1);

        await Assert.That(IsUnlinked(switched)).IsTrue();
        await Assert.That(first.Node.GetListenersCopy().Count).IsEqualTo(0);
        await Assert.That(outerBefore - outer.Updates().Node.GetListenersCopy().Count).IsEqualTo(1);
    }

    // A switch that links again selects the stream that the outer cell holds then, also after the
    // outer cell changed while the switch was unlinked.
    [Test]
    public async Task ASwitchOfStreamsThatLinksAgainSelectsTheStreamOfNow()
    {
        StreamSink<int> first = Stream.CreateSink<int>();
        StreamSink<int> second = Stream.CreateSink<int>();
        CellSink<Stream<int>> outer = Cell.CreateSink<Stream<int>>(first);
        Stream<int> switched = outer.SwitchS();
        List<int> received = [];

        switched.Listen(static _ => { }).Dispose();
        first.Send(1);
        outer.Send(second);

        using IListener listener = switched.Listen(received.Add);
        first.Send(2);
        second.Send(3);
        outer.Send(first);
        first.Send(4);

        await Assert.That(received).IsEquivalentTo(expected: [3, 4], ordering: CollectionOrdering.Matching);
    }

    // The inner stream fires with no listener, which queues the unlink. In the same transaction, the
    // outer cell selects a new stream, which queues the selection after the unlink. The selection must
    // not link the new stream to the unlinked switch.
    [Test]
    public async Task ASelectionAfterTheUnlinkInOneTransactionLinksNothing()
    {
        StreamSink<int> first = Stream.CreateSink<int>();
        StreamSink<int> second = Stream.CreateSink<int>();
        CellSink<Stream<int>> outer = Cell.CreateSink<Stream<int>>(first);
        Stream<int> switched = outer.SwitchS();

        switched.Listen(static _ => { }).Dispose();

        Transaction.RunVoid(() =>
        {
            first.Send(1);
            outer.Send(second);
        });

        await Assert.That(IsUnlinked(switched)).IsTrue();
        await Assert.That(first.Node.GetListenersCopy().Count).IsEqualTo(0);
        await Assert.That(second.Node.GetListenersCopy().Count).IsEqualTo(0);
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
        CellSink<int> source = Cell.CreateSink(1);
        Cell<int> mapped = source.Map(static x => x * 10);
        Stream<int> updates = mapped.Updates();
        CellSink<Stream<int>> outer = Cell.CreateSink(Stream.Never<int>());
        List<int> received = [];
        using IListener listener = outer.SwitchS().Listen(received.Add);

        if (disconnectedBefore)
        {
            source.Send(2);
        }

        bool unlinkedBefore = IsUnlinked(updates);

        Transaction.RunVoid(() =>
        {
            if (sourceFirst)
            {
                source.Send(3);
            }

            outer.Send(updates);

            if (!sourceFirst)
            {
                source.Send(3);
            }
        });

        int afterTheSelection = mapped.Sample();
        source.Send(4);

        await Assert.That(unlinkedBefore).IsEqualTo(disconnectedBefore);
        await Assert.That(afterTheSelection).IsEqualTo(30);
        await Assert.That(mapped.Sample()).IsEqualTo(40);
        await Assert.That(received).IsEquivalentTo(expected: [40], ordering: CollectionOrdering.Matching);
    }

    // The same for a stream whose source fires in the transaction of the selection. The link must
    // queue nothing after the drain. Otherwise, the transaction throws after its values committed, and
    // its posts do not run.
    [Test]
    public async Task ASelectionOfADisconnectedStreamKeepsTheWorkOfItsTransaction()
    {
        StreamSink<int> trigger = Stream.CreateSink<int>();
        Stream<int> source = trigger.Map(static x => x + 1);
        using IListener keep = source.Listen(static _ => { });
        Cell<int> held = source.Hold(0);
        Stream<int> mapped = source.Map(static x => x * 2);
        CellSink<Stream<int>> outer = Cell.CreateSink(Stream.Never<int>());
        List<int> received = [];
        using IListener listener = outer.SwitchS().Listen(received.Add);
        List<int> deferred = [];
        using IListener deferredListener = Operational.Defer(source).Listen(deferred.Add);
        bool posted = false;

        trigger.Send(1);
        bool unlinkedBefore = IsUnlinked(mapped);
        deferred.Clear();

        Transaction.RunVoid(() =>
        {
            outer.Send(mapped);
            trigger.Send(2);
            Transaction.Post(() => posted = true);
        });

        int heldAfterTheSelection = held.Sample();
        trigger.Send(3);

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
        CellSink<int> source = Cell.CreateSink(1);
        Cell<int> mapped = source.Map(static x => 10 / x);
        Stream<int> updates = mapped.Updates();
        StreamSink<int> first = Stream.CreateSink<int>();
        CellSink<Stream<int>> outer = Cell.CreateSink<Stream<int>>(first);
        List<int> received = [];
        using IListener listener = outer.SwitchS().Listen(received.Add);
        bool posted = false;
        bool threw = false;

        source.Send(2);
        int sourceAfterTheFailure = 0;

        try
        {
            Transaction.RunVoid(() =>
            {
                if (sourceFirst)
                {
                    source.Send(0);
                }

                outer.Send(updates);

                if (!sourceFirst)
                {
                    source.Send(0);
                }

                Transaction.Post(() => posted = true);
            });
        }
        catch (DivideByZeroException)
        {
            threw = true;
            sourceAfterTheFailure = source.Sample();
        }

        first.Send(7);

        // The selection that threw added no pin. Thus, the cell disconnects again when nothing listens.
        updates.Listen(static _ => { }).Dispose();
        source.Send(5);

        await Assert.That(threw).IsTrue();
        await Assert.That(sourceAfterTheFailure).IsEqualTo(2);
        await Assert.That(ReferenceEquals(objA: outer.Sample(), objB: first)).IsTrue();
        await Assert.That(posted).IsFalse();
        await Assert.That(received).IsEquivalentTo(expected: [7], ordering: CollectionOrdering.Matching);
        await Assert.That(IsUnlinked(updates)).IsTrue();
        await Assert.That(mapped.Sample()).IsEqualTo(2);
    }

    // The pin links the inputs of a cell that disconnected, which runs the function of the cell on
    // the committed value of its source. A function that throws there must add no pin. Thus, the cell
    // disconnects again when it fires with no listener.
    [Test]
    public async Task ASelectionWhoseLinkOfTheInputsThrowsLeavesNoPin()
    {
        CellSink<int> source = Cell.CreateSink(1);
        Cell<int> mapped = source.Map(static x => 10 / x);
        Stream<int> updates = mapped.Updates();
        StreamSink<int> first = Stream.CreateSink<int>();
        CellSink<Stream<int>> outer = Cell.CreateSink<Stream<int>>(first);
        using IListener listener = outer.SwitchS().Listen(static _ => { });
        bool threw = false;

        source.Send(2);
        source.Send(0);

        try
        {
            outer.Send(updates);
        }
        catch (DivideByZeroException)
        {
            threw = true;
        }

        source.Send(4);
        updates.Listen(static _ => { }).Dispose();
        source.Send(5);

        await Assert.That(threw).IsTrue();
        await Assert.That(ReferenceEquals(objA: outer.Sample(), objB: first)).IsTrue();
        await Assert.That(IsUnlinked(updates)).IsTrue();
        await Assert.That(mapped.Sample()).IsEqualTo(2);
    }

    // The new stream can fire after its selection in the same transaction. The output must get the
    // firings of that transaction from the previous stream only.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASelectedStreamSendsNothingInTheTransactionOfItsSelection(bool selectionFirst)
    {
        StreamSink<int> first = Stream.CreateSink<int>();
        StreamSink<int> sink = Stream.CreateSink<int>();
        Stream<int> second = sink.Map(static x => x + 1).Map(static x => x + 1).Map(static x => x + 1);
        CellSink<Stream<int>> outer = Cell.CreateSink<Stream<int>>(first);
        List<int> received = [];
        using IListener listener = outer.SwitchS().Listen(received.Add);

        Transaction.RunVoid(() =>
        {
            if (selectionFirst)
            {
                outer.Send(second);
            }

            sink.Send(1);
            first.Send(7);

            if (!selectionFirst)
            {
                outer.Send(second);
            }
        });

        sink.Send(10);
        first.Send(8);

        await Assert.That(received).IsEquivalentTo(expected: [7, 13], ordering: CollectionOrdering.Matching);
    }

    // A transaction that fails in the drain, after the selection pinned the new stream, removes the
    // pin. The switch keeps the previous stream, and the new stream disconnects when it fires with no
    // listener.
    [Test]
    public async Task ASelectionInATransactionThatFailsKeepsThePreviousStream()
    {
        StreamSink<int> first = Stream.CreateSink<int>();
        StreamSink<int> source = Stream.CreateSink<int>();
        Stream<int> second = source.Map(static x => x + 1);
        StreamSink<int> failing = Stream.CreateSink<int>();
        CellSink<Stream<int>> outer = Cell.CreateSink<Stream<int>>(first);
        List<int> received = [];
        using IListener listener = outer.SwitchS().Listen(received.Add);

        using IListener thrower = failing.Map(static x => x + 1)
            .Map(static x => x + 1)
            .Map(static x => x + 1)
            .Listen(static _ => throw new InvalidOperationException("fail"));

        bool threw = false;

        try
        {
            Transaction.RunVoid(() =>
            {
                outer.Send(second);
                failing.Send(1);
            });
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }

        source.Send(1);
        first.Send(2);

        await Assert.That(threw).IsTrue();
        await Assert.That(ReferenceEquals(objA: outer.Sample(), objB: first)).IsTrue();
        await Assert.That(received).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
        await Assert.That(IsUnlinked(second)).IsTrue();
        await Assert.That(source.Node.GetListenersCopy().Count).IsEqualTo(0);
    }

    // The pin of a selection stops at the commit. The new stream then has one link, which is the link
    // into the output. A stream that the switch leaves disconnects when it fires with no listener.
    [Test]
    public async Task ASelectionLeavesOneLinkAndNoPinOnTheNewStream()
    {
        StreamSink<int> first = Stream.CreateSink<int>();
        StreamSink<int> source = Stream.CreateSink<int>();
        Stream<int> second = source.Map(static x => x + 1);
        CellSink<Stream<int>> outer = Cell.CreateSink<Stream<int>>(first);
        using IListener listener = outer.SwitchS().Listen(static _ => { });

        outer.Send(second);
        int linksOfTheFirst = first.Node.GetListenersCopy().Count;
        int linksOfTheSecond = second.Node.GetListenersCopy().Count;
        outer.Send(first);
        source.Send(1);

        await Assert.That(linksOfTheFirst).IsEqualTo(0);
        await Assert.That(linksOfTheSecond).IsEqualTo(1);
        await Assert.That(IsUnlinked(second)).IsTrue();
    }

    // A later selection of the transaction makes a cycle, and its link throws. The transaction then
    // discards that selection, and the discard removes its pin. The earlier selection removed its pin
    // at its link, and its undo adds no pin. Thus, each new stream disconnects when it fires with no
    // listener.
    [Test]
    public async Task ASelectionWhoseLinkMakesACycleLeavesNoPin()
    {
        StreamSink<int> first = Stream.CreateSink<int>();
        StreamSink<int> source = Stream.CreateSink<int>();
        Stream<int> second = source.Map(static x => x + 1);
        CellSink<Stream<int>> outer = Cell.CreateSink<Stream<int>>(first);
        CellSink<Stream<int>> cyclicOuter = Cell.CreateSink<Stream<int>>(first);
        Stream<int> cyclicOutput = cyclicOuter.SwitchS();
        Stream<int> cyclic = cyclicOutput.Map(static x => x + 100);
        using IListener listener = outer.SwitchS().Listen(static _ => { });
        using IListener cyclicListener = cyclicOutput.Listen(static _ => { });
        bool threw = false;

        try
        {
            Transaction.RunVoid(() =>
            {
                outer.Send(second);
                cyclicOuter.Send(cyclic);
            });
        }
        catch (DependencyCycleException)
        {
            threw = true;
        }

        source.Send(1);
        first.Send(2);

        await Assert.That(threw).IsTrue();
        await Assert.That(IsUnlinked(second)).IsTrue();
        await Assert.That(IsUnlinked(cyclic)).IsTrue();
    }

    // The link of the second selection throws. The link of the third selection does not run, and the
    // transaction discards it. The discard removes the pin of its new stream. Thus, that stream
    // disconnects when it fires with no listener.
    [Test]
    public async Task ASelectionAfterALinkThatThrowsLeavesNoPin()
    {
        StreamSink<int> first = Stream.CreateSink<int>();
        StreamSink<int> source = Stream.CreateSink<int>();
        Stream<int> second = source.Map(static x => x + 1);
        Stream<int> third = source.Map(static x => x + 2);
        CellSink<Stream<int>> outer = Cell.CreateSink<Stream<int>>(first);
        CellSink<Stream<int>> cyclicOuter = Cell.CreateSink<Stream<int>>(first);
        CellSink<Stream<int>> lastOuter = Cell.CreateSink<Stream<int>>(first);
        Stream<int> cyclicOutput = cyclicOuter.SwitchS();
        using IListener listener = outer.SwitchS().Listen(static _ => { });
        using IListener cyclicListener = cyclicOutput.Listen(static _ => { });
        using IListener lastListener = lastOuter.SwitchS().Listen(static _ => { });
        bool threw = false;

        try
        {
            Transaction.RunVoid(() =>
            {
                outer.Send(second);
                cyclicOuter.Send(cyclicOutput.Map(static x => x + 100));
                lastOuter.Send(third);
            });
        }
        catch (DependencyCycleException)
        {
            threw = true;
        }

        source.Send(1);

        await Assert.That(threw).IsTrue();
        await Assert.That(ReferenceEquals(objA: lastOuter.Sample(), objB: first)).IsTrue();
        await Assert.That(IsUnlinked(third)).IsTrue();
    }

    // A merge of item streams pins each new stream of its list until its link, as a switch does. An
    // earlier merge removes its pins at its link, and its undo adds none. The later merge makes a
    // cycle, and the discard of its list removes its pins. Thus, each new stream disconnects when it
    // fires with no listener.
    [Test]
    public async Task AListWhoseLinkMakesACycleLeavesNoPin()
    {
        StreamSink<int> first = Stream.CreateSink<int>();
        StreamSink<int> source = Stream.CreateSink<int>();
        Stream<int> second = source.Map(static x => x + 1);
        CellSink<IReadOnlyList<Stream<int>>> list = Cell.CreateSink<IReadOnlyList<Stream<int>>>([first]);
        CellSink<IReadOnlyList<Stream<int>>> cyclicList = Cell.CreateSink<IReadOnlyList<Stream<int>>>([first]);
        Stream<int> cyclicOutput = cyclicList.OrElseStreams(static stream => stream);
        Stream<int> cyclic = cyclicOutput.Map(static x => x + 100);
        using IListener listener = list.OrElseStreams(static stream => stream).Listen(static _ => { });
        using IListener cyclicListener = cyclicOutput.Listen(static _ => { });
        bool threw = false;

        try
        {
            Transaction.RunVoid(() =>
            {
                list.Send([second]);
                cyclicList.Send([cyclic]);
            });
        }
        catch (DependencyCycleException)
        {
            threw = true;
        }

        source.Send(1);
        first.Send(2);

        await Assert.That(threw).IsTrue();
        await Assert.That(IsUnlinked(second)).IsTrue();
        await Assert.That(IsUnlinked(cyclic)).IsTrue();
    }

    // The link of a switch throws, thus the link of the merge after it does not run. The transaction
    // discards the list, and the discard removes the pin of its new stream. Thus, that stream
    // disconnects when it fires with no listener.
    [Test]
    public async Task AListAfterALinkThatThrowsLeavesNoPin()
    {
        StreamSink<int> first = Stream.CreateSink<int>();
        StreamSink<int> source = Stream.CreateSink<int>();
        Stream<int> third = source.Map(static x => x + 2);
        CellSink<Stream<int>> cyclicOuter = Cell.CreateSink<Stream<int>>(first);
        CellSink<IReadOnlyList<Stream<int>>> lastList = Cell.CreateSink<IReadOnlyList<Stream<int>>>([first]);
        Stream<int> cyclicOutput = cyclicOuter.SwitchS();
        using IListener cyclicListener = cyclicOutput.Listen(static _ => { });
        using IListener lastListener = lastList.OrElseStreams(static stream => stream).Listen(static _ => { });
        bool threw = false;

        try
        {
            Transaction.RunVoid(() =>
            {
                cyclicOuter.Send(cyclicOutput.Map(static x => x + 100));
                lastList.Send([third]);
            });
        }
        catch (DependencyCycleException)
        {
            threw = true;
        }

        source.Send(1);

        await Assert.That(threw).IsTrue();
        await Assert.That(ReferenceEquals(objA: lastList.Sample()[0], objB: first)).IsTrue();
        await Assert.That(IsUnlinked(third)).IsTrue();
    }

    // The selection links the output in the last phase, and not in the drain. The new stream here
    // has a higher rank than the output. Thus, the link increases the rank of the output and of the
    // merge after it. In the drain, the merge can be in the middle of its entries at that time. The
    // change of rank then loses their sequence, and the merge sent 62 and then 826. The graph is
    // from a seed of a random test, and its ranks cause the condition.
    [Test]
    public async Task ASelectionOfAStreamOfHigherRankDoesNotFireAMergeAfterTheSwitchTwoTimes()
    {
        StreamSink<int> s0 = Stream.CreateSink<int>();
        StreamSink<int> s1 = Stream.CreateSink<int>();
        StreamSink<int> s2 = Stream.CreateSink<int>();
        StreamSink<int> s3 = Stream.CreateSink<int>();
        Stream<int> three = s1.Merge(stream2: s2, s3: s0).Map(static p => Sum(a: p.Item1, b: p.Item2, c: p.Item3));
        Stream<int> two = s3.Merge(stream2: s1, f: static (x, y) => (x + 2 * y) % 1009);
        Stream<int> mapped = three.Map(static x => (x * 3 + 1) % 1009);
        Stream<int> high = new List<Stream<int>> { three, s3, two, s3 }.OrElse();
        Cell<int> sum = two.Accum(initialState: 0, f: static (x, s) => (s + x) % 1009);
        Stream<int>[] pool = [s1, three, high];
        Stream<int> switched = sum.Map(v => pool[v % pool.Length]).SwitchS();

        Stream<int> other = s3.Filter(static x => x % 2 != 0)
            .Merge(stream2: s3, s3: s0)
            .Map(static p => Sum(a: p.Item1, b: p.Item2, c: p.Item3));

        Stream<int> merged = new List<Stream<int>> { two, mapped, s3, switched, other }.OrElse();
        List<int> received = [];
        IListener? listener = null;

        Transaction.RunVoid(() =>
        {
            s3.Send(16);
            s1.Send(23);
            s0.Send(34);
            listener = merged.Listen(received.Add);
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
        CellSink<int> first = Cell.CreateSink(1);
        CellSink<int> second = Cell.CreateSink(10);
        CellSink<Cell<int>> outer = Cell.CreateSink<Cell<int>>(first);
        int outerBefore = outer.Updates().Node.GetListenersCopy().Count;
        int firstBefore = first.Updates().Node.GetListenersCopy().Count;
        Cell<int> switched = outer.SwitchC();

        IListener listener = switched.Updates().Listen(static _ => { });
        int outerLinked = outer.Updates().Node.GetListenersCopy().Count;
        int firstLinked = first.Updates().Node.GetListenersCopy().Count;
        listener.Dispose();
        first.Send(2);
        bool unlinked = ((DemandStreamNode<int>)switched.Updates().Node).IsUnlinked;
        int outerAfter = outer.Updates().Node.GetListenersCopy().Count;
        int firstAfter = first.Updates().Node.GetListenersCopy().Count;

        int afterFirst = switched.Sample();
        outer.Send(second);
        second.Send(20);
        int afterSecond = switched.Sample();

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
        CellSink<int> first = Cell.CreateSink(1);
        CellSink<int> second = Cell.CreateSink(10);
        CellSink<Cell<int>> outer = Cell.CreateSink<Cell<int>>(first);
        Cell<int> switched = outer.SwitchC();
        List<int> received = [];

        switched.Updates().Listen(static _ => { }).Dispose();
        first.Send(2);
        outer.Send(second);

        using IListener listener = switched.Updates().Listen(received.Add);
        int afterLink = switched.Sample();
        first.Send(3);
        second.Send(30);
        outer.Send(first);
        first.Send(4);

        await Assert.That(afterLink).IsEqualTo(10);
        await Assert.That(received).IsEquivalentTo(expected: [30, 3, 4], ordering: CollectionOrdering.Matching);
        await Assert.That(switched.Sample()).IsEqualTo(4);
    }

    // The selection fires with no listener, which queues the unlink, and the outer cell selects a new
    // cell in the same transaction. That selection must not keep a link to the unlinked switch.
    [Test]
    public async Task ASwitchOfCellsKeepsNoLinkFromASelectionInTheTransactionOfTheUnlink()
    {
        CellSink<int> first = Cell.CreateSink(1);
        CellSink<int> second = Cell.CreateSink(10);
        CellSink<Cell<int>> outer = Cell.CreateSink<Cell<int>>(first);
        Cell<int> switched = outer.SwitchC();
        int secondBefore = second.Updates().Node.GetListenersCopy().Count;

        switched.Updates().Listen(static _ => { }).Dispose();

        Transaction.RunVoid(() =>
        {
            first.Send(2);
            outer.Send(second);
        });

        await Assert.That(((DemandStreamNode<int>)switched.Updates().Node).IsUnlinked).IsTrue();
        await Assert.That(second.Updates().Node.GetListenersCopy().Count).IsEqualTo(secondBefore);
        await Assert.That(switched.Sample()).IsEqualTo(10);
    }

    // SwitchB uses the same switch as SwitchC. A behavior has no updates of its own, thus a snapshot
    // reads it.
    [Test]
    public async Task ASwitchOfBehaviorsWithNoListenerReadsTheSelectionOfNow()
    {
        CellSink<int> first = Cell.CreateSink(1);
        CellSink<int> second = Cell.CreateSink(10);
        CellSink<Behavior<int>> outer = Cell.CreateSink(first.AsBehavior());
        Behavior<int> switched = outer.SwitchB();

        switched.Updates().Listen(static _ => { }).Dispose();
        first.Send(2);
        bool unlinked = ((DemandStreamNode<int>)switched.Updates().Node).IsUnlinked;
        outer.Send(second.AsBehavior());
        second.Send(20);

        await Assert.That(unlinked).IsTrue();
        await Assert.That(switched.Sample()).IsEqualTo(20);
    }

    // A listen in a transaction that fails stays, as each link that the body made does. Thus, a
    // switch that links again in that transaction must keep its new selection.
    [Test]
    public async Task ASwitchOfCellsThatLinksAgainInAFailedTransactionFollowsItsSelection()
    {
        CellSink<int> first = Cell.CreateSink(1);
        CellSink<Cell<int>> outer = Cell.CreateSink<Cell<int>>(first);
        Cell<int> switched = outer.SwitchC();
        List<int> received = [];
        IListener? listener = null;

        switched.Updates().Listen(static _ => { }).Dispose();
        first.Send(2);

        try
        {
            Transaction.RunVoid(() =>
            {
                listener = switched.Updates().Listen(received.Add);
                throw new InvalidOperationException("fail");
            });
        }
        catch (InvalidOperationException)
        {
        }

        first.Send(3);
        listener?.Dispose();

        await Assert.That(received).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
    }

    // The same for a switch of streams, which selects again at rank zero.
    [Test]
    public async Task ASwitchOfStreamsThatLinksAgainInAFailedTransactionFollowsItsSelection()
    {
        StreamSink<int> first = Stream.CreateSink<int>();
        CellSink<Stream<int>> outer = Cell.CreateSink<Stream<int>>(first);
        Stream<int> switched = outer.SwitchS();
        List<int> received = [];
        IListener? listener = null;

        switched.Listen(static _ => { }).Dispose();
        first.Send(1);

        try
        {
            Transaction.RunVoid(() =>
            {
                listener = switched.Listen(received.Add);
                throw new InvalidOperationException("fail");
            });
        }
        catch (InvalidOperationException)
        {
        }

        first.Send(2);
        listener?.Dispose();

        await Assert.That(received).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
    }

    // A map that unlinks keeps its committed value for the version of its source. Thus, a read does
    // not run the function again. Otherwise, a function that makes a cell makes a second cell.
    [Test]
    public async Task AMapThatUnlinksKeepsTheValueOfItsFunction()
    {
        CellSink<int> source = Cell.CreateSink(1);
        int calls = 0;

        Cell<int> mapped = source.Map(v =>
        {
            calls++;
            return v * 10;
        });

        mapped.Updates().Listen(static _ => { }).Dispose();
        source.Send(2);
        int callsAfterUnlink = calls;
        int first = mapped.Sample();
        int second = mapped.Sample();

        await Assert.That(((DemandStreamNode<int>)mapped.Updates().Node).IsUnlinked).IsTrue();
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
        CellSink<Cell<int>> outer = Cell.CreateSink<Cell<int>>(s[0]);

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
            outer.SwitchC,
            () => outer.SwitchC().Map(static a => a - 1)
        ];

        Cell<int>[] listened = [.. kinds.Select(static k => k())];
        Cell<int>[] unlistened = [.. kinds.Select(static k => k())];
        List<IListener> listeners = [.. listened.Select(static c => c.UpdatesImpl.Listen(static _ => { }))];

        foreach (Cell<int> c in unlistened)
        {
            c.UpdatesImpl.Listen(static _ => { }).Dispose();
        }

        for (int i = 0; i < s.Length; i++)
        {
            s[i].Send(i + 11);
        }

        bool unlinkedBefore = unlistened.All(static c => ((DemandStreamNode<int>)c.Updates().Node).IsUnlinked);

        Action[] rounds =
        [
            .. Enumerable.Range(start: 0, count: s.Length).Select(i => (Action)(() => s[i].Send(100 * (i + 1)))),
            () => outer.Send(s[1]),
            () =>
            {
                outer.Send(s[2]);
                s[2].Send(999);
            }
        ];

        LazySample<int>[][] lazies =
        [
            .. rounds.Select(send => Transaction.Run(() =>
            {
                send();
                return listened.Concat(unlistened).Select(static c => c.SampleLazy()).ToArray();
            }))
        ];

        int[] expected = [.. lazies.SelectMany(l => l.Take(kinds.Length)).Select(static l => l.Force())];
        int[] actual = [.. lazies.SelectMany(l => l.Skip(kinds.Length)).Select(static l => l.Force())];

        bool unlinkedAfter = unlistened.All(static c => ((DemandStreamNode<int>)c.Updates().Node).IsUnlinked);
        int[] sampledAfter = [.. unlistened.Select(static c => c.Sample())];
        int[] listenedAfter = [.. listened.Select(static c => c.Sample())];

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }

        await Assert.That(unlinkedBefore).IsTrue();
        await Assert.That(unlinkedAfter).IsTrue();
        await Assert.That(actual).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
        await Assert.That(sampledAfter).IsEquivalentTo(expected: listenedAfter, ordering: CollectionOrdering.Matching);
    }

    // A read in the last phase gives the value at the end of the transaction. An unlinked cell pulls
    // that value from the pending updates of its inputs. Each type of derived cell must give the value
    // of a copy with a listener. A round with no send reads the committed values. No selection here
    // builds a cell, because a cell that a read in the last phase builds queues work in that phase.
    [Test]
    public async Task AReadAtTheCloseOfAnUnlinkedCellGivesTheValueAtTheEndOfItsTransaction()
    {
        CellSink<int>[] s = [.. Enumerable.Range(start: 1, count: 8).Select(static i => Cell.CreateSink(i))];
        Cell<int>[] inputs = [.. s];
        CellSink<Cell<int>> outer = Cell.CreateSink<Cell<int>>(s[0]);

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
            outer.SwitchC,
            () => outer.SwitchC().Map(static a => a - 1)
        ];

        Cell<int>[] listened = [.. kinds.Select(static k => k())];
        Cell<int>[] unlistened = [.. kinds.Select(static k => k())];
        List<IListener> listeners = [.. listened.Select(static c => c.UpdatesImpl.Listen(static _ => { }))];

        foreach (Cell<int> c in unlistened)
        {
            c.UpdatesImpl.Listen(static _ => { }).Dispose();
        }

        for (int i = 0; i < s.Length; i++)
        {
            s[i].Send(i + 11);
        }

        bool unlinkedBefore = unlistened.All(static c => ((DemandStreamNode<int>)c.Updates().Node).IsUnlinked);

        Action[] rounds =
        [
            static () => { },
            .. Enumerable.Range(start: 0, count: s.Length).Select(i => (Action)(() => s[i].Send(100 * (i + 1)))),
            () =>
            {
                s[0].Send(7);
                s[3].Send(8);
                s[7].Send(9);
            },
            () => outer.Send(s[1]),
            () => s[1].Send(555),
            () => s[0].Send(666),
            () =>
            {
                outer.Send(s[2]);
                s[2].Send(999);
            },
            () => outer.Send(s[2])
        ];

        List<int> expected = [];
        List<int> actual = [];

        foreach (Action send in rounds)
        {
            actual.AddRange(ReadEachAtTheClose(send));
            expected.AddRange(listened.Select(static c => c.Sample()));
        }

        bool unlinkedAfter = unlistened.All(static c => ((DemandStreamNode<int>)c.Updates().Node).IsUnlinked);

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }

        await Assert.That(unlinkedBefore).IsTrue();
        await Assert.That(unlinkedAfter).IsTrue();
        await Assert.That(actual).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);

        return;

        // Runs the send in a transaction, and reads each unlistened cell in a last action of it.
        int[] ReadEachAtTheClose(Action send) =>
            TransactionInternal.Apply(code: (transaction, _) =>
            {
                send();

                int[] values = new int[unlistened.Length];

                transaction.Last(() =>
                {
                    for (int i = 0; i < unlistened.Length; i++)
                    {
                        values[i] = unlistened[i].PendingOrCurrent();
                    }
                });

                return values;
            });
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
        CellSink<int> source = Cell.CreateSink(1);
        CellSink<int> other = Cell.CreateSink(0);

        Cell<int> derived =
            shape == "lift"
                ? source.Lift(cell2: other, f: static (x, y) => 100 / x + y)
                : source.Map(static x => 100 / x);

        Func<Action<int>, IListener> listen =
            shape == "updates of a map"
                ? derived.Updates().Listen
                : derived.Listen;

        // The cell has no listener, thus it is not linked, and the zero commits.
        source.Send(2);
        source.Send(0);

        await Assert.That(() => listen(static _ => { })).ThrowsExactly<DivideByZeroException>();

        int targetsAfterTheFailure = derived.Updates().Node.GetListenersCopy().Count;
        source.Send(5);
        List<int> got = [];

        using IListener listener = listen(got.Add);
        source.Send(10);
        source.Send(20);

        int[] expected = shape == "updates of a map" ? [10, 5] : [20, 10, 5];

        await Assert.That(targetsAfterTheFailure).IsEqualTo(0);
        await Assert.That(got).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
        await Assert.That(derived.Sample()).IsEqualTo(5);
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
        CellSink<int> source = Cell.CreateSink(1);
        Cell<int> derived = source.Map(static x => 100 / x);
        StreamSink<int> plain = Stream.CreateSink<int>();

        Stream<int> stream =
            shape switch
            {
                "merge, the cell first" => derived.Updates().OrElse(plain),
                "merge, the cell second" => plain.OrElse(derived.Updates()),
                _ => derived.Updates().Filter(static _ => true)
            };

        // The stream and the updates of the cell unlink at the first firing with no listener. Thus,
        // the zero commits, and the next listen links them again.
        source.Send(2);
        source.Send(0);
        bool unlinkedBefore = IsUnlinked(stream) && IsUnlinked(derived.Updates());

        await Assert.That(() => stream.Listen(static _ => { })).ThrowsExactly<DivideByZeroException>();

        bool unlinkedAfter = IsUnlinked(stream) && IsUnlinked(derived.Updates());
        int linksOfThePlainStream = plain.Node.GetListenersCopy().Count;
        source.Send(5);
        List<int> got = [];

        using IListener listener = stream.Listen(got.Add);
        plain.Send(7);
        source.Send(10);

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
        StreamSink<int> s = Stream.CreateSink<int>();
        CellSink<int> c = Cell.CreateSink(1);
        CellSink<bool> open = Cell.CreateSink(true);
        bool transactionOpen = Transaction.IsActive();

        Stream<int> built = op switch
        {
            "Map" => s.Map(static x => x * 10),
            "MapTo" => s.MapTo(7),
            "Filter" => s.Filter(static x => x > 0),
            "FilterSome" => s.Map(Maybe.Some).FilterSome(),
            "Choose" => s.Choose(static x => Maybe.Some(x + 1)),
            "Gate" => s.Gate(open),
            "Snapshot" => s.Snapshot(c),
            "Snapshot1" => s.Snapshot(cell: c, f: static (x, v1) => x + v1),
            "Snapshot2" => s.Snapshot(cell1: c, cell2: c, f: static (x, v1, v2) => x + v1 + v2),
            "Snapshot3" => s.Snapshot(cell1: c, cell2: c, cell3: c, f: static (x, v1, v2, v3) => x + v1 + v2 + v3),
            "Snapshot4" => s.Snapshot(
                cell1: c,
                cell2: c,
                cell3: c,
                cell4: c,
                f: static (x, v1, v2, v3, v4) => x + v1 + v2 + v3 + v4),
            "Snapshot5" => s.Snapshot(
                cell1: c,
                cell2: c,
                cell3: c,
                cell4: c,
                cell5: c,
                f: static (x, v1, v2, v3, v4, v5) => x + v1 + v2 + v3 + v4 + v5),
            "Snapshot6" => s.Snapshot(
                cell1: c,
                cell2: c,
                cell3: c,
                cell4: c,
                cell5: c,
                cell6: c,
                f: static (x, v1, v2, v3, v4, v5, v6) => x + v1 + v2 + v3 + v4 + v5 + v6),
            "Snapshot7" => s.Snapshot(
                cell1: c,
                cell2: c,
                cell3: c,
                cell4: c,
                cell5: c,
                cell6: c,
                cell7: c,
                f: static (x, v1, v2, v3, v4, v5, v6, v7) => x + v1 + v2 + v3 + v4 + v5 + v6 + v7),
            "Snapshot8" => s.Snapshot(
                cell1: c,
                cell2: c,
                cell3: c,
                cell4: c,
                cell5: c,
                cell6: c,
                cell7: c,
                cell8: c,
                f: static (x, v1, v2, v3, v4, v5, v6, v7, v8) => x + v1 + v2 + v3 + v4 + v5 + v6 + v7 + v8),
            "Once" => s.Once(),
            "Split" => Operational.Split<int, int[]>(s.Map(static x => new[] { x + 1 })),
            "Defer" => Operational.Defer(s),
            _ => throw new ArgumentOutOfRangeException(paramName: nameof(op))
        };

        List<int> got = [];
        IListener listener = built.Listen(got.Add);
        s.Send(2);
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

        Stream<DateTime> alarm = timers.At(Cell.Constant(Maybe<DateTime>.None));
        List<DateTime> got = [];
        IListener listener = alarm.Listen(got.Add);
        listener.Dispose();

        await Assert.That(transactionOpen).IsFalse();
        await Assert.That(got).IsEmpty();
    }

    private static bool IsUnlinked<T>(Stream<T> s) => ((DemandStreamNode<T>)s.Node).IsUnlinked;

    private static int Sum(Maybe<int> a, Maybe<int> b, Maybe<int> c) =>
        (a.Match(onSome: static v => v, onNone: static () => 500) +
         3 * b.Match(onSome: static v => v, onNone: static () => 700) +
         5 * c.Match(onSome: static v => v, onNone: static () => 900)) % 1009;
}
