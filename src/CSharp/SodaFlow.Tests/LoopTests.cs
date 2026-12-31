using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class LoopTests
{
    // A looper holds no state. It is a readonly struct. Thus, a caller can keep one in a readonly
    // field or give it as an in parameter, and a call on it makes no copy. The test compares the
    // name of the attribute, because the compiler puts IsReadOnlyAttribute in the assembly for
    // net472.
    [Test]
    public async Task EachLooperIsAReadonlyStruct()
    {
        Type[] loopers = [typeof(StreamLooper<int>), typeof(CellLooper<int>), typeof(BehaviorLooper<int>)];

        List<string> notReadonly =
        [
            .. loopers
                .Where(static t => !t.CustomAttributes.Any(static a =>
                    a.AttributeType.FullName == "System.Runtime.CompilerServices.IsReadOnlyAttribute"))
                .Select(static t => t.Name)
        ];

        await Assert.That(notReadonly).IsEmpty();
    }

    [Test]
    public async Task FunctionalStreamLoop()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        Stream<int> resultStream =
            Stream.Loop<int>().WithoutCaptures(l => streamSink.Snapshot(cell: l.Hold(0), f: static (n, o) => n + o));

        List<int> @out = [];

        using (resultStream.Listen(@out.Add))
        {
            streamSink.Send(1);
            streamSink.Send(2);
            streamSink.Send(3);
        }

        await Assert.That(@out).IsEquivalentTo(expected: [1, 3, 6], ordering: CollectionOrdering.Matching);
    }

    // The loop closes onto a stream of higher rank than the chain, thus the close increases the rank of
    // each map in the chain. That walk used one stack frame for each node, and a chain of 10,000 maps
    // stopped the test process with a stack overflow. This chain is longer, so that a smaller stack
    // or a smaller frame does not hide a return of that walk.
    [Test]
    public async Task FunctionalStreamLoopOverALongChain()
    {
        const int length = 50_000;
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        (_, Stream<int> tailStream) =
            Stream.Loop<int>()
                .WithCaptures(l =>
                {
                    Stream<int> chainStream = l;

                    for (int i = 0; i < length; i++)
                    {
                        chainStream = chainStream.Map(static v => v + 1);
                    }

                    return (Stream: streamSink.Map(static v => v), Captures: chainStream);
                });

        List<int> @out = [];

        using (tailStream.Listen(@out.Add))
        {
            streamSink.Send(0);
        }

        await Assert.That(@out).IsEquivalentTo(expected: [length], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task FunctionalStreamLoopWithCaptures()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        (Stream<int> resultStream, Stream<int> secondStream) =
            Stream.Loop<int>()
                .WithCaptures(l =>
                    (Stream: streamSink.Snapshot(cell: l.Hold(0), f: static (n, o) => n + o), Captures: streamSink.Map(static v => 2 * v)));

        List<int> @out = [];
        List<int> out2 = [];

        using (resultStream.Listen(@out.Add))
        using (secondStream.Listen(out2.Add))

        {
            streamSink.Send(1);
            streamSink.Send(2);
            streamSink.Send(3);
        }

        await Assert.That(@out).IsEquivalentTo(expected: [1, 3, 6], ordering: CollectionOrdering.Matching);
        await Assert.That(out2).IsEquivalentTo(expected: [2, 4, 6], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task FunctionalBehaviorLoop()
    {
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(0);

        Behavior<int> resultBehavior =
            Behavior.Loop<int>()
                .WithoutCaptures(l =>
                    Operational.Updates(behaviorSink)
                        .Snapshot(behavior: l, f: static (n, o) => n + o)
                        .Hold(0)
                        .AsBehavior());

        List<int> @out = [];

        using (Transaction.Run(() => Operational.Value(resultBehavior).Listen(@out.Add)))
        {
            behaviorSink.Send(1);
            behaviorSink.Send(2);
            behaviorSink.Send(3);
        }

        await Assert.That(@out).IsEquivalentTo(expected: [0, 1, 3, 6], ordering: CollectionOrdering.Matching);
    }

    // B136: a loop block that throws gives its loop no definition, and no later code can give it
    // one. The failure discards the sends of the transaction, and not the operators that the block
    // linked. Each later firing of such an operator read the loop and threw. Now the firing reads
    // no value, as a switch does, and the operator stops. The other listeners of the source get
    // each value.
    [Test]
    [Arguments(DeadLoopOperator.Snapshot)]
    [Arguments(DeadLoopOperator.Gate)]
    [Arguments(DeadLoopOperator.AccumLazy)]
    [Arguments(DeadLoopOperator.BehaviorSnapshot)]
    [Arguments(DeadLoopOperator.Map)]
    [Arguments(DeadLoopOperator.Lift)]
    [Arguments(DeadLoopOperator.LiftList)]
    [Arguments(DeadLoopOperator.Merge)]
    [Arguments(DeadLoopOperator.MergeList)]
    [Arguments(DeadLoopOperator.SnapshotLatest)]
    [Arguments(DeadLoopOperator.SnapshotLatestTwo)]
    [Arguments(DeadLoopOperator.Apply)]
    [Arguments(DeadLoopOperator.SwitchC)]
    public async Task AnOperatorFromALoopBlockThatThrewDoesNotFailALaterSend(DeadLoopOperator kind)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];
        List<object> keep = [];

        using IListener listener = streamSink.Listen(@out.Add);

        await Assert.That(() => BuildALoopBlockThatThrows(stream: streamSink, kind: kind, keep: keep))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage(BlockFailure);

        streamSink.Send(1);
        streamSink.Send(2);

        await Assert.That(@out).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
        await Assert.That(keep.Count).IsEqualTo(1);
    }

    // The caller catches the throw of the block in the transaction, and the transaction continues.
    // A send in that transaction reaches the operator that the block linked.
    //
    // Gate, AccumLazy, and the operators that give a cell, such as Lift, make a first value that
    // reads the loop in the sample phase of this transaction, before a firing. The sample phase
    // takes that read as no value, as the drain does (B189). Before, the read failed the
    // transaction.
    [Test]
    [Arguments(DeadLoopOperator.Snapshot)]
    [Arguments(DeadLoopOperator.BehaviorSnapshot)]
    [Arguments(DeadLoopOperator.Map)]
    [Arguments(DeadLoopOperator.Merge)]
    [Arguments(DeadLoopOperator.MergeList)]
    [Arguments(DeadLoopOperator.SnapshotLatest)]
    [Arguments(DeadLoopOperator.SnapshotLatestTwo)]
    [Arguments(DeadLoopOperator.Gate)]
    [Arguments(DeadLoopOperator.AccumLazy)]
    [Arguments(DeadLoopOperator.Lift)]
    [Arguments(DeadLoopOperator.LiftList)]
    [Arguments(DeadLoopOperator.Apply)]
    [Arguments(DeadLoopOperator.SwitchC)]
    public async Task AnOperatorFromALoopBlockThatThrewInTheSameTransactionDoesNotFailItsSend(DeadLoopOperator kind)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];
        List<object> keep = [];

        using IListener listener = streamSink.Listen(@out.Add);

        Transaction.RunVoid(() =>
        {
            try
            {
                BuildALoopBlockThatThrows(stream: streamSink, kind: kind, keep: keep);
            }
            catch (InvalidOperationException e) when (e.Message == BlockFailure)
            {
                // The transaction continues without the loop.
            }

            streamSink.Send(1);
        });

        streamSink.Send(2);

        await Assert.That(@out).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }

    // The send comes before the block in the transaction. The firing waits in the queue until the
    // close, thus the operator that the block linked also gets it.
    //
    // Gate, AccumLazy, and the operators that give a cell, such as Lift, are not here. Each makes a
    // first value that reads the loop in the sample phase of this transaction, before a firing.
    // That read fails the transaction. Tracker item B152 holds that case, because it needs a
    // decision about the first value of such a cell.
    [Test]
    [Arguments(DeadLoopOperator.Snapshot)]
    [Arguments(DeadLoopOperator.BehaviorSnapshot)]
    [Arguments(DeadLoopOperator.Map)]
    [Arguments(DeadLoopOperator.Merge)]
    [Arguments(DeadLoopOperator.MergeList)]
    [Arguments(DeadLoopOperator.SnapshotLatest)]
    [Arguments(DeadLoopOperator.SnapshotLatestTwo)]
    public async Task AnOperatorFromALoopBlockThatThrewAfterASendDoesNotFailTheTransaction(DeadLoopOperator kind)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];
        List<object> keep = [];

        using IListener listener = streamSink.Listen(@out.Add);

        Transaction.RunVoid(() =>
        {
            streamSink.Send(1);

            try
            {
                BuildALoopBlockThatThrows(stream: streamSink, kind: kind, keep: keep);
            }
            catch (InvalidOperationException e) when (e.Message == BlockFailure)
            {
                // The transaction continues without the loop.
            }
        });

        streamSink.Send(2);

        await Assert.That(@out).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }

    // A switch selects in the transaction after the stream fired. The selection catches the throw
    // of a loop block. The operator that the block linked then gets the earlier value as a
    // replay.
    [Test]
    [Arguments(DeadLoopOperator.Snapshot)]
    [Arguments(DeadLoopOperator.BehaviorSnapshot)]
    [Arguments(DeadLoopOperator.Map)]
    [Arguments(DeadLoopOperator.Merge)]
    [Arguments(DeadLoopOperator.MergeList)]
    [Arguments(DeadLoopOperator.SnapshotLatest)]
    [Arguments(DeadLoopOperator.SnapshotLatestTwo)]
    public async Task AnOperatorFromALoopBlockThatThrewInASelectionDoesNotFailTheReplay(DeadLoopOperator kind)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<int> selectCellSink = Cell.CreateSink(0);
        List<int> @out = [];
        List<object> keep = [];

        using IListener listener = streamSink.Listen(@out.Add);

        using IListener switchListener = selectCellSink
            .Map(v =>
            {
                if (v > 0)
                {
                    try
                    {
                        BuildALoopBlockThatThrows(stream: streamSink, kind: kind, keep: keep);
                    }
                    catch (InvalidOperationException e) when (e.Message == BlockFailure)
                    {
                        // The selection continues without the loop.
                    }
                }

                return Stream.Never<int>();
            })
            .SwitchS()
            .Listen(static _ => { });

        Transaction.RunVoid(() =>
        {
            streamSink.Send(1);
            selectCellSink.Send(1);
        });

        streamSink.Send(2);

        await Assert.That(@out).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
        await Assert.That(keep.Count).IsEqualTo(1);
    }

    // A loop that a block defines can have an operator that fires in the transaction of the block.
    // The firing comes after the definition, thus the operator reads the loop.
    [Test]
    public async Task AnOperatorInALoopBlockThatSendsReadsTheLoop()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];

        IListener listener = Transaction.Run(() =>
        {
            Cell<int> totalCell = Cell.Loop<int>()
                .WithoutCaptures(loopCell =>
                {
                    streamSink.Send(1);
                    return streamSink.Snapshot(cell: loopCell, f: static (v, total) => v + total).Hold(10);
                });

            return totalCell.Listen(@out.Add);
        });

        streamSink.Send(2);
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [11, 13], ordering: CollectionOrdering.Matching);
    }

    // A looped cell keeps its own loop stream, and is not a looped behavior. Thus, its message
    // names the cell.
    [Test]
    public async Task ALoopedCellSampledBeforeItsLoopClosesThrows()
    {
        Exception? actual = null;

        try
        {
#pragma warning disable SF1001 // The read before the close is the subject of this test.
            _ = Cell.Loop<int>().WithoutCaptures(static l => Cell.Constant(l.Sample()));
#pragma warning restore SF1001 // The read before the close is the subject of this test.
        }
        catch (Exception e)
        {
            actual = e;
        }

        await Assert.That(actual).IsTypeOf<InvalidOperationException>();
        await Assert.That(actual?.Message).IsEqualTo("LoopedCell was sampled before it was looped. Inside the loop, use SampleLazy, which gives the value after the loop closes.");
    }

    [Test]
    public async Task ALoopedBehaviorSampledBeforeItsLoopClosesThrows()
    {
        Exception? actual = null;

        try
        {
#pragma warning disable SF1001 // The read before the close is the subject of this test.
            _ = Behavior.Loop<int>().WithoutCaptures(static l => Behavior.Constant(l.Sample()));
#pragma warning restore SF1001 // The read before the close is the subject of this test.
        }
        catch (Exception e)
        {
            actual = e;
        }

        await Assert.That(actual).IsTypeOf<InvalidOperationException>();
        await Assert.That(actual?.Message).IsEqualTo("LoopedBehavior was sampled before it was looped. Inside the loop, use SampleLazy, which gives the value after the loop closes.");
    }

    [Test]
    public async Task FunctionalBehaviorLoopWithCaptures()
    {
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(0);

        (Behavior<int> resultBehavior, Behavior<int> secondBehavior) =
            Behavior.Loop<int>()
                .WithCaptures(l =>
                    (Behavior: Operational.Updates(behaviorSink).Snapshot(behavior: l, f: static (n, o) => n + o).Hold(0).AsBehavior(),
                        Captures: behaviorSink.Map(static v => 2 * v)));

        List<int> @out = [];
        List<int> out2 = [];

        using (Transaction.Run(() => Operational.Value(resultBehavior).Listen(@out.Add)))
        using (Transaction.Run(() => Operational.Value(secondBehavior).Listen(out2.Add)))

        {
            behaviorSink.Send(1);
            behaviorSink.Send(2);
            behaviorSink.Send(3);
        }

        await Assert.That(@out).IsEquivalentTo(expected: [0, 1, 3, 6], ordering: CollectionOrdering.Matching);
        await Assert.That(out2).IsEquivalentTo(expected: [0, 2, 4, 6], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task FunctionalCellLoop()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);

        Cell<int> resultCell =
            Cell.Loop<int>()
                .WithoutCaptures(l => cellSink.Updates().Snapshot(cell: l, f: static (n, o) => n + o).Hold(0));

        List<int> @out = [];

        using (Transaction.Run(() => resultCell.Listen(@out.Add)))
        {
            cellSink.Send(1);
            cellSink.Send(2);
            cellSink.Send(3);
        }

        await Assert.That(@out).IsEquivalentTo(expected: [0, 1, 3, 6], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task FunctionalCellLoopWithCaptures()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);

        (Cell<int> resultCell, Cell<int> secondCell) =
            Cell.Loop<int>()
                .WithCaptures(l =>
                    (Cell: cellSink.Updates().Snapshot(cell: l, f: static (n, o) => n + o).Hold(0),
                        Captures: cellSink.Map(static v => 2 * v)));

        List<int> @out = [];
        List<int> out2 = [];

        using (Transaction.Run(() => resultCell.Listen(@out.Add)))
        using (Transaction.Run(() => secondCell.Listen(out2.Add)))

        {
            cellSink.Send(1);
            cellSink.Send(2);
            cellSink.Send(3);
        }

        await Assert.That(@out).IsEquivalentTo(expected: [0, 1, 3, 6], ordering: CollectionOrdering.Matching);
        await Assert.That(out2).IsEquivalentTo(expected: [0, 2, 4, 6], ordering: CollectionOrdering.Matching);
    }

    // Desired behavior:
    //A list of items of type TestObject are held in a cell.  TestObject contains a cell of type int named Output, which
    //comes from other values. At each new TestObject, it has the values for the cells from
    //which gives Output. The sum of all Output values in the list must always be 50 or greater.
    // Public rather than private, and the change is not cosmetic: while this was private its one
    // test never ran, with NUnit or anything else. TUnit requires a public type and says so at
    // build time, thus the selection was to let the test run, or to remove it. It runs.
    public sealed class DependencyCycleTest
    {
        // Switch over the sum of the Output cells in the list.
        // This does not work. The code must recurse to keep the list correct when the sum is very low
        // (a caller can add only one item in each transaction). The current implementation throws an
        // exception that reports a dependency cycle, and that is the correct behavior.
        [Test]
        public async Task TestSwitchCLoop()
        {
            Exception? actual = null;

            try
            {
                StreamSink<IReadOnlyList<TestObject>> cellStreamSink =
                    Stream.CreateSink<IReadOnlyList<TestObject>>(static (_, last) => last);

#pragma warning disable SF1002 // The cycle is the subject of this test.
                Cell<IReadOnlyList<TestObject>> cell =
                    Cell.Loop<IReadOnlyList<TestObject>>()
                        .WithoutCaptures(cellLoop =>
                            cellStreamSink
                                .Map(static v => (Func<IReadOnlyList<TestObject>, IReadOnlyList<TestObject>>)(_ => v))
                                .Merge(
                                    stream2: cellLoop
                                        .Map(static oo => oo.Select(static o => o.Output).Lift(static vv => vv.Sum()))
                                        .SwitchC()
                                        .Updates()
                                        .Filter(static sum => sum < 50)
                                        .MapTo(
                                            (Func<IReadOnlyList<TestObject>, IReadOnlyList<TestObject>>)(static v =>
                                            [
                                                .. v, new TestObject()
                                            ])),
                                    f: static (f, g) => v => g(f(v)))
                                .Snapshot(cell: cellLoop, f: static (f, v) => f(v))
                                .Hold([.. Enumerable.Range(start: 1, count: 10).Select(static _ => new TestObject())]));
#pragma warning restore SF1002 // The cycle is the subject of this test.

                cell.Sample()[2].Input1.Send(1);
                cell.Sample()[1].Input1.Send(-20);
                cellStreamSink.Send([]);
            }
            catch (AggregateException e)
            {
                actual = e.InnerExceptions.OfType<DependencyCycleException>().FirstOrDefault();
            }
            catch (Exception e)
            {
                actual = e;
            }

            await Assert.That(actual).IsTypeOf<DependencyCycleException>();
            await Assert.That(actual?.Message).IsEqualTo("A dependency cycle was detected.");
        }

        // Switch over the sum of the Output cell value streams in the list.
        // This does not work, because we miss the first Values stream event when the list changes.
        // The code must also recurse to keep the list correct when the sum is very low. A caller can
        // add only one item in each transaction.
        [Test]
        public async Task TestSwitchSValuesLoop()
        {
            StreamSink<IReadOnlyList<TestObject>> cellStreamSink =
                Stream.CreateSink<IReadOnlyList<TestObject>>(static (_, last) => last);

            Cell<IReadOnlyList<TestObject>> cell =
                Cell.Loop<IReadOnlyList<TestObject>>()
                    .WithoutCaptures(cellLoop =>
                        cellStreamSink
                            .Map(static v => (Func<IReadOnlyList<TestObject>, IReadOnlyList<TestObject>>)(_ => v))
                            .Merge(
                                stream2: cellLoop
                                    .Map(static oo =>
                                        oo.Select(static o => o.Output).Lift(static vv => vv.Sum()).Values())
                                    .SwitchS()
                                    .Filter(static sum => sum < 50)
                                    .MapTo(
                                        (Func<IReadOnlyList<TestObject>, IReadOnlyList<TestObject>>)(static v =>
                                        [
                                            .. v, new TestObject()
                                        ])),
                                f: static (f, g) => v => g(f(v)))
                            .Snapshot(cell: cellLoop, f: static (f, v) => f(v))
                            .Hold([.. Enumerable.Range(start: 1, count: 10).Select(static _ => new TestObject())]));

            List<int> objectCounts = [-1];
            using IListener listener = cell.Listen(vv => objectCounts.Add(vv.Count));
            objectCounts.Add(-1);
            cell.Sample()[2].Input1.Send(1);
            objectCounts.Add(-1);
            cell.Sample()[1].Input1.Send(-20);
            objectCounts.Add(-1);
            cellStreamSink.Send([]);
            objectCounts.Add(-1);

            // Ideal result, likely not achievable.
            //await Assert.That(objectCounts).IsEquivalentTo(new[] { -1, 10, -1, 11, -1, 15, -1, 10, -1 });

            // Glitchy result, also not returned by this method.
            //await Assert.That(objectCounts).IsEquivalentTo(new[] { -1, 10, -1, 11, -1, 12, 13, 14, 15, -1,
            //0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, -1 });

            // Incorrect result we will see.
            await Assert.That(objectCounts).IsEquivalentTo([-1, 10, -1, 11, -1, 12, -1, 0, -1]);
        }

        // Switch over the sum of the Output cells in the list, deferring the firings from the Values stream.
        // This works, because it lets the Values recurse. It fires each step in a new transaction
        // immediately after the transaction of the previous step. The one drawback is that each step
        // of the recursion is in a new transaction. Thus, it shows "glitchy" behavior, where the
        // incorrect states in the middle are external.
        [Test]
        public async Task TestSwitchCDeferredLoop()
        {
            StreamSink<IReadOnlyList<TestObject>> cellStreamSink =
                Stream.CreateSink<IReadOnlyList<TestObject>>(static (_, last) => last);

            Cell<IReadOnlyList<TestObject>> cell =
                Cell.Loop<IReadOnlyList<TestObject>>()
                    .WithoutCaptures(cellLoop =>
                        cellStreamSink
                            .OrElse(
                                Operational
                                    .Defer(
                                        cellLoop.Map(static oo =>
                                                oo.Select(static o => o.Output).Lift(static vv => vv.Sum()))
                                            .SwitchC()
                                            .Values())
                                    .Filter(static sum => sum < 50)
                                    .Snapshot(
                                        cell: cellLoop,
                                        f: static (_, items) =>
                                            (IReadOnlyList<TestObject>)[.. items, new TestObject()]))
                            .Hold([.. Enumerable.Range(start: 1, count: 10).Select(static _ => new TestObject())]));

            List<int> objectCounts = [-1];
            using IListener listener = cell.Listen(vv => objectCounts.Add(vv.Count));
            objectCounts.Add(-1);
            cell.Sample()[2].Input1.Send(1);
            objectCounts.Add(-1);
            cell.Sample()[1].Input1.Send(-20);
            objectCounts.Add(-1);
            cellStreamSink.Send([]);
            objectCounts.Add(-1);

            // Ideal result, likely not achievable.
            //await Assert.That(objectCounts).IsEquivalentTo(new[] { -1, 10, -1, 11, -1, 15, -1, 10, -1 });

            // Glitchy result, but correct otherwise.
            await Assert.That(objectCounts)
                .IsEquivalentTo([-1, 10, -1, 11, -1, 12, 13, 14, 15, -1, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, -1]);
        }

        // Switch over the sum of the Output cells in the list, deferring the firings from the Values stream, and use a
        // better API.
        // This is the same as the previous solution, but it uses a special version of SwitchC that
        // defers the Values stream firings. This API captures the intent of the SwitchC call better.
        // It also lets the type system check for correct uses of the looped cell.
        // When the types change, the SwitchCWithDeferredValues() call becomes
        // SwitchC().DeferredValues() with SwitchC() on the cell loop returning a special type containing the
        // DeferredValues() and DeferredUpdates() methods.
        [Test]
        public async Task TestSwitchCDeferredLoopWithBetterApi()
        {
            StreamSink<IReadOnlyList<TestObject>> cellStreamSink =
                Stream.CreateSink<IReadOnlyList<TestObject>>(static (_, last) => last);

            Cell<IReadOnlyList<TestObject>> cell =
                Cell.Loop<IReadOnlyList<TestObject>>()
                    .WithoutCaptures(cellLoop =>
                        cellStreamSink
                            .OrElse(
                                cellLoop.Map(static oo => oo.Select(static o => o.Output).Lift(static vv => vv.Sum()))
                                    .SwitchCWithDeferredValues()
                                    .Filter(static sum => sum < 50)
                                    .Snapshot(
                                        cell: cellLoop,
                                        f: static (_, items) =>
                                            (IReadOnlyList<TestObject>)[.. items, new TestObject()]))
                            .Hold([.. Enumerable.Range(start: 1, count: 10).Select(static _ => new TestObject())]));

            List<int> objectCounts = [-1];
            using IListener listener = cell.Listen(vv => objectCounts.Add(vv.Count));
            objectCounts.Add(-1);
            cell.Sample()[2].Input1.Send(1);
            objectCounts.Add(-1);
            cell.Sample()[1].Input1.Send(-20);
            objectCounts.Add(-1);
            cellStreamSink.Send([]);
            objectCounts.Add(-1);

            // Ideal result, likely not achievable.
            //await Assert.That(objectCounts).IsEquivalentTo(new[] { -1, 10, -1, 11, -1, 15, -1, 10, -1 });

            // Glitchy result, but correct otherwise.
            await Assert.That(objectCounts)
                .IsEquivalentTo([-1, 10, -1, 11, -1, 12, 13, 14, 15, -1, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, -1]);
        }

        private sealed class TestObject
        {
            public TestObject()
            {
                this.Input1 = Stream.CreateSink<int>(static (_, last) => last);
                Cell<int> input1Cell = this.Input1.Hold(3);

                this.Input2 = Stream.CreateSink<int>(static (_, last) => last);
                Cell<int> input2Cell = this.Input2.Hold(2);

                this.Output = input1Cell.Lift(cell2: input2Cell, f: static (i1, i2) => i1 + i2);
            }

            public StreamSink<int> Input1 { get; }
            private StreamSink<int> Input2 { get; }
            public Cell<int> Output { get; }
        }
    }

    // B155: a block that samples its loop too early is a mistake of the caller. Where the block runs
    // in the function of an operator or in a handler, the caller of Send gets the exception, the
    // transaction rolls back, and the operator gets the next value. 6.1.1 gave no exception, and
    // the operator stopped.
    [Test]
    [Arguments(LoopBlockCaller.StreamMap)]
    [Arguments(LoopBlockCaller.CellMap)]
    [Arguments(LoopBlockCaller.Listen)]
    [Arguments(LoopBlockCaller.Lift)]
    [Arguments(LoopBlockCaller.Merge)]
    [Arguments(LoopBlockCaller.SnapshotLatest)]
    [Arguments(LoopBlockCaller.Switch)]
    [Arguments(LoopBlockCaller.BehaviorLoop)]
    [Arguments(LoopBlockCaller.ForwardReference)]
    public async Task ALoopBlockThatSamplesItsLoopTooEarlyInACallbackFailsTheSend(LoopBlockCaller caller)
    {
        CellSink<int> inputCellSink = Cell.CreateSink(0);
        List<int> @out = [];
        List<int> others = [];

        using IListener otherListener = inputCellSink.Updates().Listen(others.Add);
        using IListener listener = ListenToALoopBlock(inputCell: inputCellSink, caller: caller, @out: @out);

        inputCellSink.Send(1);

        await Assert.That(() => inputCellSink.Send(Mistake))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessageContaining("was sampled before it was looped");

        await Assert.That(inputCellSink.Sample()).IsEqualTo(1);

        inputCellSink.Send(3);
        inputCellSink.Send(4);

        await Assert.That(@out).IsEquivalentTo(expected: [10, 30, 40], ordering: CollectionOrdering.Matching);

        await Assert.That(others.Where(static v => v != Mistake))
            .IsEquivalentTo(expected: [1, 3, 4], ordering: CollectionOrdering.Matching);
    }

    // A block that gives null does not throw, but the close of its loop does. The loop then also has
    // no definition, and an operator that reads it does not fail a later send.
    [Test]
    public async Task AnOperatorFromALoopBlockThatGaveNullDoesNotFailALaterSend()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];
        List<object> keep = [];

        using IListener listener = streamSink.Listen(@out.Add);

        await Assert.That(
                () => Cell.Loop<int>()
                    .WithoutCaptures(loopCell =>
                    {
                        keep.Add(streamSink.Snapshot(cell: loopCell, f: static (v, c) => v + c).Hold(0));

                        // ReSharper disable once NullableWarningSuppressionIsUsed - The null is the subject of this test.
                        return null!;
                    }))
            .Throws<Exception>();

        streamSink.Send(1);
        streamSink.Send(2);

        await Assert.That(@out).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
        await Assert.That(keep.Count).IsEqualTo(1);
    }

    private const int Mistake = 2;

    // Runs a loop block for each value of the input. The block samples its loop too early for the
    // value Mistake.
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the list, which the caller gives.
    private static IListener ListenToALoopBlock(Cell<int> inputCell, LoopBlockCaller caller, List<int> @out)
    {
#pragma warning disable SF1001 // The read before the close is the subject of this test.
        static int BuildCell(int value) =>
            Cell.Loop<int>()
                .WithoutCaptures(loopCell => Cell.Constant(value == Mistake ? loopCell.Sample() : value * 10))
                .Sample();

        static int BuildBehavior(int value) =>
            Behavior.Loop<int>()
                .WithoutCaptures(loopBehavior =>
                    Behavior.Constant(value == Mistake ? loopBehavior.Sample() : value * 10))
                .Sample();

        static int BuildObject(int value) =>
            ForwardReference<Holder>.WithoutCaptures(loop =>
                {
                    Cell<int> valueCell = loop.Map(static h => h.ValueCell).SwitchC();
                    return new Holder(Cell.Constant(value == Mistake ? valueCell.Sample() : value * 10));
                })
                .ValueCell.Sample();
#pragma warning restore SF1001 // The read before the close is the subject of this test.

        Stream<int> updatesStream = inputCell.Updates();

        return caller switch
        {
            LoopBlockCaller.StreamMap => updatesStream.Map(BuildCell).Listen(@out.Add),
            LoopBlockCaller.CellMap => inputCell.Map(BuildCell).Updates().Listen(@out.Add),
            LoopBlockCaller.Listen => updatesStream.Listen(v => @out.Add(BuildCell(v))),
            LoopBlockCaller.Lift => inputCell.Lift(cell2: Cell.Constant(0), f: static (v, _) => BuildCell(v))
                .Updates()
                .Listen(@out.Add),
            LoopBlockCaller.Merge => updatesStream.Merge(stream2: updatesStream.Map(static v => v), f: static (v, _) => BuildCell(v))
                .Listen(@out.Add),
            LoopBlockCaller.SnapshotLatest => updatesStream
                .SnapshotLatest(cell: Cell.Constant(0), f: static (v, _) => BuildCell(v))
                .Listen(@out.Add),
            LoopBlockCaller.Switch => inputCell.Map(static v => Cell.Constant(BuildCell(v)))
                .SwitchC()
                .Updates()
                .Listen(@out.Add),
            LoopBlockCaller.BehaviorLoop => updatesStream.Map(BuildBehavior).Listen(@out.Add),
            _ => updatesStream.Map(BuildObject).Listen(@out.Add)
        };
    }

    // The selector of a switch that a loop block left builds a new cell from the dead loop at each
    // later send. That cell makes its first value in the sample phase, and the read throws. The
    // sample phase takes that throw as no value, as the drain does. Thus, the send commits. A read
    // of the switch still throws, because the selected cell has no value (B189).
    [Test]
    public async Task ASwitchWhoseSelectorBuildsACellFromADeadLoopDoesNotFailALaterSend()
    {
        CellSink<int> outerCellSink = Cell.CreateSink(0);
        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();
        List<int> others = [];
        Cell<int>? switchCell = null;

        using IListener otherListener = otherStreamSink.Listen(others.Add);

        await Assert.That(() => _ = Cell.Loop<int>()
                .WithoutCaptures(loopCell =>
                {
                    switchCell = outerCellSink.Map(v => loopCell.Map(c => c + v)).SwitchC();
                    throw new InvalidOperationException(BlockFailure);
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage(BlockFailure);

        for (int i = 1; i <= 3; i++)
        {
            int value = i;

            Transaction.RunVoid(() =>
            {
                outerCellSink.Send(value);
                otherStreamSink.Send(value);
            });
        }

        await Assert.That(outerCellSink.Sample()).IsEqualTo(3);
        await Assert.That(others).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
        await Assert.That(() => switchCell?.Sample()).ThrowsExactly<InvalidOperationException>();
    }

    // The sample phase keeps up to 2,048 samples in a list, and puts each later sample in an
    // overflow (TransactionInternal.LargestQueue). A cell from a dead loop that a transaction
    // builds after that many new cells makes its first value in the overflow. The overflow also
    // takes the read as no value. Thus, the transaction commits, and each cell after it gets its
    // value (B189).
    [Test]
    public async Task ACellFromADeadLoopInTheOverflowOfTheSamplesDoesNotFailItsTransaction()
    {
        const int cellCount = 2_100;
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        Cell<int>? deadLoopCell = null;

        await Assert.That(() => _ = Cell.Loop<int>()
                .WithoutCaptures(loopCell =>
                {
                    deadLoopCell = loopCell;
                    throw new InvalidOperationException(BlockFailure);
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage(BlockFailure);

        List<Cell<int>> cellsBefore = [];
        Cell<int>? fromTheLoopCell = null;
        Cell<int>? afterCell = null;

        Transaction.RunVoid(() =>
        {
            for (int i = 0; i < cellCount; i++)
            {
                cellsBefore.Add(sourceCellSink.Map(static v => v + 1));
            }

            fromTheLoopCell = deadLoopCell?.Map(static v => v + 1);
            afterCell = sourceCellSink.Map(static v => v + 2);
        });

        await Assert.That(cellsBefore.All(static cell => cell.Sample() == 2)).IsTrue();
        await Assert.That(afterCell?.Sample()).IsEqualTo(3);
        await Assert.That(() => fromTheLoopCell?.Sample()).ThrowsExactly<InvalidOperationException>();
    }

    // After each read of a dead loop, the run of the overflow continues at the next sample. Each
    // cell from the dead loop is between two usual cells here, in more than one array of the
    // overflow (BlockQueue.BlockSize). The functions of the usual cells record their sequence in the
    // transaction, because a later read of a cell calculates a value that the run did not.
    [Test]
    public async Task EachCellBetweenCellsFromADeadLoopInTheOverflowGetsItsValueInTheTransaction()
    {
        const int cellCount = 2_100;
        const int deadCount = 1_100;
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        Cell<int>? deadLoopCell = null;

        await Assert.That(() => _ = Cell.Loop<int>()
                .WithoutCaptures(loopCell =>
                {
                    deadLoopCell = loopCell;
                    throw new InvalidOperationException(BlockFailure);
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage(BlockFailure);

        List<int> calculated = [];
        List<Cell<int>?> keep = [];

        Transaction.RunVoid(() =>
        {
            for (int i = 0; i < cellCount + deadCount; i++)
            {
                int position = i;

                if (i >= cellCount)
                {
                    keep.Add(deadLoopCell?.Map(static v => v + 1));
                }

                keep.Add(
                    sourceCellSink.Map(v =>
                    {
                        calculated.Add(position);

                        return v + position;
                    }));
            }
        });

        await Assert.That(calculated)
            .IsEquivalentTo(
                expected: Enumerable.Range(start: 0, count: cellCount + deadCount),
                ordering: CollectionOrdering.Matching);

        await Assert.That(keep.Count).IsEqualTo(cellCount + 2 * deadCount);
    }

    // An operator with more than one input reads the dead loop at its first firing, and gives no
    // value. It then stops, as an operator with one input does. Thus, the loop throws at the first
    // firing only, and not at each later firing (O82). The count is of the throws on the thread of
    // this test. A read in the function of a merge throws two times in one firing.
    [Test]
    [Arguments(DeadLoopOperator.Lift)]
    [Arguments(DeadLoopOperator.LiftList)]
    [Arguments(DeadLoopOperator.Merge)]
    [Arguments(DeadLoopOperator.MergeList)]
    [Arguments(DeadLoopOperator.SnapshotLatest)]
    [Arguments(DeadLoopOperator.SnapshotLatestTwo)]
    [Arguments(DeadLoopOperator.Apply)]
    public async Task AnOperatorOfADeadLoopThrowsOneTimeAndNotAtEachFiring(DeadLoopOperator kind)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<object> keep = [];
        int thread = Environment.CurrentManagedThreadId;
        int throws = 0;

        await Assert.That(() => BuildALoopBlockThatThrows(stream: streamSink, kind: kind, keep: keep))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage(BlockFailure);

        AppDomain.CurrentDomain.FirstChanceException += Count;

        int atTheFirstSend;

        try
        {
            streamSink.Send(1);
            atTheFirstSend = throws;
            streamSink.Send(2);
            streamSink.Send(3);
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= Count;
        }

        await Assert.That(atTheFirstSend).IsGreaterThan(0);
        await Assert.That(throws).IsEqualTo(atTheFirstSend);
        await Assert.That(keep.Count).IsEqualTo(1);

        return;

        void Count(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
        {
            if (Environment.CurrentManagedThreadId == thread
                && e.Exception is InvalidOperationException { Message: var message }
                && message.StartsWith(
                    value: "LoopedCell was sampled before it was looped.",
                    comparisonType: StringComparison.Ordinal))
            {
                throws++;
            }
        }
    }

    // A loop block that returns null makes a mistake that the exception names (G118).
    [Test]
    public async Task ACellLoopBlockThatReturnsNullThrowsAnExceptionThatSaysSo() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - The null is the subject of this test.
        await Assert.That(() => _ = Cell.Loop<int>().WithoutCaptures(static _ => null!))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("The block of the loop returned null. It must return the cell that defines the loop.");

    [Test]
    public async Task AStreamLoopBlockThatReturnsNullThrowsAnExceptionThatSaysSo() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - The null is the subject of this test.
        await Assert.That(() => _ = Stream.Loop<int>().WithoutCaptures(static _ => null!))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("The block of the loop returned null. It must return the stream that defines the loop.");

    [Test]
    public async Task ABehaviorLoopBlockThatReturnsNullThrowsAnExceptionThatSaysSo() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - The null is the subject of this test.
        await Assert.That(() => _ = Behavior.Loop<int>().WithoutCaptures(static _ => null!))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("The block of the loop returned null. It must return the behavior that defines the loop.");

    private sealed class Holder(in Cell<int> valueCell)
    {
        public Cell<int> ValueCell { get; } = valueCell;
    }

    private const string BlockFailure = "block";

    // Builds an operator on the stream that reads the loop, keeps it, and throws. Thus, the loop
    // gets no definition.
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the list, which every caller gives.
    private static void BuildALoopBlockThatThrows(Stream<int> stream, DeadLoopOperator kind, List<object> keep)
    {
        if (kind == DeadLoopOperator.BehaviorSnapshot)
        {
            _ = Behavior.Loop<int>()
                .WithoutCaptures(loopBehavior =>
                {
                    keep.Add(stream.Snapshot(behavior: loopBehavior, f: static (v, b) => v + b).Hold(0));
                    throw new InvalidOperationException(BlockFailure);
                });

            return;
        }

        _ = Cell.Loop<int>()
            .WithoutCaptures(loopCell =>
            {
                keep.Add(
                    kind switch
                    {
                        DeadLoopOperator.Snapshot => stream.Snapshot(cell: loopCell, f: static (v, c) => v + c).Hold(0),
                        DeadLoopOperator.Gate => stream.Gate(loopCell.Map(static c => c > 0)).Hold(0),
                        DeadLoopOperator.AccumLazy => stream.AccumLazy(
                            initialState: loopCell.SampleLazy(),
                            f: static (v, total) => v + total),
                        DeadLoopOperator.Lift => stream.Hold(0).Lift(cell2: loopCell, f: static (v, c) => v + c).Updates().Hold(0),
                        DeadLoopOperator.LiftList => new[] { stream.Hold(0), loopCell }.Lift().Updates().Hold([]),
                        DeadLoopOperator.SnapshotLatest => stream
                            .SnapshotLatest(cell: loopCell, f: static (v, c) => v + c)
                            .Hold(0),
                        DeadLoopOperator.SnapshotLatestTwo => stream
                            .SnapshotLatest(cell1: Cell.Constant(0), cell2: loopCell, f: static (v, c, d) => v + c + d)
                            .Hold(0),
                        DeadLoopOperator.Apply => loopCell
                            .Apply(stream.Map<int, Func<int, int>>(static v => c => v + c).Hold(static c => c))
                            .Updates()
                            .Hold(0),
                        DeadLoopOperator.SwitchC => stream.Hold(0).Map<int, Cell<int>>(_ => loopCell).SwitchC().Updates().Hold(0),
#pragma warning disable SF1001 // The read of the loop that has no definition is the subject of this test.
                        DeadLoopOperator.Merge => stream
                            .Merge(stream2: stream.Map(static v => v), f: (v, w) => v + w + loopCell.Sample())
                            .Hold(0),
                        DeadLoopOperator.MergeList => new[] { stream, stream.Map(static v => v) }
                            .Merge((v, w) => v + w + loopCell.Sample())
                            .Hold(0),
                        _ => stream.Map(v => v + loopCell.Sample()).Hold(0)
#pragma warning restore SF1001 // The read of the loop that has no definition is the subject of this test.
                    });

                throw new InvalidOperationException(BlockFailure);
            });
    }
}

public enum DeadLoopOperator
{
    Snapshot,
    Gate,
    AccumLazy,
    BehaviorSnapshot,
    Map,
    Lift,
    LiftList,
    Merge,
    MergeList,
    SnapshotLatest,
    SnapshotLatestTwo,
    Apply,
    SwitchC
}

public enum LoopBlockCaller
{
    StreamMap,
    CellMap,
    Listen,
    Lift,
    Merge,
    SnapshotLatest,
    Switch,
    BehaviorLoop,
    ForwardReference
}

file static class TestExtensions
{
    public static Stream<T> SwitchCWithDeferredValues<T>(this Cell<Cell<T>> ccaCell) =>
        Operational.Defer(ccaCell.SwitchC().Values());
}
