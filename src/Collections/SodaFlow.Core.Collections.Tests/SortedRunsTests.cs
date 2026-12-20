using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     Tests the search for the run of equal sort values around a position. It
///     replaced two binary searches over the full set. These tests compare it with
///     a scan of each entry and with the two binary searches. They do that at each
///     position of sets with many patterns of runs.
/// </summary>
public sealed class SortedRunsTests
{
    /// <summary>
    ///     Two sort values are equal when they are in the same group of ten. Thus,
    ///     the values in a run are different integers. A search that uses the
    ///     equality of the integers, and not the comparer, gives runs of one entry.
    /// </summary>
    private static readonly Comparer<int> ByTens =
        Comparer<int>.Create(static (left, right) => (left / 10).CompareTo(right / 10));

    /// <summary>
    ///     Each pattern of runs in a set of one entry to twelve entries. The
    ///     patterns have runs of one entry, two entries, and more entries, at the
    ///     start, at the end, and over the full set.
    /// </summary>
    [Test]
    public async Task EachPatternOfRunsInASmallSetGivesTheRunThatAScanGives()
    {
        List<string> errors = [];
        int searches = 0;

        for (int count = 1; count <= 12; count++)
        {
            // Bit p - 1 of the pattern starts a new run at position p.
            for (int pattern = 0; pattern < 1 << (count - 1); pattern++)
            {
                List<int> lengths = [];
                int length = 1;

                for (int position = 1; position < count; position++)
                {
                    if (((pattern >> (position - 1)) & 1) == 1)
                    {
                        lengths.Add(length);
                        length = 0;
                    }

                    length++;
                }

                lengths.Add(length);

                errors.AddRange(Mismatches(lengths));
                searches += lengths.Sum();
            }
        }

        await Assert.That(errors).IsEmpty();

        // A set of n entries has 2^(n - 1) patterns, and n positions in each pattern.
        await Assert.That(searches)
            .IsEqualTo(Enumerable.Range(start: 1, count: 12).Sum(static count => count << (count - 1)));
    }

    /// <summary>
    ///     Runs longer than the small sets hold. The lengths include each distance
    ///     where the search changes its step. Each run is alone, at the start, at the
    ///     end, in the middle, and after a second run of equal length. Then, three
    ///     large sets.
    /// </summary>
    [Test]
    public async Task LongRunsGiveTheRunThatAScanGives()
    {
        List<string> errors = [];

        for (int length = 1; length <= 70; length++)
        {
            errors.AddRange(Mismatches([length]));
            errors.AddRange(Mismatches([length, 1]));
            errors.AddRange(Mismatches([1, length]));
            errors.AddRange(Mismatches([3, length, 5]));
            errors.AddRange(Mismatches([2, length, length, 2]));
        }

        errors.AddRange(Mismatches([1_000]));
        errors.AddRange(Mismatches([1, 998, 1]));
        errors.AddRange(Mismatches([500, 1, 499]));

        await Assert.That(errors).IsEmpty();
    }

    /// <summary>
    ///     Builds a sorted set with runs of the given lengths, and compares the
    ///     search with the two references at each position.
    /// </summary>
    /// <returns>A message for each position with different results.</returns>
    private static List<string> Mismatches(IReadOnlyList<int> lengths)
    {
        List<string> errors = [];

        // The key of each entry is its position. In a run, the sort value changes in its group
        // of ten, thus only the comparer makes the entries equal.
        int[] values = [.. lengths.SelectMany(static (length, run) => Enumerable.Repeat(element: run, count: length))];

        for (int position = 0; position < values.Length; position++)
        {
            values[position] = values[position] * 10 + position * 3 % 7;
        }

        ImmutableSortedSet<SortedEntry<int, int>> entries =
            ImmutableSortedSet.CreateRange(
                comparer: new SortedEntryComparer<int, int>(
                    sortComparer: ByTens,
                    keyComparer: Comparer<int>.Default,
                    isDescending: false),
                items: values.Select(static (value, position) =>
                    new SortedEntry<int, int>(key: position, sortValue: value, arrival: 0)));

        string shape = string.Join(separator: ",", values: lengths);

        for (int index = 0; index < values.Length; index++)
        {
            if (entries[index].Key != index)
            {
                errors.Add($"[{shape}] holds key {entries[index].Key} at position {index}.");

                continue;
            }

            (int First, int Last) expected = Scan(entries: entries, index: index);
            (int First, int Last) actual = SortedRuns.Around(entries: entries, comparer: ByTens, index: index);
            (int First, int Last) former = FormerAround(entries: entries, index: index);

            if (actual != expected || former != expected)
            {
                errors.Add($"[{shape}] at {index}: scan {expected}, search {actual}, former search {former}.");
            }
        }

        return errors;
    }

    /// <summary>The run from a scan of each entry, one at a time.</summary>
    private static (int First, int Last) Scan(ImmutableSortedSet<SortedEntry<int, int>> entries, int index)
    {
        int value = entries[index].SortValue;
        int first = index;

        while (first > 0 && ByTens.Compare(x: entries[first - 1].SortValue, y: value) == 0)
        {
            first--;
        }

        int last = index;

        while (last < entries.Count - 1 && ByTens.Compare(x: entries[last + 1].SortValue, y: value) == 0)
        {
            last++;
        }

        return (first, last);
    }

    /// <summary>
    ///     The search that the new search replaced: a binary search over the
    ///     positions to each side, with no change.
    /// </summary>
    private static (int First, int Last) FormerAround(ImmutableSortedSet<SortedEntry<int, int>> entries, int index)
    {
        int value = entries[index].SortValue;

        int low = 0;
        int high = index;

        while (low < high)
        {
            int middle = low + (high - low) / 2;

            if (ByTens.Compare(x: entries[middle].SortValue, y: value) == 0)
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        int first = low;

        low = index;
        high = entries.Count - 1;

        while (low < high)
        {
            int middle = low + (high - low + 1) / 2;

            if (ByTens.Compare(x: entries[middle].SortValue, y: value) == 0)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return (first, low);
    }
}
