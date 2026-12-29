using System;
using System.Collections.Generic;
// ReSharper disable once RedundantUsingDirective - .NET 11 has a Max for a span, and the other targets take Max from LINQ.
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers an entry in the prioritized queue that changes the rank of its own
///     node. A change of rank puts each entry of the node in the queue again.
///     Thus, an entry that the node holds can run a second time.
/// </summary>
public sealed class PrioritizedTests
{
    // The target of a link holds a delegate or an action as an object. The tests link with a delegate that
    // does nothing.
    private static readonly Action<TransactionInternal, int> NoAction = static (_, _) => { };

    [Test]
    public async Task AnEntryThatRaisesTheRankOfItsOwnNodeRunsOnce()
    {
        Node<int> own = new();
        int runs = 0;

        TransactionInternal.Apply((transaction, _) =>
        {
            Node<int> high = Chain(transaction: transaction, length: 3);

            // An entry with a higher rank stays in the queue after the first entry runs. Thus, the
            // close examines the queue again after the change of rank.
            Node<int> later = Chain(transaction: transaction, length: 5);
            transaction.Prioritized(node: later, action: static _ => { });

            transaction.Prioritized(
                node: own,
                action: t =>
                {
                    runs++;
                    high.Link(transaction: t, action: NoAction, target: own);
                });

            return UnitInternal.Value;
        });

        await Assert.That(runs).IsEqualTo(1);
    }

    // An entry that throws does not get to the step that removes it from its node. A change of rank
    // in a subsequent transaction then puts it in the queue again. The close applies a change of rank
    // only while the queue holds an entry. Thus, the subsequent transaction also queues one.
    [Test]
    public async Task AnEntryThatThrowsDoesNotRunInASubsequentTransaction()
    {
        Node<int> own = new();
        int runs = 0;

        await Assert.That(() =>
                TransactionInternal.Apply((transaction, _) =>
                {
                    transaction.Prioritized(
                        node: own,
                        action: _ =>
                        {
                            runs++;
                            throw new InvalidOperationException("abort");
                        });

                    return UnitInternal.Value;
                }))
            .ThrowsExactly<InvalidOperationException>();

        TransactionInternal.Apply((transaction, _) =>
        {
            Chain(transaction: transaction, length: 3).Link(transaction: transaction, action: NoAction, target: own);
            transaction.Prioritized(node: new Node<int>(), action: static _ => { });
            return UnitInternal.Value;
        });

        await Assert.That(runs).IsEqualTo(1);
    }

    // The queue starts each transaction empty. Its minimum rank is then above its maximum rank,
    // and the first entry sets the minimum rank. A second entry below the first lowers it. Thus,
    // the two run in rank order and not in queue order.
    [Test]
    public async Task EntriesQueuedDeepFirstRunInRankOrder()
    {
        List<int> order = [];

        TransactionInternal.Apply((transaction, _) =>
        {
            Node<int> deep = Chain(transaction: transaction, length: 5);
            Node<int> shallow = Chain(transaction: transaction, length: 2);
            transaction.Prioritized(node: deep, action: _ => order.Add(5));
            transaction.Prioritized(node: shallow, action: _ => order.Add(2));
            return UnitInternal.Value;
        });

        await Assert.That(order).IsEquivalentTo(expected: [2, 5], ordering: CollectionOrdering.Matching);
    }

    // The queue empties when the only entry runs, and the entry then queues one below its own
    // rank. The queue resets before the action runs, thus the new entry sets the minimum rank
    // again, and runs in the same transaction.
    [Test]
    public async Task AnEntryThatEmptiesTheQueueCanQueueAnEntryBelowItsRank()
    {
        List<int> order = [];

        TransactionInternal.Apply((transaction, _) =>
        {
            Node<int> deep = Chain(transaction: transaction, length: 5);
            Node<int> shallow = Chain(transaction: transaction, length: 2);

            transaction.Prioritized(
                node: deep,
                action: t =>
                {
                    order.Add(5);
                    t.Prioritized(node: shallow, action: _ => order.Add(2));
                });

            return UnitInternal.Value;
        });

        await Assert.That(order).IsEquivalentTo(expected: [5, 2], ordering: CollectionOrdering.Matching);
    }

