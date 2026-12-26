using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers InDrain and RefusesSend in each phase of a transaction (B160).
/// </summary>
public sealed class TransactionPhaseTests
{
    // InDrain is true only in the drain. A send throws in a callback and from the drain on. The
    // combine function of a sink runs before the drain, with the sends of the body. A posted action
    // runs after the last phase, and reads the transaction that posted it. Before, the phase went
    // back to the drain after the last phase, thus InDrain was true there.
    [Test]
    public async Task EachPhaseGivesInDrainAndRefusesSend()
    {
        List<string> seen = [];

        StreamSink<int> streamSink = Stream.CreateSink<int>(coalesce: (a, b) =>
        {
            RecordTheCurrent("combine");

            return a + b;
        });

        Cell<int> liftCell = streamSink.Hold(0).Lift(cell2: Cell.Constant(0), f: (a, _) =>
        {
            if (a != 0)
            {
                RecordTheCurrent("lift");
            }

            return a;
        });

        using IListener listener = liftCell.Listen(static _ => { });

        TransactionInternal.Apply(code: (transaction, _) =>
        {
            Record(where: "body", transaction: transaction);
            streamSink.Send(1);
            streamSink.Send(2);
            transaction.Last(() => Record(where: "last", transaction: transaction));
            TransactionInternal.PostImpl(() => Record(where: "after the last phase", transaction: transaction));

            return 0;
        });

        await Assert.That(seen)
            .IsEquivalentTo(
                expected:
                [
                    "body: drain False, refuses False",
                    "combine: drain False, refuses False",
                    "lift: drain True, refuses True",
                    "last: drain False, refuses True",
                    "after the last phase: drain False, refuses True"
                ],
                ordering: CollectionOrdering.Matching);

        return;

        void Record(string where, TransactionInternal transaction) =>
            seen.Add($"{where}: drain {transaction.InDrain}, refuses {transaction.RefusesSend}");

        void RecordTheCurrent(string where) =>
            TransactionInternal.Apply(code: (transaction, _) =>
            {
                Record(where: where, transaction: transaction);

                return 0;
            });
    }

    // The work of a discard can read a cell for the first time. The read gives the value, and the
    // caller gets only the throw of the body. The phase after the last phase is not the last phase.
    // The body builds the cells, thus no sample phase forces their first values before the discard.
    [Test]
    public async Task ADiscardThatForcesTheFirstValueOfACellGivesTheValue()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(3);
        int? heldRead = null;
        int? mappedRead = null;
        Exception? actual = null;

        try
        {
            TransactionInternal.Apply<int>(code: (transaction, _) =>
            {
                Cell<int> heldCell = Stream.Never<int>().HoldLazy(sourceCellSink.SampleLazy().Map(static v => v * 10));
                Cell<int> mappedCell = sourceCellSink.Map(static v => v * 100);

                transaction.Last(
                    commit: static () =>
                    {
                    },
                    discard: () =>
                    {
                        heldRead = heldCell.Sample();
                        mappedRead = mappedCell.Sample();
                    });

                throw new InvalidOperationException("The body fails.");
            });
        }
        catch (Exception e)
        {
            actual = e;
        }

        await Assert.That(actual?.Message).IsEqualTo("The body fails.");
        await Assert.That(heldRead).IsEqualTo(30);
        await Assert.That(mappedRead).IsEqualTo(300);
    }

    // A send in a discard throws with the message of the last phase, because no drain follows.
    [Test]
    public async Task ASendInADiscardThrowsWithTheMessageOfTheLastPhase()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        string? message = null;

        try
        {
            TransactionInternal.Apply<int>(code: (transaction, _) =>
            {
                transaction.Last(
                    commit: static () =>
                    {
                    },
                    discard: () =>
                    {
                        try
                        {
                            streamSink.Send(1);
                        }
                        catch (InvalidOperationException e)
                        {
                            message = e.Message;
                        }
                    });

                throw new InvalidOperationException("The body fails.");
            });
        }
        catch (InvalidOperationException)
        {
        }

        await Assert.That(message).IsEqualTo(TransactionInternal.LastPhaseReadsNoValue);
    }
}
