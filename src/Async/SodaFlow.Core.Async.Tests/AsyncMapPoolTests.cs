using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JetBrains.Annotations;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using ThreadState = System.Threading.ThreadState;

namespace SodaFlow.Async.Tests;

/// <summary>
///     Covers the sequence in which <see cref="AsyncMapPool" /> runs its work. The
///     test keeps the work items that the pool gets, and then runs them one at a
///     time. Thus, the sequence does not change from run to run.
/// </summary>
public sealed class AsyncMapPoolTests
{
    [Test]
    public async Task AnEndRunsBeforeTheAdmissionsThatWaitBeforeIt()
    {
        List<Action> posted = [];
        List<string> ran = [];
        AsyncMapPool pool = new(post: posted.Add);

        pool.Run(work: () => ran.Add("admission 1"), onFailure: TestUtil.Unexpected);
        pool.Run(work: () => ran.Add("admission 2"), onFailure: TestUtil.Unexpected);
        pool.RunEnd(work: () => ran.Add("end 1"), onFailure: TestUtil.Unexpected);
        pool.Run(work: () => ran.Add("disposal"), onFailure: TestUtil.Unexpected);
        pool.RunEnd(work: () => ran.Add("end 2"), onFailure: TestUtil.Unexpected);

        posted[0]();

        await Assert.That(ran).IsEquivalentTo(expected: ["end 1"], ordering: CollectionOrdering.Matching);

        posted[1]();

        await Assert.That(ran).IsEquivalentTo(expected: ["end 1", "end 2"], ordering: CollectionOrdering.Matching);

        for (int i = 2; i < posted.Count; i++)
        {
            posted[i]();
        }

        await Assert.That(ran)
            .IsEquivalentTo(
                expected: ["end 1", "end 2", "admission 1", "admission 2", "disposal"],
                ordering: CollectionOrdering.Matching);
    }

    // Each call posts one work item, and each work item runs one unit. Thus, a unit that the current
    // unit adds also gets a work item of its own, and no work item finds an empty queue.
    [Test]
    public async Task EachWorkItemRunsOneUnit()
    {
        Queue<Action> posted = new();
        List<string> ran = [];
        AsyncMapPool pool = new(post: posted.Enqueue);
        int workItems = 0;

        pool.Run(
            work: () =>
            {
                ran.Add("admission");
                pool.RunEnd(work: () => ran.Add("end"), onFailure: TestUtil.Unexpected);
                pool.Run(work: () => ran.Add("next admission"), onFailure: TestUtil.Unexpected);
            },
            onFailure: TestUtil.Unexpected);

        // A unit can post more work items while it runs, thus the loop reads the queue again after
        // each one.
        while (posted.Count > 0)
        {
            int before = ran.Count;

            posted.Dequeue()();
            workItems++;

            await Assert.That(ran.Count).IsEqualTo(before + 1);
        }

        await Assert.That(workItems).IsEqualTo(3);

        await Assert.That(ran)
            .IsEquivalentTo(expected: ["admission", "end", "next admission"], ordering: CollectionOrdering.Matching);
    }

    // A work item on one thread waits for the transaction lock, which the test holds. A second
    // work item then runs on the thread of the test. The first admission must still commit first.
    // Before, the first work item took its unit and then waited for the lock. The second work item
    // then took the second unit, and that unit committed first.
    [Test]
    public async Task AdmissionsCommitInTheSequenceOfTheCallsWhenTheirWorkItemsRace()
    {
        List<Action> posted = [];
        List<int> committed = [];
        AsyncMapPool pool = new(post: posted.Add);

        pool.Run(work: () => Transaction.RunVoid(() => committed.Add(1)), onFailure: TestUtil.Unexpected);
        pool.Run(work: () => Transaction.RunVoid(() => committed.Add(2)), onFailure: TestUtil.Unexpected);

        Thread first = new(() => posted[0]());

        Transaction.RunVoid(() =>
        {
            first.Start();

            // The first work item stops at the transaction lock. Before, it took its unit first.
            Stopwatch waited = Stopwatch.StartNew();

            while ((first.ThreadState & ThreadState.WaitSleepJoin) == 0 && waited.ElapsedMilliseconds < 5000)
            {
                Thread.Yield();
            }

            posted[1]();
        });

        first.Join();

        await Assert.That(committed).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }

