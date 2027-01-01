/// <summary>
///     Creating streams and combining them.
/// </summary>
/// <remarks>
///     A stream is a sequence of discrete firings, each one belonging to the transaction it happened
///     in. A stream fires one time or no times in each transaction. Where two firings occur in the
///     same transaction, the combinator that causes this gives the rule for the two firings.
///
///     Build the graph in <c>Transaction.run</c> so the graph keeps the first firing. Everything
///     here takes the stream last so it composes with <c>|&gt;</c>.
/// </remarks>
module SodaFlow.FSharp.Stream

open System
open System.Threading
open System.Threading.Tasks
open System.Collections.Generic
open System.Runtime.CompilerServices
open SodaFlow

/// <summary>
///     Creates a stream which never fires.
/// </summary>
/// <typeparam name="'a">The type that the stream fires, if it fires.</typeparam>
/// <returns>A stream that never fires.</returns>
/// <remarks>
///     The identity for <c>orElse</c>, and what to return from a branch which has nothing to fire.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let never<'a> () = StreamInternal.NeverImpl<'a>()

/// <summary>
///     Creates a stream which fires one time, in the transaction of this call, and never again.
/// </summary>
/// <param name="value">The value to fire.</param>
/// <returns>A stream that fires <paramref name="value" /> in the transaction of this call.</returns>
/// <exception cref="T:System.InvalidOperationException">
///     No transaction is open. The firing then has no transaction to occur in.
/// </exception>
/// <remarks>
///     Use it for a first event, such as the command that loads the data of a view model. Call it in
///     <c>Transaction.run</c>, and connect the result to the graph or listen to it in that
///     transaction.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let now value = StreamInternal.NowImpl value

/// <summary>
///     Builds a stream which refers to itself, closing the loop in one transaction.
/// </summary>
/// <param name="f">
///     Given the forward reference, returns a struct tuple of the stream it stands for and
///     anything else the caller wants back out.
/// </param>
/// <returns>
///     A struct tuple of the stream that closed the forward reference, and whatever
///     <paramref name="f" /> returned alongside it.
/// </returns>
/// <remarks>
///     A stream that refers to itself needs a forward reference. The code makes the reference
///     before the stream that it refers to. The reference and its resolution must occur in one
///     transaction, which this opens when no transaction is open.
///
///     Use <c>loopWithNoCaptures</c> where the caller needs only the stream.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let loop f =
    TransactionInternal.Apply(fun transaction _ ->
        let l = LoopedStream()
        let struct (s, r) = f l
        l.Loop(transaction, s)
        struct (s, r))

/// <summary>
///     Builds a self-referential stream where the caller needs only the stream.
/// </summary>
/// <param name="f">Given the forward reference, returns the stream it stands for.</param>
/// <returns>The stream that closed the forward reference.</returns>
/// <remarks>
///     <c>loop</c> where the caller needs more than the stream from the loop.
/// </remarks>
let loopWithNoCaptures f =
    let struct (l, _) = loop (fun s -> struct (f s, ()))
    l

/// <summary>
///     Listens for firings while the caller keeps the handle.
/// </summary>
/// <param name="handler">Run with each fired value.</param>
/// <param name="stream">The stream to listen to.</param>
/// <returns>A listener. <c>Listener.unlisten</c> stops it, and a disposal also stops it.</returns>
/// <remarks>
///     The handle from this call keeps the stream and the graph behind it in memory, and only the caller
///     keeps the handle. Keep the handle in a field of the object that listens, and the two go out of memory
///     together. A call that discards the handle compiles, and the handler then stops with no message when a
///     GC collects the handle.
///
///     The handler runs with the transaction lock held, thus it must return quickly. Give work
///     that takes a long time, and work that blocks, to a different thread.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let listen handler (stream: Stream<_>) : IListener =
    stream.ListenImpl(Action<_> handler) :> IListener

/// <summary>
///     Listens for firings, and gives each value to the handler through the post function. The handler
///     runs out of the transaction lock.
/// </summary>
/// <param name="post">
///     Puts an action in a queue that runs it after this call, such as the <c>Post</c> of a dispatcher or of an
///     <c>IBindingScheduler</c>. It MUST NOT run the action and MUST NOT wait for it, because SodaFlow
///     calls it in the transaction.
/// </param>
/// <param name="handler">Run with each value.</param>
/// <param name="stream">The stream to listen to.</param>
/// <returns>A listener. <c>Listener.unlisten</c> stops it, and a disposal also stops it.</returns>
/// <remarks>
///     Use this function for a handler that waits for a different thread, such as a handler that must
///     run on the UI thread. A handler of <c>listen</c> runs in the transaction, with the lock held. A
///     wait there causes a deadlock with each transaction that the other thread opens.
///
///     SodaFlow calls <c>post</c> in the transaction. Thus, the queue gets the values in the sequence
///     of the transactions, also from different threads. SodaFlow calls <c>post</c> only when the
///     transaction commits. Where the queue runs the action with no transaction open, the handler
///     can send to a sink. After a disposal returns on the thread that runs the queue, the handler
///     does not run again.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let listenOn (post: Action -> unit) handler (stream: Stream<_>) : IListener =
    PostedListener.ListenOnImpl(stream, Action<Action> post, Action<_> handler)

/// <summary>
///     Listens for the next firing only, then stops.
/// </summary>
/// <param name="handler">Run with the first fired value.</param>
/// <param name="stream">The stream to listen to.</param>
/// <returns>
///     A listener. <c>Listener.unlisten</c> stops it before that first firing, and a disposal also stops it.
/// </returns>
/// <remarks>
///     The handle from this call is the only thing that keeps the handler alive, thus hold it until
///     that first firing arrives. A call that discards the handle compiles, and the handler then runs
///     or does not run according to when a GC collects it. Use <c>listenOnceAsync</c> where the
///     caller cannot keep the handle.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let listenOnce handler (stream: Stream<_>) =
    stream.ListenOnceImpl(Action<_> handler)

// Async.AwaitTask sends a canceled task to the exception continuation, thus the async faults. This
// sends it to the cancellation continuation, thus the async cancels. Only listenOnceAsync completes
// the task. It gives a value, a cancellation, or the exception of a transaction that failed. The
// async raises that exception, and not the AggregateException in which the task holds it.
let private awaitValueOrCancellation (token: CancellationToken) (task: Task<_>) =
    Async.FromContinuations(fun (cont, econt, ccont) ->
        task.ContinueWith(
            (fun (t: Task<_>) ->
                if t.IsCanceled then
                    ccont (OperationCanceledException token)
                elif t.IsFaulted then
                    match t.Exception with
                    | null -> econt (InvalidOperationException "The task faulted with no exception.")
                    | failure ->
                        match failure.InnerException with
                        | null -> econt failure
                        | cause -> econt cause
                else
                    cont t.Result),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        )
        |> ignore)

/// <summary>
///     Waits asynchronously for the next firing.
/// </summary>
/// <param name="stream">The stream to wait on.</param>
/// <returns>An async which produces the next value the stream fires.</returns>
/// <remarks>
///     The listener attaches immediately, before the async runs, so a firing between this call
///     and the await is not missed.
///
///     Until the async runs, only the async holds the listener. When the async runs, the stream
///     holds the listener until the first firing or a cancellation. Thus, an async that does not
///     run keeps no listener on the stream after the garbage collector removes the async. A
///     cancellation before the async starts is an example.
///
///     A cancellation of the async stops the listener and cancels the result. A thread that is not
///     the thread that fired the value gives the value. Thus, an await of this does not run a
///     continuation with the transaction lock.
///
///     The value arrives when the transaction of the firing commits. Thus, the value is always from
///     a transaction that committed.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let listenOnceAsync (stream: Stream<_>) =
    let tcs = TaskCompletionSource<_> TaskCreationOptions.RunContinuationsAsynchronously

    // The listener gives the outcome of the transaction of the firing: the value after a commit,
    // and the exception of a transaction that fails. See OnceWithOutcomeAction.
    //
    // An async that never runs never awaits the task. A faulted task that no code observes raises
    // UnobservedTaskException at its finalization. Thus, the read of Exception marks it as
    // observed. An await of the task still raises the exception.
    let listener =
        stream.ListenOnceWithOutcomeRootableImpl(
            Action<_>(fun a -> tcs.TrySetResult(a) |> ignore),
            Action<exn>(fun e ->
                if tcs.TrySetException(e) then
                    tcs.Task.Exception |> ignore)
        )

    async {
        let! ct = Async.CancellationToken

        // A token that no caller can cancel holds nothing, and then nothing else holds the listener
        // while the async waits. Thus, the stream must hold it from now on, or the garbage
        // collector can remove the wait.
        listener.Root()

        // The registration holds the listener, and the listener holds the stream. Thus, remove the
        // registration when the async completes. Otherwise, a token that lives longer than the
        // stream keeps the stream alive.
        use _ =
            ct.Register(fun () ->
                Listener.unlisten listener
                tcs.TrySetCanceled() |> ignore)

        return! awaitValueOrCancellation ct tcs.Task
    }

