using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

public sealed class NodeTests
{
    // The target of a link holds a delegate or an action as an object. The tests link with a delegate that
    // does nothing.
    private static readonly Action<TransactionInternal, int> NoAction = static (_, _) => { };

    // The shared rank-zero node takes the initial entry of a value listener and the first selection of
    // a switch of streams. Those go into no list, and the list of the node stays null.
    [Test]
    public async Task TheSharedRankZeroNodeTakesNoRegistration()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        CellSink<Stream<int>> selectorCellSink = Cell.CreateSink(Stream.Never<int>());

        using IListener firstListener = cellSink.Listen(static _ => { });
        using IListener secondListener = selectorCellSink.SwitchS().Listen(static _ => { });

        await Assert.That(Node.RankZero.Entries).IsNull();
        await Assert.That(Node.RankZero.Rank).IsEqualTo(0);
    }

    [Test]
    public async Task TestNode()
    {
        Node<int> a = new();
        Node<int> b = new();

        TransactionInternal.Apply((transaction, _) =>
        {
            a.Link(
                transaction: transaction,
                action: NoAction,
                target: b);

            transaction.Prioritized(
                node: a,
                action: static _ =>
                {
                });

            return UnitInternal.Value;
        });

        await Assert.That(a.Rank).IsLessThan(b.Rank);
    }

    [Test]
    public async Task TestDependency()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Stream<int> stream = streamSink.Map(static v => v * 2);

        await Assert.That(streamSink.Node.Rank).IsLessThan(stream.Node.Rank);
    }

    [Test]
    public async Task TestSnapshot()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        StreamSink<Unit> streamSink = Stream.CreateSink<Unit>();

        Cell<int> cell =
            cellSink.Map(n =>
                {
                    Cell<int> cellLocal = Cell.Constant(0);

                    if (n > 0)
                    {
                        for (int i = 0; i < 50; i++)
                        {
                            cellLocal = cellLocal.Map(static v => v);
                        }
                    }

                    return n > 1 ? cellLocal : streamSink.Snapshot(cellLocal).Hold(0);
                })
                .SwitchC();

        // A node with no listener unlinks after one firing, and then its rank does not change. Thus, the
        // updates whose rank this test reads have a listener.
        using IListener listener = cell.UpdatesImpl.Listen(static _ => { });
        long rank1 = cell.UpdatesImpl.Node.Rank;

        cellSink.Send(1);

        long rank2 = cell.UpdatesImpl.Node.Rank;

        cellSink.Send(2);

        long rank3 = cell.UpdatesImpl.Node.Rank;

        await Assert.That(rank1).IsEqualTo(rank2);
        await Assert.That(rank2).IsLessThan(rank3);
    }

    [Test]
    public async Task TestRankAfterTheOnlyListenerIsRemoved()
    {
        Node<int> a = new();
        Node<int> b = new();
        Node<int> c = new();
        Node<int> d = new() { Rank = 10 };

        TransactionInternal.Apply((transaction, _) =>
        {
            a.Link(transaction: transaction, action: NoAction, target: b);
            Node<int>.Target bc = b.Link(transaction: transaction, action: NoAction, target: c);
            b.RemoveListener(bc);
            d.Link(transaction: transaction, action: NoAction, target: b);

            return UnitInternal.Value;
        });

        await Assert.That(b.Rank).IsEqualTo(11);
        await Assert.That(c.Rank).IsEqualTo(2);

        TransactionInternal.Apply((transaction, _) =>
        {
            b.Link(transaction: transaction, action: NoAction, target: c);

            return UnitInternal.Value;
        });

        await Assert.That(c.Rank).IsEqualTo(12);
    }

    [Test]
    public async Task TestRankAfterAllListenersInTheSetAreRemoved()
    {
        Node<int> a = new();
        Node<int> b = new();
        Node<int> c = new();
        Node<int> e = new();
        Node<int> d = new() { Rank = 10 };
        Node<int> g = new() { Rank = 20 };
        int cRankAfterFirstRemoval = 0;
        int eRankAfterFirstRemoval = 0;
        int bRankAfterSecondRemoval = 0;
        int eRankAfterSecondRemoval = 0;

        TransactionInternal.Apply((transaction, _) =>
        {
            a.Link(transaction: transaction, action: NoAction, target: b);
            Node<int>.Target bc = b.Link(transaction: transaction, action: NoAction, target: c);
            Node<int>.Target be = b.Link(transaction: transaction, action: NoAction, target: e);
            b.RemoveListener(bc);
            d.Link(transaction: transaction, action: NoAction, target: b);
            cRankAfterFirstRemoval = c.Rank;
            eRankAfterFirstRemoval = e.Rank;
            b.RemoveListener(be);
            g.Link(transaction: transaction, action: NoAction, target: b);
            bRankAfterSecondRemoval = b.Rank;
            eRankAfterSecondRemoval = e.Rank;
            b.Link(transaction: transaction, action: NoAction, target: e);

            return UnitInternal.Value;
        });

        await Assert.That(cRankAfterFirstRemoval).IsEqualTo(2);
        await Assert.That(eRankAfterFirstRemoval).IsEqualTo(12);
        await Assert.That(bRankAfterSecondRemoval).IsEqualTo(21);
        await Assert.That(eRankAfterSecondRemoval).IsEqualTo(12);
        await Assert.That(e.Rank).IsEqualTo(22);
    }

    // Code in a transaction catches the cycle of a link, and the transaction goes on. Two nodes of the
    // path have entries in the queue, thus the walk gives them to the transaction to rerank. The
    // ranks go back, thus each entry runs one time, before the entry of the node of rank 3.
    [Test]
    public async Task ACycleThatATransactionCatchesKeepsTheEntriesOfThePathInTheirSequence()
    {
        Node<int> a = new();
        Node<int> b = new();
        Node<int> c = new();
        Node<int> other = new() { Rank = 3 };
        List<string> order = [];
        bool threw = false;

        TransactionInternal.Apply((transaction, _) =>
        {
            a.Link(transaction: transaction, action: NoAction, target: b);
            b.Link(transaction: transaction, action: NoAction, target: c);
            transaction.Prioritized(node: other, action: _ => order.Add("other"));
            transaction.Prioritized(node: b, action: _ => order.Add("b"));
            transaction.Prioritized(node: c, action: _ => order.Add("c"));

            try
            {
                c.Link(transaction: transaction, action: NoAction, target: a);
            }
            catch (DependencyCycleException)
            {
                threw = true;
            }

            return UnitInternal.Value;
        });

        await Assert.That(threw).IsTrue();
        await Assert.That(a.Rank).IsEqualTo(0);
        await Assert.That(b.Rank).IsEqualTo(1);
        await Assert.That(c.Rank).IsEqualTo(2);
        await Assert.That(order).IsEquivalentTo(expected: ["b", "c", "other"], ordering: CollectionOrdering.Matching);
    }

    // The walk increases the rank of c two times: through a, and then through the longer path of
    // b1, b2, and b3. The last increase goes back first, thus c gets the rank that it had before
    // the link.
    [Test]
    public async Task ACycleThatRaisesANodeTwoTimesPutsBackItsFirstRank()
    {
        Node<int> o = new();
        Node<int> a = new();
        Node<int> b1 = new();
        Node<int> b2 = new();
        Node<int> b3 = new();
        Node<int> c = new();
        Node<int> d = new();
        Node<int> s = new() { Rank = 20 };
        int cRankBefore = 0;
        int cRankAfter = 0;

        TransactionInternal.Apply((transaction, _) =>
        {
            o.Link(transaction: transaction, action: NoAction, target: a);
            a.Link(transaction: transaction, action: NoAction, target: c);
            o.Link(transaction: transaction, action: NoAction, target: b1);
            b1.Link(transaction: transaction, action: NoAction, target: b2);
            b2.Link(transaction: transaction, action: NoAction, target: b3);
            b3.Link(transaction: transaction, action: NoAction, target: c);
            o.Link(transaction: transaction, action: NoAction, target: d);
            d.Link(transaction: transaction, action: NoAction, target: s);
            cRankBefore = c.Rank;

            try
            {
                s.Link(transaction: transaction, action: NoAction, target: o);
            }
            catch (DependencyCycleException)
            {
                cRankAfter = c.Rank;
            }

            return UnitInternal.Value;
        });

        await Assert.That(cRankBefore).IsEqualTo(4);
        await Assert.That(cRankAfter).IsEqualTo(4);
        await Assert.That(o.Rank).IsEqualTo(0);
        await Assert.That(s.Rank).IsEqualTo(20);
    }
}
