using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

/// <summary>
///     Covers a send from the function of an operator that runs in the drain of the transaction
///     (B160).
/// </summary>
public sealed class SendInAFunctionTests
{
    // The operators whose function runs in the drain. Map and Snapshot count a callback, and the
    // others did not before the fix.
    public enum Operator
    {
        Map,
        Snapshot,
        Lift,
        Apply,
        Merge,
        MergeOfAList,
        SnapshotLatest
    }

    // A send from the function throws at the call. The body sent to a cell, to a Defer, to a
    // Split, and posted an action. Each of them rolls back. Before, the send went into the queue
    // after its step ran. The transaction committed its values, and the check after the last
    // actions then failed it.
    [Test]
    [Arguments(Operator.Map)]
    [Arguments(Operator.Snapshot)]
    [Arguments(Operator.Lift)]
    [Arguments(Operator.Apply)]
    [Arguments(Operator.Merge)]
    [Arguments(Operator.MergeOfAList)]
    [Arguments(Operator.SnapshotLatest)]
    public async Task ASendFromTheFunctionThrowsAndTheTransactionRollsBack(Operator @operator)
    {
        CellSink<int> valueCellSink = Cell.CreateSink(0);
        StreamSink<int> triggerStreamSink = Stream.CreateSink<int>();
        StreamSink<List<int>> listStreamSink = Stream.CreateSink<List<int>>();
        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();
        Cell<int> triggerCell = triggerStreamSink.Hold(0);

        List<int> deferred = [];
        List<int> split = [];
        List<int> others = [];
        List<int> outputs = [];
        int posted = 0;

        Stream<int> outputStream = Build(
            @operator: @operator,
            triggerStreamSink: triggerStreamSink,
            triggerCell: triggerCell,
            f: SendOnOne);

        using IListener outputListener = outputStream.Listen(outputs.Add);
        using IListener deferListener = Operational.Defer(triggerStreamSink).Listen(deferred.Add);
        using IListener splitListener = Operational.Split<int, List<int>>(listStreamSink).Listen(split.Add);
        using IListener otherListener = otherStreamSink.Listen(others.Add);

        InvalidOperationException? actual = null;

        try
        {
            Transaction.RunVoid(() =>
            {
                valueCellSink.Send(5);
                listStreamSink.Send([7, 8]);
                Transaction.Post(() => posted++);
                triggerStreamSink.Send(1);
            });
        }
        catch (InvalidOperationException e)
        {
            actual = e;
        }

        await Assert.That(actual?.Message).StartsWith("Send may not be called inside a callback");
        await Assert.That(valueCellSink.Sample()).IsEqualTo(0);
        await Assert.That(triggerCell.Sample()).IsEqualTo(0);
        await Assert.That(deferred).IsEmpty();
        await Assert.That(split).IsEmpty();
        await Assert.That(posted).IsEqualTo(0);
        await Assert.That(others).IsEmpty();
        await Assert.That(outputs).IsEmpty();

        // The graph runs the next transaction.
        triggerStreamSink.Send(2);

        await Assert.That(outputs.Count).IsEqualTo(1);
        await Assert.That(deferred).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
        await Assert.That(triggerCell.Sample()).IsEqualTo(2);

        return;

        int SendOnOne(int value)
        {
            if (value == 1)
            {
                otherStreamSink.Send(value);
            }

            return value;
        }
    }

    // The function that combines two sends to one sink runs before the drain, with the sends of
    // the body. A send from it joins those sends, and fires in the same transaction.
    [Test]
    public async Task ASendFromTheCombineFunctionOfASinkFiresInTheSameTransaction()
    {
        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();

        StreamSink<int> streamSink = Stream.CreateSink<int>(coalesce: (a, b) =>
        {
            otherStreamSink.Send(a + b);

            return a + b;
        });

        List<int> sums = [];
        List<int> others = [];
        using IListener listener = streamSink.Listen(sums.Add);
        using IListener otherListener = otherStreamSink.Listen(others.Add);

        Transaction.RunVoid(() =>
        {
            streamSink.Send(1);
            streamSink.Send(2);
        });

        await Assert.That(sums).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
        await Assert.That(others).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
    }

    private static Stream<int> Build(
        Operator @operator,
        Stream<int> triggerStreamSink,
        Cell<int> triggerCell,
        Func<int, int> f) =>
        @operator switch
        {
            Operator.Map => triggerStreamSink.Map(f),
            Operator.Snapshot => triggerStreamSink.Snapshot(cell: Cell.Constant(0), f: (a, _) => f(a)),
            Operator.Lift => Operational.Updates(triggerCell.Lift(cell2: Cell.Constant(0), f: (a, _) => f(a))),
            Operator.Apply => Operational.Updates(triggerCell.Apply(Cell.Constant(f))),
            Operator.Merge => triggerStreamSink.Merge(stream2: triggerStreamSink.Map(static v => v), f: (a, _) => f(a)),
            Operator.MergeOfAList =>
                new[] { triggerStreamSink, triggerStreamSink.Map(static v => v) }.Merge((a, _) => f(a)),
            Operator.SnapshotLatest =>
                triggerStreamSink.SnapshotLatest(cell: Cell.Constant(0), f: (a, _) => f(a)),
            _ => throw new ArgumentOutOfRangeException(
                paramName: nameof(@operator),
                actualValue: @operator,
                message: null)
        };
}