/// <summary>
///     Transforms each fired value with a function.
/// </summary>
/// <param name="f">Transforms the fired value.</param>
/// <param name="stream">The stream to transform.</param>
/// <returns>A stream firing <paramref name="f" /> applied to each value the input fires.</returns>
/// <remarks>
///     <paramref name="f" /> can make FRP logic, and it can sample a behavior and a cell. In each
///     other operation it must be pure.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let map f (stream: Stream<_>) = stream.MapImpl(Func<_, _> f)

/// <summary>
///     Replaces each fired value with a constant.
/// </summary>
/// <param name="value">The replacement value to fire.</param>
/// <param name="stream">The stream to transform.</param>
/// <returns>A stream that fires <paramref name="value" /> at each firing of the input.</returns>
/// <remarks>
///     For when only the fact that something happened matters, not what it carried.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mapTo value (stream: Stream<_>) = stream.MapToImpl value

/// <summary>
///     Holds the most recently fired value in a cell.
/// </summary>
/// <param name="initialValue">The value the cell holds until the stream first fires.</param>
/// <param name="stream">The stream to hold.</param>
/// <returns>A cell holding the last value fired, or <paramref name="initialValue" /> before any.</returns>
/// <remarks>
///     A sample after the transaction of the firing gives the new value of the cell, and a sample
///     in that transaction does not. That interval is what makes a loop through a cell correct,
///     and not circular.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let hold initialValue (stream: Stream<_>) = stream.HoldImpl initialValue

/// <summary>
///     Holds the most recently fired value in a cell, with an initial value computed on first use.
/// </summary>
/// <param name="initialValue">The lazy sample the cell holds until the stream first fires.</param>
/// <param name="stream">The stream to hold.</param>
/// <returns>A cell holding the last value fired, or <paramref name="initialValue" /> before any.</returns>
/// <remarks>
///     This is the version that closes a loop. In <c>Cell.loop</c> the initial value comes from the
///     same cell, thus no code can force it now. <c>Cell.sampleLazy</c> gives what this takes, and so
///     does <c>LazySample.defer</c>. Apart from the loop, this works as <c>hold</c> does. A hold that
///     starts from <c>Cell.sampleLazy</c> of a cell starts from the value that a hold from
///     <c>Cell.sample</c> of that cell starts from.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let holdLazy (initialValue: LazySample<_>) (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(initialValue, nameof initialValue)
    stream.HoldLazyImpl initialValue

/// <summary>
///     Samples a behavior when the stream fires, and fires the combination.
/// </summary>
/// <param name="behavior">The behavior to sample.</param>
/// <param name="f">Combines the fired value with the sampled value.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the sampled
///     value.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotB (behavior: Behavior<_>) f (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(behavior, nameof behavior)
    stream.SnapshotImpl(behavior, (Func<_, _, _> f))

/// <summary>
///     Samples a cell when the stream fires, and fires the combination.
/// </summary>
/// <param name="cell">The cell to sample.</param>
/// <param name="f">Combines the fired value with the sampled value.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the sampled
///     value.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshot (cell: Cell<_>) f (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(cell, nameof cell)
    stream.SnapshotImpl(cell, (Func<_, _, _> f))

/// <summary>
///     Samples a behavior when the stream fires, and fires the behavior's value, discarding the
///     stream's own.
/// </summary>
/// <param name="behavior">The behavior to sample.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>A stream firing the behavior's value at each firing of the input.</returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotAndTakeB (behavior: Behavior<_>) (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(behavior, nameof behavior)
    stream.SnapshotImpl behavior

/// <summary>
///     Samples a cell when the stream fires, and fires the cell's value, discarding the stream's own.
/// </summary>
/// <param name="cell">The cell to sample.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>A stream firing the cell's value at each firing of the input.</returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotAndTake (cell: Cell<_>) (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(cell, nameof cell)
    stream.SnapshotImpl cell

/// <summary>
///     Samples the latest value of a behavior when the stream fires, and fires the combination.
/// </summary>
/// <param name="behavior">The behavior to sample.</param>
/// <param name="f">Combines the fired value with the sampled value.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the sampled
///     value.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the behavior
///     alone does not. Each sampled value is the value at the end of the transaction of that
///     firing. Thus, a behavior that the same transaction updates gives its new value, where
///     <c>snapshotB</c> gives its previous value.
///     Unlike <c>snapshotB</c>, this cannot close a loop. Do not give a behavior that the result updates in
///     the same transaction.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatestB (behavior: Behavior<_>) f (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(behavior, nameof behavior)
    stream.SnapshotLatestImpl(behavior, (Func<_, _, _> f))

/// <summary>
///     Samples two behaviors when the stream fires, and fires the combination.
/// </summary>
/// <param name="behavior1">The first behavior to sample.</param>
/// <param name="behavior2">The second behavior to sample.</param>
/// <param name="f">Combines the fired value with the two sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the two sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshot2B (behavior1: Behavior<_>) (behavior2: Behavior<_>) f (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(behavior1, nameof behavior1)
    ThrowHelper.ThrowIfNull(behavior2, nameof behavior2)
    stream.SnapshotImpl(behavior1, behavior2, (Func<_, _, _, _> f))

/// <summary>
///     Samples two cells when the stream fires, and fires the combination.
/// </summary>
/// <param name="cell1">The first cell to sample.</param>
/// <param name="cell2">The second cell to sample.</param>
/// <param name="f">Combines the fired value with the two sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the two sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshot2 (cell1: Cell<_>) (cell2: Cell<_>) f (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(cell1, nameof cell1)
    ThrowHelper.ThrowIfNull(cell2, nameof cell2)
    stream.SnapshotImpl(cell1, cell2, (Func<_, _, _, _> f))

/// <summary>
///     Samples three behaviors when the stream fires, and fires the combination.
/// </summary>
/// <param name="behavior1">The first behavior to sample.</param>
/// <param name="behavior2">The second behavior to sample.</param>
/// <param name="behavior3">The third behavior to sample.</param>
/// <param name="f">Combines the fired value with the three sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the three sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshot3B (behavior1: Behavior<_>) (behavior2: Behavior<_>) (behavior3: Behavior<_>) f (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(behavior1, nameof behavior1)
    ThrowHelper.ThrowIfNull(behavior2, nameof behavior2)
    ThrowHelper.ThrowIfNull(behavior3, nameof behavior3)
    stream.SnapshotImpl(behavior1, behavior2, behavior3, (Func<_, _, _, _, _> f))

/// <summary>
///     Samples three cells when the stream fires, and fires the combination.
/// </summary>
/// <param name="cell1">The first cell to sample.</param>
/// <param name="cell2">The second cell to sample.</param>
/// <param name="cell3">The third cell to sample.</param>
/// <param name="f">Combines the fired value with the three sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the three sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshot3 (cell1: Cell<_>) (cell2: Cell<_>) (cell3: Cell<_>) f (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(cell1, nameof cell1)
    ThrowHelper.ThrowIfNull(cell2, nameof cell2)
    ThrowHelper.ThrowIfNull(cell3, nameof cell3)
    stream.SnapshotImpl(cell1, cell2, cell3, (Func<_, _, _, _, _> f))

