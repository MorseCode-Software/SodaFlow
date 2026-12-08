using System;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers TryApply. The code runs as Apply runs it when the lock is free. It
///     does not run when a transaction on a different thread holds the lock. The
///     lock is free again after it, also for the actions after the release.
/// </summary>
public sealed class TryApplyTests
{
    [Test]
    public async Task WithTheLockFreeTheCodeRunsInANewTransactionAndTheLockIsFreeAfter()
    {
        bool ran = TransactionInternal.TryApply(
            code: static (trans, created, state) =>
                (Current: ReferenceEquals(objA: trans, objB: TransactionInternal.GetCurrentTransaction()) && created,
                    Result: state + 1),
            state: 6,
            result: out (bool Current, int Result) result);

        await Assert.That(ran).IsTrue();
        await Assert.That(result.Result).IsEqualTo(7);
        await Assert.That(result.Current).IsTrue();
        await Assert.That(TransactionInternal.HasCurrentTransaction()).IsFalse();
        await Assert.That(ATransactionOnADifferentThreadRunsNow()).IsTrue().Because("this thread holds no lock after TryApply");
    }

    [Test]
    public async Task WithTheLockHeldByADifferentThreadTheCodeDoesNotRun()
    {
        using ManualResetEventSlim entered = new();
        using ManualResetEventSlim release = new();

        Thread holder = new(() => Transaction.RunVoid(() =>
        {
            // ReSharper disable AccessToDisposedClosure - This test joins the thread before the disposal. A thread that does not end in time fails the test.
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            // ReSharper restore AccessToDisposedClosure
        })) { IsBackground = true };

        holder.Start();
        _ = entered.Wait(TimeSpan.FromSeconds(10));

        bool codeRan = false;

        bool ran = TransactionInternal.TryApply(
            code: (_, _, _) => codeRan = true,
            state: 0,
            result: out bool _);

        release.Set();

        bool holderClosed = holder.Join(TimeSpan.FromSeconds(10));

        await Assert.That(ran).IsFalse();
        await Assert.That(codeRan).IsFalse();
        await Assert.That(holderClosed).IsTrue();
        await Assert.That(TransactionInternal.HasCurrentTransaction()).IsFalse();
    }

    // TryApply holds the lock two times while its transaction runs. It gives back its own hold
    // before the code. Thus, the release of the transaction frees the lock. An action after the
    // release can then wait for a transaction on a different thread.
    [Test]
    public async Task AnActionAfterTheReleaseRunsWithTheLockFree()
    {
        bool otherRanInTheAction = false;

        _ = TransactionInternal.TryApply(
            code: (_, _, _) =>
            {
                TransactionInternal.AfterReleaseImpl(() => otherRanInTheAction = ATransactionOnADifferentThreadRunsNow());

                return 0;
            },
            state: 0,
            result: out int _);

        await Assert.That(otherRanInTheAction).IsTrue();
    }

    [Test]
    public async Task InAnOpenTransactionTheCodeRunsInThatTransaction()
    {
        bool ranInTheOpen = false;

        bool ran = TransactionInternal.Apply((outer, _) =>
            TransactionInternal.TryApply(
                code: (trans, created, _) => ranInTheOpen = ReferenceEquals(objA: trans, objB: outer) && !created,
                state: 0,
                result: out bool _));

        await Assert.That(ran).IsTrue();
        await Assert.That(ranInTheOpen).IsTrue();
        await Assert.That(ATransactionOnADifferentThreadRunsNow()).IsTrue().Because("this thread holds no lock after TryApply");
    }

    // A throw from the code leaves TryApply, and the lock is free after it.
    [Test]
    public async Task AThrowFromTheCodeLeavesTheLockFree()
    {
        await Assert.That(() => TransactionInternal.TryApply<int, int>(
                code: static (_, _, _) => throw new InvalidOperationException("the code fails"),
                state: 0,
                result: out _))
            .Throws<InvalidOperationException>();

        await Assert.That(ATransactionOnADifferentThreadRunsNow()).IsTrue();
    }

    // A start hook runs after the transaction takes the lock and before the code. Its throw leaves
    // TryApply, the code does not run, and the lock is free after it. The hook throws only on this
    // thread, one time, thus a test on a different thread does not see it.
    [Test]
    public async Task AThrowBeforeTheCodeLeavesTheLockFree()
    {
        int thisThread = Environment.CurrentManagedThreadId;
        int armed = 1;
        bool codeRan = false;

        using (Transaction.OnStart(() =>
               {
                   if (Environment.CurrentManagedThreadId == thisThread && Interlocked.Exchange(location1: ref armed, value: 0) == 1)
                   {
                       throw new InvalidOperationException("the start hook fails");
                   }
               }))
        {
            await Assert.That(() => TransactionInternal.TryApply(
                    code: (_, _, _) => codeRan = true,
                    state: 0,
                    result: out bool _))
                .Throws<InvalidOperationException>();
        }

        await Assert.That(codeRan).IsFalse();
        await Assert.That(ATransactionOnADifferentThreadRunsNow()).IsTrue();
    }

