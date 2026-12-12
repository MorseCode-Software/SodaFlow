using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers SpillQueue, the queue of the last actions of a transaction. The tests
///     read the sequence of its entries when the head and the tail move from the end
///     of the array to its start. They also read it when the array becomes larger,
///     and in the overflow, which starts at LargestQueue entries.
/// </summary>
public sealed class SpillQueueTests
{
    private const int Largest = TransactionInternal.LargestQueue;

    [Test]
    public async Task TakesGiveTheEntriesInTheSequenceOfTheAddsAcrossEachGrowth()
    {
        TransactionInternal.SpillQueue<int> queue = new();
        List<int> taken = [];
        const int total = Largest - 1;
        int next = 0;

        // Seven adds come before each five takes. Thus, the head and the tail move to the start of
        // the array at different times. The array also becomes larger while its entries are at its
        // two ends.
        while (next < total)
        {
            for (int i = 0; i < 7 && next < total; i++)
            {
                queue.Enqueue(next++);
            }

            for (int i = 0; i < 5 && queue.Count > 0; i++)
            {
                taken.Add(queue.Dequeue());
            }
        }

        while (queue.Count > 0)
        {
            taken.Add(queue.Dequeue());
        }

        await Assert.That(taken)
            .IsEquivalentTo(expected: Enumerable.Range(start: 0, count: total), ordering: CollectionOrdering.Matching);

        await Assert.That(queue.More).IsNull();
    }

    [Test]
    public async Task AGrowthKeepsTheSequenceOfEntriesThatCrossTheEndOfTheArray()
    {
        TransactionInternal.SpillQueue<int> queue = new();

        // The first array holds four entries. Three takes and three adds put the tail before the
        // head, and the next two adds make the array larger.
        for (int i = 0; i < 4; i++)
        {
            queue.Enqueue(i);
        }

        List<int> taken = [queue.Dequeue(), queue.Dequeue(), queue.Dequeue()];

        for (int i = 4; i < 9; i++)
        {
            queue.Enqueue(i);
        }

        while (queue.Count > 0)
        {
            taken.Add(queue.Dequeue());
        }

        await Assert.That(taken)
            .IsEquivalentTo(expected: Enumerable.Range(start: 0, count: 9), ordering: CollectionOrdering.Matching);

        await Assert.That(queue.Capacity).IsEqualTo(8);
    }

    [Test]
    public async Task AnAddAtLargestQueueEntriesStartsTheOverflowAndTheArrayDoesNotGrow()
    {
        TransactionInternal.SpillQueue<int> queue = new();

        for (int i = 0; i < Largest; i++)
        {
            queue.Enqueue(i);
        }

        await Assert.That(queue.More).IsNull();

        queue.Enqueue(Largest);

        await Assert.That(queue.Capacity).IsEqualTo(Largest);
        await Assert.That(queue.Count).IsEqualTo(Largest);
        BlockQueue<int>? overflow = queue.More;

        await Assert.That(overflow).IsNotNull();

        // ReSharper disable once NullableWarningSuppressionIsUsed - The assertion above checks it.
        await Assert.That(overflow!.Count).IsEqualTo(1);
    }

    [Test]
    public async Task WhileTheOverflowHoldsEntriesEachAddGoesToItAfterTakesFromTheArray()
    {
        TransactionInternal.SpillQueue<int> queue = new();

        for (int i = 0; i <= Largest; i++)
        {
            queue.Enqueue(i);
        }

        // The array has room after these takes. However, the next add must go to the overflow,
        // because the overflow holds an entry that came first.
        List<int> taken = [queue.Dequeue(), queue.Dequeue()];
        queue.Enqueue(Largest + 1);

        BlockQueue<int>? overflow = queue.More;

        await Assert.That(queue.Count).IsEqualTo(Largest - 2);
        await Assert.That(overflow).IsNotNull();

        // ReSharper disable once NullableWarningSuppressionIsUsed - The assertion above checks it.
        await Assert.That(overflow!.Count).IsEqualTo(2);

        // The drain of Close: the array, then the overflow.
        while (queue.Count > 0)
        {
            taken.Add(queue.Dequeue());
        }

        while (overflow.Count > 0)
        {
            taken.Add(overflow.Take());
        }

        await Assert.That(taken)
            .IsEquivalentTo(expected: Enumerable.Range(start: 0, count: Largest + 2), ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AfterTheOverflowEndsAnAddGoesToTheArrayAgain()
    {
        TransactionInternal.SpillQueue<int> queue = new();

        for (int i = 0; i <= Largest; i++)
        {
            queue.Enqueue(i);
        }

        while (queue.Count > 0)
        {
            queue.Dequeue();
        }

        queue.EndOverflow();
        queue.Enqueue(-1);

        await Assert.That(queue.More).IsNull();
        await Assert.That(queue.Count).IsEqualTo(1);
        await Assert.That(queue.Dequeue()).IsEqualTo(-1);
    }

    [Test]
    public async Task ADequeueFromAnEmptyQueueThrows()
    {
        TransactionInternal.SpillQueue<int> queue = new();
        queue.Enqueue(1);
        queue.Dequeue();

        await Assert.That(queue.Dequeue).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task AClearQueueTakesAddsFromTheStartAndKeepsItsArray()
    {
        TransactionInternal.SpillQueue<int> queue = new();

        for (int i = 0; i < 6; i++)
        {
            queue.Enqueue(i);
        }

        queue.Dequeue();
        queue.Clear();
        queue.Enqueue(10);
        queue.Enqueue(11);

        await Assert.That(queue.Count).IsEqualTo(2);
        await Assert.That(queue.Capacity).IsEqualTo(8);
        await Assert.That(queue.Dequeue()).IsEqualTo(10);
        await Assert.That(queue.Dequeue()).IsEqualTo(11);
    }

    [Test]
    public async Task ATakeDoesNotKeepTheObjectOfItsEntryAlive()
    {
        TransactionInternal.SpillQueue<object> queue = new();
        WeakReference reference = AddAndTake(queue);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        await Assert.That(reference.IsAlive).IsFalse();
    }

    [Test]
    public async Task AClearDoesNotKeepTheObjectsOfItsEntriesAlive()
    {
        TransactionInternal.SpillQueue<object> queue = new();
        WeakReference reference = AddAndClear(queue);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        await Assert.That(reference.IsAlive).IsFalse();
    }

    // In a method of its own, so that no local of the test keeps the object.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference AddAndClear(TransactionInternal.SpillQueue<object> queue)
    {
        object entry = new();
        queue.Enqueue(new object());
        queue.Enqueue(entry);
        queue.Clear();

        return new WeakReference(entry);
    }

    // In a method of its own, so that no local of the test keeps the object.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference AddAndTake(TransactionInternal.SpillQueue<object> queue)
    {
        object entry = new();
        queue.Enqueue(entry);
        queue.Enqueue(new object());
        queue.Dequeue();

        return new WeakReference(entry);
    }
}