/// <summary>
///     Samples four behaviors when the stream fires, and fires the combination.
/// </summary>
/// <param name="behavior1">The first behavior to sample.</param>
/// <param name="behavior2">The second behavior to sample.</param>
/// <param name="behavior3">The third behavior to sample.</param>
/// <param name="behavior4">The fourth behavior to sample.</param>
/// <param name="f">Combines the fired value with the four sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the four sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshot4B
    (behavior1: Behavior<_>)
    (behavior2: Behavior<_>)
    (behavior3: Behavior<_>)
    (behavior4: Behavior<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(behavior1, nameof behavior1)
    ThrowHelper.ThrowIfNull(behavior2, nameof behavior2)
    ThrowHelper.ThrowIfNull(behavior3, nameof behavior3)
    ThrowHelper.ThrowIfNull(behavior4, nameof behavior4)
    stream.SnapshotImpl(behavior1, behavior2, behavior3, behavior4, (Func<_, _, _, _, _, _> f))

/// <summary>
///     Samples four cells when the stream fires, and fires the combination.
/// </summary>
/// <param name="cell1">The first cell to sample.</param>
/// <param name="cell2">The second cell to sample.</param>
/// <param name="cell3">The third cell to sample.</param>
/// <param name="cell4">The fourth cell to sample.</param>
/// <param name="f">Combines the fired value with the four sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the four sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshot4 (cell1: Cell<_>) (cell2: Cell<_>) (cell3: Cell<_>) (cell4: Cell<_>) f (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(cell1, nameof cell1)
    ThrowHelper.ThrowIfNull(cell2, nameof cell2)
    ThrowHelper.ThrowIfNull(cell3, nameof cell3)
    ThrowHelper.ThrowIfNull(cell4, nameof cell4)
    stream.SnapshotImpl(cell1, cell2, cell3, cell4, (Func<_, _, _, _, _, _> f))

/// <summary>
///     Samples five behaviors when the stream fires, and fires the combination.
/// </summary>
/// <param name="behavior1">The first behavior to sample.</param>
/// <param name="behavior2">The second behavior to sample.</param>
/// <param name="behavior3">The third behavior to sample.</param>
/// <param name="behavior4">The fourth behavior to sample.</param>
/// <param name="behavior5">The fifth behavior to sample.</param>
/// <param name="f">Combines the fired value with the five sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the five sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshot5B
    (behavior1: Behavior<_>)
    (behavior2: Behavior<_>)
    (behavior3: Behavior<_>)
    (behavior4: Behavior<_>)
    (behavior5: Behavior<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(behavior1, nameof behavior1)
    ThrowHelper.ThrowIfNull(behavior2, nameof behavior2)
    ThrowHelper.ThrowIfNull(behavior3, nameof behavior3)
    ThrowHelper.ThrowIfNull(behavior4, nameof behavior4)
    ThrowHelper.ThrowIfNull(behavior5, nameof behavior5)
    stream.SnapshotImpl(behavior1, behavior2, behavior3, behavior4, behavior5, (Func<_, _, _, _, _, _, _> f))

/// <summary>
///     Samples five cells when the stream fires, and fires the combination.
/// </summary>
/// <param name="cell1">The first cell to sample.</param>
/// <param name="cell2">The second cell to sample.</param>
/// <param name="cell3">The third cell to sample.</param>
/// <param name="cell4">The fourth cell to sample.</param>
/// <param name="cell5">The fifth cell to sample.</param>
/// <param name="f">Combines the fired value with the five sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the five sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshot5
    (cell1: Cell<_>)
    (cell2: Cell<_>)
    (cell3: Cell<_>)
    (cell4: Cell<_>)
    (cell5: Cell<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(cell1, nameof cell1)
    ThrowHelper.ThrowIfNull(cell2, nameof cell2)
    ThrowHelper.ThrowIfNull(cell3, nameof cell3)
    ThrowHelper.ThrowIfNull(cell4, nameof cell4)
    ThrowHelper.ThrowIfNull(cell5, nameof cell5)
    stream.SnapshotImpl(cell1, cell2, cell3, cell4, cell5, (Func<_, _, _, _, _, _, _> f))

/// <summary>
///     Samples six behaviors when the stream fires, and fires the combination.
/// </summary>
/// <param name="behavior1">The first behavior to sample.</param>
/// <param name="behavior2">The second behavior to sample.</param>
/// <param name="behavior3">The third behavior to sample.</param>
/// <param name="behavior4">The fourth behavior to sample.</param>
/// <param name="behavior5">The fifth behavior to sample.</param>
/// <param name="behavior6">The sixth behavior to sample.</param>
/// <param name="f">Combines the fired value with the six sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the six sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshot6B
    (behavior1: Behavior<_>)
    (behavior2: Behavior<_>)
    (behavior3: Behavior<_>)
    (behavior4: Behavior<_>)
    (behavior5: Behavior<_>)
    (behavior6: Behavior<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(behavior1, nameof behavior1)
    ThrowHelper.ThrowIfNull(behavior2, nameof behavior2)
    ThrowHelper.ThrowIfNull(behavior3, nameof behavior3)
    ThrowHelper.ThrowIfNull(behavior4, nameof behavior4)
    ThrowHelper.ThrowIfNull(behavior5, nameof behavior5)
    ThrowHelper.ThrowIfNull(behavior6, nameof behavior6)

    stream.SnapshotImpl(
        behavior1,
        behavior2,
        behavior3,
        behavior4,
        behavior5,
        behavior6,
        Func<_, _, _, _, _, _, _, _> f
    )

/// <summary>
///     Samples six cells when the stream fires, and fires the combination.
/// </summary>
/// <param name="cell1">The first cell to sample.</param>
/// <param name="cell2">The second cell to sample.</param>
/// <param name="cell3">The third cell to sample.</param>
/// <param name="cell4">The fourth cell to sample.</param>
/// <param name="cell5">The fifth cell to sample.</param>
/// <param name="cell6">The sixth cell to sample.</param>
/// <param name="f">Combines the fired value with the six sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the six sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshot6
    (cell1: Cell<_>)
    (cell2: Cell<_>)
    (cell3: Cell<_>)
    (cell4: Cell<_>)
    (cell5: Cell<_>)
    (cell6: Cell<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(cell1, nameof cell1)
    ThrowHelper.ThrowIfNull(cell2, nameof cell2)
    ThrowHelper.ThrowIfNull(cell3, nameof cell3)
    ThrowHelper.ThrowIfNull(cell4, nameof cell4)
    ThrowHelper.ThrowIfNull(cell5, nameof cell5)
    ThrowHelper.ThrowIfNull(cell6, nameof cell6)
    stream.SnapshotImpl(cell1, cell2, cell3, cell4, cell5, cell6, (Func<_, _, _, _, _, _, _, _> f))

/// <summary>
///     Samples seven behaviors when the stream fires, and fires the combination.
/// </summary>
/// <param name="behavior1">The first behavior to sample.</param>
/// <param name="behavior2">The second behavior to sample.</param>
/// <param name="behavior3">The third behavior to sample.</param>
/// <param name="behavior4">The fourth behavior to sample.</param>
/// <param name="behavior5">The fifth behavior to sample.</param>
/// <param name="behavior6">The sixth behavior to sample.</param>
/// <param name="behavior7">The seventh behavior to sample.</param>
/// <param name="f">Combines the fired value with the seven sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the seven sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshot7B
    (behavior1: Behavior<_>)
    (behavior2: Behavior<_>)
    (behavior3: Behavior<_>)
    (behavior4: Behavior<_>)
    (behavior5: Behavior<_>)
    (behavior6: Behavior<_>)
    (behavior7: Behavior<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(behavior1, nameof behavior1)
    ThrowHelper.ThrowIfNull(behavior2, nameof behavior2)
    ThrowHelper.ThrowIfNull(behavior3, nameof behavior3)
    ThrowHelper.ThrowIfNull(behavior4, nameof behavior4)
    ThrowHelper.ThrowIfNull(behavior5, nameof behavior5)
    ThrowHelper.ThrowIfNull(behavior6, nameof behavior6)
    ThrowHelper.ThrowIfNull(behavior7, nameof behavior7)

    stream.SnapshotImpl(
        behavior1,
        behavior2,
        behavior3,
        behavior4,
        behavior5,
        behavior6,
        behavior7,
        Func<_, _, _, _, _, _, _, _, _> f
    )

/// <summary>
///     Samples seven cells when the stream fires, and fires the combination.
/// </summary>
/// <param name="cell1">The first cell to sample.</param>
/// <param name="cell2">The second cell to sample.</param>
/// <param name="cell3">The third cell to sample.</param>
/// <param name="cell4">The fourth cell to sample.</param>
/// <param name="cell5">The fifth cell to sample.</param>
/// <param name="cell6">The sixth cell to sample.</param>
/// <param name="cell7">The seventh cell to sample.</param>
/// <param name="f">Combines the fired value with the seven sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the seven sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshot7
    (cell1: Cell<_>)
    (cell2: Cell<_>)
    (cell3: Cell<_>)
    (cell4: Cell<_>)
    (cell5: Cell<_>)
    (cell6: Cell<_>)
    (cell7: Cell<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(cell1, nameof cell1)
    ThrowHelper.ThrowIfNull(cell2, nameof cell2)
    ThrowHelper.ThrowIfNull(cell3, nameof cell3)
    ThrowHelper.ThrowIfNull(cell4, nameof cell4)
    ThrowHelper.ThrowIfNull(cell5, nameof cell5)
    ThrowHelper.ThrowIfNull(cell6, nameof cell6)
    ThrowHelper.ThrowIfNull(cell7, nameof cell7)
    stream.SnapshotImpl(cell1, cell2, cell3, cell4, cell5, cell6, cell7, (Func<_, _, _, _, _, _, _, _, _> f))

/// <summary>
///     Samples eight behaviors when the stream fires, and fires the combination.
/// </summary>
/// <param name="behavior1">The first behavior to sample.</param>
/// <param name="behavior2">The second behavior to sample.</param>
/// <param name="behavior3">The third behavior to sample.</param>
/// <param name="behavior4">The fourth behavior to sample.</param>
/// <param name="behavior5">The fifth behavior to sample.</param>
/// <param name="behavior6">The sixth behavior to sample.</param>
/// <param name="behavior7">The seventh behavior to sample.</param>
/// <param name="behavior8">The eighth behavior to sample.</param>
/// <param name="f">Combines the fired value with the eight sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the eight sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshot8B
    (behavior1: Behavior<_>)
    (behavior2: Behavior<_>)
    (behavior3: Behavior<_>)
    (behavior4: Behavior<_>)
    (behavior5: Behavior<_>)
    (behavior6: Behavior<_>)
    (behavior7: Behavior<_>)
    (behavior8: Behavior<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(behavior1, nameof behavior1)
    ThrowHelper.ThrowIfNull(behavior2, nameof behavior2)
    ThrowHelper.ThrowIfNull(behavior3, nameof behavior3)
    ThrowHelper.ThrowIfNull(behavior4, nameof behavior4)
    ThrowHelper.ThrowIfNull(behavior5, nameof behavior5)
    ThrowHelper.ThrowIfNull(behavior6, nameof behavior6)
    ThrowHelper.ThrowIfNull(behavior7, nameof behavior7)
    ThrowHelper.ThrowIfNull(behavior8, nameof behavior8)

    stream.SnapshotImpl(
        behavior1,
        behavior2,
        behavior3,
        behavior4,
        behavior5,
        behavior6,
        behavior7,
        behavior8,
        Func<_, _, _, _, _, _, _, _, _, _> f
    )

/// <summary>
///     Samples eight cells when the stream fires, and fires the combination.
/// </summary>
/// <param name="cell1">The first cell to sample.</param>
/// <param name="cell2">The second cell to sample.</param>
/// <param name="cell3">The third cell to sample.</param>
/// <param name="cell4">The fourth cell to sample.</param>
/// <param name="cell5">The fifth cell to sample.</param>
/// <param name="cell6">The sixth cell to sample.</param>
/// <param name="cell7">The seventh cell to sample.</param>
/// <param name="cell8">The eighth cell to sample.</param>
/// <param name="f">Combines the fired value with the eight sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the eight sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing, and each sampled value is
///     the value at the start of the transaction of that firing. Thus, a cell that the same
///     transaction updates gives its previous value. The result does not change when the graph
///     operates in a different sequence.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshot8
    (cell1: Cell<_>)
    (cell2: Cell<_>)
    (cell3: Cell<_>)
    (cell4: Cell<_>)
    (cell5: Cell<_>)
    (cell6: Cell<_>)
    (cell7: Cell<_>)
    (cell8: Cell<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(cell1, nameof cell1)
    ThrowHelper.ThrowIfNull(cell2, nameof cell2)
    ThrowHelper.ThrowIfNull(cell3, nameof cell3)
    ThrowHelper.ThrowIfNull(cell4, nameof cell4)
    ThrowHelper.ThrowIfNull(cell5, nameof cell5)
    ThrowHelper.ThrowIfNull(cell6, nameof cell6)
    ThrowHelper.ThrowIfNull(cell7, nameof cell7)
    ThrowHelper.ThrowIfNull(cell8, nameof cell8)
    stream.SnapshotImpl(cell1, cell2, cell3, cell4, cell5, cell6, cell7, cell8, Func<_, _, _, _, _, _, _, _, _, _> f)

/// <summary>
///     Samples the latest value of a cell when the stream fires, and fires the combination.
/// </summary>
/// <param name="cell">The cell to sample.</param>
/// <param name="f">Combines the fired value with the sampled value.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the sampled
///     value.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the cell
///     alone does not. Each sampled value is the value at the end of the transaction of that
///     firing. Thus, a cell that the same transaction updates gives its new value, where
///     <c>snapshot</c> gives its previous value.
///     Unlike <c>snapshot</c>, this cannot close a loop. Do not give a cell that the result updates in
///     the same transaction. <c>snapshotLatest2</c> and the functions after it accept more than one
///     cell. For more cells than they accept, give a cell from <c>Cell.lift2</c> or one of the other
///     <c>lift</c> functions.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatest (cell: Cell<_>) f (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(cell, nameof cell)
    stream.SnapshotLatestImpl(cell, (Func<_, _, _> f))

/// <summary>
///     Samples the latest value of a behavior when the stream fires, and fires the behavior's
///     value, discarding the stream's own.
/// </summary>
/// <param name="behavior">The behavior to sample.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>A stream firing the behavior's latest value at each firing of the input.</returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the behavior
///     alone does not. Each sampled value is the value at the end of the transaction of that
///     firing. Thus, a behavior that the same transaction updates gives its new value, where
///     <c>snapshotAndTakeB</c> gives its previous value.
///     Unlike <c>snapshotAndTakeB</c>, this cannot close a loop. Do not give a behavior that the result
///     updates in the same transaction.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatestAndTakeB (behavior: Behavior<_>) (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(behavior, nameof behavior)
    stream.SnapshotLatestImpl behavior

/// <summary>
///     Samples the latest value of a cell when the stream fires, and fires the cell's value,
///     discarding the stream's own.
/// </summary>
/// <param name="cell">The cell to sample.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>A stream firing the cell's latest value at each firing of the input.</returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the cell
///     alone does not. Each sampled value is the value at the end of the transaction of that
///     firing. Thus, a cell that the same transaction updates gives its new value, where
///     <c>snapshotAndTake</c> gives its previous value.
///     Unlike <c>snapshotAndTake</c>, this cannot close a loop. Do not give a cell that the result updates in
///     the same transaction. To get the latest values of more than one cell,
///     give a cell from <c>Cell.lift2</c> or one of the other <c>lift</c> functions.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatestAndTake (cell: Cell<_>) (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(cell, nameof cell)
    stream.SnapshotLatestImpl cell

/// <summary>
///     Samples the latest values of two behaviors when the stream fires, and fires the combination.
/// </summary>
/// <param name="behavior1">The first behavior to sample.</param>
/// <param name="behavior2">The second behavior to sample.</param>
/// <param name="f">Combines the fired value with the two sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the two sampled values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the
///     behaviors alone does not. Each sampled value is the value at the end of the transaction of
///     that firing. Thus, a behavior that the same transaction updates gives its new value, where
///     <c>snapshot2B</c> gives its previous value. Unlike <c>snapshot2B</c>, this cannot close a
///     loop. Do not give a behavior that the result updates in the same transaction.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatest2B (behavior1: Behavior<_>) (behavior2: Behavior<_>) f (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(behavior1, nameof behavior1)
    ThrowHelper.ThrowIfNull(behavior2, nameof behavior2)
    stream.SnapshotLatestImpl(behavior1, behavior2, (Func<_, _, _, _> f))

/// <summary>
///     Samples the latest values of two cells when the stream fires, and fires the combination.
/// </summary>
/// <param name="cell1">The first cell to sample.</param>
/// <param name="cell2">The second cell to sample.</param>
/// <param name="f">Combines the fired value with the two sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the two sampled values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the cells
///     alone does not. Each sampled value is the value at the end of the transaction of that
///     firing. Thus, a cell that the same transaction updates gives its new value, where
///     <c>snapshot2</c> gives its previous value. Unlike <c>snapshot2</c>, this cannot close a
///     loop. Do not give a cell that the result updates in the same transaction.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatest2 (cell1: Cell<_>) (cell2: Cell<_>) f (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(cell1, nameof cell1)
    ThrowHelper.ThrowIfNull(cell2, nameof cell2)
    stream.SnapshotLatestImpl(cell1, cell2, (Func<_, _, _, _> f))

/// <summary>
///     Samples the latest values of three behaviors when the stream fires, and fires the
///     combination.
/// </summary>
/// <param name="behavior1">The first behavior to sample.</param>
/// <param name="behavior2">The second behavior to sample.</param>
/// <param name="behavior3">The third behavior to sample.</param>
/// <param name="f">Combines the fired value with the three sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the three sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the
///     behaviors alone does not. Each sampled value is the value at the end of the transaction of
///     that firing. Thus, a behavior that the same transaction updates gives its new value, where
///     <c>snapshot3B</c> gives its previous value. Unlike <c>snapshot3B</c>, this cannot close a
///     loop. Do not give a behavior that the result updates in the same transaction.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatest3B (behavior1: Behavior<_>) (behavior2: Behavior<_>) (behavior3: Behavior<_>) f (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(behavior1, nameof behavior1)
    ThrowHelper.ThrowIfNull(behavior2, nameof behavior2)
    ThrowHelper.ThrowIfNull(behavior3, nameof behavior3)
    stream.SnapshotLatestImpl(behavior1, behavior2, behavior3, (Func<_, _, _, _, _> f))

/// <summary>
///     Samples the latest values of three cells when the stream fires, and fires the combination.
/// </summary>
/// <param name="cell1">The first cell to sample.</param>
/// <param name="cell2">The second cell to sample.</param>
/// <param name="cell3">The third cell to sample.</param>
/// <param name="f">Combines the fired value with the three sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the three sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the cells
///     alone does not. Each sampled value is the value at the end of the transaction of that
///     firing. Thus, a cell that the same transaction updates gives its new value, where
///     <c>snapshot3</c> gives its previous value. Unlike <c>snapshot3</c>, this cannot close a
///     loop. Do not give a cell that the result updates in the same transaction.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatest3 (cell1: Cell<_>) (cell2: Cell<_>) (cell3: Cell<_>) f (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(cell1, nameof cell1)
    ThrowHelper.ThrowIfNull(cell2, nameof cell2)
    ThrowHelper.ThrowIfNull(cell3, nameof cell3)
    stream.SnapshotLatestImpl(cell1, cell2, cell3, (Func<_, _, _, _, _> f))

/// <summary>
///     Samples the latest values of four behaviors when the stream fires, and fires the
///     combination.
/// </summary>
/// <param name="behavior1">The first behavior to sample.</param>
/// <param name="behavior2">The second behavior to sample.</param>
/// <param name="behavior3">The third behavior to sample.</param>
/// <param name="behavior4">The fourth behavior to sample.</param>
/// <param name="f">Combines the fired value with the four sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the four sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the
///     behaviors alone does not. Each sampled value is the value at the end of the transaction of
///     that firing. Thus, a behavior that the same transaction updates gives its new value, where
///     <c>snapshot4B</c> gives its previous value. Unlike <c>snapshot4B</c>, this cannot close a
///     loop. Do not give a behavior that the result updates in the same transaction.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatest4B
    (behavior1: Behavior<_>)
    (behavior2: Behavior<_>)
    (behavior3: Behavior<_>)
    (behavior4: Behavior<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(behavior1, nameof behavior1)
    ThrowHelper.ThrowIfNull(behavior2, nameof behavior2)
    ThrowHelper.ThrowIfNull(behavior3, nameof behavior3)
    ThrowHelper.ThrowIfNull(behavior4, nameof behavior4)
    stream.SnapshotLatestImpl(behavior1, behavior2, behavior3, behavior4, (Func<_, _, _, _, _, _> f))

/// <summary>
///     Samples the latest values of four cells when the stream fires, and fires the combination.
/// </summary>
/// <param name="cell1">The first cell to sample.</param>
/// <param name="cell2">The second cell to sample.</param>
/// <param name="cell3">The third cell to sample.</param>
/// <param name="cell4">The fourth cell to sample.</param>
/// <param name="f">Combines the fired value with the four sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the four sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the cells
///     alone does not. Each sampled value is the value at the end of the transaction of that
///     firing. Thus, a cell that the same transaction updates gives its new value, where
///     <c>snapshot4</c> gives its previous value. Unlike <c>snapshot4</c>, this cannot close a
///     loop. Do not give a cell that the result updates in the same transaction.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatest4 (cell1: Cell<_>) (cell2: Cell<_>) (cell3: Cell<_>) (cell4: Cell<_>) f (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(cell1, nameof cell1)
    ThrowHelper.ThrowIfNull(cell2, nameof cell2)
    ThrowHelper.ThrowIfNull(cell3, nameof cell3)
    ThrowHelper.ThrowIfNull(cell4, nameof cell4)
    stream.SnapshotLatestImpl(cell1, cell2, cell3, cell4, (Func<_, _, _, _, _, _> f))

/// <summary>
///     Samples the latest values of five behaviors when the stream fires, and fires the
///     combination.
/// </summary>
/// <param name="behavior1">The first behavior to sample.</param>
/// <param name="behavior2">The second behavior to sample.</param>
/// <param name="behavior3">The third behavior to sample.</param>
/// <param name="behavior4">The fourth behavior to sample.</param>
/// <param name="behavior5">The fifth behavior to sample.</param>
/// <param name="f">Combines the fired value with the five sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the five sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the
///     behaviors alone does not. Each sampled value is the value at the end of the transaction of
///     that firing. Thus, a behavior that the same transaction updates gives its new value, where
///     <c>snapshot5B</c> gives its previous value. Unlike <c>snapshot5B</c>, this cannot close a
///     loop. Do not give a behavior that the result updates in the same transaction.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatest5B
    (behavior1: Behavior<_>)
    (behavior2: Behavior<_>)
    (behavior3: Behavior<_>)
    (behavior4: Behavior<_>)
    (behavior5: Behavior<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(behavior1, nameof behavior1)
    ThrowHelper.ThrowIfNull(behavior2, nameof behavior2)
    ThrowHelper.ThrowIfNull(behavior3, nameof behavior3)
    ThrowHelper.ThrowIfNull(behavior4, nameof behavior4)
    ThrowHelper.ThrowIfNull(behavior5, nameof behavior5)
    stream.SnapshotLatestImpl(behavior1, behavior2, behavior3, behavior4, behavior5, Func<_, _, _, _, _, _, _> f)

/// <summary>
///     Samples the latest values of five cells when the stream fires, and fires the combination.
/// </summary>
/// <param name="cell1">The first cell to sample.</param>
/// <param name="cell2">The second cell to sample.</param>
/// <param name="cell3">The third cell to sample.</param>
/// <param name="cell4">The fourth cell to sample.</param>
/// <param name="cell5">The fifth cell to sample.</param>
/// <param name="f">Combines the fired value with the five sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the five sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the cells
///     alone does not. Each sampled value is the value at the end of the transaction of that
///     firing. Thus, a cell that the same transaction updates gives its new value, where
///     <c>snapshot5</c> gives its previous value. Unlike <c>snapshot5</c>, this cannot close a
///     loop. Do not give a cell that the result updates in the same transaction.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatest5
    (cell1: Cell<_>)
    (cell2: Cell<_>)
    (cell3: Cell<_>)
    (cell4: Cell<_>)
    (cell5: Cell<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(cell1, nameof cell1)
    ThrowHelper.ThrowIfNull(cell2, nameof cell2)
    ThrowHelper.ThrowIfNull(cell3, nameof cell3)
    ThrowHelper.ThrowIfNull(cell4, nameof cell4)
    ThrowHelper.ThrowIfNull(cell5, nameof cell5)
    stream.SnapshotLatestImpl(cell1, cell2, cell3, cell4, cell5, (Func<_, _, _, _, _, _, _> f))

/// <summary>
///     Samples the latest values of six behaviors when the stream fires, and fires the
///     combination.
/// </summary>
/// <param name="behavior1">The first behavior to sample.</param>
/// <param name="behavior2">The second behavior to sample.</param>
/// <param name="behavior3">The third behavior to sample.</param>
/// <param name="behavior4">The fourth behavior to sample.</param>
/// <param name="behavior5">The fifth behavior to sample.</param>
/// <param name="behavior6">The sixth behavior to sample.</param>
/// <param name="f">Combines the fired value with the six sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the six sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the
///     behaviors alone does not. Each sampled value is the value at the end of the transaction of
///     that firing. Thus, a behavior that the same transaction updates gives its new value, where
///     <c>snapshot6B</c> gives its previous value. Unlike <c>snapshot6B</c>, this cannot close a
///     loop. Do not give a behavior that the result updates in the same transaction.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatest6B
    (behavior1: Behavior<_>)
    (behavior2: Behavior<_>)
    (behavior3: Behavior<_>)
    (behavior4: Behavior<_>)
    (behavior5: Behavior<_>)
    (behavior6: Behavior<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(behavior1, nameof behavior1)
    ThrowHelper.ThrowIfNull(behavior2, nameof behavior2)
    ThrowHelper.ThrowIfNull(behavior3, nameof behavior3)
    ThrowHelper.ThrowIfNull(behavior4, nameof behavior4)
    ThrowHelper.ThrowIfNull(behavior5, nameof behavior5)
    ThrowHelper.ThrowIfNull(behavior6, nameof behavior6)

    stream.SnapshotLatestImpl(
        behavior1,
        behavior2,
        behavior3,
        behavior4,
        behavior5,
        behavior6,
        Func<_, _, _, _, _, _, _, _> f
    )

/// <summary>
///     Samples the latest values of six cells when the stream fires, and fires the combination.
/// </summary>
/// <param name="cell1">The first cell to sample.</param>
/// <param name="cell2">The second cell to sample.</param>
/// <param name="cell3">The third cell to sample.</param>
/// <param name="cell4">The fourth cell to sample.</param>
/// <param name="cell5">The fifth cell to sample.</param>
/// <param name="cell6">The sixth cell to sample.</param>
/// <param name="f">Combines the fired value with the six sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the six sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the cells
///     alone does not. Each sampled value is the value at the end of the transaction of that
///     firing. Thus, a cell that the same transaction updates gives its new value, where
///     <c>snapshot6</c> gives its previous value. Unlike <c>snapshot6</c>, this cannot close a
///     loop. Do not give a cell that the result updates in the same transaction.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatest6
    (cell1: Cell<_>)
    (cell2: Cell<_>)
    (cell3: Cell<_>)
    (cell4: Cell<_>)
    (cell5: Cell<_>)
    (cell6: Cell<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(cell1, nameof cell1)
    ThrowHelper.ThrowIfNull(cell2, nameof cell2)
    ThrowHelper.ThrowIfNull(cell3, nameof cell3)
    ThrowHelper.ThrowIfNull(cell4, nameof cell4)
    ThrowHelper.ThrowIfNull(cell5, nameof cell5)
    ThrowHelper.ThrowIfNull(cell6, nameof cell6)
    stream.SnapshotLatestImpl(cell1, cell2, cell3, cell4, cell5, cell6, Func<_, _, _, _, _, _, _, _> f)

/// <summary>
///     Samples the latest values of seven behaviors when the stream fires, and fires the
///     combination.
/// </summary>
/// <param name="behavior1">The first behavior to sample.</param>
/// <param name="behavior2">The second behavior to sample.</param>
/// <param name="behavior3">The third behavior to sample.</param>
/// <param name="behavior4">The fourth behavior to sample.</param>
/// <param name="behavior5">The fifth behavior to sample.</param>
/// <param name="behavior6">The sixth behavior to sample.</param>
/// <param name="behavior7">The seventh behavior to sample.</param>
/// <param name="f">Combines the fired value with the seven sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the seven sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the
///     behaviors alone does not. Each sampled value is the value at the end of the transaction of
///     that firing. Thus, a behavior that the same transaction updates gives its new value, where
///     <c>snapshot7B</c> gives its previous value. Unlike <c>snapshot7B</c>, this cannot close a
///     loop. Do not give a behavior that the result updates in the same transaction.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatest7B
    (behavior1: Behavior<_>)
    (behavior2: Behavior<_>)
    (behavior3: Behavior<_>)
    (behavior4: Behavior<_>)
    (behavior5: Behavior<_>)
    (behavior6: Behavior<_>)
    (behavior7: Behavior<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(behavior1, nameof behavior1)
    ThrowHelper.ThrowIfNull(behavior2, nameof behavior2)
    ThrowHelper.ThrowIfNull(behavior3, nameof behavior3)
    ThrowHelper.ThrowIfNull(behavior4, nameof behavior4)
    ThrowHelper.ThrowIfNull(behavior5, nameof behavior5)
    ThrowHelper.ThrowIfNull(behavior6, nameof behavior6)
    ThrowHelper.ThrowIfNull(behavior7, nameof behavior7)

    stream.SnapshotLatestImpl(
        behavior1,
        behavior2,
        behavior3,
        behavior4,
        behavior5,
        behavior6,
        behavior7,
        Func<_, _, _, _, _, _, _, _, _> f
    )

/// <summary>
///     Samples the latest values of seven cells when the stream fires, and fires the combination.
/// </summary>
/// <param name="cell1">The first cell to sample.</param>
/// <param name="cell2">The second cell to sample.</param>
/// <param name="cell3">The third cell to sample.</param>
/// <param name="cell4">The fourth cell to sample.</param>
/// <param name="cell5">The fifth cell to sample.</param>
/// <param name="cell6">The sixth cell to sample.</param>
/// <param name="cell7">The seventh cell to sample.</param>
/// <param name="f">Combines the fired value with the seven sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the seven sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the cells
///     alone does not. Each sampled value is the value at the end of the transaction of that
///     firing. Thus, a cell that the same transaction updates gives its new value, where
///     <c>snapshot7</c> gives its previous value. Unlike <c>snapshot7</c>, this cannot close a
///     loop. Do not give a cell that the result updates in the same transaction.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatest7
    (cell1: Cell<_>)
    (cell2: Cell<_>)
    (cell3: Cell<_>)
    (cell4: Cell<_>)
    (cell5: Cell<_>)
    (cell6: Cell<_>)
    (cell7: Cell<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(cell1, nameof cell1)
    ThrowHelper.ThrowIfNull(cell2, nameof cell2)
    ThrowHelper.ThrowIfNull(cell3, nameof cell3)
    ThrowHelper.ThrowIfNull(cell4, nameof cell4)
    ThrowHelper.ThrowIfNull(cell5, nameof cell5)
    ThrowHelper.ThrowIfNull(cell6, nameof cell6)
    ThrowHelper.ThrowIfNull(cell7, nameof cell7)
    stream.SnapshotLatestImpl(cell1, cell2, cell3, cell4, cell5, cell6, cell7, Func<_, _, _, _, _, _, _, _, _> f)

/// <summary>
///     Samples the latest values of eight behaviors when the stream fires, and fires the
///     combination.
/// </summary>
/// <param name="behavior1">The first behavior to sample.</param>
/// <param name="behavior2">The second behavior to sample.</param>
/// <param name="behavior3">The third behavior to sample.</param>
/// <param name="behavior4">The fourth behavior to sample.</param>
/// <param name="behavior5">The fifth behavior to sample.</param>
/// <param name="behavior6">The sixth behavior to sample.</param>
/// <param name="behavior7">The seventh behavior to sample.</param>
/// <param name="behavior8">The eighth behavior to sample.</param>
/// <param name="f">Combines the fired value with the eight sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the eight sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the
///     behaviors alone does not. Each sampled value is the value at the end of the transaction of
///     that firing. Thus, a behavior that the same transaction updates gives its new value, where
///     <c>snapshot8B</c> gives its previous value. Unlike <c>snapshot8B</c>, this cannot close a
///     loop. Do not give a behavior that the result updates in the same transaction.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatest8B
    (behavior1: Behavior<_>)
    (behavior2: Behavior<_>)
    (behavior3: Behavior<_>)
    (behavior4: Behavior<_>)
    (behavior5: Behavior<_>)
    (behavior6: Behavior<_>)
    (behavior7: Behavior<_>)
    (behavior8: Behavior<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(behavior1, nameof behavior1)
    ThrowHelper.ThrowIfNull(behavior2, nameof behavior2)
    ThrowHelper.ThrowIfNull(behavior3, nameof behavior3)
    ThrowHelper.ThrowIfNull(behavior4, nameof behavior4)
    ThrowHelper.ThrowIfNull(behavior5, nameof behavior5)
    ThrowHelper.ThrowIfNull(behavior6, nameof behavior6)
    ThrowHelper.ThrowIfNull(behavior7, nameof behavior7)
    ThrowHelper.ThrowIfNull(behavior8, nameof behavior8)

    stream.SnapshotLatestImpl(
        behavior1,
        behavior2,
        behavior3,
        behavior4,
        behavior5,
        behavior6,
        behavior7,
        behavior8,
        Func<_, _, _, _, _, _, _, _, _, _> f
    )

/// <summary>
///     Samples the latest values of eight cells when the stream fires, and fires the combination.
/// </summary>
/// <param name="cell1">The first cell to sample.</param>
/// <param name="cell2">The second cell to sample.</param>
/// <param name="cell3">The third cell to sample.</param>
/// <param name="cell4">The fourth cell to sample.</param>
/// <param name="cell5">The fifth cell to sample.</param>
/// <param name="cell6">The sixth cell to sample.</param>
/// <param name="cell7">The seventh cell to sample.</param>
/// <param name="cell8">The eighth cell to sample.</param>
/// <param name="f">Combines the fired value with the eight sampled values.</param>
/// <param name="stream">The stream that causes each firing of the result.</param>
/// <returns>
///     A stream firing <paramref name="f" /> applied to the fired value and the eight sampled
///     values.
/// </returns>
/// <remarks>
///     This samples and does not merge. Only the stream causes the firing. An update of the cells
///     alone does not. Each sampled value is the value at the end of the transaction of that
///     firing. Thus, a cell that the same transaction updates gives its new value, where
///     <c>snapshot8</c> gives its previous value. Unlike <c>snapshot8</c>, this cannot close a
///     loop. Do not give a cell that the result updates in the same transaction.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let snapshotLatest8
    (cell1: Cell<_>)
    (cell2: Cell<_>)
    (cell3: Cell<_>)
    (cell4: Cell<_>)
    (cell5: Cell<_>)
    (cell6: Cell<_>)
    (cell7: Cell<_>)
    (cell8: Cell<_>)
    f
    (stream: Stream<_>)
    =
    ThrowHelper.ThrowIfNull(cell1, nameof cell1)
    ThrowHelper.ThrowIfNull(cell2, nameof cell2)
    ThrowHelper.ThrowIfNull(cell3, nameof cell3)
    ThrowHelper.ThrowIfNull(cell4, nameof cell4)
    ThrowHelper.ThrowIfNull(cell5, nameof cell5)
    ThrowHelper.ThrowIfNull(cell6, nameof cell6)
    ThrowHelper.ThrowIfNull(cell7, nameof cell7)
    ThrowHelper.ThrowIfNull(cell8, nameof cell8)

    stream.SnapshotLatestImpl(
        cell1,
        cell2,
        cell3,
        cell4,
        cell5,
        cell6,
        cell7,
        cell8,
        Func<_, _, _, _, _, _, _, _, _, _> f
    )

/// <summary>
///     Merges two streams, combining the values where the two fire in one transaction.
/// </summary>
/// <param name="f">
///     Combines two simultaneous values. The value from the first stream is the left
///     argument and the value from the second is the right.
/// </param>
/// <param name="stream">The first stream.</param>
/// <param name="stream2">The second stream.</param>
/// <returns>A stream that fires at each firing of an input, one time or no times in a transaction.</returns>
/// <remarks>
///     A stream fires one time or no times in each transaction, thus the result must give one value
///     for two firings at the same time. <paramref name="f" /> gives that value. Use <c>orElse</c>
///     to use the first value, and not the result of <paramref name="f" />.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let merge f (stream: Stream<_>, stream2) =
    stream.MergeImpl(stream2, (Func<_, _, _> f))

/// <summary>
///     Merges two streams, preferring the first where the two fire in one transaction.
/// </summary>
/// <param name="stream">The stream to prefer.</param>
/// <param name="stream2">The alternative stream.</param>
/// <returns>A stream that fires at each firing of an input, one time or no times in a transaction.</returns>
/// <remarks>
///     <c>merge</c> with a function that keeps the left value and drops the right. The dropped
///     value is gone, not deferred - use <c>merge</c> where the two are necessary.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let orElse (stream: Stream<_>, stream2) = stream.OrElseImpl stream2

let private toOption (m: MaybeInternal<_>) =
    match m.TryGetValue() with
    | true, v -> Some v
    | _ -> None

let private toMaybeInternal (o: 'T option) =
    match o with
    | Some v -> MaybeInternal.Some v
    | None -> MaybeInternal<'T>.None

/// <summary>
///     Merges two streams of different types into one stream of pairs.
/// </summary>
/// <param name="stream">The first stream.</param>
/// <param name="stream2">The second stream.</param>
/// <returns>
///     A stream that fires in each transaction in which one or more of the streams fire. Each element
///     is <c>Some</c> with the value of its stream if that stream fired, and <c>None</c> if it did not.
/// </returns>
/// <remarks>
///     One or more elements of each firing are <c>Some</c>. No input has priority over the other
///     inputs. Thus, the sequence of the streams changes only the sequence of the elements.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mergeOptions2 (stream: Stream<_>, stream2: Stream<_>) =
    stream.MergeMaybesImpl(stream2, (fun m1 m2 -> struct (toOption m1, toOption m2)))

/// <summary>
///     Merges three streams of different types into one stream of triples.
/// </summary>
/// <param name="stream">The first stream.</param>
/// <param name="stream2">The second stream.</param>
/// <param name="stream3">The third stream.</param>
/// <returns>
///     A stream that fires in each transaction in which one or more of the streams fire. Each element
///     is <c>Some</c> with the value of its stream if that stream fired, and <c>None</c> if it did not.
/// </returns>
/// <remarks>
///     One or more elements of each firing are <c>Some</c>. No input has priority over the other
///     inputs. Thus, the sequence of the streams changes only the sequence of the elements.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mergeOptions3 (stream: Stream<_>, stream2: Stream<_>, stream3: Stream<_>) =
    stream.MergeMaybesImpl(stream2, stream3, (fun m1 m2 m3 -> struct (toOption m1, toOption m2, toOption m3)))

/// <summary>
///     Merges four streams of different types into one stream of quadruples.
/// </summary>
/// <param name="stream">The first stream.</param>
/// <param name="stream2">The second stream.</param>
/// <param name="stream3">The third stream.</param>
/// <param name="stream4">The fourth stream.</param>
/// <returns>
///     A stream that fires in each transaction in which one or more of the streams fire. Each element
///     is <c>Some</c> with the value of its stream if that stream fired, and <c>None</c> if it did not.
/// </returns>
/// <remarks>
///     One or more elements of each firing are <c>Some</c>. No input has priority over the other
///     inputs. Thus, the sequence of the streams changes only the sequence of the elements.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mergeOptions4 (stream: Stream<_>, stream2: Stream<_>, stream3: Stream<_>, stream4: Stream<_>) =
    stream.MergeMaybesImpl(
        stream2,
        stream3,
        stream4,
        (fun m1 m2 m3 m4 -> struct (toOption m1, toOption m2, toOption m3, toOption m4))
    )

/// <summary>
///     Merges five streams of different types into one stream of tuples.
/// </summary>
/// <param name="stream">The first stream.</param>
/// <param name="stream2">The second stream.</param>
/// <param name="stream3">The third stream.</param>
/// <param name="stream4">The fourth stream.</param>
/// <param name="stream5">The fifth stream.</param>
/// <returns>
///     A stream that fires in each transaction in which one or more of the streams fire. Each element
///     is <c>Some</c> with the value of its stream if that stream fired, and <c>None</c> if it did not.
/// </returns>
/// <remarks>
///     One or more elements of each firing are <c>Some</c>. No input has priority over the other
///     inputs. Thus, the sequence of the streams changes only the sequence of the elements.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mergeOptions5 (stream: Stream<_>, stream2: Stream<_>, stream3: Stream<_>, stream4: Stream<_>, stream5: Stream<_>) =
    stream.MergeMaybesImpl(
        stream2,
        stream3,
        stream4,
        stream5,
        (fun m1 m2 m3 m4 m5 -> struct (toOption m1, toOption m2, toOption m3, toOption m4, toOption m5))
    )

/// <summary>
///     Merges six streams of different types into one stream of tuples.
/// </summary>
/// <param name="stream">The first stream.</param>
/// <param name="stream2">The second stream.</param>
/// <param name="stream3">The third stream.</param>
/// <param name="stream4">The fourth stream.</param>
/// <param name="stream5">The fifth stream.</param>
/// <param name="stream6">The sixth stream.</param>
/// <returns>
///     A stream that fires in each transaction in which one or more of the streams fire. Each element
///     is <c>Some</c> with the value of its stream if that stream fired, and <c>None</c> if it did not.
/// </returns>
/// <remarks>
///     One or more elements of each firing are <c>Some</c>. No input has priority over the other
///     inputs. Thus, the sequence of the streams changes only the sequence of the elements.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mergeOptions6
    (
        stream: Stream<_>,
        stream2: Stream<_>,
        stream3: Stream<_>,
        stream4: Stream<_>,
        stream5: Stream<_>,
        stream6: Stream<_>
    ) =
    stream.MergeMaybesImpl(
        stream2,
        stream3,
        stream4,
        stream5,
        stream6,
        (fun m1 m2 m3 m4 m5 m6 -> struct (toOption m1, toOption m2, toOption m3, toOption m4, toOption m5, toOption m6))
    )

/// <summary>
///     Merges seven streams of different types into one stream of tuples.
/// </summary>
/// <param name="stream">The first stream.</param>
/// <param name="stream2">The second stream.</param>
/// <param name="stream3">The third stream.</param>
/// <param name="stream4">The fourth stream.</param>
/// <param name="stream5">The fifth stream.</param>
/// <param name="stream6">The sixth stream.</param>
/// <param name="stream7">The seventh stream.</param>
/// <returns>
///     A stream that fires in each transaction in which one or more of the streams fire. Each element
///     is <c>Some</c> with the value of its stream if that stream fired, and <c>None</c> if it did not.
/// </returns>
/// <remarks>
///     One or more elements of each firing are <c>Some</c>. No input has priority over the other
///     inputs. Thus, the sequence of the streams changes only the sequence of the elements.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mergeOptions7
    (
        stream: Stream<_>,
        stream2: Stream<_>,
        stream3: Stream<_>,
        stream4: Stream<_>,
        stream5: Stream<_>,
        stream6: Stream<_>,
        stream7: Stream<_>
    ) =
    stream.MergeMaybesImpl(
        stream2,
        stream3,
        stream4,
        stream5,
        stream6,
        stream7,
        (fun m1 m2 m3 m4 m5 m6 m7 ->
            struct (toOption m1, toOption m2, toOption m3, toOption m4, toOption m5, toOption m6, toOption m7))
    )

/// <summary>
///     Merges eight streams of different types into one stream of tuples.
/// </summary>
/// <param name="stream">The first stream.</param>
/// <param name="stream2">The second stream.</param>
/// <param name="stream3">The third stream.</param>
/// <param name="stream4">The fourth stream.</param>
/// <param name="stream5">The fifth stream.</param>
/// <param name="stream6">The sixth stream.</param>
/// <param name="stream7">The seventh stream.</param>
/// <param name="stream8">The eighth stream.</param>
/// <returns>
///     A stream that fires in each transaction in which one or more of the streams fire. Each element
///     is <c>Some</c> with the value of its stream if that stream fired, and <c>None</c> if it did not.
/// </returns>
/// <remarks>
///     One or more elements of each firing are <c>Some</c>. No input has priority over the other
///     inputs. Thus, the sequence of the streams changes only the sequence of the elements.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mergeOptions8
    (
        stream: Stream<_>,
        stream2: Stream<_>,
        stream3: Stream<_>,
        stream4: Stream<_>,
        stream5: Stream<_>,
        stream6: Stream<_>,
        stream7: Stream<_>,
        stream8: Stream<_>
    ) =
    stream.MergeMaybesImpl(
        stream2,
        stream3,
        stream4,
        stream5,
        stream6,
        stream7,
        stream8,
        (fun m1 m2 m3 m4 m5 m6 m7 m8 ->
            struct (toOption m1,
                    toOption m2,
                    toOption m3,
                    toOption m4,
                    toOption m5,
                    toOption m6,
                    toOption m7,
                    toOption m8))
    )

/// <summary>
///     Keeps only the firings whose value satisfies a predicate.
/// </summary>
/// <param name="predicate">Gives true when the result keeps the value.</param>
/// <param name="stream">The stream to filter.</param>
/// <returns>A stream firing only the values <paramref name="predicate" /> accepted.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let filter predicate (stream: Stream<_>) = stream.FilterImpl(Func<_, _> predicate)

/// <summary>
///     Keeps only the firings which carried <c>Some</c>, and unwraps them.
/// </summary>
/// <param name="stream">The stream of options to filter.</param>
/// <returns>A stream firing the value in each <c>Some</c>, and not firing for <c>None</c>.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let filterSome (stream: Stream<_>) =
    StreamExtensionMethodsInternal.ChooseInternal(stream, Func<_, _> toMaybeInternal)

/// <summary>
///     Transforms the firings with a function that can give no value, and fires only the values
///     it produced.
/// </summary>
/// <param name="f">Runs on each fired value. The result drops the firings that give <c>None</c>.</param>
/// <param name="stream">The stream to transform.</param>
/// <returns>
///     A stream firing the value in each <c>Some</c> that <paramref name="f" /> returned, and not
///     firing for the values it returned <c>None</c> for.
/// </returns>
/// <remarks>
///     This maps and filters in one step. Use it for the usual condition where the test of a firing
///     is the same work as the value that the result fires. This is the same as
///     <c>map f >> filterSome</c>, and the equivalent of <c>List.choose</c>.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let choose f (stream: Stream<_>) =
    StreamExtensionMethodsInternal.ChooseInternal(stream, Func<_, _>(fun value -> toMaybeInternal (f value)))

/// <summary>
///     Lets firings through only while a behavior holds true.
/// </summary>
/// <param name="behavior">The behavior that gives true for the firings to keep.</param>
/// <param name="stream">The stream to gate.</param>
/// <returns>A stream firing only when the behavior held true at the time of the firing.</returns>
/// <remarks>
///     This samples the behavior as <c>snapshotB</c> samples it: the value read is the one held
///     at the start of the transaction the firing belongs to.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let gateB (behavior: Behavior<_>) (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(behavior, nameof behavior)
    stream.GateImpl behavior

/// <summary>
///     Lets firings through only while a cell holds true.
/// </summary>
/// <param name="cell">The cell that gives true for the firings to keep.</param>
/// <param name="stream">The stream to gate.</param>
/// <returns>A stream firing only when the cell held true at the time of the firing.</returns>
/// <remarks>
///     This samples the cell as <c>snapshot</c> samples it: the value read is the one held at
///     the start of the transaction the firing belongs to.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let gate (cell: Cell<_>) (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(cell, nameof cell)
    stream.GateImpl cell

/// <summary>
///     Folds state across firings, firing a value derived from each step, with an initial state
///     computed on first use.
/// </summary>
/// <param name="initialState">The lazy state to start from.</param>
/// <param name="f">
///     Given the fired value and the current state, returns a struct tuple of the value
///     to fire and the state for the next firing.
/// </param>
/// <param name="stream">The stream to fold over.</param>
/// <returns>A stream firing the value <paramref name="f" /> returned for each input firing.</returns>
/// <remarks>
///     The transaction commits the state at its end, and not immediately. Thus, a second firing in
///     one transaction does not see the state of the first firing.
///
///     This is the lazy version, to close a loop where the initial state is not available now.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let collectLazy initialState (f: 'a -> 'TState -> struct ('b * 'TState)) (stream: Stream<_>) =
    stream.CollectLazyImpl(initialState, (Func<_, _, _> f))

/// <summary>
///     Folds state across firings, firing a value derived from each step.
/// </summary>
/// <param name="initialState">The state to start from.</param>
/// <param name="f">
///     Given the fired value and the current state, returns a struct tuple of the value
///     to fire and the state for the next firing.
/// </param>
/// <param name="stream">The stream to fold over.</param>
/// <returns>A stream firing the value <paramref name="f" /> returned for each input firing.</returns>
/// <remarks>
///     The transaction commits the state at its end, and not immediately. Thus, a second firing in
///     one transaction does not see the state of the first firing.
///
///     Use <c>accum</c> where the pipeline publishes the state itself.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let collect initialState (f: 'a -> 'TState -> struct ('b * 'TState)) (stream: Stream<_>) =
    stream.CollectImpl(initialState, (Func<_, _, _> f))

/// <summary>
///     Suppresses firings whose value the given function considers equal to the last one that got
///     through.
/// </summary>
/// <param name="compare">Gives true when this code must read two values as equal.</param>
/// <param name="stream">The stream to calm.</param>
/// <returns>A stream firing only when the value actually changed.</returns>
/// <remarks>
///     This code compares each value with the last value that the stream sent, and not with a value
///     that it suppressed.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let calmWithCompare compare (stream: Stream<_>) = stream.CalmImpl(Func<_, _, _> compare)

/// <summary>
///     Suppresses firings whose value the given comparer considers equal to the last one that got
///     through.
/// </summary>
/// <param name="equalityComparer">Gives true when two values are equal.</param>
/// <param name="stream">The stream to calm.</param>
/// <returns>A stream firing only when the value actually changed.</returns>
/// <remarks>
///     This code compares each value with the last value that the stream sent, and not with a value
///     that it suppressed.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let calmWithEqualityComparer (equalityComparer: IEqualityComparer<_>) (stream: Stream<_>) =
    ThrowHelper.ThrowIfNull(equalityComparer, nameof equalityComparer)
    stream.CalmImpl(Func<_, _, _>(fun x y -> equalityComparer.Equals(x, y)))

// This is inline, thus each caller compares with the = of its own type. A copy that is not inline
// compares with the generic =, which boxes the two values of a struct record or a struct union.
// The body calls only calmWithCompare, which is public. Thus, the copy in the assembly of a
// caller needs no internal member of SodaFlow.Core.
/// <summary>
///     Suppresses firings equal, by F#'s structural equality, to the last one that got through.
/// </summary>
/// <param name="stream">The stream to calm.</param>
/// <returns>A stream firing only when the value actually changed.</returns>
/// <remarks>
///     This code compares each value with the last value that the stream sent, and not with a value
///     that it suppressed.
///
///     Uses <c>=</c>, so for a type without meaningful structural equality use
///     the alternative <c>calmWithCompare</c>.
/// </remarks>
let inline calm (stream: Stream<'a>) =
    calmWithCompare (fun (x: 'a) y -> x = y) stream

/// <summary>
///     Folds state across firings into a cell, with an initial state computed on first use.
/// </summary>
/// <param name="initialState">The lazy state to start from.</param>
/// <param name="f">Given the fired value and the current state, returns the new state.</param>
/// <param name="stream">The stream to fold over.</param>
/// <returns>A cell holding the accumulated state.</returns>
/// <remarks>
///     This is the lazy version, to close a loop where the initial state is not available now.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let accumLazy initialState f (stream: Stream<_>) =
    stream.AccumLazyImpl(initialState, (Func<_, _, _> f))

/// <summary>
///     Folds state across firings into a cell.
/// </summary>
/// <param name="initialState">The state to start from.</param>
/// <param name="f">Given the fired value and the current state, returns the new state.</param>
/// <param name="stream">The stream to fold over.</param>
/// <returns>A cell holding the accumulated state.</returns>
/// <remarks>
///     A total, a counter, or a different value where the state itself is the result. Use
///     <c>collect</c> where the published value differs from the state carried forward.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let accum initialState f (stream: Stream<_>) =
    stream.AccumImpl(initialState, (Func<_, _, _> f))

/// <summary>
///     Keeps only the first firing.
/// </summary>
/// <param name="stream">The stream to read.</param>
/// <returns>A stream firing the first value the input fires, and never again.</returns>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let once (stream: Stream<_>) = stream.OnceImpl()

/// <summary>
///     Merges any number of streams, combining the values where some fire in one transaction.
/// </summary>
/// <param name="f">
///     Combines two simultaneous values. The value from the stream earlier in the sequence
///     is the left argument.
/// </param>
/// <param name="streams">The streams to merge.</param>
/// <returns>A stream that fires at each firing of an input, one time or no times in a transaction.</returns>
/// <exception cref="T:System.ArgumentException">
///     <paramref name="streams" /> contains null.
/// </exception>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mergeAll f (streams: seq<_>) =
    StreamExtensionMethodsInternal.MergeImpl(streams, (Func<_, _, _> f), nameof streams)

/// <summary>
///     Merges any number of streams, and keeps the value of each stream that fires.
/// </summary>
/// <param name="streams">The streams to merge.</param>
/// <returns>
///     A stream that fires one time in each transaction in which one or more of the streams fire. The
///     value is the list of their values, in the order of <paramref name="streams" />.
/// </returns>
/// <exception cref="T:System.ArgumentException">
///     <paramref name="streams" /> contains null.
/// </exception>
/// <remarks>
///     To give each value a transaction of its own, give the result to <c>Operational.split</c>. For the
///     streams of a collection that a cell holds, use <c>Cell.mergeStreams</c>. If you must know which
///     stream fired, or the types differ, use <c>Stream.mergeOptions2</c> to <c>Stream.mergeOptions8</c>,
///     which give a tuple.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let mergeToList (streams: seq<'stream>) : Stream<'a list> when 'stream :> Stream<'a> =
    StreamExtensionMethodsInternal.MergeToListImpl<'a, 'stream>(streams, nameof streams).MapImpl(Func<_, _> List.ofSeq)

/// <summary>
///     Merges any number of streams, preferring the earliest where some fire in one transaction.
/// </summary>
/// <param name="streams">The streams to merge, in order of preference.</param>
/// <returns>A stream that fires at each firing of an input, one time or no times in a transaction.</returns>
/// <exception cref="T:System.ArgumentException">
///     <paramref name="streams" /> contains null.
/// </exception>
/// <remarks>
///     This is <c>mergeAll</c> with a function that keeps the left value. The result drops the values
///     from the subsequent streams, and does not defer them.
/// </remarks>
[<MethodImpl(MethodImplOptions.NoInlining)>]
let orElseAll (streams: seq<_>) =
    StreamExtensionMethodsInternal.OrElseImpl(streams, nameof streams)
