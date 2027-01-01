using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers AfterFailureImpl: the work that a failed transaction leaves runs in
///     one new transaction before the lock is free.
/// </summary>
public sealed class AfterFailureTests
{
    // Each item of one failure gets the same transaction, and that transaction is not the failed
    // one.
    [Test]
    public async Task TheWorkOfOneFailureRunsInOneTransaction()
    {
        List<TransactionInternal> seen = [];
        TransactionInternal? failed = null;

        await Assert.That(() =>
                TransactionInternal.Apply<int>((transaction, _) =>
                {
                    failed = transaction;

                    for (int i = 0; i < 3; i++)
                    {
                        TransactionInternal.AfterFailureImpl(new Recorder(seen));
                    }

                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        await Assert.That(seen.Count).IsEqualTo(3);
        await Assert.That(seen[0]).IsNotSameReferenceAs(failed);
        await Assert.That(seen[1]).IsSameReferenceAs(seen[0]);
        await Assert.That(seen[2]).IsSameReferenceAs(seen[0]);
    }

    // The item that throws does not stop the items after it. The caller gets the exception of the
    // body first, then the exception of the item.
    [Test]
    public async Task AnItemThatThrowsDoesNotStopTheItemsAfterIt()
    {
        List<TransactionInternal> seen = [];
        Exception? thrown = null;

        try
        {
            TransactionInternal.Apply<int>((_, _) =>
            {
                TransactionInternal.AfterFailureImpl(new Thrower());
                TransactionInternal.AfterFailureImpl(new Recorder(seen));
                throw new InvalidOperationException("body");
            });
        }
        catch (Exception e)
        {
            thrown = e;
        }

        await Assert.That(seen.Count).IsEqualTo(1);
        await Assert.That(thrown).IsTypeOf<AggregateException>();
        // ReSharper disable once NullableWarningSuppressionIsUsed - The assertion above checks it.
        AggregateException aggregate = (AggregateException)thrown!;
        await Assert.That(aggregate.InnerExceptions.Count).IsEqualTo(2);
        await Assert.That(aggregate.InnerExceptions[0].Message).IsEqualTo("body");
        await Assert.That(aggregate.InnerExceptions[1].Message).IsEqualTo("item");
    }

    // The transaction of a repair can fail in its Close. The discard of that failure can leave work,
    // and that work does not run. Thus, each failure opens one transaction at most. The work must
    // also leave the queue. Otherwise, the next transaction of the process runs it, also one that
    // commits.
    [Test]
    public async Task TheWorkThatAFailedRepairLeavesDoesNotRunInTheNextTransaction()
    {
        List<TransactionInternal> seen = [];
        Exception? thrown = null;

        try
        {
            TransactionInternal.Apply<int>((_, _) =>
            {
                TransactionInternal.AfterFailureImpl(new FailingRepair(new Recorder(seen)));
                throw new InvalidOperationException("body");
            });
        }
        catch (Exception e)
        {
            thrown = e;
        }

        await Assert.That(thrown).IsTypeOf<AggregateException>();
        // ReSharper disable once NullableWarningSuppressionIsUsed - The assertion above checks it.
        AggregateException aggregate = (AggregateException)thrown!;
        await Assert.That(aggregate.InnerExceptions.Count).IsEqualTo(2);
        await Assert.That(aggregate.InnerExceptions[0].Message).IsEqualTo("body");
        await Assert.That(aggregate.InnerExceptions[1].Message).IsEqualTo("repair");
        await Assert.That(seen.Count).IsEqualTo(0);

        TransactionInternal.Apply(static (_, _) => UnitInternal.Value);

        await Assert.That(seen.Count).IsEqualTo(0);
    }

    private sealed class Recorder(in List<TransactionInternal> seen) : IAfterFailure
    {
        private readonly List<TransactionInternal> seen = seen;

        public void AfterFailure(TransactionInternal transaction) => this.seen.Add(transaction);
    }

    private sealed class Thrower : IAfterFailure
    {
        public void AfterFailure(TransactionInternal transaction) => throw new InvalidOperationException("item");
    }

    // A repair whose transaction fails in its Close. The discard of that transaction gives more
    // work to the queue, as the discard of a switch does.
    private sealed class FailingRepair(in IAfterFailure left) : IAfterFailure
    {
        private readonly IAfterFailure left = left;

        public void AfterFailure(TransactionInternal transaction)
        {
            transaction.Last(commit: static () => { }, discard: () => TransactionInternal.AfterFailureImpl(this.left));

            transaction.Prioritized(
                node: new Node<int>(),
                action: static _ => throw new InvalidOperationException("repair"));
        }
    }
}
