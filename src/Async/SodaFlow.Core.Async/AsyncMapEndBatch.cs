using System;
using System.Collections.Generic;

namespace SodaFlow.Async;

/// <summary>
///     The end of one or more items, which waits in the line of
///     <see cref="AsyncMapPool" />.
/// </summary>
internal abstract class AsyncMapEndInTheLine
{
    /// <summary>
    ///     Makes the effects of the end, in the transaction that is open.
    /// </summary>
    /// <param name="transaction">The transaction of this end alone.</param>
    /// <param name="batch">
    ///     Gets the start of each operation that this end starts, or null where the
    ///     end gives a start to <see cref="TransactionInternal.AfterReleaseImpl" />
    ///     itself.
    /// </param>
    public abstract void Run(TransactionInternal transaction, AsyncMapEndBatch? batch);

    /// <summary>
    ///     Does the work after a failure of the transaction of this end, with no
    ///     transaction open. It must not throw.
    /// </summary>
    public abstract void Fail(Exception failure);

    /// <summary>
    ///     Gives an exception with no caller to the pipeline. It must not throw.
    /// </summary>
    public abstract void Report(Exception failure);
}

/// <summary>
///     Runs the oldest end in the line of <see cref="AsyncMapPool" />, and then
///     the ends behind it, in one hold of the transaction lock. Each end has a
///     transaction of its own.
/// </summary>
/// <remarks>
///     <para>
///         One thread waits for the lock with all ends in the line. The lock is not
///         fair. Thus, where several threads send without pause, that thread gets
///         the lock for a small part of the time. With one end for each hold of the
///         lock, the line then increases with no limit.
///     </para>
///     <para>
///         The first end runs in the root transaction, and each end after it runs in
///         a posted action, which has a child transaction. The batch stops at an end
///         that leaves work for after its commit: a posted action, a split, an
///         action after the release, or a throw. That work then runs before the
///         next end, as for an end with a hold of its own. Thus, an action after
///         the release that blocks its thread stops no other end.
///     </para>
///     <para>
///         The start of an operation does not stop the batch, because each end of a
///         Queue strategy can make one. It goes to the pool, because it can also
///         block its thread.
///     </para>
/// </remarks>
internal sealed class AsyncMapEndBatch
{
    /// <summary>
    ///     The largest number of ends in one hold of the lock. Each other thread
    ///     waits for the lock that long.
    /// </summary>
    /// <remarks>
    ///     CONTRIBUTING.md has the measurement for this number. On .NET Framework and
    ///     .NET Standard, one hold has one end. There, a thread cannot go into the
    ///     execution context of a different end while a transaction is open.
    /// </remarks>
#if NET
    internal const int LargestBatch = 64;
#else
    internal const int LargestBatch = 1;
#endif

    // The object of the turn.
    private readonly AsyncMapEndInTheLine first;
    private readonly Action passTheTurn;
    private readonly AsyncMapPool pool;

    // The starts of the last end, in their sequence.
    private readonly List<Action> starts = [];

    // The number of ends in this hold, and the last one of them.
    private int count;
    private AsyncMapEndInTheLine last;

    private AsyncMapEndBatch(AsyncMapPool pool, AsyncMapEndInTheLine first)
    {
        this.pool = pool;
        this.first = first;
        this.last = first;
        this.passTheTurn = () => pool.PassTheTurn(first);
    }

    /// <summary>
    ///     Runs <paramref name="first" />, and the ends behind it in the line, with no
    ///     transaction open.
    /// </summary>
    /// <remarks>
    ///     Each end runs in its own execution context, and this thread stays in the
    ///     context of the last one. The pool gives its thread a new context for the
    ///     next work item.
    /// </remarks>
    /// <param name="pool">The pool that holds the line.</param>
    /// <param name="first">The end that has the turn. It is also the object of that turn.</param>
    internal static void Run(AsyncMapPool pool, AsyncMapEndInTheLine first)
    {
        AsyncMapEndBatch batch = new(pool: pool, first: first);

        try
        {
            TransactionInternal.ApplyInNewTransaction(
                code: static (transaction, state) =>
                {
                    state.RunTheLast(transaction: transaction, root: transaction);

                    return UnitInternal.Value;
                },
                state: batch);
        }
        catch (Exception failure)
        {
            // Only the last end can fail, because the batch stops at a failure. The ends before it
            // committed.
            batch.last.Fail(failure);
        }
        finally
        {
            // A start hook can fail the transaction before the end passes the turn.
            batch.passTheTurn();
        }
    }

    /// <summary>
    ///     Runs the start of an operation when no transaction is open on its thread.
    ///     Call this at the commit of the end that starts the operation.
    /// </summary>
    /// <remarks>
    ///     Where the batch goes on, the starts of one end go to the pool together, in
    ///     their sequence. Otherwise, they run on this thread after the release.
    /// </remarks>
    /// <param name="start">The start of the operation. It must not throw.</param>
    internal void AddStart(Action start) => this.starts.Add(start);

    private void RunTheLast(TransactionInternal transaction, TransactionInternal root)
    {
        this.count++;

        // No end can come after this one in this hold. Thus, the turn goes on at once, and the next end
        // can wait for the lock while this one runs.
        if (this.count >= LargestBatch || !this.pool.AnEndWaitsBehind(this.first))
        {
            this.passTheTurn();
            this.last.Run(transaction: transaction, batch: null);

            return;
        }

        try
        {
            this.last.Run(transaction: transaction, batch: this);
        }
        catch
        {
            // The actions after the release can block this thread, thus the turn goes on before them.
            this.passTheTurn();

            throw;
        }

        // This action runs after the actions that the end put there, and it adds no closure to them.
        transaction.AfterLast(
            commit: () => this.GoOn(transaction: transaction, root: root),
            discard: this.passTheTurn);
    }

    // Runs at the commit of the last end. The work that a child transaction leaves comes to the root
    // only after this.
    private void GoOn(TransactionInternal transaction, TransactionInternal root)
    {
        if (transaction.HasWorkAfterTheCommit || root.HasWorkAfterTheCommit)
        {
            this.Stop();

            return;
        }

        TransactionInternal.PostImpl(
            action: static state => state.Self.RunTheNext(state.Root),
            state: (Self: this, Root: root));
    }

    private void RunTheNext(TransactionInternal root)
    {
        // An action that ran after GoOn at the same commit can leave work also.
        if (root.HasWorkAfterTheCommit || this.pool.TakeTheNextEnd(this.first) is not { } next)
        {
            this.Stop();

            return;
        }

        if (this.starts.Count > 0)
        {
            Action[] together = [.. this.starts];

            this.starts.Clear();

            this.pool.RunEnd(
                work: () =>
                {
                    foreach (Action start in together)
                    {
                        start();
                    }
                },
                onFailure: this.last.Report);
        }

        this.last = next.End;
#if NET
        AsyncMapContext.Enter(next.Context);
#endif

        // The start hooks of a posted action run at the first Apply in it. Thus, they run here, before
        // the end, and a hook that throws fails this end.
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
            {
                state.Self.RunTheLast(transaction: transaction, root: state.Root);

                return UnitInternal.Value;
            },
            state: (Self: this, Root: root));
    }

    private void Stop()
    {
        this.passTheTurn();

        foreach (Action start in this.starts)
        {
            TransactionInternal.AfterReleaseImpl(start);
        }

        this.starts.Clear();
    }
}
