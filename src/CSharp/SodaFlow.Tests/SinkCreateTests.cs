using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

/// <summary>
///     Covers the factories on the names of the sinks. Each gives the sink that
///     <c>CreateSink</c> gives.
/// </summary>
public sealed class SinkCreateTests
{
    [Test]
    public async Task StreamSinkCreateGivesASinkThatRefusesASecondSend()
    {
        StreamSink<int> streamSink = StreamSink.Create<int>();
        List<int> values = [];

        using IListener listener = streamSink.Listen(values.Add);

        streamSink.Send(1);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    streamSink.Send(2);
                    streamSink.Send(3);
                }))
            .Throws<InvalidOperationException>();

        await Assert.That(values).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task StreamSinkCreateWithAFunctionPutsTheValuesTogether()
    {
        StreamSink<string> streamSink = StreamSink.Create<string>(static (first, second) => first + second);
        List<string> values = [];

        using IListener listener = streamSink.Listen(values.Add);

        Transaction.RunVoid(() =>
        {
            streamSink.Send("a");
            streamSink.Send("b");
        });

        await Assert.That(values).IsEquivalentTo(expected: ["ab"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task StreamSinkCreateWithKeepLatestKeepsTheLastValue()
    {
        StreamSink<string> streamSink = StreamSink.Create(StreamSink<string>.KeepLatest);
        List<string> values = [];

        using IListener listener = streamSink.Listen(values.Add);

        Transaction.RunVoid(() =>
        {
            streamSink.Send("a");
            streamSink.Send("b");
            streamSink.Send("c");
        });

        streamSink.Send("d");

        await Assert.That(values).IsEquivalentTo(expected: ["c", "d"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task CellSinkCreateHoldsTheLastValue()
    {
        CellSink<string> cellSink = CellSink.Create("start");

        CellSink<string> coalescedCellSink =
            CellSink.Create(initialValue: "start", coalesce: static (first, second) => first + second);

        await Assert.That(cellSink.Sample()).IsEqualTo("start");

        Transaction.RunVoid(() =>
        {
            cellSink.Send("a");
            cellSink.Send("b");
            coalescedCellSink.Send("a");
            coalescedCellSink.Send("b");
        });

        await Assert.That(cellSink.Sample()).IsEqualTo("b");
        await Assert.That(coalescedCellSink.Sample()).IsEqualTo("ab");
    }

    [Test]
    public async Task BehaviorSinkCreateHoldsTheLastValue()
    {
        BehaviorSink<string> behaviorSink = BehaviorSink.Create("start");

        BehaviorSink<string> coalescedBehaviorSink =
            BehaviorSink.Create(initialValue: "start", coalesce: static (first, second) => first + second);

        await Assert.That(behaviorSink.Sample()).IsEqualTo("start");

        Transaction.RunVoid(() =>
        {
            behaviorSink.Send("a");
            behaviorSink.Send("b");
            coalescedBehaviorSink.Send("a");
            coalescedBehaviorSink.Send("b");
        });

        await Assert.That(behaviorSink.Sample()).IsEqualTo("b");
        await Assert.That(coalescedBehaviorSink.Sample()).IsEqualTo("ab");
    }
}
