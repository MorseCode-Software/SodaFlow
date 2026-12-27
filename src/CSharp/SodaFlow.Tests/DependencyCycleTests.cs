using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

/// <summary>
///     Covers a link that makes a cycle. The link throws DependencyCycleException, and
///     the graph must then work as if the link did not occur.
/// </summary>
public sealed class DependencyCycleTests
{
    // More values than a correct graph gives for one send. The listener throws there, thus a cycle
    // that stays live stops the test and does not hang it.
    private const int TooManyValues = 100;

    // The message names each operator of the cycle, and the method of the function of the user
    // where the operator has one (G97). Before, it said only that a cycle was detected.
    [Test]
    public async Task TheMessageOfACycleNamesItsOperators()
    {
        string? message = null;

        try
        {
#pragma warning disable SF1002 // The cycle is the subject of this test.
            _ = Cell.Loop<int>().WithoutCaptures(static loopCell => loopCell.Map(AddOne));
#pragma warning restore SF1002 // The cycle is the subject of this test.
        }
        catch (DependencyCycleException e)
        {
            message = e.Message;
        }

        await Assert.That(message).StartsWith("A dependency cycle was detected. The cycle goes through these operators:");
        await Assert.That(message).Contains("Map of Int32 in SodaFlow.Tests.DependencyCycleTests.AddOne");
    }

    private static int AddOne(int value) => value + 1;

    [Test]
    public async Task ASwitchSThatSelectsAStreamOfItsOwnOutputThrowsAndLeavesNoLink()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> selectCellSink = Cell.CreateSink<Stream<int>>(streamSink);
        Stream<int> outputStream = selectCellSink.SwitchS();
        List<int> values = [];
        using IListener listener = outputStream.Listen(v => Collect(values: values, value: v));