    // The queue finds the next rank with an entry from one bit for each rank and one bit for each
    // word of 64 ranks. These ranks are at the two sides of the limits of a word and of 4,096
    // ranks. The test queues them out of rank order. Thus, each one goes in below, above, or
    // between ranks that hold an entry.
    [Test]
    public async Task EntriesFarApartRunInRankOrder()
    {
        int[] depths = [4097, 1, 64, 10_000, 63, 4096, 65, 4095, 0];
        List<int> order = [];

        TransactionInternal.Apply((transaction, _) =>
        {
            Node<int>[] nodes = ChainWithNodesAt(transaction: transaction, depths: depths);

            for (int i = 0; i < depths.Length; i++)
            {
                int depth = depths[i];
                transaction.Prioritized(node: nodes[i], action: _ => order.Add(depth));
            }

            return UnitInternal.Value;
        });

        await Assert.That(order)
            .IsEquivalentTo(expected: [0, 1, 63, 64, 65, 4095, 4096, 4097, 10_000], ordering: CollectionOrdering.Matching);
    }

    // An entry queues one between two ranks that hold an entry, and one far below the deep entry.
    // Each runs before the deep entry.
    [Test]
    public async Task AnEntryQueuedBetweenFarRanksRunsInRankOrder()
    {
        List<int> order = [];

        TransactionInternal.Apply((transaction, _) =>
        {
            Node<int>[] nodes = ChainWithNodesAt(transaction: transaction, depths: [2, 3, 70, 4100, 5000]);
            transaction.Prioritized(node: nodes[4], action: _ => order.Add(5000));
            transaction.Prioritized(node: nodes[2], action: _ => order.Add(70));

            transaction.Prioritized(
                node: nodes[0],
                action: t =>
                {
                    order.Add(2);
                    t.Prioritized(node: nodes[3], action: _ => order.Add(4100));
                    t.Prioritized(node: nodes[1], action: _ => order.Add(3));
                });

            return UnitInternal.Value;
        });

        await Assert.That(order).IsEquivalentTo(expected: [2, 3, 70, 4100, 5000], ordering: CollectionOrdering.Matching);
    }

    // The first entry raises the rank of the node of the next entry far above the entry at rank
    // 100. The bucket at the lowest rank is then empty, and the queue must find rank 100 next.
    [Test]
    public async Task AnEntryMovedFarUpRunsAfterTheEntryThatItPassed()
    {
        Node<int> own = new();
        List<string> order = [];

        TransactionInternal.Apply((transaction, _) =>
        {
            Node<int>[] nodes = ChainWithNodesAt(transaction: transaction, depths: [1, 100, 4200]);
            Chain(transaction: transaction, length: 2).Link(transaction: transaction, action: NoAction, target: own);

            transaction.Prioritized(node: own, action: _ => order.Add("moved"));
            transaction.Prioritized(node: nodes[1], action: _ => order.Add("100"));

            transaction.Prioritized(
                node: nodes[0],
                action: t =>
                {
                    order.Add("1");
                    nodes[2].Link(transaction: t, action: NoAction, target: own);
                });

            return UnitInternal.Value;
        });

        await Assert.That(order).IsEquivalentTo(expected: ["1", "100", "moved"], ordering: CollectionOrdering.Matching);
    }

    // The first transaction leaves the bits of ranks 70 and 80 set when their buckets empty. The
    // second transaction must not use these ranks as ranks that hold an entry.
    [Test]
    public async Task EntriesAfterRanksThatAnEarlierTransactionEmptiedRunInRankOrder()
    {
        List<int> order = [];

        Node<int>[] nodes = TransactionInternal.Apply((transaction, _) =>
        {
            Node<int>[] chain = ChainWithNodesAt(transaction: transaction, depths: [2, 70, 80, 4100]);
            transaction.Prioritized(node: chain[2], action: _ => order.Add(80));
            transaction.Prioritized(node: chain[1], action: _ => order.Add(70));
            transaction.Prioritized(node: chain[0], action: _ => order.Add(2));

            return chain;
        });

        TransactionInternal.Apply((transaction, _) =>
        {
            transaction.Prioritized(node: nodes[3], action: _ => order.Add(4100));
            transaction.Prioritized(node: nodes[0], action: _ => order.Add(2));

            return UnitInternal.Value;
        });

        await Assert.That(order)
            .IsEquivalentTo(expected: [2, 70, 80, 2, 4100], ordering: CollectionOrdering.Matching);
    }

