using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers the reads that a snapshot of the latest values makes of its
///     behaviors. A behavior in these tests counts its reads.
/// </summary>
public sealed class SnapshotLatestTests
{
    // An update of one behavior alone queues the output, but the stream did not fire. The output
    // clears the captures and sends nothing. Before, it also read each behavior that did not update.
    [Test]
    public async Task AnUpdateOfABehaviorAloneDoesNotReadTheOtherBehaviors()
    {
        Stream<int> stream = new();
        Stream<int> updatesStream = new();
        Behavior<int> firstBehavior = updatesStream.HoldInternal(10);
        CountingBehavior secondBehavior = new(20);
        List<int> @out = [];

        IListener listener =
            stream.SnapshotLatestImpl(
                    firstBehavior: firstBehavior,
                    secondBehavior: secondBehavior,
                    f: static (a, v1, v2) => a + v1 + v2)
                .Listen(@out.Add);

        secondBehavior.Reads = 0;

        Send(stream: updatesStream, a: 11);
        int readsAfterTheUpdate = secondBehavior.Reads;
        Send(stream: stream, a: 1);
        listener.Dispose();

        await Assert.That(readsAfterTheUpdate).IsEqualTo(0);
        await Assert.That(secondBehavior.Reads).IsEqualTo(1);
        await Assert.That(@out).IsEquivalentTo(expected: [32], ordering: CollectionOrdering.Matching);
    }

    private static void Send(Stream<int> stream, int a) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
            {
                state.S.Send(transaction: transaction, a: state.A);
                return UnitInternal.Value;
            },
            state: (S: stream, A: a));

    private sealed class CountingBehavior(in int value) : Behavior<int>(value)
    {
        public int Reads { get; set; }

        internal override int SampleNoTransaction()
        {
            this.Reads++;
            return base.SampleNoTransaction();
        }
    }
}
