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

    // A node beside the cycle: the walk increases the ranks of the path of the cycle, and not the
    // rank of the merge that listens to a node on that path. The ranks go back when the link
    // throws. Thus, the merge still runs after the node that it listens to, and it fires one time
    // with two values.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ANodeBesideACycleRunsInItsSequenceAfterTheLinkThrows(bool mergeListensFirst)
    {
        StreamSink<int> s = Stream.CreateSink<int>();
        StreamSink<int> q = Stream.CreateSink<int>();
        CellSink<Stream<int>> selectCellSink = Cell.CreateSink<Stream<int>>(s);
        Stream<int> outputStream = selectCellSink.SwitchS();
        Stream<int> addedStream = outputStream.Map(static v => v + 1);
        Stream<int> multipliedStream = addedStream.Map(static v => v * 10);
        Stream<int> mergedStream = addedStream.Merge(stream2: q, f: static (x, y) => x + y);
        List<int> multiplied = [];
        List<int> merged = [];
        List<IListener> listeners = [];

        if (mergeListensFirst)
        {
            listeners.Add(mergedStream.Listen(v => Collect(values: merged, value: v)));
        }

        listeners.Add(multipliedStream.Listen(v => Collect(values: multiplied, value: v)));

        if (!mergeListensFirst)
        {
            listeners.Add(mergedStream.Listen(v => Collect(values: merged, value: v)));
        }

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() => selectCellSink.Send(multipliedStream))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        Transaction.RunVoid(() =>
        {
            s.Send(1);
            q.Send(100);
        });

        foreach (IListener l in listeners)
        {
            l.Dispose();
        }

        await Assert.That(multiplied).IsEquivalentTo(expected: [20], ordering: CollectionOrdering.Matching);
        await Assert.That(merged).IsEquivalentTo(expected: [102], ordering: CollectionOrdering.Matching);
    }

    // The loop of the failed link has no listener after the throw. A stream with no listener stops
    // after one firing, thus the function above it runs one time at most for five sends.
    [Test]
    public async Task TheInputsOfALinkThatThrowsStopWithNoListener()
    {
        StreamSink<int> s = Stream.CreateSink<int>();
        int calls = 0;

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.Run(() =>
                    Stream.Loop<int>()
                        .WithoutCaptures(loop =>
                            s.Map(v =>
                                {
                                    calls++;
                                    return v;
                                })
                                .OrElse(loop.Map(static v => v + 1)))))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        for (int i = 0; i < 5; i++)
        {
            s.Send(i);
        }

        await Assert.That(calls).IsLessThanOrEqualTo(1);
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