    // The net472 and netstandard2.0 builds count the bits with a table and not with BitOperations.
    // The test runs on net472 and on net10.0, thus it covers the two forms.
    [Test]
    public async Task TrailingZeroCountGivesThePositionOfTheLowestSetBit()
    {
        List<string> wrong = [];
        Random random = new(Seed: 59);

        for (int bit = 0; bit < 64; bit++)
        {
            Check(value: 1UL << bit, expected: bit);
            Check(value: (1UL << bit) | (1UL << 63), expected: bit);
            Check(value: ulong.MaxValue << bit, expected: bit);
        }

        byte[] bytes = new byte[8];

        for (int i = 0; i < 10_000; i++)
        {
            random.NextBytes(buffer: bytes);
            ulong value = BitConverter.ToUInt64(value: bytes, startIndex: 0) | (1UL << random.Next(maxValue: 64));
            int expected = 0;

            while (((value >> expected) & 1) == 0)
            {
                expected++;
            }

            Check(value: value, expected: expected);
        }

        await Assert.That(wrong).IsEmpty();

        return;

        void Check(ulong value, int expected)
        {
            int actual = EntryPriorityQueue.TrailingZeroCount(bits: value);

            if (actual != expected)
            {
                wrong.Add($"{value:X16}: {actual}, not {expected}");
            }
        }
    }

    // The raw stream of the switch shows each firing. Cell.Updates combines the firings of one
    // transaction, thus it does not show a second one.
    [Test]
    public async Task SwitchCToACellOfHigherRankFiresItsStreamOnce()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        Cell<int> deepCell = Cell.CreateSink(100);

        for (int i = 0; i < 10; i++)
        {
            deepCell = deepCell.Map(static x => x + 1);
        }

        CellSink<Cell<int>> selectorCellSink = Cell.CreateSink<Cell<int>>(cellSink);
        Cell<int> switchedCell = selectorCellSink.SwitchC();
        List<int> updates = [];

        using IListener listener = switchedCell.Updates().ListenImpl(updates.Add);

        selectorCellSink.Send(deepCell);

