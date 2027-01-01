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

public sealed class BehaviorTests
{
    [Test]
    public async Task AsBehaviorOnAPlainBehaviorIsThatBehavior()
    {
        Behavior<int> behavior = Behavior.Constant(1);

        await Assert.That(behavior.AsBehavior()).IsSameReferenceAs(behavior);
    }

    // The switch follows the behavior that the cell selects, and a send to a behavior that is not
    // selected changes nothing.
    [Test]
    public async Task SwitchBOnACellOfBehaviorsFollowsTheSelectedBehavior()
    {
        BehaviorSink<int> firstBehaviorSink = Behavior.CreateSink(1);
        BehaviorSink<int> secondBehaviorSink = Behavior.CreateSink(10);
        CellSink<Behavior<int>> selectedCellSink = Cell.CreateSink<Behavior<int>>(firstBehaviorSink);
        Behavior<int> switchedBehavior = Transaction.Run(selectedCellSink.SwitchB);
        List<int> seen = [Read()];

        firstBehaviorSink.Send(2);
        seen.Add(Read());
        selectedCellSink.Send(secondBehaviorSink);
        seen.Add(Read());
        firstBehaviorSink.Send(3);
        seen.Add(Read());
        secondBehaviorSink.Send(11);
        seen.Add(Read());

        await Assert.That(seen).IsEquivalentTo(expected: [1, 2, 10, 10, 11], ordering: CollectionOrdering.Matching);

        return;

        int Read() => Transaction.Run(switchedBehavior.Sample);
    }

