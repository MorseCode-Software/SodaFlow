using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

/// <summary>
///     Covers the listener that gives each value to a post function, and runs the
///     handler where the queue of that function runs it.
/// </summary>
public sealed class ListenOnTests
{
    [Test]
    public async Task AStreamValueGoesToThePostFunctionAndNotToTheHandler()
    {
        Queue<Action> queue = new();
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> seen = [];
        using IListener listener = streamSink.ListenOn(post: queue.Enqueue, handler: seen.Add);

        streamSink.Send(1);
        streamSink.Send(2);

        await Assert.That(seen).IsEmpty();
        await Assert.That(queue.Count).IsEqualTo(2);

        RunAll(queue);

        await Assert.That(seen).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ACellGivesItsCurrentValueAndThenEachUpdate()
    {
        Queue<Action> queue = new();
        CellSink<int> cellSink = Cell.CreateSink(5);
        List<int> seen = [];
        using IListener listener = cellSink.ListenOn(post: queue.Enqueue, handler: seen.Add);

        cellSink.Send(6);
        RunAll(queue);

        await Assert.That(seen).IsEquivalentTo(expected: [5, 6], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AValueInTheQueueAtDisposeDoesNotGetToTheHandler()
    {
        Queue<Action> queue = new();
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> seen = [];
        IListener listener = streamSink.ListenOn(post: queue.Enqueue, handler: seen.Add);

        streamSink.Send(1);
        listener.Dispose();
        streamSink.Send(2);

        await Assert.That(queue.Count).IsEqualTo(1).Because("the value of the send before Dispose is in the queue");

        RunAll(queue);

        await Assert.That(seen).IsEmpty();
    }

    // A handler of Listen that sends throws. A queue that runs out of the transaction runs the
    // handler with no transaction open. Thus, its send goes into a transaction of its own.
    [Test]
    public async Task TheHandlerCanSendWhenTheQueueRunsOutOfTheTransaction()
    {
        Queue<Action> queue = new();
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> targetStreamSink = Stream.CreateSink<int>();
        List<int> seen = [];
        using IListener targetListener = targetStreamSink.Listen(seen.Add);

        using IListener sourceListener =
            sourceStreamSink.ListenOn(post: queue.Enqueue, handler: v => targetStreamSink.Send(v * 10));

        sourceStreamSink.Send(1);
        sourceStreamSink.Send(2);
        RunAll(queue);

        await Assert.That(seen).IsEquivalentTo(expected: [10, 20], ordering: CollectionOrdering.Matching);
    }

    // The post function runs in the transaction, with the lock held. Thus, the queue gets the
    // values in the sequence of the transactions, also from two threads. A Listen handler also runs
    // in the transaction, and it records that sequence.
    [Test]
    public async Task TheQueueGetsTheValuesInTheSequenceOfTheTransactionsFromTwoThreads()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> committed = [];
        List<int> posted = [];
        List<int> seen = [];
        Queue<Action> queue = new();

        // The two lists and the queue change only in a transaction, which holds the lock of the full
        // process. Thus, a lock of their own is not necessary.
        using IListener firstListener = streamSink.Listen(committed.Add);

        using IListener secondListener = streamSink.ListenOn(
            post: a =>
            {
                posted.Add(posted.Count);
                queue.Enqueue(a);
            },
            handler: seen.Add);

        await Task.WhenAll(
            Task.Run(() => SendRange(streamSink: streamSink, start: 0)),
            Task.Run(() => SendRange(streamSink: streamSink, start: 1000)));

        RunAll(queue);

        await Assert.That(posted.Count).IsEqualTo(1000);
        await Assert.That(seen).IsEquivalentTo(expected: committed, ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AStreamThatIsNullThrows() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(static () => ((Stream<int>)null!).ListenOn(post: static a => a(), handler: static _ => { }))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("stream");

    [Test]
    public async Task APostFunctionThatIsNullOnAStreamThrows() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(static () => Stream.CreateSink<int>().ListenOn(post: null!, handler: static _ => { }))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("post");

    [Test]
    public async Task AHandlerThatIsNullOnAStreamThrows() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(static () => Stream.CreateSink<int>().ListenOn(post: static a => a(), handler: null!))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("handler");

    [Test]
    public async Task ACellThatIsNullThrows() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(static () => ((Cell<int>)null!).ListenOn(post: static a => a(), handler: static _ => { }))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("cell");

    [Test]
    public async Task APostFunctionThatIsNullOnACellThrows() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(static () => Cell.CreateSink(0).ListenOn(post: null!, handler: static _ => { }))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("post");

    [Test]
    public async Task AHandlerThatIsNullOnACellThrows() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(static () => Cell.CreateSink(0).ListenOn(post: static a => a(), handler: null!))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("handler");

    private static void SendRange(StreamSink<int> streamSink, int start)
    {
        for (int i = start; i < start + 500; i++)
        {
            streamSink.Send(i);
        }
    }

    private static void RunAll(Queue<Action> queue)
    {
        while (queue.Count > 0)
        {
            queue.Dequeue()();
        }
    }
}
