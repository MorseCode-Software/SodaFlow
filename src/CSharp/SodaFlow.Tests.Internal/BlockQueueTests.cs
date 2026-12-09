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
///     Covers BlockQueue, the queue of a transaction. The tests read the sequence
///     of its entries across its arrays, and an enumeration while adds occur. They
///     also read a clear, and the reuse of an array that a take emptied.
/// </summary>
public sealed class BlockQueueTests
{
    // More entries than the arrays that double from 4 to 1,024 hold, thus the queue also fills
    // arrays of the largest size.
    private const int ManyEntries = 2 * BlockQueue<int>.LargestBlock + 3000;

    [Test]
    public async Task TakesGiveTheEntriesInTheSequenceOfTheAddsAcrossAllArrays()
    {
        BlockQueue<int> queue = new();
        List<int> taken = [];
        int next = 0;

        // Seven adds come before each five takes. Thus, the head and the tail cross the ends of
        // the arrays at different times.
        while (next < ManyEntries)
        {
            for (int i = 0; i < 7 && next < ManyEntries; i++)
            {
                queue.Add(next++);
            }

            for (int i = 0; i < 5 && queue.Count > 0; i++)
            {
                taken.Add(queue.Take());
            }
        }

        while (queue.Count > 0)
        {
            taken.Add(queue.Take());
        }

        await Assert.That(taken)
            .IsEquivalentTo(expected: Enumerable.Range(start: 0, count: ManyEntries), ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnEnumerationReadsEachEntryThatAnAddPutsInTheQueueDuringIt()
    {
        BlockQueue<int> queue = new();
        List<int> read = [];

        queue.Add(0);

        // Each entry below the limit adds the next, as a send that queues a send does.
        foreach (int entry in queue)
        {
            read.Add(entry);

            if (entry + 1 < ManyEntries)
            {
                queue.Add(entry + 1);
            }
        }

        await Assert.That(read)
            .IsEquivalentTo(expected: Enumerable.Range(start: 0, count: ManyEntries), ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnEnumerationStartsAtTheFirstEntryThatIsInTheQueue()
    {
        BlockQueue<int> queue = new();

        for (int i = 0; i < 20; i++)
        {
            queue.Add(i);
        }

        for (int i = 0; i < 9; i++)
        {
            _ = queue.Take();
        }

        List<int> read = [];

        foreach (int entry in queue)
        {
            read.Add(entry);
        }

        await Assert.That(read)
            .IsEquivalentTo(expected: Enumerable.Range(start: 9, count: 11), ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ATakeFromAnEmptyQueueThrows()
    {
        BlockQueue<int> queue = new();
        queue.Add(1);
        _ = queue.Take();

        await Assert.That(queue.Take).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task AClearEmptiesTheQueueAndTheQueueThenFillsFromItsFirstArray()
    {
        BlockQueue<int> queue = new();

        for (int i = 0; i < ManyEntries; i++)
        {
            queue.Add(i);
        }

        await Assert.That(queue.ClearTo(capacity: 64)).IsTrue().Because("the first array has 4 entries");
        await Assert.That(queue.Count).IsEqualTo(0);

        for (int i = 0; i < 100; i++)
        {
            queue.Add(i);
        }

        List<int> read = [];

        foreach (int entry in queue)
        {
            read.Add(entry);
        }

        List<int> taken = [];

        while (queue.Count > 0)
        {
            taken.Add(queue.Take());
        }

        await Assert.That(read)
            .IsEquivalentTo(expected: Enumerable.Range(start: 0, count: 100), ordering: CollectionOrdering.Matching);

        await Assert.That(taken)
            .IsEquivalentTo(expected: Enumerable.Range(start: 0, count: 100), ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AClearToASmallerCapacityThanTheFirstArrayAnswersFalseAndLeavesAnEmptyQueue()
    {
        BlockQueue<int> queue = new();
        queue.Add(1);

        await Assert.That(queue.ClearTo(capacity: BlockQueue<int>.FirstBlock - 1)).IsFalse();
        await Assert.That(queue.Count).IsEqualTo(0);

        queue.Add(2);

        await Assert.That(queue.Take()).IsEqualTo(2);
    }

    [Test]
    public async Task AClearReleasesTheEntriesThatTheQueueHeld()
    {
        BlockQueue<object> queue = new();
        WeakReference held = Fill(queue);

        _ = queue.ClearTo(capacity: int.MaxValue);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        await Assert.That(held.IsAlive).IsFalse();
    }

    [Test]
    public async Task ATakeReleasesTheEntryThatItGives()
    {
        BlockQueue<object> queue = new();
        WeakReference held = Fill(queue);

        while (queue.Count > 0)
        {
            _ = queue.Take();
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        await Assert.That(held.IsAlive).IsFalse();
    }

#if NET
    [Test]
    public async Task AQueueThatADrainEmptiesWhileItFillsAllocatesNothingAfterItsFirstArrays()
    {
        BlockQueue<int> queue = new();

        // The first pass makes the arrays for a count of up to 3,000. A take puts each array
        // that it empties after the tail, and the second pass fills those arrays again.
        Feed(queue);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Feed(queue);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(allocated).IsEqualTo(0);

        return;

        static void Feed(BlockQueue<int> queue)
        {
            for (int i = 0; i < 20_000; i++)
            {
                queue.Add(i);

                if (queue.Count > 3000)
                {
                    _ = queue.Take();
                    _ = queue.Take();
                }
            }

            while (queue.Count > 0)
            {
                _ = queue.Take();
            }
        }
    }
#endif

    // Puts an object in the queue among many others, and gives a weak reference to it. A
    // separate method holds the only strong reference, thus the caller holds none.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Fill(BlockQueue<object> queue)
    {
        object target = new();

        for (int i = 0; i < ManyEntries; i++)
        {
            queue.Add(i == ManyEntries / 2 ? target : new object());
        }

        return new WeakReference(target);
    }
}
