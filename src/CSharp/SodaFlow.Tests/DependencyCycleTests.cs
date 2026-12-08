using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

/// <summary>
///     Covers a link that makes a cycle. The link throws DependencyCycleException, and
///     the graph must then work as if the link did not occur.
/// </summary>
public sealed class DependencyCycleTests
{
    // More values than a correct graph gives for one send. The listener throws there, thus a cycle
    // that stays live stops the test and does not hang it.
    private const int TooManyValues = 100;

    [Test]
    public async Task ASwitchSThatSelectsAStreamOfItsOwnOutputThrowsAndLeavesNoLink()
    {
        StreamSink<int> s = Stream.CreateSink<int>();
        CellSink<Stream<int>> selectCellSink = Cell.CreateSink<Stream<int>>(s);
        Stream<int> outputStream = selectCellSink.SwitchS();
        List<int> values = [];
        using IListener l = outputStream.Listen(v => Collect(values: values, value: v));

        s.Send(1);

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() => selectCellSink.Send(outputStream.Map(static v => v + 1).OrElse(s)))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        s.Send(10);

        await Assert.That(values).IsEquivalentTo(expected: [1, 10], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ASwitchCThatSelectsACellOfItsOwnOutputThrowsAndLeavesNoLink()
    {
        CellSink<int> c = Cell.CreateSink(0);
        CellSink<Cell<int>> selectCellSink = Cell.CreateSink<Cell<int>>(c);
        Cell<int> outputCell = selectCellSink.SwitchC();
        List<int> values = [];
        using IListener l = outputCell.Updates().Listen(v => Collect(values: values, value: v));

        c.Send(1);

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() => selectCellSink.Send(outputCell.Map(static v => v + 1)))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        c.Send(10);

        await Assert.That(values).IsEquivalentTo(expected: [1, 10], ordering: CollectionOrdering.Matching);
        await Assert.That(outputCell.Sample()).IsEqualTo(10);
    }

    // A loop whose definition reads the loop with no hold. The link of the definition throws, and
    // the graph that the body made must not keep that link.
    [Test]
    public async Task ALoopThatDefinesACycleThrowsAndLeavesNoLink()
    {
        StreamSink<int> s = Stream.CreateSink<int>();
        List<Stream<int>> made = [];

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.Run(() =>
                    Stream.Loop<int>()
                        .WithoutCaptures(loop =>
                        {
                            Stream<int> mergedStream = s.OrElse(loop.Map(static v => v + 1));
                            made.Add(mergedStream);

                            return mergedStream;
                        })))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        List<int> values = [];
        using IListener l = made[0].Listen(v => Collect(values: values, value: v));

        s.Send(10);

        await Assert.That(values).IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching);
    }

    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the list, which each caller gives.
    private static void Collect(List<int> values, int value)
    {
        values.Add(value);

        if (values.Count > TooManyValues)
        {
            throw new InvalidOperationException("The cycle is live.");
        }
    }
}
