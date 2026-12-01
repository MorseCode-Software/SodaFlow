/// <summary>
///     Runs work in a transaction, and connects to the transactions of other code.
/// </summary>
/// <remarks>
///     The process runs only one transaction at a time, on all of its threads. A thread that starts
///     a transaction waits until the transaction on a different thread ends. Thus, a transaction is
///     atomic for each other thread, and no code sees the graph in the middle of an update. This is
///     why code on more than one thread can use SodaFlow with no synchronization of its own.
///
///     The cost is that the transaction keeps the lock for all of its operation. That includes each
///     listener callback that it fires and each <c>post</c> action that it queues. While a callback
///     runs, no other thread can start a transaction. Thus, a callback must return quickly.
///     Give work that takes a long time, and work that blocks, to a different thread. A callback
///     that waits on a thread that tries to start a transaction causes a deadlock.
///
///     A nested transaction has no cost. A transaction that starts while one is open on the same
///     thread becomes part of the open transaction, and does not get the lock again. Thus, the
///     primitives that open their own transactions add no cost in <c>run</c>.
/// </remarks>
[<CompilationRepresentation(CompilationRepresentationFlags.ModuleSuffix)>]
module SodaFlow.FSharp.Transaction

open System
open System.Runtime.CompilerServices
open SodaFlow

/// <summary>
///     Gives true when a transaction is open on this thread.
/// </summary>
/// <returns><c>true</c> if there is a current transaction, and <c>false</c> otherwise.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let isActive () =
    TransactionInternal.HasCurrentTransaction()

/// <summary>
///     Runs a function in a single transaction and returns its result.
/// </summary>
/// <param name="f">The function to run.</param>
/// <returns>Whatever <paramref name="f" /> returned.</returns>
/// <remarks>
///     Rarely needed for a single operation, since each primitive opens a transaction of its own
///     where it needs one. It is for making some operations atomic together.
///
///     Build the graph in one of these, and the graph then keeps the first firing. That is most
///     important with <c>Cell.values</c>, which always fires immediately. It is also necessary for
///     <c>Stream.loop</c>, <c>Cell.loop</c> and <c>Behavior.loop</c>. The code must make and close
///     each of these in one transaction.
///
///     A throw from <paramref name="f" /> fails the transaction that this call opened. No send
///     made before the throw reaches the graph, each cell keeps its previous value, and the throw
///     continues to the caller. In an open transaction, the throw reaches the code that opened
///     it, with the same result.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let run f = TransactionInternal.RunImpl(Func<_> f)

/// <summary>
///     Registers an action to run when a transaction starts.
/// </summary>
/// <param name="a">The action to run at the start of each transaction.</param>
/// <returns>
///     A registration. Dispose it to remove the action, from the next transaction on. A second
///     disposal does nothing.
/// </returns>
/// <remarks>
///     The action can start its own transactions, and the hooks do not then run again. This exists
///     for implementing a timer system - it is how <c>SodaFlow.FSharp.Time</c> delivers alarms -
///     and is rarely what calling code needs. A <c>TimerSystem</c> removes its action when code
///     disposes it.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let onStart a : IDisposable =
    TransactionInternal.OnStartImpl(Action a)

/// <summary>
///     Runs an action after the current transaction closes, or immediately when no transaction is open.
/// </summary>
/// <param name="a">The action to run.</param>
/// <remarks>
///     The action runs with the transaction lock held, while the transaction closes. Thus, the rule
///     for a listener callback also applies: return quickly.
///     <para>
///         A transaction that fails while it propagates does not run the actions that this function
///         holds. A listener that throws is one cause of such a failure. Thus, an action here is not
///         a promise that this library keeps in each condition. An action can give a value to code
///         that waits. A TaskCompletionSource, or a callback of a different library, is such code.
///         Use <c>postWithFailureHandler</c> for that action, and release the waiting code there.
///     </para>
///     <para>
///         Each posted action runs in a transaction of its own, after the transaction that posts it
///         commits. An action that throws does not stop the posted actions after it. Each throw comes
///         out after the last posted action, in one AggregateException when there is more than one.
///     </para>
///     <para>
///         A posted action that posts again makes a chain of deferred work. That chain must have an
///         end. A chain with no end throws <c>DeferredChainLimitException</c> from the call that
///         started the first transaction.
///     </para>
///     <para>
///         A release of a post that posts again makes a chain on the thread. At 32 levels, this call
///         throws <c>DeferredChainLimitException</c> immediately, and the action does not run.
///     </para>
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let post a = TransactionInternal.PostImpl(Action a)

/// <summary>
///     Runs an action after the current transaction closes, or immediately when no transaction is
///     open. Runs <paramref name="onFailure" /> where that action does not run or does not
///     complete.
/// </summary>
/// <param name="onFailure">
///     The action to run where <paramref name="a" /> does not complete, with the exception that is
///     the cause.
/// </param>
/// <param name="a">The action to run.</param>
/// <remarks>
///     The action runs with the transaction lock held, while the transaction closes. Thus, the rule
///     for a listener callback also applies: return quickly.
///     <para>
///         Use this where <paramref name="a" /> gives a value to code that waits, such as a
///         TaskCompletionSource or a callback of a different library. A transaction that fails while
///         it propagates does not run the actions that <c>post</c> holds, and that code then waits
///         forever. <paramref name="onFailure" /> is where the caller releases it.
///     </para>
///     <para>
///         <paramref name="onFailure" /> runs one time, and only where <paramref name="a" /> does
///         not complete. Two conditions give that: the transaction fails before it runs the action,
///         and the action itself throws. The argument is the exception of the transaction in the
///         first condition, and the exception of the action in the second. An action that completes
///         runs no release.
///     </para>
///     <para>
///         A throw from <paramref name="onFailure" /> does not replace the exception that caused it.
///         In the AggregateException that the caller gets, that exception comes before the throw from
///         the release. Do not use other parts of the structure of that AggregateException.
///     </para>
///     <para>
///         <paramref name="onFailure" /> runs on the same thread after the transaction lock is free,
///         with no transaction open, before the call that opened the transaction returns. It can send
///         and post, and each send or post opens a transaction of its own. Do not use its position in
///         the sequence of the other posted actions of that transaction. A transaction on a different
///         thread can run between the release of the lock and this action. Thus, this action can see
///         the cells after that transaction, and state outside the graph can change before this action
///         runs. Use this action only to release the code that waits.
///     </para>
///     <para>
///         Each posted action runs in a transaction of its own, after the transaction that posts it
///         commits. An action that throws does not stop the posted actions after it. Each throw comes
///         out after the last posted action, in one AggregateException when there is more than one.
///     </para>
///     <para>
///         A posted action that posts again makes a chain of deferred work. That chain must have an
///         end. A chain with no end throws <c>DeferredChainLimitException</c> from the call that
///         started the first transaction.
///     </para>
///     <para>
///         A release that posts again makes a chain on the thread, because a transaction that a
///         release opens runs its own releases before it returns. At 32 levels, this call throws
///         <c>DeferredChainLimitException</c> immediately. It then does not run <paramref name="a" /> or
///         <paramref name="onFailure" />.
///     </para>
///     <para>
///         This function is what C# spells as a second overload of Post. F# has no optional
///         parameter on a let-bound function, thus the two forms are two names here.
///     </para>
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let postWithFailureHandler (onFailure: exn -> unit) a =
    TransactionInternal.PostImpl(Action a, Action<exn> onFailure)
