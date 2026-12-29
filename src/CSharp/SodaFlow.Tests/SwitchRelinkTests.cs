using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

/// <summary>
///     Covers two switches that change places in one transaction when one of them has no
///     listener. That switch links again in the drain of the transaction (B158).
/// </summary>
public sealed class SwitchRelinkTests
{
    // Which outer cell gets a source with a long chain before the transaction that moves the
    // switches. The chain gives the node of that cell a high rank.
    public enum DeepOuter
    {
        None,
        OuterOfA,
        OuterOfB
    }

    // b follows userCell, and a follows b. sideCellSink.Send(1) moves both: b then follows a, and a
    // follows a constant. Only b has a listener, thus a has no link until b selects it.
    [Test]
    [Arguments(DeepOuter.None)]
    [Arguments(DeepOuter.OuterOfA)]
    [Arguments(DeepOuter.OuterOfB)]
    public async Task TwoSwitchesCThatChangePlacesWhenOneHasNoListenerGiveTheNewValues(DeepOuter deepOuter)
    {
        SwapGraph graph = new();
        List<int> values = [];
        using IListener listener = graph.BCell.Listen(values.Add);

        graph.UserCellSink.Send(2);
        graph.UserCellSink.Send(3);
        graph.SendTheDeepOuter(deepOuter);
        graph.SideCellSink.Send(1);

        await Assert.That(graph.ACell.Sample()).IsEqualTo(1000);
        await Assert.That(graph.BCell.Sample()).IsEqualTo(1000);
        // ReSharper disable once UseIndexFromEndExpression - net472 has no System.Index.
        await Assert.That(values[values.Count - 1]).IsEqualTo(1000);
        await Assert.That(values.TrueForAll(static v => v is 1 or 2 or 3 or 1000)).IsTrue();
    }

    // The control: a has a listener also, thus no switch links again in the drain.
    [Test]
    [Arguments(DeepOuter.None)]
    [Arguments(DeepOuter.OuterOfA)]
    [Arguments(DeepOuter.OuterOfB)]
    public async Task TwoSwitchesCThatChangePlacesWhenBothHaveAListenerGiveTheNewValues(DeepOuter deepOuter)
    {
        SwapGraph graph = new();
        List<int> values = [];
        List<int> aValues = [];
        using IListener listener = graph.BCell.Listen(values.Add);
        using IListener aListener = graph.ACell.Listen(aValues.Add);

        graph.UserCellSink.Send(2);
        graph.UserCellSink.Send(3);
        graph.SendTheDeepOuter(deepOuter);
        graph.SideCellSink.Send(1);

        // ReSharper disable once UseIndexFromEndExpression - net472 has no System.Index.
        await Assert.That(values[values.Count - 1]).IsEqualTo(1000);
        // ReSharper disable once UseIndexFromEndExpression - net472 has no System.Index.
        await Assert.That(aValues[aValues.Count - 1]).IsEqualTo(1000);
        await Assert.That(values.TrueForAll(static v => v is 1 or 2 or 3 or 1000)).IsTrue();
        await Assert.That(aValues.TrueForAll(static v => v is 2 or 3 or 4 or 1000)).IsTrue();
    }

    // After the move, b follows a, and a follows the constant. Then a move back in one transaction
    // also changes places: b follows userCell again, and a follows b.
    [Test]
    [Arguments(DeepOuter.None)]
    [Arguments(DeepOuter.OuterOfA)]
    [Arguments(DeepOuter.OuterOfB)]
    public async Task TwoSwitchesCThatChangePlacesAgainWhenOneHasNoListenerGiveTheNewValues(DeepOuter deepOuter)
    {
        SwapGraph graph = new();
        List<int> values = [];
        using IListener listener = graph.BCell.Listen(values.Add);

        graph.SendTheDeepOuter(deepOuter);
        graph.SideCellSink.Send(1);
        graph.SideCellSink.Send(0);
        graph.UserCellSink.Send(7);

        await Assert.That(graph.BCell.Sample()).IsEqualTo(7);
        await Assert.That(graph.ACell.Sample()).IsEqualTo(8);
        // ReSharper disable once UseIndexFromEndExpression - net472 has no System.Index.
        await Assert.That(values[values.Count - 1]).IsEqualTo(7);
        await Assert.That(values).Contains(1000);
    }

