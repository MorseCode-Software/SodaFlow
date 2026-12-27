using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class AccumBuilderTests
{
    [Test]
    public async Task EachEventOfOneTransactionChangesTheStateInTheOrderOfTheCalls()
    {
        StreamSink<int> addedStreamSink = Stream.CreateSink<int>();
        StreamSink<string> factorsStreamSink = Stream.CreateSink<string>();
        StreamSink<bool> resetsStreamSink = Stream.CreateSink<bool>();

        Cell<int> totalCell =
            Cell.AccumFrom(1)
                .On(stream: addedStreamSink, f: static (added, total) => total + added)
                .On(stream: factorsStreamSink, f: static (factor, total) => total * factor.Length)
                .On(stream: resetsStreamSink, f: static (_, _) => 0)
                .ToCell();

        List<int> values = [];

        using IListener listener = totalCell.Listen(values.Add);

        // (1 + 2) * 10. The sends are in the opposite order.
        Transaction.RunVoid(() =>
        {
            factorsStreamSink.Send("0123456789");
            addedStreamSink.Send(2);
        });

        addedStreamSink.Send(1);
        resetsStreamSink.Send(true);

        await Assert.That(values).IsEquivalentTo(expected: [1, 30, 31, 0], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ManyTransactionsAgreeWithAFoldOfTheEvents()
    {
        Random random = new(8086);
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        StreamSink<int> thirdStreamSink = Stream.CreateSink<int>();

        Cell<int> cell =
            Cell.AccumFrom(0)
                .On(stream: firstStreamSink, f: First)
                .On(stream: secondStreamSink, f: Second)
                .On(stream: thirdStreamSink, f: Third)
                .ToCell();

        int updates = 0;
        int expectedUpdates = 1;
        int state = 0;

        using IListener listener = cell.Listen(_ => updates++);

        for (int i = 0; i < 1000; i++)
        {
            int fires = random.Next(8);
            int value = random.Next(100);

            Transaction.RunVoid(() =>
            {
                Send(streamSink: thirdStreamSink, bit: 4);
                Send(streamSink: firstStreamSink, bit: 1);
                Send(streamSink: secondStreamSink, bit: 2);
            });

            state = (fires & 1) != 0 ? First(value: value, state: state) : state;
            state = (fires & 2) != 0 ? Second(value: value, state: state) : state;
            state = (fires & 4) != 0 ? Third(value: value, state: state) : state;
            expectedUpdates += fires != 0 ? 1 : 0;

            await Assert.That(cell.Sample()).IsEqualTo(state);

            continue;

            void Send(StreamSink<int> streamSink, int bit)
            {
                if ((fires & bit) != 0)
                {
                    streamSink.Send(value);
                }
            }
        }

        await Assert.That(updates).IsEqualTo(expectedUpdates);

        return;

        static int First(int value, int state) => unchecked(state * 31 + value);
        static int Second(int value, int state) => state ^ value;
        static int Third(int value, int state) => unchecked(state - 7 * value);
    }

    // The initial state comes from the loop, and is not available in the block.
    [Test]
    public async Task ALazyInitialStateCanComeFromALoop()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        (Cell<int> startCell, Cell<int> totalCell) =
            Cell.Loop<int>()
                .WithCaptures(startCellLoop =>
                    (Cell: Cell.Constant(5), Captures:
                        Cell.AccumFromLazy(startCellLoop.SampleLazy())
                            .On(stream: streamSink, f: static (value, total) => total + value)
                            .ToCell()));

        streamSink.Send(2);

        await Assert.That(startCell.Sample()).IsEqualTo(5);
        await Assert.That(totalCell.Sample()).IsEqualTo(7);
    }

    [Test]
    public async Task ABuilderDoesNotChange()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        AccumBuilder<int> builder = Cell.AccumFrom(0).On(stream: streamSink, f: static (value, total) => total + value);
        Cell<int> twoTimesCell = builder.On(stream: streamSink, f: static (value, total) => total + value).ToCell();
        Cell<int> oneTimeCell = builder.ToCell();

        streamSink.Send(3);

        await Assert.That(oneTimeCell.Sample()).IsEqualTo(3);
        await Assert.That(twoTimesCell.Sample()).IsEqualTo(6);
    }

    [Test]
    public async Task ABuilderWithNoStreamGivesTheInitialState() =>
        await Assert.That(Cell.AccumFrom(4).ToCell().Sample()).IsEqualTo(4);

    // The transaction fails, and the state stays as it was.
    [Test]
    public async Task AFunctionThatThrowsLeavesTheState()
    {
        StreamSink<int> addedStreamSink = Stream.CreateSink<int>();
        StreamSink<int> failedStreamSink = Stream.CreateSink<int>();

        Cell<int> cell =
            Cell.AccumFrom(0)
                .On(stream: addedStreamSink, f: static (added, total) => total + added)
                .On(stream: failedStreamSink, f: static int (_, _) => throw new InvalidOperationException("step"))
                .ToCell();

        using IListener listener = cell.Listen(static _ => { });

        addedStreamSink.Send(1);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    addedStreamSink.Send(10);
                    failedStreamSink.Send(0);
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("step");

        addedStreamSink.Send(2);

        await Assert.That(cell.Sample()).IsEqualTo(3);
    }
}
