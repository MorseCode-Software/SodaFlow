using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

/// <summary>
///     The order of the deferred work of one transaction. In the specification, the
///     item with the position i of a split in the transaction at the time t is at
///     the time [t, i]. The children of a time come after it, and before its next
///     sibling. A posted action is a new transaction, thus it comes after each of
///     them.
/// </summary>
public sealed class DeferredWorkOrderTests
{
    // Each item of a split is a time of its own, and a defer of an item is a time after it. Thus,
    // an accumulator below a defer of a split sees each item, one at a time. Before, the defers of
    // one split went into one transaction, and the last of them won.
    [Test]
    public async Task AnAccumulatorBelowADeferOfASplitSeesEachItem()
    {
        StreamSink<List<int>> ordersStreamSink = Stream.CreateSink<List<int>>();

        Cell<int> totalCell =
            Operational.Defer(Operational.Split<int, List<int>>(ordersStreamSink))
                .Accum(initialState: 0, f: static (v, total) => total + v);

        List<int> seen = [];
        using IListener listener = totalCell.Listen(seen.Add);

        ordersStreamSink.Send([1, 2, 3, 4]);

        await Assert.That(seen).IsEquivalentTo(expected: [0, 1, 3, 6, 10], ordering: CollectionOrdering.Matching);
    }

    // The items of an inner list come before the next item of the outer list. Before, the drain
    // ran the first item of each inner list in one transaction, then the second, and so on.
    [Test]
    public async Task TheItemsOfASplitOfASplitComeInTheSequenceOfTheLists()
    {
        StreamSink<List<List<int>>> batchesStreamSink = Stream.CreateSink<List<List<int>>>();

        Stream<int> itemsStream =
            Operational.Split<int, List<int>>(Operational.Split<List<int>, List<List<int>>>(batchesStreamSink));

        Cell<int> totalCell = itemsStream.Accum(initialState: 0, f: static (v, total) => total + v);
        List<int> seen = [];
        List<int> totals = [];
        using IListener listener = itemsStream.Listen(seen.Add);
        using IListener totalListener = totalCell.Listen(totals.Add);

        batchesStreamSink.Send([[1, 2, 3], [10, 20], [100]]);

        await Assert.That(seen).IsEquivalentTo(expected: [1, 2, 3, 10, 20, 100], ordering: CollectionOrdering.Matching);

        await Assert.That(totals)
            .IsEquivalentTo(expected: [0, 1, 3, 6, 16, 36, 136], ordering: CollectionOrdering.Matching);
    }

    // A defer of an item is a child of that item, thus it comes before the next item. No two of
    // the four values are at one time, and the merge does not combine any of them.
    [Test]
    public async Task ADeferOfAnItemComesBeforeTheNextItem()
    {
        StreamSink<List<int>> pairStreamSink = Stream.CreateSink<List<int>>();
        Stream<int> itemsStream = Operational.Split<int, List<int>>(pairStreamSink);
        List<int> seen = [];

        using IListener listener =
            itemsStream.Merge(stream2: Operational.Defer(itemsStream), f: static (a, b) => a * 100 + b)
                .Listen(seen.Add);

        pairStreamSink.Send([5, 6]);

        await Assert.That(seen).IsEquivalentTo(expected: [5, 5, 6, 6], ordering: CollectionOrdering.Matching);
    }

    // A chain of defers below an item comes before the next item.
    [Test]
    public async Task AChainOfDefersBelowAnItemComesBeforeTheNextItem()
    {
        StreamSink<List<int>> startsStreamSink = Stream.CreateSink<List<int>>();
        Stream<int> itemsStream = Operational.Split<int, List<int>>(startsStreamSink);
        List<string> seen = [];

        // Each value above zero comes back one less, in a transaction of its own.
        Stream<int> stepsStream =
            Stream.Loop<int>()
                .WithoutCaptures(back =>
                    Operational.Defer(itemsStream.OrElse(back).Filter(static v => v > 0).Map(static v => v - 1)));

        using IListener itemsListener = itemsStream.Listen(v => seen.Add("item " + v));
        using IListener stepsListener = stepsStream.Listen(v => seen.Add("step " + v));

        startsStreamSink.Send([3, -1]);

        await Assert.That(seen)
            .IsEquivalentTo(
                expected: ["item 3", "step 2", "step 1", "step 0", "item -1"],
                ordering: CollectionOrdering.Matching);
    }

    // A post is a new transaction. Thus, a post from a listener of the list runs after the items
    // of the list. Before, it ran first.
    [Test]
    public async Task APostFromTheTransactionOfASplitRunsAfterTheItems()
    {
        StreamSink<List<int>> batchStreamSink = Stream.CreateSink<List<int>>();
        List<string> seen = [];
        using IListener batchListener = batchStreamSink.Listen(_ => Transaction.Post(() => seen.Add("post")));

        using IListener itemsListener =
            Operational.Split<int, List<int>>(batchStreamSink).Listen(v => seen.Add("item " + v));

        batchStreamSink.Send([1, 2, 3]);

        await Assert.That(seen)
            .IsEquivalentTo(expected: ["item 1", "item 2", "item 3", "post"], ordering: CollectionOrdering.Matching);
    }

    // A post from an item of the outer split runs after each item of the inner splits. Before, it
    // ran before the inner items.
    [Test]
    public async Task APostFromAnItemRunsAfterTheLastItem()
    {
        StreamSink<List<List<int>>> batchesStreamSink = Stream.CreateSink<List<List<int>>>();
        Stream<List<int>> listsStream = Operational.Split<List<int>, List<List<int>>>(batchesStreamSink);
        List<string> seen = [];
        using IListener listsListener = listsStream.Listen(l => Transaction.Post(() => seen.Add("post " + l[0])));

        using IListener itemsListener =
            Operational.Split<int, List<int>>(listsStream).Listen(v => seen.Add("item " + v));

        batchesStreamSink.Send([[1, 2], [3]]);

        await Assert.That(seen)
            .IsEquivalentTo(
                expected: ["item 1", "item 2", "item 3", "post 1", "post 3"],
                ordering: CollectionOrdering.Matching);
    }

    // Each post is a time of its own, thus its items come before the next post. Before, the items
    // of the two posts at one position shared a transaction.
    [Test]
    public async Task TheItemsOfAPostComeBeforeTheNextPost()
    {
        StreamSink<List<int>> batchStreamSink = Stream.CreateSink<List<int>>();
        List<int> seen = [];
        using IListener listener = Operational.Split<int, List<int>>(batchStreamSink).Listen(seen.Add);

        Transaction.RunVoid(() =>
        {
            Transaction.Post(() => batchStreamSink.Send([1, 2]));
            Transaction.Post(() => batchStreamSink.Send([3, 4]));
        });

        await Assert.That(seen).IsEquivalentTo(expected: [1, 2, 3, 4], ordering: CollectionOrdering.Matching);
    }
}
