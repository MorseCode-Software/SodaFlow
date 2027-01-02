using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

/// <summary>
///     Covers the stop of a listener while a transaction runs. A stream that fires
///     queues one firing for each of its listeners. A listener that stops after
///     that, before its firing runs, must get nothing.
/// </summary>
public sealed class ListenerStopTests
{
    // The listener that Append gives stops the two listeners. The two are at one rank, and their
    // sequence is not a contract.
    [Test]
    public async Task TheListenerThatAppendGivesStopsTheTwoListeners()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<string> calls = [];

        IListener bothListener =
            Listener.Append(
                listener1: streamSink.Listen(v => calls.Add("a" + v)),
                listener2: streamSink.Listen(v => calls.Add("b" + v)));

        streamSink.Send(1);
        bothListener.Dispose();
        streamSink.Send(2);

        await Assert.That(calls).IsEquivalentTo(expected: ["a1", "b1"], ordering: CollectionOrdering.Any);
    }

    // CreateComposite takes a list and a sequence. Each form of the argument compiles with no
    // ambiguity: a list, an array, and a collection expression take the list, and a lazy sequence
    // takes the sequence. Each composite stops each of its listeners.
    [Test]
    public async Task EachFormOfTheListenersGivesACompositeThatStopsThem()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<string> calls = [];
        List<IListener> list = [streamSink.Listen(v => calls.Add("list" + v))];
        IListener[] array = [streamSink.Listen(v => calls.Add("array" + v))];
        string[] names = ["lazy1", "lazy2"];

        IListener[] compositeListeners =
        [
            Listener.CreateComposite(list),
            Listener.CreateComposite(array),
            Listener.CreateComposite([streamSink.Listen(v => calls.Add("expression" + v))]),
            Listener.CreateComposite(names.Select(name => streamSink.Listen(v => calls.Add(name + v))))
        ];

        streamSink.Send(1);

        foreach (IListener compositeListener in compositeListeners)
        {
            compositeListener.Dispose();
        }

        streamSink.Send(2);

        await Assert.That(calls)
            .IsEquivalentTo(
                expected: ["list1", "array1", "expression1", "lazy11", "lazy21"],
                ordering: CollectionOrdering.Any);
    }

    // The two listeners are at one rank, and their sequence is not a contract. Thus, the test
    // requires one call, and not a call of a given listener.
    [Test]
    public async Task OfTwoListenersThatStopEachOtherOnlyTheFirstRuns()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<string> calls = [];
        List<IListener> listeners = [];

        listeners.Add(
            streamSink.Listen(v =>
            {
                calls.Add("a" + v);
                listeners[1].Dispose();
            }));

        listeners.Add(
            streamSink.Listen(v =>
            {
                calls.Add("b" + v);
                listeners[0].Dispose();
            }));

        streamSink.Send(1);

        await Assert.That(calls.Count).IsEqualTo(1);
    }

    // The listener on the map is a rank above the listener on the sink. Thus, the map fires before
    // the first listener runs, and its firing waits in the queue when the first listener stops
    // the second.
    [Test]
    public async Task AListenerThatAnEarlierListenerStopsGetsNothing()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<string> calls = [];
        List<IListener> late = [];

        using IListener earlyListener = streamSink.Listen(v =>
        {
            calls.Add("early" + v);

            if (late.Count > 0)
            {
                late[0].Dispose();
                late.Clear();
            }
        });

        late.Add(streamSink.Map(static v => v * 10).Listen(v => calls.Add("late" + v)));

        streamSink.Send(1);
        streamSink.Send(2);

        await Assert.That(calls).IsEquivalentTo(expected: ["early1", "early2"], ordering: CollectionOrdering.Matching);
    }

    // The same with a stop from a different thread, which does not hold the transaction lock.
    // The stop returns before the queued firing runs. Thus, that firing must see it.
    [Test]
    public async Task AListenerThatADifferentThreadStopsDuringTheTransactionGetsNothing()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<string> calls = [];
        IListener lateListener = streamSink.Map(static v => v * 10).Listen(v => calls.Add("late" + v));

        using IListener earlyListener = streamSink.Listen(v =>
        {
            calls.Add("early" + v);

            Thread other = new(lateListener.Dispose);
            other.Start();
            other.Join();
        });

        streamSink.Send(1);

        await Assert.That(calls).IsEquivalentTo(expected: ["early1"], ordering: CollectionOrdering.Matching);
    }

    // A listener that a transaction makes after its stream fired gets the earlier firings again.
    // When it stops before that replay runs, it must get nothing.
    [Test]
    public async Task AListenerThatStopsBeforeItsReplayGetsNothing()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> calls = [];

        using IListener makerListener = streamSink.Listen(_ =>
        {
            IListener madeListener = streamSink.Listen(calls.Add);
            madeListener.Dispose();
        });

        streamSink.Send(1);

        await Assert.That(calls).IsEmpty();
    }
}