    [Test]
    public async Task TestHold()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Cell<int> cell = streamSink.Hold(0);
        List<int> @out = [];
        IListener listener = cell.Listen(@out.Add);
        streamSink.Send(2);
        streamSink.Send(9);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [0, 2, 9], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestSendNull()
    {
        CellSink<string?> cellSink = Cell.CreateSink<string?>(string.Empty);
        List<string?> @out = [];
        IListener listener = cellSink.Listen(@out.Add);
        cellSink.Send("0");
        cellSink.Send(null);
        cellSink.Send("1");
        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(expected: [string.Empty, "0", null, "1"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestHoldUpdates()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Cell<int> cell = streamSink.Hold(0);
        List<int> @out = [];
        IListener listener = cell.Updates().Listen(@out.Add);
        streamSink.Send(2);
        streamSink.Send(9);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [2, 9], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestSnapshot()
    {
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(0);
        StreamSink<long> triggerStreamSink = Stream.CreateSink<long>();
        List<string> @out = [];

        IListener listener =
            triggerStreamSink.Snapshot(behavior: behaviorSink, f: static (x, y) => x + " " + y).Listen(@out.Add);

        triggerStreamSink.Send(100L);
        behaviorSink.Send(2);
        triggerStreamSink.Send(200L);
        behaviorSink.Send(9);
        behaviorSink.Send(1);
        triggerStreamSink.Send(300L);
        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(expected: ["100 0", "200 2", "300 1"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestListen()
    {
        CellSink<int> cellSink = Cell.CreateSink(9);
        List<int> @out = [];
        IListener listener = cellSink.Listen(@out.Add);
        cellSink.Send(2);
        cellSink.Send(7);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [9, 2, 7], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestListenOnce()
    {
        CellSink<int> cellSink = Cell.CreateSink(9);
        List<int> @out = [];
        IListener listener = Transaction.Run(() => cellSink.Values().ListenOnce(@out.Add));
        cellSink.Send(2);
        cellSink.Send(7);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [9], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestListenOnceUpdates()
    {
        CellSink<int> cellSink = Cell.CreateSink(9);
        List<int> @out = [];
        IListener listener = Transaction.Run(() => cellSink.Updates().ListenOnce(@out.Add));
        cellSink.Send(2);
        cellSink.Send(7);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestListenOnceAsync()
    {
        CellSink<int> cellSink = Cell.CreateSink(9);
        int result = await Transaction.Run(() => cellSink.Values().ListenOnceAsync());
        cellSink.Send(2);
        cellSink.Send(7);
        await Assert.That(result).IsEqualTo(9);
    }

    [Test]
    public async Task TestUpdates()
    {
        CellSink<int> cellSink = Cell.CreateSink(9);
        List<int> @out = [];
        IListener listener = cellSink.Updates().Listen(@out.Add);
        cellSink.Send(2);
        cellSink.Send(7);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [2, 7], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestValues()
    {
        CellSink<int> cellSink = Cell.CreateSink(9);
        List<int> @out = [];
        IListener listener = Transaction.Run(() => cellSink.Values().Listen(@out.Add));
        cellSink.Send(2);
        cellSink.Send(7);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [9, 2, 7], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestValuesAttachedLate()
    {
        CellSink<int> cellSink = Cell.CreateSink(9);
        List<int> @out = [];

        IListener? secondListener = null;

        IListener listener =
            Transaction.Run(() =>
            {
                cellSink.Send(5);

                return cellSink.Values()
                    // ReSharper disable once AccessToDisposedClosure - l stops before l2, thus this handler does not
                    // run after the disposal of l2.
                    .Listen(_ => secondListener ??= cellSink.Values().Listen(@out.Add));
            });

        cellSink.Send(2);
        cellSink.Send(7);
        listener.Dispose();
        secondListener?.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [5, 2, 7], ordering: CollectionOrdering.Matching);
    }

    private sealed class TestObject
    {
        private readonly StreamSink<int> changeNumber1StreamSink;
        private readonly StreamSink<int> changeNumber2StreamSink;
        private readonly StreamSink<Unit> removeStreamSink;

        public TestObject(int n1, int n2)
        {
            this.removeStreamSink = Stream.CreateSink<Unit>();
            this.RemoveStream = this.removeStreamSink;

            this.changeNumber1StreamSink = Stream.CreateSink<int>();
            this.Number1Cell = this.changeNumber1StreamSink.Hold(n1);
            this.changeNumber2StreamSink = Stream.CreateSink<int>();
            this.Number2Cell = this.changeNumber2StreamSink.Hold(n2);

            this.BothNumbersCell =
                this.Number1Cell.Lift(
                        cell2: this.Number2Cell,
                        f: static (number1, number2) => (Number1: number1, Number2: number2))
                    .Values()
                    .Hold((Number1: 99, Number2: 99));
        }

        public Stream<Unit> RemoveStream { get; }
        public Cell<int> Number1Cell { get; }
        public Cell<int> Number2Cell { get; }
        public Cell<(int Number1, int Number2)> BothNumbersCell { get; }

        public void Remove() => this.removeStreamSink.Send(Unit.Value);

        public void ChangeNumber1(int n) => this.changeNumber1StreamSink.Send(n);

        public void ChangeNumber2(int n) => this.changeNumber2StreamSink.Send(n);
    }

    [Test]
    public async Task TestCellLoopComplex()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        StreamSink<(int Number1, int Number2)> addItemStreamSink = Stream.CreateSink<(int Number1, int Number2)>();

        StreamSink<IReadOnlyList<TestObject>>
            removeItemsStreamSink = Stream.CreateSink<IReadOnlyList<TestObject>>();

        Cell<IReadOnlyList<TestObject>> listCell =
            Cell.Loop<IReadOnlyList<TestObject>>()
                .WithoutCaptures(listCellLoop =>
                    addItemStreamSink.OrElse(streamSink.Map(static v => (Number1: v, Number2: v)))
                        .Map(static o =>
                            (Func<IReadOnlyList<TestObject>, IReadOnlyList<TestObject>>)(c =>
                            [
                                .. c, new TestObject(n1: o.Number1, n2: o.Number2)
                            ]))
                        .Merge(
                            stream2: removeItemsStreamSink.Map(static o =>
                                (Func<IReadOnlyList<TestObject>, IReadOnlyList<TestObject>>)(c => [.. c.Except(o)])),
                            f: static (f, g) => c => g(f(c)))
                        .Snapshot(cell: listCellLoop, f: static (f, c) => f(c))
                        .Hold([]));

        IListener secondListener =
            Transaction.Run(() =>
            {
                return listCell.Values()
                    .Listen(c =>
                        Transaction.Post(() =>
                        {
                            if (c.Count > 0)
                            {
                                // ReSharper disable once UseIndexFromEndExpression - net472 has no System.Index.
                                (int n1, int n2) = c[c.Count - 1].BothNumbersCell.Sample();

                                if (n1 == 9 && n2 == 9)
                                {
                                    addItemStreamSink.Send((Number1: 0, Number2: 0));
                                }
                            }
                        }));
            });

        IListener thirdListener =
            Transaction.Run(() =>
                listCell
                    .Map(static c =>
                        c.Select(static o => o.RemoveStream.MapTo(new[] { o })).Merge(static (x, y) => [.. x, .. y]))
                    .SwitchS()
                    .Listen(o => Transaction.Post(() => removeItemsStreamSink.Send(o))));

        IListener fourthListener =
            Transaction.Run(() =>
                listCell
                    .Map(static c =>
                        // ReSharper disable UseIndexFromEndExpression - net472 has no System.Index.
                        c.Count > 0
                            ? c[c.Count - 1]
                                .Number1Cell.Lift(cell2: c[c.Count - 1].Number2Cell, f: static (x, y) => x == 9 && y == 9)
                                .Updates()
                            : Stream.Never<bool>())
                    // ReSharper restore UseIndexFromEndExpression
                    .SwitchS()
                    .Filter(static v => v)
                    .Listen(_ => Transaction.Post(() => addItemStreamSink.Send((Number1: 0, Number2: 0)))));

        List<IReadOnlyList<(int Number1, int Number2)>>
            @out = [];

        IListener listener =
            listCell.Map(static c =>
                    c.Select(static o =>
                            o.Number1Cell.Lift(
                                cell2: o.Number2Cell,
                                f: static (number1, number2) => (Number1: number1, Number2: number2)))
                        .Lift())
                .SwitchC()
                .Listen(@out.Add);

        addItemStreamSink.Send((Number1: 5, Number2: 2));
        addItemStreamSink.Send((Number1: 9, Number2: 2));
        listCell.Sample()[0].Remove();
        addItemStreamSink.Send((Number1: 2, Number2: 9));
        listCell.Sample()[1].ChangeNumber1(9);
        addItemStreamSink.Send((Number1: 9, Number2: 9));
        streamSink.Send(5);
        streamSink.Send(9);

        Transaction.RunVoid(() =>
        {
            addItemStreamSink.Send((Number1: 5, Number2: 5));
            streamSink.Send(5);
        });

        listCell.Sample()[8].ChangeNumber2(9);
        listCell.Sample()[8].ChangeNumber1(9);
        listener.Dispose();
        secondListener.Dispose();
        thirdListener.Dispose();
        fourthListener.Dispose();

        (int Number1, int Number2)[][] expected =
        [
            [],
            [(Number1: 5, Number2: 2)],
            [(Number1: 5, Number2: 2), (Number1: 9, Number2: 2)],
            [(Number1: 9, Number2: 2)],
            [(Number1: 9, Number2: 2), (Number1: 2, Number2: 9)],
            [(Number1: 9, Number2: 2), (Number1: 9, Number2: 9)],
            [(Number1: 9, Number2: 2), (Number1: 9, Number2: 9), (Number1: 0, Number2: 0)],
            [
                (Number1: 9, Number2: 2),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 9, Number2: 9)
            ],
            [
                (Number1: 9, Number2: 2),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0)
            ],
            [
                (Number1: 9, Number2: 2),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 5, Number2: 5)
            ],
            [
                (Number1: 9, Number2: 2),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 5, Number2: 5),
                (Number1: 9, Number2: 9)
            ],
            [
                (Number1: 9, Number2: 2),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 5, Number2: 5),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0)
            ],
            [
                (Number1: 9, Number2: 2),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 5, Number2: 5),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 5, Number2: 5)
            ],
            [
                (Number1: 9, Number2: 2),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 5, Number2: 5),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 5, Number2: 9)
            ],
            [
                (Number1: 9, Number2: 2),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 5, Number2: 5),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 9, Number2: 9)
            ],
            [
                (Number1: 9, Number2: 2),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 5, Number2: 5),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0),
                (Number1: 9, Number2: 9),
                (Number1: 0, Number2: 0)
            ]
        ];

        await Assert.That(@out.Count).IsEqualTo(expected.Length);

        for (int i = 0; i < 16; i++)
        {
            await Assert.That(@out[i].Count).IsEqualTo(expected[i].Length);

            for (int j = 0; j < expected[i].Length; j++)
            {
                await Assert.That(@out[i][j]).IsEqualTo(expected[i][j]);
            }
        }
    }

    [Test]
    public async Task TestCellLoop()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        Cell<int> cell =
            Cell.Loop<int>()
                .WithoutCaptures(cellLoop => streamSink.Snapshot(cell: cellLoop, f: static (x, y) => x + y).Hold(1));

        List<int> @out = [];
        IListener listener = cell.Listen(@out.Add);
        streamSink.Send(3);
        streamSink.Send(4);
        streamSink.Send(7);
        streamSink.Send(8);
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [1, 4, 8, 15, 23], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestCellLoopThrowsException()
    {
        // This test once asked for types that permit only a safe loop. The block form, Cell.Loop,
        // is that change. The cycle here is in the graph and not in the loop, thus no type catches
        // it, and the block form gives the same exception.

        Exception? actual = null;

        try
        {
            StreamSink<int> streamSink = Stream.CreateSink<int>();

#pragma warning disable SF1002 // The cycle is the subject of this test.
            Cell<int> cell =
                Cell.Loop<int>()
                    .WithoutCaptures(cellLoop =>
                        cellLoop.Updates()
                            .Filter(static v => v % 2 == 0)
                            .Map(static v => v + 1)
                            .Merge(stream2: streamSink, f: static (_, r) => r)
                            .Hold(1));
#pragma warning restore SF1002 // The cycle is the subject of this test.

            List<int> @out = [];
            IListener listener = cell.Listen(@out.Add);
            streamSink.Send(3);
            streamSink.Send(4);
            streamSink.Send(7);
            streamSink.Send(8);
            listener.Dispose();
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
        await Assert.That(actual?.Message).StartsWith("A dependency cycle was detected.");
    }

    // The selector holds the switch's own output through the loop, which a hold allows. The hold
    // breaks the dependency in time and not in the links. SwitchS links its outer behavior to a
    // new node for this; a link to its output node makes this graph a cycle.
    [Test]
    public async Task ASwitchWhoseSelectorHoldsItsOwnOutputBuilds()
    {
        StreamSink<int> evensStreamSink = Stream.CreateSink<int>();
        StreamSink<int> oddsStreamSink = Stream.CreateSink<int>();

        // An even value from the switch selects the odd sink for the next value, and an odd value
        // selects the even sink.
        (Cell<Stream<int>> _, Stream<int> outStream) =
            Transaction.Run(() =>
                Cell.Loop<Stream<int>>()
                    .WithCaptures(loop =>
                    {
                        Stream<int> switchedStream = loop.SwitchS();

                        Cell<Stream<int>> selectorCell =
                            switchedStream.Map(v => v % 2 == 0 ? (Stream<int>)oddsStreamSink : evensStreamSink)
                                .Hold(evensStreamSink);

                        return (selectorCell, switchedStream);
                    }));

        List<int> values = [];
        IListener listener = outStream.Listen(values.Add);
        evensStreamSink.Send(2);
        evensStreamSink.Send(4);
        oddsStreamSink.Send(3);
        evensStreamSink.Send(6);
        listener.Dispose();

        await Assert.That(values).IsEquivalentTo(expected: [2, 3, 6], ordering: CollectionOrdering.Matching);
    }

    // The inner stream is the switch's own output, with no hold between them. That is a cycle in
    // the links. The inner listen links the loop to the output, and the loop links the output to
    // the loop.
    [Test]
    public async Task ASwitchOverItsOwnOutputThrows() =>
#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(static () =>
                Transaction.Run(static () =>
                    Stream.Loop<int>().WithoutCaptures(static loop => Cell.Constant<Stream<int>>(loop).SwitchS())))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

    [Test]
    public async Task TestCellLoopSwitchS()
    {
        StreamSink<TestObject> addStreamSink = Stream.CreateSink<TestObject>();

        Cell<IReadOnlyList<TestObject>> cell =
            Cell.Loop<IReadOnlyList<TestObject>>()
                .WithoutCaptures(cellLoop =>
                    cellLoop
                        .Map(static oo =>
                            oo.Select(static o => o.RemoveStream.MapTo(new[] { o }))
                                .Merge(static (x, y) => [.. x, .. y]))
                        .SwitchS()
                        .Map(static o =>
                            (Func<IReadOnlyList<TestObject>, IReadOnlyList<TestObject>>)(c => [.. c.Except(o)]))
                        .Merge(
                            stream2: addStreamSink.Map(static o =>
                                (Func<IReadOnlyList<TestObject>, IReadOnlyList<TestObject>>)(c => [.. c, o])),
                            f: static (f, g) => c => g(f(c)))
                        .Snapshot(cell: cellLoop, f: static (f, c) => f(c))
                        .Hold([]));

        List<int> @out = [];
        IListener listener = cell.Listen(c => @out.Add(c.Count));
        TestObject t1 = new(n1: 1, n2: 1);
        addStreamSink.Send(t1);
        TestObject t2 = new(n1: 2, n2: 2);
        addStreamSink.Send(t2);
        TestObject t3 = new(n1: 3, n2: 3);
        addStreamSink.Send(t3);
        t2.Remove();
        TestObject t4 = new(n1: 4, n2: 4);

        Transaction.RunVoid(() =>
        {
            addStreamSink.Send(t4);
            t3.Remove();
        });

        TestObject t5 = new(n1: 5, n2: 5);
        addStreamSink.Send(t5);
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [0, 1, 2, 3, 2, 2, 3], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestCellValues()
    {
        CellSink<int> cellSink = Cell.CreateSink(9);
        List<int> @out = [];
        IListener listener = Transaction.Run(() => cellSink.Values().Listen(@out.Add));
        cellSink.Send(2);
        cellSink.Send(7);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [9, 2, 7], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestCellValuesNoTransaction()
    {
        CellSink<int> cellSink = Cell.CreateSink(9);
        List<int> @out = [];
        IListener listener = cellSink.Values().Listen(@out.Add);
        cellSink.Send(2);
        cellSink.Send(7);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [2, 7], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestValueThenMap()
    {
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(9);
        List<int> @out = [];

        IListener listener =
            Transaction.Run(() => Operational.Value(behaviorSink).Map(static x => x + 100).Listen(@out.Add));

        behaviorSink.Send(2);
        behaviorSink.Send(7);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [109, 102, 107], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestCellValuesThenMap()
    {
        CellSink<int> cellSink = Cell.CreateSink(9);
        List<int> @out = [];
        IListener listener = Transaction.Run(() => cellSink.Values().Map(static x => x + 100).Listen(@out.Add));
        cellSink.Send(2);
        cellSink.Send(7);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [109, 102, 107], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestValueThenMerge()
    {
        BehaviorSink<int> firstBehaviorSink = Behavior.CreateSink(9);
        BehaviorSink<int> secondBehaviorSink = Behavior.CreateSink(2);
        List<int> @out = [];

        IListener listener =
            Transaction.Run(() =>
                Operational.Value(firstBehaviorSink)
                    .Merge(stream2: Operational.Value(secondBehaviorSink), f: static (x, y) => x + y)
                    .Listen(@out.Add));

        firstBehaviorSink.Send(1);
        secondBehaviorSink.Send(4);

        Transaction.RunVoid(() =>
        {
            firstBehaviorSink.Send(7);
            secondBehaviorSink.Send(5);
        });

        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [11, 1, 4, 12], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestCellValuesThenMerge()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(9);
        CellSink<int> secondCellSink = Cell.CreateSink(2);
        List<int> @out = [];

        IListener listener =
            Transaction.Run(() =>
                firstCellSink.Values()
                    .Merge(stream2: secondCellSink.Values(), f: static (x, y) => x + y)
                    .Listen(@out.Add));

        firstCellSink.Send(1);
        secondCellSink.Send(4);

        Transaction.RunVoid(() =>
        {
            firstCellSink.Send(7);
            secondCellSink.Send(5);
        });

        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [11, 1, 4, 12], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestValueThenFilter()
    {
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(9);
        List<int> @out = [];

        IListener listener =
            Transaction.Run(() => Operational.Value(behaviorSink).Filter(static x => x % 2 != 0).Listen(@out.Add));

        behaviorSink.Send(2);
        behaviorSink.Send(7);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [9, 7], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestCellValuesThenFilter()
    {
        CellSink<int> cellSink = Cell.CreateSink(9);
        List<int> @out = [];
        IListener listener = Transaction.Run(() => cellSink.Values().Filter(static x => x % 2 != 0).Listen(@out.Add));
        cellSink.Send(2);
        cellSink.Send(7);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [9, 7], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestValueThenOnce()
    {
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(9);
        List<int> @out = [];
        IListener listener = Transaction.Run(() => Operational.Value(behaviorSink).Once().Listen(@out.Add));
        behaviorSink.Send(2);
        behaviorSink.Send(7);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [9], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestCellValuesThenOnce()
    {
        CellSink<int> cellSink = Cell.CreateSink(9);
        List<int> @out = [];
        IListener listener = Transaction.Run(() => cellSink.Values().Once().Listen(@out.Add));
        cellSink.Send(2);
        cellSink.Send(7);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [9], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestValueThenLateListen()
    {
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(9);
        List<int> @out = [];
        Stream<int> valueStream = Operational.Value(behaviorSink);
        behaviorSink.Send(8);
        IListener listener = valueStream.Listen(@out.Add);
        behaviorSink.Send(2);
        behaviorSink.Send(7);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [2, 7], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestCellValuesThenLateListen()
    {
        CellSink<int> cellSink = Cell.CreateSink(9);
        List<int> @out = [];
        Stream<int> valueStream = cellSink.Values();
        cellSink.Send(8);
        IListener listener = valueStream.Listen(@out.Add);
        cellSink.Send(2);
        cellSink.Send(7);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [2, 7], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestMap()
    {
        CellSink<int> cellSink = Cell.CreateSink(6);
        List<string> @out = [];
        IListener listener = cellSink.Map(static x => x.ToString()).Listen(@out.Add);
        cellSink.Send(8);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: ["6", "8"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestMapLateListen()
    {
        CellSink<int> cellSink = Cell.CreateSink(6);
        List<string> @out = [];
        Cell<string> cell = cellSink.Map(static x => x.ToString());
        cellSink.Send(2);
        IListener listener = cell.Listen(@out.Add);
        cellSink.Send(8);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: ["2", "8"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestCalm()
    {
        CellSink<int> cellSink = Cell.CreateSink(2);
        List<int> @out = [];
        IListener listener = Transaction.Run(() => cellSink.Calm().Listen(@out.Add));
        cellSink.Send(2);
        cellSink.Send(2);
        cellSink.Send(4);
        cellSink.Send(2);
        cellSink.Send(4);
        cellSink.Send(4);
        cellSink.Send(2);
        cellSink.Send(2);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [2, 4, 2, 4, 2], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestCalm2()
    {
        CellSink<int> cellSink = Cell.CreateSink(2);
        List<int> @out = [];
        IListener listener = Transaction.Run(() => cellSink.Calm().Listen(@out.Add));
        cellSink.Send(4);
        cellSink.Send(2);
        cellSink.Send(4);
        cellSink.Send(4);
        cellSink.Send(2);
        cellSink.Send(2);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [2, 4, 2, 4, 2], ordering: CollectionOrdering.Matching);
    }

    // The comparer decides which values are equal. Thus, a value that differs only in its case
    // gives no update, and the default equality gives one.
    [Test]
    public async Task TestCalmWithAComparer()
    {
        CellSink<string> textCellSink = Cell.CreateSink("a");
        List<string> @out = [];

        IListener listener =
            Transaction.Run(() => textCellSink.Calm(StringComparer.OrdinalIgnoreCase).Listen(@out.Add));

        textCellSink.Send("A");
        textCellSink.Send("b");
        textCellSink.Send("B");
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: ["a", "b"], ordering: CollectionOrdering.Matching);
    }

    // The function decides which values are equal. Here, two values are equal when their last
    // digits are equal.
    [Test]
    public async Task TestCalmWithAnEqualityFunction()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        List<int> @out = [];

        IListener listener =
            Transaction.Run(() => cellSink.Calm(static (x, y) => x % 10 == y % 10).Listen(@out.Add));

        cellSink.Send(11);
        cellSink.Send(2);
        cellSink.Send(12);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }

    // The coalesce puts the sends of one transaction together into one value.
    [Test]
    public async Task ABehaviorSinkWithACoalescePutsTheSendsOfOneTransactionTogether()
    {
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(initialValue: 0, coalesce: static (x, y) => x + y);
        List<int> @out = [];
        IListener listener = Operational.Updates(behaviorSink).Listen(@out.Add);

        Transaction.RunVoid(() =>
        {
            behaviorSink.Send(2);
            behaviorSink.Send(5);
        });

        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [7], ordering: CollectionOrdering.Matching);
        await Assert.That(behaviorSink.Sample()).IsEqualTo(7);
    }

    [Test]
    public async Task TestApply()
    {
        CellSink<Func<long, string>> functionCellSink = Cell.CreateSink<Func<long, string>>(static x => "1 " + x);
        CellSink<long> argumentCellSink = Cell.CreateSink(5L);
        List<string> @out = [];
        IListener listener = argumentCellSink.Apply(functionCellSink).Listen(@out.Add);
        functionCellSink.Send(static x => "12 " + x);
        argumentCellSink.Send(6L);
        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(expected: ["1 5", "12 5", "12 6"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestLift()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<long> secondCellSink = Cell.CreateSink(5L);
        List<string> @out = [];

        IListener listener =
            firstCellSink.Lift(cell2: secondCellSink, f: static (x, y) => x + " " + y).Listen(@out.Add);

        firstCellSink.Send(12);
        secondCellSink.Send(6L);
        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(expected: ["1 5", "12 5", "12 6"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestLiftGlitch()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        Cell<int> thirdCell = firstCellSink.Map(static x => x * 3);
        Cell<int> fifthCell = firstCellSink.Map(static x => x * 5);
        Cell<string> cell = thirdCell.Lift(cell2: fifthCell, f: static (x, y) => x + " " + y);
        List<string> @out = [];
        IListener listener = cell.Listen(@out.Add);
        firstCellSink.Send(2);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: ["3 5", "6 10"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestLiftFromSimultaneous()
    {
        (CellSink<int> firstCellSink, CellSink<int> secondCellSink) =
            Transaction.Run(static () =>
            {
                CellSink<int> firstLocalCCellSink = Cell.CreateSink(3);
                CellSink<int> secondLocalCCellSink = Cell.CreateSink(5);
                secondLocalCCellSink.Send(7);
                return (firstLocalCCellSink, secondLocalCCellSink);
            });

        List<int> @out = [];
        IListener listener = firstCellSink.Lift(cell2: secondCellSink, f: static (x, y) => x + y).Listen(@out.Add);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestHoldIsDelayed()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Cell<int> cell = streamSink.Hold(0);
        Stream<string> pairStream = streamSink.Snapshot(cell: cell, f: static (a, b) => a + " " + b);
        List<string> @out = [];
        IListener listener = pairStream.Listen(@out.Add);
        streamSink.Send(2);
        streamSink.Send(3);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: ["2 0", "3 2"], ordering: CollectionOrdering.Matching);
    }

    private sealed class Sc(Maybe<char> a, Maybe<char> b, Maybe<Cell<char>> sw)
    {
        public readonly Maybe<char> A = a;
        public readonly Maybe<char> B = b;
        public readonly Maybe<Cell<char>> Sw = sw;
    }

    [Test]
    public async Task TestSwitchC()
    {
        StreamSink<Sc> sscStreamSink = Stream.CreateSink<Sc>();
        // Split each field out of SB so we can update multiple behaviors in a
        // single transaction.
        Cell<char> firstCell = sscStreamSink.Map(static s => s.A).FilterSome().Hold('A');
        Cell<char> secondCell = sscStreamSink.Map(static s => s.B).FilterSome().Hold('a');
        Cell<Cell<char>> cswCell = sscStreamSink.Map(static s => s.Sw).FilterSome().Hold(firstCell);
        Cell<char> outCell = cswCell.SwitchC();
        List<char> @out = [];
        IListener listener = outCell.Listen(@out.Add);
        sscStreamSink.Send(new Sc(a: Maybe.Some('B'), b: Maybe.Some('b'), sw: Maybe.None));
        sscStreamSink.Send(new Sc(a: Maybe.Some('C'), b: Maybe.Some('c'), sw: Maybe.Some(secondCell)));
        sscStreamSink.Send(new Sc(a: Maybe.Some('D'), b: Maybe.Some('d'), sw: Maybe.None));
        sscStreamSink.Send(new Sc(a: Maybe.Some('E'), b: Maybe.Some('e'), sw: Maybe.Some(firstCell)));
        sscStreamSink.Send(new Sc(a: Maybe.Some('F'), b: Maybe.Some('f'), sw: Maybe.None));
        sscStreamSink.Send(new Sc(a: Maybe.None, b: Maybe.None, sw: Maybe.Some(secondCell)));
        sscStreamSink.Send(new Sc(a: Maybe.None, b: Maybe.None, sw: Maybe.Some(firstCell)));
        sscStreamSink.Send(new Sc(a: Maybe.Some('G'), b: Maybe.Some('g'), sw: Maybe.Some(secondCell)));
        sscStreamSink.Send(new Sc(a: Maybe.Some('H'), b: Maybe.Some('h'), sw: Maybe.Some(firstCell)));
        sscStreamSink.Send(new Sc(a: Maybe.Some('I'), b: Maybe.Some('i'), sw: Maybe.Some(firstCell)));
        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(
                expected: ['A', 'B', 'c', 'd', 'E', 'F', 'f', 'F', 'g', 'H', 'I'],
                ordering: CollectionOrdering.Matching);
    }

    // Each case builds a switch and listens to its updates in one transaction, and sends nothing.
    // The updates of a cell do not fire for its initial value, thus the updates of a switch must
    // not fire either. Before, the first selection sent the value of the selected cell, and each
    // case gave [1].
    [Test]
    public async Task TheUpdatesOfASwitchDoNotFireInTheTransactionThatBuildsIt()
    {
        CellSink<int> innerCellSink = Cell.CreateSink(1);
        BehaviorSink<int> innerBehaviorSink = Behavior.CreateSink(1);

        await Assert.That(
                UpdatesInTheTransactionThatBuilds(() => Cell.Constant<Cell<int>>(innerCellSink).SwitchC().Updates()))
            .IsEmpty();

        await Assert.That(
                UpdatesInTheTransactionThatBuilds(() => Cell.CreateSink<Cell<int>>(innerCellSink).SwitchC().Updates()))
            .IsEmpty();

        await Assert.That(
                UpdatesInTheTransactionThatBuilds(() =>
                    Behavior.Constant<Cell<int>>(innerCellSink).SwitchC().Updates()))
            .IsEmpty();

        await Assert.That(
                UpdatesInTheTransactionThatBuilds(() =>
                    Operational.Updates(Cell.Constant<Behavior<int>>(innerBehaviorSink).SwitchB())))
            .IsEmpty();

        await Assert.That(
                UpdatesInTheTransactionThatBuilds(() =>
                    Operational.Updates(Behavior.Constant<Behavior<int>>(innerBehaviorSink).SwitchB())))
            .IsEmpty();

        // The case that the switch must match.
        await Assert.That(UpdatesInTheTransactionThatBuilds(() => innerCellSink.Map(static x => x + 1).Updates()))
            .IsEmpty();
    }

    // The values of a switch give its initial value one time, in the transaction that builds it,
    // as the values of each other cell do.
    [Test]
    public async Task TheValuesOfASwitchGiveItsInitialValueOneTime()
    {
        CellSink<int> innerCellSink = Cell.CreateSink(1);
        BehaviorSink<int> innerBehaviorSink = Behavior.CreateSink(1);

        await Assert.That(
                UpdatesInTheTransactionThatBuilds(() => Cell.Constant<Cell<int>>(innerCellSink).SwitchC().Values()))
            .IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);

        await Assert.That(
                UpdatesInTheTransactionThatBuilds(() =>
                    Operational.Value(Cell.Constant<Behavior<int>>(innerBehaviorSink).SwitchB())))
            .IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    // An update in the transaction that builds a switch is an update of the switch, of the
    // selected cell or of the outer cell, and the updates of the switch give it.
    [Test]
    public async Task AnUpdateInTheTransactionThatBuildsASwitchFires()
    {
        CellSink<int> innerCellSink = Cell.CreateSink(1);
        CellSink<int> otherCellSink = Cell.CreateSink(7);
        CellSink<Cell<int>> outerCellSink = Cell.CreateSink<Cell<int>>(innerCellSink);

        List<int> fromTheInner = [];

        using IListener innerListener =
            Transaction.Run(() =>
            {
                IListener listener =
                    Cell.Constant<Cell<int>>(innerCellSink).SwitchC().Updates().Listen(fromTheInner.Add);

                innerCellSink.Send(5);

                return listener;
            });

        await Assert.That(fromTheInner).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);

        List<int> fromTheOuter = [];

        using IListener outerListener =
            Transaction.Run(() =>
            {
                IListener listener = outerCellSink.SwitchC().Updates().Listen(fromTheOuter.Add);
                outerCellSink.Send(otherCellSink);

                return listener;
            });

        await Assert.That(fromTheOuter).IsEquivalentTo(expected: [7], ordering: CollectionOrdering.Matching);
    }

    // Builds the stream and listens to it in one transaction, and sends nothing.
    private static List<int> UpdatesInTheTransactionThatBuilds(Func<Stream<int>> build)
    {
        List<int> seen = [];

        using IListener listener = Transaction.Run(() => build().Listen(seen.Add));

        return seen;
    }

    private sealed class Sc2(int initialValue)
    {
        public readonly CellSink<int> C = Cell.CreateSink(initialValue);
    }

    [Test]
    public async Task TestSwitchCSimultaneous()
    {
        Sc2 sc1 = new(0);
        CellSink<Sc2> cscCellSink = Cell.CreateSink(sc1);
        Cell<int> outCell = cscCellSink.Map(static b => b.C.AsCell()).SwitchC();
        List<int> @out = [];
        IListener listener = outCell.Listen(@out.Add);
        Sc2 sc2 = new(3);
        Sc2 sc3 = new(4);
        Sc2 sc4 = new(7);
        sc1.C.Send(1);
        sc1.C.Send(2);
        cscCellSink.Send(sc2);
        sc1.C.Send(3);
        sc2.C.Send(4);
        sc3.C.Send(5);
        cscCellSink.Send(sc3);
        sc3.C.Send(6);
        sc3.C.Send(7);

        Transaction.RunVoid(() =>
        {
            sc3.C.Send(2);
            cscCellSink.Send(sc4);
            sc4.C.Send(8);
        });

        sc4.C.Send(9);
        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(expected: [0, 1, 2, 3, 4, 5, 6, 7, 8, 9], ordering: CollectionOrdering.Matching);
    }

    // The inner cell has a higher rank than the output of the switch. The switch then increases the
    // rank of its own node while it runs. The function of a Map on the switch must run one time.
    [Test]
    public async Task TestSwitchCToACellOfHigherRankRunsAMapOfItOnce()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        Cell<int> deepCell = Cell.CreateSink(100);

        for (int i = 0; i < 10; i++)
        {
            deepCell = deepCell.Map(static x => x + 1);
        }

        CellSink<Cell<int>> selectorCellSink = Cell.CreateSink<Cell<int>>(cellSink);
        List<int> calls = [];

        Cell<int> mappedCell =
            selectorCellSink.SwitchC()
                .Map(x =>
                {
                    calls.Add(x);
                    return x;
                });

        IListener listener = mappedCell.Listen(static _ => { });
        calls.Clear();
        selectorCellSink.Send(deepCell);
        listener.Dispose();

        await Assert.That(calls).IsEquivalentTo(expected: [110], ordering: CollectionOrdering.Matching);
    }

    private sealed class Ss(char a, char b, Maybe<Stream<char>> sw)
    {
        public readonly char A = a;
        public readonly char B = b;
        public readonly Maybe<Stream<char>> Sw = sw;
    }

    // A switch stops the listener on the stream it leaves. The switch keeps one mutable listener
    // and points it at the new stream, and that set is what stops the old one.
    [Test]
    public async Task AStreamSwitchedAwayFromDoesNotReachTheOutput()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> selectedCellSink = Cell.CreateSink(firstStreamSink.AsStream());
        List<int> @out = [];
        IListener listener = selectedCellSink.SwitchS().Listen(@out.Add);

        firstStreamSink.Send(1);
        selectedCellSink.Send(secondStreamSink);
        firstStreamSink.Send(2);
        secondStreamSink.Send(3);
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [1, 3], ordering: CollectionOrdering.Matching);
    }

    // The same for a cell. SwitchC goes through SwitchB, whose commit points the mutable listener
    // at the new behavior.
    [Test]
    public async Task ACellSwitchedAwayFromDoesNotReachTheOutput()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);
        CellSink<Cell<int>> selectedCellSink = Cell.CreateSink(firstCellSink.AsCell());
        List<int> @out = [];
        IListener listener = selectedCellSink.SwitchC().Listen(@out.Add);

        selectedCellSink.Send(secondCellSink);
        firstCellSink.Send(2);
        secondCellSink.Send(11);
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [1, 10, 11], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestSwitchS()
    {
        StreamSink<Ss> sssStreamSink = Stream.CreateSink<Ss>();
        // Split each field out of SB so we can update multiple behaviors in a
        // single transaction.
        Stream<char> firstStream = sssStreamSink.Map(static s => s.A);
        Stream<char> secondStream = sssStreamSink.Map(static s => s.B);
        Cell<Stream<char>> cswCell = sssStreamSink.Map(static s => s.Sw).FilterSome().Hold(firstStream);
        Stream<char> outStream = cswCell.SwitchS();
        List<char> @out = [];
        IListener listener = outStream.Listen(@out.Add);
        sssStreamSink.Send(new Ss(a: 'A', b: 'a', sw: Maybe.None));
        sssStreamSink.Send(new Ss(a: 'B', b: 'b', sw: Maybe.None));
        sssStreamSink.Send(new Ss(a: 'C', b: 'c', sw: Maybe.Some(secondStream)));
        sssStreamSink.Send(new Ss(a: 'D', b: 'd', sw: Maybe.None));
        sssStreamSink.Send(new Ss(a: 'E', b: 'e', sw: Maybe.Some(firstStream)));
        sssStreamSink.Send(new Ss(a: 'F', b: 'f', sw: Maybe.None));
        sssStreamSink.Send(new Ss(a: 'G', b: 'g', sw: Maybe.Some(secondStream)));
        sssStreamSink.Send(new Ss(a: 'H', b: 'h', sw: Maybe.Some(firstStream)));
        sssStreamSink.Send(new Ss(a: 'I', b: 'i', sw: Maybe.Some(firstStream)));
        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(
                expected: ['A', 'B', 'C', 'd', 'e', 'F', 'G', 'h', 'I'],
                ordering: CollectionOrdering.Matching);
    }

    private sealed class Ss2
    {
        public readonly StreamSink<int> S = Stream.CreateSink<int>();
    }

    [Test]
    public async Task TestSwitchSSimultaneous()
    {
        Ss2 ss1 = new();
        BehaviorSink<Ss2> bssBehaviorSink = Behavior.CreateSink(ss1);
        Stream<int> outStream = bssBehaviorSink.Map(static b => b.S.AsStream()).SwitchS();
        List<int> @out = [];
        IListener listener = outStream.Listen(@out.Add);
        Ss2 ss2 = new();
        Ss2 ss3 = new();
        Ss2 ss4 = new();
        ss1.S.Send(0);
        ss1.S.Send(1);
        ss1.S.Send(2);
        bssBehaviorSink.Send(ss2);
        ss1.S.Send(7);
        ss2.S.Send(3);
        ss2.S.Send(4);
        ss3.S.Send(2);
        bssBehaviorSink.Send(ss3);
        ss3.S.Send(5);
        ss3.S.Send(6);
        ss3.S.Send(7);

        Transaction.RunVoid(() =>
        {
            ss3.S.Send(8);
            bssBehaviorSink.Send(ss4);
            ss4.S.Send(2);
        });

        ss4.S.Send(9);
        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(expected: [0, 1, 2, 3, 4, 5, 6, 7, 8, 9], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestLiftList()
    {
        IReadOnlyList<CellSink<int>> cellSinks =
        [
            .. Enumerable.Range(start: 0, count: 50).Select(static _ => Cell.CreateSink(1))
        ];

        Cell<int> sumCell = cellSinks.Lift().Map(static v => v.Sum());
        List<int> @out = [];
        IListener listener = sumCell.Listen(@out.Add);
        cellSinks[4].Send(5);
        cellSinks[5].Send(5);

        Transaction.RunVoid(() =>
        {
            cellSinks[9].Send(5);
            cellSinks[17].Send(5);
            cellSinks[41].Send(5);
            cellSinks[48].Send(5);
        });

        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [50, 54, 58, 74], ordering: CollectionOrdering.Matching);
    }

    // Lift builds one pulse stream that each input feeds, coalesced thus a transaction gives one
    // firing. That only gives the correct answer when the node holds the new value of each input
    // before the recombine runs. Thus, an update of some inputs at the same time has to give one
    // output and no more. That output carries each new value, and none of the previous ones.
    [Test]
    public async Task TestLiftSimultaneousUpdatesFireOnceWithAllNewValues()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);
        CellSink<int> thirdCellSink = Cell.CreateSink(100);

        Cell<string> liftedCell =
            firstCellSink.Lift(
                cell2: secondCellSink,
                cell3: thirdCellSink,
                f: static (x, y, z) => x + "/" + y + "/" + z);

        List<string> @out = [];
        IListener listener = liftedCell.Listen(@out.Add);

        // All three at the same time: one firing, all new.
        Transaction.RunVoid(() =>
        {
            firstCellSink.Send(2);
            secondCellSink.Send(20);
            thirdCellSink.Send(200);
        });

        // A subset: one firing, mixing new values with the untouched one.
        Transaction.RunVoid(() =>
        {
            firstCellSink.Send(3);
            thirdCellSink.Send(300);
        });

        // A single input on its own.
        secondCellSink.Send(30);

        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(
                expected: ["1/10/100", "2/20/200", "3/20/300", "3/30/300"],
                ordering: CollectionOrdering.Matching);
    }

    // Inputs that update one at a time across different transactions. Each firing has to pair
    // the input that changed with the settled values of the ones that did not.
    [Test]
    public async Task TestLiftInterleavedSingleInputUpdates()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);

        Cell<string> liftedCell = firstCellSink.Lift(cell2: secondCellSink, f: static (x, y) => x + "/" + y);

        List<string> @out = [];
        IListener listener = liftedCell.Listen(@out.Add);

        firstCellSink.Send(2);
        secondCellSink.Send(20);
        firstCellSink.Send(3);
        secondCellSink.Send(30);

        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(expected: ["1/10", "2/10", "2/20", "3/20", "3/30"], ordering: CollectionOrdering.Matching);
    }

    // Lift links each one of the input behaviors to one output node. Thus, an update of all of
    // them in one transaction leaves that node with one queued entry for each cell. This walks
    // that fan-in to a sufficient width, and drains it at a sufficient set of occupancies. That
    // catches a queue entry that removes itself from the incorrect slot as it goes out.
    [Test]
    public async Task TestLiftListWideFanIn()
    {
        const int count = 200;

        IReadOnlyList<CellSink<int>> cellSinks =
        [
            .. Enumerable.Range(start: 0, count: count).Select(static _ => Cell.CreateSink(0))
        ];

        Cell<int> sumCell = cellSinks.Lift().Map(static v => v.Sum());
        List<int> @out = [];
        IListener listener = sumCell.Listen(@out.Add);

        // Each cell at the same time.
        Transaction.RunVoid(() =>
        {
            foreach (CellSink<int> cellSink in cellSinks)
            {
                cellSink.Send(1);
            }
        });

        // Each other cell, so the entries drain from a partially populated node.
        Transaction.RunVoid(() =>
        {
            for (int i = 0; i < count; i += 2)
            {
                cellSinks[i].Send(3);
            }
        });

        // A single cell, back down to one entry.
        cellSinks[count - 1].Send(5);

        listener.Dispose();

        // ReSharper disable once InlineTemporaryVariable - Done for test readability.
        const int afterAll = count;
        const int afterEvens = count / 2 * 3 + count / 2;

        await Assert.That(@out)
            .IsEquivalentTo(expected: [0, afterAll, afterEvens, afterEvens + 4], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestLiftLoopList()
    {
        (Cell<int> cell, IReadOnlyList<CellSink<int>> s) =
            Transaction.Run(static () =>
            {
                IReadOnlyList<CellSink<int>> cellSinks =
                [
                    .. Enumerable.Range(start: 0, count: 50).Select(static _ => Cell.CreateSink(1))
                ];

                return (SumOfLoops(sinks: cellSinks, loops: []), cellSinks);
            });

        List<int> @out = [];
        IListener listener = cell.Listen(@out.Add);
        s[4].Send(5);
        s[5].Send(5);

        Transaction.RunVoid(() =>
        {
            s[9].Send(5);
            s[17].Send(5);
            s[41].Send(5);
            s[48].Send(5);
        });

        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [50, 54, 58, 74], ordering: CollectionOrdering.Matching);
    }

    // Each call opens one loop and closes it on the sink with the same index. The lift and the sum
    // go in the innermost call, where all of the loops are open. A count of loops that is known only
    // at run time can thus use the block form. The analyzer stops at a call of this method in its
    // own code. AsCell() tells it that the deeper calls do not read the loop before it closes.
    private static Cell<int> SumOfLoops(IReadOnlyList<CellSink<int>> sinks, IReadOnlyList<Cell<int>> loops) =>
        loops.Count == sinks.Count
            ? loops.Lift().Map(static v => v.Sum())
            : Cell.Loop<int>()
                .WithCaptures(loop =>
                    (Cell: sinks[loops.Count], Captures: SumOfLoops(sinks: sinks, loops: [.. loops, loop.AsCell()])))
                .Captures;

    [Test]
    public async Task TestLiftListLarge()
    {
        IReadOnlyList<CellSink<int>> cellSinks =
        [
            .. Enumerable.Range(start: 0, count: 500).Select(static _ => Cell.CreateSink(1))
        ];

        Cell<int> sumCell = cellSinks.Lift().Map(static v => v.Sum());
        List<int> @out = [];
        IListener listener = sumCell.Listen(@out.Add);
        cellSinks[4].Send(5);
        cellSinks[5].Send(5);

        Transaction.RunVoid(() =>
        {
            cellSinks[9].Send(5);
            cellSinks[17].Send(5);
            cellSinks[41].Send(5);
            cellSinks[48].Send(5);
        });

        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [500, 504, 508, 524], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestLiftListLargeManyUpdates()
    {
        IReadOnlyList<CellSink<int>> cellSinks =
        [
            .. Enumerable.Range(start: 0, count: 500).Select(static _ => Cell.CreateSink(1))
        ];

        Cell<int> sumCell = cellSinks.Lift().Map(static v => v.Sum());
        List<int> @out = [];
        IListener listener = sumCell.Listen(@out.Add);

        for (int i = 0; i < 100; i++)
        {
            int n = i;
            cellSinks[n * 5].Send(5);
            cellSinks[n * 5 + 1].Send(5);

            Transaction.RunVoid(() =>
            {
                cellSinks[n * 5 + 2].Send(5);
                cellSinks[n * 5 + 3].Send(5);
                cellSinks[n * 5 + 4].Send(5);
            });
        }

        listener.Dispose();

        IReadOnlyList<int> expected =
        [
            500,
            .. Enumerable.Range(start: 0, count: 100)
                .SelectMany(static n => new[] { 500 + 20 * n + 4, 500 + 20 * n + 8, 500 + 20 * n + 20 })
        ];

        await Assert.That(@out).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestLiftListChangesWhileListening()
    {
        IReadOnlyList<CellSink<int>> cellSinks =
        [
            .. Enumerable.Range(start: 0, count: 50).Select(static _ => Cell.CreateSink(1))
        ];

        Cell<int> sumCell = cellSinks.Lift().Map(static v => v.Sum());
        List<int> @out = [];

        IListener listener =
            Transaction.Run(() =>
            {
                cellSinks[4].Send(5);
                IListener lLocalListener = sumCell.Listen(@out.Add);
                cellSinks[5].Send(5);
                return lLocalListener;
            });

        cellSinks[9].Send(5);

        Transaction.RunVoid(() =>
        {
            cellSinks[17].Send(5);
            cellSinks[41].Send(5);
            cellSinks[48].Send(5);
        });

        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [58, 62, 74], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task SwitchCOnCellLoop()
    {
        (Cell<int> cell, CellSink<int> firstCellSink, CellSink<int> secondCellSink, CellSink<Cell<int>> cellSink) =
            Cell.Loop<Cell<int>>()
                .WithCaptures(static loop =>
                {
                    CellSink<int> c1LocalCellSink = Cell.CreateSink(1);
                    CellSink<int> c2LocalCellSink = Cell.CreateSink(11);
                    Cell<int> cLocalCell = loop.SwitchC();
                    CellSink<Cell<int>> sLocalCellSink = Cell.CreateSink(c1LocalCellSink.AsCell());

                    return (Cell: sLocalCellSink.AsCell(),
                        Captures: (cLocalCell, c1LocalCellSink, c2LocalCellSink, sLocalCellSink));
                })
                .Captures;

        List<int> output = [];
        IListener listener = cell.Listen(output.Add);

        firstCellSink.Send(2);
        secondCellSink.Send(12);

        Transaction.RunVoid(() =>
        {
            firstCellSink.Send(3);
            secondCellSink.Send(13);
            cellSink.Send(secondCellSink);
        });

        firstCellSink.Send(4);
        secondCellSink.Send(14);

        listener.Dispose();

        await Assert.That(output).IsEquivalentTo(expected: [1, 2, 13, 14], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task SwitchSOnBehaviorLoop()
    {
        (Stream<int> stream, StreamSink<int> firstStreamSink, StreamSink<int> secondStreamSink,
                BehaviorSink<Stream<int>> behaviorSink) =
            Behavior.Loop<Stream<int>>()
                .WithCaptures(static loop =>
                {
                    StreamSink<int> b1LocalStreamSink = Stream.CreateSink<int>();
                    StreamSink<int> b2LocalStreamSink = Stream.CreateSink<int>();
                    Stream<int> bLocalStream = loop.SwitchS();
                    BehaviorSink<Stream<int>> sLocalBehaviorSink = Behavior.CreateSink(b1LocalStreamSink.AsStream());

                    return (Behavior: sLocalBehaviorSink.AsBehavior(),
                        Captures: (bLocalStream, b1LocalStreamSink, b2LocalStreamSink, sLocalBehaviorSink));
                })
                .Captures;

        List<int> output = [];
        IListener listener = stream.Listen(output.Add);

        firstStreamSink.Send(2);
        secondStreamSink.Send(12);

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(3);
            secondStreamSink.Send(13);
            behaviorSink.Send(secondStreamSink);
        });

        firstStreamSink.Send(4);
        secondStreamSink.Send(14);

        listener.Dispose();

        await Assert.That(output).IsEquivalentTo(expected: [2, 3, 14], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task SwitchCCatchFirst()
    {
        List<int> output = [];

        (CellSink<int> firstCellSink, CellSink<int> secondCellSink, CellSink<Cell<int>> cellSink, IListener listener) =
            Transaction.Run(() =>
            {
                CellSink<int> c1LocalCellSink = Cell.CreateSink(1);
                CellSink<int> c2LocalCellSink = Cell.CreateSink(11);
                CellSink<Cell<int>> sLocalCellSink = Cell.CreateSink(c1LocalCellSink.AsCell());
                Cell<int> cLocalCell = sLocalCellSink.SwitchC();

                c1LocalCellSink.Send(2);
                c2LocalCellSink.Send(12);
                sLocalCellSink.Send(c2LocalCellSink);

                IListener lLocalListener = cLocalCell.Listen(output.Add);

                return (c1LocalCellSink, c2LocalCellSink, sLocalCellSink, lLocalListener);
            });

        firstCellSink.Send(3);
        secondCellSink.Send(13);

        Transaction.RunVoid(() =>
        {
            firstCellSink.Send(4);
            secondCellSink.Send(14);
            cellSink.Send(firstCellSink);
        });

        firstCellSink.Send(5);
        secondCellSink.Send(15);

        listener.Dispose();

        await Assert.That(output).IsEquivalentTo(expected: [12, 13, 4, 5], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task SwitchSCatchFirst()
    {
        List<int> output = [];

        (StreamSink<int> firstStreamSink, StreamSink<int> secondStreamSink, BehaviorSink<Stream<int>> behaviorSink,
                IListener listener) =
            Transaction.Run(() =>
            {
                StreamSink<int> c1LocalStreamSink = Stream.CreateSink<int>();
                StreamSink<int> c2LocalStreamSink = Stream.CreateSink<int>();
                BehaviorSink<Stream<int>> sLocalBehaviorSink = Behavior.CreateSink(c1LocalStreamSink.AsStream());
                Stream<int> cLocalStream = sLocalBehaviorSink.SwitchS();

                c1LocalStreamSink.Send(2);
                c2LocalStreamSink.Send(12);
                sLocalBehaviorSink.Send(c2LocalStreamSink);

                IListener lLocalListener = cLocalStream.Listen(output.Add);

                return (c1LocalStreamSink, c2LocalStreamSink, sLocalBehaviorSink, lLocalListener);
            });

        firstStreamSink.Send(3);
        secondStreamSink.Send(13);

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(4);
            secondStreamSink.Send(14);
            behaviorSink.Send(firstStreamSink);
        });

        firstStreamSink.Send(5);
        secondStreamSink.Send(15);

        listener.Dispose();

        await Assert.That(output).IsEquivalentTo(expected: [2, 13, 14, 5], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task SwitchSCatchFirstBefore()
    {
        List<int> output = [];

        (StreamSink<int> firstStreamSink, StreamSink<int> secondStreamSink, BehaviorSink<Stream<int>> behaviorSink,
                IListener listener) =
            Transaction.Run(() =>
            {
                StreamSink<int> c1LocalStreamSink = Stream.CreateSink<int>();
                StreamSink<int> c2LocalStreamSink = Stream.CreateSink<int>();
                BehaviorSink<Stream<int>> sLocalBehaviorSink = Behavior.CreateSink(c1LocalStreamSink.AsStream());

                c1LocalStreamSink.Send(2);
                c2LocalStreamSink.Send(12);
                sLocalBehaviorSink.Send(c2LocalStreamSink);

                Stream<int> cLocalStream = sLocalBehaviorSink.SwitchS();

                IListener lLocalListener = cLocalStream.Listen(output.Add);

                return (c1LocalStreamSink, c2LocalStreamSink, sLocalBehaviorSink, lLocalListener);
            });

        firstStreamSink.Send(3);
        secondStreamSink.Send(13);

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(4);
            secondStreamSink.Send(14);
            behaviorSink.Send(firstStreamSink);
        });

        firstStreamSink.Send(5);
        secondStreamSink.Send(15);

        listener.Dispose();

        await Assert.That(output).IsEquivalentTo(expected: [2, 13, 14, 5], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestLiftInSwitchC()
    {
        IReadOnlyList<Test> list1 = [new(0), new(1), new(2), new(3), new(4)];
        IReadOnlyList<Test> list2 = [new(5), new(6), new(7), new(8), new(9)];

        BehaviorSink<IReadOnlyList<Test>> behaviorSink = Behavior.CreateSink(list1);

        Behavior<IReadOnlyList<int>> behavior =
            behaviorSink.Map(static oo => oo.Select(static o => o.Value).Lift()).SwitchB();

        List<IReadOnlyList<int>> streamOutput = [];
        IListener listener = Operational.Updates(behavior).Listen(streamOutput.Add);

        List<IReadOnlyList<int>> behaviorOutput = [];
        IListener secondListener = Transaction.Run(() => Operational.Value(behavior).Listen(behaviorOutput.Add));

        list1[2].Value.Send(12);
        list2[1].Value.Send(16);
        list1[4].Value.Send(14);

        Transaction.RunVoid(() =>
        {
            list2[2].Value.Send(17);
            list1[0].Value.Send(10);
            behaviorSink.Send(list2);
        });

        list1[3].Value.Send(13);
        list2[3].Value.Send(18);

        secondListener.Dispose();
        listener.Dispose();

        await Assert.That(streamOutput.Count).IsEqualTo(4);
        await Assert.That(behaviorOutput.Count).IsEqualTo(5);

        await Assert.That(behaviorOutput[0])
            .IsEquivalentTo(expected: [0, 1, 2, 3, 4], ordering: CollectionOrdering.Matching);

        await Assert.That(streamOutput[0])
            .IsEquivalentTo(expected: [0, 1, 12, 3, 4], ordering: CollectionOrdering.Matching);

        await Assert.That(behaviorOutput[1])
            .IsEquivalentTo(expected: [0, 1, 12, 3, 4], ordering: CollectionOrdering.Matching);

        await Assert.That(streamOutput[1])
            .IsEquivalentTo(expected: [0, 1, 12, 3, 14], ordering: CollectionOrdering.Matching);

        await Assert.That(behaviorOutput[2])
            .IsEquivalentTo(expected: [0, 1, 12, 3, 14], ordering: CollectionOrdering.Matching);

        await Assert.That(streamOutput[2])
            .IsEquivalentTo(expected: [5, 16, 17, 8, 9], ordering: CollectionOrdering.Matching);

        await Assert.That(behaviorOutput[3])
            .IsEquivalentTo(expected: [5, 16, 17, 8, 9], ordering: CollectionOrdering.Matching);

        await Assert.That(streamOutput[3])
            .IsEquivalentTo(expected: [5, 16, 17, 18, 9], ordering: CollectionOrdering.Matching);

        await Assert.That(behaviorOutput[4])
            .IsEquivalentTo(expected: [5, 16, 17, 18, 9], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestMapWithSwitchC()
    {
        IReadOnlyList<Test> list1 = [new(0), new(1), new(2), new(3), new(4)];
        IReadOnlyList<Test> list2 = [new(5), new(6), new(7), new(8), new(9)];

        BehaviorSink<IReadOnlyList<Test>> behaviorSink = Behavior.CreateSink(list1);

        Behavior<IReadOnlyList<int>> behavior =
            behaviorSink.Map(static oo => oo.Select(static o => o.Value).Lift())
                .Map(static behaviorLambdaParameter => behaviorLambdaParameter)
                .SwitchB();

        List<IReadOnlyList<int>> streamOutput = [];
        IListener listener = Operational.Updates(behavior).Listen(streamOutput.Add);

        List<IReadOnlyList<int>> behaviorOutput = [];
        IListener secondListener = Transaction.Run(() => Operational.Value(behavior).Listen(behaviorOutput.Add));

        list1[2].Value.Send(12);
        list2[1].Value.Send(16);
        list1[4].Value.Send(14);

        Transaction.RunVoid(() =>
        {
            list2[2].Value.Send(17);
            list1[0].Value.Send(10);
            behaviorSink.Send(list2);
        });

        list1[3].Value.Send(13);
        list2[3].Value.Send(18);

        secondListener.Dispose();
        listener.Dispose();

        await Assert.That(streamOutput.Count).IsEqualTo(4);
        await Assert.That(behaviorOutput.Count).IsEqualTo(5);

        await Assert.That(behaviorOutput[0])
            .IsEquivalentTo(expected: [0, 1, 2, 3, 4], ordering: CollectionOrdering.Matching);

        await Assert.That(streamOutput[0])
            .IsEquivalentTo(expected: [0, 1, 12, 3, 4], ordering: CollectionOrdering.Matching);

        await Assert.That(behaviorOutput[1])
            .IsEquivalentTo(expected: [0, 1, 12, 3, 4], ordering: CollectionOrdering.Matching);

        await Assert.That(streamOutput[1])
            .IsEquivalentTo(expected: [0, 1, 12, 3, 14], ordering: CollectionOrdering.Matching);

        await Assert.That(behaviorOutput[2])
            .IsEquivalentTo(expected: [0, 1, 12, 3, 14], ordering: CollectionOrdering.Matching);

        await Assert.That(streamOutput[2])
            .IsEquivalentTo(expected: [5, 16, 17, 8, 9], ordering: CollectionOrdering.Matching);

        await Assert.That(behaviorOutput[3])
            .IsEquivalentTo(expected: [5, 16, 17, 8, 9], ordering: CollectionOrdering.Matching);

        await Assert.That(streamOutput[3])
            .IsEquivalentTo(expected: [5, 16, 17, 18, 9], ordering: CollectionOrdering.Matching);

        await Assert.That(behaviorOutput[4])
            .IsEquivalentTo(expected: [5, 16, 17, 18, 9], ordering: CollectionOrdering.Matching);
    }

    private sealed class Test(int initialValue)
    {
        public BehaviorSink<int> Value { get; } = Behavior.CreateSink(initialValue);
    }
}
