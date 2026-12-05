using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers the keep-alive set that a stream with more than one input gets from
///     the sets of its inputs. A set opens an input only when that input is a
///     small fan-out. An input that holds each member of the other input is the
///     result.
/// </summary>
/// <remarks>
///     Before, each set was one flat list of each member of each input. A chain
///     that added one root at each step then copied and kept a list of each root
///     before it, at each step.
/// </remarks>
public sealed class KeepListenersAliveCombineTests
{
    private const int Limit = KeepListenersAliveInternal.LargestOpenedFanOut;

    private static IKeepListenersAlive[] Roots(int count) =>
        [.. Enumerable.Range(start: 0, count: count).Select(static IKeepListenersAlive (_) => new KeepListenersAliveImplementation())];

    private static IKeepListenersAlive[] Members(IKeepListenersAlive set) => ((FanOutKeepListenersAlive)set).Members;

    // The roots that a walk from the set finds, and the answer of that walk for one more set.
    private static (List<KeepListenersAliveImplementation> Roots, bool Reached) Walked(
        IKeepListenersAlive start,
        IKeepListenersAlive other)
    {
        lock (KeepListenersAliveInternal.Lock)
        {
            Walk walk = Walk.From(start);

            try
            {
                return ([.. walk.Roots], walk.Reached(other));
            }
            finally
            {
                walk.Clear();
            }
        }
    }

    [Test]
    public async Task TwoRootsGiveASetOfTheTwo()
    {
        IKeepListenersAlive[] roots = Roots(2);

        IKeepListenersAlive set = KeepListenersAliveInternal.Combine(first: roots[0], second: roots[1]);

        await Assert.That(Members(set)).IsEquivalentTo(expected: roots, ordering: CollectionOrdering.Matching);
        await Assert.That(KeepListenersAliveInternal.Combine(first: roots[0], second: roots[0])).IsSameReferenceAs(roots[0]);
    }

