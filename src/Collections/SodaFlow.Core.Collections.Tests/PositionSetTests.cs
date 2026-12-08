using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     Tests the set of positions that Keep fills, against a set of the same
///     positions, in its two forms and at the change between them.
/// </summary>
public sealed class PositionSetTests
{
    [Test]
    public async Task ASetHoldsTheSamePositionsAsAHashSetAtEachLengthAndShare()
    {
        int[] lengths = [0, 1, 31, 32, 33, 64, 65, 100, 1_000, 10_000];
        double[] shares = [0, 0.001, 0.01, 0.0156, 0.016, 0.05, 0.5, 1];

        foreach (int length in lengths)
        {
            foreach (double share in shares)
            {
                Random random = new(Seed: length * 7 + (int)(share * 10_000));
                List<int> added = [.. Enumerable.Range(start: 0, count: length).Where(_ => random.NextDouble() < share)];
                HashSet<int> expected = [.. added];

                PositionSet set = new(length: length);

                foreach (int position in added)
                {
                    set.Add(position);
                }

                string because = $"{added.Count} of {length}";

                await Assert.That(set.Count).IsEqualTo(added.Count).Because(because);

                bool contains = Enumerable.Range(start: 0, count: length).All(p => set.Contains(p) == expected.Contains(p));
                await Assert.That(contains).IsTrue().Because(because);

                // A list grows from four by doubling. It changes to bits when its next size is more
                // than one integer for each 32 positions.
                int capacity = 4;
                bool isList = true;

                for (int count = 0; count < added.Count; count++)
                {
                    if (isList && count == capacity)
                    {
                        if (count * 2 > (length + 31) >> 5)
                        {
                            isList = false;
                        }
                        else
                        {
                            capacity *= 2;
                        }
                    }
                }

                await Assert.That(set.IsList).IsEqualTo(isList).Because(because);

                // The walk gives each position one time, in ascending order, in the two forms.
                List<int> walked = [];
                int cursor = 0;

                while (set.TryNext(cursor: ref cursor, position: out int next))
                {
                    walked.Add(next);
                }

                await Assert.That(walked.SequenceEqual(added)).IsTrue().Because(because);
                await Assert.That(set.TryNext(cursor: ref cursor, position: out _)).IsFalse().Because(because);
            }
        }
    }

    /// <summary>
    ///     Each position of a long sequence costs one bit, thus a set of each of
    ///     100,000 positions holds bits and not a list.
    /// </summary>
    [Test]
    public async Task ASetOfEachPositionOfALongSequenceHoldsBits()
    {
        PositionSet set = new(length: 100_000);

        for (int position = 0; position < 100_000; position++)
        {
            set.Add(position);
        }

        await Assert.That(set.IsList).IsFalse();
        await Assert.That(set.Count).IsEqualTo(100_000);
        await Assert.That(set.Contains(99_999)).IsTrue();
    }
}
