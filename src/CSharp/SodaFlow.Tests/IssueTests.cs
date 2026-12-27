using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class IssueTests
{
    [Test]
    public async Task Issue151_PoolDoubleSubtraction_Broken()
    {
        Exception? actual = null;

        try
        {
            CellSink<int> thresholdCellSink = Cell.CreateSink(10);
            StreamSink<int> addPoolStreamSink = Stream.CreateSink<int>();

            _ =
                Stream.Loop<int>()
                    .WithCaptures(submitPooledAmount =>
                    {
                        // The ways to change the pool.
                        Stream<Func<int, int>> poolAddByInputStream =
                            addPoolStreamSink.Map(static i => (Func<int, int>)(x => x + i));

                        Stream<Func<int, int>>
                            poolRemoveByUsageStream = submitPooledAmount.Map(static i => (Func<int, int>)(x => x - i));

                        // The current level of the pool
                        Cell<int> poolLocalCell =
                            poolAddByInputStream
                                .Merge(stream2: poolRemoveByUsageStream, f: static (f, g) => x => g(f(x)))
                                .Accum(initialState: 0, f: static (f, x) => f(x));

                        // The current input changes combined with the pool as a stream
                        Stream<int> inputByAddedStream =
                            poolAddByInputStream
                                .Snapshot(
                                    cell1: poolLocalCell,
                                    cell2: thresholdCellSink,
                                    f: static (f, x, t) =>
                                        f(x) >= t
                                            ? Maybe.Some(f(x))
                                            : Maybe.None)
                                .FilterSome();

                        // Simple rising edge on pool threshold satisfaction.
                        Stream<int> inputBySatisfactionStream =
                            poolLocalCell.Updates()
                                .Snapshot(
                                    cell1: poolLocalCell,
                                    cell2: thresholdCellSink,
                                    f: static (neu, alt, t) =>
                                        neu >= t && alt < t
                                            ? Maybe.Some(neu)
                                            : Maybe.None)
                                .FilterSome();

#pragma warning disable SF1002 // The cycle is the subject of this test.
                        return (Stream: inputByAddedStream.Merge(stream2: inputBySatisfactionStream, f: Math.Max),
                            Captures: poolLocalCell);
#pragma warning restore SF1002 // The cycle is the subject of this test.
                });
        }
        catch (Exception e)
        {
            actual = e;
        }

        await Assert.That(actual).IsTypeOf<DependencyCycleException>();
        await Assert.That(actual?.Message).StartsWith("A dependency cycle was detected.");
    }

    [Test]
    public async Task Issue151_PoolDoubleSubtraction_Fixed()
    {
        CellSink<int> thresholdCellSink = Cell.CreateSink(10);
        StreamSink<int> addPoolStreamSink = Stream.CreateSink<int>();

        (Stream<int> inputStream, Cell<int> poolCell) =
            Stream.Loop<int>()
                .WithCaptures(submitPooledAmount =>
                {
                    // The ways to change the pool.
                    Stream<Func<int, int>> poolAddByInputStream =
                        addPoolStreamSink.Map(static i => (Func<int, int>)(x => x + i));

                    Stream<Func<int, int>> poolRemoveByUsageStream =
                        Operational.Defer(submitPooledAmount.Map(static i => (Func<int, int>)(x => x - i)));

                    // The current level of the pool
                    Cell<int> poolLocalCell =
                        poolAddByInputStream
                            .Merge(stream2: poolRemoveByUsageStream, f: static (f, g) => x => g(f(x)))
                            .Accum(initialState: 0, f: static (f, x) => f(x));

                    // The current input changes combined with the pool as a stream
                    Stream<int> inputByAddedStream =
                        poolAddByInputStream
                            .Snapshot(
                                cell1: poolLocalCell,
                                cell2: thresholdCellSink,
                                f: static (f, x, t) =>
                                    f(x) >= t
                                        ? Maybe.Some(f(x))
                                        : Maybe.None)
                            .FilterSome();

                    // Simple rising edge on pool threshold satisfaction.
                    Stream<int> inputBySatisfactionStream =
                        poolLocalCell.Updates()
                            .Snapshot(
                                cell1: poolLocalCell,
                                cell2: thresholdCellSink,
                                f: static (neu, alt, t) =>
                                    neu >= t && alt < t
                                        ? Maybe.Some(neu)
                                        : Maybe.None)
                            .FilterSome();

                    return (Stream: inputByAddedStream.Merge(stream2: inputBySatisfactionStream, f: Math.Max),
                        Captures: poolLocalCell);
                });

        List<int> submissions = [];

        using (inputStream.Listen(submissions.Add))
        {
            // The quantity to add, which the code can use immediately with the threshold.
            // Pool must stay at zero after the transaction completes.
            addPoolStreamSink.Send(10);
        }

        await Assert.That(submissions.Count).IsEqualTo(1);
        await Assert.That(submissions[0]).IsEqualTo(10);
        await Assert.That(poolCell.Sample()).IsEqualTo(0);
    }
}