    // A start hook runs with no transaction open on this thread, thus a hook can call TryApply. The
    // TryApply of the hook and the TryApply of the transaction each give back their own hold. The
    // hook calls TryApply only on this thread, one time.
    [Test]
    public async Task ATryApplyInAStartHookOfATryApplyLeavesTheLockFree()
    {
        int thisThread = Environment.CurrentManagedThreadId;
        int armed = 1;
        bool hookCodeRan = false;
        bool codeRan = false;

        using (Transaction.OnStart(() =>
               {
                   if (Environment.CurrentManagedThreadId == thisThread && Interlocked.Exchange(location1: ref armed, value: 0) == 1)
                   {
                       _ = TransactionInternal.TryApply(
                           code: (_, _, _) => hookCodeRan = true,
                           state: 0,
                           result: out bool _);
                   }
               }))
        {
            _ = TransactionInternal.TryApply(
                code: (_, _, _) => codeRan = true,
                state: 0,
                result: out bool _);
        }

        await Assert.That(hookCodeRan).IsTrue();
        await Assert.That(codeRan).IsTrue();
        await Assert.That(ATransactionOnADifferentThreadRunsNow()).IsTrue().Because("this thread holds no lock after TryApply");
    }

    // A start hook asks for an action after the release, and then throws. The action runs when the
    // lock is free, and the hold of TryApply is also free then. The action calls TryApply, and the
    // lock is free after it.
    [Test]
    public async Task ATryApplyInAnActionAfterTheReleaseOfAThrowFromAStartHookLeavesTheLockFree()
    {
        int thisThread = Environment.CurrentManagedThreadId;
        int armed = 1;
        bool otherRanInTheAction = false;
        bool actionCodeRan = false;

        using (Transaction.OnStart(() =>
               {
                   if (Environment.CurrentManagedThreadId == thisThread && Interlocked.Exchange(location1: ref armed, value: 0) == 1)
                   {
                       TransactionInternal.AfterReleaseImpl(() =>
                       {
                           otherRanInTheAction = ATransactionOnADifferentThreadRunsNow();

                           _ = TransactionInternal.TryApply(
                               code: (_, _, _) => actionCodeRan = true,
                               state: 0,
                               result: out bool _);
                       });

                       throw new InvalidOperationException("the start hook fails");
                   }
               }))
        {
            await Assert.That(static () => TransactionInternal.TryApply(
                    code: static (_, _, _) => 0,
                    state: 0,
                    result: out int _))
                .Throws<InvalidOperationException>();
        }

        await Assert.That(otherRanInTheAction).IsTrue().Because("the action ran with the lock free");
        await Assert.That(actionCodeRan).IsTrue();
        await Assert.That(ATransactionOnADifferentThreadRunsNow()).IsTrue().Because("this thread holds no lock after TryApply");
    }

    // At the depth limit of the actions after the release, the transaction throws before it takes
    // the lock. TryApply then gives back its hold, and the lock is free after the throw.
    [Test]
    public async Task AThrowAtTheDepthLimitBeforeTheTransactionTakesTheLockLeavesTheLockFree()
    {
        Exception? thrown = null;
        bool codeRan = false;
        bool lockFree = false;

        Level(1);

        await Assert.That(thrown).IsTypeOf<DeferredChainLimitException>();
        await Assert.That(codeRan).IsFalse();
        await Assert.That(lockFree).IsTrue().Because("the hold of TryApply was given back");

        return;

        // Each level runs its action after the release, one level deeper than the level before.
        void Level(int depth) => Transaction.RunVoid(() => TransactionInternal.AfterReleaseImpl(() =>
        {
            if (depth < TransactionInternal.AfterReleaseDepthLimit)
            {
                Level(depth + 1);

                return;
            }

            try
            {
                _ = TransactionInternal.TryApply(
                    code: (_, _, _) => codeRan = true,
                    state: 0,
                    result: out bool _);
            }
            catch (Exception e)
            {
                thrown = e;
            }

            lockFree = ATransactionOnADifferentThreadRunsNow();
        }));
    }

    // Runs a transaction on a different thread, and answers true when it ends within 5 seconds.
    private static bool ATransactionOnADifferentThreadRunsNow()
    {
        Thread other = new(static () => Transaction.RunVoid(static () => { })) { IsBackground = true };
        other.Start();

        return other.Join(TimeSpan.FromSeconds(5));
    }
}
