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
    [Test]
    public async Task AsStreamSinkIsThatSinkAndASendThroughItReachesTheHold()
    {
        CellStreamSink<int> sink = Cell.CreateStreamSink<int>();
        StreamSink<int> asStreamSink = sink.AsStreamSink();
        Cell<int> held = sink.Hold(0);

        asStreamSink.Send(4);

        await Assert.That(asStreamSink).IsSameReferenceAs(sink);
        await Assert.That(held.Sample()).IsEqualTo(4);
    }

    [Test]
    public async Task AsCellOnAPlainCellIsThatCell()
    {
        Cell<int> c = Cell.Constant(1);

        await Assert.That(c.AsCell()).IsSameReferenceAs(c);
    }

    [Test]
    public async Task TestLoop()
    {
        (Cell<int> c, CellStreamSink<int> s) =
            Cell.Loop<int>()
                .WithCaptures(static loop =>
                {
                    Cell<int> cLocal = loop.Map(static v => v * 5);
                    CellStreamSink<int> sLocal = Cell.CreateStreamSink<int>();
                    return (Cell: sLocal.Hold(3), Captures: (cLocal, sLocal));
                })
                .Captures;

        List<int> output1 = [];
        List<int> output2 = [];
        IListener l = c.Listen(output1.Add);
        IListener l2 = c.Updates().Listen(output2.Add);

        s.Send(5);
        s.Send(7);

        l2.Dispose();
        l.Dispose();

        await Assert.That(output1).IsEquivalentTo(expected: [15, 25, 35], ordering: CollectionOrdering.Matching);
        await Assert.That(output2).IsEquivalentTo(expected: [25, 35], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestLiftSimultaneousUpdates()
    {
        List<int> @out = [];
        CellSink<int> cellSink = Cell.CreateSink(1);
        Cell<int> cell = cellSink.Map(static v => 2 * v);
        IListener l = cellSink.Lift(cell2: cell, f: static (x, y) => x + y).Updates().Listen(@out.Add);

        cellSink.Send(2);
        cellSink.Send(7);

        l.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [6, 21], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestLiftInSwitchC()
    {
        IReadOnlyList<Test> list1 = [new(0), new(1), new(2), new(3), new(4)];
        IReadOnlyList<Test> list2 = [new(5), new(6), new(7), new(8), new(9)];

        CellSink<IReadOnlyList<Test>> v = Cell.CreateSink(list1);

        Cell<IReadOnlyList<int>> c = v.Map(static oo => oo.Select(static o => o.Value).Lift()).SwitchC();

        List<IReadOnlyList<int>> streamOutput = [];
        IListener l = c.Updates().Listen(streamOutput.Add);

        List<IReadOnlyList<int>> cellOutput = [];
        IListener l2 = c.Listen(cellOutput.Add);

        list1[2].Value.Send(12);
        list2[1].Value.Send(16);
        list1[4].Value.Send(14);

        Transaction.RunVoid(() =>
        {
            list2[2].Value.Send(17);
            list1[0].Value.Send(10);
            v.Send(list2);
        });

        list1[3].Value.Send(13);
        list2[3].Value.Send(18);

        l2.Dispose();
        l.Dispose();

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

        CellSink<IReadOnlyList<Test>> v = Cell.CreateSink(list1);

        Cell<IReadOnlyList<int>> c =
            v.Map(static oo => oo.Select(static o => o.Value).Lift()).Map(static o => o).SwitchC();

        List<IReadOnlyList<int>> streamOutput = [];
        IListener l = c.Updates().Listen(streamOutput.Add);

        List<IReadOnlyList<int>> cellOutput = [];
        IListener l2 = c.Listen(cellOutput.Add);

        list1[2].Value.Send(12);
        list2[1].Value.Send(16);
        list1[4].Value.Send(14);

        Transaction.RunVoid(() =>
        {
            list2[2].Value.Send(17);
            list1[0].Value.Send(10);
            v.Send(list2);
        });

        list1[3].Value.Send(13);
        list2[3].Value.Send(18);

        l2.Dispose();
        l.Dispose();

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
        CellSink<int> s = Cell.CreateSink(0);
        Cell<Cell<int>> c = Cell.Constant(Cell.Constant(1));
        Cell<Cell<int>> r = c.Map(c2 => c2.Lift(cell2: s, f: static (v1, v2) => v1 + v2));
        IListener l = r.SwitchC().Listen(@out.Add);
        s.Send(2);
        s.Send(4);
        l.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [1, 3, 5], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestLazyCellCreation()
    {
        List<int> @out = [];
        StreamSink<int> s = Stream.CreateSink<int>();
        Cell<Cell<int>> c = Cell.Constant(1).Map(_ => s.Hold(0));
        s.Send(1);
        IListener l = c.SwitchC().Listen(@out.Add);
        s.Send(3);
        s.Send(5);
        l.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [1, 3, 5], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task CellValuesWithPrevious()
    {
        StreamSink<int> s = Stream.CreateSink<int>();
        Cell<int> c = s.Hold(0);
        List<(int Current, Maybe<int> Previous)> @out = [];

        using (Transaction.Run(() =>
               {
                   Stream<(int Current, Maybe<int> Previous)> r =
                       c.Updates()
                           .Snapshot(cell: c, f: static (n, o) => (Current: n, Previous: Maybe.Some(o)))
                           .OrElse(
                               Cell.ConstantLazy(c.SampleLazy())
                                   .Values()
                                   .Map(static v => (Current: v, Previous: Maybe<int>.None)));

                   return r.Listen(@out.Add);
               }))
        {
            s.Send(1);
            s.Send(2);
            s.Send(3);
            s.Send(4);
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
        StreamSink<int> s = Stream.CreateSink<int>();
        Cell<int> c = s.Hold(0);
        List<(int Current, Maybe<int> Previous)> @out = [];

        using (Transaction.Run(() =>
               {
                   Stream<(int Current, Maybe<int> Previous)> r =
                       c.Updates()
                           .Snapshot(cell: c, f: static (n, o) => (Current: n, Previous: Maybe.Some(o)))
                           .OrElse(
                               Cell.ConstantLazy(c.SampleLazy())
                                   .Values()
                                   .Map(static v => (Current: v, Previous: Maybe<int>.None)));

                   s.Send(1);
                   return r.Listen(@out.Add);
               }))
        {
            s.Send(2);
            s.Send(3);
            s.Send(4);
            s.Send(5);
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
                    StreamSink<Inner> s = Stream.CreateSink<Inner>();
                    Cell<Inner> cc = s.Hold(new Inner(l.SampleLazy()));
                    Cell<int> c = cc.Map(static o => o.C).SwitchC();
#pragma warning disable SF1006 // The sample that forces itself is the subject of this test.
                    return c;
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
                    StreamSink<Inner> s = Stream.CreateSink<Inner>();
                    Cell<Inner> cc = s.Hold(new Inner(l.SampleLazy()));
                    Cell<int> c = cc.Map(static o => o.C).SwitchC().Values().Hold(3);
                    return (Cell: c, Captures: (cc, s));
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
        CellSink<int> c = Cell.CreateSink(1);
        Behavior<int> b = c;

        c.Send(2);

        await Assert.That(ReferenceEquals(objA: c.AsBehavior(), objB: c)).IsTrue();
        await Assert.That(b.Sample()).IsEqualTo(2);
    }

    [Test]
    public async Task ALiftOfACellAndABehaviorIsABehaviorThatFollowsBoth()
    {
        CellSink<int> c = Cell.CreateSink(1);
        BehaviorSink<int> b = Behavior.CreateSink(10);

        Behavior<int> sum = c.Lift(behavior2: b, f: static (x, y) => x + y);

        c.Send(2);
        int afterCell = sum.Sample();
        b.Send(20);

        await Assert.That(afterCell).IsEqualTo(12);
        await Assert.That(sum.Sample()).IsEqualTo(22);
        await Assert.That(sum is Cell<int>).IsFalse();
    }

    // A behavior that a cell feeds is not a cell. Thus, a cast cannot give the steps of a value
    // that the type says is continuous.
    [Test]
    public async Task ABehaviorMapOfACellIsNotACell()
    {
        CellSink<int> c = Cell.CreateSink(1);
        Behavior<int> mapped = c.AsBehavior().Map(static v => v * 2);

        c.Send(3);

        await Assert.That(mapped.Sample()).IsEqualTo(6);
        await Assert.That(mapped is Cell<int>).IsFalse();
    }

    // A map makes the stream of its updates only when a caller asks for it. A caller can ask after
    // the map got a value in the same transaction. That caller must still get the value, as a
    // listener on an output stream got the earlier firings. A listener runs after each ranked
    // entry, thus the map got the value before the handler asks.
    [Test]
    public async Task TheUpdatesOfAMapAskedForAfterItsSourceFiredGiveThatFiring()
    {
        CellSink<int> source = Cell.CreateSink(1);
        Cell<int> mapped = source.Map(static v => v * 10);

        await Assert.That(UpdatesAskedForInTheFiringTransaction(source: source, derived: mapped))
            .IsEquivalentTo(expected: [20, 30], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheUpdatesOfALiftAskedForAfterItsSourceFiredGiveThatFiring()
    {
        CellSink<int> source = Cell.CreateSink(1);
        CellSink<int> other = Cell.CreateSink(100);
        Cell<int> lifted = source.Lift(cell2: other, f: static (x, y) => x + y);

        await Assert.That(UpdatesAskedForInTheFiringTransaction(source: source, derived: lifted))
            .IsEquivalentTo(expected: [102, 103], ordering: CollectionOrdering.Matching);
    }

    private static List<int> UpdatesAskedForInTheFiringTransaction(CellSink<int> source, Behavior<int> derived)
    {
        List<int> @out = [];
        IListener? late = null;

        // ReSharper disable once AccessToDisposedClosure - The outer listener stops before late, at the end of the
        // using.
        using (Operational.Updates(source)
                   .Listen(_ => late ??= Operational.Updates(derived).Listen(@out.Add)))
        {
            source.Send(2);
            source.Send(3);
        }

        late?.Dispose();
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
        CellSink<int> a = Cell.CreateSink(1);
        CellSink<int> b = Cell.CreateSink(10);
        Cell<int> sum = a.Lift(cell2: b, f: static (x, y) => x + y);
        List<string> fromBehavior = [];
        List<string> fromCell = [];

        using (Operational.Updates(sum).Listen(v => fromBehavior.Add(v.ToString())))
        using (sum.Updates().Listen(v => fromCell.Add(v.ToString())))
        {
            Transaction.RunVoid(() =>
            {
                a.Send(2);
                b.Send(20);
            });

            fromBehavior.Add("|");
            fromCell.Add("|");

            a.Send(3);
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
        CellSink<int> inner1 = Cell.CreateSink(1);
        CellSink<int> inner2 = Cell.CreateSink(2);
        CellSink<Cell<int>> outer = Cell.CreateSink<Cell<int>>(inner1);
        Cell<int> switched = outer.SwitchC();
        List<string> fromBehavior = [];
        List<string> fromCell = [];

        using (Operational.Updates(switched).Listen(v => fromBehavior.Add(v.ToString())))
        using (switched.Updates().Listen(v => fromCell.Add(v.ToString())))
        {
            Transaction.RunVoid(() =>
            {
                outer.Send(inner2);
                inner1.Send(3);
                inner2.Send(101);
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
        CellSink<int> sink = Cell.CreateSink(initialValue: 0, coalesce: static (x, y) => x + y);
        List<string> fromBehavior = [];
        List<string> fromCell = [];

        using (Operational.Updates(sink).Listen(v => fromBehavior.Add(v.ToString())))
        using (sink.Updates().Listen(v => fromCell.Add(v.ToString())))
        {
            Transaction.RunVoid(() =>
            {
                sink.Send(2);
                sink.Send(5);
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
        StreamSink<int> sink = Stream.CreateSink<int>();
        List<string> fromBehavior = [];
        List<string> fromCell = [];
        List<IListener> listeners = [];

        // One listener of each kind before the send, and one of each kind after it, all in the
        // transaction that builds the cell.
        Cell<int> held = Transaction.Run(() =>
        {
            Cell<int> c = sink.Hold(0).Map(static v => v * 10);
            listeners.Add(Operational.Updates(c).Listen(v => fromBehavior.Add("before " + v)));
            listeners.Add(c.Updates().Listen(v => fromCell.Add("before " + v)));
            sink.Send(1);
            listeners.Add(Operational.Updates(c).Listen(v => fromBehavior.Add("after " + v)));
            listeners.Add(c.Updates().Listen(v => fromCell.Add("after " + v)));
            return c;
        });

        fromBehavior.Add("|");
        fromCell.Add("|");

        sink.Send(2);
        fromBehavior.Add("|");
        fromCell.Add("|");

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }

        await Assert.That(held.Sample()).IsEqualTo(20);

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
        CellStreamSink<int> sink =
            Cell.Loop<int>()
                .WithCaptures(loop =>
                {
                    listeners.Add(Operational.Updates(loop).Listen(v => fromBehavior.Add(v.ToString())));
                    listeners.Add(loop.Updates().Listen(v => fromCell.Add(v.ToString())));
                    CellStreamSink<int> sinkLocal = Cell.CreateStreamSink<int>();
                    return (Cell: sinkLocal.Hold(0), Captures: sinkLocal);
                })
                .Captures;

        sink.Send(4);
        fromBehavior.Add("|");
        fromCell.Add("|");

        Transaction.RunVoid(() =>
        {
            sink.Send(5);
            sink.Send(6);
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
