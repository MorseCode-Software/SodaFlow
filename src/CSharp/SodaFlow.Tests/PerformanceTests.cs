using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class PerformanceTests
{
    [Test]
    public async Task TestMerge()
    {
        StreamSink<Unit> streamSink = Stream.CreateSink<Unit>();

        TestObject[] obj =
            Stream.Loop<bool>()
                .WithCaptures(loop =>
                {
                    StreamSink<int> firstCellStreamSink = Stream.CreateSink<int>(static (_, last) => last);
                    StreamSink<int> secondCellStreamSink = Stream.CreateSink<int>(static (_, last) => last);

                    TestObject[] l =
                    [
                        .. Enumerable.Range(start: 0, count: 5000)
                            .Select(_ =>
                                new TestObject(
                                    stream: loop,
                                    firstStream: firstCellStreamSink,
                                    secondStream: secondCellStreamSink))
                    ];

                    Stream<bool> allZeroStream =
                        streamSink.Snapshot(l.Select(static o => o.Cell).Lift())
                            .Map(static o => o.All(static v => v == 0));

                    return (Stream: allZeroStream, Captures: l);
                })
                .Captures;

        int[] values = [.. obj.Select(static v => v.CurrentValue)];

        await Assert.That(values)
            .IsEquivalentTo(
                expected: Enumerable.Range(start: 1, count: 5000).Select(static _ => 0),
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestRunConstruct()
    {
        CellSink<IReadOnlyList<TestObject2>> objectsCellSink =
            Transaction.Run(static () =>
            {
                IReadOnlyList<TestObject2> o2 =
                [
                    .. Enumerable.Range(start: 0, count: 10000)
                        .Select(static n =>
                            new TestObject2(
                                initialIsSelected: n < 1500,
                                selectAllStream: Stream.Never<bool>()))
                ];

                CellSink<IReadOnlyList<TestObject2>> objectsLocalCellSink = Cell.CreateSink(o2);

                return objectsLocalCellSink;
            });

        Transaction.Run(() =>
        {
            objectsCellSink.Send(
            [
                .. Enumerable.Range(start: 0, count: 20000)
                    .Select(static n =>
                        new TestObject2(initialIsSelected: n < 500, selectAllStream: Stream.Never<bool>()))
            ]);

            return Unit.Value;
        });

        IReadOnlyList<TestObject2> sent = objectsCellSink.Sample();

        await Assert.That(sent.Count).IsEqualTo(20000);
        await Assert.That(sent.Count(static o => o.IsSelected.Sample())).IsEqualTo(500);
    }

    [Test]
    public async Task TestRunConstruct2()
    {
        (var objectsAndIsSelectedCell, Stream<bool> selectAllStream,
                CellSink<IReadOnlyList<TestObject2>> objectsCellSink) =
            Cell.Loop<bool?>()
                .WithCaptures(static allSelectedCellLoop =>
                {
                    StreamSink<Unit> toggleAllSelectedStreamLocalStreamSink = Stream.CreateSink<Unit>();

                    Stream<bool> selectAllStreamLocalStream =
                        toggleAllSelectedStreamLocalStreamSink.Snapshot(allSelectedCellLoop).Map(static a => a != true);

                    IReadOnlyList<TestObject2> o2 =
                    [
                        .. Enumerable.Range(start: 0, count: 10000)
                            .Select(n =>
                                new TestObject2(
                                    initialIsSelected: n < 1500,
                                    selectAllStream: selectAllStreamLocalStream))
                    ];

                    CellSink<IReadOnlyList<TestObject2>> objectsLocalCellSink = Cell.CreateSink(o2);

                    var objectsAndIsSelectedLocalCell =
                        objectsLocalCellSink
                            .Map(static oo =>
                                oo.Select(static o => o.IsSelected.Map(s => new { Object = o, IsSelected = s })).Lift())
                            .SwitchC();

                    bool defaultValue = o2.Count < 1;

                    Cell<bool?> allSelectedCell =
                        objectsAndIsSelectedLocalCell.Map(oo =>
                            oo.Count == 0
                                ? defaultValue
                                : oo.All(static o => o.IsSelected)
                                    ? true
                                    : oo.All(static o => !o.IsSelected)
                                        ? (bool?)false
                                        : null);

                    return (
                        Cell: allSelectedCell,
                        Captures: (objectsAndIsSelectedLocalCell, selectAllStreamLocalStream, objectsLocalCellSink));
                })
                .Captures;

        List<int> @out = [];

        using (Transaction.Run(() =>
                   objectsAndIsSelectedCell.Map(static oo => oo.Count(static o => o.IsSelected))
                       .Values()
                       .Listen(@out.Add)))
        {
            Transaction.Run(() =>
            {
                objectsCellSink.Send(
                [
                    .. Enumerable.Range(start: 0, count: 20000)
                        .Select(n =>
                            new TestObject2(initialIsSelected: n < 500, selectAllStream: selectAllStream))
                ]);

                return Unit.Value;
            });
        }

        await Assert.That(@out).IsEquivalentTo(expected: [1500, 500], ordering: CollectionOrdering.Matching);
    }

    private sealed class TestObject
    {
        // ReSharper disable once NotAccessedField.Local
        private readonly IListener listener;
        private Cell<int> currentValueCell = SodaFlow.Cell.Constant(0);

        public TestObject(Stream<bool> stream, Stream<int> firstStream, Stream<int> secondStream)
        {
            (Cell<int> cell, IListener listener) =
                Transaction.Run(() =>
                {
                    Cell<int> cellLocalCell =
                        stream.Map(static v => v ? 1 : 0).OrElse(firstStream).OrElse(secondStream).Hold(0);

                    // ReSharper disable once UnusedVariable - Keeps Cell in scope.
                    Cell<int> secondCell =
                        firstStream.Snapshot(cell: cellLocalCell, f: static (left, right) => left + right)
                            .Filter(static v => v > 5)
                            .OrElse(
                                stream.Snapshot(
                                        firstStream.Hold(0)
                                            .Lift(cell2: secondStream.Hold(1), f: static (left, right) => left + right))
                                    .Map(static v => v + 1))
                            .Hold(3);

                    // ReSharper disable once UnusedVariable - Keeps Cell in scope.
                    Cell<int> thirdCell =
                        firstStream.Snapshot(cell: cellLocalCell, f: static (left, right) => left + right)
                            .Filter(static v => v > 5)
                            .OrElse(
                                stream.Snapshot(
                                        firstStream.Hold(0)
                                            .Lift(cell2: secondStream.Hold(1), f: static (left, right) => left + right))
                                    .Map(static v => v + 1))
                            .Hold(3);

                    // ReSharper disable once UnusedVariable - Keeps Cell in scope.
                    Cell<int> fourthCell =
                        firstStream.Snapshot(cell: cellLocalCell, f: static (left, right) => left + right)
                            .Filter(static v => v > 5)
                            .OrElse(
                                stream.Snapshot(
                                        firstStream.Hold(0)
                                            .Lift(cell2: secondStream.Hold(1), f: static (left, right) => left + right))
                                    .Map(static v => v + 1))
                            .Hold(3);

                    // ReSharper disable once UnusedVariable - Keeps Cell in scope.
                    Cell<int> fifthCell =
                        firstStream.Snapshot(cell: cellLocalCell, f: static (left, right) => left + right)
                            .Filter(static v => v > 5)
                            .OrElse(
                                stream.Snapshot(
                                        firstStream.Hold(0)
                                            .Lift(cell2: secondStream.Hold(1), f: static (left, right) => left + right))
                                    .Map(static v => v + 1))
                            .Hold(3);

                    // ReSharper disable once UnusedVariable - Keeps Cell in scope.
                    Cell<int> sixthCell =
                        firstStream.Snapshot(cell: cellLocalCell, f: static (left, right) => left + right)
                            .Filter(static v => v > 5)
                            .OrElse(
                                stream.Snapshot(
                                        firstStream.Hold(0)
                                            .Lift(cell2: secondStream.Hold(1), f: static (left, right) => left + right))
                                    .Map(static v => v + 1))
                            .Hold(3);

                    // ReSharper disable once UnusedVariable - Keeps Cell in scope.
                    Cell<int> seventhCell =
                        firstStream.Snapshot(cell: cellLocalCell, f: static (left, right) => left + right)
                            .Filter(static v => v > 5)
                            .OrElse(
                                stream.Snapshot(
                                        firstStream.Hold(0)
                                            .Lift(cell2: secondStream.Hold(1), f: static (left, right) => left + right))
                                    .Map(static v => v + 1))
                            .Hold(3);

                    // ReSharper disable once UnusedVariable - Keeps Cell in scope.
                    Cell<int> eighthCell =
                        firstStream.Snapshot(cell: cellLocalCell, f: static (left, right) => left + right)
                            .Filter(static v => v > 5)
                            .OrElse(
                                stream.Snapshot(
                                        firstStream.Hold(0)
                                            .Lift(cell2: secondStream.Hold(1), f: static (left, right) => left + right))
                                    .Map(static v => v + 1))
                            .Hold(3);

                    // ReSharper disable once UnusedVariable - Keeps Cell in scope.
                    Cell<int> ninthCell =
                        firstStream.Snapshot(cell: cellLocalCell, f: static (left, right) => left + right)
                            .Filter(static v => v > 5)
                            .OrElse(
                                stream.Snapshot(
                                        firstStream.Hold(0)
                                            .Lift(cell2: secondStream.Hold(1), f: static (left, right) => left + right))
                                    .Map(static v => v + 1))
                            .Hold(3);

                    this.currentValueCell = SodaFlow.Cell.ConstantLazy(cellLocalCell.SampleLazy());
                    IListener lLocalListener = cellLocalCell.Updates().Listen(v => this.CurrentValue = v);

                    return (cellLocalCell, lLocalListener);
                });

            this.Cell = cell;
            this.listener = listener;
        }

        public Cell<int> Cell { get; }

        public int CurrentValue
        {
            get => this.currentValueCell.Sample();
            private set => this.currentValueCell = SodaFlow.Cell.Constant(value);
        }
    }

    private sealed class TestObject2
    {
        public TestObject2(bool initialIsSelected, Stream<bool> selectAllStream)
        {
            this.IsSelectedStreamSink = Stream.CreateSink<bool>();
            this.IsSelected = selectAllStream.OrElse(this.IsSelectedStreamSink).Hold(initialIsSelected);
        }

        private StreamSink<bool> IsSelectedStreamSink { get; }
        public Cell<bool> IsSelected { get; }
    }
}
