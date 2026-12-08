using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers PostWhenFree: an action that waits for the transaction lock runs one
///     time, on the thread that next frees the lock, after it frees it. Where the
///     lock is free, the action runs now.
/// </summary>
public sealed class PostWhenFreeTests
{
    // This is also the state after a release between a failed TryApply and the add: the lock is
    // free, and no thread frees it again. The second try of PostWhenFree runs the action then.
    [Test]
    public async Task WithTheLockFreeTheActionRunsNowOnThisThread()
    {
        int thisThread = Environment.CurrentManagedThreadId;
        int ranOn = 0;

        TransactionInternal.PostWhenFree(() => ranOn = Environment.CurrentManagedThreadId);

        await Assert.That(ranOn).IsEqualTo(thisThread);
    }

    [Test]
    public async Task WithTheLockHeldTheActionRunsOneTimeOnTheThreadThatFreesItAfterTheRelease()
    {
        int runs = 0;
        int ranOn = 0;
        bool lockFreeInTheAction = false;
        bool inATransaction = true;

        using LockHolder holder = LockHolder.Start();

        TransactionInternal.PostWhenFree(() =>
        {
            runs++;
            ranOn = Environment.CurrentManagedThreadId;
            inATransaction = TransactionInternal.HasCurrentTransaction();
            lockFreeInTheAction = ATransactionOnADifferentThreadRunsNow();
        });

        await Assert.That(runs).IsEqualTo(0).Because("a different thread holds the lock");
        await Assert.That(holder.Release()).IsTrue();
        await Assert.That(runs).IsEqualTo(1);
        await Assert.That(ranOn).IsEqualTo(holder.ThreadId);
        await Assert.That(inATransaction).IsFalse();
        await Assert.That(lockFreeInTheAction).IsTrue();
    }

    // The release of a root transaction takes only the actions that wait. After they ran, a
    // different release runs nothing again.
    [Test]
    public async Task AReleaseWithNoActionThatWaitsRunsNothing()
    {
        int runs = 0;

        using (LockHolder holder = LockHolder.Start())
        {
            TransactionInternal.PostWhenFree(() => Interlocked.Increment(ref runs));

            await Assert.That(holder.Release()).IsTrue();
        }

        using (LockHolder holder = LockHolder.Start())
        {
            await Assert.That(holder.Release()).IsTrue();
        }

        Transaction.RunVoid(static () => { });

        await Assert.That(runs).IsEqualTo(1);
    }

    // A thread that holds the lock in a transaction can take it again and free it, as OnStart does.
    // The lock is then still held, and the action waits for the release of the transaction.
    [Test]
    public async Task AReleaseOfANestedHoldRunsNothing()
    {
        bool inATransaction = true;
        int runs = 0;

        using (LockHolder holder = LockHolder.Start(
                   beforeTheEnd: static () => Transaction.OnStart(static () => { }).Dispose()))
        {
            TransactionInternal.PostWhenFree(() =>
            {
                runs++;
                inATransaction = TransactionInternal.HasCurrentTransaction();
            });

            await Assert.That(holder.Release()).IsTrue();
        }

        await Assert.That(runs).IsEqualTo(1);
        await Assert.That(inATransaction).IsFalse().Because("the action ran after the release of the transaction");
    }

    [Test]
    public async Task ActionsRunInTheSequenceOfTheirAdds()
    {
        string sequence = string.Empty;

        using (LockHolder holder = LockHolder.Start())
        {
            TransactionInternal.PostWhenFree(() => sequence += "a");
            TransactionInternal.PostWhenFree(() => sequence += "b");
            TransactionInternal.PostWhenFree(() => sequence += "c");

            await Assert.That(holder.Release()).IsTrue();
        }

        await Assert.That(sequence).IsEqualTo("abc");
    }

    // A throw from an action comes out of the call that freed the lock, as a throw from an action
    // after the release does. The actions after it run, and the lock is free.
    [Test]
    public async Task AThrowFromAnActionComesOutOfTheReleaseAndTheActionsAfterItRun()
    {
        bool secondRan = false;

        using LockHolder holder = LockHolder.Start();

        TransactionInternal.PostWhenFree(static () => throw new InvalidOperationException("the action fails"));
        TransactionInternal.PostWhenFree(() => secondRan = true);

        await Assert.That(holder.Release()).IsTrue();
        await Assert.That(holder.Thrown).IsTypeOf<InvalidOperationException>();
        await Assert.That(secondRan).IsTrue();
        await Assert.That(ATransactionOnADifferentThreadRunsNow()).IsTrue();
    }

