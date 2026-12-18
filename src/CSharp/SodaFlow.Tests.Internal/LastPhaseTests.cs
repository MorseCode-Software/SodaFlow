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

                    // The throw comes first in the queue. A last action that ran before the throw
                    // has committed, and no discard runs for it.
                    transaction.Last(static () => throw new InvalidOperationException("abort"));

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
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage(TransactionInternal.LastPhaseReadsNoValue);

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
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage(TransactionInternal.LastPhaseReadsNoValue);

        await Assert.That(ran).IsFalse();
    }

    // The last phase reads no value. A derived cell queues a sample action for its first value, thus
    // a last action that builds one throws at the build. The send of the transaction does not commit.
    [Test]
    public async Task ALastActionThatBuildsADerivedCellFailsTheTransaction()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);

        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((transaction, created) =>
                {
                    sourceCellSink.Send(2);
                    transaction.Last(() => _ = sourceCellSink.Map(static value => value * 10));
                    return UnitInternal.Value;
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage(TransactionInternal.LastPhaseReadsNoValue);

        await Assert.That(sourceCellSink.Sample()).IsEqualTo(1);
    }

    // The force of a first value reads the inputs of a cell, thus it throws in the last phase.
    [Test]
    public async Task ALastActionThatForcesAFirstValueFailsTheTransaction()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        Cell<int> mappedCell = sourceCellSink.Map(static value => value * 10);

        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                {
                    sourceCellSink.Send(2);
                    transaction.Last(mappedCell.ForceValue);
                    return UnitInternal.Value;
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage(TransactionInternal.LastPhaseReadsNoValue);

        await Assert.That(mappedCell.Sample()).IsEqualTo(10);
    }

    // A failure in the last phase ends that phase. Thus, the next transaction sends and samples.
    [Test]
    public async Task ATransactionAfterAFailureInTheLastPhaseCanSendAndSample()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        Cell<int> mappedCell = sourceCellSink.Map(static value => value * 10);

        await Assert.That(static () =>
                TransactionInternal.Apply<UnitInternal>(static (transaction, _) =>
                {
                    transaction.Last(() => transaction.Sample(static () => { }));
                    return UnitInternal.Value;
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage(TransactionInternal.LastPhaseReadsNoValue);

        sourceCellSink.Send(2);
        LazySample<int> lazySample = mappedCell.SampleLazy();

        await Assert.That(mappedCell.Sample()).IsEqualTo(20);
        await Assert.That(lazySample.Force()).IsEqualTo(20);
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

    // A last action that an after-last action queues throws from its commit. The transaction
    // committed before the throw, thus the outcome stays committed. The entries that remain
    // commit: a second late last action, and an after-last action that the throwing one queued.
    // The post runs, and its release does not run. A value that the usual last phase committed
    // stays in its cell. The discard of the throwing entry does not run. The caller gets the
    // exception after the post.
    [Test]
    public async Task ALateLastActionThatThrowsDoesNotFailTheTransaction()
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

        await Assert.That(outcome?.Failed).IsFalse();
        await Assert.That(outcome?.Committed).IsTrue();
        await Assert.That(posted).IsTrue();

        await Assert.That(seen)
            .IsEquivalentTo(
                expected: ["second late last commit", "queued after-last commit"],
                ordering: CollectionOrdering.Matching);

        await Assert.That(cell.Sample()).IsEqualTo(1);
    }

    // A queued send that runs an action, for the test of a send from a last action.
    private sealed class FlagEntry(in Action action) : TransactionInternal.SendEntry
    {
        private readonly Action action = action;

        internal override void Run(TransactionInternal transaction) => this.action();
    }

    // A last action that throws fails the transaction. The clear of the firings is the last action
    // after it, thus this covers a failure in the last phase. Before, an explicit loop that was not
    // looped made the throw. The block forms always close a loop.
    [Test]
    public async Task AStreamDoesNotKeepItsFiringsWhenALastActionFails()
    {
        StreamSink<int> s = Stream.CreateSink<int>();

        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                {
                    transaction.Last(static () => throw new InvalidOperationException("abort"));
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
}
