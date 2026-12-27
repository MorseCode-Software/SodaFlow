using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

/// <summary>
///     Covers the switches with a selector, and the switches over sinks. The type
///     of a sink derives from the type that the switch follows.
/// </summary>
public sealed class SwitchOverSinksAndSelectorTests
{
    [Test]
    public async Task SwitchSOfACellOfSinksFiresTheHeldSink()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        CellSink<StreamSink<int>> outerCellSink = Cell.CreateSink(firstStreamSink);

        await Assert.That(FiringsOfASwitch(
                stream: outerCellSink.SwitchS(),
                firstStreamSink: firstStreamSink,
                secondStreamSink: secondStreamSink,
                select: outerCellSink.Send))
            .IsEquivalentTo(expected: [1, 2, 4], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task SwitchSOfABehaviorOfSinksFiresTheHeldSink()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        BehaviorSink<StreamSink<int>> outerBehaviorSink = Behavior.CreateSink(firstStreamSink);

        await Assert.That(FiringsOfASwitch(
                stream: outerBehaviorSink.SwitchS(),
                firstStreamSink: firstStreamSink,
                secondStreamSink: secondStreamSink,
                select: outerBehaviorSink.Send))
            .IsEquivalentTo(expected: [1, 2, 4], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task SwitchSWithASelectorFiresTheSelectedStream()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        Row firstRow = new(EditsStreamSink: firstStreamSink, ValueCellSink: Cell.CreateSink(0));
        Row secondRow = new(EditsStreamSink: secondStreamSink, ValueCellSink: Cell.CreateSink(0));
        CellSink<Row> rowCellSink = Cell.CreateSink(firstRow);

        // The lambda gives a sink, and the compiler infers the type of its values.
        await Assert.That(FiringsOfASwitch(
                stream: rowCellSink.SwitchS(static row => row.EditsStreamSink),
                firstStreamSink: firstStreamSink,
                secondStreamSink: secondStreamSink,
                select: streamSink =>
                    rowCellSink.Send(streamSink == secondStreamSink ? secondRow : firstRow)))
            .IsEquivalentTo(expected: [1, 2, 4], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task SwitchCOfACellOfSinksFollowsTheHeldSink()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);
        CellSink<CellSink<int>> outerCellSink = Cell.CreateSink(firstCellSink);
        List<int> values = [];

        using IListener listener = outerCellSink.SwitchC().Listen(values.Add);

        firstCellSink.Send(2);
        outerCellSink.Send(secondCellSink);
        firstCellSink.Send(3);
        secondCellSink.Send(11);

        await Assert.That(values).IsEquivalentTo(expected: [1, 2, 10, 11], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task SwitchCWithASelectorFollowsTheSelectedCell()
    {
        Row firstRow = new(EditsStreamSink: Stream.CreateSink<int>(), ValueCellSink: Cell.CreateSink(1));
        Row secondRow = new(EditsStreamSink: Stream.CreateSink<int>(), ValueCellSink: Cell.CreateSink(10));
        CellSink<Row> rowCellSink = Cell.CreateSink(firstRow);
        List<int> values = [];

        using IListener listener = rowCellSink.SwitchC(static row => row.ValueCellSink).Listen(values.Add);

        firstRow.ValueCellSink.Send(2);

        // The selected cell changes in the transaction of the switch. The result is its new value.
        Transaction.RunVoid(() =>
        {
            rowCellSink.Send(secondRow);
            secondRow.ValueCellSink.Send(20);
        });

        firstRow.ValueCellSink.Send(3);
        secondRow.ValueCellSink.Send(21);

        await Assert.That(values).IsEquivalentTo(expected: [1, 2, 20, 21], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task SwitchCWithASelectorInALoopReadsTheObjectBack()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        Totals totals =
            ForwardReference<Totals>.WithoutCaptures(totalsLoop =>
            {
                Cell<int> totalCellLoop = totalsLoop.SwitchC(static t => t.TotalCell);

                return new Totals(
                    streamSink.Snapshot(cell: totalCellLoop, f: static (value, total) => value + total).Hold(0));
            });

        List<int> values = [];

        using IListener listener = totals.TotalCell.Listen(values.Add);

        streamSink.Send(1);
        streamSink.Send(2);

        await Assert.That(values).IsEquivalentTo(expected: [0, 1, 3], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task SwitchBOfACellOfBehaviorSinksFollowsTheHeldSink()
    {
        BehaviorSink<int> firstBehaviorSink = Behavior.CreateSink(1);
        BehaviorSink<int> secondBehaviorSink = Behavior.CreateSink(10);
        CellSink<BehaviorSink<int>> outerCellSink = Cell.CreateSink(firstBehaviorSink);
        Behavior<int> behavior = outerCellSink.SwitchB();

        await Assert.That(behavior.Sample()).IsEqualTo(1);

        outerCellSink.Send(secondBehaviorSink);
        secondBehaviorSink.Send(11);

        await Assert.That(behavior.Sample()).IsEqualTo(11);
    }

    [Test]
    public async Task SwitchBOfACellOfCellsFollowsTheHeldCell()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<Cell<int>> outerCellSink = Cell.CreateSink<Cell<int>>(firstCellSink);
        Behavior<int> behavior = outerCellSink.SwitchB();

        firstCellSink.Send(2);
        await Assert.That(behavior.Sample()).IsEqualTo(2);

        outerCellSink.Send(Cell.Constant(10));
        await Assert.That(behavior.Sample()).IsEqualTo(10);
    }

    [Test]
    public async Task SwitchBWithASelectorFollowsTheSelectedCell()
    {
        Row firstRow = new(EditsStreamSink: Stream.CreateSink<int>(), ValueCellSink: Cell.CreateSink(1));
        Row secondRow = new(EditsStreamSink: Stream.CreateSink<int>(), ValueCellSink: Cell.CreateSink(10));
        BehaviorSink<Row> rowBehaviorSink = Behavior.CreateSink(firstRow);
        Behavior<int> behavior = rowBehaviorSink.SwitchB(static row => row.ValueCellSink);

        await Assert.That(behavior.Sample()).IsEqualTo(1);

        rowBehaviorSink.Send(secondRow);
        secondRow.ValueCellSink.Send(11);

        await Assert.That(behavior.Sample()).IsEqualTo(11);
    }

    // Two overloads apply to these calls. The compiler must select the one of the exact type, as it did
    // before the overloads for a derived type.
    [Test]
    public async Task ASwitchOfTheExactTypeHasOneBestOverload()
    {
        Cell<Stream<int>> cellOfStreamCell = Cell.Constant(Stream.Never<int>());
        Cell<Cell<int>> cellOfCellCell = Cell.Constant(Cell.Constant(1));
        Cell<Behavior<int>> cellOfBehaviorCell = Cell.Constant(Behavior.Constant(2));
        Behavior<Stream<int>> behaviorOfStreamBehavior = Behavior.Constant(Stream.Never<int>());
        Behavior<Cell<int>> behaviorOfCellBehavior = Behavior.Constant(Cell.Constant(3));
        Behavior<Behavior<int>> behaviorOfBehaviorBehavior = Behavior.Constant(Behavior.Constant(4));

        using IListener listener =
            cellOfStreamCell.SwitchS().OrElse(behaviorOfStreamBehavior.SwitchS()).Listen(static _ => { });

        Cell<int> loopedCell =
            Cell.Loop<Cell<int>>()
                .WithCaptures(static cellLoop =>
                    (Cell: Cell.Constant(Cell.Constant(5)), Captures: cellLoop.SwitchC()))
                .Captures;

        await Assert.That(cellOfCellCell.SwitchC().Sample()).IsEqualTo(1);
        await Assert.That(cellOfBehaviorCell.SwitchB().Sample()).IsEqualTo(2);
        await Assert.That(behaviorOfCellBehavior.SwitchC().Sample()).IsEqualTo(3);
        await Assert.That(behaviorOfBehaviorBehavior.SwitchB().Sample()).IsEqualTo(4);
        await Assert.That(loopedCell.Sample()).IsEqualTo(5);
    }

    // The second transaction changes the outer value and fires the two streams. The firing is of the
    // stream that the outer had at the start of that transaction.
    private static List<int> FiringsOfASwitch(
        Stream<int> stream,
        StreamSink<int> firstStreamSink,
        StreamSink<int> secondStreamSink,
        Action<StreamSink<int>> select)
    {
        List<int> values = [];

        using IListener listener = stream.Listen(values.Add);

        firstStreamSink.Send(1);

        Transaction.RunVoid(() =>
        {
            select(secondStreamSink);
            firstStreamSink.Send(2);
            secondStreamSink.Send(3);
        });

        secondStreamSink.Send(4);
        firstStreamSink.Send(5);

        return values;
    }

    private sealed record Row(StreamSink<int> EditsStreamSink, CellSink<int> ValueCellSink);

    private sealed record Totals(Cell<int> TotalCell);
}
