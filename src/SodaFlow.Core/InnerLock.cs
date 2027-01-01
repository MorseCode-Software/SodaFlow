using System.Threading;

namespace SodaFlow;

/// <summary>
///     Takes a lock that code can wait for while it holds the transaction lock.
///     The wait runs no other code on the thread.
/// </summary>
/// <remarks>
///     <para>
///         A usual wait for a lock on an STA thread lets Windows call a window
///         procedure or a COM method on that thread. A wait below a
///         synchronization context that asks for wait notifications runs the code of
///         that context. In a transaction, that code finds the transaction of its
///         own thread open. A send there joins the transaction, or throws because the
///         transaction is in a callback. A sample there reads a state that is not
///         complete.
///     </para>
///     <para>
///         The threads that hold these locks run no code of a user, except the
///         comparer of a timer system. Thus, each wait is short. The lock of a
///         transaction is different. Its holder runs the code of a user, and a UI
///         thread that waits for it must continue to answer. Thus, the transaction
///         lock keeps the usual wait.
///     </para>
/// </remarks>
internal static class InnerLock
{
    private const int YieldsBeforeSleep = 100;

    /// <summary>
    ///     Takes the lock of <paramref name="gate" />. A dispose of the result
    ///     releases it. The result is for a <c>using</c> statement only.
    /// </summary>
    internal static Scope Enter(object gate)
    {
        if (!Monitor.TryEnter(gate))
        {
            Wait(gate);
        }

        return new Scope(gate);
    }

    private static void Wait(object gate)
    {
        if (CanRunOtherCodeInAWait())
        {
            WaitAndRunNoOtherCode(gate);
        }
        else
        {
            Monitor.Enter(gate);
        }
    }

    private static bool CanRunOtherCodeInAWait() =>
        Thread.CurrentThread.GetApartmentState() == ApartmentState.STA
        || SynchronizationContext.Current?.IsWaitNotificationRequired() == true;

    // Neither a yield nor a sleep runs other code on the thread. The sleep is for a holder that gets
    // no processor time while this thread uses it.
    private static void WaitAndRunNoOtherCode(object gate)
    {
        bool isInterrupted = false;
        int yields = 0;

        while (!Monitor.TryEnter(gate))
        {
            if (yields < YieldsBeforeSleep)
            {
                yields++;
                Thread.Yield();

                continue;
            }

            try
            {
                Thread.Sleep(1);
            }
            catch (ThreadInterruptedException)
            {
                // An interrupt here stops a change of the graph between two of its steps. The next
                // wait of the thread gets it.
                isInterrupted = true;
            }
        }

        if (isInterrupted)
        {
            Thread.CurrentThread.Interrupt();
        }
    }

    /// <summary>Holds the lock until its dispose.</summary>
    internal readonly ref struct Scope
    {
        private readonly object gate;

        internal Scope(object gate) => this.gate = gate;

        public void Dispose() => Monitor.Exit(this.gate);
    }
}
