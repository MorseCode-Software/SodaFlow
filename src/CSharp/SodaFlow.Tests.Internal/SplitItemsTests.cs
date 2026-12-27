using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

public sealed class SplitItemsTests
{
#if NET
    private static readonly int[] OneItem = [1];
#endif

    // One object holds the items of one firing of a split, and each entry of the queue refers to it.
    // Before, each item had a closure and a delegate of its own. The last action runs after the
    // split fired and before the drain, thus it reads the entries of the split.
    [Test]
    public async Task TheItemsOfOneFiringOfASplitShareOneObject()
    {
        StreamSink<int[]> itemsStreamSink = Stream.CreateSink<int[]>();
        using IListener listener = Operational.Split<int, int[]>(itemsStreamSink).Listen(static _ => { });
        List<object?> items = [];

        Transaction.RunVoid(() =>
        {
            itemsStreamSink.Send([1, 2, 3]);

            TransactionInternal transaction = TransactionInternal.CurrentTransaction();

            transaction.Last(() => items.AddRange(ItemsOfTheEntries(transaction)));
        });

        await Assert.That(items.Count).IsEqualTo(3);
        await Assert.That(items[0]).IsNotNull();
        await Assert.That(items.Distinct().Count()).IsEqualTo(1);
    }

#if NET
    // A defer is one node, and its firing allocates one object. Before, it was a map to an array and
    // then a split, and a defer cost more than a split of one item.
    [Test]
    public async Task ADeferAllocatesNoMoreThanASplitOfOneItem()
    {
        long deferBytes = BytesForEachSend(build: static stream => Operational.Defer(stream), value: 1);

        long splitBytes =
            BytesForEachSend(build: static stream => Operational.Split<int, int[]>(stream), value: OneItem);

        await Assert.That(deferBytes).IsLessThanOrEqualTo(splitBytes);
    }

    private static long BytesForEachSend<TIn, TOut>(Func<Stream<TIn>, Stream<TOut>> build, TIn value)
    {
        const int sends = 1000;
        StreamSink<TIn> streamSink = Stream.CreateSink<TIn>();

        using IListener listener = build(streamSink).Listen(static _ => { });

        // The first sends make the spare queues of the transaction and compile the code.
        for (int i = 0; i < sends; i++)
        {
            streamSink.Send(value);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < sends; i++)
        {
            streamSink.Send(value);
        }

        return (GC.GetAllocatedBytesForCurrentThread() - before) / sends;
    }
#endif

    // The items of each entry in the split queue of the transaction. An entry with no items gives
    // null.
    private static IEnumerable<object?> ItemsOfTheEntries(TransactionInternal transaction)
    {
        FieldInfo queueField =
            typeof(TransactionInternal).GetField(name: "splitQueue", bindingAttr: BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("TransactionInternal has no splitQueue.");

        IList queue = (IList?)queueField.GetValue(transaction) ?? Array.Empty<object>();

        return queue.Cast<object>().Select(static entry => entry.GetType().GetProperty("Items")?.GetValue(entry));
    }
}