    // A try that fails, and a release on a different thread at about the same time. Each action
    // runs, also where the release came between the try and the add. No release follows the
    // release of an iteration before the check, thus an action that no thread took stays. The
    // first lost action stops the two threads. The two threads meet by spins, not by an event.
    // Thus, the time to wake a thread does not decide which comes first, on any runtime. The
    // holder keeps the lock until the trier is about to try. Then each spins a random count.
    [Test]
    public async Task ARaceOfAFailedTryAndAReleaseRunsEachAction()
    {
        const int iterations = 20_000;
        int failedTries = 0;
        int lost = 0;
        bool stop = false;
        int holderIn = 0;
        int trierReady = 0;

        using Barrier endOfIteration = new(2);

        Thread holder = new(() =>
        {
            Random random = new(17);

            for (int i = 1; i <= iterations; i++)
            {
                int iteration = i;
                int spins = random.Next(200);

                Transaction.RunVoid(() =>
                {
                    Volatile.Write(location: ref holderIn, value: iteration);
                    SpinUntil(() => Volatile.Read(ref trierReady) == iteration);
                    Thread.SpinWait(spins);
                });

                // ReSharper disable once AccessToDisposedClosure - This test joins the thread before the disposal.
                endOfIteration.SignalAndWait();

                if (Volatile.Read(ref stop))
                {
                    return;
                }
            }
        }) { IsBackground = true };

        Thread trier = new(() =>
        {
            Random random = new(29);

            for (int i = 1; i <= iterations; i++)
            {
                int iteration = i;
                int spins = random.Next(200);

                SpinUntil(() => Volatile.Read(ref holderIn) == iteration);
                Volatile.Write(location: ref trierReady, value: iteration);
                Thread.SpinWait(spins);

                if (!TransactionInternal.TryApply(code: static (_, _, _) => 0, state: 0, result: out int _))
                {
                    failedTries++;

                    // A box, not an event: a lost action can run in a test after this one.
                    StrongBox<bool> ran = new();

                    TransactionInternal.PostWhenFree(() => Volatile.Write(location: ref ran.Value, value: true));

                    if (!SpinWait.SpinUntil(
                            condition: () => Volatile.Read(ref ran.Value),
                            timeout: TimeSpan.FromSeconds(2)))
                    {
                        lost++;
                        Volatile.Write(location: ref stop, value: true);
                    }
                }

                // ReSharper disable once AccessToDisposedClosure - This test joins the thread before the disposal.
                endOfIteration.SignalAndWait();

                if (Volatile.Read(ref stop))
                {
                    return;
                }
            }
        }) { IsBackground = true };

        holder.Start();
        trier.Start();

        await Assert.That(trier.Join(TimeSpan.FromMinutes(2))).IsTrue();
        await Assert.That(holder.Join(TimeSpan.FromMinutes(2))).IsTrue();
        await Assert.That(lost).IsEqualTo(0);
        await Assert.That(failedTries).IsGreaterThan(0).Because("some tries found the lock held");
    }

    // The disposal of a start hook takes the lock. Its release is then the last one, and it runs
    // the actions that wait.
    [Test]
    public async Task TheDisposalOfAStartHookRunsTheActionsThatWaitAtItsRelease()
    {
        int ranOn = 0;
        IDisposable hook = TransactionInternal.OnStartImpl(static () => { });

        AddAnActionThatNoReleaseTook(() => ranOn = Environment.CurrentManagedThreadId);

        int thisThread = Environment.CurrentManagedThreadId;
        hook.Dispose();

        await Assert.That(ranOn).IsEqualTo(thisThread);
    }

    // An add of a start hook takes no lock. Thus, it runs no action that waits. A throw from such
    // an action cannot leave the call after the add, with the hook added and no registration.
    [Test]
    public async Task AnAddOfAStartHookRunsNoActionThatWaitsAndItsDisposalRemovesTheHookAlsoWhenAnActionThrows()
    {
        int hookRuns = 0;

        AddAnActionThatNoReleaseTook(static () => throw new InvalidOperationException("the action fails"));

        IDisposable hook = TransactionInternal.OnStartImpl(() => hookRuns++);

        await Assert.That(hook.Dispose).Throws<InvalidOperationException>();

        Transaction.RunVoid(static () => { });

        await Assert.That(hookRuns).IsEqualTo(0).Because("the disposal removed the hook before its release");
    }

    // At the depth limit, the transaction of TryApply throws before it takes the lock. The release
    // of the hold of TryApply is then the last one, and it runs the actions that wait.
    [Test]
    public async Task TheReleaseOfAHoldOfTryApplyAtTheDepthLimitRunsTheActionsThatWait()
    {
        bool ran = false;
        Exception? thrown = null;

        Level(1);

        await Assert.That(thrown).IsTypeOf<DeferredChainLimitException>();
        await Assert.That(ran).IsTrue();

        return;

        // Each level runs its action after the release, one level deeper than the level before.
        void Level(int depth) => Transaction.RunVoid(() => TransactionInternal.AfterReleaseImpl(() =>
        {
            if (depth < TransactionInternal.AfterReleaseDepthLimit)
            {
                Level(depth + 1);

                return;
            }

            AddAnActionThatNoReleaseTook(() => ran = true);

            try
            {
                _ = TransactionInternal.TryApply(code: static (_, _, _) => 0, state: 0, result: out int _);
            }
            catch (Exception e)
            {
                thrown = e;
            }
        }));
    }

