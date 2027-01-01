using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class CellTests
{
#pragma warning disable CS0618 // The tests cover the obsolete sink until its removal.
    [Test]
    public async Task AsStreamSinkIsThatSinkAndASendThroughItReachesTheHold()
    {
        CellStreamSink<int> cellStreamSink = Cell.CreateStreamSink<int>();
        StreamSink<int> asStreamSink = cellStreamSink.AsStreamSink();
        Cell<int> heldCell = cellStreamSink.Hold(0);

        asStreamSink.Send(4);

        await Assert.That(asStreamSink).IsSameReferenceAs(cellStreamSink);
        await Assert.That(heldCell.Sample()).IsEqualTo(4);
    }

    // The coalesce puts the sends of one transaction together into one firing. Without it, the
    // sink keeps the last value.
    [Test]
    public async Task ACellStreamSinkWithACoalescePutsTheSendsOfOneTransactionTogether()
    {
        CellStreamSink<int> cellStreamSink = Cell.CreateStreamSink<int>(static (x, y) => x + y);
        Cell<int> heldCell = cellStreamSink.Hold(0);
        List<int> @out = [];
        IListener listener = cellStreamSink.Listen(@out.Add);

        Transaction.RunVoid(() =>
        {
            cellStreamSink.Send(2);
            cellStreamSink.Send(5);
        });

        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [7], ordering: CollectionOrdering.Matching);
        await Assert.That(heldCell.Sample()).IsEqualTo(7);
    }

    [Test]
    public async Task CreateStreamSinkKeepsTheLastValueOfATransaction()
    {
        CellStreamSink<int> cellStreamSink = Cell.CreateStreamSink<int>();
        CellStreamSink<int> coalescedCellStreamSink = Cell.CreateStreamSink<int>(static (first, second) => first + second);
        Cell<int> heldCell = cellStreamSink.Hold(0);
        Cell<int> coalescedCell = coalescedCellStreamSink.Hold(0);

        Transaction.RunVoid(() =>
        {
            cellStreamSink.Send(1);
            cellStreamSink.Send(2);
            coalescedCellStreamSink.Send(1);
            coalescedCellStreamSink.Send(2);
        });

        await Assert.That(heldCell.Sample()).IsEqualTo(2);
        await Assert.That(coalescedCell.Sample()).IsEqualTo(3);
    }
