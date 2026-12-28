using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class TransactionTests
{
    /// <summary>
    ///     Runs an action in one transaction, and then sends on a sink whose listener
    ///     throws. Thus, the transaction fails while it propagates, which is the
    ///     failure that drops a posted action.
    /// </summary>
    /// <param name="inTransaction">Runs with the failing transaction open.</param>
    /// <returns>The exception that the transaction gave.</returns>
    private static Exception RunFailingTransaction(Action inTransaction)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        IListener listener = streamSink.Listen(static _ => throw new InvalidOperationException("listener"));

        try
        {
            Transaction.RunVoid(() =>
            {
                inTransaction();

                streamSink.Send(1);
            });
        }
        catch (Exception e)
        {
            return e;
        }
        finally
        {
            listener.Dispose();
        }

        throw new InvalidOperationException("The transaction did not fail.");
    }

    // A listener that fails each transaction in which the stream fires. The two maps put it after
    // an operation that listens to the stream directly.
    private static IListener ThrowAfterTheDefer(Stream<int> stream) =>
        stream.Map(static value => value)
            .Map(static value => value)
            .Listen(static _ => throw new InvalidOperationException("listener"));

    [Test]
    public async Task PostWithReleaseRunsTheReleaseWhereTheTransactionFails()
    {
        bool ran = false;
        Exception? cause = null;

        Exception thrown =
            RunFailingTransaction(() => Transaction.Post(action: () => ran = true, onFailure: e => cause = e));

        await Assert.That(ran).IsFalse().Because("a transaction that fails does not run a posted action");

        await Assert.That(cause)
            .IsSameReferenceAs(thrown)
            .Because("the release gets the exception of the transaction");
    }

    [Test]
    public async Task PostWithReleaseRunsNoReleaseWhereTheActionCompletes()
    {
        bool ran = false;
        bool released = false;

        Transaction.RunVoid(() => Transaction.Post(action: () => ran = true, onFailure: _ => released = true));

        await Assert.That(ran).IsTrue();

        await Assert.That(released)
            .IsFalse()
            .Because("an action that completes keeps its promise, thus the release does not run");
    }

    [Test]
    public async Task PostWithReleaseRunsTheReleaseWhereTheActionThrows()
    {
        InvalidOperationException thrown = new("the action fails");
        Exception? cause = null;

        try
        {
            Transaction.RunVoid(() => Transaction.Post(action: () => throw thrown, onFailure: e => cause = e));
        }
        catch (Exception)
        {
            // The throw of the action fails the transaction, and this test is about the release.
        }

        await Assert.That(cause)
            .IsSameReferenceAs(thrown)
            .Because("the release gets the exception of the action where the action throws");
    }

    [Test]
    public async Task PostWithReleaseWithNoTransactionRunsTheActionAndNoRelease()
    {
        bool ran = false;
        bool released = false;

        Transaction.Post(action: () => ran = true, onFailure: _ => released = true);

        await Assert.That(ran).IsTrue().Because("a post with no transaction open runs the action now");
        await Assert.That(released).IsFalse();
    }

    [Test]
    public async Task PostWithReleaseWithNoTransactionRunsTheReleaseWhereTheActionThrows()
    {
        InvalidOperationException thrown = new("the action fails");
        Exception? cause = null;
        Exception? fromPost = null;

        try
        {
            Transaction.Post(action: () => throw thrown, onFailure: e => cause = e);
        }
        catch (Exception e)
        {
            fromPost = e;
        }

        await Assert.That(cause).IsSameReferenceAs(thrown).Because("the release gets the cause");

        await Assert.That(fromPost)
            .IsSameReferenceAs(thrown)
            .Because("the caller still gets the exception of the action");
    }

    [Test]
    public async Task PostWithReleaseKeepsTheThrowFromTheRelease()
    {
        NotSupportedException fromRelease = new("the release fails");

        Exception thrown =
            RunFailingTransaction(() =>
                Transaction.Post(
                    action: static () =>
                    {
                    },
                    onFailure: _ => throw fromRelease));

        await Assert.That(thrown)
            .IsTypeOf<AggregateException>()
            .Because("a throw from the release does not replace the exception that caused it");

        AggregateException aggregate = (AggregateException)thrown;

        await Assert.That(aggregate.InnerExceptions.Count).IsEqualTo(2);

        await Assert.That(aggregate.InnerExceptions[0])
            .IsTypeOf<InvalidOperationException>()
            .Because("the cause comes first");

        await Assert.That(aggregate.InnerExceptions[1]).IsSameReferenceAs(fromRelease);
    }

    // A posted action runs in a transaction of its own. A throw from it fails that transaction, as a
    // throw from the body of a transaction does. Before, the throw closed the child transaction, and
    // the sends before the throw reached the graph.
    [Test]
    public async Task APostedActionThatThrowsDeliversNoneOfItsSends()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> seen = [];
        using IListener listener = streamSink.Listen(seen.Add);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                    Transaction.Post(() =>
                    {
                        streamSink.Send(2);
                        throw new InvalidOperationException("post");
                    })))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(seen).IsEmpty();
    }

    [Test]
    public async Task APostedActionThatThrowsLeavesACellAtItsValue()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                    Transaction.Post(() =>
                    {
                        cellSink.Send(9);
                        throw new InvalidOperationException("post");
                    })))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(cellSink.Sample()).IsEqualTo(0);
    }

    // With no transaction open, the action runs now through Apply, which always discarded. This
    // holds the two paths to the same rule.
    [Test]
    public async Task APostedActionThatThrowsWithNoTransactionOpenDeliversNoneOfItsSends()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> seen = [];
        using IListener listener = streamSink.Listen(seen.Add);

        await Assert.That(() =>
                Transaction.Post(() =>
                {
                    streamSink.Send(3);
                    throw new InvalidOperationException("post");
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(seen).IsEmpty();
    }

    // Each posted action is a transaction of its own, and the transaction that posted it committed
    // before. Thus, a throw from one posted action does not stop the posted actions after it.
    [Test]
    public async Task APostedActionThatThrowsDoesNotStopThePostedActionsAfterIt()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> seen = [];
        using IListener listener = streamSink.Listen(seen.Add);
        InvalidOperationException thrown = new("first");

        InvalidOperationException? caught =
            await Assert.That(() =>
                    Transaction.RunVoid(() =>
                    {
                        Transaction.Post(() => throw thrown);
                        Transaction.Post(() => streamSink.Send(5));
                    }))
                .ThrowsExactly<InvalidOperationException>();

        await Assert.That(caught).IsSameReferenceAs(thrown);
        await Assert.That(seen).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
    }

    // The posted action after the throw runs and completes. Thus, its release does not run.
    [Test]
    public async Task APostedActionAfterOneThatThrowsRunsNoRelease()
    {
        bool ran = false;
        bool released = false;

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    Transaction.Post(static () => throw new InvalidOperationException("first"));
                    Transaction.Post(action: () => ran = true, onFailure: _ => released = true);
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(ran).IsTrue();
        await Assert.That(released).IsFalse();
    }

    // Each throw comes out, in the sequence of the posted actions.
    [Test]
    public async Task ThePostedActionsThatThrowComeOutTogether()
    {
        InvalidOperationException first = new("first");
        NotSupportedException second = new("second");

        AggregateException? aggregate =
            await Assert.That(() =>
                    Transaction.RunVoid(() =>
                    {
                        Transaction.Post(() => throw first);
                        Transaction.Post(() => throw second);
                    }))
                .ThrowsExactly<AggregateException>();

        await Assert.That(aggregate?.InnerExceptions.Count).IsEqualTo(2);
        await Assert.That(aggregate?.InnerExceptions[0]).IsSameReferenceAs(first);
        await Assert.That(aggregate?.InnerExceptions[1]).IsSameReferenceAs(second);
    }

    // A posted action runs in a transaction of its own, and a transaction that fails drops the
    // actions that it posted. Before, a post from a posted action went directly into the queue of
    // the first transaction. The failure of the posted action left it there.
    [Test]
    public async Task APostedActionThatThrowsRunsNoneOfItsPosts()
    {
        bool ran = false;

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                    Transaction.Post(() =>
                    {
                        Transaction.Post(() => ran = true);

                        throw new InvalidOperationException("post");
                    })))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(ran).IsFalse();
    }

    // The post kept no promise, thus its release runs, with the exception that failed the posted
    // action.
    [Test]
    public async Task APostedActionThatThrowsRunsTheReleaseOfEachOfItsPosts()
    {
        InvalidOperationException thrown = new("post");
        bool ran = false;
        List<Exception> causes = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                    Transaction.Post(() =>
                    {
                        Transaction.Post(action: () => ran = true, onFailure: causes.Add);
                        Transaction.Post(action: () => ran = true, onFailure: causes.Add);

                        throw thrown;
                    })))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(ran).IsFalse();
        await Assert.That(causes.Count).IsEqualTo(2);
        await Assert.That(causes[0]).IsSameReferenceAs(thrown);
        await Assert.That(causes[1]).IsSameReferenceAs(thrown);
    }

    // The same rule as for the first transaction: a throw from the release comes out after the
    // exception that caused it.
    [Test]
    public async Task APostedActionThatThrowsKeepsTheThrowFromTheReleaseOfItsPost()
    {
        InvalidOperationException thrown = new("post");
        NotSupportedException fromRelease = new("the release fails");

        AggregateException? aggregate =
            await Assert.That(() =>
                    Transaction.RunVoid(() =>
                        Transaction.Post(() =>
                        {
                            Transaction.Post(
                                action: static () =>
                                {
                                },
                                onFailure: _ => throw fromRelease);

                            throw thrown;
                        })))
                .ThrowsExactly<AggregateException>();

        await Assert.That(aggregate?.InnerExceptions.Count).IsEqualTo(2);
        await Assert.That(aggregate?.InnerExceptions[0]).IsSameReferenceAs(thrown);
        await Assert.That(aggregate?.InnerExceptions[1]).IsSameReferenceAs(fromRelease);
    }

    // A release runs after the transaction lock is free, with no transaction open. Thus, a send
    // from it opens a transaction of its own and arrives. Before, the release of a posted action
    // that threw ran in the drain of the first transaction, which had sent its values, and the
    // send went nowhere.
    [Test]
    public async Task TheReleaseOfAPostedActionThatThrowsCanSend()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> seen = [];
        using IListener listener = streamSink.Listen(seen.Add);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                    Transaction.Post(
                        action: static () => throw new InvalidOperationException("post"),
                        onFailure: _ => streamSink.Send(5))))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(seen).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
    }

    // The same where the body of the transaction throws. Before, the release ran while the failed
    // transaction was open, and the send went into it.
    [Test]
    public async Task TheReleaseOfAPostThatAFailedBodyDropsCanSend()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> seen = [];
        using IListener listener = streamSink.Listen(seen.Add);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    Transaction.Post(
                        action: static () =>
                        {
                        },
                        onFailure: _ => streamSink.Send(5));

                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(seen).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
    }

    // The same with no transaction open, where the posted action runs at once and throws. Before,
    // the release ran in the transaction of that action, which then failed, and the send went with
    // it.
    [Test]
    public async Task TheReleaseOfAPostWithNoTransactionOpenCanSend()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> seen = [];
        using IListener listener = streamSink.Listen(seen.Add);

        await Assert.That(() =>
                Transaction.Post(
                    action: static () => throw new InvalidOperationException("post"),
                    onFailure: _ => streamSink.Send(5)))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(seen).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
    }

    // A release runs after the drain, thus after the posted actions that come after the one that
    // threw. Before, it ran in place, before them.
    [Test]
    public async Task AReleaseRunsAfterThePostedActionsAfterIt()
    {
        List<string> order = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    Transaction.Post(
                        action: static () => throw new InvalidOperationException("post"),
                        onFailure: _ => order.Add("release"));

                    Transaction.Post(() => order.Add("second post"));
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(order)
            .IsEquivalentTo(expected: ["second post", "release"], ordering: CollectionOrdering.Matching);
    }

    // With no transaction open, a throw from the release comes out after the throw of the posted
    // action, in one AggregateException, as in each other path.
    [Test]
    public async Task APostWithNoTransactionOpenKeepsTheThrowFromItsRelease()
    {
        InvalidOperationException thrown = new("post");
        NotSupportedException fromRelease = new("the release fails");

        AggregateException? aggregate =
            await Assert.That(() =>
                    Transaction.Post(action: () => throw thrown, onFailure: _ => throw fromRelease))
                .ThrowsExactly<AggregateException>();

        await Assert.That(aggregate?.InnerExceptions.Count).IsEqualTo(2);
        await Assert.That(aggregate?.InnerExceptions[0]).IsSameReferenceAs(thrown);
        await Assert.That(aggregate?.InnerExceptions[1]).IsSameReferenceAs(fromRelease);
    }

    // Two posted actions throw in one drain, and the release of each throws. The throws of the
    // drain come out first, in one AggregateException, and the throws of the releases come after
    // that one, because the releases run after the lock is free. Before, each throw of a release
    // came after the throw of its own posted action, in one flat AggregateException.
    [Test]
    public async Task TheThrowsOfTheReleasesComeAfterTheThrowsOfTheDrain()
    {
        InvalidOperationException first = new("first post");
        InvalidOperationException second = new("second post");
        NotSupportedException firstRelease = new("first release");
        NotSupportedException secondRelease = new("second release");

        AggregateException? aggregate =
            await Assert.That(() =>
                    Transaction.RunVoid(() =>
                    {
                        Transaction.Post(action: () => throw first, onFailure: _ => throw firstRelease);
                        Transaction.Post(action: () => throw second, onFailure: _ => throw secondRelease);
                    }))
                .ThrowsExactly<AggregateException>();

        await Assert.That(aggregate?.InnerExceptions.Count).IsEqualTo(3);

        AggregateException? drain = aggregate?.InnerExceptions[0] as AggregateException;

        await Assert.That(drain?.InnerExceptions.Count).IsEqualTo(2);
        await Assert.That(drain?.InnerExceptions[0]).IsSameReferenceAs(first);
        await Assert.That(drain?.InnerExceptions[1]).IsSameReferenceAs(second);
        await Assert.That(aggregate?.InnerExceptions[1]).IsSameReferenceAs(firstRelease);
        await Assert.That(aggregate?.InnerExceptions[2]).IsSameReferenceAs(secondRelease);
    }

    // The posted action here does not throw. A listener throws while its transaction propagates
    // the send, which is the other cause of a failure of that transaction.
    [Test]
    public async Task APostedActionWhoseTransactionFailsRunsNoneOfItsPosts()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        using IListener
            throwerListener = streamSink.Listen(static _ => throw new InvalidOperationException("listener"));

        bool ran = false;

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                    Transaction.Post(() =>
                    {
                        Transaction.Post(() => ran = true);
                        streamSink.Send(1);
                    })))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(ran).IsFalse();
    }

    // The failure takes only the posts of the posted action that failed. The posts of the first
    // transaction, and of the posted actions before and after it, run in the sequence that they
    // had.
    [Test]
    public async Task APostedActionThatThrowsLeavesThePostsOfTheOtherPostedActions()
    {
        List<string> ran = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    Transaction.Post(() => Transaction.Post(() => ran.Add("from the first")));

                    Transaction.Post(() =>
                    {
                        Transaction.Post(() => ran.Add("from the second"));

                        throw new InvalidOperationException("the second fails");
                    });

                    Transaction.Post(() => Transaction.Post(() => ran.Add("from the third")));
                    Transaction.Post(() => ran.Add("the fourth"));
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(ran)
            .IsEquivalentTo(
                expected: ["the fourth", "from the first", "from the third"],
                ordering: CollectionOrdering.Matching);
    }

    // Defer gives its value a transaction of its own, through the same queue as a split. The two
    // maps put the listener that throws after the defer. Thus, the defer queues the value before
    // the throw. This holds the first transaction to the rule of the test after it.
    [Test]
    public async Task ATransactionThatFailsDefersNoValue()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> seen = [];
        using IListener listener = Operational.Defer(streamSink).Listen(seen.Add);
        using IListener throwerListener = ThrowAfterTheDefer(streamSink);

        await Assert.That(() => streamSink.Send(1)).ThrowsExactly<InvalidOperationException>();

        await Assert.That(seen).IsEmpty();
    }

    [Test]
    public async Task APostedActionWhoseTransactionFailsDefersNoValue()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> seen = [];
        using IListener listener = Operational.Defer(streamSink).Listen(seen.Add);
        using IListener throwerListener = ThrowAfterTheDefer(streamSink);

        await Assert.That(() => Transaction.RunVoid(() => Transaction.Post(() => streamSink.Send(1))))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(seen).IsEmpty();
    }

    // The first transaction here defers nothing itself, thus it has no queue for splits when the
    // posted action runs. The posted action makes that queue, and the first transaction must
    // keep it, or the listener does not get the value.
    [Test]
    public async Task APostedActionThatCommitsDefersItsValue()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> seen = [];
        using IListener listener = Operational.Defer(streamSink).Listen(seen.Add);

        Transaction.RunVoid(() => Transaction.Post(() => streamSink.Send(1)));

        await Assert.That(seen).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    // The first transaction here posts nothing itself, thus the item 1 makes the queue for posts,
    // and the item 1 is the one that fails. Its post must not run, and the release of that post
    // must run. The posts of the items 2 and 3 run.
    [Test]
    public async Task TheFirstSplitItemToPostCanFail()
    {
        StreamSink<List<int>> streamSink = Stream.CreateSink<List<int>>();
        Stream<int> itemsStream = Operational.Split<int, List<int>>(streamSink);
        List<int> posted = [];
        List<int> released = [];

        using IListener listener =
            itemsStream.Listen(item =>
                Transaction.Post(action: () => posted.Add(item), onFailure: _ => released.Add(item)));

        using IListener throwerListener =
            itemsStream.Map(static item => item)
                .Map(static item => item)
                .Filter(static item => item == 1)
                .Listen(static _ => throw new InvalidOperationException("1"));

        await Assert.That(() => streamSink.Send([1, 2, 3])).ThrowsExactly<InvalidOperationException>();

        await Assert.That(posted).IsEquivalentTo(expected: [2, 3], ordering: CollectionOrdering.Matching);
        await Assert.That(released).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    // A split item also has a transaction of its own. The item 2 fails that transaction after its
    // listener posted, and the posts of the items 1 and 3 run.
    [Test]
    public async Task ASplitItemWhoseTransactionFailsRunsNoneOfItsPosts()
    {
        StreamSink<List<int>> streamSink = Stream.CreateSink<List<int>>();
        Stream<int> itemsStream = Operational.Split<int, List<int>>(streamSink);
        List<int> posted = [];
        using IListener listener = itemsStream.Listen(item => Transaction.Post(() => posted.Add(item)));

        using IListener throwerListener =
            itemsStream.Map(static item => item)
                .Map(static item => item)
                .Filter(static item => item == 2)
                .Listen(static _ => throw new InvalidOperationException("2"));

        await Assert.That(() => streamSink.Send([1, 2, 3])).ThrowsExactly<InvalidOperationException>();

        await Assert.That(posted).IsEquivalentTo(expected: [1, 3], ordering: CollectionOrdering.Matching);
    }

    // The transaction of each item queues the deferred value of that item. The item 2 fails its
    // transaction after that. Thus, the listener gets 1 and 3 only.
    [Test]
    public async Task ASplitItemWhoseTransactionFailsDefersNoValue()
    {
        StreamSink<List<int>> streamSink = Stream.CreateSink<List<int>>();
        Stream<int> itemsStream = Operational.Split<int, List<int>>(streamSink);
        List<int> seen = [];
        using IListener listener = Operational.Defer(itemsStream).Listen(seen.Add);

        using IListener throwerListener =
            itemsStream.Map(static item => item)
                .Map(static item => item)
                .Filter(static item => item == 2)
                .Listen(static _ => throw new InvalidOperationException("2"));

        await Assert.That(() => streamSink.Send([1, 2, 3])).ThrowsExactly<InvalidOperationException>();

        await Assert.That(seen).IsEquivalentTo(expected: [1, 3], ordering: CollectionOrdering.Matching);
    }

    // Two splits in one transaction share the transactions of their items. The items at one
    // position of each list fire together, and the positions come in their sequence. The merge
    // shows the two that fire together as one value.
    [Test]
    public async Task TwoSplitsOfOneTransactionFireTheirItemsPositionByPosition()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();

        Stream<string> twoStream =
            Operational.Split<string, List<string>>(sourceStreamSink.Map(static _ => new List<string> { "a0", "a1" }));

        Stream<string> threeStream =
            Operational.Split<string, List<string>>(
                sourceStreamSink.Map(static _ => new List<string> { "b0", "b1", "b2" }));

        List<string> seen = [];

        using IListener listener =
            twoStream.Merge(stream2: threeStream, f: static (a, b) => a + "+" + b).Listen(seen.Add);

        sourceStreamSink.Send(1);

        await Assert.That(seen)
            .IsEquivalentTo(expected: ["a0+b0", "a1+b1", "b2"], ordering: CollectionOrdering.Matching);
    }

    // The same with lists that are long. The drain puts the items of the two lists in the sequence
    // of their positions. With lists of this length, an incorrect sort shows as an item out of
    // sequence.
    [Test]
    public async Task TwoLongSplitsOfOneTransactionFireTheirItemsPositionByPosition()
    {
        const int fewer = 300;
        const int more = 500;
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();

        Stream<string> shorterStream =
            Operational.Split<string, List<string>>(
                sourceStreamSink.Map(static _ =>
                    Enumerable.Range(start: 0, count: fewer).Select(static i => "a" + i).ToList()));

        Stream<string> longerStream =
            Operational.Split<string, List<string>>(
                sourceStreamSink.Map(static _ =>
                    Enumerable.Range(start: 0, count: more).Select(static i => "b" + i).ToList()));

        List<string> seen = [];

        using IListener listener =
            shorterStream.Merge(stream2: longerStream, f: static (a, b) => a + "+" + b).Listen(seen.Add);

        sourceStreamSink.Send(1);

        List<string> expected =
        [
            .. Enumerable.Range(start: 0, count: more).Select(static i => i < fewer ? "a" + i + "+b" + i : "b" + i)
        ];

        await Assert.That(seen).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    // Each item of the split defers its value, and the deferred values of one round share a
    // transaction. The listener gets them in the sequence of the items.
    [Test]
    public async Task ADeferFromEachSplitItemDeliversTheValuesInTheSequenceOfTheItems()
    {
        StreamSink<List<int>> streamSink = Stream.CreateSink<List<int>>();
        List<int> seen = [];
        using IListener listener = Operational.Defer(Operational.Split<int, List<int>>(streamSink)).Listen(seen.Add);

        streamSink.Send([1, 2, 3]);
        streamSink.Send([4, 5]);

        await Assert.That(seen).IsEquivalentTo(expected: [1, 2, 3, 4, 5], ordering: CollectionOrdering.Matching);
    }

    // Four rounds of deferred work, one after the other, and two transactions that each start
    // them. A queue that the drain uses again must hold nothing from the round before.
    [Test]
    public async Task ADeferOfADeferOfADeferOfADeferDeliversEachValueOneTime()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> seen = [];

        using IListener listener =
            Operational.Defer(Operational.Defer(Operational.Defer(Operational.Defer(streamSink)))).Listen(seen.Add);

        streamSink.Send(7);
        streamSink.Send(8);

        await Assert.That(seen).IsEquivalentTo(expected: [7, 8], ordering: CollectionOrdering.Matching);
    }

    // This sends two lists into a split, then a defer, then a second split. The defer puts the
    // two lists in one transaction. Thus, the second split gets each position two times, and the
    // drain must put them in sequence. The two items at one position fire in one transaction, in
    // the sequence that the lists had. A sort that does not keep that sequence shows here.
    [Test]
    public async Task ItemsAtOnePositionKeepTheSequenceInWhichTheyWereSplit()
    {
        const int count = 200;
        StreamSink<List<List<int>>> streamSink = Stream.CreateSink<List<List<int>>>();
        Stream<List<int>> togetherStream = Operational.Defer(Operational.Split<List<int>, List<List<int>>>(streamSink));
        List<int> seen = [];
        using IListener listener = Operational.Split<int, List<int>>(togetherStream).Listen(seen.Add);

        streamSink.Send(
        [
            [.. Enumerable.Range(start: 0, count: count)],
            [.. Enumerable.Range(start: 1000, count: count)]
        ]);

        List<int> expected =
        [
            .. Enumerable.Range(start: 0, count: count).SelectMany(static i => new[] { i, 1000 + i })
        ];

        await Assert.That(seen).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    // A split gives each item a transaction of its own, after the transaction that split them. A
    // listener that throws for one item does not stop the items after it.
    [Test]
    public async Task ASplitItemThatFailsDoesNotStopTheItemsAfterIt()
    {
        StreamSink<List<string>> streamSink = Stream.CreateSink<List<string>>();
        Stream<string> itemsStream = Operational.Split<string, List<string>>(streamSink);
        List<string> seen = [];

        using IListener listener = itemsStream.Listen(item =>
        {
            seen.Add(item);

            if (item == "b")
            {
                throw new InvalidOperationException("b");
            }
        });

        await Assert.That(() => streamSink.Send(["a", "b", "c"])).ThrowsExactly<InvalidOperationException>();

        await Assert.That(seen).IsEquivalentTo(expected: ["a", "b", "c"], ordering: CollectionOrdering.Matching);
    }

    // A value that goes back to its own source through a defer makes one more round of deferred
    // work each time. With nothing that stops it, the drain comes to its limit and throws. Before,
    // the call that closed the loop did not return.
    [Test]
    public async Task ADeferThatFeedsItselfWithNoEndThrows() =>
        await Assert.That(static () =>
            {
                _ = Cell.Loop<int>().WithoutCaptures(static l => Operational.Defer(Operational.Value(l)).Hold(0));
            })
            .ThrowsExactly<DeferredChainLimitException>();

    // The same chain with a filter that stops it. Each step is one round of deferred work.
    [Test]
    public async Task ADeferThatFeedsItselfAndStopsReturns()
    {
        Cell<int> countCell =
            Cell.Loop<int>()
                .WithoutCaptures(static l =>
                    Operational.Defer(Operational.Value(l))
                        .Filter(static v => v < 1000)
                        .Map(static v => v + 1)
                        .Hold(0));

        await Assert.That(countCell.Sample()).IsEqualTo(1000);
    }

    // A posted action that posts itself is a chain also.
    [Test]
    public async Task APostedActionThatPostsItselfWithNoEndThrows()
    {
        await Assert.That(static () => Transaction.RunVoid(static () => Transaction.Post(PostAgain)))
            .ThrowsExactly<DeferredChainLimitException>();

        return;

        static void PostAgain() => Transaction.Post(PostAgain);
    }

    // The post that remains at the limit does not run. Thus, its release runs, with the
    // exception of the limit as the cause.
    [Test]
    public async Task APostThatRemainsAtTheLimitRunsItsRelease()
    {
        List<Exception> causes = [];

        await Assert.That(() => Transaction.RunVoid(PostAgain)).ThrowsExactly<DeferredChainLimitException>();

        await Assert.That(causes.Count).IsEqualTo(1);
        await Assert.That(causes[0]).IsTypeOf<DeferredChainLimitException>();

        return;

        void PostAgain() => Transaction.Post(action: PostAgain, onFailure: causes.Add);
    }

    // A release that throws at the limit does not hide the limit. The exception of the limit comes
    // out first, and the exception of the release comes out after it.
    [Test]
    public async Task AReleaseThatThrowsAtTheLimitComesOutAfterTheLimit()
    {
        NotSupportedException thrown = new("release");

        AggregateException? aggregate =
            await Assert.That(() => Transaction.RunVoid(PostAgain)).ThrowsExactly<AggregateException>();

        await Assert.That(aggregate?.InnerExceptions.Count).IsEqualTo(2);
        await Assert.That(aggregate?.InnerExceptions[0]).IsTypeOf<DeferredChainLimitException>();
        await Assert.That(aggregate?.InnerExceptions[1]).IsSameReferenceAs(thrown);

        return;

        void PostAgain() => Transaction.Post(action: PostAgain, onFailure: _ => throw thrown);
    }

    // A posted action that throws does not hide the limit. Its exception comes out first, and the
    // exception of the limit comes out after it.
    [Test]
    public async Task TheLimitComesOutAfterAPostedActionThatThrows()
    {
        InvalidOperationException first = new("first");

        AggregateException? aggregate =
            await Assert.That(() =>
                    Transaction.RunVoid(() =>
                    {
                        Transaction.Post(() => throw first);
                        Transaction.Post(PostAgain);
                    }))
                .ThrowsExactly<AggregateException>();

        await Assert.That(aggregate?.InnerExceptions.Count).IsEqualTo(2);
        await Assert.That(aggregate?.InnerExceptions[0]).IsSameReferenceAs(first);
        await Assert.That(aggregate?.InnerExceptions[1]).IsTypeOf<DeferredChainLimitException>();

        return;

        static void PostAgain() => Transaction.Post(PostAgain);
    }

    // Each transaction before the limit committed. Its value stays in the graph, and the graph
    // works after the exception.
    [Test]
    public async Task AfterTheLimitTheGraphKeepsItsValuesAndWorks()
    {
        StreamSink<int> startStreamSink = Stream.CreateSink<int>();
        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();

        (_, (Cell<int> Steps, Cell<int> Other) cells) =
            Stream.Loop<int>()
                .WithCaptures(back =>
                {
                    Stream<int> stepsStream = startStreamSink.OrElse(back);

                    return (
                        Stream: Operational.Defer(stepsStream.Map(static v => v + 1)),
                        Captures: (Steps: stepsStream.Hold(0), Other: otherStreamSink.Hold(0)));
                });

        await Assert.That(() => startStreamSink.Send(0)).ThrowsExactly<DeferredChainLimitException>();
        await Assert.That(cells.Steps.Sample()).IsGreaterThan(0);

        otherStreamSink.Send(7);

        await Assert.That(cells.Other.Sample()).IsEqualTo(7);
    }

    [Test]
    public async Task Post()
    {
        Cell<int> cell =
            Transaction.Run(static () =>
            {
                StreamSink<int> streamSink = Stream.CreateSink<int>();
                streamSink.Send(2);
                return streamSink.Hold(1);
            });

        int value = 0;
        Transaction.Post(() => value = cell.Sample());

        await Assert.That(value).IsEqualTo(2);
    }

    [Test]
    public async Task NestedPost()
    {
        Cell<int> cell =
            Transaction.Run(static () =>
            {
                StreamSink<int> streamSink = Stream.CreateSink<int>();
                streamSink.Send(2);

                Transaction.Post(() =>
                {
                    streamSink.Send(3);
                    Transaction.Post(() => streamSink.Send(5));
                });

                Transaction.Post(() => streamSink.Send(4));
                return streamSink.Hold(1);
            });

        await Assert.That(cell.Sample()).IsEqualTo(5);
    }

    [Test]
    public async Task PostInTransaction()
    {
        int value = 0;

        // Captured, and not asserted at that point: Transaction.RunVoid takes an Action, and no code
        // can await an assertion in it. It starts with a value that the lambda must overwrite,
        // so a lambda which never ran fails here rather than passing.
        int valueInsideTransaction = -1;

        Transaction.RunVoid(() =>
        {
            StreamSink<int> streamSink = Stream.CreateSink<int>();
            streamSink.Send(2);
            Cell<int> cell = streamSink.Hold(1);
            Transaction.Post(() => value = cell.Sample());
            valueInsideTransaction = value;
        });

        await Assert.That(valueInsideTransaction).IsEqualTo(0);
        await Assert.That(value).IsEqualTo(2);
    }

    [Test]
    public async Task PostInNestedTransaction()
    {
        int value = 0;

        // Captured, and not asserted at that point: Transaction.RunVoid takes an Action, and no code
        // can await an assertion in it. It starts with a value that the lambda must overwrite,
        // so a lambda which never ran fails here rather than passing.
        int valueInsideTransaction = -1;

        Transaction.RunVoid(() =>
        {
            StreamSink<int> streamSink = Stream.CreateSink<int>();
            streamSink.Send(2);

            Transaction.RunVoid(() =>
            {
                Cell<int> cell = streamSink.Hold(1);
                Transaction.Post(() => value = cell.Sample());
            });

            valueInsideTransaction = value;
        });

        await Assert.That(valueInsideTransaction).IsEqualTo(0);
        await Assert.That(value).IsEqualTo(2);
    }

    [Test]
    public async Task PostInNestedTransaction2()
    {
        int value = 0;

        // Captured, and not asserted at that point: Transaction.RunVoid takes an Action, and no code
        // can await an assertion in it. It starts with a value that the lambda must overwrite,
        // so a lambda which never ran fails here rather than passing.
        int valueInsideTransaction = -1;

        Transaction.RunVoid(() =>
        {
            StreamSink<int> streamSink = Stream.CreateSink<int>();
            streamSink.Send(2);

            Transaction.Run(() =>
            {
                Cell<int> cell = streamSink.Hold(1);
                Transaction.Post(() => value = cell.Sample());
                return Unit.Value;
            });

            valueInsideTransaction = value;
        });

        await Assert.That(valueInsideTransaction).IsEqualTo(0);
        await Assert.That(value).IsEqualTo(2);
    }

    [Test]
    public async Task ARunOfABlockThatReturnsNothingIsOneTransaction()
    {
        CellSink<int> xCellSink = Cell.CreateSink(1);
        CellSink<int> yCellSink = Cell.CreateSink(1);
        List<string> values = [];

        using IListener listener =
            xCellSink.Lift(cell2: yCellSink, f: static (x, y) => $"{x},{y}").Listen(values.Add);

        Transaction.Run(() =>
        {
            xCellSink.Send(2);
            yCellSink.Send(2);
        });

        await Assert.That(values).IsEquivalentTo(expected: ["1,1", "2,2"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ARunOfABlockThatOnlyThrowsFailsTheTransaction()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> values = [];
        InvalidOperationException thrown = new("block");
        Exception? caught = null;

        using IListener listener = streamSink.Listen(values.Add);

        try
        {
            Transaction.Run(() =>
            {
                streamSink.Send(1);

                throw thrown;
            });
        }
        catch (InvalidOperationException e)
        {
            caught = e;
        }

        await Assert.That(caught).IsSameReferenceAs(thrown);
        await Assert.That(values).IsEmpty();
    }

    // The type of each local is the check. The overload for an action gives nothing, thus this test does not compile
    // when a function with a value takes that overload.
    [Test]
    public async Task ARunOfAFunctionWithAValueGivesTheValue()
    {
        HashSet<int> set = [];

        int number = Transaction.Run(static () => 5);
        bool isAdded = Transaction.Run(() => set.Add(1));
        bool isActive = Transaction.Run(Transaction.IsActive);

#pragma warning disable SF2004 // This test shows that an async lambda gives its task, and has no send.
        Task<int> resultTask =
            Transaction.Run(static async () =>
            {
                await Task.Yield();

                return 6;
            });

        Task task = Transaction.Run(static async () => await Task.Yield());
#pragma warning restore SF2004

        await task;

        await Assert.That(number).IsEqualTo(5);
        await Assert.That(isAdded).IsTrue();
        await Assert.That(isActive).IsTrue();
        await Assert.That(await resultTask).IsEqualTo(6);
    }

    [Test]
    public async Task IsActive()
    {
        bool isActive = Transaction.Run(Transaction.IsActive);

        await Assert.That(isActive).IsTrue();
    }

    [Test]
    public async Task IsNotActive()
    {
        bool isActive = Transaction.IsActive();

        await Assert.That(isActive).IsFalse();
    }

    [Test]
    public async Task IsNotActiveSeparateThread()
    {
        bool? threadIsActive1 = null;
        bool? threadIsActive2 = null;
        bool? threadIsActive3 = null;
        bool? threadIsActive4 = null;
        bool? threadIsActive5 = null;

        Thread thread = new(() =>
        {
            threadIsActive1 = Transaction.IsActive();
            Thread.Sleep(500);
            threadIsActive2 = Transaction.IsActive();

            Transaction.RunVoid(() =>
            {
                threadIsActive3 = Transaction.IsActive();
                Thread.Sleep(500);
                threadIsActive4 = Transaction.IsActive();
            });

            threadIsActive5 = Transaction.IsActive();
        });

        thread.Start();

        Thread.Sleep(250);
        bool isActive1 = Transaction.IsActive();
        Thread.Sleep(500);
        bool isActive2 = Transaction.IsActive();
        Thread.Sleep(500);
        bool isActive3 = Transaction.IsActive();

        // The sleeps above do not make the thread end first. A slow start of the thread can put its
        // last read after them. Thus, the test waits for the thread before it reads the values.
        thread.Join();

        await Assert.That(isActive1).IsFalse();
        await Assert.That(isActive2).IsFalse();
        await Assert.That(isActive3).IsFalse();

        await Assert.That(threadIsActive1).IsFalse();
        await Assert.That(threadIsActive2).IsFalse();
        await Assert.That(threadIsActive3).IsTrue();
        await Assert.That(threadIsActive4).IsTrue();
        await Assert.That(threadIsActive5).IsFalse();
    }

    [Test]
    public async Task StartHooksRunOnlyOnce()
    {
        int startHooksCount = 0;
        using IDisposable hook = Transaction.OnStart(() => startHooksCount++);

        Transaction.RunVoid(static () =>
            Transaction.RunVoid(static () =>
            {
            }));

        await Assert.That(startHooksCount).IsEqualTo(1);
    }

    [Test]
    public async Task StartHooksRunOnlyOnceWithSample()
    {
        int startHooksCount = 0;
        Cell<int> cell = Cell.Constant(0);
        using IDisposable hook = Transaction.OnStart(() => startHooksCount++);
        Transaction.RunVoid(() => Transaction.RunVoid(() => cell.Sample()));

        await Assert.That(startHooksCount).IsEqualTo(1);
    }

    // The outer hook adds the inner one only one time, and not at each transaction, and the test
    // removes the two at its end.
    [Test]
    public async Task AStartHookCanRegisterAStartHook()
    {
        int innerRuns = 0;
        IDisposable?[] inner = new IDisposable?[1];

        using IDisposable outer =
            Transaction.OnStart(() =>
            {
                inner[0] ??= Transaction.OnStart(() => innerRuns++);
            });

        Transaction.RunVoid(static () =>
        {
        });

        // A hook that a hook adds runs from the next transaction.
        await Assert.That(innerRuns).IsEqualTo(0);

        Transaction.RunVoid(static () =>
        {
        });

        await Assert.That(innerRuns).IsEqualTo(1);

        inner[0]?.Dispose();
    }

    [Test]
    public async Task ADisposedStartHookDoesNotRun()
    {
        int runs = 0;
        IDisposable hook = Transaction.OnStart(() => runs++);

        Transaction.RunVoid(static () =>
        {
        });

        hook.Dispose();

        Transaction.RunVoid(static () =>
        {
        });

        // A second disposal does nothing.
        hook.Dispose();

        Transaction.RunVoid(static () =>
        {
        });

        await Assert.That(runs).IsEqualTo(1);
    }

    // The hooks of a transaction are those at its start. A hook that removes a hook after it does
    // not stop that run. The removal holds from the next transaction.
    [Test]
    public async Task AStartHookThatAnEarlierHookRemovesStillRunsInThatTransaction()
    {
        int runs = 0;
        IDisposable?[] second = new IDisposable?[1];

        using IDisposable first = Transaction.OnStart(() => second[0]?.Dispose());
        second[0] = Transaction.OnStart(() => runs++);

        Transaction.RunVoid(static () =>
        {
        });

        await Assert.That(runs).IsEqualTo(1);

        Transaction.RunVoid(static () =>
        {
        });

        await Assert.That(runs).IsEqualTo(1);
    }
}