    // A lift of a cell with one of its own roots adds nothing. The set of the cell is then the set
    // of the lift, thus a chain of lifts over the same roots holds one set.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASetAndARootThatItHoldsGiveThatSet(bool rootFirst)
    {
        IKeepListenersAlive[] roots = Roots(3);
        IKeepListenersAlive set = KeepListenersAliveInternal.Combine(roots);

        IKeepListenersAlive combined =
            rootFirst
                ? KeepListenersAliveInternal.Combine(first: roots[1], second: set)
                : KeepListenersAliveInternal.Combine(first: set, second: roots[1]);

        await Assert.That(combined).IsSameReferenceAs(set);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TwoSetsOfWhichOneHoldsTheOtherGiveTheLargerSet(bool smallerFirst)
    {
        IKeepListenersAlive[] roots = Roots(4);
        IKeepListenersAlive larger = KeepListenersAliveInternal.Combine(roots);
        IKeepListenersAlive smaller = KeepListenersAliveInternal.Combine(first: roots[2], second: roots[1]);

        IKeepListenersAlive combined =
            smallerFirst
                ? KeepListenersAliveInternal.Combine(first: smaller, second: larger)
                : KeepListenersAliveInternal.Combine(first: larger, second: smaller);

        await Assert.That(combined).IsSameReferenceAs(larger);
    }

    [Test]
    public async Task TwoSetsThatShareAMemberGiveEachMemberOneTime()
    {
        IKeepListenersAlive[] roots = Roots(3);
        IKeepListenersAlive first = KeepListenersAliveInternal.Combine(first: roots[0], second: roots[1]);
        IKeepListenersAlive second = KeepListenersAliveInternal.Combine(first: roots[1], second: roots[2]);

        IKeepListenersAlive combined = KeepListenersAliveInternal.Combine(first: first, second: second);

        await Assert.That(Members(combined)).IsEquivalentTo(expected: roots, ordering: CollectionOrdering.Matching);
    }

    // Combine marks each missing member of the second input with one bit of a ulong. Two fan-outs
    // at the limit that share half their members use the high bits.
    [Test]
    public async Task TwoFanOutsAtTheLimitThatShareHalfGiveEachMemberOneTime()
    {
        IKeepListenersAlive[] roots = Roots(Limit + Limit / 2);
        IKeepListenersAlive first = KeepListenersAliveInternal.Combine([.. roots.Take(Limit)]);
        IKeepListenersAlive second = KeepListenersAliveInternal.Combine([.. roots.Skip(Limit / 2)]);

        IKeepListenersAlive combined = KeepListenersAliveInternal.Combine(first: first, second: second);

        await Assert.That(Members(combined)).IsEquivalentTo(expected: roots, ordering: CollectionOrdering.Matching);
    }

    // The two sides of the limit. A fan-out at the limit opens, and the new set holds its members.
    // A fan-out with one more member goes in as one member.
    [Test]
    [Arguments(0, false)]
    [Arguments(0, true)]
    [Arguments(1, false)]
    [Arguments(1, true)]
    public async Task AFanOutOpensOnlyUpToTheLimit(int overTheLimit, bool fanOutFirst)
    {
        IKeepListenersAlive[] roots = Roots(Limit + overTheLimit);
        IKeepListenersAlive fanOut = KeepListenersAliveInternal.Combine(roots);
        IKeepListenersAlive added = new KeepListenersAliveImplementation();

        IKeepListenersAlive combined =
            fanOutFirst
                ? KeepListenersAliveInternal.Combine(first: fanOut, second: added)
                : KeepListenersAliveInternal.Combine(first: added, second: fanOut);

        IKeepListenersAlive[] expected =
            overTheLimit == 0
                ? fanOutFirst ? [.. roots, added] : [added, .. roots]
                : fanOutFirst ? [fanOut, added] : [added, fanOut];

        (List<KeepListenersAliveImplementation> found, bool reachedTheFanOut) = Walked(start: combined, other: fanOut);

        await Assert.That(Members(combined)).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
        await Assert.That(reachedTheFanOut).IsEqualTo(overTheLimit == 1);
        await Assert.That(found).IsEquivalentTo(expected: [.. roots, added], ordering: CollectionOrdering.Any);
    }

    // A set does not search a member that it did not open. Thus, a root of that member goes in
    // again, and a walk finds each root one time.
    [Test]
    public async Task ARootOfALargeMemberGoesInAgainAndAWalkFindsItOneTime()
    {
        IKeepListenersAlive[] roots = Roots(Limit + 1);
        IKeepListenersAlive large = KeepListenersAliveInternal.Combine(roots);

        IKeepListenersAlive combined = KeepListenersAliveInternal.Combine(first: large, second: roots[0]);

        (List<KeepListenersAliveImplementation> found, bool _) = Walked(start: combined, other: large);

        await Assert.That(Members(combined)).IsEquivalentTo(expected: [large, roots[0]], ordering: CollectionOrdering.Matching);
        await Assert.That(found).IsEquivalentTo(expected: roots, ordering: CollectionOrdering.Any);
    }

    // The defect: a chain that adds one root at each step. Each set must stay small, or step n
    // copies and keeps n members.
    [Test]
    public async Task AChainThatAddsARootAtEachStepKeepsEachSetSmall()
    {
        IKeepListenersAlive[] roots = Roots(1000);
        IKeepListenersAlive set = roots[0];
        int largest = 0;

        for (int index = 1; index < roots.Length; index++)
        {
            set = KeepListenersAliveInternal.Combine(first: set, second: roots[index]);
            largest = System.Math.Max(val1: largest, val2: Members(set).Length);
        }

        (List<KeepListenersAliveImplementation> found, bool _) = Walked(start: set, other: set);

        await Assert.That(largest).IsLessThanOrEqualTo(Limit + 1);
        await Assert.That(found).IsEquivalentTo(expected: roots, ordering: CollectionOrdering.Any);
    }

    [Test]
    public async Task AChainOverAFewRootsHoldsOneSetAfterEachRootIsIn()
    {
        IKeepListenersAlive[] roots = Roots(5);
        IKeepListenersAlive set = roots[0];
        HashSet<IKeepListenersAlive> sets = [];

        for (int step = 1; step <= 200; step++)
        {
            set = KeepListenersAliveInternal.Combine(first: set, second: roots[step % roots.Length]);
            sets.Add(set);
        }

        // One set for each of the four roots that the chain adds, and no set after them.
        await Assert.That(sets.Count).IsEqualTo(4);
        await Assert.That(Members(set)).IsEquivalentTo(expected: roots, ordering: CollectionOrdering.Any);
    }

    // The method for more than two inputs, with few inputs and with many inputs. Each input
    // comes two times, and the set holds it one time, in the sequence of the inputs.
    [Test]
    [Arguments(5)]
    [Arguments(40)]
    public async Task InputsThatComeTwoTimesGoInOneTime(int count)
    {
        IKeepListenersAlive[] roots = Roots(count);

        IKeepListenersAlive set = KeepListenersAliveInternal.Combine([.. roots, .. roots]);

        await Assert.That(Members(set)).IsEquivalentTo(expected: roots, ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheFormForMoreInputsOpensASmallFanOutAndKeepsALargeOne()
    {
        IKeepListenersAlive[] few = Roots(3);
        IKeepListenersAlive[] many = Roots(Limit + 1);
        IKeepListenersAlive small = KeepListenersAliveInternal.Combine(few);
        IKeepListenersAlive large = KeepListenersAliveInternal.Combine(many);
        IKeepListenersAlive added = new KeepListenersAliveImplementation();

        IKeepListenersAlive set = KeepListenersAliveInternal.Combine(small, large, added, few[0]);

        await Assert.That(Members(set)).IsEquivalentTo(expected: [.. few, large, added], ordering: CollectionOrdering.Matching);
        await Assert.That(KeepListenersAliveInternal.Combine(added)).IsSameReferenceAs(added);
    }
}
