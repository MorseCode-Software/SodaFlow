using System;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers the ids that the transactions get. Zero is the id of a transaction
///     that has no id, thus no transaction can get it. A derivation compares ids
///     by size, thus the count must not go back to a smaller value.
/// </summary>
public sealed class TransactionIdSequenceTests
{
    [Test]
    public async Task TheFirstIdsAreOneAndTwo()
    {
        long last = 0;

        long first = TransactionIdSequence.Next(ref last);
        long second = TransactionIdSequence.Next(ref last);

        await Assert.That(first).IsEqualTo(1);
        await Assert.That(second).IsEqualTo(2);
        await Assert.That(last).IsEqualTo(2);
    }

    [Test]
    public async Task TheLargestValueIsAnId()
    {
        long last = long.MaxValue - 1;

        long id = TransactionIdSequence.Next(ref last);

        await Assert.That(id).IsEqualTo(long.MaxValue);
        await Assert.That(last).IsEqualTo(long.MaxValue);
    }

    // The count does not change, thus each call after the last id throws.
    [Test]
    public async Task NoIdComesAfterTheLargestValue()
    {
        long last = long.MaxValue;

        await Assert.That(() => TransactionIdSequence.Next(ref last))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage(TransactionIdSequence.ExhaustedMessage);

        await Assert.That(() => TransactionIdSequence.Next(ref last))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage(TransactionIdSequence.ExhaustedMessage);

        await Assert.That(last).IsEqualTo(long.MaxValue);
    }
}
