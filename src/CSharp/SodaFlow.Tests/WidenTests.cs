using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class WidenTests
{
    [Test]
    public async Task CellWidenHoldsTheSameValuesAsTheBaseType()
    {
        List<string> first = ["a"];
        List<string> second = ["b"];
        CellSink<List<string>> sinkCellSink = Cell.CreateSink(first);
        Cell<IReadOnlyList<string>> widenCell = sinkCellSink.Widen<IReadOnlyList<string>>();
        List<IReadOnlyList<string>> seen = [];
        using IListener listener = widenCell.Listen(seen.Add);

        sinkCellSink.Send(second);

        await Assert.That(widenCell.Sample()).IsSameReferenceAs(second);
        await Assert.That(seen).IsEquivalentTo(expected: new IReadOnlyList<string>[] { first, second }, ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task StreamWidenFiresTheSameValuesAsTheBaseType()
    {
        List<string> first = ["a"];
        List<string> second = ["b"];
        StreamSink<List<string>> sinkStreamSink = Stream.CreateSink<List<string>>();
        Stream<IEnumerable<string>> widenStream = sinkStreamSink.Widen<IEnumerable<string>>();
        List<IEnumerable<string>> seen = [];
        using IListener listener = widenStream.Listen(seen.Add);

        sinkStreamSink.Send(first);
        sinkStreamSink.Send(second);

        await Assert.That(seen)
            .IsEquivalentTo(
                expected: new IEnumerable<string>[] { first, second },
                ordering: CollectionOrdering.Matching);

        await Assert.That(seen[0]).IsSameReferenceAs(first);
        await Assert.That(seen[1]).IsSameReferenceAs(second);
    }

    [Test]
    public async Task BehaviorWidenHoldsTheSameValuesAsTheBaseType()
    {
        List<string> first = ["a"];
        List<string> second = ["b"];
        BehaviorSink<List<string>> behaviorSink = Behavior.CreateSink(first);
        Behavior<IReadOnlyCollection<string>> widenBehavior = behaviorSink.Widen<IReadOnlyCollection<string>>();

        await Assert.That(widenBehavior.Sample()).IsSameReferenceAs(first);

        behaviorSink.Send(second);

        await Assert.That(widenBehavior.Sample()).IsSameReferenceAs(second);
    }

    // A cell is also an IBehavior. The ICell overload is more specific, thus Widen of a cell
    // is a cell.
    [Test]
    public async Task WidenOfACellIsACell()
    {
        Cell<string> cell = Cell.Constant("a");

        Cell<IComparable<string>> widenCell = cell.Widen<IComparable<string>>();

        await Assert.That(widenCell.Sample()).IsEqualTo("a");
    }

    // Covariance is only for reference types. Thus, a cell of int is not an ICell<object>, and the
    // compiler does not let Widen take it as one.
    [Test]
    public async Task ACellOfAValueTypeIsNotACovariantCellOfObject()
    {
        await Assert.That(typeof(ICell<object>).IsAssignableFrom(typeof(Cell<string>))).IsTrue();
        await Assert.That(typeof(ICell<object>).IsAssignableFrom(typeof(Cell<int>))).IsFalse();
        await Assert.That(typeof(IStream<object>).IsAssignableFrom(typeof(StreamSink<string>))).IsTrue();
        await Assert.That(typeof(IBehavior<object>).IsAssignableFrom(typeof(BehaviorSink<string>))).IsTrue();
    }

    [Test]
    public async Task WidenOfNullThrowsArgumentNullException()
    {
        ArgumentNullException? cellException =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(static () => ((ICell<object>)null!).Widen()).ThrowsExactly<ArgumentNullException>();

        ArgumentNullException? streamException =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(static () => ((IStream<object>)null!).Widen()).ThrowsExactly<ArgumentNullException>();

        ArgumentNullException? behaviorException =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(static () => ((IBehavior<object>)null!).Widen()).ThrowsExactly<ArgumentNullException>();

        await Assert.That(cellException?.ParamName).IsEqualTo("cell");
        await Assert.That(streamException?.ParamName).IsEqualTo("stream");
        await Assert.That(behaviorException?.ParamName).IsEqualTo("behavior");
    }

    // Widen to the type itself gives the same object, and makes no map.
    [Test]
    public async Task WidenToTheTypeItselfGivesTheSameObject()
    {
        Cell<string> cell = Cell.Constant("a");
        Stream<string> stream = Stream.Never<string>();
        Behavior<string> behavior = Behavior.Constant("a");
        ICell<string> cellAsInterface = cell;
        IStream<string> streamAsInterface = stream;
        IBehavior<string> behaviorAsInterface = behavior;

        await Assert.That(cellAsInterface.Widen()).IsSameReferenceAs(cell);
        await Assert.That(streamAsInterface.Widen()).IsSameReferenceAs(stream);
        await Assert.That(behaviorAsInterface.Widen()).IsSameReferenceAs(behavior);
    }

    // Widen of the placeholder of a loop reads the placeholder only after the loop closes.
    // Thus, a loop can go through Widen, and a sample of the widened cell in the loop stays lazy.
    [Test]
    public async Task ALoopCanGoThroughWidenOfThePlaceholder()
    {
        StreamSink<string> streamSink = Stream.CreateSink<string>();

        (Cell<string> joinedCell, LazySample<object> firstSample) =
            Cell.Loop<string>()
                .WithCaptures(l =>
                {
                    Cell<object> widenCell = l.Widen<object>();

                    Cell<string> nextCell =
                        streamSink.Snapshot(cell: widenCell, f: static (s, previous) => previous + s).Hold("a");

                    return (Cell: nextCell, Captures: widenCell.SampleLazy());
                });

        streamSink.Send("b");
        streamSink.Send("c");

        await Assert.That(joinedCell.Sample()).IsEqualTo("abc");
        await Assert.That(Cell.ConstantLazy(firstSample).Sample()).IsEqualTo("a");
    }

    // Widen of a cell from HoldLazy does not read the lazy value at the call. The transaction
    // reads it one time, at its end.
    [Test]
    public async Task WidenOfAHoldLazyCellDoesNotReadTheLazyValue()
    {
        int reads = 0;
        int readsAtTheWiden = -1;
        StreamSink<string> streamSink = Stream.CreateSink<string>();

        Cell<object> widenCell = Transaction.Run(() =>
        {
            Cell<object> widenCellLocal =
                streamSink.HoldLazy(
                        LazySample.Defer(() =>
                        {
                            reads++;

                            return "a";
                        }))
                    .Widen<object>();

            readsAtTheWiden = reads;

            return widenCellLocal;
        });

        await Assert.That(readsAtTheWiden).IsEqualTo(0);
        await Assert.That(widenCell.Sample()).IsEqualTo("a");
        await Assert.That(reads).IsEqualTo(1);
    }
}
