using System;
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

        using (LockHolder holder = LockHolder.Start(beforeTheEnd: static () => Transaction.OnStart(static () => { }).Dispose()))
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
    // first lost action stops the two threads.
    [Test]
    public async Task ARaceOfAFailedTryAndAReleaseRunsEachAction()
    {
        const int iterations = 20_000;
        int failedTries = 0;
        int lost = 0;
        bool stop = false;

        using ManualResetEventSlim held = new();
        using Barrier endOfIteration = new(2);

        Thread holder = new(() =>
        {
            Random random = new(17);

            for (int i = 0; i < iterations; i++)
            {
                int spins = random.Next(200);

                Transaction.RunVoid(() =>
                {
                    // ReSharper disable once AccessToDisposedClosure - This test joins the thread before the disposal.
                    held.Set();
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
            for (int i = 0; i < iterations; i++)
            {
                // ReSharper disable AccessToDisposedClosure - This test joins the thread before the disposal.
                held.Wait();
                held.Reset();

                if (!TransactionInternal.TryApply(code: static (_, _, _) => 0, state: 0, result: out int _))
                {
                    failedTries++;

                    // A box, not an event: a lost action can run in a test after this one.
                    StrongBox<bool> ran = new();

                    TransactionInternal.PostWhenFree(() => Volatile.Write(location: ref ran.Value, value: true));

                    if (!SpinWait.SpinUntil(condition: () => Volatile.Read(ref ran.Value), timeout: TimeSpan.FromSeconds(2)))
                    {
                        lost++;
                        Volatile.Write(location: ref stop, value: true);
                    }
                }

                endOfIteration.SignalAndWait();
                // ReSharper restore AccessToDisposedClosure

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
