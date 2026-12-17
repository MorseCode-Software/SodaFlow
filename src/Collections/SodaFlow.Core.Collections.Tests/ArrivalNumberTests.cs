using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     Covers the arrival numbers that a snapshot gives to new keys. An order by
///     arrival compares them by size, thus the count must not go back to a
///     smaller value.
/// </summary>
public sealed class ArrivalNumberTests
{
    private static CollectionSnapshot<int, string, string> Snapshot(long nextArrival) =>
        new(
            identities: ImmutableDictionary<int, string>.Empty,
            states: ImmutableStateMap<string>.Create(EqualityComparer<int>.Default),
            arrivals: ImmutableDictionary<int, long>.Empty,
            nextArrival: nextArrival);

    [Test]
    public async Task TheLastNumberBeforeTheLargestValueIsAnArrival()
    {
        (ImmutableDictionary<int, long> arrivals, long next) =
            Snapshot(long.MaxValue - 1).WithArrivals(added: [1], removed: []);

        await Assert.That(arrivals[1]).IsEqualTo(long.MaxValue - 1);
        await Assert.That(next).IsEqualTo(long.MaxValue);
    }

    [Test]
    public async Task NoArrivalNumberWrapsToASmallerValue()
    {
        CollectionSnapshot<int, string, string> snapshot = Snapshot(long.MaxValue);

        await Assert.That(() => snapshot.WithArrivals(added: [1], removed: []))
            .ThrowsExactly<OverflowException>();
    }
}
