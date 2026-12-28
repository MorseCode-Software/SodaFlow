using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     Tests the diff of a reset of the view: the operations, applied in sequence,
///     give the new keys, they come in the canonical order, and the moves are the
///     fewest that are possible.
/// </summary>
/// <remarks>
///     This is the check of the design. Each random case takes up to nine distinct
///     keys from fifteen for each side. A quarter of the cases are two windows of
///     one sequence, and a quarter are a rotation. The script of the design put each moved key at
///     the number of its target, and this check showed that the result was not
///     the new keys. Each key now goes just before the key after it.
/// </remarks>
public sealed class KeyListDiffTests
{
    // The keys of the test of the limit: a removal, two inserts, and two moves.
    private static readonly int[] Before = [1, 2, 3, 4];
    private static readonly int[] After = [4, 3, 1, 5, 6];

    [Test]
    public async Task TheOperationsGiveTheNewKeysInTheCanonicalOrderWithTheFewestMoves()
    {
        Random random = new(Seed: 104);
        KeyListDiff<int> diff = new(EqualityComparer<int>.Default);
        List<string> failures = [];

        for (int trial = 0; trial < 50_000 && failures.Count < 5; trial++)
        {
            (List<int> before, List<int> after) = (trial % 4) switch
            {
                // Two windows of one sequence, as a scroll of a page gives.
                0 => Windows(random),
                // A rotation: a key at one end comes back at the other.
                1 => Rotation(random),
                _ => (Sample(random), Sample(random))
            };

            bool made =
                diff.TryDiff(
                    oldList: before,
                    oldKeys: [.. before],
                    newList: after,
                    maxOperations: int.MaxValue,
                    operations: out IReadOnlyList<KeyListOperation> operations);

            string because =
                $"[{string.Join(separator: ", ", values: before)}] to [{string.Join(separator: ", ", values: after)}]";

            if (!made)
            {
                failures.Add($"no diff for {because}");

                continue;
            }

            List<int> applied = [.. before];

            foreach (KeyListOperation operation in operations)
            {
                switch (operation.Kind)
                {
                    case ListOperationKind.Remove:
                        applied.RemoveAt(operation.Index);
                        break;
                    case ListOperationKind.Move:
                    {
                        int key = applied[operation.OldIndex];
                        applied.RemoveAt(operation.OldIndex);
                        applied.Insert(index: operation.Index, item: key);

                        break;
                    }
                    case ListOperationKind.Insert:
                    case ListOperationKind.Replace:
                    default:
                        applied.Insert(index: operation.Index, item: after[operation.Index]);
                        break;
                }
            }

            if (!applied.SequenceEqual(after))
            {
                failures.Add($"[{string.Join(separator: ", ", values: applied)}] for {because}");
            }

            if (!IsCanonical(operations: operations, before: before, after: after))
            {
                failures.Add($"not in the canonical order for {because}");
            }

            int stay = before.Count(after.Contains);
            int moves = operations.Count(static operation => operation.Kind == ListOperationKind.Move);
            int fewest = stay - LongestIncreasingSubsequence([.. before.Where(after.Contains).Select(key => after.IndexOf(key))]);

            if (moves != fewest)
            {
                failures.Add($"{moves} moves and not {fewest} for {because}");
            }

            // With a limit, the diff gives the same operations when they are at most the limit, and
            // none above it.
            int fewestOperations = before.Count - stay + (after.Count - stay) + fewest;
            int limit = random.Next(maxValue: 12);

            bool madeWithALimit =
                diff.TryDiff(
                    oldList: before,
                    oldKeys: [.. before],
                    newList: after,
                    maxOperations: limit,
                    operations: out IReadOnlyList<KeyListOperation> limited);

            if (madeWithALimit != fewestOperations <= limit || (madeWithALimit && limited.Count != fewestOperations))
            {
                failures.Add($"{limited.Count} operations with the limit {limit}, and not {fewestOperations}, for {because}");
            }
        }

        await Assert.That(failures).IsEmpty();
    }

    // The diff counts its operations before it makes them, and gives none above the limit.
    [Test]
    [Arguments(5, true)]
    [Arguments(4, false)]
    public async Task ADiffAboveTheLimitGivesNoOperations(int maxOperations, bool made)
    {
        KeyListDiff<int> diff = new(EqualityComparer<int>.Default);

        bool result =
            diff.TryDiff(
                oldList: Before,
                oldKeys: [.. Before],
                newList: After,
                maxOperations: maxOperations,
                operations: out IReadOnlyList<KeyListOperation> operations);

        await Assert.That(result).IsEqualTo(made);
        await Assert.That(operations.Count).IsEqualTo(made ? 5 : 0);
    }