        streamSink.Send(1);

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() => selectCellSink.Send(outputStream.Map(static v => v + 1).OrElse(streamSink)))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        streamSink.Send(10);

        await Assert.That(values).IsEquivalentTo(expected: [1, 10], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ASwitchCThatSelectsACellOfItsOwnOutputThrowsAndLeavesNoLink()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        CellSink<Cell<int>> selectCellSink = Cell.CreateSink<Cell<int>>(cellSink);
        Cell<int> outputCell = selectCellSink.SwitchC();
        List<int> values = [];
        using IListener listener = outputCell.Updates().Listen(v => Collect(values: values, value: v));

        cellSink.Send(1);

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() => selectCellSink.Send(outputCell.Map(static v => v + 1)))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        cellSink.Send(10);

        await Assert.That(values).IsEquivalentTo(expected: [1, 10], ordering: CollectionOrdering.Matching);
        await Assert.That(outputCell.Sample()).IsEqualTo(10);
    }

    // Nothing listens to the switch, thus the send to its input unlinks it, and the selection of the
    // cycle does not link. The read finds the cycle and throws. Before, it overflowed the stack. When
    // the switch selects the input again, the read gives its value.
    [Test]
    public async Task AnUnlinkedSwitchCThatSelectsACellOfItsOwnOutputThrowsAtTheSample()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        CellSink<Cell<int>> selectCellSink = Cell.CreateSink<Cell<int>>(cellSink);
        Cell<int> addedCell = selectCellSink.SwitchC().Map(static v => v + 1);

        cellSink.Send(5);
        selectCellSink.Send(addedCell);

        await Assert.That(addedCell.Sample).Throws<DependencyCycleException>();

        selectCellSink.Send(cellSink);

        await Assert.That(addedCell.Sample()).IsEqualTo(6);

        cellSink.Send(9);

        await Assert.That(addedCell.Sample()).IsEqualTo(10);
    }

    [Test]
    public async Task AnUnlinkedSwitchBThatSelectsABehaviorOfItsOwnOutputThrowsAtTheSample()
    {
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(1);
        BehaviorSink<Behavior<int>> selectBehaviorSink = Behavior.CreateSink<Behavior<int>>(behaviorSink);
        Behavior<int> addedBehavior = selectBehaviorSink.SwitchB().Map(static v => v + 1);

        behaviorSink.Send(5);
        selectBehaviorSink.Send(addedBehavior);

        await Assert.That(addedBehavior.Sample).Throws<DependencyCycleException>();

        selectBehaviorSink.Send(behaviorSink);

        await Assert.That(addedBehavior.Sample()).IsEqualTo(6);

        behaviorSink.Send(9);

        await Assert.That(addedBehavior.Sample()).IsEqualTo(10);
    }

    // The listen links the chain again, and that reads the value of the switch. The listen fails, thus
    // the listener gets nothing, and a listen after the switch selects the input again works.
    [Test]
    public async Task AnUnlinkedSwitchCThatSelectsACellOfItsOwnOutputThrowsAtTheListen()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        CellSink<Cell<int>> selectCellSink = Cell.CreateSink<Cell<int>>(cellSink);
        Cell<int> addedCell = selectCellSink.SwitchC().Map(static v => v + 1);
        List<int> values = [];

        cellSink.Send(5);
        selectCellSink.Send(addedCell);

        await Assert.That(() => addedCell.Listen(v => Collect(values: values, value: v)))
            .Throws<DependencyCycleException>();

        selectCellSink.Send(cellSink);

        using IListener listener = addedCell.Listen(v => Collect(values: values, value: v));
        cellSink.Send(8);

        await Assert.That(values).IsEquivalentTo(expected: [6, 9], ordering: CollectionOrdering.Matching);
    }

    // The snapshot reads the cycle in the transaction of the send, thus that transaction fails.
    [Test]
    public async Task AnUnlinkedSwitchCThatSelectsACellOfItsOwnOutputThrowsAtTheSnapshot()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        CellSink<Cell<int>> selectCellSink = Cell.CreateSink<Cell<int>>(cellSink);
        Cell<int> addedCell = selectCellSink.SwitchC().Map(static v => v + 1);
        StreamSink<int> tickStreamSink = Stream.CreateSink<int>();
        List<int> values = [];

        using IListener listener = tickStreamSink.Snapshot(cell: addedCell, f: static (t, v) => t + v)
            .Listen(v => Collect(values: values, value: v));

        cellSink.Send(5);
        tickStreamSink.Send(100);
        selectCellSink.Send(addedCell);

        await Assert.That(() => tickStreamSink.Send(200)).Throws<DependencyCycleException>();

        selectCellSink.Send(cellSink);
        tickStreamSink.Send(300);

        await Assert.That(values).IsEquivalentTo(expected: [106, 306], ordering: CollectionOrdering.Matching);
    }

    // The cycle does not include the cell that the sample reads, which is below the cycle.
    [Test]
    public async Task AnUnlinkedSwitchCThatSelectsACellOfItsOwnOutputThrowsAtASampleBelowTheCycle()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        CellSink<Cell<int>> selectCellSink = Cell.CreateSink<Cell<int>>(cellSink);
        Cell<int> addedCell = selectCellSink.SwitchC().Map(static v => v + 1);
        Cell<int> multipliedCell = addedCell.Map(static v => v * 10);

        cellSink.Send(5);
        selectCellSink.Send(addedCell);

        await Assert.That(multipliedCell.Sample).Throws<DependencyCycleException>();

        selectCellSink.Send(cellSink);

        await Assert.That(multipliedCell.Sample()).IsEqualTo(60);
    }

    // A loop whose definition reads the loop with no hold. The link of the definition throws, and
    // the graph that the body made must not keep that link.
    [Test]
    public async Task ALoopThatDefinesACycleThrowsAndLeavesNoLink()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<Stream<int>> made = [];

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.Run(() =>
                    Stream.Loop<int>()
                        .WithoutCaptures(loop =>
                        {
                            Stream<int> mergedStream = streamSink.OrElse(loop.Map(static v => v + 1));
                            made.Add(mergedStream);

                            return mergedStream;
                        })))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        List<int> values = [];
        using IListener listener = made[0].Listen(v => Collect(values: values, value: v));

        streamSink.Send(10);

        await Assert.That(values).IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching);
    }

    // A node beside the cycle: the walk increases the ranks of the path of the cycle, and not the
    // rank of the merge that listens to a node on that path. The ranks go back when the link
    // throws. Thus, the merge still runs after the node that it listens to, and it fires one time
    // with two values.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ANodeBesideACycleRunsInItsSequenceAfterTheLinkThrows(bool mergeListensFirst)
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> selectCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        Stream<int> outputStream = selectCellSink.SwitchS();
        Stream<int> addedStream = outputStream.Map(static v => v + 1);
        Stream<int> multipliedStream = addedStream.Map(static v => v * 10);
        Stream<int> mergedStream = addedStream.Merge(stream2: secondStreamSink, f: static (x, y) => x + y);
        List<int> multiplied = [];
        List<int> merged = [];
        List<IListener> listeners = [];

        if (mergeListensFirst)
        {
            listeners.Add(mergedStream.Listen(v => Collect(values: merged, value: v)));
        }

        listeners.Add(multipliedStream.Listen(v => Collect(values: multiplied, value: v)));

        if (!mergeListensFirst)
        {
            listeners.Add(mergedStream.Listen(v => Collect(values: merged, value: v)));
        }

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() => selectCellSink.Send(multipliedStream))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(1);
            secondStreamSink.Send(100);
        });

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }

        await Assert.That(multiplied).IsEquivalentTo(expected: [20], ordering: CollectionOrdering.Matching);
        await Assert.That(merged).IsEquivalentTo(expected: [102], ordering: CollectionOrdering.Matching);
    }

    // The loop of the failed link has no listener after the throw. A stream with no listener stops
    // after one firing, thus the function above it runs one time at most for five sends.
    [Test]
    public async Task TheInputsOfALinkThatThrowsStopWithNoListener()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        int calls = 0;

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.Run(() =>
                    Stream.Loop<int>()
                        .WithoutCaptures(loop =>
                            streamSink.Map(v =>
                                {
                                    calls++;
                                    return v;
                                })
                                .OrElse(loop.Map(static v => v + 1)))))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        for (int i = 0; i < 5; i++)
        {
            streamSink.Send(i);
        }

        await Assert.That(calls).IsLessThanOrEqualTo(1);
    }

    // Two switches select in one transaction, and the selection of the second makes a cycle. The
    // transaction fails, thus the outer behavior of the first switch keeps its stream, and the switch
    // must keep its link to that stream too. The new stream of the first switch has a higher rank, thus
    // its selection also raises the ranks below that switch.
    [Test]
    public async Task ACycleLaterInTheTransactionUndoesTheSelectionOfAnEarlierSwitch()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> selectCellSink = Cell.CreateSink<Stream<int>>(streamSink);
        Stream<int> outputStream = selectCellSink.SwitchS();
        Stream<int> addedStream = outputStream.Map(static v => v + 100);
        Stream<int> neverStream = Stream.Never<int>();
        CellSink<Stream<int>> otherSelectCellSink = Cell.CreateSink(neverStream);
        Stream<int> otherOutputStream = otherSelectCellSink.SwitchS();
        List<int> values = [];
        using IListener listener = otherOutputStream.Listen(v => Collect(values: values, value: v));
        Stream<int> chainStream = streamSink;

        for (int i = 0; i < 20; i++)
        {
            chainStream = chainStream.Map(static v => v + 1);
        }

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    otherSelectCellSink.Send(chainStream);
                    selectCellSink.Send(addedStream);
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        streamSink.Send(1);

        await Assert.That(otherSelectCellSink.Sample()).IsSameReferenceAs(neverStream);
        await Assert.That(values).IsEmpty();
    }

    // Each switch selects the output of the other, and the second link makes the cycle. The first
    // link must go too, thus each switch keeps its stream.
    [Test]
    public async Task TwoSwitchesThatSelectEachOtherThrowAndKeepTheirStreams()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> firstSelectCellSink = Cell.CreateSink<Stream<int>>(streamSink);
        CellSink<Stream<int>> secondSelectCellSink = Cell.CreateSink<Stream<int>>(streamSink);
        Stream<int> firstAddedStream = firstSelectCellSink.SwitchS().Map(static v => v + 1);
        Stream<int> secondAddedStream = secondSelectCellSink.SwitchS().Map(static v => v + 2);
        List<int> firstValues = [];
        List<int> secondValues = [];
        using IListener firstListener = firstAddedStream.Listen(v => Collect(values: firstValues, value: v));
        using IListener secondListener = secondAddedStream.Listen(v => Collect(values: secondValues, value: v));

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    firstSelectCellSink.Send(secondAddedStream);
                    secondSelectCellSink.Send(firstAddedStream);
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        streamSink.Send(1);

        await Assert.That(firstSelectCellSink.Sample()).IsSameReferenceAs(streamSink);
        await Assert.That(secondSelectCellSink.Sample()).IsSameReferenceAs(streamSink);
        await Assert.That(firstValues).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
        await Assert.That(secondValues).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
    }

    // B135: two switches change places in one transaction. Before, the second switch came after
    // the first. After, the first comes after the second, and the graph has no cycle. The new link
    // of one switch must not see the old link of the other, in each sequence of the two sends.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TwoSwitchesSThatChangePlacesInOneTransactionDoNotThrow(bool firstSendsFirst)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> firstSelectCellSink = Cell.CreateSink<Stream<int>>(streamSink);
        Stream<int> firstAddedStream = firstSelectCellSink.SwitchS().Map(static v => v + 1);
        CellSink<Stream<int>> secondSelectCellSink = Cell.CreateSink(firstAddedStream);
        Stream<int> secondAddedStream = secondSelectCellSink.SwitchS().Map(static v => v + 2);
        List<int> firstValues = [];
        List<int> secondValues = [];
        using IListener firstListener = firstAddedStream.Listen(v => Collect(values: firstValues, value: v));
        using IListener secondListener = secondAddedStream.Listen(v => Collect(values: secondValues, value: v));

        streamSink.Send(1);

        Transaction.RunVoid(() =>
        {
            if (firstSendsFirst)
            {
                firstSelectCellSink.Send(secondAddedStream);
                secondSelectCellSink.Send(streamSink);
            }
            else
            {
                secondSelectCellSink.Send(streamSink);
                firstSelectCellSink.Send(secondAddedStream);
            }
        });

        streamSink.Send(10);

        await Assert.That(firstValues).IsEquivalentTo(expected: [2, 13], ordering: CollectionOrdering.Matching);
        await Assert.That(secondValues).IsEquivalentTo(expected: [4, 12], ordering: CollectionOrdering.Matching);
    }

    // The same for SwitchC.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TwoSwitchesCThatChangePlacesInOneTransactionDoNotThrow(bool firstSendsFirst)
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        CellSink<Cell<int>> firstSelectCellSink = Cell.CreateSink<Cell<int>>(cellSink);
        Cell<int> firstAddedCell = firstSelectCellSink.SwitchC().Map(static v => v + 1);
        CellSink<Cell<int>> secondSelectCellSink = Cell.CreateSink(firstAddedCell);
        Cell<int> secondAddedCell = secondSelectCellSink.SwitchC().Map(static v => v + 2);
        List<int> firstValues = [];
        List<int> secondValues = [];
        using IListener firstListener = firstAddedCell.Listen(v => Collect(values: firstValues, value: v));
        using IListener secondListener = secondAddedCell.Listen(v => Collect(values: secondValues, value: v));

        Transaction.RunVoid(() =>
        {
            if (firstSendsFirst)
            {
                firstSelectCellSink.Send(secondAddedCell);
                secondSelectCellSink.Send(cellSink);
            }
            else
            {
                secondSelectCellSink.Send(cellSink);
                firstSelectCellSink.Send(secondAddedCell);
            }
        });

        cellSink.Send(10);

        // ReSharper disable UseIndexFromEndExpression - net472 has no System.Index.
        await Assert.That(firstValues[firstValues.Count - 1]).IsEqualTo(13);
        await Assert.That(secondValues[secondValues.Count - 1]).IsEqualTo(12);
        // ReSharper restore UseIndexFromEndExpression
    }

    // The same for two switches of behaviors.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TwoSwitchesBThatChangePlacesInOneTransactionDoNotThrow(bool firstSendsFirst)
    {
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(0);
        CellSink<Behavior<int>> firstSelectCellSink = Cell.CreateSink<Behavior<int>>(behaviorSink);
        Behavior<int> firstAddedBehavior = firstSelectCellSink.SwitchB().Map(static v => v + 1);
        CellSink<Behavior<int>> secondSelectCellSink = Cell.CreateSink(firstAddedBehavior);
        Behavior<int> secondAddedBehavior = secondSelectCellSink.SwitchB().Map(static v => v + 2);
        List<int> firstValues = [];
        List<int> secondValues = [];

        using IListener firstListener =
            Operational.Updates(firstAddedBehavior).Listen(v => Collect(values: firstValues, value: v));

        using IListener secondListener =
            Operational.Updates(secondAddedBehavior).Listen(v => Collect(values: secondValues, value: v));

        Transaction.RunVoid(() =>
        {
            if (firstSendsFirst)
            {
                firstSelectCellSink.Send(secondAddedBehavior);
                secondSelectCellSink.Send(behaviorSink);
            }
            else
            {
                secondSelectCellSink.Send(behaviorSink);
                firstSelectCellSink.Send(secondAddedBehavior);
            }
        });

        behaviorSink.Send(10);

        // ReSharper disable UseIndexFromEndExpression - net472 has no System.Index.
        await Assert.That(firstValues[firstValues.Count - 1]).IsEqualTo(13);
        await Assert.That(secondValues[secondValues.Count - 1]).IsEqualTo(12);
        // ReSharper restore UseIndexFromEndExpression
    }

    // Two linked fields: each field shows the other one, converted, until the user edits it. The
    // edit of the other field reverses the direction of the two links.
    [Test]
    public async Task TwoLinkedFieldsChangeDirectionInOneTransaction()
    {
        CellSink<bool> firstEditedCellSink = Cell.CreateSink(true);
        CellSink<int> firstUserCellSink = Cell.CreateSink(0);
        CellSink<int> secondUserCellSink = Cell.CreateSink(0);

        // SF1002 reports a cycle here. The two switches never select the two links at the same time.
#pragma warning disable SF1002 // The analyzer does not follow the selections of a switch.
        (_, (Cell<int> firstCell, Cell<int> secondCell)) = Cell.Loop<int>()
            .WithCaptures(secondLoop =>
            {
                Cell<int> fromSecondCell = secondLoop.Map(static v => v - 100);

                Cell<int> firstFieldCell = firstEditedCellSink
                    .Map(edited => edited ? firstUserCellSink : fromSecondCell)
                    .SwitchC();

                Cell<int> fromFirstCell = firstFieldCell.Map(static v => v + 100);

                Cell<int> secondFieldCell = firstEditedCellSink
                    .Map(edited => edited ? fromFirstCell : secondUserCellSink)
                    .SwitchC();

                return (secondFieldCell, (firstFieldCell, secondFieldCell));
            });
#pragma warning restore SF1002 // The analyzer does not follow the selections of a switch.

        List<int> firstValues = [];
        List<int> secondValues = [];
        using IListener firstListener = firstCell.Listen(v => Collect(values: firstValues, value: v));
        using IListener secondListener = secondCell.Listen(v => Collect(values: secondValues, value: v));

        Transaction.RunVoid(() =>
        {
            firstEditedCellSink.Send(false);
            secondUserCellSink.Send(150);
        });

        secondUserCellSink.Send(160);

        await Assert.That(firstValues).IsEquivalentTo(expected: [0, 50, 60], ordering: CollectionOrdering.Matching);
        await Assert.That(secondValues).IsEquivalentTo(expected: [100, 150, 160], ordering: CollectionOrdering.Matching);
    }

    // The linked fields, with a listener on each subset of the two fields. Each edit makes the other
    // field the source, thus each edit reverses the two links. A field with no listener links again
    // when the other field selects it.
    [Test]
    [MatrixDataSource]
    public async Task TwoLinkedFieldsChangeDirectionAtEachEdit(bool firstIsListened, bool secondIsListened, bool firstEditedFirst)
    {
        CellSink<bool> firstEditedCellSink = Cell.CreateSink(!firstEditedFirst);
        CellSink<int> firstUserCellSink = Cell.CreateSink(0);
        CellSink<int> secondUserCellSink = Cell.CreateSink(100);

        // SF1002 reports a cycle here. The two switches never select the two links at the same time.
#pragma warning disable SF1002 // The analyzer does not follow the selections of a switch.
        (_, (Cell<int> firstCell, Cell<int> secondCell)) = Cell.Loop<int>()
            .WithCaptures(secondLoop =>
            {
                Cell<int> fromSecondCell = secondLoop.Map(static v => v - 100);

                Cell<int> firstFieldCell = firstEditedCellSink
                    .Map(edited => edited ? firstUserCellSink : fromSecondCell)
                    .SwitchC();

                Cell<int> fromFirstCell = firstFieldCell.Map(static v => v + 100);

                Cell<int> secondFieldCell = firstEditedCellSink
                    .Map(edited => edited ? fromFirstCell : secondUserCellSink)
                    .SwitchC();

                return (secondFieldCell, (firstFieldCell, secondFieldCell));
            });
#pragma warning restore SF1002 // The analyzer does not follow the selections of a switch.

        List<int> firstValues = [];
        List<int> secondValues = [];
        using IListener? firstListener = firstIsListened ? firstCell.Listen(firstValues.Add) : null;
        using IListener? secondListener = secondIsListened ? secondCell.Listen(secondValues.Add) : null;
        bool firstEdited = !firstEditedFirst;

        for (int edit = 1; edit <= 4; edit++)
        {
            firstEdited = !firstEdited;
            int value = edit * 10;
            bool firstEditedLocal = firstEdited;

            Transaction.RunVoid(() =>
            {
                firstEditedCellSink.Send(firstEditedLocal);

                if (firstEditedLocal)
                {
                    firstUserCellSink.Send(value);
                }
                else
                {
                    secondUserCellSink.Send(value + 100);
                }
            });

            await Assert.That(firstCell.Sample()).IsEqualTo(value);
            await Assert.That(secondCell.Sample()).IsEqualTo(value + 100);
        }

        // ReSharper disable UseIndexFromEndExpression - net472 has no System.Index.
        await Assert.That(firstValues.Count == 0 || firstValues[firstValues.Count - 1] == 40).IsTrue();
        await Assert.That(secondValues.Count == 0 || secondValues[secondValues.Count - 1] == 140).IsTrue();
        // ReSharper restore UseIndexFromEndExpression
        await Assert.That(firstValues.Count).IsEqualTo(firstIsListened ? 5 : 0);
        await Assert.That(secondValues.Count).IsEqualTo(secondIsListened ? 5 : 0);
    }

    // The same for two list merges.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TwoListMergesThatChangePlacesInOneTransactionDoNotThrow(bool firstSendsFirst)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<IReadOnlyList<Stream<int>>> firstListCellSink = Cell.CreateSink<IReadOnlyList<Stream<int>>>([streamSink]);
        Stream<int> firstAddedStream = firstListCellSink.OrElseStreams(static stream => stream).Map(static v => v + 1);

        CellSink<IReadOnlyList<Stream<int>>> secondListCellSink =
            Cell.CreateSink<IReadOnlyList<Stream<int>>>([firstAddedStream]);

        Stream<int> secondAddedStream = secondListCellSink.OrElseStreams(static stream => stream).Map(static v => v + 2);
        List<int> firstValues = [];
        List<int> secondValues = [];
        using IListener firstListener = firstAddedStream.Listen(v => Collect(values: firstValues, value: v));
        using IListener secondListener = secondAddedStream.Listen(v => Collect(values: secondValues, value: v));

        Transaction.RunVoid(() =>
        {
            if (firstSendsFirst)
            {
                firstListCellSink.Send([secondAddedStream]);
                secondListCellSink.Send([streamSink]);
            }
            else
            {
                secondListCellSink.Send([streamSink]);
                firstListCellSink.Send([secondAddedStream]);
            }
        });

        streamSink.Send(10);

        await Assert.That(firstValues).IsEquivalentTo(expected: [13], ordering: CollectionOrdering.Matching);
        await Assert.That(secondValues).IsEquivalentTo(expected: [12], ordering: CollectionOrdering.Matching);
    }

    // A SwitchS and a SwitchC change places in one transaction.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASwitchSAndASwitchCThatChangePlacesInOneTransactionDoNotThrow(bool streamSwitchFirst)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> streamSelectCellSink = Cell.CreateSink<Stream<int>>(streamSink);
        Stream<int> streamSwitchStream = streamSelectCellSink.SwitchS().Map(static v => v + 1);
        Cell<int> heldCell = streamSink.Hold(0);
        Cell<int> heldSwitchCell = streamSwitchStream.Hold(0);
        CellSink<Cell<int>> cellSelectCellSink = Cell.CreateSink(heldSwitchCell);
        Cell<int> cellSwitchCell = cellSelectCellSink.SwitchC().Map(static v => v + 2);
        List<int> streamValues = [];
        List<int> cellValues = [];
        using IListener streamListener = streamSwitchStream.Listen(v => Collect(values: streamValues, value: v));
        using IListener cellListener = cellSwitchCell.Updates().Listen(v => Collect(values: cellValues, value: v));

        Transaction.RunVoid(() =>
        {
            if (streamSwitchFirst)
            {
                streamSelectCellSink.Send(cellSwitchCell.Updates());
                cellSelectCellSink.Send(heldCell);
            }
            else
            {
                cellSelectCellSink.Send(heldCell);
                streamSelectCellSink.Send(cellSwitchCell.Updates());
            }
        });

        streamSink.Send(10);

        // ReSharper disable UseIndexFromEndExpression - net472 has no System.Index.
        await Assert.That(cellValues[cellValues.Count - 1]).IsEqualTo(12);
        await Assert.That(streamValues[streamValues.Count - 1]).IsEqualTo(13);
        // ReSharper restore UseIndexFromEndExpression
    }

    // The outer cell of the second switch comes through a long chain. Thus, its update arrives
    // above the node of the first switch.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TwoSwitchesCWithVeryDifferentRanksThatChangePlacesInOneTransactionDoNotThrow(bool firstSendsFirst)
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        CellSink<Cell<int>> firstSelectCellSink = Cell.CreateSink<Cell<int>>(cellSink);
        Cell<int> firstAddedCell = firstSelectCellSink.SwitchC().Map(static v => v + 1);
        CellSink<int> chooseCellSink = Cell.CreateSink(0);
        Cell<int> chainCell = chooseCellSink;

        for (int i = 0; i < 20; i++)
        {
            chainCell = chainCell.Map(static v => v);
        }

        Cell<Cell<int>> secondSelectCell = chainCell.Map(v => v == 0 ? firstAddedCell : cellSink);
        Cell<int> secondAddedCell = secondSelectCell.SwitchC().Map(static v => v + 2);
        List<int> firstValues = [];
        List<int> secondValues = [];
        using IListener firstListener = firstAddedCell.Listen(v => Collect(values: firstValues, value: v));
        using IListener secondListener = secondAddedCell.Listen(v => Collect(values: secondValues, value: v));

        Transaction.RunVoid(() =>
        {
            if (firstSendsFirst)
            {
                firstSelectCellSink.Send(secondAddedCell);
                chooseCellSink.Send(1);
            }
            else
            {
                chooseCellSink.Send(1);
                firstSelectCellSink.Send(secondAddedCell);
            }
        });

        cellSink.Send(10);

        // ReSharper disable UseIndexFromEndExpression - net472 has no System.Index.
        await Assert.That(firstValues[firstValues.Count - 1]).IsEqualTo(13);
        await Assert.That(secondValues[secondValues.Count - 1]).IsEqualTo(12);
        // ReSharper restore UseIndexFromEndExpression
    }

    // The same for two switches of streams.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TwoSwitchesSWithVeryDifferentRanksThatChangePlacesInOneTransactionDoNotThrow(bool firstSendsFirst)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> firstSelectCellSink = Cell.CreateSink<Stream<int>>(streamSink);
        Stream<int> firstAddedStream = firstSelectCellSink.SwitchS().Map(static v => v + 1);
        CellSink<int> chooseCellSink = Cell.CreateSink(0);
        Cell<int> chainCell = chooseCellSink;

        for (int i = 0; i < 20; i++)
        {
            chainCell = chainCell.Map(static v => v);
        }

        Cell<Stream<int>> secondSelectCell = chainCell.Map(v => v == 0 ? firstAddedStream : streamSink);
        Stream<int> secondAddedStream = secondSelectCell.SwitchS().Map(static v => v + 2);
        List<int> firstValues = [];
        List<int> secondValues = [];
        using IListener firstListener = firstAddedStream.Listen(v => Collect(values: firstValues, value: v));
        using IListener secondListener = secondAddedStream.Listen(v => Collect(values: secondValues, value: v));

        Transaction.RunVoid(() =>
        {
            if (firstSendsFirst)
            {
                firstSelectCellSink.Send(secondAddedStream);
                chooseCellSink.Send(1);
            }
            else
            {
                chooseCellSink.Send(1);
                firstSelectCellSink.Send(secondAddedStream);
            }
        });

        streamSink.Send(10);

        await Assert.That(firstValues).IsEquivalentTo(expected: [13], ordering: CollectionOrdering.Matching);
        await Assert.That(secondValues).IsEquivalentTo(expected: [12], ordering: CollectionOrdering.Matching);
    }

    // Two switches change places, and a third selection in the transaction makes a cycle. Each
    // switch keeps its previous stream, and the undo makes no cycle of its own.
    [Test]
    public async Task TwoSwitchesSThatChangePlacesKeepTheirStreamsWhenALaterLinkThrows()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> firstSelectCellSink = Cell.CreateSink<Stream<int>>(streamSink);
        Stream<int> firstAddedStream = firstSelectCellSink.SwitchS().Map(static v => v + 1);
        CellSink<Stream<int>> secondSelectCellSink = Cell.CreateSink(firstAddedStream);
        Stream<int> secondAddedStream = secondSelectCellSink.SwitchS().Map(static v => v + 2);
        CellSink<Stream<int>> thirdSelectCellSink = Cell.CreateSink<Stream<int>>(streamSink);
        Stream<int> thirdOutputStream = thirdSelectCellSink.SwitchS();
        Stream<int> thirdAddedStream = thirdOutputStream.Map(static v => v + 100);
        List<int> firstValues = [];
        List<int> secondValues = [];
        using IListener firstListener = firstAddedStream.Listen(v => Collect(values: firstValues, value: v));
        using IListener secondListener = secondAddedStream.Listen(v => Collect(values: secondValues, value: v));
        using IListener thirdListener = thirdAddedStream.Listen(static _ => { });

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    firstSelectCellSink.Send(secondAddedStream);
                    secondSelectCellSink.Send(streamSink);
                    thirdSelectCellSink.Send(thirdAddedStream);
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        streamSink.Send(10);

        await Assert.That(firstSelectCellSink.Sample()).IsSameReferenceAs(streamSink);
        await Assert.That(secondSelectCellSink.Sample()).IsSameReferenceAs(firstAddedStream);
        await Assert.That(firstValues).IsEquivalentTo(expected: [11], ordering: CollectionOrdering.Matching);
        await Assert.That(secondValues).IsEquivalentTo(expected: [13], ordering: CollectionOrdering.Matching);
    }

    // The same, with the third selection in each place of the sequence. A link that comes before
    // the link that throws can stop the previous link of a switch that comes after it. The undo
    // then links that previous link again.
    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    [Arguments(5)]
    public async Task TwoSwitchesSThatChangePlacesKeepTheirStreamsWhenALinkAmongThemThrows(int sequence)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> firstSelectCellSink = Cell.CreateSink<Stream<int>>(streamSink);
        Stream<int> firstAddedStream = firstSelectCellSink.SwitchS().Map(static v => v + 1);
        CellSink<Stream<int>> secondSelectCellSink = Cell.CreateSink(firstAddedStream);
        Stream<int> secondAddedStream = secondSelectCellSink.SwitchS().Map(static v => v + 2);
        CellSink<Stream<int>> thirdSelectCellSink = Cell.CreateSink<Stream<int>>(streamSink);
        Stream<int> thirdOutputStream = thirdSelectCellSink.SwitchS();
        Stream<int> thirdAddedStream = thirdOutputStream.Map(static v => v + 100);
        List<int> firstValues = [];
        List<int> secondValues = [];
        using IListener firstListener = firstAddedStream.Listen(v => Collect(values: firstValues, value: v));
        using IListener secondListener = secondAddedStream.Listen(v => Collect(values: secondValues, value: v));
        using IListener thirdListener = thirdAddedStream.Listen(static _ => { });

        Action[] sends =
        [
            () => firstSelectCellSink.Send(secondAddedStream),
            () => secondSelectCellSink.Send(streamSink),
            () => thirdSelectCellSink.Send(thirdAddedStream)
        ];

        int[][] sequences = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    foreach (int index in sequences[sequence])
                    {
                        sends[index]();
                    }
                }))
            .ThrowsExactly<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        streamSink.Send(10);

        await Assert.That(firstValues).IsEquivalentTo(expected: [11], ordering: CollectionOrdering.Matching);
        await Assert.That(secondValues).IsEquivalentTo(expected: [13], ordering: CollectionOrdering.Matching);
    }

    // A SwitchS selects the stream that it follows again, and a later link of the transaction
    // throws. The new link of the switch is a link of the same stream. Thus, the switch keeps it,
    // and each later firing of the stream arrives one time.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASwitchSThatSelectsItsStreamAgainKeepsItWhenALaterLinkThrows(bool cycleFirst)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> selectCellSink = Cell.CreateSink<Stream<int>>(streamSink);
        Stream<int> addedStream = selectCellSink.SwitchS().Map(static v => v + 1);
        CellSink<Stream<int>> cycleSelectCellSink = Cell.CreateSink<Stream<int>>(streamSink);
        Stream<int> cycleOutputStream = cycleSelectCellSink.SwitchS();
        Stream<int> cycleAddedStream = cycleOutputStream.Map(static v => v + 100);
        List<int> values = [];
        using IListener listener = addedStream.Listen(v => Collect(values: values, value: v));
        using IListener cycleListener = cycleAddedStream.Listen(static _ => { });

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    if (cycleFirst)
                    {
                        cycleSelectCellSink.Send(cycleAddedStream);
                        selectCellSink.Send(streamSink);
                    }
                    else
                    {
                        selectCellSink.Send(streamSink);
                        cycleSelectCellSink.Send(cycleAddedStream);
                    }
                }))
            .ThrowsExactly<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        streamSink.Send(10);
        streamSink.Send(20);

        await Assert.That(values).IsEquivalentTo(expected: [11, 21], ordering: CollectionOrdering.Matching);
    }

    // The same for two list merges. Each merge keeps its previous list, in its sequence.
    [Test]
    public async Task TwoListMergesThatChangePlacesKeepTheirListsWhenALaterLinkThrows()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();

        CellSink<IReadOnlyList<Stream<int>>> firstListCellSink =
            Cell.CreateSink<IReadOnlyList<Stream<int>>>([otherStreamSink, streamSink]);

        Stream<int> firstAddedStream = firstListCellSink.OrElseStreams(static stream => stream).Map(static v => v + 1);

        CellSink<IReadOnlyList<Stream<int>>> secondListCellSink =
            Cell.CreateSink<IReadOnlyList<Stream<int>>>([firstAddedStream]);

        Stream<int> secondAddedStream = secondListCellSink.OrElseStreams(static stream => stream).Map(static v => v + 2);
        CellSink<Stream<int>> thirdSelectCellSink = Cell.CreateSink<Stream<int>>(streamSink);
        Stream<int> thirdOutputStream = thirdSelectCellSink.SwitchS();
        Stream<int> thirdAddedStream = thirdOutputStream.Map(static v => v + 100);
        List<int> firstValues = [];
        List<int> secondValues = [];
        using IListener firstListener = firstAddedStream.Listen(v => Collect(values: firstValues, value: v));
        using IListener secondListener = secondAddedStream.Listen(v => Collect(values: secondValues, value: v));
        using IListener thirdListener = thirdAddedStream.Listen(static _ => { });

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    firstListCellSink.Send([secondAddedStream, otherStreamSink]);
                    secondListCellSink.Send([streamSink]);
                    thirdSelectCellSink.Send(thirdAddedStream);
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        Transaction.RunVoid(() =>
        {
            streamSink.Send(10);
            otherStreamSink.Send(20);
        });

        await Assert.That(firstValues).IsEquivalentTo(expected: [21], ordering: CollectionOrdering.Matching);
        await Assert.That(secondValues).IsEquivalentTo(expected: [23], ordering: CollectionOrdering.Matching);
    }

    // Two switches of cells change places, and a function then throws in the drain. The throw comes
    // after the update of the first outer cell, and before the first switch selects. Each switch
    // follows its previous cell again.
    [Test]
    public async Task TwoSwitchesCThatChangePlacesKeepTheirCellsWhenTheTransactionThrows()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        CellSink<Cell<int>> firstSelectCellSink = Cell.CreateSink<Cell<int>>(cellSink);
        Cell<int> firstAddedCell = firstSelectCellSink.SwitchC().Map(static v => v + 1);
        CellSink<Cell<int>> secondSelectCellSink = Cell.CreateSink(firstAddedCell);
        Cell<int> secondAddedCell = secondSelectCellSink.SwitchC().Map(static v => v + 2);
        List<int> firstValues = [];
        List<int> secondValues = [];
        using IListener firstListener = firstAddedCell.Updates().Listen(v => Collect(values: firstValues, value: v));
        using IListener secondListener = secondAddedCell.Updates().Listen(v => Collect(values: secondValues, value: v));

        using IListener throwListener = firstSelectCellSink
            .Map(cell => ReferenceEquals(objA: cell, objB: secondAddedCell) ? throw new InvalidOperationException("map") : 0)
            .Listen(static _ => { });

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    firstSelectCellSink.Send(secondAddedCell);
                    secondSelectCellSink.Send(cellSink);
                }))
            .ThrowsExactly<InvalidOperationException>();

        cellSink.Send(10);

        await Assert.That(firstValues).IsEquivalentTo(expected: [11], ordering: CollectionOrdering.Matching);
        await Assert.That(secondValues).IsEquivalentTo(expected: [13], ordering: CollectionOrdering.Matching);
    }

    // The first merge links its new list, and the link of the second merge then makes a cycle. The
    // first list must go too, thus the first merge keeps the list that its cell keeps.
    [Test]
    public async Task ACycleLaterInTheTransactionUndoesTheListOfAnEarlierMerge()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();

        CellSink<IReadOnlyList<Stream<int>>> firstListCellSink =
            Cell.CreateSink<IReadOnlyList<Stream<int>>>([firstStreamSink]);

        CellSink<IReadOnlyList<Stream<int>>> secondListCellSink =
            Cell.CreateSink<IReadOnlyList<Stream<int>>>([firstStreamSink]);

        Stream<int> secondOutputStream = secondListCellSink.OrElseStreams(static stream => stream);
        List<int> values = [];

        using IListener firstListener = firstListCellSink.OrElseStreams(static stream => stream)
            .Listen(v => Collect(values: values, value: v));

        using IListener secondListener = secondOutputStream.Listen(static _ => { });

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    firstListCellSink.Send([secondStreamSink]);
                    secondListCellSink.Send([secondOutputStream.Map(static v => v + 100)]);
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        secondStreamSink.Send(7);
        firstStreamSink.Send(1);

        await Assert.That(firstListCellSink.Sample()[0]).IsSameReferenceAs(firstStreamSink);
        await Assert.That(values).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    // The transaction of the test above fails two times. The second undo must also link the list
    // that the cell keeps. Thus, the applied list must not be the pending list after the first undo.
    [Test]
    public async Task ACycleLaterInTheNextTransactionUndoesTheListOfTheMergeAgain()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();

        CellSink<IReadOnlyList<Stream<int>>> firstListCellSink =
            Cell.CreateSink<IReadOnlyList<Stream<int>>>([firstStreamSink]);

        CellSink<IReadOnlyList<Stream<int>>> secondListCellSink =
            Cell.CreateSink<IReadOnlyList<Stream<int>>>([firstStreamSink]);

        Stream<int> secondOutputStream = secondListCellSink.OrElseStreams(static stream => stream);
        List<int> values = [];

        using IListener firstListener = firstListCellSink.OrElseStreams(static stream => stream)
            .Listen(v => Collect(values: values, value: v));

        using IListener secondListener = secondOutputStream.Listen(static _ => { });

        for (int i = 0; i < 2; i++)
        {
#pragma warning disable SF1002 // The cycle is the subject of this test.
            await Assert.That(() =>
                    Transaction.RunVoid(() =>
                    {
                        firstListCellSink.Send([secondStreamSink]);
                        secondListCellSink.Send([secondOutputStream.Map(static v => v + 100)]);
                    }))
                .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.
        }

        secondStreamSink.Send(7);
        firstStreamSink.Send(1);

        await Assert.That(firstListCellSink.Sample()[0]).IsSameReferenceAs(firstStreamSink);
        await Assert.That(values).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    // A switch links its new stream, and the link of a merge then makes a cycle. The switch keeps
    // the stream that its cell keeps.
    [Test]
    public async Task ACycleOfAMergeLaterInTheTransactionUndoesTheSelectionOfAnEarlierSwitch()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> selectCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);

        CellSink<IReadOnlyList<Stream<int>>> listCellSink =
            Cell.CreateSink<IReadOnlyList<Stream<int>>>([firstStreamSink]);

        Stream<int> mergeOutputStream = listCellSink.OrElseStreams(static stream => stream);
        List<int> values = [];
        using IListener switchListener = selectCellSink.SwitchS().Listen(v => Collect(values: values, value: v));
        using IListener mergeListener = mergeOutputStream.Listen(static _ => { });

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    selectCellSink.Send(secondStreamSink);
                    listCellSink.Send([mergeOutputStream.Map(static v => v + 100)]);
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        secondStreamSink.Send(7);
        firstStreamSink.Send(1);

        await Assert.That(selectCellSink.Sample()).IsSameReferenceAs(firstStreamSink);
        await Assert.That(values).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    // A merge links its new list, and the link of a switch then makes a cycle. The merge keeps the
    // list that its cell keeps.
    [Test]
    public async Task ACycleOfASwitchLaterInTheTransactionUndoesTheListOfAnEarlierMerge()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();

        CellSink<IReadOnlyList<Stream<int>>> listCellSink =
            Cell.CreateSink<IReadOnlyList<Stream<int>>>([firstStreamSink]);

        CellSink<Stream<int>> selectCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        Stream<int> switchOutputStream = selectCellSink.SwitchS();
        List<int> values = [];

        using IListener mergeListener = listCellSink.OrElseStreams(static stream => stream)
            .Listen(v => Collect(values: values, value: v));

        using IListener switchListener = switchOutputStream.Listen(static _ => { });

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    listCellSink.Send([secondStreamSink]);
                    selectCellSink.Send(switchOutputStream.Map(static v => v + 100));
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        secondStreamSink.Send(7);
        firstStreamSink.Send(1);

        await Assert.That(listCellSink.Sample()[0]).IsSameReferenceAs(firstStreamSink);
        await Assert.That(values).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    // Each merge holds the output of the other, and the second link makes the cycle. The first link
    // must go too, thus each merge keeps its list.
    [Test]
    public async Task TwoMergesThatHoldEachOtherThrowAndKeepTheirLists()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        CellSink<IReadOnlyCollection<Stream<int>>> firstListCellSink =
            Cell.CreateSink<IReadOnlyCollection<Stream<int>>>([streamSink]);

        CellSink<IReadOnlyCollection<Stream<int>>> secondListCellSink =
            Cell.CreateSink<IReadOnlyCollection<Stream<int>>>([streamSink]);

        Stream<int> firstAddedStream =
            firstListCellSink.MergeStreams(static stream => stream).Map(static v => v.Sum() + 1);

        Stream<int> secondAddedStream =
            secondListCellSink.MergeStreams(static stream => stream).Map(static v => v.Sum() + 2);

        List<int> firstValues = [];
        List<int> secondValues = [];
        using IListener firstListener = firstAddedStream.Listen(v => Collect(values: firstValues, value: v));
        using IListener secondListener = secondAddedStream.Listen(v => Collect(values: secondValues, value: v));

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    firstListCellSink.Send([secondAddedStream]);
                    secondListCellSink.Send([firstAddedStream]);
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        streamSink.Send(1);

        await Assert.That(firstValues).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
        await Assert.That(secondValues).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
    }

    // A switch of cells selects the hold of a switch of streams, and the switch of streams follows
    // the updates of the switch of cells until the transaction ends. Each needs the new value of
    // the other first. That is a real cycle, also when the switch of streams moves in the same
    // transaction. The transaction throws, and each switch keeps its selection.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASwitchCThatSelectsTheHoldOfASwitchSThatStillFollowsItThrows(bool streamSwitchFirst)
    {
        SwitchSOverSwitchC graph = new();

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    if (streamSwitchFirst)
                    {
                        graph.MoveTheSwitchS();
                        graph.MoveTheSwitchC();
                    }
                    else
                    {
                        graph.MoveTheSwitchC();
                        graph.MoveTheSwitchS();
                    }
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        await graph.AssertNotMoved();
    }

    // The same for a list merge in place of the switch of streams. The merge leaves the updates of
    // the switch of cells, but it follows them until the transaction ends.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASwitchCThatSelectsTheHoldOfAListMergeThatStillFollowsItThrows(bool mergeFirst)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<Cell<int>> cellSelectCellSink = Cell.CreateSink(streamSink.Hold(0));
        Cell<int> cellSwitchCell = cellSelectCellSink.SwitchC().Map(static v => v + 2);

        CellSink<IReadOnlyList<Stream<int>>> listCellSink =
            Cell.CreateSink<IReadOnlyList<Stream<int>>>([cellSwitchCell.Updates()]);

        Stream<int> mergeStream = listCellSink.OrElseStreams(static stream => stream).Map(static v => v + 1);
        Cell<int> heldMergeCell = mergeStream.Hold(0);
        List<int> mergeValues = [];
        List<int> cellValues = [];
        using IListener mergeListener = mergeStream.Listen(v => Collect(values: mergeValues, value: v));
        using IListener cellListener = cellSwitchCell.Updates().Listen(v => Collect(values: cellValues, value: v));

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    if (mergeFirst)
                    {
                        listCellSink.Send([streamSink]);
                        cellSelectCellSink.Send(heldMergeCell);
                    }
                    else
                    {
                        cellSelectCellSink.Send(heldMergeCell);
                        listCellSink.Send([streamSink]);
                    }
                }))
            .ThrowsExactly<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        streamSink.Send(10);

        await Assert.That(cellValues).IsEquivalentTo(expected: [12], ordering: CollectionOrdering.Matching);
        await Assert.That(mergeValues).IsEquivalentTo(expected: [13], ordering: CollectionOrdering.Matching);
    }

    // The switch of streams moves first, in a different transaction. The switch of cells then
    // selects the hold, and no switch follows the other.
    [Test]
    public async Task ASwitchCThatSelectsTheHoldOfASwitchSAfterItMovesInAnEarlierTransactionDoesNotThrow()
    {
        SwitchSOverSwitchC graph = new();

        graph.MoveTheSwitchS();
        graph.MoveTheSwitchC();
        graph.StreamSink.Send(10);

        // ReSharper disable UseIndexFromEndExpression - net472 has no System.Index.
        await Assert.That(graph.StreamValues[graph.StreamValues.Count - 1]).IsEqualTo(11);
        await Assert.That(graph.CellValues[graph.CellValues.Count - 1]).IsEqualTo(13);
        // ReSharper restore UseIndexFromEndExpression
    }

    // The switch of cells moves first, in a different transaction. The switch of streams still
    // follows it, thus that transaction throws.
    [Test]
    public async Task ASwitchCThatSelectsTheHoldOfASwitchSBeforeItMovesThrows()
    {
        SwitchSOverSwitchC graph = new();

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(graph.MoveTheSwitchC).Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        await graph.AssertNotMoved();
    }

    // The orders of three switches in a chain. The first switch of an order reads the sink, and each
    // other switch reads the cell of the switch before it.
    private static readonly int[][] SwitchOrders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];

    // Three switches of cells read each other in a chain. In one transaction, the sink changes, and
    // each switch takes its place in a different order. Each cell fires one time, with its new value.
    [Test]
    [MatrixDataSource]
    public async Task ThreeSwitchesCThatChangeTheirOrderInOneTransactionDoNotThrow(
        [Matrix(0, 1, 2, 3, 4, 5)] int fromOrder,
        [Matrix(0, 1, 2, 3, 4, 5)] int toOrder,
        bool sendsBackward)
    {
        SwitchChain chain = new(SwitchOrders[fromOrder]);
        int[] order = SwitchOrders[toOrder];

        Transaction.RunVoid(() =>
        {
            chain.CellSink.Send(5);
            chain.SelectOrder(order: order, sendsBackward: sendsBackward, cycle: false);
        });

        await chain.AssertOrder(order: order, sink: 5, transactionValue: true);

        chain.CellSink.Send(1000);

        await chain.AssertOrder(order: order, sink: 1000, transactionValue: false);
    }

    // The same change of order, and a function on the last cell then throws. Each switch keeps its
    // place in the previous order.
    [Test]
    [MatrixDataSource]
    public async Task ThreeSwitchesCThatChangeTheirOrderKeepItWhenALaterNodeThrows(
        [Matrix(0, 1, 2, 3, 4, 5)] int fromOrder,
        [Matrix(0, 1, 2, 3, 4, 5)] int toOrder,
        bool sendsBackward)
    {
        int[] previousOrder = SwitchOrders[fromOrder];
        SwitchChain chain = new(previousOrder);
        int[] order = SwitchOrders[toOrder];
        bool throws = false;

        // ReSharper disable once AccessToModifiedClosure - The body of the transaction sets the flag.
        using IListener throwListener = chain.AddedCells[order[2]]
            .Map(v => throws ? throw new InvalidOperationException("map") : v)
            .Listen(static _ => { });

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    throws = true;
                    chain.CellSink.Send(5);
                    chain.SelectOrder(order: order, sendsBackward: sendsBackward, cycle: false);
                }))
            .ThrowsExactly<InvalidOperationException>();

        throws = false;
        chain.Clear();
        chain.CellSink.Send(1000);

        await chain.AssertOrder(order: previousOrder, sink: 1000, transactionValue: false);
    }

    // The first switch of the new order reads the last switch. That is a real cycle. The transaction
    // throws, and each switch keeps its place in the previous order.
    [Test]
    [MatrixDataSource]
    public async Task ThreeSwitchesCThatMakeACycleThrowAndKeepTheirOrder(
        [Matrix(0, 1, 2, 3, 4, 5)] int fromOrder,
        [Matrix(0, 1, 2, 3, 4, 5)] int toOrder,
        bool sendsBackward)
    {
        int[] previousOrder = SwitchOrders[fromOrder];
        SwitchChain chain = new(previousOrder);
        int[] order = SwitchOrders[toOrder];

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    chain.CellSink.Send(5);
                    chain.SelectOrder(order: order, sendsBackward: sendsBackward, cycle: true);
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        chain.Clear();
        chain.CellSink.Send(1000);

        await chain.AssertOrder(order: previousOrder, sink: 1000, transactionValue: false);
    }

    // Only the first switch changes, and it reads the last switch. That is a real cycle, and the path
    // of the cycle goes through the selections of the two other switches. Each of the two stops its
    // selection one time to break the cycle, and selects again. The transaction then throws.
    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    [Arguments(5)]
    public async Task ThreeSwitchesCThatMakeACycleWithOneSendThrowAndKeepTheirOrder(int fromOrder)
    {
        int[] order = SwitchOrders[fromOrder];
        SwitchChain chain = new(order);

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() => chain.SelectCellSinks[order[0]].Send(chain.AddedCells[order[2]]))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        chain.Clear();
        chain.CellSink.Send(1000);

        await chain.AssertOrder(order: order, sink: 1000, transactionValue: false);
    }

    // A switch of streams selects, after the drain, the updates of a switch of cells that reads the
    // switch of streams. That is a real cycle, and the switch of cells consumed nothing. After the
    // drain, no switch stops its selection to break a cycle, thus the link throws.
    [Test]
    public async Task ASwitchSThatSelectsTheUpdatesOfASwitchCThatReadsItThrowsAndKeepsItsStream()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> selectStreamCellSink = Cell.CreateSink<Stream<int>>(streamSink);
        Stream<int> switchedStream = selectStreamCellSink.SwitchS();
        CellSink<Cell<int>> selectCellSink = Cell.CreateSink(switchedStream.Hold(0));
        Cell<int> switchedCell = selectCellSink.SwitchC();
        List<int> values = [];
        using IListener listener = switchedCell.Listen(v => Collect(values: values, value: v));

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() => selectStreamCellSink.Send(switchedCell.Updates()))
            .ThrowsExactly<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        streamSink.Send(5);

        await Assert.That(values).IsEquivalentTo(expected: [0, 5], ordering: CollectionOrdering.Matching);
    }

    // The link of a switch of streams throws, and the switch keeps its stream. In the next
    // transaction, the switch moves to a different stream, and a link of a second switch then throws.
    // The first switch keeps the stream that it had before each transaction. Before, the first throw
    // left the switch with the name of the stream that did not link. The undo of the second
    // transaction then linked that stream, and the switch followed it.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASwitchSWhoseLinkThrewKeepsItsStreamWhenALaterLinkThrows(bool secondSwitchMadeFirst)
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        CellSink<int> selectCellSink = Cell.CreateSink(0);
        CellSink<int> otherSelectCellSink = Cell.CreateSink(0);
        Stream<int>? otherSwitchStream = null;

        if (secondSwitchMadeFirst)
        {
            otherSwitchStream = SelfSwitch(otherSelectCellSink);
        }

