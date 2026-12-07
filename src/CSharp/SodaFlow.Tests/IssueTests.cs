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
            CellSink<int> threshold = Cell.CreateSink(10);
            StreamSink<int> addPoolSink = Stream.CreateSink<int>();

            _ = Stream.Loop<int>()
                .WithCaptures(submitPooledAmount =>
                {
                    // The ways to change the pool.
                    Stream<Func<int, int>> poolAddByInput = addPoolSink.Map(static i => (Func<int, int>)(x => x + i));

                    Stream<Func<int, int>>
                        poolRemoveByUsage = submitPooledAmount.Map(static i => (Func<int, int>)(x => x - i));

                    // The current level of the pool
                    Cell<int> poolLocal =
                        poolAddByInput
                            .Merge(stream2: poolRemoveByUsage, f: static (f, g) => x => g(f(x)))
                            .Accum(initialState: 0, f: static (f, x) => f(x));

                    // The current input changes combined with the pool as a stream
                    Stream<int> inputByAdded =
                        poolAddByInput
                            .Snapshot(
                                cell1: poolLocal,
                                cell2: threshold,
                                f: static (f, x, t) =>
                                    f(x) >= t
                                        ? Maybe.Some(f(x))
                                        : Maybe.None)
                            .FilterSome();

                    // Simple rising edge on pool threshold satisfaction.
                    Stream<int> inputBySatisfaction =
                        poolLocal.Updates()
                            .Snapshot(
                                cell1: poolLocal,
                                cell2: threshold,
                                f: static (neu, alt, t) =>
                                    neu >= t && alt < t
                                        ? Maybe.Some(neu)
                                        : Maybe.None)
                            .FilterSome();

#pragma warning disable SF1002 // The cycle is the subject of this test.
                    return (Stream: inputByAdded.Merge(stream2: inputBySatisfaction, f: Math.Max), Captures: poolLocal);
#pragma warning restore SF1002 // The cycle is the subject of this test.
                });
        }
        catch (Exception e)
        {
            actual = e;
        }

        await Assert.That(actual).IsTypeOf<DependencyCycleException>();
        await Assert.That(actual?.Message).IsEqualTo("A dependency cycle was detected.");
    }

    [Test]
    public async Task Issue151_PoolDoubleSubtraction_Fixed()
    {
        CellSink<int> threshold = Cell.CreateSink(10);
        StreamSink<int> addPoolSink = Stream.CreateSink<int>();

        (Stream<int> input, Cell<int> pool) =
            Stream.Loop<int>()
                .WithCaptures(submitPooledAmount =>
                {
                    // The ways to change the pool.
                    Stream<Func<int, int>> poolAddByInput = addPoolSink.Map(static i => (Func<int, int>)(x => x + i));

                    Stream<Func<int, int>> poolRemoveByUsage =
                        Operational.Defer(submitPooledAmount.Map(static i => (Func<int, int>)(x => x - i)));

                    // The current level of the pool
                    Cell<int> poolLocal =
                        poolAddByInput
                            .Merge(stream2: poolRemoveByUsage, f: static (f, g) => x => g(f(x)))
                            .Accum(initialState: 0, f: static (f, x) => f(x));

                    // The current input changes combined with the pool as a stream
                    Stream<int> inputByAdded =
                        poolAddByInput
                            .Snapshot(
                                cell1: poolLocal,
                                cell2: threshold,
                                f: static (f, x, t) =>
                                    f(x) >= t
                                        ? Maybe.Some(f(x))
                                        : Maybe.None)
                            .FilterSome();

                    // Simple rising edge on pool threshold satisfaction.
                    Stream<int> inputBySatisfaction =
                        poolLocal.Updates()
                            .Snapshot(
                                cell1: poolLocal,
                                cell2: threshold,
                                f: static (neu, alt, t) =>
                                    neu >= t && alt < t
                                        ? Maybe.Some(neu)
                                        : Maybe.None)
                            .FilterSome();

                    return (Stream: inputByAdded.Merge(stream2: inputBySatisfaction, f: Math.Max), Captures: poolLocal);
                });

        List<int> submissions = [];

        using (input.Listen(submissions.Add))
        {
            // The quantity to add, which the code can use immediately with the threshold.
            // Pool must stay at zero after the transaction completes.
            addPoolSink.Send(10);
        }

        await Assert.That(submissions.Count).IsEqualTo(1);
        await Assert.That(submissions[0]).IsEqualTo(10);
        await Assert.That(pool.Sample()).IsEqualTo(0);
    }
}
