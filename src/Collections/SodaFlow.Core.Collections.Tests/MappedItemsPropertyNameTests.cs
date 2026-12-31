using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

#pragma warning disable CS0618 // These tests read the previous names on purpose.

namespace SodaFlow.Collections.Tests;

// Items is the name before 6.2.0, and it forwards to ItemsCell. The test fails when Items gives a
// cell of its own, such as one from a Map of ItemsCell.
public sealed class MappedItemsPropertyNameTests
{
    [Test]
    public async Task ItemsIsTheCellOfItemsCell()
    {
        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: [TestUtil.Item(number: 1, name: "one", score: 10)],
                Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>());

        using MappedItems<string> mapped =
            CollectionViewUtility.MapImpl(
                collection: collection,
                project: static key => $"row {key}",
                retainedBeyondTheView: MappedItems.DefaultRetainedBeyondTheView,
                onEvicted: null);

        await Assert.That(ReferenceEquals(objA: mapped.Items, objB: mapped.ItemsCell)).IsTrue();
    }
}
