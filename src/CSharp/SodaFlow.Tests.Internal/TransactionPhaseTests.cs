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
}
