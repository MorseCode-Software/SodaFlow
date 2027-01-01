using System;
using System.Threading;

namespace SodaFlow.Async;

/// <summary>
///     Runs the code of a user in the execution context of the send that asked for
///     it.
/// </summary>
/// <remarks>
///     The execution context holds the ambient data of a caller: each
///     <see cref="AsyncLocal{T}" />, the current activity of a trace, the scopes of a
///     logger, and the culture. An operation that waited in a queue starts at the
///     end of a different item. Without this class, its ambient data is that of the
///     item that ended.
/// </remarks>
internal static class AsyncMapContext
{
    /// <summary>
    ///     Runs <paramref name="code" /> in <paramref name="context" />, and then puts
    ///     the context of this thread back.
    /// </summary>
    /// <remarks>
    ///     The <see cref="SynchronizationContext" /> of the thread does not change.
    ///     The code runs on this thread, thus the context of a different thread, such
    ///     as a UI thread, is not correct for it.
    /// </remarks>
    /// <typeparam name="TState">The type of the state of the code.</typeparam>
    /// <param name="context">
    ///     The context, or null to run the code in the current one. Capture gives null
    ///     where the caller suppressed the flow of its context.
    /// </param>
    /// <param name="code">The code to run.</param>
    /// <param name="state">The state that <paramref name="code" /> gets.</param>
    internal static void Run<TState>(ExecutionContext? context, Action<TState> code, TState state)
    {
        if (context is null)
        {
            code(state);

            return;
        }

#if NET
        ExecutionContext? current = ExecutionContext.Capture();

        // The usual condition: the item starts on the thread of its send, in the same context.
        if (ReferenceEquals(objA: context, objB: current))
        {
            code(state);

            return;
        }

        // Restore allocates nothing, and ExecutionContext.Run needs a delegate with the state. Where
        // the flow is suppressed here, there is no context to put back, and Run does that work.
        if (current != null)
        {
            ExecutionContext.Restore(context);

            try
            {
                code(state);
            }
            finally
            {
                ExecutionContext.Restore(current);
            }

            return;
        }
#endif

        RunWithACallback(context: context, code: code, state: state);
    }

#if NET
    /// <summary>
    ///     Puts this thread in <paramref name="context" />, and leaves it there.
    /// </summary>
    /// <remarks>
    ///     This is for a thread of the pool, in the middle of a transaction. The pool
    ///     gives its thread a new context for the next work item. .NET Framework and
    ///     .NET Standard have no such method, and there a context holds only for one
    ///     call.
    /// </remarks>
    /// <param name="context">The context.</param>
    internal static void Enter(ExecutionContext context) => ExecutionContext.Restore(context);
#endif

    // A method of its own, thus only this path makes the closure.
    //
    // On .NET Framework, a captured context also holds the SynchronizationContext of its thread, and
    // Run sets it. Thus, the callback puts the one of this thread back.
    private static void RunWithACallback<TState>(ExecutionContext context, Action<TState> code, TState state)
    {
        SynchronizationContext? synchronization = SynchronizationContext.Current;

        ExecutionContext.Run(
            executionContext: context,
            callback: _ =>
            {
                if (!ReferenceEquals(objA: SynchronizationContext.Current, objB: synchronization))
                {
                    SynchronizationContext.SetSynchronizationContext(synchronization);
                }

                code(state);
            },
            state: null);
    }
}
