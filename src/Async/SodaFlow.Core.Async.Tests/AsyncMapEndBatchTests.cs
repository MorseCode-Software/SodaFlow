using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

/// <summary>
///     Covers the ends that run in one hold of the transaction lock. The test keeps
///     the work items that the pool gets, and then runs them one at a time. One
///     work item is one hold of the lock.
/// </summary>
public sealed class AsyncMapEndBatchTests
{
    // Each end has a transaction of its own. One hold has 64 ends at the most, and on .NET Framework one.
    [Test]
    public async Task TheEndsInTheLineRunInOneHoldOfTheLockWithALimit()
    {
        const int ends = AsyncMapEndBatch.LargestBatch + 4;

        List<int> ran = [];
        HashSet<TransactionInternal> transactions = [];

        Line line = new();

        for (int i = 1; i <= ends; i++)
        {
            int value = i;

            line.Add(transaction =>
            {
                transactions.Add(transaction);
                ran.Add(value);
            });
        }

        line.RunOneWorkItem();

        await Assert.That(ran.Count).IsEqualTo(AsyncMapEndBatch.LargestBatch);

        line.RunEachWorkItem();

        await Assert.That(ran)
            .IsEquivalentTo(
                expected: Enumerable.Range(start: 1, count: ends),
                ordering: CollectionOrdering.Matching);

        await Assert.That(transactions.Count).IsEqualTo(ends);
        await Assert.That(line.IsEmpty).IsTrue();
    }

    // The work that the first end leaves runs before the second end, as where each end has a hold of its
    // own. The action after the release needs a free lock, thus the second end is in the next hold.
    [Test]
    [Arguments("post")]
    [Arguments("split")]
    [Arguments("after the release")]
    [Arguments("after the release, from a later action")]
    [Arguments("throw after the commit")]
    public async Task WorkThatAnEndLeavesRunsBeforeTheNextEnd(string kind)
    {
        List<string> ran = [];

        Line line = new();

        line.Add(
            run: transaction =>
            {
                ran.Add("end 1");
                Leave(transaction);
            },
            fail: _ => ran.Add("work"));

        line.Add(_ => ran.Add("end 2"));
        line.RunOneWorkItem();

        await Assert.That(ran.Take(2))
            .IsEquivalentTo(expected: ["end 1", "work"], ordering: CollectionOrdering.Matching);

        await Assert.That(line.WorkItems).IsEqualTo(1);

        line.RunOneWorkItem();

        await Assert.That(ran)
            .IsEquivalentTo(expected: ["end 1", "work", "end 2"], ordering: CollectionOrdering.Matching);

        await Assert.That(line.IsEmpty).IsTrue();

        return;

        void Leave(TransactionInternal transaction)
        {
            switch (kind)
            {
                case "post":
                    TransactionInternal.PostImpl(() => ran.Add("work"));

                    break;
                case "split":
                    transaction.Split(index: 0, action: _ => ran.Add("work"));

                    break;
                case "after the release":
                    TransactionInternal.AfterReleaseImpl(() => ran.Add("work"));

                    break;
                case "after the release, from a later action":
                    // This last action puts an after-last action behind the one of the batch.
                    transaction.AfterLast(
                        commit: () =>
                            transaction.AfterLast(
                                commit: () => TransactionInternal.AfterReleaseImpl(() => ran.Add("work")),
                                discard: static () => { }),
                        discard: static () => { });

                    break;
                case "throw after the commit":
                    transaction.Last(static () =>
                        throw new InvalidOperationException("The test throws after the commit."));

                    break;
                default:
                    throw new InvalidOperationException(kind);
            }
        }
    }

    // An action after the release can block its thread. Thus, also where the transaction of an end fails,
    // the next end has the turn before that action runs.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AnEndThatFailsPassesTheTurnBeforeTheRelease(bool inAListener)
    {
        InvalidOperationException failure = new("The test fails this end.");
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        int workItems = 0;
        bool failed = false;

        using IListener listener = streamSink.Listen(_ => throw failure);
        Line line = new();

        line.Add(
            run: _ =>
            {
                TransactionInternal.AfterReleaseImpl(() => workItems = line.WorkItems);

                if (!inAListener)
                {
                    throw failure;
                }

                streamSink.Send(1);
            },
            fail: _ => failed = true);

        line.Add(static _ => { });
        line.RunOneWorkItem();

        await Assert.That(failed).IsTrue();
        await Assert.That(workItems).IsEqualTo(1);
    }

