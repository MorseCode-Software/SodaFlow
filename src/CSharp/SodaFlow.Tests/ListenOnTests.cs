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

    // The listener that throws has a higher rank than the posted listener. Thus, the posted
    // listener fires first, and the transaction fails after it.
    [Test]
    public async Task AStreamValueOfATransactionThatFailsAfterTheListenerDoesNotGetToThePostFunction()
    {
        Queue<Action> queue = new();
        StreamSink<int> inputStreamSink = Stream.CreateSink<int>();
        List<int> handled = [];
        using IListener listener = inputStreamSink.ListenOn(post: queue.Enqueue, handler: handled.Add);
        using IListener throwerListener = ThrowOnSeven(RankAfter(inputStreamSink));

        await Assert.That(() => inputStreamSink.Send(7)).ThrowsExactly<InvalidOperationException>();

        inputStreamSink.Send(8);
        RunAll(queue);

        await Assert.That(handled).IsEquivalentTo(expected: [8], ordering: CollectionOrdering.Matching);
    }

    // The listener that throws fires first. Thus, the posted listener does not fire.
    [Test]
    public async Task AStreamValueOfATransactionThatFailsBeforeTheListenerDoesNotGetToThePostFunction()
    {
        Queue<Action> queue = new();
        StreamSink<int> inputStreamSink = Stream.CreateSink<int>();
        List<int> handled = [];
        using IListener throwerListener = ThrowOnSeven(inputStreamSink);
        using IListener listener = inputStreamSink.ListenOn(post: queue.Enqueue, handler: handled.Add);

        await Assert.That(() => inputStreamSink.Send(7)).ThrowsExactly<InvalidOperationException>();

        inputStreamSink.Send(8);
        RunAll(queue);

        await Assert.That(handled).IsEquivalentTo(expected: [8], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ACellValueOfATransactionThatFailsAfterTheListenerDoesNotGetToThePostFunction()
    {
        Queue<Action> queue = new();
        CellSink<int> inputCellSink = Cell.CreateSink(5);
        List<int> handled = [];
        using IListener listener = inputCellSink.ListenOn(post: queue.Enqueue, handler: handled.Add);
        using IListener throwerListener = ThrowOnSeven(RankAfter(inputCellSink.Updates()));

        await Assert.That(() => inputCellSink.Send(7)).ThrowsExactly<InvalidOperationException>();

        inputCellSink.Send(8);
        RunAll(queue);

        await Assert.That(inputCellSink.Sample()).IsEqualTo(8);
        await Assert.That(handled).IsEquivalentTo(expected: [5, 8], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ACellValueOfATransactionThatFailsBeforeTheListenerDoesNotGetToThePostFunction()
    {
        Queue<Action> queue = new();
        CellSink<int> inputCellSink = Cell.CreateSink(5);
        List<int> handled = [];
        using IListener throwerListener = ThrowOnSeven(inputCellSink.Updates());
        using IListener listener = inputCellSink.ListenOn(post: queue.Enqueue, handler: handled.Add);

        await Assert.That(() => inputCellSink.Send(7)).ThrowsExactly<InvalidOperationException>();

        inputCellSink.Send(8);
        RunAll(queue);

        await Assert.That(inputCellSink.Sample()).IsEqualTo(8);
        await Assert.That(handled).IsEquivalentTo(expected: [5, 8], ordering: CollectionOrdering.Matching);
    }

    // Two posted listeners and two sends in one transaction. The post function gets the values in
    // the sequence of the firings, as the handlers of Listen get them.
    [Test]
    public async Task ThePostFunctionGetsTheValuesOfOneTransactionInTheSequenceOfTheFirings()
    {
        Queue<Action> queue = new();
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        List<string> committed = [];
        List<string> handled = [];
        using IListener firstCommittedListener = firstStreamSink.Listen(v => committed.Add($"first {v}"));
        using IListener secondCommittedListener = RankAfter(secondStreamSink).Listen(v => committed.Add($"second {v}"));

        using IListener firstPostedListener =
            firstStreamSink.ListenOn(post: queue.Enqueue, handler: v => handled.Add($"first {v}"));

        using IListener secondPostedListener =
            RankAfter(secondStreamSink).ListenOn(post: queue.Enqueue, handler: v => handled.Add($"second {v}"));

        Transaction.RunVoid(() =>
        {
            secondStreamSink.Send(2);
            firstStreamSink.Send(1);
        });

        RunAll(queue);

        await Assert.That(handled).IsEquivalentTo(expected: committed, ordering: CollectionOrdering.Matching);
    }

    // The post function of one listener throws. The transaction committed before SodaFlow called
    // that function. Thus, the caller gets the exception, the cell keeps the value, the other
    // posted listener gets the value, and the posted action runs.
    [Test]
    public async Task APostFunctionThatThrowsDoesNotUndoTheTransactionThatCommitted()
    {
        Queue<Action> queue = new();
        StreamSink<int> inputStreamSink = Stream.CreateSink<int>();
        Cell<int> heldCell = inputStreamSink.Hold(0);
        List<int> handled = [];
        bool posted = false;
        using IListener failingListener = inputStreamSink.ListenOn(post: ThrowWith("post"), handler: static _ => { });
        using IListener workingListener = inputStreamSink.ListenOn(post: queue.Enqueue, handler: handled.Add);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    inputStreamSink.Send(7);
                    Transaction.Post(() => posted = true);
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("post");

        RunAll(queue);

        await Assert.That(heldCell.Sample()).IsEqualTo(7);
        await Assert.That(handled).IsEquivalentTo(expected: [7], ordering: CollectionOrdering.Matching);
        await Assert.That(posted).IsTrue();
    }

    // Two post functions throw in one transaction. The caller gets each exception, in the sequence
    // of the firings.
    [Test]
    public async Task TwoPostFunctionsThatThrowGiveBothExceptions()
    {
        StreamSink<int> inputStreamSink = Stream.CreateSink<int>();
        Cell<int> heldCell = inputStreamSink.Hold(0);
        using IListener firstListener = inputStreamSink.ListenOn(post: ThrowWith("first"), handler: static _ => { });
        using IListener secondListener = inputStreamSink.ListenOn(post: ThrowWith("second"), handler: static _ => { });

        AggregateException? thrown =
            await Assert.That(() => inputStreamSink.Send(7)).ThrowsExactly<AggregateException>();

        // ReSharper disable once NullableWarningSuppressionIsUsed - ThrowsExactly failed the test if nothing threw.
        await Assert.That(thrown!.InnerExceptions.Count).IsEqualTo(2);
        await Assert.That(thrown.InnerExceptions[0].Message).IsEqualTo("first");
        await Assert.That(thrown.InnerExceptions[1].Message).IsEqualTo("second");
        await Assert.That(heldCell.Sample()).IsEqualTo(7);
    }

    // A posted action runs in a child transaction. The post function of a listener throws in that
    // child. The child committed before that call. Thus, the caller gets the exception, the cell
    // keeps the value of the child, and the action that the child posted runs.
    [Test]
    public async Task APostFunctionThatThrowsInAPostedActionDoesNotUndoThatAction()
    {
        StreamSink<int> inputStreamSink = Stream.CreateSink<int>();
        Cell<int> heldCell = inputStreamSink.Hold(0);
        bool postedByTheChild = false;
        using IListener failingListener = inputStreamSink.ListenOn(post: ThrowWith("post"), handler: static _ => { });

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                    Transaction.Post(() =>
                    {
                        inputStreamSink.Send(7);
                        Transaction.Post(() => postedByTheChild = true);
                    })))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("post");

        await Assert.That(heldCell.Sample()).IsEqualTo(7);
        await Assert.That(postedByTheChild).IsTrue();
    }

    // Each item of a split runs in a child transaction of its own. The post function of a listener
    // throws in the child of the first item. That child committed before the call. Thus, the caller
    // gets the exception, and the child of the second item runs.
    [Test]
    public async Task APostFunctionThatThrowsInASplitItemDoesNotStopTheNextItem()
    {
        StreamSink<IReadOnlyList<int>> inputStreamSink = Stream.CreateSink<IReadOnlyList<int>>();
        Stream<int> itemStream = Operational.Split<int, IReadOnlyList<int>>(inputStreamSink);
        List<int> seen = [];
        int calls = 0;
        using IListener seenListener = itemStream.Listen(seen.Add);

        using IListener failingListener = itemStream.ListenOn(
            post: action =>
            {
                if (calls++ == 0)
                {
                    throw new InvalidOperationException("post");
                }

                action();
            },
            handler: static _ => { });

        await Assert.That(() => inputStreamSink.Send([1, 2]))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("post");

        await Assert.That(seen).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
        await Assert.That(calls).IsEqualTo(2);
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

    // Four maps give the stream a rank above the rank of the source.
    private static Stream<int> RankAfter(Stream<int> sourceStream) =>
        sourceStream.Map(static v => v).Map(static v => v).Map(static v => v).Map(static v => v);

    private static IListener ThrowOnSeven(Stream<int> sourceStream) =>
        // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local - The throw is the test.
        sourceStream.Listen(static v =>
        {
            if (v == 7)
            {
                throw new InvalidOperationException("rejected");
            }
        });

    private static Action<Action> ThrowWith(string message) =>
        _ => throw new InvalidOperationException(message);

    private static void SendRange(StreamSink<int> streamSink, int start)
    {
        for (int i = start; i < start + 500; i++)
        {
            streamSink.Send(i);
        }
    }

#if NET
    // The reference assemblies of net472 do not have the read of the bytes that a thread allocated. Thus,
    // this test is for the newer target only.
    //
    // ListenOn posts each value with one object, which is the after-last action and carries the value.
    // Thus, a value costs no more than with a Listen whose handler queues a closure by hand. Before,
    // ListenOn allocated 72 bytes more for each value: two closures and three delegates.
    [Test]
    public async Task ListenOnAllocatesNoMoreForEachValueThanAListenThatQueuesByHand()
    {
        const int values = 1_000;
        Queue<Action> queue = new(values);
        StreamSink<int> listenOnStreamSink = Stream.CreateSink<int>();
        StreamSink<int> listenStreamSink = Stream.CreateSink<int>();

        // An array, thus the local function captures a reference that does not change.
        int[] sum = [0];

        using IListener listenOnListener = listenOnStreamSink.ListenOn(post: queue.Enqueue, handler: Add);
        using IListener listenListener = listenStreamSink.Listen(value => queue.Enqueue(() => Add(value)));

        // The first round runs each path to the full optimization of the JIT.
        for (int round = 0; round < 3; round++)
        {
            SendAndRun(listenOnStreamSink);
            SendAndRun(listenStreamSink);
        }

        long listenOn = SendAndRun(listenOnStreamSink) / values;
        long byHand = SendAndRun(listenStreamSink) / values;

        await Assert.That(listenOn).IsLessThanOrEqualTo(byHand);
        await Assert.That(sum[0]).IsGreaterThan(0);

        return;

        void Add(int value) => sum[0] += value;

        long SendAndRun(StreamSink<int> streamSink)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();

            for (int i = 0; i < values; i++)
            {
                streamSink.Send(i);
                RunAll(queue);
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }
#endif

    private static void RunAll(Queue<Action> queue)
    {
        while (queue.Count > 0)
        {
            queue.Dequeue()();
        }
    }
}
