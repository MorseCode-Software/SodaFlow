using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     An item has value equality over its two parts. Thus, a calm cell of an
///     item and an assertion on an item compare the parts, and not the
///     references.
/// </summary>
public sealed class ItemTests
{
    [Test]
    public async Task TwoItemsWithEqualPartsAreEqualAndHaveTheSameHashCode()
    {
        Item<ItemIdentity, ItemState> first = TestUtil.Item(number: 1, name: "one", score: 10);
        Item<ItemIdentity, ItemState> second = TestUtil.Item(number: 1, name: "one", score: 10);

        await Assert.That(ReferenceEquals(objA: first, objB: second)).IsFalse();
        await Assert.That(first.Equals(second)).IsTrue();
        await Assert.That(first.Equals((object)second)).IsTrue();
        await Assert.That(first == second).IsTrue();
        await Assert.That(first != second).IsFalse();
        await Assert.That(first.GetHashCode()).IsEqualTo(second.GetHashCode());
        await Assert.That(EqualityComparer<Item<ItemIdentity, ItemState>>.Default.Equals(x: first, y: second)).IsTrue();
    }

    [Test]
    public async Task TwoItemsWithADifferentPartAreNotEqual()
    {
        Item<ItemIdentity, ItemState> item = TestUtil.Item(number: 1, name: "one", score: 10);

        await Assert.That(item == TestUtil.Item(number: 1, name: "one", score: 11)).IsFalse();
        await Assert.That(item == TestUtil.Item(number: 2, name: "one", score: 10)).IsFalse();
        await Assert.That(item.Equals(null)).IsFalse();
    }

    [Test]
    public async Task ToStringShowsTheTwoParts()
    {
        Item<ItemIdentity, ItemState> item = TestUtil.Item(number: 1, name: "one", score: 10);

        await Assert.That(item.ToString())
            .IsEqualTo(
                "Item { Identity = ItemIdentity { Number = 1, Code = C1 }, State = ItemState { Name = one, Score = 10 } }");
    }

    [Test]
    public async Task DeconstructGivesTheTwoParts()
    {
        (ItemIdentity identity, ItemState state) = TestUtil.Item(number: 1, name: "one", score: 10);

        await Assert.That(identity).IsEqualTo(new ItemIdentity(Number: 1, Code: "C1"));
        await Assert.That(state).IsEqualTo(new ItemState(Name: "one", Score: 10));
    }
}