    // With no end behind it, an end passes the turn before its work. Thus, an end that comes in that
    // work can take the turn and wait on its own thread.
    [Test]
    public async Task TheLastEndPassesTheTurnBeforeItsWork()
    {
        bool isFree = false;

        Line line = new();

        line.Add(_ => isFree = line.TheTurnIsFree());
        line.RunOneWorkItem();

        await Assert.That(isFree).IsTrue();
    }

    // The batch stops, because the first end posts an action. The start of its operation then runs after
    // the release, and the next end is in the next hold.
    [Test]
    public async Task AStartThatIsLeftWhereTheBatchStopsRunsAfterTheRelease()
    {
        List<string> ran = [];

        Line line = new();

        line.AddWithABatch((transaction, batch) =>
        {
            ran.Add("end 1");
            TransactionInternal.PostImpl(() => ran.Add("post"));

            transaction.AfterLast(
                commit: () =>
                    StartAfterTheRelease(batch: batch, start: () => ran.Add($"start, {Transaction.IsActive()}")),
                discard: static () => { });
        });

        line.Add(_ => ran.Add("end 2"));
        line.RunEachWorkItem();

        await Assert.That(ran)
            .IsEquivalentTo(
                expected: ["end 1", "post", "start, False", "end 2"],
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnEndThatFailsStopsNoOtherEnd()
    {
        List<string> ran = [];
        InvalidOperationException failure = new("The test fails this end.");
        Exception? got = null;

        Line line = new();

        line.Add(_ => ran.Add("end 1"));

        line.Add(
            run: _ =>
            {
                ran.Add("end 2");

                throw failure;
            },
            fail: e =>
            {
                ran.Add($"failure of 2, {Transaction.IsActive()}");
                got = e;
            });

        line.Add(_ => ran.Add("end 3"));
        line.RunEachWorkItem();

        await Assert.That(ran)
            .IsEquivalentTo(
                expected: ["end 1", "end 2", "failure of 2, False", "end 3"],
                ordering: CollectionOrdering.Matching);

        await Assert.That(got).IsSameReferenceAs(failure);
    }

#if NET
    // An operation can block its start. Where a next end follows, the starts of an end go to the pool,
    // and not to this thread after the last end. The starts of the last end run on this thread, after
    // the release.
    [Test]
    public async Task TheStartsOfAnEndDoNotWaitForTheEndsBehindIt()
    {
        List<string> ran = [];

        Line line = new();

        for (int i = 1; i <= 3; i++)
        {
            int value = i;

            line.AddWithABatch((transaction, batch) =>
            {
                ran.Add($"end {value}");

                transaction.AfterLast(
                    commit: () =>
                    {
                        StartAfterTheRelease(
                            batch: batch,
                            start: () => ran.Add($"start {value}a, {Transaction.IsActive()}"));

                        StartAfterTheRelease(batch: batch, start: () => ran.Add($"start {value}b"));
                    },
                    discard: static () => { });
            });
        }

        line.RunOneWorkItem();

        await Assert.That(ran)
            .IsEquivalentTo(
                expected: ["end 1", "end 2", "end 3", "start 3a, False", "start 3b"],
                ordering: CollectionOrdering.Matching);

        await Assert.That(line.WorkItems).IsEqualTo(2);

        line.RunEachWorkItem();

        await Assert.That(ran.Skip(5))
            .IsEquivalentTo(
                expected: ["start 1a, False", "start 1b", "start 2a, False", "start 2b"],
                ordering: CollectionOrdering.Matching);
    }
#endif

    // The hook throws before the body of the second transaction. The first end committed, thus the
    // failure is for the second end.
    [Test]
    public async Task AStartHookThatThrowsFailsTheEndOfItsTransaction()
    {
        List<string> ran = [];
        int transactions = 0;

        Line line = new();

        line.Add(run: _ => ran.Add("end 1"), fail: _ => ran.Add("failure of 1"));
        line.Add(run: _ => ran.Add("end 2"), fail: _ => ran.Add("failure of 2"));
        line.Add(run: _ => ran.Add("end 3"), fail: _ => ran.Add("failure of 3"));

        using (Transaction.OnStart(() =>
               {
                   if (++transactions == 2)
                   {
                       throw new InvalidOperationException("The test fails the start of this transaction.");
                   }
               }))
        {
            line.RunEachWorkItem();
        }

        await Assert.That(ran)
            .IsEquivalentTo(expected: ["end 1", "failure of 2", "end 3"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task EachEndAndItsListenersRunInTheContextOfTheEnd()
    {
        AsyncLocal<string?> request = new();
        List<string> ran = [];
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        using IListener listener = streamSink.Listen(value => ran.Add($"listener {value} {request.Value}"));
        Line line = new();

        for (int i = 1; i <= 3; i++)
        {
            int value = i;

            request.Value = $"request {value}";

            line.Add(transaction =>
            {
                ran.Add($"end {value} {request.Value}");
                streamSink.Send(value);
                transaction.Last(() => ran.Add($"commit {value} {request.Value}"));

                if (value == 3)
                {
                    TransactionInternal.AfterReleaseImpl(() => ran.Add($"release {value} {request.Value}"));
                }
            });
        }

        request.Value = "the test";
        line.RunEachWorkItem();

        await Assert.That(ran)
            .IsEquivalentTo(
                expected:
                [
                    "end 1 request 1", "listener 1 request 1", "commit 1 request 1",
                    "end 2 request 2", "listener 2 request 2", "commit 2 request 2",
                    "end 3 request 3", "listener 3 request 3", "commit 3 request 3", "release 3 request 3"
                ],
                ordering: CollectionOrdering.Matching);

        await Assert.That(request.Value).IsEqualTo("the test");
    }

    // A unit that is not an end needs a turn of its own. It keeps its place between the ends.
    [Test]
    public async Task AUnitThatIsNotAnEndKeepsItsPlaceInTheLine()
    {
        List<string> ran = [];

        Line line = new();

        line.Add(_ => ran.Add("end 1"));
        line.AddWork(() => ran.Add("work"));
        line.Add(_ => ran.Add("end 2"));
        line.RunEachWorkItem();

        await Assert.That(ran)
            .IsEquivalentTo(expected: ["end 1", "work", "end 2"], ordering: CollectionOrdering.Matching);

        await Assert.That(line.IsEmpty).IsTrue();
    }

    // What the pipeline does with the start of an operation.
    private static void StartAfterTheRelease(AsyncMapEndBatch? batch, Action start)
    {
        if (batch is null)
        {
            TransactionInternal.AfterReleaseImpl(start);
        }
        else
        {
            batch.AddStart(start);
        }
    }

    // A pool whose turn the test has until the first work item.
    private sealed class Line
    {
        private readonly AsyncMapPool pool;
        private readonly Queue<Action> posted = new();
        private readonly object turn = new();

        public Line()
        {
            this.pool = new AsyncMapPool(post: this.posted.Enqueue);
            this.pool.TryTakeTheTurn(this.turn);
        }

        public int WorkItems => this.posted.Count;

        // Where the line is empty, the turn is free.
        public bool IsEmpty => this.posted.Count == 0 && this.pool.TryTakeTheTurn(this.turn);

        public bool TheTurnIsFree()
        {
            object other = new();
            bool isFree = this.pool.TryTakeTheTurn(other);

            this.pool.PassTheTurn(other);

            return isFree;
        }

        public void Add(Action<TransactionInternal> run, Action<Exception>? fail = null) =>
            this.AddWithABatch(run: (transaction, _) => run(transaction), fail: fail);

        public void AddWithABatch(
            Action<TransactionInternal, AsyncMapEndBatch?> run,
            Action<Exception>? fail = null) =>
            this.pool.WaitForTheTurn(new End(run: run, fail: fail ?? TestUtil.Unexpected));

        public void AddWork(Action work) =>
            this.pool.WaitForTheTurn(turn: new object(), work: work, onFailure: TestUtil.Unexpected);

        public void RunOneWorkItem()
        {
            this.pool.PassTheTurn(this.turn);
            this.posted.Dequeue()();
        }

        public void RunEachWorkItem()
        {
            this.pool.PassTheTurn(this.turn);

            while (this.posted.Count > 0)
            {
                this.posted.Dequeue()();
            }
        }
    }

    private sealed class End(
        in Action<TransactionInternal, AsyncMapEndBatch?> run,
        in Action<Exception> fail) : AsyncMapEndInTheLine
    {
        private readonly Action<Exception> fail = fail;
        private readonly Action<TransactionInternal, AsyncMapEndBatch?> run = run;

        public override void Run(TransactionInternal transaction, AsyncMapEndBatch? batch) =>
            this.run(arg1: transaction, arg2: batch);

        public override void Report(Exception failure) => TestUtil.Unexpected(failure);

        public override void Fail(Exception failure) => this.fail(failure);
    }
}
