using System;
using System.Collections.Generic;
using System.Linq;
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
        CellSink<Stream<int>> select = Cell.CreateSink<Stream<int>>(s);
        Stream<int> output = select.SwitchS();
        List<int> values = [];
        using IListener l = output.Listen(v => Collect(values: values, value: v));

        s.Send(1);

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() => select.Send(output.Map(static v => v + 1).OrElse(s)))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        s.Send(10);

        await Assert.That(values).IsEquivalentTo(expected: [1, 10], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ASwitchCThatSelectsACellOfItsOwnOutputThrowsAndLeavesNoLink()
    {
        CellSink<int> c = Cell.CreateSink(0);
        CellSink<Cell<int>> select = Cell.CreateSink<Cell<int>>(c);
        Cell<int> output = select.SwitchC();
        List<int> values = [];
        using IListener l = output.Updates().Listen(v => Collect(values: values, value: v));

        c.Send(1);

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() => select.Send(output.Map(static v => v + 1)))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        c.Send(10);

        await Assert.That(values).IsEquivalentTo(expected: [1, 10], ordering: CollectionOrdering.Matching);
        await Assert.That(output.Sample()).IsEqualTo(10);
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
                            Stream<int> merged = s.OrElse(loop.Map(static v => v + 1));
                            made.Add(merged);

                            return merged;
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
        CellSink<Stream<int>> select = Cell.CreateSink<Stream<int>>(s);
        Stream<int> output = select.SwitchS();
        Stream<int> added = output.Map(static v => v + 1);
        Stream<int> multiplied = added.Map(static v => v * 10);
        Stream<int> merged = added.Merge(stream2: q, f: static (x, y) => x + y);
        List<int> fromMultiplied = [];
        List<int> fromMerged = [];
        List<IListener> listeners = [];

        if (mergeListensFirst)
        {
            listeners.Add(merged.Listen(v => Collect(values: fromMerged, value: v)));
        }

        listeners.Add(multiplied.Listen(v => Collect(values: fromMultiplied, value: v)));

        if (!mergeListensFirst)
        {
            listeners.Add(merged.Listen(v => Collect(values: fromMerged, value: v)));
        }

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() => select.Send(multiplied))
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

        await Assert.That(fromMultiplied).IsEquivalentTo(expected: [20], ordering: CollectionOrdering.Matching);
        await Assert.That(fromMerged).IsEquivalentTo(expected: [102], ordering: CollectionOrdering.Matching);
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

    // Two switches select in one transaction, and the selection of the second makes a cycle. The
    // transaction fails, thus the outer behavior of the first switch keeps its stream, and the switch
    // must keep its link to that stream too. The new stream of the first switch has a higher rank, thus
    // its selection also raises the ranks below that switch.
    [Test]
    public async Task ACycleLaterInTheTransactionUndoesTheSelectionOfAnEarlierSwitch()
    {
        StreamSink<int> s = Stream.CreateSink<int>();
        CellSink<Stream<int>> select = Cell.CreateSink<Stream<int>>(s);
        Stream<int> output = select.SwitchS();
        Stream<int> added = output.Map(static v => v + 100);
        Stream<int> never = Stream.Never<int>();
        CellSink<Stream<int>> otherSelect = Cell.CreateSink(never);
        Stream<int> otherOutput = otherSelect.SwitchS();
        List<int> values = [];
        using IListener l = otherOutput.Listen(v => Collect(values: values, value: v));
        Stream<int> chain = s;

        for (int i = 0; i < 20; i++)
        {
            chain = chain.Map(static v => v + 1);
        }

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    otherSelect.Send(chain);
                    select.Send(added);
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        s.Send(1);

        await Assert.That(otherSelect.Sample()).IsSameReferenceAs(never);
        await Assert.That(values).IsEmpty();
    }

    // Each switch selects the output of the other, and the second link makes the cycle. The first
    // link must go too, thus each switch keeps its stream.
    [Test]
    public async Task TwoSwitchesThatSelectEachOtherThrowAndKeepTheirStreams()
    {
        StreamSink<int> s = Stream.CreateSink<int>();
        CellSink<Stream<int>> firstSelect = Cell.CreateSink<Stream<int>>(s);
        CellSink<Stream<int>> secondSelect = Cell.CreateSink<Stream<int>>(s);
        Stream<int> firstAdded = firstSelect.SwitchS().Map(static v => v + 1);
        Stream<int> secondAdded = secondSelect.SwitchS().Map(static v => v + 2);
        List<int> firstValues = [];
        List<int> secondValues = [];
        using IListener first = firstAdded.Listen(v => Collect(values: firstValues, value: v));
        using IListener second = secondAdded.Listen(v => Collect(values: secondValues, value: v));

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    firstSelect.Send(secondAdded);
                    secondSelect.Send(firstAdded);
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        s.Send(1);

        await Assert.That(firstSelect.Sample()).IsSameReferenceAs(s);
        await Assert.That(secondSelect.Sample()).IsSameReferenceAs(s);
        await Assert.That(firstValues).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
        await Assert.That(secondValues).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
    }

    // The first merge links its new list, and the link of the second merge then makes a cycle. The
    // first list must go too, thus the first merge keeps the list that its cell keeps.
    [Test]
    public async Task ACycleLaterInTheTransactionUndoesTheListOfAnEarlierMerge()
    {
        StreamSink<int> s = Stream.CreateSink<int>();
        StreamSink<int> t = Stream.CreateSink<int>();
        CellSink<IReadOnlyList<Stream<int>>> firstList = Cell.CreateSink<IReadOnlyList<Stream<int>>>([s]);
        CellSink<IReadOnlyList<Stream<int>>> secondList = Cell.CreateSink<IReadOnlyList<Stream<int>>>([s]);
        Stream<int> secondOutput = secondList.OrElseStreams(static stream => stream);
        List<int> values = [];

        using IListener first = firstList.OrElseStreams(static stream => stream)
            .Listen(v => Collect(values: values, value: v));

        using IListener second = secondOutput.Listen(static _ => { });

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    firstList.Send([t]);
                    secondList.Send([secondOutput.Map(static v => v + 100)]);
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        t.Send(7);
        s.Send(1);

        await Assert.That(firstList.Sample()[0]).IsSameReferenceAs(s);
        await Assert.That(values).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    // The transaction of the test above fails two times. The second undo must also link the list
    // that the cell keeps. Thus, the applied list must not be the pending list after the first undo.
    [Test]
    public async Task ACycleLaterInTheNextTransactionUndoesTheListOfTheMergeAgain()
    {
        StreamSink<int> s = Stream.CreateSink<int>();
        StreamSink<int> t = Stream.CreateSink<int>();
        CellSink<IReadOnlyList<Stream<int>>> firstList = Cell.CreateSink<IReadOnlyList<Stream<int>>>([s]);
        CellSink<IReadOnlyList<Stream<int>>> secondList = Cell.CreateSink<IReadOnlyList<Stream<int>>>([s]);
        Stream<int> secondOutput = secondList.OrElseStreams(static stream => stream);
        List<int> values = [];

        using IListener first = firstList.OrElseStreams(static stream => stream)
            .Listen(v => Collect(values: values, value: v));

        using IListener second = secondOutput.Listen(static _ => { });

        for (int i = 0; i < 2; i++)
        {
#pragma warning disable SF1002 // The cycle is the subject of this test.
            await Assert.That(() =>
                    Transaction.RunVoid(() =>
                    {
                        firstList.Send([t]);
                        secondList.Send([secondOutput.Map(static v => v + 100)]);
                    }))
                .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.
        }

        t.Send(7);
        s.Send(1);

        await Assert.That(firstList.Sample()[0]).IsSameReferenceAs(s);
        await Assert.That(values).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    // A switch links its new stream, and the link of a merge then makes a cycle. The switch keeps
    // the stream that its cell keeps.
    [Test]
    public async Task ACycleOfAMergeLaterInTheTransactionUndoesTheSelectionOfAnEarlierSwitch()
    {
        StreamSink<int> s = Stream.CreateSink<int>();
        StreamSink<int> t = Stream.CreateSink<int>();
        CellSink<Stream<int>> select = Cell.CreateSink<Stream<int>>(s);
        CellSink<IReadOnlyList<Stream<int>>> list = Cell.CreateSink<IReadOnlyList<Stream<int>>>([s]);
        Stream<int> mergeOutput = list.OrElseStreams(static stream => stream);
        List<int> values = [];
        using IListener onSwitch = select.SwitchS().Listen(v => Collect(values: values, value: v));
        using IListener onMerge = mergeOutput.Listen(static _ => { });

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    select.Send(t);
                    list.Send([mergeOutput.Map(static v => v + 100)]);
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        t.Send(7);
        s.Send(1);

        await Assert.That(select.Sample()).IsSameReferenceAs(s);
        await Assert.That(values).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    // A merge links its new list, and the link of a switch then makes a cycle. The merge keeps the
    // list that its cell keeps.
    [Test]
    public async Task ACycleOfASwitchLaterInTheTransactionUndoesTheListOfAnEarlierMerge()
    {
        StreamSink<int> s = Stream.CreateSink<int>();
        StreamSink<int> t = Stream.CreateSink<int>();
        CellSink<IReadOnlyList<Stream<int>>> list = Cell.CreateSink<IReadOnlyList<Stream<int>>>([s]);
        CellSink<Stream<int>> select = Cell.CreateSink<Stream<int>>(s);
        Stream<int> switchOutput = select.SwitchS();
        List<int> values = [];

        using IListener onMerge = list.OrElseStreams(static stream => stream)
            .Listen(v => Collect(values: values, value: v));

        using IListener onSwitch = switchOutput.Listen(static _ => { });

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    list.Send([t]);
                    select.Send(switchOutput.Map(static v => v + 100));
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        t.Send(7);
        s.Send(1);

        await Assert.That(list.Sample()[0]).IsSameReferenceAs(s);
        await Assert.That(values).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    // Each merge holds the output of the other, and the second link makes the cycle. The first link
    // must go too, thus each merge keeps its list.
    [Test]
    public async Task TwoMergesThatHoldEachOtherThrowAndKeepTheirLists()
    {
        StreamSink<int> s = Stream.CreateSink<int>();
        CellSink<IReadOnlyCollection<Stream<int>>> firstList = Cell.CreateSink<IReadOnlyCollection<Stream<int>>>([s]);
        CellSink<IReadOnlyCollection<Stream<int>>> secondList = Cell.CreateSink<IReadOnlyCollection<Stream<int>>>([s]);
        Stream<int> firstAdded = firstList.MergeStreams(static stream => stream).Map(static v => v.Sum() + 1);
        Stream<int> secondAdded = secondList.MergeStreams(static stream => stream).Map(static v => v.Sum() + 2);
        List<int> firstValues = [];
        List<int> secondValues = [];
        using IListener first = firstAdded.Listen(v => Collect(values: firstValues, value: v));
        using IListener second = secondAdded.Listen(v => Collect(values: secondValues, value: v));

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    firstList.Send([secondAdded]);
                    secondList.Send([firstAdded]);
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        s.Send(1);

        await Assert.That(firstValues).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
        await Assert.That(secondValues).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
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
