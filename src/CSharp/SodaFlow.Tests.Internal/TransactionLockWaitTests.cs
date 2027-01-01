using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers a thread that waits for the transaction lock while a different
///     thread holds it. The wait of that thread must change nothing in the
///     transaction that holds the lock.
/// </summary>
public sealed class TransactionLockWaitTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    // B156: on an STA thread, Windows can call a window procedure while the thread waits for the
    // lock. A synchronization context that asks for wait notifications runs code at the same point,
    // and needs no window. Before the fix, that code found the transaction of the wait open, and
    // its sends joined that transaction. The graph that it built went to the queue of the worker.
    [Test]
    public async Task CodeThatRunsInTheWaitForTheLockOpensATransactionOfItsOwn()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            // Only Windows gives a wait on a lock to the synchronization context.
            return;
        }

        CellSink<int> valueCellSink = Cell.CreateSink(1);
        StreamSink<int> workStreamSink = Stream.CreateSink<int>();
        StreamSink<int> uiStreamSink = Stream.CreateSink<int>();
        List<int> uiValues = [];
        List<int> mapThreads = [];
        using ManualResetEventSlim workerHoldsTheLock = new();
        using ManualResetEventSlim codeRanInTheWait = new();
        bool? transactionWasOpen = null;
        int? sampled = null;
        IListener? lateListener = null;
        Exception? uiFailure = null;

        // ReSharper disable AccessToDisposedClosure - The test joins the thread before the disposals.
        using IListener uiListener = uiStreamSink.Listen(uiValues.Add);

        using IListener workListener = workStreamSink.Listen(_ =>
        {
            workerHoldsTheLock.Set();
            codeRanInTheWait.Wait(Limit);
        });

        Thread uiThread = new(() =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new CodeInTheWaitContext(
                    isEnabled: () => workerHoldsTheLock.IsSet,
                    code: () =>
                    {
                        transactionWasOpen = Transaction.IsActive();
                        codeRanInTheWait.Set();

                        lateListener = valueCellSink
                            .Map(v =>
                            {
                                mapThreads.Add(Environment.CurrentManagedThreadId);
                                return Cell.Constant(v);
                            })
                            .SwitchC()
                            .Listen(static _ => { });

                        valueCellSink.Send(5);
                        sampled = valueCellSink.Sample();
                    }));

            try
            {
                workerHoldsTheLock.Wait(Limit);
                uiStreamSink.Send(7);
            }
            catch (Exception e)
            {
                uiFailure = e;
            }
        });

        // ReSharper restore AccessToDisposedClosure
        uiThread.Start();
        workStreamSink.Send(1);
        uiThread.Join();
        lateListener?.Dispose();

        await Assert.That(uiFailure).IsNull();
        await Assert.That(transactionWasOpen).IsFalse();
        await Assert.That(sampled).IsEqualTo(5);
        await Assert.That(mapThreads.TrueForAll(id => id == uiThread.ManagedThreadId)).IsTrue();
        await Assert.That(uiValues).IsEquivalentTo(expected: [7], ordering: CollectionOrdering.Matching);
    }

    // B157: the thread that waits gets its exception, and the transaction that holds the lock keeps
    // its work. Before the fix, the failure path of the waiting thread emptied the static queue.
    [Test]
    public async Task AnInterruptOfTheWaitForTheLockKeepsTheWorkOfTheOtherThread()
    {
        StreamSink<int> workStreamSink = Stream.CreateSink<int>();
        StreamSink<int> waitingStreamSink = Stream.CreateSink<int>();
        List<int> workValues = [];
        List<int> waitingValues = [];
        using ManualResetEventSlim workerHoldsTheLock = new();
        bool isAtTheSend = false;
        Exception? waitFailure = null;

        // ReSharper disable AccessToDisposedClosure - The test joins the thread before the disposals.
        Thread waitingThread = new(() =>
        {
            workerHoldsTheLock.Wait(Limit);
            Volatile.Write(location: ref isAtTheSend, value: true);

            try
            {
                waitingStreamSink.Send(1);
            }
            catch (ThreadInterruptedException e)
            {
                waitFailure = e;
            }

            waitingStreamSink.Send(2);
        });

        bool interrupted = false;

        using IListener holdingListener = workStreamSink.Listen(_ =>
        {
            if (interrupted)
            {
                return;
            }

            interrupted = true;
            workerHoldsTheLock.Set();

            // The thread waits for the event, sets the flag, and waits for the lock. The interrupt must
            // come in the second wait. After the flag, that is the only wait of the thread.
            SpinWait.SpinUntil(
                condition: () => Volatile.Read(ref isAtTheSend)
                    && (waitingThread.ThreadState & ThreadState.WaitSleepJoin) != 0,
                timeout: Limit);

            waitingThread.Interrupt();

            SpinWait.SpinUntil(condition: () => Volatile.Read(ref waitFailure) != null, timeout: Limit);
        });

        // ReSharper restore AccessToDisposedClosure
        using IListener workListener = workStreamSink.Map(static v => v + 1).Map(static v => v).Listen(workValues.Add);
        using IListener waitingListener = waitingStreamSink.Listen(waitingValues.Add);

        waitingThread.Start();
        workStreamSink.Send(10);
        waitingThread.Join();
        workStreamSink.Send(20);

        await Assert.That(waitFailure).IsNotNull();
        await Assert.That(workValues).IsEquivalentTo(expected: [11, 21], ordering: CollectionOrdering.Matching);
        await Assert.That(waitingValues).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
    }

    // B186: a thread that holds the transaction lock can wait for the lock of the listeners, which a
    // dispose on a different thread takes. Before the fix, the wait ran other code on the thread, in
    // the middle of its transaction.
    [Test]
    public async Task NoOtherCodeRunsInTheWaitForAnInnerLockOfATransaction()
    {
        bool otherCodeRan = false;

        (Exception? failure, List<int> values) = ListenWhileTheListenersLockIsHeld(
            whileHeld: static _ => { },
            code: () => otherCodeRan = true,
            afterTheListen: static () => { });

        await Assert.That(failure).IsNull();
        await Assert.That(otherCodeRan).IsFalse();
        await Assert.That(values).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }

    // An interrupt between two steps of a change to the graph leaves the graph incomplete. Thus, the
    // wait for an inner lock gives the interrupt to the next wait of the thread.
    [Test]
    public async Task AnInterruptOfTheWaitForAnInnerLockComesAtTheNextWaitOfTheThread()
    {
        bool isInterruptedLater = false;

        (Exception? failure, List<int> values) = ListenWhileTheListenersLockIsHeld(
            whileHeld: static thread => thread.Interrupt(),
            code: static () => { },
            afterTheListen: () =>
            {
                try
                {
                    Thread.Sleep(1);
                }
                catch (ThreadInterruptedException)
                {
                    isInterruptedLater = true;
                }
            });

        await Assert.That(failure).IsNull();
        await Assert.That(isInterruptedLater).IsTrue();
        await Assert.That(values).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }

    // Listens to a cell of 1 in a transaction, and sends 2 after that. While the thread listens, a
    // different thread holds the lock of the listeners for a time that is long enough for a wait. The
    // code runs in the first wait that runs other code.
    private static (Exception? Failure, List<int> Values) ListenWhileTheListenersLockIsHeld(
        Action<Thread> whileHeld,
        Action code,
        Action afterTheListen)
    {
        object listenersLock =
            typeof(Node).GetField(name: "ListenersLock", bindingAttr: BindingFlags.Static | BindingFlags.NonPublic)
                ?.GetValue(null)
            ?? throw new InvalidOperationException("The lock of the listeners has a different name.");

        CellSink<int> valueCellSink = Cell.CreateSink(1);
        List<int> values = [];
        bool isAtTheListen = false;
        Exception? failure = null;
        IListener? valueListener = null;

        Thread uiThread = new(() =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new CodeInTheWaitContext(isEnabled: () => Volatile.Read(ref isAtTheListen), code: code));

            try
            {
                Transaction.RunVoid(() =>
                {
                    Volatile.Write(location: ref isAtTheListen, value: true);
                    valueListener = valueCellSink.Listen(values.Add);
                    Volatile.Write(location: ref isAtTheListen, value: false);
                });

                afterTheListen();
            }
            catch (Exception e)
            {
                failure = e;
            }
        });

        lock (listenersLock)
        {
            uiThread.Start();
            SpinWait.SpinUntil(condition: () => Volatile.Read(ref isAtTheListen), timeout: Limit);
            Thread.Sleep(100);
            whileHeld(uiThread);
            Thread.Sleep(100);
        }

        uiThread.Join();
        valueCellSink.Send(2);
        valueListener?.Dispose();

        return (Failure: failure, Values: values);
    }

    // Runs the code one time, in the first wait of the thread after the condition is true.
    private sealed class CodeInTheWaitContext : SynchronizationContext
    {
        private readonly Action code;
        private readonly Func<bool> isEnabled;
        private bool ran;

        internal CodeInTheWaitContext(Func<bool> isEnabled, Action code)
        {
            this.isEnabled = isEnabled;
            this.code = code;
            this.SetWaitNotificationRequired();
        }

        public override SynchronizationContext CreateCopy() => this;

        public override int Wait(IntPtr[] waitHandles, bool waitAll, int millisecondsTimeout)
        {
            if (!this.ran && this.isEnabled())
            {
                this.ran = true;
                this.code();
            }

            return base.Wait(waitHandles: waitHandles, waitAll: waitAll, millisecondsTimeout: millisecondsTimeout);
        }
    }
}