        await Assert.That(updates).IsEquivalentTo(expected: [110], ordering: CollectionOrdering.Matching);
    }

    // An entry that waits in the queue moves when a different entry raises the rank of its node. Its
    // node starts below the middle entry, and goes above it. Thus, the entry runs after the middle
    // entry, and not before it.
    [Test]
    public async Task AQueuedEntryRunsAtTheRankThatADifferentEntryGivesItsNode()
    {
        List<string> order = [];

        TransactionInternal.Apply((transaction, _) =>
        {
            Node<int> waiting = Chain(transaction: transaction, length: 2);
            Node<int> middle = Chain(transaction: transaction, length: 4);
            Node<int> deeper = Chain(transaction: transaction, length: 6);

            transaction.Prioritized(node: waiting, action: _ => order.Add("waiting"));
            transaction.Prioritized(node: middle, action: _ => order.Add("middle"));

            transaction.Prioritized(
                node: new Node<int>(),
                action: t =>
                {
                    order.Add("first");
                    deeper.Link(transaction: t, action: NoAction, target: waiting);
                });

            return UnitInternal.Value;
        });

        await Assert.That(order)
            .IsEquivalentTo(expected: ["first", "middle", "waiting"], ordering: CollectionOrdering.Matching);
    }

    // The same move, in a transaction that then fails. The queue starts the next transaction empty,
    // and the entry that moved does not run again.
    [Test]
    public async Task AQueuedEntryThatMovedDoesNotRunAfterItsTransactionFails()
    {
        List<string> order = [];

        await Assert.That(() =>
                TransactionInternal.Apply((transaction, _) =>
                {
                    Node<int> waiting = Chain(transaction: transaction, length: 2);
                    Node<int> middle = Chain(transaction: transaction, length: 4);
                    Node<int> deeper = Chain(transaction: transaction, length: 6);

                    transaction.Prioritized(node: waiting, action: _ => order.Add("waiting"));

                    transaction.Prioritized(
                        node: middle,
                        action: _ =>
                        {
                            order.Add("middle");
                            throw new InvalidOperationException("abort");
                        });

                    transaction.Prioritized(
                        node: new Node<int>(),
                        action: t =>
                        {
                            order.Add("first");
                            deeper.Link(transaction: t, action: NoAction, target: waiting);
                        });

                    return UnitInternal.Value;
                }))
            .ThrowsExactly<InvalidOperationException>();

        TransactionInternal.Apply((transaction, _) =>
        {
            transaction.Prioritized(node: Chain(transaction: transaction, length: 3), action: _ => order.Add("next"));
            return UnitInternal.Value;
        });

        await Assert.That(order)
            .IsEquivalentTo(expected: ["first", "middle", "next"], ordering: CollectionOrdering.Matching);
    }

    // The same move through the public operators. A switch goes to a cell 20 levels deep in the
    // transaction where a merge below the switch already has an entry. The merge then waits for the
    // value of the deep cell, and fires one time with the two values together.
    [Test]
    public async Task AMergeBelowASwitchToADeeperCellFiresOneTimeWithTheTwoValues()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<int> shallowCellSink = Cell.CreateSink(1);
        CellSink<int> deepCellSink = Cell.CreateSink(100);
        Cell<int> deepCell = deepCellSink;

        for (int i = 0; i < 20; i++)
        {
            deepCell = deepCell.Map(static x => x + 1);
        }

        CellSink<Cell<int>> selectorCellSink = Cell.CreateSink<Cell<int>>(shallowCellSink);
        List<int> seen = [];

        // The listen is in a later transaction than the switch. The updates of a switch also give its
        // initial value in the transaction that makes the switch, and this test is not about that.
        Stream<int> mergedStream =
            Transaction.Run(() =>
                streamSink.Merge(stream2: selectorCellSink.SwitchC().Updates(), f: static (a, b) => a * 1000 + b));

        using IListener listener = mergedStream.Listen(seen.Add);

        Transaction.RunVoid(() =>
        {
            streamSink.Send(7);
            selectorCellSink.Send(deepCell);
        });

        Transaction.RunVoid(() =>
        {
            streamSink.Send(8);
            deepCellSink.Send(200);
        });

        await Assert.That(seen).IsEquivalentTo(expected: [7120, 8220], ordering: CollectionOrdering.Matching);
    }

    // Gives the last node of a chain of the given length, which has that rank or more.
    // A change of rank must keep the sequence of the entries of a node that ran one of them. The
    // node has three entries, and a second node of the same rank has one entry after the first of
    // them. The first entry runs, and its removal moves the third entry to the start of the list of
    // the node. The entry of the second node then links a deeper node into the first node. Before,
    // the third entry ran before the second.
    [Test]
    public async Task AChangeOfRankKeepsTheSequenceOfANodeThatRanAnEntry()
    {
        List<int> order = [];

        TransactionInternal.Apply((transaction, _) =>
        {
            Node<int> node = Chain(transaction: transaction, length: 2);
            Node<int> other = Chain(transaction: transaction, length: 2);
            Node<int> deep = Chain(transaction: transaction, length: 4);
            transaction.Prioritized(node: node, action: _ => order.Add(1));

            transaction.Prioritized(
                node: other,
                action: t => deep.Link(transaction: t, action: NoAction, target: node));

            transaction.Prioritized(node: node, action: _ => order.Add(2));
            transaction.Prioritized(node: node, action: _ => order.Add(3));
            return UnitInternal.Value;
        });

        await Assert.That(order).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
    }

    // An entry that a node gets after its rank changed is already at the new rank. The earlier entry
    // of the node moves to that rank after the action, and must not go behind it. Before, the
    // second entry ran first.
    [Test]
    public async Task AnEntryQueuedAfterAChangeOfRankRunsAfterTheEarlierEntryOfItsNode()
    {
        List<int> order = [];

        TransactionInternal.Apply((transaction, _) =>
        {
            Node<int> node = Chain(transaction: transaction, length: 2);
            Node<int> other = Chain(transaction: transaction, length: 1);
            Node<int> deep = Chain(transaction: transaction, length: 4);
            transaction.Prioritized(node: node, action: _ => order.Add(1));

            transaction.Prioritized(
                node: other,
                action: t =>
                {
                    deep.Link(transaction: t, action: NoAction, target: node);
                    t.Prioritized(node: node, action: _ => order.Add(2));
                });

            return UnitInternal.Value;
        });

        await Assert.That(order).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }

    // The node ran one entry, and one action changes its rank and then gives it an entry. The entries
    // of the node are then at two ranks, and the list of the node is not in the sequence of the
    // queue. The read of the queue must take the entries of each of the two ranks.
    [Test]
    public async Task AChangeOfRankKeepsTheSequenceOfEntriesAtTwoRanks()
    {
        List<int> order = [];

        TransactionInternal.Apply((transaction, _) =>
        {
            Node<int> node = Chain(transaction: transaction, length: 2);
            Node<int> other = Chain(transaction: transaction, length: 2);
            Node<int> deep = Chain(transaction: transaction, length: 4);
            transaction.Prioritized(node: node, action: _ => order.Add(1));

            transaction.Prioritized(
                node: other,
                action: t =>
                {
                    deep.Link(transaction: t, action: NoAction, target: node);
                    t.Prioritized(node: node, action: _ => order.Add(4));
                });

            transaction.Prioritized(node: node, action: _ => order.Add(2));
            transaction.Prioritized(node: node, action: _ => order.Add(3));
            return UnitInternal.Value;
        });

        await Assert.That(order).IsEquivalentTo(expected: [1, 2, 3, 4], ordering: CollectionOrdering.Matching);
    }

    // The same with a second change of rank in the action, after the new entry. The node is then two
    // times in the list of the nodes whose rank changed.
    [Test]
    public async Task TwoChangesOfRankKeepTheSequenceOfEntriesAtTwoRanks()
    {
        List<int> order = [];

        TransactionInternal.Apply((transaction, _) =>
        {
            Node<int> node = Chain(transaction: transaction, length: 2);
            Node<int> other = Chain(transaction: transaction, length: 2);
            Node<int> deep = Chain(transaction: transaction, length: 4);
            Node<int> deeper = Chain(transaction: transaction, length: 6);
            transaction.Prioritized(node: node, action: _ => order.Add(1));

            transaction.Prioritized(
                node: other,
                action: t =>
                {
                    deep.Link(transaction: t, action: NoAction, target: node);
                    t.Prioritized(node: node, action: _ => order.Add(4));
                    deeper.Link(transaction: t, action: NoAction, target: node);
                });

            transaction.Prioritized(node: node, action: _ => order.Add(2));
            transaction.Prioritized(node: node, action: _ => order.Add(3));
            return UnitInternal.Value;
        });

        await Assert.That(order).IsEquivalentTo(expected: [1, 2, 3, 4], ordering: CollectionOrdering.Matching);
    }

    private static Node<int> Chain(TransactionInternal transaction, int length)
    {
        Node<int> node = new();

        for (int i = 0; i < length; i++)
        {
            Node<int> next = new();
            node.Link(transaction: transaction, action: NoAction, target: next);
            node = next;
        }

        return node;
    }

    // One chain as long as the largest depth. Each result is the node at that depth of the chain,
    // in the sequence of depths.
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the array, which every caller gives.
    private static Node<int>[] ChainWithNodesAt(TransactionInternal transaction, int[] depths)
    {
        Node<int>[] result = new Node<int>[depths.Length];
        Node<int> node = new();
        int largest = depths.Max();

        for (int depth = 0; depth <= largest; depth++)
        {
            for (int i = 0; i < depths.Length; i++)
            {
                if (depths[i] == depth)
                {
                    result[i] = node;
                }
            }

            Node<int> next = new();
            node.Link(transaction: transaction, action: NoAction, target: next);
            node = next;
        }

        return result;
    }
}
