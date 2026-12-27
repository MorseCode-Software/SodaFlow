using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using Tree = SodaFlow.Async.SequenceTree<int, SodaFlow.Async.Tests.SequenceTreeTests.OddMark>;

namespace SodaFlow.Async.Tests;

public sealed class SequenceTreeTests
{
    // Random adds, removes, and changes of value, against a sorted dictionary. After each edit, each
    // query of the tree agrees with the dictionary, and each earlier tree keeps its contents.
    [Test]
    public async Task EachQueryAgreesWithASortedDictionaryAfterEachEdit()
    {
        Random random = new(Seed: 11);
        int mismatches = 0;
        int checks = 0;

        for (int run = 0; run < 40; run++)
        {
            Tree tree = default;
            SortedDictionary<long, int> model = [];
            List<(Tree Tree, KeyValuePair<long, int>[] Contents)> kept = [];

            for (int step = 0; step < 400; step++)
            {
                long key = random.Next(500);
                int value = random.Next(1000);

                switch (random.Next(4))
                {
                    case 0:
                    case 1:
                        tree = model.ContainsKey(key)
                            ? tree.SetValue(key: key, value: value)
                            : tree.Add(key: key, value: value);

                        model[key] = value;

                        break;
                    case 2:
                        tree = tree.Remove(key);
                        model.Remove(key);

                        break;
                    default:
                        // An edit of a key that the tree does not hold changes nothing.
                        if (!model.ContainsKey(key))
                        {
                            tree = tree.SetValue(key: key, value: value).Remove(key);
                        }

                        break;
                }

                checks++;

                if (!Agrees(tree: tree, model: model, random: random))
                {
                    mismatches++;
                }

                if (step % 50 == 0)
                {
                    kept.Add((tree, [.. model]));
                }
            }

            foreach ((Tree old, KeyValuePair<long, int>[] contents) in kept)
            {
                if (!old.ToArray().SequenceEqual(contents.Select(static p => p.Value)))
                {
                    mismatches++;
                }
            }
        }

        await Assert.That(checks).IsEqualTo(16000);
        await Assert.That(mismatches).IsEqualTo(0);
    }

    // The keys of a pipeline only increase. An add at the end and a remove at the start keep the
    // balance of the tree. An AVL tree is never more than 1.45 times the height of a full tree.
    [Test]
    public async Task AddsInSequenceAndRemovesFromTheStartKeepTheTreeBalanced()
    {
        Tree tree = default;
        int worst = 0;

        for (int i = 0; i < 40000; i++)
        {
            tree = tree.Add(key: i, value: i);

            if (i % 3 == 0)
            {
                tree = tree.Remove(i / 3);
            }

            worst = Math.Max(val1: worst, val2: tree.Height - MaximumHeight(tree.Count));
        }

        await Assert.That(tree.Count).IsEqualTo(26666);
        await Assert.That(worst).IsLessThanOrEqualTo(0);
        await Assert.That(tree.ElementAt(0)).IsEqualTo(13334);
        await Assert.That(tree.ElementAt(tree.Count - 1)).IsEqualTo(39999);
    }

    // A tree from a sorted run is the tree of a sequence of adds, node for node, and has the least
    // height for its count. Thus, a subsequent add at its end copies no more nodes. Subsequent edits of
    // it agree with the model, as for each other tree.
    [Test]
    public async Task ATreeFromASortedRunAgreesWithATreeOfAdds()
    {
        Random random = new(Seed: 13);
        int mismatches = 0;

        foreach (int count in Enumerable.Range(start: 0, count: 260).Concat([1000, 4095, 4096, 4097]))
        {
            int[] values = new int[count];
            SortedDictionary<long, int> model = [];
            Tree added = default;

            for (int i = 0; i < count; i++)
            {
                values[i] = (i == 0 ? 0 : values[i - 1]) + 1 + random.Next(3);
                added = added.Add(key: values[i], value: values[i]);
                model[values[i]] = values[i];
            }

            Tree built = Tree.FromSorted(values: values, keyOf: static v => v);
            int leastHeight = count == 0 ? 0 : (int)Math.Floor(Math.Log(a: count, newBase: 2)) + 1;

            // The keys and the size of each node give the full shape of a search tree.
            if (!built.ToArray().SequenceEqual(added.ToArray())
                || !values.All(v => built.Find(v)?.Size == added.Find(v)?.Size)
                || built.Height != leastHeight
                || !Agrees(tree: built, model: model, random: random))
            {
                mismatches++;
            }

            for (int step = 0; step < 20; step++)
            {
                long key = random.Next(count * 3 + 10);

                if (model.ContainsKey(key))
                {
                    built = built.Remove(key);
                    model.Remove(key);
                }
                else
                {
                    built = built.Add(key: key, value: (int)key);
                    model[key] = (int)key;
                }

                if (!Agrees(tree: built, model: model, random: random))
                {
                    mismatches++;
                }
            }
        }

        await Assert.That(mismatches).IsEqualTo(0);
    }

#if NET
    // The reference assemblies of net472 do not have the read of the bytes that a thread allocated.
    //
    // O70: two equal halves put more values than necessary on the path of the next add. At 200 values,
    // each add at the end of a tree that was built at 129 then took 64 bytes more, which is one node.
    [Test]
    public async Task AnAddAtTheEndOfABuiltTreeAllocatesAsInATreeOfAdds()
    {
        const int start = 129;
        const int end = 2_000;

        int[] values = [.. Enumerable.Range(start: 1, count: start)];
        Tree built = Tree.FromSorted(values: values, keyOf: static v => v);
        Tree added = values.Aggregate(seed: default(Tree), func: static (tree, v) => tree.Add(key: v, value: v));
        int more = 0;

        for (int i = start + 1; i <= end; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            built = built.Add(key: i, value: i);
            long between = GC.GetAllocatedBytesForCurrentThread();
            added = added.Add(key: i, value: i);
            long after = GC.GetAllocatedBytesForCurrentThread();

            if (between - before > after - between)
            {
                more++;
            }
        }

        await Assert.That(more).IsEqualTo(0);
    }
#endif