    // A real cycle among the two switches still throws, and each switch keeps what it held.
    [Test]
    [Arguments(DeepOuter.None)]
    [Arguments(DeepOuter.OuterOfA)]
    [Arguments(DeepOuter.OuterOfB)]
    public async Task TwoSwitchesCThatMakeARealCycleWhenOneHasNoListenerThrow(DeepOuter deepOuter)
    {
        SwapGraph graph = new();
        List<int> values = [];
        using IListener listener = graph.BCell.Listen(values.Add);

        graph.SendTheDeepOuter(deepOuter);

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() => graph.PickBCellSink.Send(graph.CycleOuterCell))
            .ThrowsExactly<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        graph.UserCellSink.Send(5);

        await Assert.That(graph.BCell.Sample()).IsEqualTo(5);
        await Assert.That(graph.ACell.Sample()).IsEqualTo(6);
        // ReSharper disable once UseIndexFromEndExpression - net472 has no System.Index.
        await Assert.That(values[values.Count - 1]).IsEqualTo(5);
        await Assert.That(values.TrueForAll(static v => v is 1 or 5)).IsTrue();
    }

    private sealed class SwapGraph
    {
        public SwapGraph()
        {
            this.PickCellSink = Cell.CreateSink<Cell<int>>(this.SideCellSink);
            this.PickBCellSink = Cell.CreateSink<Cell<int>>(this.SideCellSink);
            Cell<int> deepCell = this.SideCellSink;

            for (int i = 0; i < 20; i++)
            {
                deepCell = deepCell.Map(static v => v);
            }

            this.DeepCell = deepCell;

            CellSink<Cell<int>> pickCellSink = this.PickCellSink;
            CellSink<Cell<int>> pickBCellSink = this.PickBCellSink;
            CellSink<int> userCellSink = this.UserCellSink;

            // b can select the map of its own loop. That selection is a real cycle, which a test
            // makes on purpose.
#pragma warning disable SF1002 // The cycle is the subject of a test.
            (this.BCell, this.ACell) =
                Cell.Loop<int>()
                    .WithCaptures(bLoop =>
                    {
                        Cell<int> followsBCell = bLoop.Map(static v => v + 1);

                        Cell<int> aLocalCell = pickCellSink.SwitchC()
                            .Map(v => v == 0 ? followsBCell : Cell.Constant(1000))
                            .SwitchC();

                        Cell<int> bLocalCell = pickBCellSink.SwitchC()
                            .Map(v =>
                                v switch
                                {
                                    0 => userCellSink,
                                    1 => aLocalCell,
                                    _ => followsBCell
                                })
                            .SwitchC();

                        return (Cell: bLocalCell, Captures: aLocalCell);
                    });
#pragma warning restore SF1002 // The cycle is the subject of a test.
        }

        public CellSink<int> SideCellSink { get; } = Cell.CreateSink(0);

        public CellSink<int> UserCellSink { get; } = Cell.CreateSink(1);

        private CellSink<Cell<int>> PickCellSink { get; }

        public CellSink<Cell<int>> PickBCellSink { get; }

        private Cell<int> DeepCell { get; }

        public Cell<int> ACell { get; }

        public Cell<int> BCell { get; }

        // Its value 2 makes b follow the map of b itself: a real cycle.
        public Cell<int> CycleOuterCell { get; } = Cell.Constant(2);

        public void SendTheDeepOuter(DeepOuter deepOuter)
        {
            switch (deepOuter)
            {
                case DeepOuter.OuterOfA:
                    this.PickCellSink.Send(this.DeepCell);
                    break;
                case DeepOuter.OuterOfB:
                    this.PickBCellSink.Send(this.DeepCell);
                    break;
                case DeepOuter.None:
                default:
                    break;
            }
        }
    }
}