#pragma warning restore CS0618 // The tests cover the obsolete sink until its removal.

    [Test]
    public async Task AsCellOnAPlainCellIsThatCell()
    {
        Cell<int> cell = Cell.Constant(1);

        await Assert.That(cell.AsCell()).IsSameReferenceAs(cell);
    }

    [Test]
    public async Task TestLoop()
    {
        (Cell<int> cell, StreamSink<int> cellStreamSink) =
            Cell.Loop<int>()
                .WithCaptures(static loop =>
                {
                    Cell<int> cLocalCell = loop.Map(static v => v * 5);
                    StreamSink<int> sLocalCellStreamSink = Stream.CreateSink<int>(static (_, last) => last);
                    return (Cell: sLocalCellStreamSink.Hold(3), Captures: (cLocalCell, sLocalCellStreamSink));
                })
                .Captures;

        List<int> output1 = [];
        List<int> output2 = [];
        IListener listener = cell.Listen(output1.Add);
        IListener secondListener = cell.Updates().Listen(output2.Add);

        cellStreamSink.Send(5);
        cellStreamSink.Send(7);

        secondListener.Dispose();
        listener.Dispose();

        await Assert.That(output1).IsEquivalentTo(expected: [15, 25, 35], ordering: CollectionOrdering.Matching);
        await Assert.That(output2).IsEquivalentTo(expected: [25, 35], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestLiftSimultaneousUpdates()
    {
        List<int> @out = [];
        CellSink<int> cellSink = Cell.CreateSink(1);
        Cell<int> cell = cellSink.Map(static v => 2 * v);
        IListener listener = cellSink.Lift(cell2: cell, f: static (x, y) => x + y).Updates().Listen(@out.Add);

        cellSink.Send(2);
        cellSink.Send(7);

        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [6, 21], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestLiftInSwitchC()
    {
        IReadOnlyList<Test> list1 = [new(0), new(1), new(2), new(3), new(4)];
        IReadOnlyList<Test> list2 = [new(5), new(6), new(7), new(8), new(9)];

        CellSink<IReadOnlyList<Test>> cellSink = Cell.CreateSink(list1);

        Cell<IReadOnlyList<int>> cell = cellSink.Map(static oo => oo.Select(static o => o.Value).Lift()).SwitchC();

        List<IReadOnlyList<int>> streamOutput = [];
        IListener listener = cell.Updates().Listen(streamOutput.Add);

        List<IReadOnlyList<int>> cellOutput = [];
        IListener secondListener = cell.Listen(cellOutput.Add);

        list1[2].Value.Send(12);
        list2[1].Value.Send(16);
        list1[4].Value.Send(14);

        Transaction.RunVoid(() =>
        {
            list2[2].Value.Send(17);
            list1[0].Value.Send(10);
            cellSink.Send(list2);
        });

        list1[3].Value.Send(13);
        list2[3].Value.Send(18);

        secondListener.Dispose();
        listener.Dispose();

        await Assert.That(streamOutput.Count).IsEqualTo(4);
        await Assert.That(cellOutput.Count).IsEqualTo(5);

        await Assert.That(cellOutput[0])
            .IsEquivalentTo(expected: [0, 1, 2, 3, 4], ordering: CollectionOrdering.Matching);

        await Assert.That(streamOutput[0])
            .IsEquivalentTo(expected: [0, 1, 12, 3, 4], ordering: CollectionOrdering.Matching);

        await Assert.That(cellOutput[1])
            .IsEquivalentTo(expected: [0, 1, 12, 3, 4], ordering: CollectionOrdering.Matching);

        await Assert.That(streamOutput[1])
            .IsEquivalentTo(expected: [0, 1, 12, 3, 14], ordering: CollectionOrdering.Matching);

        await Assert.That(cellOutput[2])
            .IsEquivalentTo(expected: [0, 1, 12, 3, 14], ordering: CollectionOrdering.Matching);

        await Assert.That(streamOutput[2])
            .IsEquivalentTo(expected: [5, 16, 17, 8, 9], ordering: CollectionOrdering.Matching);

        await Assert.That(cellOutput[3])
            .IsEquivalentTo(expected: [5, 16, 17, 8, 9], ordering: CollectionOrdering.Matching);

        await Assert.That(streamOutput[3])
            .IsEquivalentTo(expected: [5, 16, 17, 18, 9], ordering: CollectionOrdering.Matching);

        await Assert.That(cellOutput[4])
            .IsEquivalentTo(expected: [5, 16, 17, 18, 9], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestMapWithSwitchC()
    {
        IReadOnlyList<Test> list1 = [new(0), new(1), new(2), new(3), new(4)];
        IReadOnlyList<Test> list2 = [new(5), new(6), new(7), new(8), new(9)];

        CellSink<IReadOnlyList<Test>> cellSink = Cell.CreateSink(list1);

        Cell<IReadOnlyList<int>> cell =
            cellSink.Map(static oo => oo.Select(static o => o.Value).Lift())
                .Map(static cellLambdaParameter => cellLambdaParameter)
                .SwitchC();

        List<IReadOnlyList<int>> streamOutput = [];
        IListener listener = cell.Updates().Listen(streamOutput.Add);

        List<IReadOnlyList<int>> cellOutput = [];
        IListener secondListener = cell.Listen(cellOutput.Add);

        list1[2].Value.Send(12);
        list2[1].Value.Send(16);
        list1[4].Value.Send(14);

        Transaction.RunVoid(() =>
        {
            list2[2].Value.Send(17);
            list1[0].Value.Send(10);
            cellSink.Send(list2);
        });

        list1[3].Value.Send(13);
        list2[3].Value.Send(18);

        secondListener.Dispose();
        listener.Dispose();

        await Assert.That(streamOutput.Count).IsEqualTo(4);
        await Assert.That(cellOutput.Count).IsEqualTo(5);

        await Assert.That(cellOutput[0])
            .IsEquivalentTo(expected: [0, 1, 2, 3, 4], ordering: CollectionOrdering.Matching);

        await Assert.That(streamOutput[0])
            .IsEquivalentTo(expected: [0, 1, 12, 3, 4], ordering: CollectionOrdering.Matching);

        await Assert.That(cellOutput[1])
            .IsEquivalentTo(expected: [0, 1, 12, 3, 4], ordering: CollectionOrdering.Matching);

        await Assert.That(streamOutput[1])
            .IsEquivalentTo(expected: [0, 1, 12, 3, 14], ordering: CollectionOrdering.Matching);

        await Assert.That(cellOutput[2])
            .IsEquivalentTo(expected: [0, 1, 12, 3, 14], ordering: CollectionOrdering.Matching);

        await Assert.That(streamOutput[2])
            .IsEquivalentTo(expected: [5, 16, 17, 8, 9], ordering: CollectionOrdering.Matching);

        await Assert.That(cellOutput[3])
            .IsEquivalentTo(expected: [5, 16, 17, 8, 9], ordering: CollectionOrdering.Matching);

        await Assert.That(streamOutput[3])
            .IsEquivalentTo(expected: [5, 16, 17, 18, 9], ordering: CollectionOrdering.Matching);

        await Assert.That(cellOutput[4])
            .IsEquivalentTo(expected: [5, 16, 17, 18, 9], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestLiftCellsInSwitchC()
    {
        List<int> @out = [];
        CellSink<int> cellSink = Cell.CreateSink(0);
        Cell<Cell<int>> firstCell = Cell.Constant(Cell.Constant(1));

        Cell<Cell<int>> secondCell =
            firstCell.Map(secondCellLambdaParameter =>
                secondCellLambdaParameter.Lift(cell2: cellSink, f: static (v1, v2) => v1 + v2));

        IListener listener = secondCell.SwitchC().Listen(@out.Add);
        cellSink.Send(2);
        cellSink.Send(4);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [1, 3, 5], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestLazyCellCreation()
    {
        List<int> @out = [];
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Cell<Cell<int>> cell = Cell.Constant(1).Map(_ => streamSink.Hold(0));
        streamSink.Send(1);
        IListener listener = cell.SwitchC().Listen(@out.Add);
        streamSink.Send(3);
        streamSink.Send(5);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [1, 3, 5], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task CellValuesWithPrevious()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Cell<int> cell = streamSink.Hold(0);
        List<(int Current, Maybe<int> Previous)> @out = [];

        using (Transaction.Run(() =>
               {
                   Stream<(int Current, Maybe<int> Previous)> stream =
                       cell.Updates()
                           .Snapshot(cell: cell, f: static (n, o) => (Current: n, Previous: Maybe.Some(o)))
                           .OrElse(
                               Cell.ConstantLazy(cell.SampleLazy())
                                   .Values()
                                   .Map(static v => (Current: v, Previous: Maybe<int>.None)));

                   return stream.Listen(@out.Add);
               }))
        {
            streamSink.Send(1);
            streamSink.Send(2);
            streamSink.Send(3);
            streamSink.Send(4);
        }

        await Assert.That(@out)
            .IsEquivalentTo(
                expected:
                [
                    (Current: 0, Previous: Maybe.None),
                    (Current: 1, Previous: Maybe.Some(0)),
                    (Current: 2, Previous: Maybe.Some(1)),
                    (Current: 3, Previous: Maybe.Some(2)),
                    (Current: 4, Previous: Maybe.Some(3))
                ],
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task CellValuesWithPreviousHavingInitialUpdate()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Cell<int> cell = streamSink.Hold(0);
        List<(int Current, Maybe<int> Previous)> @out = [];

        using (Transaction.Run(() =>
               {
                   Stream<(int Current, Maybe<int> Previous)> stream =
                       cell.Updates()
                           .Snapshot(cell: cell, f: static (n, o) => (Current: n, Previous: Maybe.Some(o)))
                           .OrElse(
                               Cell.ConstantLazy(cell.SampleLazy())
                                   .Values()
                                   .Map(static v => (Current: v, Previous: Maybe<int>.None)));

                   streamSink.Send(1);
                   return stream.Listen(@out.Add);
               }))
        {
            streamSink.Send(2);
            streamSink.Send(3);
            streamSink.Send(4);
            streamSink.Send(5);
        }

        await Assert.That(@out)
            .IsEquivalentTo(
                expected:
                [
                    (Current: 1, Previous: Maybe.Some(0)),
                    (Current: 2, Previous: Maybe.Some(1)),
                    (Current: 3, Previous: Maybe.Some(2)),
                    (Current: 4, Previous: Maybe.Some(3)),
                    (Current: 5, Previous: Maybe.Some(4))
                ],
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestLoopAndSwitchCError()
    {
        InvalidOperationException? exception = null;

        try
        {
            Cell.Loop<int>()
                // ReSharper disable once ReturnValueOfPureMethodIsNotUsed
                .WithoutCaptures(static l =>
                {
                    StreamSink<Inner> streamSink = Stream.CreateSink<Inner>();
                    Cell<Inner> firstCell = streamSink.Hold(new Inner(l.SampleLazy()));
                    Cell<int> secondCell = firstCell.Map(static o => o.C).SwitchC();
#pragma warning disable SF1006 // The sample that forces itself is the subject of this test.
                    return secondCell;
#pragma warning restore SF1006 // The sample that forces itself is the subject of this test.
                });
        }
        catch (InvalidOperationException e)
        {
            exception = e;
        }

        await Assert.That(exception).IsNotNull();

        await Assert.That(exception?.Message)
            .IsEqualTo(
                "This lazy sample forces itself. The loop that it samples is not closed, or the initial value of a "
                + "cell reads that cell.");
    }

    [Test]
    public async Task TestLoopAndSwitchC()
    {
        (Cell<int> resultCell, (Cell<Inner> innerCell, StreamSink<Inner> innerStreamSink)) =
            Cell.Loop<int>()
                .WithCaptures(static l =>
                {
                    StreamSink<Inner> streamSink = Stream.CreateSink<Inner>();
                    Cell<Inner> firstCell = streamSink.Hold(new Inner(l.SampleLazy()));
                    Cell<int> secondCell = firstCell.Map(static o => o.C).SwitchC().Values().Hold(3);
                    return (Cell: secondCell, Captures: (firstCell, streamSink));
                });

        List<int> @out = [];

        using (resultCell.Listen(@out.Add))
        {
            innerCell.Sample().S.Send(5);
            innerStreamSink.Send(new Inner(resultCell.SampleLazy().Map(static v => v - 1)));
            innerCell.Sample().S.Send(7);
        }

        await Assert.That(@out).IsEquivalentTo(expected: [3, 5, 4, 7], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ACellIsABehavior()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        Behavior<int> behavior = cellSink;

        cellSink.Send(2);

        await Assert.That(ReferenceEquals(objA: cellSink.AsBehavior(), objB: cellSink)).IsTrue();
        await Assert.That(behavior.Sample()).IsEqualTo(2);
    }

    [Test]
    public async Task ALiftOfACellAndABehaviorIsABehaviorThatFollowsBoth()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(10);

        Behavior<int> sumBehavior = cellSink.Lift(behavior2: behaviorSink, f: static (x, y) => x + y);

        cellSink.Send(2);
        int afterCell = sumBehavior.Sample();
        behaviorSink.Send(20);

        await Assert.That(afterCell).IsEqualTo(12);
        await Assert.That(sumBehavior.Sample()).IsEqualTo(22);
        await Assert.That(sumBehavior is Cell<int>).IsFalse();
    }

    // A behavior that a cell feeds is not a cell. Thus, a cast cannot give the steps of a value
    // that the type says is continuous.
    [Test]
    public async Task ABehaviorMapOfACellIsNotACell()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        Behavior<int> mappedBehavior = cellSink.AsBehavior().Map(static v => v * 2);

        cellSink.Send(3);

        await Assert.That(mappedBehavior.Sample()).IsEqualTo(6);
        await Assert.That(mappedBehavior is Cell<int>).IsFalse();
    }

    // A map makes the stream of its updates only when a caller asks for it. A caller can ask after
    // the map got a value in the same transaction. That caller must still get the value, as a
    // listener on an output stream got the earlier firings. A listener runs after each ranked
    // entry, thus the map got the value before the handler asks.
    [Test]
    public async Task TheUpdatesOfAMapAskedForAfterItsSourceFiredGiveThatFiring()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        Cell<int> mappedCell = sourceCellSink.Map(static v => v * 10);

        await Assert.That(
                UpdatesAskedForInTheFiringTransaction(sourceCellSink: sourceCellSink, derivedBehavior: mappedCell))
            .IsEquivalentTo(expected: [20, 30], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheUpdatesOfALiftAskedForAfterItsSourceFiredGiveThatFiring()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        CellSink<int> otherCellSink = Cell.CreateSink(100);
        Cell<int> liftedCell = sourceCellSink.Lift(cell2: otherCellSink, f: static (x, y) => x + y);

        await Assert.That(
                UpdatesAskedForInTheFiringTransaction(sourceCellSink: sourceCellSink, derivedBehavior: liftedCell))
            .IsEquivalentTo(expected: [102, 103], ordering: CollectionOrdering.Matching);
    }

    private static List<int> UpdatesAskedForInTheFiringTransaction(
        CellSink<int> sourceCellSink,
        Behavior<int> derivedBehavior)
    {
        List<int> @out = [];
        IListener? lateListener = null;

        // ReSharper disable once AccessToDisposedClosure - The outer listener stops before late, at the end of the
        // using.
        using (Operational.Updates(sourceCellSink)
                   .Listen(_ => lateListener ??= Operational.Updates(derivedBehavior).Listen(@out.Add)))
        {
            sourceCellSink.Send(2);
            sourceCellSink.Send(3);
        }

        lateListener?.Dispose();
        return @out;
    }

    // Operational.Updates of a behavior coalesces the updates of that behavior. A cell keeps its
    // own coalesced updates, and Operational.Updates of a cell now gives that same stream, as
    // Updates of the cell does. The tests below show that this stream fires one value in each
    // transaction, as the coalesce of the updates of the behavior did before. Each step ends with
    // a "|" in each list, thus a firing in the wrong transaction shows.
    [Test]
    public async Task OperationalUpdatesOfACellFiresAsItsUpdatesForTwoSendsInOneTransaction()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);
        Cell<int> sumCell = firstCellSink.Lift(cell2: secondCellSink, f: static (x, y) => x + y);
        List<string> fromBehavior = [];
        List<string> fromCell = [];

        using (Operational.Updates(sumCell).Listen(v => fromBehavior.Add(v.ToString())))
        using (sumCell.Updates().Listen(v => fromCell.Add(v.ToString())))
        {
            Transaction.RunVoid(() =>
            {
                firstCellSink.Send(2);
                secondCellSink.Send(20);
            });

            fromBehavior.Add("|");
            fromCell.Add("|");

            firstCellSink.Send(3);
            fromBehavior.Add("|");
            fromCell.Add("|");
        }

        await Assert.That(fromBehavior)
            .IsEquivalentTo(expected: ["22", "|", "23", "|"], ordering: CollectionOrdering.Matching);

        await Assert.That(fromCell).IsEquivalentTo(expected: fromBehavior, ordering: CollectionOrdering.Matching);
    }

    // In one transaction, the switch gives the send to the old inner cell and the send to the new
    // inner cell. Thus, the updates of the switch fire two times before the coalesce. The coalesce
    // gives only the last value.
    [Test]
    public async Task OperationalUpdatesOfACellFiresOneValueWhenTheUpdatesBeforeTheCoalesceFireTwice()
    {
        CellSink<int> firstInnerCellSink = Cell.CreateSink(1);
        CellSink<int> secondInnerCellSink = Cell.CreateSink(2);
        CellSink<Cell<int>> outerCellSink = Cell.CreateSink<Cell<int>>(firstInnerCellSink);
        Cell<int> switchedCell = outerCellSink.SwitchC();
        List<string> fromBehavior = [];
        List<string> fromCell = [];

        using (Operational.Updates(switchedCell).Listen(v => fromBehavior.Add(v.ToString())))
        using (switchedCell.Updates().Listen(v => fromCell.Add(v.ToString())))
        {
            Transaction.RunVoid(() =>
            {
                outerCellSink.Send(secondInnerCellSink);
                firstInnerCellSink.Send(3);
                secondInnerCellSink.Send(101);
            });

            fromBehavior.Add("|");
            fromCell.Add("|");
        }

        await Assert.That(fromBehavior).IsEquivalentTo(expected: ["101", "|"], ordering: CollectionOrdering.Matching);
        await Assert.That(fromCell).IsEquivalentTo(expected: fromBehavior, ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task OperationalUpdatesOfACellFiresAsItsUpdatesForTwoSendsToACoalescingSink()
    {
        CellSink<int> cellSink = Cell.CreateSink(initialValue: 0, coalesce: static (x, y) => x + y);
        List<string> fromBehavior = [];
        List<string> fromCell = [];

        using (Operational.Updates(cellSink).Listen(v => fromBehavior.Add(v.ToString())))
        using (cellSink.Updates().Listen(v => fromCell.Add(v.ToString())))
        {
            Transaction.RunVoid(() =>
            {
                cellSink.Send(2);
                cellSink.Send(5);
            });

            fromBehavior.Add("|");
            fromCell.Add("|");
        }

        await Assert.That(fromBehavior).IsEquivalentTo(expected: ["7", "|"], ordering: CollectionOrdering.Matching);
        await Assert.That(fromCell).IsEquivalentTo(expected: fromBehavior, ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task OperationalUpdatesOfACellFiresAsItsUpdatesForASendInTheTransactionThatBuildsTheCell()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<string> fromBehavior = [];
        List<string> fromCell = [];
        List<IListener> listeners = [];

        // One listener of each kind before the send, and one of each kind after it, all in the
        // transaction that builds the cell.
        Cell<int> heldCell = Transaction.Run(() =>
        {
            Cell<int> cell = streamSink.Hold(0).Map(static v => v * 10);
            listeners.Add(Operational.Updates(cell).Listen(v => fromBehavior.Add("before " + v)));
            listeners.Add(cell.Updates().Listen(v => fromCell.Add("before " + v)));
            streamSink.Send(1);
            listeners.Add(Operational.Updates(cell).Listen(v => fromBehavior.Add("after " + v)));
            listeners.Add(cell.Updates().Listen(v => fromCell.Add("after " + v)));
            return cell;
        });

        fromBehavior.Add("|");
        fromCell.Add("|");

        streamSink.Send(2);
        fromBehavior.Add("|");
        fromCell.Add("|");

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }

        await Assert.That(heldCell.Sample()).IsEqualTo(20);

        await Assert.That(fromBehavior)
            .IsEquivalentTo(
                expected: ["before 10", "after 10", "|", "before 20", "after 20", "|"],
                ordering: CollectionOrdering.Matching);

        await Assert.That(fromCell).IsEquivalentTo(expected: fromBehavior, ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task OperationalUpdatesOfACellFiresAsItsUpdatesInALoop()
    {
        List<string> fromBehavior = [];
        List<string> fromCell = [];
        List<IListener> listeners = [];

        // The listeners attach to the looped cell before the loop closes.
        StreamSink<int> cellStreamSink =
            Cell.Loop<int>()
                .WithCaptures(loop =>
                {
                    listeners.Add(Operational.Updates(loop).Listen(v => fromBehavior.Add(v.ToString())));
                    listeners.Add(loop.Updates().Listen(v => fromCell.Add(v.ToString())));
                    StreamSink<int> sinkLocalCellStreamSink = Stream.CreateSink<int>(static (_, last) => last);
                    return (Cell: sinkLocalCellStreamSink.Hold(0), Captures: sinkLocalCellStreamSink);
                })
                .Captures;

        cellStreamSink.Send(4);
        fromBehavior.Add("|");
        fromCell.Add("|");

        Transaction.RunVoid(() =>
        {
            cellStreamSink.Send(5);
            cellStreamSink.Send(6);
        });

        fromBehavior.Add("|");
        fromCell.Add("|");

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }

        await Assert.That(fromBehavior)
            .IsEquivalentTo(expected: ["4", "|", "6", "|"], ordering: CollectionOrdering.Matching);

        await Assert.That(fromCell).IsEquivalentTo(expected: fromBehavior, ordering: CollectionOrdering.Matching);
    }

    private sealed class Test(int initialValue)
    {
        public CellSink<int> Value { get; } = Cell.CreateSink(initialValue);
    }

    private sealed class Inner
    {
        public Inner(LazySample<int> initialValue)
        {
            this.S = Stream.CreateSink<int>();
            this.C = this.S.HoldLazy(initialValue);
        }

        public StreamSink<int> S { get; }
        public Cell<int> C { get; }
    }
}