    [Test]
    public async Task ASortedRunWithAKeyThatDoesNotIncreaseThrows()
    {
        await Assert.That(static () => Tree.FromSorted(values: [1, 2, 2], keyOf: static v => v))
            .Throws<InvalidOperationException>();

        await Assert.That(static () => Tree.FromSorted(values: [1, 3, 2], keyOf: static v => v))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task AnAddAtAKeyThatTheTreeHoldsThrows()
    {
        Tree tree = default(Tree).Add(key: 1, value: 1);

        await Assert.That(() => tree.Add(key: 1, value: 2)).Throws<InvalidOperationException>();
        await Assert.That(tree.ToArray()).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task APositionOutsideTheTreeThrows()
    {
        Tree tree = default(Tree).Add(key: 1, value: 1).Add(key: 2, value: 2);

        await Assert.That(() => tree.ElementAt(2)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => tree.ElementAt(-1)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(static () => default(Tree).ElementAt(0)).Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task TheEmptyTreeHasNoValue()
    {
        Tree tree = default;
        List<int> enumerated = [];

        foreach (int value in tree)
        {
            enumerated.Add(value);
        }

        await Assert.That(tree.Count).IsEqualTo(0);
        await Assert.That(tree.MarkedCount).IsEqualTo(0);
        await Assert.That(tree.FindFirst()).IsNull();
        await Assert.That(tree.FindFirstUnmarked()).IsNull();
        await Assert.That(tree.Find(0)).IsNull();
        await Assert.That(tree.ToArray()).IsEmpty();
        await Assert.That(enumerated).IsEmpty();
    }

    private static bool Agrees(Tree tree, SortedDictionary<long, int> model, Random random)
    {
        int[] values = [.. model.Values];
        List<int> enumerated = [];

        foreach (int value in tree)
        {
            enumerated.Add(value);
        }

        bool agrees =
            tree.Count == values.Length
            && tree.MarkedCount == values.Count(IsOdd)
            && tree.ToArray().SequenceEqual(values)
            && enumerated.SequenceEqual(values)
            && tree.FindFirst()?.Value == (values.Length > 0 ? values[0] : null)
            && tree.FindFirstUnmarked()?.Value
            == values.Where(static v => !IsOdd(v)).Select(static v => (int?)v).FirstOrDefault()
            && tree.Height <= MaximumHeight(tree.Count);

        for (int i = 0; agrees && i < 5 && values.Length > 0; i++)
        {
            int position = random.Next(values.Length);
            long key = random.Next(500);

            agrees =
                tree.ElementAt(position) == values[position]
                && tree.Find(key)?.Value == (model.TryGetValue(key: key, value: out int expected) ? expected : null);
        }

        return agrees;
    }

    // The highest AVL tree with `count` nodes: about 1.44 log2(count + 2).
    private static int MaximumHeight(int count) =>
        (int)Math.Floor(1.4405 * Math.Log(a: count + 2, newBase: 2) - 0.3277);

    private static bool IsOdd(int value) => value % 2 != 0;

    internal readonly struct OddMark : ISequenceMark<int>
    {
        public bool IsMarked(int value) => IsOdd(value);
    }
}