    // A thread one level below the depth limit frees the lock and takes an action of a different
    // thread. That action opens a transaction. It runs at depth zero, thus the limit of this thread
    // does not fail it.
    [Test]
    public async Task AnActionThatWaitsRunsAtDepthZeroOnAThreadNearTheDepthLimit()
    {
        bool transactionRan = false;
        Exception? thrown = null;

        Level(1);

        await Assert.That(thrown).IsNull();
        await Assert.That(transactionRan).IsTrue();

        return;

        // Each level runs its action after the release, one level deeper than the level before.
        void Level(int depth) => Transaction.RunVoid(() => TransactionInternal.AfterReleaseImpl(() =>
        {
            if (depth < TransactionInternal.AfterReleaseDepthLimit - 1)
            {
                Level(depth + 1);

                return;
            }

            Transaction.RunVoid(() => AddAnActionThatNoReleaseTook(() =>
            {
                try
                {
                    Transaction.RunVoid(() => transactionRan = true);
                }
                catch (Exception e)
                {
                    thrown = e;
                }
            }));
        }));
    }

    // Adds the action while a different thread holds the lock, as PostWhenFree does after a failed
    // try. Where this thread holds the lock, its next release takes the action. Otherwise, the
    // other thread frees the lock with a plain Monitor.Exit, which takes no action. Thus, the
    // action waits for the next release that takes the actions, as after a lost race.
    private static void AddAnActionThatNoReleaseTook(Action action)
    {
        object transactionLock =
            typeof(TransactionInternal)
                .GetField(name: "TransactionLock", bindingAttr: BindingFlags.NonPublic | BindingFlags.Static)
                ?.GetValue(null)
            ?? throw new InvalidOperationException("SodaFlow.Core has no TransactionLock field.");

        if (Monitor.IsEntered(transactionLock))
        {
            Add();

            return;
        }

        Thread holder = new(() =>
        {
            Monitor.Enter(transactionLock);

            try
            {
                Add();
            }
            finally
            {
                Monitor.Exit(transactionLock);
            }
        }) { IsBackground = true };

        holder.Start();
        _ = holder.Join(TimeSpan.FromSeconds(10));

        return;

        // On a thread that does not hold the lock, thus the second try of PostWhenFree fails.
        void Add()
        {
            Thread adder = new(() => TransactionInternal.PostWhenFree(action)) { IsBackground = true };
            adder.Start();
            _ = adder.Join(TimeSpan.FromSeconds(10));
        }
    }

    // Spins until the condition is true. The spin yields the processor after some rounds, thus it
    // also ends on a machine with one processor.
    private static void SpinUntil(Func<bool> condition)
    {
        SpinWait spin = default;

        while (!condition())
        {
            spin.SpinOnce();
        }
    }

    // Runs a transaction on a different thread, and answers true when it ends within 5 seconds.
    private static bool ATransactionOnADifferentThreadRunsNow()
    {
        Thread other = new(static () => Transaction.RunVoid(static () => { })) { IsBackground = true };
        other.Start();

        return other.Join(TimeSpan.FromSeconds(5));
    }

    // A thread that holds the transaction lock in a transaction until the test releases it. The
    // transaction then runs its last action, and ends.
    private sealed class LockHolder : IDisposable
    {
        private readonly ManualResetEventSlim entered = new();
        private readonly ManualResetEventSlim release = new();
        private readonly Thread thread;

        private LockHolder(Action? beforeTheEnd) =>
            this.thread = new Thread(() =>
            {
                this.ThreadId = Environment.CurrentManagedThreadId;

                try
                {
                    Transaction.RunVoid(() =>
                    {
                        this.entered.Set();
                        this.release.Wait(TimeSpan.FromSeconds(10));
                        beforeTheEnd?.Invoke();
                    });
                }
                catch (Exception e)
                {
                    this.Thrown = e;
                }
            }) { IsBackground = true };

        // The thread that holds the lock.
        internal int ThreadId { get; private set; }

        // The throw that came out of the transaction, or null.
        internal Exception? Thrown { get; private set; }

        public void Dispose()
        {
            this.release.Set();
            _ = this.thread.Join(TimeSpan.FromSeconds(10));
            this.entered.Dispose();
            this.release.Dispose();
        }

        internal static LockHolder Start(Action? beforeTheEnd = null)
        {
            LockHolder holder = new(beforeTheEnd);
            holder.thread.Start();
            _ = holder.entered.Wait(TimeSpan.FromSeconds(10));

            return holder;
        }

        // Ends the transaction, and answers true when the thread ended in time.
        internal bool Release()
        {
            this.release.Set();

            return this.thread.Join(TimeSpan.FromSeconds(10));
        }
    }
}