#pragma warning disable SF1002 // The cycle is the subject of this test.
        Stream<int> switchStream = Stream.Loop<int>()
            .WithCaptures(loopStream =>
            {
                Stream<int> addedStream = loopStream.Map(static v => v + 1);

                Stream<int> newSwitchStream = selectCellSink
                    .Map(v => v switch { 0 => firstStreamSink, 1 => addedStream, _ => secondStreamSink })
                    .SwitchS();

                return (newSwitchStream, 0);
            })
            .Stream;
#pragma warning restore SF1002 // The cycle is the subject of this test.

        otherSwitchStream ??= SelfSwitch(otherSelectCellSink);
        List<int> values = [];
        using IListener listener = switchStream.Listen(v => Collect(values: values, value: v));
        using IListener otherListener = otherSwitchStream.Listen(static _ => { });

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() => selectCellSink.Send(1)).ThrowsExactly<DependencyCycleException>();

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    selectCellSink.Send(2);
                    otherSelectCellSink.Send(1);
                }))
            .ThrowsExactly<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        values.Clear();
        firstStreamSink.Send(5);
        secondStreamSink.Send(6);

        await Assert.That(values).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);

        // A switch of streams that follows the first sink, or itself with 1 added.
        Stream<int> SelfSwitch(Cell<int> otherSelectCell) =>
