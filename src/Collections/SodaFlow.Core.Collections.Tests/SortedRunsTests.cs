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
///     position of sets with many patterns of runs. They do that in each direction,
///     for an order that compares keys and for an order that compares arrivals.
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
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task EachPatternOfRunsInASmallSetGivesTheRunThatAScanGives(bool tiesByArrival, bool isDescending)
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

                errors.AddRange(Mismatches(lengths: lengths, tiesByArrival: tiesByArrival, isDescending: isDescending));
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
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task LongRunsGiveTheRunThatAScanGives(bool tiesByArrival, bool isDescending)
    {
        List<string> errors = [];

        List<int[]> shapes = [[1_000], [1, 998, 1], [500, 1, 499]];

        for (int length = 1; length <= 70; length++)
        {
            shapes.AddRange([[length], [length, 1], [1, length], [3, length, 5], [2, length, length, 2]]);
        }

        foreach (int[] lengths in shapes)
        {
            errors.AddRange(Mismatches(lengths: lengths, tiesByArrival: tiesByArrival, isDescending: isDescending));
        }

        await Assert.That(errors).IsEmpty();
    }

    /// <summary>
    ///     Builds a sorted set with runs of the given lengths, and compares the
    ///     search with the two references at each position.
    /// </summary>
    /// <param name="lengths">The length of each run, from the start of the set.</param>
    /// <param name="tiesByArrival">
    ///     True for an order that compares the arrivals of two entries with equal
    ///     sort values, and false for an order that compares their keys.
    /// </param>
    /// <param name="isDescending">True for an order with descending sort values.</param>
    /// <returns>A message for each position with different results.</returns>
    private static List<string> Mismatches(IReadOnlyCollection<int> lengths, bool tiesByArrival, bool isDescending)
    {
        List<string> errors = [];

        // The key of each entry is its position. In a run, the sort value changes in its group
        // of ten, thus only the comparer makes the entries equal. A descending order puts the
        // run with the largest group first.
        int[] values =
        [
            .. lengths.SelectMany((length, run) =>
                Enumerable.Repeat(element: isDescending ? lengths.Count - 1 - run : run, count: length))
        ];

        for (int position = 0; position < values.Length; position++)
        {
            values[position] = values[position] * 10 + position * 3 % 7;
        }

        // An order that compares arrivals gives each key its position as its arrival. An order
        // that compares keys gives each entry an arrival of zero, as the library does.
        ImmutableSortedSet<SortedEntry<int, int>> entries =
            ImmutableSortedSet.CreateRange(
                comparer: new SortedEntryComparer<int, int>(
                    sortComparer: ByTens,
                    keyComparer: tiesByArrival ? ArrivalTieBreak<int>.Instance : Comparer<int>.Default,
                    isDescending: isDescending),
                items: values.Select((value, position) =>
                    new SortedEntry<int, int>(key: position, sortValue: value, arrival: tiesByArrival ? position : 0)));

        string shape =
            $"{string.Join(separator: ",", values: lengths)}, "
            + $"{(tiesByArrival ? "by arrival" : "by key")}, {(isDescending ? "descending" : "ascending")}";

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