    // The failure of the transaction of an admission goes to its onFailure, after that transaction.
    [Test]
    public async Task AFailedTransactionGoesToTheOnFailureOfItsAdmission()
    {
        List<Action> posted = [];
        List<Exception> failures = [];
        bool noTransactionOpen = false;
        AsyncMapPool pool = new(post: posted.Add);
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        InvalidOperationException failure = new("The test fails this transaction.");
        IListener throwerListener = streamSink.Listen(_ => throw failure);

        pool.Run(
            work: () => streamSink.Send(1),
            onFailure: e =>
            {
                noTransactionOpen = !Transaction.IsActive();
                failures.Add(e);
            });

        posted[0]();

        await Assert.That(failures).IsEquivalentTo(expected: new Exception[] { failure });
        await Assert.That(noTransactionOpen).IsTrue();

        throwerListener.Dispose();
    }

    // A start hook that throws fails the transaction of the work item before it takes a unit. That
    // transaction belongs to the oldest admission, which thus fails, and its work does not run.
    [Test]
    public async Task AStartHookThatThrowsFailsTheOldestAdmission()
    {
        List<Action> posted = [];
        List<string> ran = [];
        List<string> failed = [];
        AsyncMapPool pool = new(post: posted.Add);
        InvalidOperationException failure = new("The test fails the start of this transaction.");
        int thread = Environment.CurrentManagedThreadId;
        bool fail = true;

        pool.Run(work: () => ran.Add("admission 1"), onFailure: _ => failed.Add("admission 1"));
        pool.Run(work: () => ran.Add("admission 2"), onFailure: _ => failed.Add("admission 2"));

        // The hook runs for each transaction of the process, thus it acts only on this thread.
        using (Transaction.OnStart(() =>
               {
                   if (fail && Environment.CurrentManagedThreadId == thread)
                   {
                       fail = false;

                       throw failure;
                   }
               }))
        {
            posted[0]();
            posted[1]();
        }

        await Assert.That(failed).IsEquivalentTo(expected: ["admission 1"], ordering: CollectionOrdering.Matching);
        await Assert.That(ran).IsEquivalentTo(expected: ["admission 2"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnEndThatThrowsGoesToItsOnFailure()
    {
        List<Action> posted = [];
        List<Exception> failed = [];
        AsyncMapPool pool = new(post: posted.Add);
        InvalidOperationException failure = new("The test fails this end.");

        pool.RunEnd(work: () => throw failure, onFailure: failed.Add);

        posted[0]();

        await Assert.That(failed).IsEquivalentTo(expected: new Exception[] { failure });
    }

    // The pool gives a work item the execution context of the call that posted it. Here, each work
    // item runs the unit of a different call, thus that context is not the context of the unit.
    [Test]
    public async Task EachUnitRunsInTheContextOfItsOwnCall()
    {
        AsyncLocal<string?> request = new();
        List<Action> posted = [];
        List<string> ran = [];
        AsyncMapPool pool = new(post: posted.Add);

        await Task.Run(() =>
        {
            request.Value = "request 1";

            pool.Run(
                work: () =>
                {
                    ran.Add($"admission {request.Value}");

                    throw new InvalidOperationException("The test fails this admission.");
                },
                onFailure: _ => ran.Add($"failure {request.Value}"));
        });

        await Task.Run(() =>
        {
            request.Value = "request 2";
            pool.RunEnd(work: () => ran.Add($"end {request.Value}"), onFailure: TestUtil.Unexpected);
        });

        request.Value = "the test";

        posted[0]();
        posted[1]();

        await Assert.That(ran)
            .IsEquivalentTo(
                expected: ["end request 2", "admission request 1", "failure request 1"],
                ordering: CollectionOrdering.Matching);

        await Assert.That(request.Value).IsEqualTo("the test");
    }

    // A work item that finds no unit is a defect, because each call adds one unit for its work item.
    // The test makes that state: it runs the work item of the admission again, after its unit is gone.
    [Test]
    public async Task AWorkItemThatFindsNoUnitThrows()
    {
        List<Action> posted = [];
        List<string> ran = [];
        AsyncMapPool pool = new(post: posted.Add);

        pool.Run(work: () => ran.Add("admission"), onFailure: TestUtil.Unexpected);
        posted[0]();

        await Assert.That(() => posted[0]()).ThrowsExactly<InvalidOperationException>();
        await Assert.That(ran).IsEquivalentTo(expected: ["admission"], ordering: CollectionOrdering.Matching);
    }

    // The same state, with a start hook that fails the transaction. The exception keeps the failure of
    // the hook as its inner exception.
    [Test]
    public async Task AWorkItemThatFindsNoUnitAfterAFailedStartThrowsWithTheFailure()
    {
        List<Action> posted = [];
        AsyncMapPool pool = new(post: posted.Add);
        InvalidOperationException failure = new("The test fails the start of this transaction.");

        pool.Run(work: static () => { }, onFailure: TestUtil.Unexpected);
        posted[0]();

        int thread = Environment.CurrentManagedThreadId;
        Exception? thrown;

        // The hook runs for each transaction of the process, thus it acts only on this thread.
        using (Transaction.OnStart(() =>
               {
                   if (Environment.CurrentManagedThreadId == thread)
                   {
                       throw failure;
                   }
               }))
        {
            thrown = await Assert.That(() => posted[0]()).ThrowsExactly<InvalidOperationException>();
        }

        await Assert.That(thrown?.InnerException).IsSameReferenceAs(failure);
    }

    // The same state, but the transaction fails after the body. The start hook adds an action that
    // runs after the lock is free, as a write to a bindable value in a hook does. That action adds a
    // unit, and then throws. The work item does not take that unit, because its body found no unit.
    // The unit is for the work item that the call posted.
    [Test]
    public async Task AWorkItemThatFindsNoUnitDoesNotTakeAUnitAfterItsBody()
    {
        List<Action> posted = [];
        List<string> ran = [];
        AsyncMapPool pool = new(post: posted.Add);
        InvalidOperationException failure = new("The test fails this transaction after its body.");
        bool add = true;

        pool.Run(work: () => ran.Add("admission 1"), onFailure: TestUtil.Unexpected);
        posted[0]();

        int thread = Environment.CurrentManagedThreadId;
        Exception? thrown;

        // The hook runs for each transaction of the process, thus it acts only on this thread.
        using (Transaction.OnStart(() =>
               {
                   if (add && Environment.CurrentManagedThreadId == thread)
                   {
                       add = false;

                       TransactionInternal.AfterReleaseImpl(() =>
                       {
                           pool.Run(work: () => ran.Add("admission 2"), onFailure: TestUtil.Unexpected);

                           throw failure;
                       });
                   }
               }))
        {
            thrown = await Assert.That(() => posted[0]()).ThrowsExactly<InvalidOperationException>();
        }

        posted[1]();

        await Assert.That(thrown?.InnerException).IsSameReferenceAs(failure);

        await Assert.That(ran)
            .IsEquivalentTo(expected: ["admission 1", "admission 2"], ordering: CollectionOrdering.Matching);
    }

    // One unit has the turn, and the next one gets it only when the unit before it passed it. Thus, no
    // more than one work item for the line is on the pool.
    [Test]
    public async Task TheTurnGoesToOneUnitAtATimeInTheSequenceOfTheLine()
    {
        List<Action> posted = [];
        List<string> ran = [];
        AsyncMapPool pool = new(post: posted.Add);
        object first = new();
        object second = new();
        object third = new();

        await Assert.That(pool.TryTakeTheTurn(first)).IsTrue();
        await Assert.That(pool.TryTakeTheTurn(second)).IsFalse();

        pool.WaitForTheTurn(turn: second, work: () => ran.Add("second"), onFailure: TestUtil.Unexpected);
        pool.WaitForTheTurn(turn: third, work: () => ran.Add("third"), onFailure: TestUtil.Unexpected);

        await Assert.That(posted.Count).IsEqualTo(0);

        pool.PassTheTurn(first);

        await Assert.That(posted.Count).IsEqualTo(1);

        // The unit does not pass the turn, thus the pool passes it after the work.
        posted[0]();

        await Assert.That(ran).IsEquivalentTo(expected: ["second"], ordering: CollectionOrdering.Matching);
        await Assert.That(posted.Count).IsEqualTo(2);
        await Assert.That(pool.TryTakeTheTurn(first)).IsFalse();

        posted[1]();

        await Assert.That(ran).IsEquivalentTo(expected: ["second", "third"], ordering: CollectionOrdering.Matching);
        await Assert.That(posted.Count).IsEqualTo(2);
        await Assert.That(pool.TryTakeTheTurn(first)).IsTrue();
    }

    // The unit passes the turn in its work, as an end does when it has the transaction lock. The next
    // unit then starts before the work ends, and the pass after the work must not take its turn.
    [Test]
    public async Task ASecondPassOfOneTurnDoesNotPassTheTurnOfADifferentUnit()
    {
        List<Action> posted = [];
        AsyncMapPool pool = new(post: posted.Add);
        object first = new();
        object second = new();
        object third = new();
        int postedInTheWork = 0;

        await Assert.That(pool.TryTakeTheTurn(first)).IsTrue();

        pool.WaitForTheTurn(
            turn: second,
            work: () =>
            {
                pool.PassTheTurn(second);
                postedInTheWork = posted.Count;
            },
            onFailure: TestUtil.Unexpected);

        pool.WaitForTheTurn(turn: third, work: static () => { }, onFailure: TestUtil.Unexpected);
        pool.PassTheTurn(first);
        pool.PassTheTurn(first);
        posted[0]();

        await Assert.That(postedInTheWork).IsEqualTo(2);
        await Assert.That(pool.TryTakeTheTurn(first)).IsFalse();

        posted[1]();

        await Assert.That(pool.TryTakeTheTurn(first)).IsTrue();
    }

    // The holder passes the turn after the test of the second unit, and before that unit is in the
    // line. The holder then finds no unit, thus the second unit must give the turn to itself.
    [Test]
    public async Task AUnitThatComesAsTheLineEndsGetsTheTurn()
    {
        List<Action> posted = [];
        List<string> ran = [];
        AsyncMapPool pool = new(post: posted.Add);
        object first = new();
        object second = new();

        await Assert.That(pool.TryTakeTheTurn(first)).IsTrue();
        await Assert.That(pool.TryTakeTheTurn(second)).IsFalse();

        pool.PassTheTurn(first);
        pool.WaitForTheTurn(turn: second, work: () => ran.Add("second"), onFailure: TestUtil.Unexpected);

        await Assert.That(posted.Count).IsEqualTo(1);

        posted[0]();

        await Assert.That(ran).IsEquivalentTo(expected: ["second"], ordering: CollectionOrdering.Matching);
        await Assert.That(pool.TryTakeTheTurn(first)).IsTrue();
    }

    [Test]
    public async Task AUnitThatThrowsInTheLineGoesToItsOnFailureAndPassesTheTurn()
    {
        List<Action> posted = [];
        List<string> ran = [];
        List<Exception> failed = [];
        AsyncMapPool pool = new(post: posted.Add);
        InvalidOperationException failure = new("The test fails this end.");
        object first = new();

        await Assert.That(pool.TryTakeTheTurn(first)).IsTrue();

        pool.WaitForTheTurn(turn: new object(), work: () => throw failure, onFailure: failed.Add);
        pool.WaitForTheTurn(turn: new object(), work: () => ran.Add("third"), onFailure: TestUtil.Unexpected);
        pool.PassTheTurn(first);
        posted[0]();
        posted[1]();

        await Assert.That(failed).IsEquivalentTo(expected: new Exception[] { failure });
        await Assert.That(ran).IsEquivalentTo(expected: ["third"], ordering: CollectionOrdering.Matching);
        await Assert.That(pool.TryTakeTheTurn(first)).IsTrue();
    }

    // Many threads come to the line while it goes empty and fills again. Each unit runs one time, and
    // no two of them have the turn together.
    [Test]
    public async Task NoUnitIsLostWhereManyThreadsComeToTheLine()
    {
        const int threadCount = 8;
        const int unitsForEach = 20_000;

        UnitWatch watch = new();

        AsyncMapPool pool =
            new(post: static run =>
                ThreadPool.QueueUserWorkItem(callBack: static state => (state as Action)?.Invoke(), state: run));

        Thread[] threads = [.. Enumerable.Range(start: 0, count: threadCount).Select(_ => new Thread(Come))];

        foreach (Thread thread in threads)
        {
            thread.Start();
        }

        foreach (Thread thread in threads)
        {
            thread.Join();
        }

        TestUtil.WaitUntil(condition: () => watch.Ran == threadCount * unitsForEach, timeoutMs: 60_000);

        await Assert.That(watch.Together).IsEqualTo(0);

        return;

        void Come()
        {
            for (int i = 0; i < unitsForEach; i++)
            {
                object turn = new();

                if (pool.TryTakeTheTurn(turn))
                {
                    watch.Run(() => pool.PassTheTurn(turn));
                }
                else
                {
                    pool.WaitForTheTurn(
                        turn: turn,
                        work: () => watch.Run(() => pool.PassTheTurn(turn)),
                        onFailure: TestUtil.Unexpected);
                }
            }
        }
    }

    // Counts the units, and the units that have the turn while a different unit has it.
    private sealed class UnitWatch
    {
        private int inTheTurn;
        private int ran;
        private int together;

        public int Ran => Volatile.Read(ref this.ran);

        public int Together => Volatile.Read(ref this.together);

        public void Run([InstantHandle] Action passTheTurn)
        {
            if (Interlocked.Increment(ref this.inTheTurn) != 1)
            {
                Interlocked.Increment(ref this.together);
            }

            Interlocked.Decrement(ref this.inTheTurn);
            passTheTurn();
            Interlocked.Increment(ref this.ran);
        }
    }
}
