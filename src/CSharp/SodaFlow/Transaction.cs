using System;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     A class for managing transactions.
/// </summary>
/// <remarks>
///     <para>
///         The process runs only one transaction at a time, on all of its threads.
///         A thread that starts a transaction waits until the transaction on a
///         different thread ends. This is deliberate. It makes a transaction
///         atomic for each other thread, thus no code sees the graph in the middle
///         of an update. The sequence of the updates also stays deterministic, and
///         the number of threads that push values in makes no difference. Thus,
///         code on more than one thread can use SodaFlow with no more
///         synchronization of its own.
///     </para>
///     <para>
///         The cost of that guarantee is that the transaction keeps the lock for
///         all of its operation. That includes each listener callback that it
///         fires and each <see cref="Post(Action)" /> action that it queues, which
///         run while the transaction closes, with the lock held. While a callback
///         runs, no other thread can start a transaction. Thus, a callback must
///         return quickly. Give work that takes a long time, and work that blocks,
///         to a different thread, and do not do it inline. A callback that waits
///         on a thread that tries to start a transaction causes a deadlock.
///     </para>
///     <para>
///         A nested transaction has no cost. A transaction that starts while one
///         is open on the same thread becomes part of the open transaction, and
///         does not get the lock again. Thus, the primitives that open their own
///         transactions add no cost in <see cref="Run{T}" /> or
///         <see cref="RunVoid" />.
///     </para>
/// </remarks>
[PublicAPI]
public static class Transaction
{
    /// <summary>
    ///     Gives true when there is a current transaction.
    /// </summary>
    /// <returns>
    ///     <see langword="true" /> if there is a current transaction, and
    ///     <see langword="false" /> otherwise.
    /// </returns>
    public static bool IsActive() => TransactionInternal.HasCurrentTransaction();

    /// <summary>
    ///     Runs the given action in one transaction.
    /// </summary>
    /// <param name="action">The action to run.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="action" /> is null.
    /// </exception>
    /// <remarks>
    ///     Usually this is not necessary, because each primitive opens its own
    ///     transaction automatically.
    ///     It is useful to run more than one reactive operation atomically.
    ///     A throw from <paramref name="action" /> fails the transaction that this
    ///     call opened. No send made before the throw reaches the graph, each cell
    ///     keeps its previous value, and the throw continues to the caller. In an
    ///     open transaction, the throw reaches the code that opened it, with the
    ///     same result.
    /// </remarks>
    public static void RunVoid([InstantHandle] Action action)
    {
        ThrowHelper.ThrowIfNull(argument: action, paramName: nameof(action));

        TransactionInternal.RunVoidImpl(action);
    }

    /// <summary>
    ///     Runs the given function in one transaction.
    /// </summary>
    /// <typeparam name="T">The type of the value returned.</typeparam>
    /// <param name="f">The function to run.</param>
    /// <returns>The return value of <paramref name="f" />.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     Usually this is not necessary, because each primitive opens its own
    ///     transaction automatically.
    ///     It is useful to run more than one reactive operation atomically.
    ///     A throw from <paramref name="f" /> fails the transaction that this call
    ///     opened. No send made before the throw reaches the graph, each cell keeps
    ///     its previous value, and the throw continues to the caller. In an open
    ///     transaction, the throw reaches the code that opened it, with the same
    ///     result.
    /// </remarks>
    public static T Run<T>([InstantHandle] Func<T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return TransactionInternal.RunImpl(f);
    }

    /// <summary>
    ///     Adds an action that runs at the start of each transaction.
    /// </summary>
    /// <param name="action">The action to run at the start of each transaction.</param>
    /// <returns>
    ///     A registration. Dispose it to remove the action, from the next transaction
    ///     on. A second disposal does nothing.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="action" /> is null.
    /// </exception>
    /// <remarks>
    ///     The action can start transactions itself, and the hooks do not then run
    ///     again. The primary use of this is for the implementation of a time/alarm
    ///     system. <see cref="SodaFlow.Time.TimerSystem{T}" /> removes its action when
    ///     code disposes it.
    /// </remarks>
    public static IDisposable OnStart(Action action)
    {
        ThrowHelper.ThrowIfNull(argument: action, paramName: nameof(action));

        return TransactionInternal.OnStartImpl(action);
    }

