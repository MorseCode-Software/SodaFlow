using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers a last action that queues work on its transaction. A last action
///     runs after the drain, thus that work has no drain to run in. The
///     transaction fails, and the work does not run in a subsequent transaction.
/// </summary>
public sealed class LastPhaseTests
{
    [Test]
    public async Task AnAfterLastActionRunsAfterEachLastAction()
    {
        List<string> order = [];

        TransactionInternal.Apply((transaction, _) =>
        {
            transaction.AfterLast(commit: () => order.Add("after"), discard: static () => { });
            transaction.Last(() => order.Add("last 1"));
            // A last action that adds a last action. The added one runs in the same drain, and the
            // after-last action runs after it.
            transaction.Last(() => transaction.Last(() => order.Add("last 2")));
            return UnitInternal.Value;
        });

        await Assert.That(order)
            .IsEquivalentTo(expected: ["last 1", "last 2", "after"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnAfterLastDiscardRunsAfterEachDiscardAndSeesTheFailure()
    {
        List<string> order = [];
        bool failedWhenTheDiscardRan = false;
        bool failedWhenTheAfterLastDiscardRan = false;

        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                {
                    TransactionOutcome outcome = transaction.Outcome;

                    transaction.AfterLast(
                        commit: static () => { },
                        discard: () =>
                        {
                            order.Add("after");
                            failedWhenTheAfterLastDiscardRan = outcome.Failed;
                        });

                    // A prioritized action throws in the drain. Thus, no last action commits, and
                    // each one discards.
                    transaction.Prioritized(
                        node: new Node<int>(),
                        action: static _ => throw new InvalidOperationException("abort"));

                    transaction.Last(
                        commit: static () => { },
                        discard: () =>
                        {
                            order.Add("last");
                            failedWhenTheDiscardRan = outcome.Failed;
                        });

                    return UnitInternal.Value;
                }))
            .Throws<InvalidOperationException>();

        await Assert.That(order).IsEquivalentTo(expected: ["last", "after"], ordering: CollectionOrdering.Matching);
        await Assert.That(failedWhenTheDiscardRan).IsTrue();
        await Assert.That(failedWhenTheAfterLastDiscardRan).IsTrue();
    }

    [Test]
    public async Task TheOutcomeIsUnknownUntilEachLastActionRan()
    {
        bool knownInTheLastAction = true;
        bool committedInTheAfterLastAction = false;

        TransactionOutcome outcome =
            TransactionInternal.Apply((transaction, _) =>
            {
                TransactionOutcome o = transaction.Outcome;

                transaction.AfterLast(
                    commit: () => committedInTheAfterLastAction = o.Committed,
                    discard: static () =>
                    {
                    });

                transaction.Last(() => knownInTheLastAction = o.Known);
                return o;
            });

        await Assert.That(knownInTheLastAction).IsFalse();
        await Assert.That(committedInTheAfterLastAction).IsTrue();
        await Assert.That(outcome.Committed).IsTrue();
        await Assert.That(outcome.Failed).IsFalse();
    }

    [Test]
    public async Task AFailureAfterTheLastActionsRanReplacesCommittedWithFailed()
    {
        TransactionOutcome? outcome = null;

        // The last action queues work, which the check after the after-last actions refuses.
        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                {
                    outcome = transaction.Outcome;
                    transaction.Last(() => transaction.Prioritized(node: new Node<int>(), action: static _ => { }));
                    return UnitInternal.Value;
                }))
            .Throws<InvalidOperationException>();

