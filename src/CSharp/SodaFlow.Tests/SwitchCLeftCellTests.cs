using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

/// <summary>
///     Covers a SwitchC that leaves a cell in the transaction where that cell gets a new value.
///     The switch does not hold that value at any time, thus no function after the switch gets
///     it (B153).
/// </summary>
public sealed class SwitchCLeftCellTests
{
    // The function of the map gets only the value of the new cell. Before, it also got the 0 of
    // the cell that the switch left, and the transaction threw DivideByZeroException.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AMapAfterASwitchCDoesNotGetTheValueOfTheCellThatItLeaves(bool outerSendsFirst)
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(2);
        CellSink<Cell<int>> selectCellSink = Cell.CreateSink<Cell<int>>(firstCellSink);
        Cell<int> dividedCell = selectCellSink.SwitchC().Map(static v => 100 / v);
        List<int> values = [];
        using IListener listener = dividedCell.Listen(values.Add);

        Transaction.RunVoid(() => SendBoth(
            outerSendsFirst: outerSendsFirst,
            selectCellSink: selectCellSink,
            newCell: secondCellSink,
            leftCellSink: firstCellSink,
            leftValue: 0));

        await Assert.That(values).IsEquivalentTo(expected: [100, 50], ordering: CollectionOrdering.Matching);
        await Assert.That(dividedCell.Sample()).IsEqualTo(50);
    }

    // The same, with a second SwitchC after the map.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AMapBetweenTwoSwitchesCDoesNotGetTheValueOfTheCellThatTheFirstLeaves(bool outerSendsFirst)
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(2);
        CellSink<Cell<int>> selectCellSink = Cell.CreateSink<Cell<int>>(firstCellSink);
        Cell<int> dividedCell = selectCellSink.SwitchC().Map(static v => 100 / v);
        CellSink<Cell<int>> secondSelectCellSink = Cell.CreateSink(dividedCell);
        Cell<int> switchCell = secondSelectCellSink.SwitchC();
        List<int> values = [];
        using IListener listener = switchCell.Listen(values.Add);

        Transaction.RunVoid(() => SendBoth(
            outerSendsFirst: outerSendsFirst,
            selectCellSink: selectCellSink,
            newCell: secondCellSink,
            leftCellSink: firstCellSink,
            leftValue: 0));

        await Assert.That(values).IsEquivalentTo(expected: [100, 50], ordering: CollectionOrdering.Matching);
        await Assert.That(switchCell.Sample()).IsEqualTo(50);
    }

    // The function runs one time in the transaction, with the value of the new cell.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TheFunctionOfAMapAfterASwitchCRunsOneTimeWithTheValueOfTheNewCell(bool outerSendsFirst)
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(2);
        CellSink<Cell<int>> selectCellSink = Cell.CreateSink<Cell<int>>(firstCellSink);
        List<int> arguments = [];

        Cell<int> mappedCell = selectCellSink.SwitchC()
            .Map(v =>
            {
                arguments.Add(v);

                return v * 10;
            });

        using IListener listener = mappedCell.Listen(static _ => { });
        arguments.Clear();

        Transaction.RunVoid(() => SendBoth(
            outerSendsFirst: outerSendsFirst,
            selectCellSink: selectCellSink,
            newCell: secondCellSink,
            leftCellSink: firstCellSink,
            leftValue: 7));

        await Assert.That(arguments).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
        await Assert.That(mappedCell.Sample()).IsEqualTo(20);
    }

    // The outer cell gives the cell that the switch follows now. The new selection keeps that cell,
    // thus its value of this transaction arrives.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASwitchCThatSelectsTheSameCellAgainGetsItsValueOfTheTransaction(bool outerSendsFirst)
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<Cell<int>> selectCellSink = Cell.CreateSink<Cell<int>>(firstCellSink);
        List<int> arguments = [];

        Cell<int> mappedCell = selectCellSink.SwitchC()
            .Map(v =>
            {
                arguments.Add(v);

                return v * 10;
            });

        List<int> values = [];
        using IListener listener = mappedCell.Listen(values.Add);
        arguments.Clear();

        Transaction.RunVoid(() => SendBoth(
            outerSendsFirst: outerSendsFirst,
            selectCellSink: selectCellSink,
            newCell: firstCellSink,
            leftCellSink: firstCellSink,
            leftValue: 5));

        await Assert.That(arguments).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
        await Assert.That(values).IsEquivalentTo(expected: [10, 50], ordering: CollectionOrdering.Matching);
    }

    // The outer cell comes through a long chain of maps, thus its value arrives after the value of
    // the cell that the switch leaves. The switch still gives only the value of the new cell.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AMapAfterASwitchCWithALongChainBeforeItsOuterCellDoesNotGetTheValueOfTheCellThatItLeaves(
        bool outerSendsFirst)
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(2);
        CellSink<int> indexCellSink = Cell.CreateSink(0);
        Cell<int> indexCell = indexCellSink;

        for (int i = 0; i < 20; i++)
        {
            indexCell = indexCell.Map(static v => v);
        }

        Cell<int> dividedCell = indexCell
            .Map(i => i == 0 ? (Cell<int>)firstCellSink : secondCellSink)
            .SwitchC()
            .Map(static v => 100 / v);

        List<int> values = [];
        using IListener listener = dividedCell.Listen(values.Add);

        Transaction.RunVoid(() =>
        {
            if (outerSendsFirst)
            {
                indexCellSink.Send(1);
                firstCellSink.Send(0);
            }
            else
            {
                firstCellSink.Send(0);
                indexCellSink.Send(1);
            }
        });

        await Assert.That(values).IsEquivalentTo(expected: [100, 50], ordering: CollectionOrdering.Matching);
    }

    // The transaction fails after the switch got its new outer value. The switch then follows the
    // cell that it followed before, and the next transaction gives each value of that cell.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASwitchCKeepsItsCellAndItsValuesAfterATransactionThatFails(bool outerSendsFirst)
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(2);
        CellSink<Cell<int>> selectCellSink = Cell.CreateSink<Cell<int>>(firstCellSink);
        Cell<int> dividedCell = selectCellSink.SwitchC().Map(static v => 100 / v);
        List<int> values = [];
        using IListener listener = dividedCell.Listen(values.Add);

        using IListener throwingListener = dividedCell.Updates()
            // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local - The throw is the test.
            .Listen(static v =>
            {
                if (v == 50)
                {
                    throw new InvalidOperationException("The transaction fails.");
                }
            });

        await Assert.That(() =>
                Transaction.RunVoid(() => SendBoth(
                    outerSendsFirst: outerSendsFirst,
                    selectCellSink: selectCellSink,
                    newCell: secondCellSink,
                    leftCellSink: firstCellSink,
                    leftValue: 4)))
            .Throws<InvalidOperationException>();

        firstCellSink.Send(5);
        firstCellSink.Send(10);

        await Assert.That(values).IsEquivalentTo(expected: [100, 20, 10], ordering: CollectionOrdering.Matching);
        await Assert.That(selectCellSink.Sample()).IsSameReferenceAs(firstCellSink);
    }

    // Lift and the public Updates after the switch gave the correct values before this change. They
    // still give one value in the transaction, from the new cell.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task LiftAndUpdatesAfterASwitchCGiveOnlyTheValueOfTheNewCell(bool outerSendsFirst)
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(2);
        CellSink<Cell<int>> selectCellSink = Cell.CreateSink<Cell<int>>(firstCellSink);
        Cell<int> switchCell = selectCellSink.SwitchC();
        CellSink<int> otherCellSink = Cell.CreateSink(1000);
        Cell<int> liftedCell = switchCell.Lift(cell2: otherCellSink, f: static (v, other) => v + other);
        List<int> liftedValues = [];
        List<int> updates = [];
        using IListener liftedListener = liftedCell.Listen(liftedValues.Add);
        using IListener updatesListener = switchCell.Updates().Listen(updates.Add);

        Transaction.RunVoid(() => SendBoth(
            outerSendsFirst: outerSendsFirst,
            selectCellSink: selectCellSink,
            newCell: secondCellSink,
            leftCellSink: firstCellSink,
            leftValue: 0));

        await Assert.That(liftedValues).IsEquivalentTo(expected: [1001, 1002], ordering: CollectionOrdering.Matching);
        await Assert.That(updates).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
    }

    private static void SendBoth(
        bool outerSendsFirst,
        CellSink<Cell<int>> selectCellSink,
        Cell<int> newCell,
        CellSink<int> leftCellSink,
        int leftValue)
    {
        if (outerSendsFirst)
        {
            selectCellSink.Send(newCell);
            leftCellSink.Send(leftValue);
        }
        else
        {
            leftCellSink.Send(leftValue);
            selectCellSink.Send(newCell);
        }
    }
}