#pragma warning disable SF1002 // The cycle is the subject of this test.
            Stream.Loop<int>()
                .WithCaptures(loopStream =>
                {
                    Stream<int> addedStream = loopStream.Map(static v => v + 1);

                    Stream<int> newSwitchStream = otherSelectCell
                        .Map(v => v == 0 ? firstStreamSink : addedStream)
                        .SwitchS();

                    return (newSwitchStream, 0);
                })
                .Stream;
#pragma warning restore SF1002 // The cycle is the subject of this test.
    }

    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the list, which each caller gives.
    private static void Collect(List<int> values, int value)
    {
        values.Add(value);

        if (values.Count > TooManyValues)
        {
            throw new InvalidOperationException("The cycle is live.");
        }
    }

    // Three switches of cells in a chain. Switch i adds 10 to the power i to its value.
    private sealed class SwitchChain
    {
        private readonly List<int>[] values = [[], [], []];

        // ReSharper disable once CollectionNeverQueried.Local - The list keeps the listeners alive.
        private readonly List<IListener> listeners = [];

        public SwitchChain(IEnumerable<int> order)
        {
            Cell<int> previousCell = this.CellSink;

            foreach (int i in order)
            {
                int added = Added(i);
                this.SelectCellSinks[i] = Cell.CreateSink(previousCell);
                this.AddedCells[i] = this.SelectCellSinks[i].SwitchC().Map(v => v + added);
                previousCell = this.AddedCells[i];
            }

            for (int i = 0; i < 3; i++)
            {
                List<int> list = this.values[i];
                this.listeners.Add(this.AddedCells[i].Updates().Listen(v => Collect(values: list, value: v)));
            }
        }

        public CellSink<int> CellSink { get; } = Cell.CreateSink(0);

        public CellSink<Cell<int>>[] SelectCellSinks { get; } = new CellSink<Cell<int>>[3];

        public Cell<int>[] AddedCells { get; } = new Cell<int>[3];

        // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the array, which each caller gives.
        public void SelectOrder(int[] order, bool sendsBackward, bool cycle)
        {
            for (int k = 0; k < 3; k++)
            {
                int position = sendsBackward ? 2 - k : k;

                Cell<int> selectedCell = position > 0
                    ? this.AddedCells[order[position - 1]]
                    : cycle
                        ? this.AddedCells[order[2]]
                        : this.CellSink;

                this.SelectCellSinks[order[position]].Send(selectedCell);
            }
        }

        public void Clear()
        {
            foreach (List<int> list in this.values)
            {
                list.Clear();
            }
        }

        // Each cell has the sum of the sink and of each switch up to it in the order. A transaction
        // gives each cell one value at most.
        public async Task AssertOrder(IEnumerable<int> order, int sink, bool transactionValue)
        {
            int expected = sink;

            foreach (int i in order)
            {
                expected += Added(i);

                await Assert.That(this.AddedCells[i].Sample()).IsEqualTo(expected);

                if (transactionValue)
                {
                    await Assert.That(this.values[i].Count).IsLessThanOrEqualTo(1);
                }
                else
                {
                    await Assert.That(this.values[i]).IsEquivalentTo(expected: [expected], ordering: CollectionOrdering.Matching);
                }

                this.values[i].Clear();
            }
        }

        private static int Added(int i) => i switch { 0 => 1, 1 => 10, _ => 100 };
    }

    // A switch of streams follows the updates of a switch of cells. The switch of cells follows the
    // hold of a stream sink, and can move to the hold of the switch of streams.
    private sealed class SwitchSOverSwitchC
    {
        private readonly CellSink<Cell<int>> cellSelectCellSink;
        private readonly CellSink<Stream<int>> streamSelectCellSink;
        private readonly Cell<int> heldSwitchCell;

        // ReSharper disable once CollectionNeverQueried.Local - The list keeps the listeners alive.
        private readonly List<IListener> listeners = [];

        public SwitchSOverSwitchC()
        {
            this.cellSelectCellSink = Cell.CreateSink(this.StreamSink.Hold(0));
            Cell<int> cellSwitchCell = this.cellSelectCellSink.SwitchC().Map(static v => v + 2);
            this.streamSelectCellSink = Cell.CreateSink(cellSwitchCell.Updates());
            Stream<int> streamSwitchStream = this.streamSelectCellSink.SwitchS().Map(static v => v + 1);
            this.heldSwitchCell = streamSwitchStream.Hold(0);
            this.listeners.Add(streamSwitchStream.Listen(v => Collect(values: this.StreamValues, value: v)));
            this.listeners.Add(cellSwitchCell.Updates().Listen(v => Collect(values: this.CellValues, value: v)));
        }

        public StreamSink<int> StreamSink { get; } = Stream.CreateSink<int>();

        public List<int> StreamValues { get; } = [];

        public List<int> CellValues { get; } = [];

        public void MoveTheSwitchS() => this.streamSelectCellSink.Send(this.StreamSink);

        public void MoveTheSwitchC() => this.cellSelectCellSink.Send(this.heldSwitchCell);

        // The switch of cells follows the stream sink, and the switch of streams follows the switch
        // of cells.
        public async Task AssertNotMoved()
        {
            this.StreamValues.Clear();
            this.CellValues.Clear();
            this.StreamSink.Send(10);

            await Assert.That(this.CellValues).IsEquivalentTo(expected: [12], ordering: CollectionOrdering.Matching);
            await Assert.That(this.StreamValues).IsEquivalentTo(expected: [13], ordering: CollectionOrdering.Matching);
        }
    }
}