        await Assert.That(outcome?.Failed).IsTrue();
        await Assert.That(outcome?.Committed).IsFalse();
    }

    [Test]
    public async Task ALastActionThatQueuesAPrioritizedEntryFailsTheTransaction()
    {
        bool ran = false;

        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                {
                    transaction.Last(() => transaction.Prioritized(node: new Node<int>(), action: _ => ran = true));
                    return UnitInternal.Value;
                }))
            .Throws<InvalidOperationException>();

        await Assert.That(ran).IsFalse();

        // The entry went into the static queue. A failure discards it, thus the next transaction
        // does not run it.
        TransactionInternal.Apply(static (_, _) => UnitInternal.Value);

        await Assert.That(ran).IsFalse();
    }

    [Test]
    public async Task ALastActionThatSendsFailsTheTransaction()
    {
        bool ran = false;

        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                {
                    transaction.Last(() => transaction.Send(new FlagEntry(() => ran = true)));
                    return UnitInternal.Value;
                }))
            .Throws<InvalidOperationException>();

        await Assert.That(ran).IsFalse();
    }

    [Test]
    public async Task ALastActionThatSamplesFailsTheTransaction()
    {
        bool ran = false;

        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                {
                    transaction.Last(() => transaction.Sample(() => ran = true));
                    return UnitInternal.Value;
                }))
            .Throws<InvalidOperationException>();

        await Assert.That(ran).IsFalse();
    }

    // A last action can queue a last action and a post. The last queue drains until it is empty,
    // and the posts run after it.
    [Test]
    public async Task ALastActionCanQueueALastActionAndAPost()
    {
        int lastRuns = 0;
        bool posted = false;

        TransactionInternal.Apply((transaction, _) =>
        {
            transaction.Last(() =>
            {
                lastRuns++;
                transaction.Last(() => lastRuns++);
                TransactionInternal.PostImpl(() => posted = true);
            });

            return UnitInternal.Value;
        });

        await Assert.That(lastRuns).IsEqualTo(2);
        await Assert.That(posted).IsTrue();
    }

    // An after-last action can add a last action, and the drain after the after-last actions runs
    // that action in its own transaction. A transaction that commits gives its last queue to the
    // next transaction. Thus, the queue must go back empty, or the next transaction runs the
    // action a second time.
    [Test]
    public async Task ALastActionThatAnAfterLastActionAddsDoesNotRunInTheNextTransaction()
    {
        int runs = 0;

        TransactionInternal.Apply((transaction, _) =>
        {
            transaction.Last(static () => { });
            transaction.AfterLast(commit: () => transaction.Last(() => runs++), discard: static () => { });

            return UnitInternal.Value;
        });

        await Assert.That(runs).IsEqualTo(1);

        // This transaction takes the last queue that the transaction above gave back.
        TransactionInternal.Apply(static (transaction, _) =>
        {
            transaction.Last(static () => { });

            return UnitInternal.Value;
        });

        await Assert.That(runs).IsEqualTo(1);
    }

    // An after-last action can queue a last action. That last action commits in the same
    // transaction. Before, no drain came after the after-last actions, thus it did not commit and
    // did not discard, and the next transaction did not run it.
    [Test]
    public async Task ALastActionThatAnAfterLastActionQueuesCommits()
    {
        int commits = 0;
        int discards = 0;

        TransactionInternal.Apply((transaction, _) =>
        {
            transaction.AfterLast(
                commit: () => transaction.Last(commit: () => commits++, discard: () => discards++),
                discard: static () => { });

            return UnitInternal.Value;
        });

        await Assert.That(commits).IsEqualTo(1);
        await Assert.That(discards).IsEqualTo(0);
    }

    // A chain: an after-last action queues a last action, and the commit of that last action
    // queues an after-last action, three times. Each one runs in the same transaction, in that
    // sequence, and the loop ends when the two queues are empty.
    [Test]
    public async Task AChainOfAfterLastActionsAndLastActionsRunsInSequence()
    {
        List<string> order = [];

        TransactionInternal.Apply((transaction, _) =>
        {
            Step(1);

            return UnitInternal.Value;

            void Step(int i) =>
                transaction.AfterLast(
                    commit: () =>
                    {
                        order.Add($"after {i}");

                        transaction.Last(() =>
                        {
                            order.Add($"last {i}");

                            if (i < 3)
                            {
                                Step(i + 1);
                            }
                        });
                    },
                    discard: static () => { });
        });

        await Assert.That(order)
            .IsEquivalentTo(
                expected: ["after 1", "last 1", "after 2", "last 2", "after 3", "last 3"],
                ordering: CollectionOrdering.Matching);
    }

    // An after-last action queues a last action, and the next after-last action throws. The
    // transaction committed before the throw, thus the last action that the first one queued
    // commits, and does not discard. The caller gets the exception.
    [Test]
    public async Task ALastActionThatAnAfterLastActionQueuesCommitsWhenALaterOneThrows()
    {
        int commits = 0;
        int discards = 0;

        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                {
                    transaction.AfterLast(
                        commit: () => transaction.Last(commit: () => commits++, discard: () => discards++),
                        discard: static () => { });

                    transaction.AfterLast(
                        commit: static () => throw new InvalidOperationException("abort"),
                        discard: static () => { });

                    return UnitInternal.Value;
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("abort");

        await Assert.That(commits).IsEqualTo(1);
        await Assert.That(discards).IsEqualTo(0);
    }

    // An after-last action commits no value, thus its throw keeps the outcome Committed. A value
    // carried from the transaction is the value of its cell. The post runs, and then the caller gets
    // the exception.
    [Test]
    public async Task AnAfterLastActionThatThrowsKeepsTheOutcomeCommitted()
    {
        TransactionOutcome? outcome = null;
        bool posted = false;

        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                {
                    outcome = transaction.Outcome;
                    TransactionInternal.PostImpl(action: () => posted = true);

                    transaction.AfterLast(
                        commit: static () => throw new InvalidOperationException("after"),
                        discard: static () => { });

                    return UnitInternal.Value;
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("after");

        await Assert.That(outcome?.Committed).IsTrue();
        await Assert.That(outcome?.Failed).IsFalse();
        await Assert.That(posted).IsTrue();
    }

    // A last action that an after-last action queues throws from its commit. The transaction
    // committed before the throw, but the throw can leave a cell without its new value. Thus, the
    // outcome changes from Committed to Failed. The entries that remain commit: a second late last
    // action, and an after-last action that the throwing one queued. The post runs, and its release
    // does not run. A value that the usual last phase committed stays in its cell. The discard of
    // the throwing entry does not run. The caller gets the exception after the post.
    [Test]
    public async Task ALateLastActionThatThrowsDoesNotStopTheTransaction()
    {
        CellSink<int> cell = Cell.CreateSink(0);
        TransactionOutcome? outcome = null;
        List<string> seen = [];
        bool posted = false;

        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                {
                    outcome = transaction.Outcome;
                    cell.Send(1);
                    TransactionInternal.PostImpl(action: () => posted = true, onFailure: _ => seen.Add("release"));

                    transaction.AfterLast(
                        commit: () =>
                        {
                            transaction.Last(
                                commit: () =>
                                {
                                    transaction.AfterLast(
                                        commit: () => seen.Add("queued after-last commit"),
                                        discard: () => seen.Add("queued after-last discard"));

                                    throw new InvalidOperationException("late");
                                },
                                discard: () => seen.Add("throwing last discard"));

                            transaction.Last(
                                commit: () => seen.Add("second late last commit"),
                                discard: () => seen.Add("second late last discard"));
                        },
                        discard: () => seen.Add("first after-last discard"));

                    return UnitInternal.Value;
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("late");

        await Assert.That(outcome?.Failed).IsTrue();
        await Assert.That(outcome?.Committed).IsFalse();
        await Assert.That(posted).IsTrue();

        await Assert.That(seen)
            .IsEquivalentTo(
                expected: ["second late last commit", "queued after-last commit"],
                ordering: CollectionOrdering.Matching);

        await Assert.That(cell.Sample()).IsEqualTo(1);
    }

    // The commit of the second of three last actions throws. The transaction committed, thus the
    // other two commit, and no last action discards. A post of the transaction runs. Then the caller
    // gets the exception. The throw can leave a cell without its new value, thus the outcome is
    // Failed. A value carried from the transaction is then read again from its cell.
    [Test]
    public async Task ALastActionThatThrowsDoesNotStopTheOtherLastActions()
    {
        TransactionOutcome? outcome = null;
        List<string> seen = [];

        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                {
                    outcome = transaction.Outcome;
                    TransactionInternal.PostImpl(action: () => seen.Add("post"), onFailure: _ => seen.Add("release"));
                    transaction.Last(commit: () => seen.Add("first commit"), discard: () => seen.Add("first discard"));

                    transaction.Last(
                        commit: () =>
                        {
                            seen.Add("second commit");

                            throw new InvalidOperationException("second");
                        },
                        discard: () => seen.Add("second discard"));

                    transaction.Last(commit: () => seen.Add("third commit"), discard: () => seen.Add("third discard"));
                    return UnitInternal.Value;
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("second");

        await Assert.That(outcome?.Committed).IsFalse();
        await Assert.That(outcome?.Failed).IsTrue();

        await Assert.That(seen)
            .IsEquivalentTo(
                expected: ["first commit", "second commit", "third commit", "post"],
                ordering: CollectionOrdering.Matching);
    }

    // The commits of two of three last actions throw. Each last action commits, and the caller gets
    // the two exceptions in the sequence of the last actions. The outcome is Failed.
    [Test]
    public async Task TwoLastActionsThatThrowGiveBothExceptions()
    {
        TransactionOutcome? outcome = null;
        List<string> seen = [];

        AggregateException? thrown =
            await Assert.That(() =>
                    TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                    {
                        outcome = transaction.Outcome;

                        TransactionInternal.PostImpl(
                            action: () => seen.Add("post"),
                            onFailure: _ => seen.Add("release"));

                        transaction.Last(
                            commit: () =>
                            {
                                seen.Add("first commit");

                                throw new InvalidOperationException("first");
                            },
                            discard: () => seen.Add("first discard"));

                        transaction.Last(
                            commit: () => seen.Add("second commit"),
                            discard: () => seen.Add("second discard"));

                        transaction.Last(
                            commit: () =>
                            {
                                seen.Add("third commit");

                                throw new InvalidOperationException("third");
                            },
                            discard: () => seen.Add("third discard"));

                        return UnitInternal.Value;
                    }))
                .ThrowsExactly<AggregateException>();

        // ReSharper disable once NullableWarningSuppressionIsUsed - ThrowsExactly failed the test if nothing threw.
        await Assert.That(thrown!.InnerExceptions.Count).IsEqualTo(2);
        await Assert.That(thrown.InnerExceptions[0].Message).IsEqualTo("first");
        await Assert.That(thrown.InnerExceptions[1].Message).IsEqualTo("third");
        await Assert.That(outcome?.Failed).IsTrue();

        await Assert.That(seen)
            .IsEquivalentTo(
                expected: ["first commit", "second commit", "third commit", "post"],
                ordering: CollectionOrdering.Matching);
    }

    // A posted action runs in a child transaction, and a last action of that child throws. The
    // child committed, thus its own post runs, and the release of that post does not run. Then the
    // caller gets the exception.
    [Test]
    public async Task ALastActionThatThrowsInAPostedActionDoesNotUndoThatAction()
    {
        List<string> seen = [];

        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((_, _) =>
                {
                    TransactionInternal.PostImpl(
                        action: () =>
                        {
                            TransactionInternal.CurrentTransaction().Last(
                                commit: static () => throw new InvalidOperationException("child"),
                                discard: () => seen.Add("child discard"));

                            TransactionInternal.PostImpl(
                                action: () => seen.Add("post of the child"),
                                onFailure: _ => seen.Add("release of the child"));
                        },
                        onFailure: _ => seen.Add("release"));

                    return UnitInternal.Value;
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("child");

        await Assert.That(seen).IsEquivalentTo(expected: ["post of the child"], ordering: CollectionOrdering.Matching);
    }

    // A last action throws, and then an after-last action runs. The outcome is Failed when it runs,
    // because the throw can leave a cell without its new value. A last action that the after-last
    // action queues commits. Then the caller gets the exception.
    [Test]
    public async Task AnAfterLastActionRunsAfterALastActionThatThrows()
    {
        bool? failedInAfterLast = null;
        List<string> seen = [];

        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                {
                    TransactionOutcome outcome = transaction.Outcome;

                    transaction.Last(
                        commit: static () => throw new InvalidOperationException("last"),
                        discard: () => seen.Add("last discard"));

                    transaction.AfterLast(
                        commit: () =>
                        {
                            failedInAfterLast = outcome.Failed;
                            seen.Add("after");
                            transaction.Last(() => seen.Add("queued last"));
                        },
                        discard: () => seen.Add("after discard"));

                    return UnitInternal.Value;
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("last");

        await Assert.That(failedInAfterLast).IsTrue();

        await Assert.That(seen)
            .IsEquivalentTo(expected: ["after", "queued last"], ordering: CollectionOrdering.Matching);
    }

    // A last action throws, and a different last action sends. The after-last action runs, and
    // then the check of the queued work fails the transaction. The send does not run. The caller
    // gets the failure of the check first, and then the throw of the last action.
    [Test]
    public async Task ALastActionThatSendsFailsTheTransactionAfterALastActionThatThrows()
    {
        TransactionOutcome? outcome = null;
        bool ran = false;
        List<string> seen = [];

        AggregateException? thrown =
            await Assert.That(() =>
                    TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                    {
                        outcome = transaction.Outcome;

                        TransactionInternal.PostImpl(
                            action: () => seen.Add("post"),
                            onFailure: _ => seen.Add("release"));

                        transaction.Last(
                            commit: static () => throw new InvalidOperationException("last"),
                            discard: () => seen.Add("last discard"));

                        transaction.Last(() => transaction.Send(new FlagEntry(() => ran = true)));

                        transaction.AfterLast(
                            commit: () => seen.Add("after"),
                            discard: () => seen.Add("after discard"));

                        return UnitInternal.Value;
                    }))
                .ThrowsExactly<AggregateException>();

        // ReSharper disable once NullableWarningSuppressionIsUsed - ThrowsExactly failed the test if nothing threw.
        await Assert.That(thrown!.InnerExceptions.Count).IsEqualTo(2);

        await Assert.That(thrown.InnerExceptions[0].Message)
            .StartsWith("A last action or an after-last action queued work");

        await Assert.That(thrown.InnerExceptions[1].Message).IsEqualTo("last");
        await Assert.That(ran).IsFalse();
        await Assert.That(outcome?.Failed).IsTrue();
        await Assert.That(seen).IsEquivalentTo(expected: ["after", "release"], ordering: CollectionOrdering.Matching);
    }

    // A last action sends, and the next last action throws. The drain starts again at the entry
    // after the throw, and the phases before the drain do not run again. Thus, the send does not
    // run, and the check of the queued work fails the transaction. The caller gets the failure of
    // the check first, and then the throw of the last action.
    [Test]
    public async Task ALastActionThatThrowsAfterALastActionThatSendsDoesNotRunTheSend()
    {
        TransactionOutcome? outcome = null;
        bool ran = false;
        List<string> seen = [];

        AggregateException? thrown =
            await Assert.That(() =>
                    TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                    {
                        outcome = transaction.Outcome;

                        TransactionInternal.PostImpl(
                            action: () => seen.Add("post"),
                            onFailure: _ => seen.Add("release"));

                        transaction.Last(() => transaction.Send(new FlagEntry(() => ran = true)));

                        transaction.Last(
                            commit: () =>
                            {
                                seen.Add("throwing commit");

                                throw new InvalidOperationException("last");
                            },
                            discard: () => seen.Add("last discard"));

                        transaction.Last(
                            commit: () => seen.Add("third commit"),
                            discard: () => seen.Add("third discard"));

                        return UnitInternal.Value;
                    }))
                .ThrowsExactly<AggregateException>();

        // ReSharper disable once NullableWarningSuppressionIsUsed - ThrowsExactly failed the test if nothing threw.
        await Assert.That(thrown!.InnerExceptions.Count).IsEqualTo(2);

        await Assert.That(thrown.InnerExceptions[0].Message)
            .StartsWith("A last action or an after-last action queued work");

        await Assert.That(thrown.InnerExceptions[1].Message).IsEqualTo("last");
        await Assert.That(ran).IsFalse();
        await Assert.That(outcome?.Failed).IsTrue();

        await Assert.That(seen)
            .IsEquivalentTo(
                expected: ["throwing commit", "third commit", "release"],
                ordering: CollectionOrdering.Matching);
    }

    // A queued send that runs an action, for the test of a send from a last action.
    private sealed class FlagEntry(in Action action) : TransactionInternal.SendEntry
    {
        private readonly Action action = action;

        internal override void Run(TransactionInternal transaction) => this.action();
    }

    // A link action that throws fails the transaction in the last phase. The link actions run
    // before the other last actions, thus the clear of the firings discards. Before, an explicit
    // loop that did not iterate made the throw. The block forms always close a loop.
    [Test]
    public async Task AStreamDoesNotKeepItsFiringsWhenALastActionFails()
    {
        StreamSink<int> s = Stream.CreateSink<int>();

        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                {
                    transaction.LastLink(new ThrowingLink());
                    s.Send(1);
                    return UnitInternal.Value;
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("abort");

        List<int> @out = [];
        IListener l = s.Listen(@out.Add);
        s.Send(2);
        l.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
    }

    // A link action whose link throws.
    private sealed class ThrowingLink : ILinkAction
    {
        public object Link(TransactionInternal transaction) => throw new InvalidOperationException("abort");

        public void Unlink(TransactionInternal transaction, object undo)
        {
        }

        public void Discard()
        {
        }
    }
}