    /// <summary>
    ///     Runs an action after the current transaction closes or immediately if there
    ///     is no current transaction.
    /// </summary>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="action" /> is null.
    /// </exception>
    /// <remarks>
    ///     A transaction that fails while it propagates does not run the actions that
    ///     this method holds. A listener that throws is one cause of such a failure.
    ///     Thus, an action here is not a promise that this library keeps in each
    ///     condition. An action can give a value to code that waits. A
    ///     TaskCompletionSource, or a callback of a different library, is such code.
    ///     Use <see cref="Post(Action,Action{Exception})" /> for that action, and
    ///     release the waiting code there.
    ///     <para>
    ///         Each posted action runs in a transaction of its own, after the
    ///         transaction that posts it commits. An action that throws does not stop
    ///         the posted actions after it. Each throw comes out after the last posted
    ///         action, in one AggregateException when there is more than one.
    ///     </para>
    ///     <para>
    ///         A posted action that posts again makes a chain of deferred work. That
    ///         chain must have an end. A chain with no end throws
    ///         <see cref="DeferredChainLimitException" /> from the call that started
    ///         the first transaction.
    ///     </para>
    ///     <para>
    ///         A release of a post that posts again makes a chain on the thread. At
    ///         32 levels, this call throws <see cref="DeferredChainLimitException" />
    ///         immediately, and the action does not run.
    ///     </para>
    /// </remarks>
    /// <param name="action">
    ///     The action to run after the current transaction closes or immediately if
    ///     there is no current transaction.
    /// </param>
    public static void Post(Action action)
    {
        ThrowHelper.ThrowIfNull(argument: action, paramName: nameof(action));

        TransactionInternal.PostImpl(action);
    }

    /// <summary>
    ///     Runs an action after the current transaction closes, or immediately if
    ///     there is no current transaction. Runs <paramref name="onFailure" /> where
    ///     that action does not run or does not complete.
    /// </summary>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="action" /> or <paramref name="onFailure" /> is null.
    /// </exception>
    /// <remarks>
    ///     Use this where <paramref name="action" /> gives a value to code that waits,
    ///     such as a TaskCompletionSource or a callback of a different library. A
    ///     transaction that fails while it propagates does not run the actions that
    ///     Post holds, and that code then waits forever. <paramref name="onFailure" />
    ///     is where the caller releases it.
    ///     <para>
    ///         <paramref name="onFailure" /> runs one time, and only where
    ///         <paramref name="action" /> does not complete. Two conditions give that:
    ///         the transaction fails before it runs the action, and the action itself
    ///         throws. The argument is the exception of the transaction in the first
    ///         condition, and the exception of the action in the second. An action
    ///         that completes runs no release.
    ///     </para>
    ///     <para>
    ///         A throw from <paramref name="onFailure" /> does not replace the
    ///         exception that caused it. In the AggregateException that the caller
    ///         gets, that exception comes before the throw from the release. Do not
    ///         use other parts of the structure of that AggregateException.
    ///     </para>
    ///     <para>
    ///         <paramref name="onFailure" /> runs on the same thread after the
    ///         transaction lock is free, with no transaction open, before the call
    ///         that opened the transaction returns. It can send and post, and each
    ///         send or post opens a transaction of its own. Do not use its position
    ///         in the sequence of the other posted actions of that transaction. A
    ///         transaction on a different thread can run between the release of the
    ///         lock and this action. Thus, this action can see the cells after that
    ///         transaction, and state outside the graph can change before this action
    ///         runs. Use this action only to release the code that waits.
    ///     </para>
    ///     <para>
    ///         Each posted action runs in a transaction of its own, after the
    ///         transaction that posts it commits. An action that throws does not stop
    ///         the posted actions after it. Each throw comes out after the last posted
    ///         action, in one AggregateException when there is more than one.
    ///     </para>
    ///     <para>
    ///         A posted action that posts again makes a chain of deferred work. That
    ///         chain must have an end. A chain with no end throws
    ///         <see cref="DeferredChainLimitException" /> from the call that started
    ///         the first transaction.
    ///     </para>
    ///     <para>
    ///         A release that posts again makes a chain on the thread, because a
    ///         transaction that a release opens runs its own releases before it
    ///         returns. At 32 levels, this call throws
    ///         <see cref="DeferredChainLimitException" /> immediately. It then does
    ///         not run <paramref name="action" /> or <paramref name="onFailure" />.
    ///     </para>
    /// </remarks>
    /// <param name="action">
    ///     The action to run after the current transaction closes or immediately if
    ///     there is no current transaction.
    /// </param>
    /// <param name="onFailure">
    ///     The action to run where <paramref name="action" /> does not complete, with
    ///     the exception that is the cause.
    /// </param>
    public static void Post(Action action, Action<Exception> onFailure)
    {
        ThrowHelper.ThrowIfNull(argument: action, paramName: nameof(action));
        ThrowHelper.ThrowIfNull(argument: onFailure, paramName: nameof(onFailure));

        TransactionInternal.PostImpl(action: action, onFailure: onFailure);
    }
}
