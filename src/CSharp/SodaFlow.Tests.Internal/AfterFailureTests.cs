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

    private sealed class Recorder(in List<TransactionInternal> seen) : IAfterFailure
    {
        private readonly List<TransactionInternal> seen = seen;

        public void AfterFailure(TransactionInternal transaction) => this.seen.Add(transaction);
    }

    private sealed class Thrower : IAfterFailure
    {
        public void AfterFailure(TransactionInternal transaction) => throw new InvalidOperationException("item");
    }
}