    // A one-row scroll of a window is one removal at the top and one insert at the end.
    [Test]
    public async Task AOneRowScrollIsOneRemovalAndOneInsert()
    {
        KeyListDiff<int> diff = new(EqualityComparer<int>.Default);

        _ = diff.TryDiff(
            oldList: Enumerable.Range(start: 1, count: 50).ToList(),
            oldKeys: [.. Enumerable.Range(start: 1, count: 50)],
            newList: Enumerable.Range(start: 2, count: 50).ToList(),
            maxOperations: 64,
            operations: out IReadOnlyList<KeyListOperation> operations);

        await Assert.That(operations.Select(static operation => $"{operation.Kind} {operation.Index}"))
            .IsEquivalentTo(expected: ["Remove 0", "Insert 49"], ordering: CollectionOrdering.Matching);
    }

    private static (List<int> Before, List<int> After) Windows(Random random)
    {
        List<int> sequence = Sample(random: random, count: 15);
        int beforeStart = random.Next(maxValue: 8);
        int afterStart = random.Next(maxValue: 8);

        return (
            [.. sequence.Skip(beforeStart).Take(random.Next(maxValue: 8))],
            [.. sequence.Skip(afterStart).Take(random.Next(maxValue: 8))]);
    }

    private static (List<int> Before, List<int> After) Rotation(Random random)
    {
        List<int> before = Sample(random);
        int turn = before.Count == 0 ? 0 : random.Next(before.Count);

        return (before, [.. before.Skip(turn), .. before.Take(turn)]);
    }

    private static List<int> Sample(Random random) => Sample(random: random, count: random.Next(maxValue: 10));

    private static List<int> Sample(Random random, int count)
    {
        List<int> pool = [.. Enumerable.Range(start: 0, count: 15)];
        List<int> sample = [];

        for (int index = 0; index < count; index++)
        {
            int taken = random.Next(pool.Count);
            sample.Add(pool[taken]);
            pool.RemoveAt(taken);
        }

        return sample;
    }

    // The removals from the highest index down, then the moves by descending target, then the
    // inserts by ascending index. The target of a move is the position of its key in the new keys.
    // ReSharper disable SuggestBaseTypeForParameter - CA1859 asks for the classes, which each caller gives.
    private static bool IsCanonical(IEnumerable<KeyListOperation> operations, List<int> before, List<int> after)
    {
        List<int> applied = [.. before];
        int phase = 0;
        int last = int.MaxValue;

        foreach (KeyListOperation operation in operations)
        {
            int kindPhase = operation.Kind switch
            {
                ListOperationKind.Remove => 0,
                ListOperationKind.Move => 1,
                _ => 2
            };

            if (kindPhase < phase)
            {
                return false;
            }

            if (kindPhase > phase)
            {
                phase = kindPhase;
                last = phase == 2 ? int.MinValue : int.MaxValue;
            }

            int position = operation.Index;

            switch (operation.Kind)
            {
                case ListOperationKind.Remove:
                    applied.RemoveAt(operation.Index);
                    break;
                case ListOperationKind.Move:
                {
                    int key = applied[operation.OldIndex];
                    position = after.IndexOf(key);
                    applied.RemoveAt(operation.OldIndex);
                    applied.Insert(index: operation.Index, item: key);

                    break;
                }
                case ListOperationKind.Insert:
                case ListOperationKind.Replace:
                default:
                    break;
            }

            bool inSequence = phase == 2 ? position > last : position < last;

            if (!inSequence)
            {
                return false;
            }

            last = position;
        }

        return true;
    }
    // ReSharper restore SuggestBaseTypeForParameter

    // The length by the quadratic method, which is a different method from the diff's.
    private static int LongestIncreasingSubsequence(IReadOnlyList<int> values)
    {
        int[] lengths = new int[values.Count];
        int longest = 0;

        for (int index = 0; index < values.Count; index++)
        {
            lengths[index] = 1;

            for (int before = 0; before < index; before++)
            {
                if (values[before] < values[index])
                {
                    lengths[index] = Math.Max(val1: lengths[index], val2: lengths[before] + 1);
                }
            }

            longest = Math.Max(val1: longest, val2: lengths[index]);
        }

        return longest;
    }
}
