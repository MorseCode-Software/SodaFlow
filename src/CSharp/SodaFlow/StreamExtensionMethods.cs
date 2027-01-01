using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using JetBrains.Annotations;
using SodaFlow.Functional;
using SodaFlow.Time;

namespace SodaFlow;

// These are extension methods and not instance members. Thus, the combinators stay out of the
// small assembly that holds the FRP engine. The effect at the call site is the same.
/// <summary>
///     The operations available on a <see cref="Stream{T}" />.
/// </summary>
/// <remarks>
///     A stream is a sequence of discrete firings.
///     Build the graph in a <see cref="Transaction.Run{T}(System.Func{T})" />,
///     thus the listener gets the first firing.
/// </remarks>
[PublicAPI]
public static class StreamExtensionMethods
{
    /// <summary>
    ///     Return a reference to this <see cref="Stream{T}" /> as a
    ///     <see cref="Stream{T}" />.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <returns>This stream.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    /// <remarks>
    ///     This does nothing at run time. It does for a stream what
    ///     <see cref="CellExtensionMethods.AsCell{T}(Cell{T})" /> does for a cell.
    /// </remarks>
    public static Stream<T> AsStream<T>(this Stream<T> stream)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        // This method exists so that the three names work on each plain type as they do on a
        // placeholder.
        return stream;
    }

    /// <summary>
    ///     Listen for events/firings on this stream. The listener from this call
    ///     listens while the caller keeps it. A call to
    ///     <see cref="IDisposable.Dispose" /> stops the listener, and the
    ///     listener also stops when a GC collects it. This is an OPERATIONAL mechanism
    ///     for interfacing between the world of I/O and FRP.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="handler">The handler to run with each value the stream fires.</param>
    /// <returns>
    ///     An <see cref="IListener" />. Keep it for as long as the handler must run.
    ///     A call to its <see cref="IDisposable.Dispose" /> stops the listener.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="handler" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         Make no assumption about the thread that calls the handler, and the
    ///         handler must not block. The handler must not call
    ///         <see cref="StreamSinkExtensionMethods.Send{T}" /> or
    ///         <see cref="CellSinkExtensionMethods.Send{T}" />. They throw an
    ///         exception, because this method is not for the definition of a new
    ///         primitive.
    ///     </para>
    ///     <para>
    ///         The listener from this call keeps the stream and the graph behind it in
    ///         memory. Only the caller keeps the listener in memory. Thus, keep the
    ///         listener in a field or in a <c>using</c> statement for as long as the
    ///         handler must run. Code that discards the listener compiles, and the
    ///         handler then stops with no message when a GC collects the listener.
    ///     </para>
    /// </remarks>
    public static IListener Listen<T>(this Stream<T> stream, Action<T> handler)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: handler, paramName: nameof(handler));

        return stream.ListenImpl(handler);
    }

    /// <summary>
    ///     Listens to a stream, and gives each value to the handler through the
    ///     post function.
    ///     The handler runs out of the transaction lock.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="post">
    ///     Puts an action in a queue that runs it after this call, such as the
    ///     <c>Post</c> of a dispatcher. It MUST NOT run the action and MUST NOT
    ///     wait for it, because SodaFlow calls it in the transaction.
    /// </param>
    /// <param name="handler">The handler to run with each value.</param>
    /// <returns>
    ///     An <see cref="IListener" />. Keep it for as long as the handler must run.
    ///     A call to its <see cref="IDisposable.Dispose" /> stops the listener.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="post" />, or
    ///     <paramref name="handler" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         Use this method for a handler that waits for a different thread, such
    ///         as a handler that must run on the UI thread. A handler of
    ///         <see cref="Listen{T}(Stream{T},Action{T})" /> runs in the
    ///         transaction, and the transaction holds a lock for the full process.
    ///         A wait there causes a deadlock with each transaction that the other
    ///         thread opens.
    ///     </para>
    ///     <para>
    ///         SodaFlow calls <paramref name="post" /> in the transaction. Thus, the
    ///         queue gets the values in the sequence of the transactions, also from
    ///         different threads. Where the queue runs the action with no transaction
    ///         open, the handler can send to a sink.
    ///     </para>
    ///     <para>
    ///         SodaFlow calls <paramref name="post" /> only when the transaction
    ///         commits.
    ///     </para>
    ///     <para>
    ///         After <see cref="IDisposable.Dispose" /> returns on the thread that
    ///         runs the queue, the handler does not run again. A value in the queue
    ///         at that time does not get to the handler.
    ///     </para>
    ///     <para>
    ///         The listener keeps the stream and the graph behind it in memory, as
    ///         <see cref="Listen{T}(Stream{T},Action{T})" /> does. Only the caller
    ///         keeps the listener in memory.
    ///     </para>
    /// </remarks>
    public static IListener ListenOn<T>(this Stream<T> stream, Action<Action> post, Action<T> handler) =>
        PostedListener.ListenOnImpl(stream: stream, post: post, handler: handler);

    /// <summary>
    ///     Handle the first event on this stream and then automatically unregister.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="handler">
    ///     The handler to run with the first value this stream
    ///     fires.
    /// </param>
    /// <returns>
    ///     An <see cref="IListener" />. A call to its
    ///     <see cref="IDisposable.Dispose" /> stops the listener
    ///     before that first event arrives.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="handler" /> is null.
    /// </exception>
    /// <remarks>
    ///     The listener from this call is the only thing that keeps the handler in
    ///     memory. Keep it until that first event arrives. Code that discards it
    ///     compiles, and the handler then runs or does not run, which is dependent on
    ///     the moment the GC collects.
    ///     Use <see cref="ListenOnceAsync{T}(Stream{T})" /> where the caller cannot
    ///     keep a listener.
    /// </remarks>
    public static IListener ListenOnce<T>(this Stream<T> stream, Action<T> handler)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: handler, paramName: nameof(handler));

        return stream.ListenOnceImpl(handler);
    }

    /// <summary>
    ///     Handle the first event on this stream and then automatically unregister.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <returns>A task that completes at the next firing of this stream.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         The caller keeps no listener. While the task waits, each source that
    ///         can fire this stream keeps the wait in memory. When a GC collects each
    ///         of those sources, it collects the wait also, and the task does not
    ///         complete.
    ///     </para>
    /// </remarks>
    public static Task<T> ListenOnceAsync<T>(this Stream<T> stream)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        return stream.ListenOnceAsync(CancellationToken.None);
    }

    /// <summary>
    ///     Handle the first event on this stream and then automatically unregister.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="token">The cancellation token.</param>
    /// <returns>A task that completes at the next firing of this stream.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         The task gets the value when the transaction of the firing commits.
    ///         Thus, the value is always from a transaction that committed.
    ///     </para>
    ///     <para>
    ///         The caller keeps no listener. While the task waits, each source that
    ///         can fire this stream keeps the wait in memory. A token that can cancel
    ///         also keeps the wait and this stream in memory until the task completes.
    ///     </para>
    /// </remarks>
    public static Task<T> ListenOnceAsync<T>(this Stream<T> stream, CancellationToken token)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        TaskCompletionSource<T> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // The listener gives the outcome of the transaction of the firing: the value after a
        // commit, and the exception of a transaction that fails. See OnceWithOutcomeAction. The
        // task holds no listener, and the caller keeps none. Thus, the stream must root the
        // listener from the start, or the garbage collector can remove the wait.
        IRootableListener listener =
            stream.ListenOnceWithOutcomeRootableImpl(
                onCommitted: a => tcs.TrySetResult(a),
                onFailed: e => tcs.TrySetException(e));

        listener.Root();

        if (token.CanBeCanceled)
        {
            ListenOnceCancellation<T>.Register(listener: listener, tcs: tcs, token: token);
        }

        return tcs.Task;
    }

    // The cancellation of a ListenOnceAsync task. The canceled task carries the token of the
    // caller. Thus, a caller can find its own cancellation with the token of the exception. One
    // object holds each part, and the two callbacks are static. Thus, the delegates come from a
    // cache, and only a token that can cancel makes this object.
    private sealed class ListenOnceCancellation<T>
    {
        private readonly IRootableListener listener;
        private readonly TaskCompletionSource<T> tcs;
        private readonly CancellationToken token;

        // The registration holds this object, this object holds the listener, and the listener
        // holds the stream. Thus, the continuation removes the registration when the task
        // completes. Otherwise, a token that lives longer than the stream keeps the stream alive.
        // Register writes this field before the continuation starts, and only the continuation
        // reads it.
        private CancellationTokenRegistration registration;

        private ListenOnceCancellation(IRootableListener listener, TaskCompletionSource<T> tcs, CancellationToken token)
        {
            this.listener = listener;
            this.tcs = tcs;
            this.token = token;
        }

        public static void Register(IRootableListener listener, TaskCompletionSource<T> tcs, CancellationToken token)
        {
            ListenOnceCancellation<T> cancellation = new(listener: listener, tcs: tcs, token: token);

            cancellation.registration =
                token.Register(
                    callback: static state => ((ListenOnceCancellation<T>?)state)?.Cancel(),
                    state: cancellation);

            tcs.Task.ContinueWith(
                continuationAction: static (_, state) => ((ListenOnceCancellation<T>?)state)?.registration.Dispose(),
                state: cancellation,
                cancellationToken: CancellationToken.None,
                continuationOptions: TaskContinuationOptions.ExecuteSynchronously,
                scheduler: TaskScheduler.Default);
        }

        private void Cancel()
        {
            this.listener.Dispose();
            this.tcs.TrySetCanceled(this.token);
        }
    }

    /// <summary>
    ///     Transforms the values of a stream with the given function. The stream from
    ///     this call has the value of that function on the value of the input stream.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="TResult">The type of values fired by the returned stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="f">
    ///     Function to apply to change the values. It can make FRP logic or use
    ///     <see cref="CellExtensionMethods.Sample{T}(Cell{T})" />, in which case it is
    ///     equivalent to calling
    ///     <see cref="Snapshot{T, TResult}(Stream{T}, Cell{TResult})" /> on the cell.
    ///     Other than this, the function must be a pure function.
    /// </param>
    /// <returns>
    ///     A stream which fires values transformed by <paramref name="f" /> for each
    ///     value fired by this stream.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TResult> Map<T, TResult>(this Stream<T> stream, Func<T, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.MapImpl(f);
    }

    /// <summary>
    ///     Gives the stream as a stream of a base type of its values. This replaces
    ///     a map with a function that only converts a value to its base type.
    /// </summary>
    /// <typeparam name="TBase">
    ///     The type of values of the returned stream. For values of a reference type,
    ///     the compiler accepts a base type or the type itself. For values of a value
    ///     type, it accepts only the type itself.
    /// </typeparam>
    /// <param name="stream">The stream.</param>
    /// <returns>
    ///     A stream that fires the same values as <paramref name="stream" />, as
    ///     <typeparamref name="TBase" />.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream" /> is null.</exception>
    /// <remarks>
    ///     Widen to the type itself gives the same object.
    /// </remarks>
    public static Stream<TBase> Widen<TBase>(this IStream<TBase> stream)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        // A widen to a base type costs what a map costs, because it is a map. A widen to the type
        // itself costs nothing.
        return stream.WidenImpl();
    }

    /// <summary>
    ///     Transform the stream values to the specified constant value.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="TResult">
    ///     The type of the constant value fired by the returned
    ///     stream.
    /// </typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="value">
    ///     The constant value to return from this mapping.
    /// </param>
    /// <returns>
    ///     A stream which fires the constant value for each value fired by this
    ///     stream.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    public static Stream<TResult> MapTo<T, TResult>(this Stream<T> stream, TResult value)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        return stream.MapToImpl(value);
    }

    /// <summary>
    ///     Makes a cell with the given initial value, and the values of this stream
    ///     update it.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="initialValue">The initial value of the cell.</param>
    /// <returns>
    ///     A cell with the given initial value, which the values of this stream
    ///     update.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    /// <remarks>
    ///     There is an implicit interval. State updates from stream event firings do
    ///     not become available as the current value of the cell to
    ///     <see
    ///         cref="StreamExtensionMethods.Snapshot{T, T2, TResult}(Stream{T}, Cell{T2}, Func{T, T2, TResult})" />
    ///     until the next transaction. In different words,
    ///     <see
    ///         cref="StreamExtensionMethods.Snapshot{T, T2, TResult}(Stream{T}, Cell{T2}, Func{T, T2, TResult})" />
    ///     always sees the value of a cell as it was before any state changes from the
    ///     current transaction.
    /// </remarks>
    public static Cell<T> Hold<T>(this Stream<T> stream, T initialValue)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        return stream.HoldImpl(initialValue);
    }

    /// <summary>
    ///     Makes a cell with the given lazy initial value, and the values of this
    ///     stream update it.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="initialValue">
    ///     The lazy sample that gives the initial value of the cell.
    ///     <see cref="CellExtensionMethods.SampleLazy{T}" /> gives one, and so does
    ///     <see cref="LazySample.Defer{T}" />.
    /// </param>
    /// <returns>
    ///     A cell with the given lazy initial value, which the values of this
    ///     stream update.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="initialValue" /> is null.
    /// </exception>
    /// <remarks>
    ///     This works as <see cref="Hold{T}" /> does, and it also works with a
    ///     <see cref="LoopedCell{T}" /> before its loop closes. A hold that starts
    ///     from <see cref="CellExtensionMethods.SampleLazy{T}" /> of a cell starts
    ///     from the value that a hold from <see cref="CellExtensionMethods.Sample{T}" />
    ///     of that cell starts from.
    /// </remarks>
    public static Cell<T> HoldLazy<T>(this Stream<T> stream, LazySample<T> initialValue)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: initialValue, paramName: nameof(initialValue));

        return stream.HoldLazyImpl(initialValue);
    }

    /// <summary>
    ///     Gives a stream that fires the value of the cell at the moment of each
    ///     firing.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell">The cell to put together with this one.</param>
    /// <returns>
    ///     A stream that fires the value of the cell at the moment of each
    ///     firing.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="cell" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, TResult>(this Stream<T> stream, Cell<TResult> cell)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell, paramName: nameof(cell));

        return stream.SnapshotImpl(cell);
    }

    /// <summary>
    ///     Gives a stream that fires the value of the behavior at the moment of each
    ///     firing.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior">The behavior to put together with this one.</param>
    /// <returns>
    ///     A stream that fires the value of the behavior at the moment of each
    ///     firing.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="behavior" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, TResult>(this Stream<T> stream, Behavior<TResult> behavior)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));

        return stream.SnapshotImpl(behavior);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the value of the cell.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the cell.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell">The cell to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and cell value into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the value of the cell.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="cell" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, T1, TResult>(this Stream<T> stream, Cell<T1> cell, Func<T, T1, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell, paramName: nameof(cell));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotImpl(behavior: cell, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the value of the behavior.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the behavior.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior">The behavior to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and behavior value into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the value of the behavior.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="behavior" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, T1, TResult>(
        this Stream<T> stream,
        Behavior<T1> behavior,
        Func<T, T1, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotImpl(behavior: behavior, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the values of the cells.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first cell.</typeparam>
    /// <typeparam name="T2">The type of the second cell.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell1">The first cell to put together with this one.</param>
    /// <param name="cell2">The second cell to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and cell values into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the values of the cells.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="cell1" />,
    ///     <paramref name="cell2" />, or <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, T1, T2, TResult>(
        this Stream<T> stream,
        Cell<T1> cell1,
        Cell<T2> cell2,
        Func<T, T1, T2, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell1, paramName: nameof(cell1));
        ThrowHelper.ThrowIfNull(argument: cell2, paramName: nameof(cell2));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotImpl(firstBehavior: cell1, secondBehavior: cell2, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the values of the behaviors.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first behavior.</typeparam>
    /// <typeparam name="T2">The type of the second behavior.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior1">The first behavior to put together with this one.</param>
    /// <param name="behavior2">The second behavior to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and behavior values into
    ///     a return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the values of the behaviors.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="behavior1" />,
    ///     <paramref name="behavior2" />, or <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, T1, T2, TResult>(
        this Stream<T> stream,
        Behavior<T1> behavior1,
        Behavior<T2> behavior2,
        Func<T, T1, T2, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior1, paramName: nameof(behavior1));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotImpl(firstBehavior: behavior1, secondBehavior: behavior2, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the values of the cells.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first cell.</typeparam>
    /// <typeparam name="T2">The type of the second cell.</typeparam>
    /// <typeparam name="T3">The type of the third cell.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell1">The first cell to put together with this one.</param>
    /// <param name="cell2">The second cell to put together with this one.</param>
    /// <param name="cell3">The third cell to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and cell values into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the values of the cells.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="cell1" />,
    ///     <paramref name="cell2" />, <paramref name="cell3" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, T1, T2, T3, TResult>(
        this Stream<T> stream,
        Cell<T1> cell1,
        Cell<T2> cell2,
        Cell<T3> cell3,
        Func<T, T1, T2, T3, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell1, paramName: nameof(cell1));
        ThrowHelper.ThrowIfNull(argument: cell2, paramName: nameof(cell2));
        ThrowHelper.ThrowIfNull(argument: cell3, paramName: nameof(cell3));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotImpl(firstBehavior: cell1, secondBehavior: cell2, thirdBehavior: cell3, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the values of the behaviors.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first behavior.</typeparam>
    /// <typeparam name="T2">The type of the second behavior.</typeparam>
    /// <typeparam name="T3">The type of the third behavior.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior1">The first behavior to put together with this one.</param>
    /// <param name="behavior2">The second behavior to put together with this one.</param>
    /// <param name="behavior3">The third behavior to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and behavior values into
    ///     a return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the values of the behaviors.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="behavior1" />,
    ///     <paramref name="behavior2" />, <paramref name="behavior3" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, T1, T2, T3, TResult>(
        this Stream<T> stream,
        Behavior<T1> behavior1,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Func<T, T1, T2, T3, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior1, paramName: nameof(behavior1));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotImpl(firstBehavior: behavior1, secondBehavior: behavior2, thirdBehavior: behavior3, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the values of the cells.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first cell.</typeparam>
    /// <typeparam name="T2">The type of the second cell.</typeparam>
    /// <typeparam name="T3">The type of the third cell.</typeparam>
    /// <typeparam name="T4">The type of the fourth cell.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell1">The first cell to put together with this one.</param>
    /// <param name="cell2">The second cell to put together with this one.</param>
    /// <param name="cell3">The third cell to put together with this one.</param>
    /// <param name="cell4">The fourth cell to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and cell values into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the values of the cells.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="cell1" />,
    ///     <paramref name="cell2" />, <paramref name="cell3" />,
    ///     <paramref name="cell4" />, or <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, T1, T2, T3, T4, TResult>(
        this Stream<T> stream,
        Cell<T1> cell1,
        Cell<T2> cell2,
        Cell<T3> cell3,
        Cell<T4> cell4,
        Func<T, T1, T2, T3, T4, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell1, paramName: nameof(cell1));
        ThrowHelper.ThrowIfNull(argument: cell2, paramName: nameof(cell2));
        ThrowHelper.ThrowIfNull(argument: cell3, paramName: nameof(cell3));
        ThrowHelper.ThrowIfNull(argument: cell4, paramName: nameof(cell4));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotImpl(
            firstBehavior: cell1,
            secondBehavior: cell2,
            thirdBehavior: cell3,
            fourthBehavior: cell4,
            f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the values of the behaviors.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first behavior.</typeparam>
    /// <typeparam name="T2">The type of the second behavior.</typeparam>
    /// <typeparam name="T3">The type of the third behavior.</typeparam>
    /// <typeparam name="T4">The type of the fourth behavior.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior1">The first behavior to put together with this one.</param>
    /// <param name="behavior2">The second behavior to put together with this one.</param>
    /// <param name="behavior3">The third behavior to put together with this one.</param>
    /// <param name="behavior4">The fourth behavior to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and behavior values into
    ///     a return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the values of the behaviors.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="behavior1" />,
    ///     <paramref name="behavior2" />, <paramref name="behavior3" />,
    ///     <paramref name="behavior4" />, or <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, T1, T2, T3, T4, TResult>(
        this Stream<T> stream,
        Behavior<T1> behavior1,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Behavior<T4> behavior4,
        Func<T, T1, T2, T3, T4, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior1, paramName: nameof(behavior1));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: behavior4, paramName: nameof(behavior4));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotImpl(
            firstBehavior: behavior1,
            secondBehavior: behavior2,
            thirdBehavior: behavior3,
            fourthBehavior: behavior4,
            f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the values of the cells.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first cell.</typeparam>
    /// <typeparam name="T2">The type of the second cell.</typeparam>
    /// <typeparam name="T3">The type of the third cell.</typeparam>
    /// <typeparam name="T4">The type of the fourth cell.</typeparam>
    /// <typeparam name="T5">The type of the fifth cell.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell1">The first cell to put together with this one.</param>
    /// <param name="cell2">The second cell to put together with this one.</param>
    /// <param name="cell3">The third cell to put together with this one.</param>
    /// <param name="cell4">The fourth cell to put together with this one.</param>
    /// <param name="cell5">The fifth cell to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and cell values into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the values of the cells.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="cell1" />,
    ///     <paramref name="cell2" />, <paramref name="cell3" />,
    ///     <paramref name="cell4" />, <paramref name="cell5" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, T1, T2, T3, T4, T5, TResult>(
        this Stream<T> stream,
        Cell<T1> cell1,
        Cell<T2> cell2,
        Cell<T3> cell3,
        Cell<T4> cell4,
        Cell<T5> cell5,
        Func<T, T1, T2, T3, T4, T5, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell1, paramName: nameof(cell1));
        ThrowHelper.ThrowIfNull(argument: cell2, paramName: nameof(cell2));
        ThrowHelper.ThrowIfNull(argument: cell3, paramName: nameof(cell3));
        ThrowHelper.ThrowIfNull(argument: cell4, paramName: nameof(cell4));
        ThrowHelper.ThrowIfNull(argument: cell5, paramName: nameof(cell5));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotImpl(
            firstBehavior: cell1,
            secondBehavior: cell2,
            thirdBehavior: cell3,
            fourthBehavior: cell4,
            fifthBehavior: cell5,
            f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the values of the behaviors.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first behavior.</typeparam>
    /// <typeparam name="T2">The type of the second behavior.</typeparam>
    /// <typeparam name="T3">The type of the third behavior.</typeparam>
    /// <typeparam name="T4">The type of the fourth behavior.</typeparam>
    /// <typeparam name="T5">The type of the fifth behavior.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior1">The first behavior to put together with this one.</param>
    /// <param name="behavior2">The second behavior to put together with this one.</param>
    /// <param name="behavior3">The third behavior to put together with this one.</param>
    /// <param name="behavior4">The fourth behavior to put together with this one.</param>
    /// <param name="behavior5">The fifth behavior to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and behavior values into
    ///     a return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the values of the behaviors.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="behavior1" />,
    ///     <paramref name="behavior2" />, <paramref name="behavior3" />,
    ///     <paramref name="behavior4" />, <paramref name="behavior5" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, T1, T2, T3, T4, T5, TResult>(
        this Stream<T> stream,
        Behavior<T1> behavior1,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Behavior<T4> behavior4,
        Behavior<T5> behavior5,
        Func<T, T1, T2, T3, T4, T5, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior1, paramName: nameof(behavior1));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: behavior4, paramName: nameof(behavior4));
        ThrowHelper.ThrowIfNull(argument: behavior5, paramName: nameof(behavior5));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotImpl(
            firstBehavior: behavior1,
            secondBehavior: behavior2,
            thirdBehavior: behavior3,
            fourthBehavior: behavior4,
            fifthBehavior: behavior5,
            f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the values of the cells.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first cell.</typeparam>
    /// <typeparam name="T2">The type of the second cell.</typeparam>
    /// <typeparam name="T3">The type of the third cell.</typeparam>
    /// <typeparam name="T4">The type of the fourth cell.</typeparam>
    /// <typeparam name="T5">The type of the fifth cell.</typeparam>
    /// <typeparam name="T6">The type of the sixth cell.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell1">The first cell to put together with this one.</param>
    /// <param name="cell2">The second cell to put together with this one.</param>
    /// <param name="cell3">The third cell to put together with this one.</param>
    /// <param name="cell4">The fourth cell to put together with this one.</param>
    /// <param name="cell5">The fifth cell to put together with this one.</param>
    /// <param name="cell6">The sixth cell to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and cell values into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the values of the cells.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="cell1" />,
    ///     <paramref name="cell2" />, <paramref name="cell3" />,
    ///     <paramref name="cell4" />, <paramref name="cell5" />,
    ///     <paramref name="cell6" />, or <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, T1, T2, T3, T4, T5, T6, TResult>(
        this Stream<T> stream,
        Cell<T1> cell1,
        Cell<T2> cell2,
        Cell<T3> cell3,
        Cell<T4> cell4,
        Cell<T5> cell5,
        Cell<T6> cell6,
        Func<T, T1, T2, T3, T4, T5, T6, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell1, paramName: nameof(cell1));
        ThrowHelper.ThrowIfNull(argument: cell2, paramName: nameof(cell2));
        ThrowHelper.ThrowIfNull(argument: cell3, paramName: nameof(cell3));
        ThrowHelper.ThrowIfNull(argument: cell4, paramName: nameof(cell4));
        ThrowHelper.ThrowIfNull(argument: cell5, paramName: nameof(cell5));
        ThrowHelper.ThrowIfNull(argument: cell6, paramName: nameof(cell6));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotImpl(
            firstBehavior: cell1,
            secondBehavior: cell2,
            thirdBehavior: cell3,
            fourthBehavior: cell4,
            fifthBehavior: cell5,
            sixthBehavior: cell6,
            f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the values of the behaviors.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first behavior.</typeparam>
    /// <typeparam name="T2">The type of the second behavior.</typeparam>
    /// <typeparam name="T3">The type of the third behavior.</typeparam>
    /// <typeparam name="T4">The type of the fourth behavior.</typeparam>
    /// <typeparam name="T5">The type of the fifth behavior.</typeparam>
    /// <typeparam name="T6">The type of the sixth behavior.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior1">The first behavior to put together with this one.</param>
    /// <param name="behavior2">The second behavior to put together with this one.</param>
    /// <param name="behavior3">The third behavior to put together with this one.</param>
    /// <param name="behavior4">The fourth behavior to put together with this one.</param>
    /// <param name="behavior5">The fifth behavior to put together with this one.</param>
    /// <param name="behavior6">The sixth behavior to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and behavior values into
    ///     a return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the values of the behaviors.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="behavior1" />,
    ///     <paramref name="behavior2" />, <paramref name="behavior3" />,
    ///     <paramref name="behavior4" />, <paramref name="behavior5" />,
    ///     <paramref name="behavior6" />, or <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, T1, T2, T3, T4, T5, T6, TResult>(
        this Stream<T> stream,
        Behavior<T1> behavior1,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Behavior<T4> behavior4,
        Behavior<T5> behavior5,
        Behavior<T6> behavior6,
        Func<T, T1, T2, T3, T4, T5, T6, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior1, paramName: nameof(behavior1));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: behavior4, paramName: nameof(behavior4));
        ThrowHelper.ThrowIfNull(argument: behavior5, paramName: nameof(behavior5));
        ThrowHelper.ThrowIfNull(argument: behavior6, paramName: nameof(behavior6));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotImpl(firstBehavior: behavior1, secondBehavior: behavior2, thirdBehavior: behavior3, fourthBehavior: behavior4, fifthBehavior: behavior5, sixthBehavior: behavior6, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the values of the cells.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first cell.</typeparam>
    /// <typeparam name="T2">The type of the second cell.</typeparam>
    /// <typeparam name="T3">The type of the third cell.</typeparam>
    /// <typeparam name="T4">The type of the fourth cell.</typeparam>
    /// <typeparam name="T5">The type of the fifth cell.</typeparam>
    /// <typeparam name="T6">The type of the sixth cell.</typeparam>
    /// <typeparam name="T7">The type of the seventh cell.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell1">The first cell to put together with this one.</param>
    /// <param name="cell2">The second cell to put together with this one.</param>
    /// <param name="cell3">The third cell to put together with this one.</param>
    /// <param name="cell4">The fourth cell to put together with this one.</param>
    /// <param name="cell5">The fifth cell to put together with this one.</param>
    /// <param name="cell6">The sixth cell to put together with this one.</param>
    /// <param name="cell7">The seventh cell to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and cell values into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the values of the cells.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="cell1" />,
    ///     <paramref name="cell2" />, <paramref name="cell3" />,
    ///     <paramref name="cell4" />, <paramref name="cell5" />,
    ///     <paramref name="cell6" />, <paramref name="cell7" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, T1, T2, T3, T4, T5, T6, T7, TResult>(
        this Stream<T> stream,
        Cell<T1> cell1,
        Cell<T2> cell2,
        Cell<T3> cell3,
        Cell<T4> cell4,
        Cell<T5> cell5,
        Cell<T6> cell6,
        Cell<T7> cell7,
        Func<T, T1, T2, T3, T4, T5, T6, T7, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell1, paramName: nameof(cell1));
        ThrowHelper.ThrowIfNull(argument: cell2, paramName: nameof(cell2));
        ThrowHelper.ThrowIfNull(argument: cell3, paramName: nameof(cell3));
        ThrowHelper.ThrowIfNull(argument: cell4, paramName: nameof(cell4));
        ThrowHelper.ThrowIfNull(argument: cell5, paramName: nameof(cell5));
        ThrowHelper.ThrowIfNull(argument: cell6, paramName: nameof(cell6));
        ThrowHelper.ThrowIfNull(argument: cell7, paramName: nameof(cell7));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotImpl(
            firstBehavior: cell1,
            secondBehavior: cell2,
            thirdBehavior: cell3,
            fourthBehavior: cell4,
            fifthBehavior: cell5,
            sixthBehavior: cell6,
            seventhBehavior: cell7,
            f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the values of the behaviors.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first behavior.</typeparam>
    /// <typeparam name="T2">The type of the second behavior.</typeparam>
    /// <typeparam name="T3">The type of the third behavior.</typeparam>
    /// <typeparam name="T4">The type of the fourth behavior.</typeparam>
    /// <typeparam name="T5">The type of the fifth behavior.</typeparam>
    /// <typeparam name="T6">The type of the sixth behavior.</typeparam>
    /// <typeparam name="T7">The type of the seventh behavior.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior1">The first behavior to put together with this one.</param>
    /// <param name="behavior2">The second behavior to put together with this one.</param>
    /// <param name="behavior3">The third behavior to put together with this one.</param>
    /// <param name="behavior4">The fourth behavior to put together with this one.</param>
    /// <param name="behavior5">The fifth behavior to put together with this one.</param>
    /// <param name="behavior6">The sixth behavior to put together with this one.</param>
    /// <param name="behavior7">The seventh behavior to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and behavior values into
    ///     a return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the values of the behaviors.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="behavior1" />,
    ///     <paramref name="behavior2" />, <paramref name="behavior3" />,
    ///     <paramref name="behavior4" />, <paramref name="behavior5" />,
    ///     <paramref name="behavior6" />, <paramref name="behavior7" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, T1, T2, T3, T4, T5, T6, T7, TResult>(
        this Stream<T> stream,
        Behavior<T1> behavior1,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Behavior<T4> behavior4,
        Behavior<T5> behavior5,
        Behavior<T6> behavior6,
        Behavior<T7> behavior7,
        Func<T, T1, T2, T3, T4, T5, T6, T7, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior1, paramName: nameof(behavior1));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: behavior4, paramName: nameof(behavior4));
        ThrowHelper.ThrowIfNull(argument: behavior5, paramName: nameof(behavior5));
        ThrowHelper.ThrowIfNull(argument: behavior6, paramName: nameof(behavior6));
        ThrowHelper.ThrowIfNull(argument: behavior7, paramName: nameof(behavior7));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotImpl(firstBehavior: behavior1, secondBehavior: behavior2, thirdBehavior: behavior3, fourthBehavior: behavior4, fifthBehavior: behavior5, sixthBehavior: behavior6, seventhBehavior: behavior7, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the values of the cells.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first cell.</typeparam>
    /// <typeparam name="T2">The type of the second cell.</typeparam>
    /// <typeparam name="T3">The type of the third cell.</typeparam>
    /// <typeparam name="T4">The type of the fourth cell.</typeparam>
    /// <typeparam name="T5">The type of the fifth cell.</typeparam>
    /// <typeparam name="T6">The type of the sixth cell.</typeparam>
    /// <typeparam name="T7">The type of the seventh cell.</typeparam>
    /// <typeparam name="T8">The type of the eighth cell.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell1">The first cell to put together with this one.</param>
    /// <param name="cell2">The second cell to put together with this one.</param>
    /// <param name="cell3">The third cell to put together with this one.</param>
    /// <param name="cell4">The fourth cell to put together with this one.</param>
    /// <param name="cell5">The fifth cell to put together with this one.</param>
    /// <param name="cell6">The sixth cell to put together with this one.</param>
    /// <param name="cell7">The seventh cell to put together with this one.</param>
    /// <param name="cell8">The eighth cell to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and cell values into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the values of the cells.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="cell1" />,
    ///     <paramref name="cell2" />, <paramref name="cell3" />,
    ///     <paramref name="cell4" />, <paramref name="cell5" />,
    ///     <paramref name="cell6" />, <paramref name="cell7" />,
    ///     <paramref name="cell8" />, or <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, T1, T2, T3, T4, T5, T6, T7, T8, TResult>(
        this Stream<T> stream,
        Cell<T1> cell1,
        Cell<T2> cell2,
        Cell<T3> cell3,
        Cell<T4> cell4,
        Cell<T5> cell5,
        Cell<T6> cell6,
        Cell<T7> cell7,
        Cell<T8> cell8,
        Func<T, T1, T2, T3, T4, T5, T6, T7, T8, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell1, paramName: nameof(cell1));
        ThrowHelper.ThrowIfNull(argument: cell2, paramName: nameof(cell2));
        ThrowHelper.ThrowIfNull(argument: cell3, paramName: nameof(cell3));
        ThrowHelper.ThrowIfNull(argument: cell4, paramName: nameof(cell4));
        ThrowHelper.ThrowIfNull(argument: cell5, paramName: nameof(cell5));
        ThrowHelper.ThrowIfNull(argument: cell6, paramName: nameof(cell6));
        ThrowHelper.ThrowIfNull(argument: cell7, paramName: nameof(cell7));
        ThrowHelper.ThrowIfNull(argument: cell8, paramName: nameof(cell8));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotImpl(firstBehavior: cell1, secondBehavior: cell2, thirdBehavior: cell3, fourthBehavior: cell4, fifthBehavior: cell5, sixthBehavior: cell6, seventhBehavior: cell7, eighthBehavior: cell8, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the values of the behaviors.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first behavior.</typeparam>
    /// <typeparam name="T2">The type of the second behavior.</typeparam>
    /// <typeparam name="T3">The type of the third behavior.</typeparam>
    /// <typeparam name="T4">The type of the fourth behavior.</typeparam>
    /// <typeparam name="T5">The type of the fifth behavior.</typeparam>
    /// <typeparam name="T6">The type of the sixth behavior.</typeparam>
    /// <typeparam name="T7">The type of the seventh behavior.</typeparam>
    /// <typeparam name="T8">The type of the eighth behavior.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior1">The first behavior to put together with this one.</param>
    /// <param name="behavior2">The second behavior to put together with this one.</param>
    /// <param name="behavior3">The third behavior to put together with this one.</param>
    /// <param name="behavior4">The fourth behavior to put together with this one.</param>
    /// <param name="behavior5">The fifth behavior to put together with this one.</param>
    /// <param name="behavior6">The sixth behavior to put together with this one.</param>
    /// <param name="behavior7">The seventh behavior to put together with this one.</param>
    /// <param name="behavior8">The eighth behavior to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and behavior values into
    ///     a return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the values of the behaviors.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="behavior1" />,
    ///     <paramref name="behavior2" />, <paramref name="behavior3" />,
    ///     <paramref name="behavior4" />, <paramref name="behavior5" />,
    ///     <paramref name="behavior6" />, <paramref name="behavior7" />,
    ///     <paramref name="behavior8" />, or <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TResult> Snapshot<T, T1, T2, T3, T4, T5, T6, T7, T8, TResult>(
        this Stream<T> stream,
        Behavior<T1> behavior1,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Behavior<T4> behavior4,
        Behavior<T5> behavior5,
        Behavior<T6> behavior6,
        Behavior<T7> behavior7,
        Behavior<T8> behavior8,
        Func<T, T1, T2, T3, T4, T5, T6, T7, T8, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior1, paramName: nameof(behavior1));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: behavior4, paramName: nameof(behavior4));
        ThrowHelper.ThrowIfNull(argument: behavior5, paramName: nameof(behavior5));
        ThrowHelper.ThrowIfNull(argument: behavior6, paramName: nameof(behavior6));
        ThrowHelper.ThrowIfNull(argument: behavior7, paramName: nameof(behavior7));
        ThrowHelper.ThrowIfNull(argument: behavior8, paramName: nameof(behavior8));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotImpl(firstBehavior: behavior1, secondBehavior: behavior2, thirdBehavior: behavior3, fourthBehavior: behavior4, fifthBehavior: behavior5, sixthBehavior: behavior6, seventhBehavior: behavior7, eighthBehavior: behavior8, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the latest value of the cell at the moment of
    ///     each firing.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell">The cell to put together with this one.</param>
    /// <returns>
    ///     A stream that fires the value of the cell at the end of the transaction of
    ///     each firing.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="cell" /> is null.
    /// </exception>
    /// <remarks>
    ///     <see cref="Snapshot{T, TResult}(Stream{T}, Cell{TResult})" /> gives the
    ///     value of the cell from before the transaction. This gives the new value if
    ///     the same transaction updates the cell, and the current value if it does
    ///     not. Only this stream causes the firing. An update of the cell alone does
    ///     not.
    ///     Unlike <see cref="Snapshot{T, TResult}(Stream{T}, Cell{TResult})" />, this
    ///     cannot close a loop.
    ///     Do not give a cell that the stream from this call updates in the same
    ///     transaction.
    ///     To get the latest values of more than one cell, give a cell from
    ///     <see
    ///         cref="CellExtensionMethods.Lift{T, T2, TResult}(Cell{T}, Cell{T2}, Func{T, T2, TResult})" />
    ///     .
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, TResult>(this Stream<T> stream, Cell<TResult> cell)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell, paramName: nameof(cell));

        return stream.SnapshotLatestImpl(cell);
    }

    /// <summary>
    ///     Gives a stream that fires the latest value of the behavior at the moment of
    ///     each firing.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior">The behavior to put together with this one.</param>
    /// <returns>
    ///     A stream that fires the value of the behavior at the end of the transaction
    ///     of each firing.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="behavior" /> is null.
    /// </exception>
    /// <remarks>
    ///     <see cref="Snapshot{T, TResult}(Stream{T}, Behavior{TResult})" /> gives the
    ///     value of the behavior from before the transaction. This gives the new value
    ///     if the same transaction updates the behavior, and the current value if it
    ///     does not. Only this stream causes the firing. An update of the behavior
    ///     alone does not.
    ///     Unlike <see cref="Snapshot{T, TResult}(Stream{T}, Behavior{TResult})" />,
    ///     this cannot close a loop. Do not give a behavior that the stream from this
    ///     call updates in the same transaction.
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, TResult>(this Stream<T> stream, Behavior<TResult> behavior)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));

        return stream.SnapshotLatestImpl(behavior);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the latest value of the cell.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the cell.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell">The cell to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and cell value into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the latest value of the cell.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="cell" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <see
    ///         cref="Snapshot{T, T1, TResult}(Stream{T}, Cell{T1}, Func{T, T1, TResult})" />
    ///     gives the value of the cell from before the transaction. This gives the new
    ///     value if the same transaction updates the cell, and the current value if it
    ///     does not. Only this stream causes the firing. An update of the cell alone
    ///     does not. For example, <c>c1.Values().SnapshotLatest(c2, f)</c> fires when
    ///     <c>c1</c> changes, with the value that <c>c2</c> has after the same
    ///     transaction.
    ///     Unlike
    ///     <see
    ///         cref="Snapshot{T, T1, TResult}(Stream{T}, Cell{T1}, Func{T, T1, TResult})" />
    ///     , this cannot close a loop. Do not give a cell that the stream from this
    ///     call updates in the same transaction.
    ///     Other overloads accept more than one cell. For more cells than they accept,
    ///     give a cell from
    ///     <see
    ///         cref="CellExtensionMethods.Lift{T, T2, TResult}(Cell{T}, Cell{T2}, Func{T, T2, TResult})" />
    ///     .
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, T1, TResult>(
        this Stream<T> stream,
        Cell<T1> cell,
        Func<T, T1, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell, paramName: nameof(cell));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotLatestImpl(behavior: cell, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the latest value of the behavior.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the behavior.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior">The behavior to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and behavior value into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the latest value of the behavior.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="behavior" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <see
    ///         cref="Snapshot{T, T1, TResult}(Stream{T}, Behavior{T1}, Func{T, T1, TResult})" />
    ///     gives the value of the behavior from before the transaction. This gives the
    ///     new value if the same transaction updates the behavior, and the current
    ///     value if it does not. Only this stream causes the firing. An update of the
    ///     behavior alone does not.
    ///     Unlike
    ///     <see
    ///         cref="Snapshot{T, T1, TResult}(Stream{T}, Behavior{T1}, Func{T, T1, TResult})" />
    ///     , this cannot close a loop. Do not give a behavior that the stream from
    ///     this call updates in the same transaction.
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, T1, TResult>(
        this Stream<T> stream,
        Behavior<T1> behavior,
        Func<T, T1, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotLatestImpl(behavior: behavior, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the latest values of the cells.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first cell.</typeparam>
    /// <typeparam name="T2">The type of the second cell.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell1">The first cell to put together with this one.</param>
    /// <param name="cell2">The second cell to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and cell values into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the latest values of the cells.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="cell1" />,
    ///     <paramref name="cell2" />, or <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <c>Snapshot</c> gives the values of the cells from before the transaction.
    ///     This gives the new value of each cell that the same transaction updates,
    ///     and the current value of each cell that it does not update. Only this
    ///     stream causes the firing. An update of the cells alone does not. This
    ///     cannot close a loop, as <c>Snapshot</c> can. Do not give a cell that the
    ///     stream from this call updates in the same transaction.
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, T1, T2, TResult>(
        this Stream<T> stream,
        Cell<T1> cell1,
        Cell<T2> cell2,
        Func<T, T1, T2, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell1, paramName: nameof(cell1));
        ThrowHelper.ThrowIfNull(argument: cell2, paramName: nameof(cell2));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotLatestImpl(firstBehavior: cell1, secondBehavior: cell2, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the latest values of the behaviors.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first behavior.</typeparam>
    /// <typeparam name="T2">The type of the second behavior.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior1">The first behavior to put together with this one.</param>
    /// <param name="behavior2">The second behavior to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and behavior values into
    ///     a return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the latest values of the behaviors.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="behavior1" />,
    ///     <paramref name="behavior2" />, or <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <c>Snapshot</c> gives the values of the behaviors from before the
    ///     transaction. This gives the new value of each behavior that the same
    ///     transaction updates, and the current value of each behavior that it does
    ///     not update. Only this stream causes the firing. An update of the behaviors
    ///     alone does not. This cannot close a loop, as <c>Snapshot</c> can. Do not
    ///     give a behavior that the stream from this call updates in the same
    ///     transaction.
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, T1, T2, TResult>(
        this Stream<T> stream,
        Behavior<T1> behavior1,
        Behavior<T2> behavior2,
        Func<T, T1, T2, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior1, paramName: nameof(behavior1));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotLatestImpl(firstBehavior: behavior1, secondBehavior: behavior2, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the latest values of the cells.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first cell.</typeparam>
    /// <typeparam name="T2">The type of the second cell.</typeparam>
    /// <typeparam name="T3">The type of the third cell.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell1">The first cell to put together with this one.</param>
    /// <param name="cell2">The second cell to put together with this one.</param>
    /// <param name="cell3">The third cell to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and cell values into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the latest values of the cells.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="cell1" />,
    ///     <paramref name="cell2" />, <paramref name="cell3" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <c>Snapshot</c> gives the values of the cells from before the transaction.
    ///     This gives the new value of each cell that the same transaction updates,
    ///     and the current value of each cell that it does not update. Only this
    ///     stream causes the firing. An update of the cells alone does not. This
    ///     cannot close a loop, as <c>Snapshot</c> can. Do not give a cell that the
    ///     stream from this call updates in the same transaction.
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, T1, T2, T3, TResult>(
        this Stream<T> stream,
        Cell<T1> cell1,
        Cell<T2> cell2,
        Cell<T3> cell3,
        Func<T, T1, T2, T3, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell1, paramName: nameof(cell1));
        ThrowHelper.ThrowIfNull(argument: cell2, paramName: nameof(cell2));
        ThrowHelper.ThrowIfNull(argument: cell3, paramName: nameof(cell3));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotLatestImpl(firstBehavior: cell1, secondBehavior: cell2, thirdBehavior: cell3, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the latest values of the behaviors.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first behavior.</typeparam>
    /// <typeparam name="T2">The type of the second behavior.</typeparam>
    /// <typeparam name="T3">The type of the third behavior.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior1">The first behavior to put together with this one.</param>
    /// <param name="behavior2">The second behavior to put together with this one.</param>
    /// <param name="behavior3">The third behavior to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and behavior values into
    ///     a return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the latest values of the behaviors.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="behavior1" />,
    ///     <paramref name="behavior2" />, <paramref name="behavior3" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <c>Snapshot</c> gives the values of the behaviors from before the
    ///     transaction. This gives the new value of each behavior that the same
    ///     transaction updates, and the current value of each behavior that it does
    ///     not update. Only this stream causes the firing. An update of the behaviors
    ///     alone does not. This cannot close a loop, as <c>Snapshot</c> can. Do not
    ///     give a behavior that the stream from this call updates in the same
    ///     transaction.
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, T1, T2, T3, TResult>(
        this Stream<T> stream,
        Behavior<T1> behavior1,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Func<T, T1, T2, T3, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior1, paramName: nameof(behavior1));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotLatestImpl(
            firstBehavior: behavior1,
            secondBehavior: behavior2,
            thirdBehavior: behavior3,
            f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the latest values of the cells.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first cell.</typeparam>
    /// <typeparam name="T2">The type of the second cell.</typeparam>
    /// <typeparam name="T3">The type of the third cell.</typeparam>
    /// <typeparam name="T4">The type of the fourth cell.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell1">The first cell to put together with this one.</param>
    /// <param name="cell2">The second cell to put together with this one.</param>
    /// <param name="cell3">The third cell to put together with this one.</param>
    /// <param name="cell4">The fourth cell to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and cell values into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the latest values of the cells.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="cell1" />,
    ///     <paramref name="cell2" />, <paramref name="cell3" />,
    ///     <paramref name="cell4" />, or <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <c>Snapshot</c> gives the values of the cells from before the transaction.
    ///     This gives the new value of each cell that the same transaction updates,
    ///     and the current value of each cell that it does not update. Only this
    ///     stream causes the firing. An update of the cells alone does not. This
    ///     cannot close a loop, as <c>Snapshot</c> can. Do not give a cell that the
    ///     stream from this call updates in the same transaction.
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, T1, T2, T3, T4, TResult>(
        this Stream<T> stream,
        Cell<T1> cell1,
        Cell<T2> cell2,
        Cell<T3> cell3,
        Cell<T4> cell4,
        Func<T, T1, T2, T3, T4, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell1, paramName: nameof(cell1));
        ThrowHelper.ThrowIfNull(argument: cell2, paramName: nameof(cell2));
        ThrowHelper.ThrowIfNull(argument: cell3, paramName: nameof(cell3));
        ThrowHelper.ThrowIfNull(argument: cell4, paramName: nameof(cell4));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotLatestImpl(
            firstBehavior: cell1,
            secondBehavior: cell2,
            thirdBehavior: cell3,
            fourthBehavior: cell4,
            f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the latest values of the behaviors.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first behavior.</typeparam>
    /// <typeparam name="T2">The type of the second behavior.</typeparam>
    /// <typeparam name="T3">The type of the third behavior.</typeparam>
    /// <typeparam name="T4">The type of the fourth behavior.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior1">The first behavior to put together with this one.</param>
    /// <param name="behavior2">The second behavior to put together with this one.</param>
    /// <param name="behavior3">The third behavior to put together with this one.</param>
    /// <param name="behavior4">The fourth behavior to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and behavior values into
    ///     a return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the latest values of the behaviors.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="behavior1" />,
    ///     <paramref name="behavior2" />, <paramref name="behavior3" />,
    ///     <paramref name="behavior4" />, or <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <c>Snapshot</c> gives the values of the behaviors from before the
    ///     transaction. This gives the new value of each behavior that the same
    ///     transaction updates, and the current value of each behavior that it does
    ///     not update. Only this stream causes the firing. An update of the behaviors
    ///     alone does not. This cannot close a loop, as <c>Snapshot</c> can. Do not
    ///     give a behavior that the stream from this call updates in the same
    ///     transaction.
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, T1, T2, T3, T4, TResult>(
        this Stream<T> stream,
        Behavior<T1> behavior1,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Behavior<T4> behavior4,
        Func<T, T1, T2, T3, T4, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior1, paramName: nameof(behavior1));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: behavior4, paramName: nameof(behavior4));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotLatestImpl(
            firstBehavior: behavior1,
            secondBehavior: behavior2,
            thirdBehavior: behavior3,
            fourthBehavior: behavior4,
            f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the latest values of the cells.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first cell.</typeparam>
    /// <typeparam name="T2">The type of the second cell.</typeparam>
    /// <typeparam name="T3">The type of the third cell.</typeparam>
    /// <typeparam name="T4">The type of the fourth cell.</typeparam>
    /// <typeparam name="T5">The type of the fifth cell.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell1">The first cell to put together with this one.</param>
    /// <param name="cell2">The second cell to put together with this one.</param>
    /// <param name="cell3">The third cell to put together with this one.</param>
    /// <param name="cell4">The fourth cell to put together with this one.</param>
    /// <param name="cell5">The fifth cell to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and cell values into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the latest values of the cells.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="cell1" />,
    ///     <paramref name="cell2" />, <paramref name="cell3" />,
    ///     <paramref name="cell4" />, <paramref name="cell5" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <c>Snapshot</c> gives the values of the cells from before the transaction.
    ///     This gives the new value of each cell that the same transaction updates,
    ///     and the current value of each cell that it does not update. Only this
    ///     stream causes the firing. An update of the cells alone does not. This
    ///     cannot close a loop, as <c>Snapshot</c> can. Do not give a cell that the
    ///     stream from this call updates in the same transaction.
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, T1, T2, T3, T4, T5, TResult>(
        this Stream<T> stream,
        Cell<T1> cell1,
        Cell<T2> cell2,
        Cell<T3> cell3,
        Cell<T4> cell4,
        Cell<T5> cell5,
        Func<T, T1, T2, T3, T4, T5, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell1, paramName: nameof(cell1));
        ThrowHelper.ThrowIfNull(argument: cell2, paramName: nameof(cell2));
        ThrowHelper.ThrowIfNull(argument: cell3, paramName: nameof(cell3));
        ThrowHelper.ThrowIfNull(argument: cell4, paramName: nameof(cell4));
        ThrowHelper.ThrowIfNull(argument: cell5, paramName: nameof(cell5));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotLatestImpl(
            firstBehavior: cell1,
            secondBehavior: cell2,
            thirdBehavior: cell3,
            fourthBehavior: cell4,
            fifthBehavior: cell5,
            f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the latest values of the behaviors.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first behavior.</typeparam>
    /// <typeparam name="T2">The type of the second behavior.</typeparam>
    /// <typeparam name="T3">The type of the third behavior.</typeparam>
    /// <typeparam name="T4">The type of the fourth behavior.</typeparam>
    /// <typeparam name="T5">The type of the fifth behavior.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior1">The first behavior to put together with this one.</param>
    /// <param name="behavior2">The second behavior to put together with this one.</param>
    /// <param name="behavior3">The third behavior to put together with this one.</param>
    /// <param name="behavior4">The fourth behavior to put together with this one.</param>
    /// <param name="behavior5">The fifth behavior to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and behavior values into
    ///     a return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the latest values of the behaviors.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="behavior1" />,
    ///     <paramref name="behavior2" />, <paramref name="behavior3" />,
    ///     <paramref name="behavior4" />, <paramref name="behavior5" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <c>Snapshot</c> gives the values of the behaviors from before the
    ///     transaction. This gives the new value of each behavior that the same
    ///     transaction updates, and the current value of each behavior that it does
    ///     not update. Only this stream causes the firing. An update of the behaviors
    ///     alone does not. This cannot close a loop, as <c>Snapshot</c> can. Do not
    ///     give a behavior that the stream from this call updates in the same
    ///     transaction.
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, T1, T2, T3, T4, T5, TResult>(
        this Stream<T> stream,
        Behavior<T1> behavior1,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Behavior<T4> behavior4,
        Behavior<T5> behavior5,
        Func<T, T1, T2, T3, T4, T5, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior1, paramName: nameof(behavior1));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: behavior4, paramName: nameof(behavior4));
        ThrowHelper.ThrowIfNull(argument: behavior5, paramName: nameof(behavior5));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotLatestImpl(firstBehavior: behavior1, secondBehavior: behavior2, thirdBehavior: behavior3, fourthBehavior: behavior4, fifthBehavior: behavior5, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the latest values of the cells.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first cell.</typeparam>
    /// <typeparam name="T2">The type of the second cell.</typeparam>
    /// <typeparam name="T3">The type of the third cell.</typeparam>
    /// <typeparam name="T4">The type of the fourth cell.</typeparam>
    /// <typeparam name="T5">The type of the fifth cell.</typeparam>
    /// <typeparam name="T6">The type of the sixth cell.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell1">The first cell to put together with this one.</param>
    /// <param name="cell2">The second cell to put together with this one.</param>
    /// <param name="cell3">The third cell to put together with this one.</param>
    /// <param name="cell4">The fourth cell to put together with this one.</param>
    /// <param name="cell5">The fifth cell to put together with this one.</param>
    /// <param name="cell6">The sixth cell to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and cell values into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the latest values of the cells.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="cell1" />,
    ///     <paramref name="cell2" />, <paramref name="cell3" />,
    ///     <paramref name="cell4" />, <paramref name="cell5" />,
    ///     <paramref name="cell6" />, or <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <c>Snapshot</c> gives the values of the cells from before the transaction.
    ///     This gives the new value of each cell that the same transaction updates,
    ///     and the current value of each cell that it does not update. Only this
    ///     stream causes the firing. An update of the cells alone does not. This
    ///     cannot close a loop, as <c>Snapshot</c> can. Do not give a cell that the
    ///     stream from this call updates in the same transaction.
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, T1, T2, T3, T4, T5, T6, TResult>(
        this Stream<T> stream,
        Cell<T1> cell1,
        Cell<T2> cell2,
        Cell<T3> cell3,
        Cell<T4> cell4,
        Cell<T5> cell5,
        Cell<T6> cell6,
        Func<T, T1, T2, T3, T4, T5, T6, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell1, paramName: nameof(cell1));
        ThrowHelper.ThrowIfNull(argument: cell2, paramName: nameof(cell2));
        ThrowHelper.ThrowIfNull(argument: cell3, paramName: nameof(cell3));
        ThrowHelper.ThrowIfNull(argument: cell4, paramName: nameof(cell4));
        ThrowHelper.ThrowIfNull(argument: cell5, paramName: nameof(cell5));
        ThrowHelper.ThrowIfNull(argument: cell6, paramName: nameof(cell6));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotLatestImpl(
            firstBehavior: cell1,
            secondBehavior: cell2,
            thirdBehavior: cell3,
            fourthBehavior: cell4,
            fifthBehavior: cell5,
            sixthBehavior: cell6,
            f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the latest values of the behaviors.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first behavior.</typeparam>
    /// <typeparam name="T2">The type of the second behavior.</typeparam>
    /// <typeparam name="T3">The type of the third behavior.</typeparam>
    /// <typeparam name="T4">The type of the fourth behavior.</typeparam>
    /// <typeparam name="T5">The type of the fifth behavior.</typeparam>
    /// <typeparam name="T6">The type of the sixth behavior.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior1">The first behavior to put together with this one.</param>
    /// <param name="behavior2">The second behavior to put together with this one.</param>
    /// <param name="behavior3">The third behavior to put together with this one.</param>
    /// <param name="behavior4">The fourth behavior to put together with this one.</param>
    /// <param name="behavior5">The fifth behavior to put together with this one.</param>
    /// <param name="behavior6">The sixth behavior to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and behavior values into
    ///     a return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the latest values of the behaviors.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="behavior1" />,
    ///     <paramref name="behavior2" />, <paramref name="behavior3" />,
    ///     <paramref name="behavior4" />, <paramref name="behavior5" />,
    ///     <paramref name="behavior6" />, or <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <c>Snapshot</c> gives the values of the behaviors from before the
    ///     transaction. This gives the new value of each behavior that the same
    ///     transaction updates, and the current value of each behavior that it does
    ///     not update. Only this stream causes the firing. An update of the behaviors
    ///     alone does not. This cannot close a loop, as <c>Snapshot</c> can. Do not
    ///     give a behavior that the stream from this call updates in the same
    ///     transaction.
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, T1, T2, T3, T4, T5, T6, TResult>(
        this Stream<T> stream,
        Behavior<T1> behavior1,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Behavior<T4> behavior4,
        Behavior<T5> behavior5,
        Behavior<T6> behavior6,
        Func<T, T1, T2, T3, T4, T5, T6, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior1, paramName: nameof(behavior1));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: behavior4, paramName: nameof(behavior4));
        ThrowHelper.ThrowIfNull(argument: behavior5, paramName: nameof(behavior5));
        ThrowHelper.ThrowIfNull(argument: behavior6, paramName: nameof(behavior6));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotLatestImpl(firstBehavior: behavior1, secondBehavior: behavior2, thirdBehavior: behavior3, fourthBehavior: behavior4, fifthBehavior: behavior5, sixthBehavior: behavior6, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the latest values of the cells.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first cell.</typeparam>
    /// <typeparam name="T2">The type of the second cell.</typeparam>
    /// <typeparam name="T3">The type of the third cell.</typeparam>
    /// <typeparam name="T4">The type of the fourth cell.</typeparam>
    /// <typeparam name="T5">The type of the fifth cell.</typeparam>
    /// <typeparam name="T6">The type of the sixth cell.</typeparam>
    /// <typeparam name="T7">The type of the seventh cell.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell1">The first cell to put together with this one.</param>
    /// <param name="cell2">The second cell to put together with this one.</param>
    /// <param name="cell3">The third cell to put together with this one.</param>
    /// <param name="cell4">The fourth cell to put together with this one.</param>
    /// <param name="cell5">The fifth cell to put together with this one.</param>
    /// <param name="cell6">The sixth cell to put together with this one.</param>
    /// <param name="cell7">The seventh cell to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and cell values into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the latest values of the cells.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="cell1" />,
    ///     <paramref name="cell2" />, <paramref name="cell3" />,
    ///     <paramref name="cell4" />, <paramref name="cell5" />,
    ///     <paramref name="cell6" />, <paramref name="cell7" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <c>Snapshot</c> gives the values of the cells from before the transaction.
    ///     This gives the new value of each cell that the same transaction updates,
    ///     and the current value of each cell that it does not update. Only this
    ///     stream causes the firing. An update of the cells alone does not. This
    ///     cannot close a loop, as <c>Snapshot</c> can. Do not give a cell that the
    ///     stream from this call updates in the same transaction.
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, T1, T2, T3, T4, T5, T6, T7, TResult>(
        this Stream<T> stream,
        Cell<T1> cell1,
        Cell<T2> cell2,
        Cell<T3> cell3,
        Cell<T4> cell4,
        Cell<T5> cell5,
        Cell<T6> cell6,
        Cell<T7> cell7,
        Func<T, T1, T2, T3, T4, T5, T6, T7, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell1, paramName: nameof(cell1));
        ThrowHelper.ThrowIfNull(argument: cell2, paramName: nameof(cell2));
        ThrowHelper.ThrowIfNull(argument: cell3, paramName: nameof(cell3));
        ThrowHelper.ThrowIfNull(argument: cell4, paramName: nameof(cell4));
        ThrowHelper.ThrowIfNull(argument: cell5, paramName: nameof(cell5));
        ThrowHelper.ThrowIfNull(argument: cell6, paramName: nameof(cell6));
        ThrowHelper.ThrowIfNull(argument: cell7, paramName: nameof(cell7));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotLatestImpl(firstBehavior: cell1, secondBehavior: cell2, thirdBehavior: cell3, fourthBehavior: cell4, fifthBehavior: cell5, sixthBehavior: cell6, seventhBehavior: cell7, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the latest values of the behaviors.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first behavior.</typeparam>
    /// <typeparam name="T2">The type of the second behavior.</typeparam>
    /// <typeparam name="T3">The type of the third behavior.</typeparam>
    /// <typeparam name="T4">The type of the fourth behavior.</typeparam>
    /// <typeparam name="T5">The type of the fifth behavior.</typeparam>
    /// <typeparam name="T6">The type of the sixth behavior.</typeparam>
    /// <typeparam name="T7">The type of the seventh behavior.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior1">The first behavior to put together with this one.</param>
    /// <param name="behavior2">The second behavior to put together with this one.</param>
    /// <param name="behavior3">The third behavior to put together with this one.</param>
    /// <param name="behavior4">The fourth behavior to put together with this one.</param>
    /// <param name="behavior5">The fifth behavior to put together with this one.</param>
    /// <param name="behavior6">The sixth behavior to put together with this one.</param>
    /// <param name="behavior7">The seventh behavior to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and behavior values into
    ///     a return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the latest values of the behaviors.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="behavior1" />,
    ///     <paramref name="behavior2" />, <paramref name="behavior3" />,
    ///     <paramref name="behavior4" />, <paramref name="behavior5" />,
    ///     <paramref name="behavior6" />, <paramref name="behavior7" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <c>Snapshot</c> gives the values of the behaviors from before the
    ///     transaction. This gives the new value of each behavior that the same
    ///     transaction updates, and the current value of each behavior that it does
    ///     not update. Only this stream causes the firing. An update of the behaviors
    ///     alone does not. This cannot close a loop, as <c>Snapshot</c> can. Do not
    ///     give a behavior that the stream from this call updates in the same
    ///     transaction.
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, T1, T2, T3, T4, T5, T6, T7, TResult>(
        this Stream<T> stream,
        Behavior<T1> behavior1,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Behavior<T4> behavior4,
        Behavior<T5> behavior5,
        Behavior<T6> behavior6,
        Behavior<T7> behavior7,
        Func<T, T1, T2, T3, T4, T5, T6, T7, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior1, paramName: nameof(behavior1));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: behavior4, paramName: nameof(behavior4));
        ThrowHelper.ThrowIfNull(argument: behavior5, paramName: nameof(behavior5));
        ThrowHelper.ThrowIfNull(argument: behavior6, paramName: nameof(behavior6));
        ThrowHelper.ThrowIfNull(argument: behavior7, paramName: nameof(behavior7));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotLatestImpl(firstBehavior: behavior1, secondBehavior: behavior2, thirdBehavior: behavior3, fourthBehavior: behavior4, fifthBehavior: behavior5, sixthBehavior: behavior6, seventhBehavior: behavior7, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the latest values of the cells.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first cell.</typeparam>
    /// <typeparam name="T2">The type of the second cell.</typeparam>
    /// <typeparam name="T3">The type of the third cell.</typeparam>
    /// <typeparam name="T4">The type of the fourth cell.</typeparam>
    /// <typeparam name="T5">The type of the fifth cell.</typeparam>
    /// <typeparam name="T6">The type of the sixth cell.</typeparam>
    /// <typeparam name="T7">The type of the seventh cell.</typeparam>
    /// <typeparam name="T8">The type of the eighth cell.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell1">The first cell to put together with this one.</param>
    /// <param name="cell2">The second cell to put together with this one.</param>
    /// <param name="cell3">The third cell to put together with this one.</param>
    /// <param name="cell4">The fourth cell to put together with this one.</param>
    /// <param name="cell5">The fifth cell to put together with this one.</param>
    /// <param name="cell6">The sixth cell to put together with this one.</param>
    /// <param name="cell7">The seventh cell to put together with this one.</param>
    /// <param name="cell8">The eighth cell to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and cell values into a
    ///     return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the latest values of the cells.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="cell1" />,
    ///     <paramref name="cell2" />, <paramref name="cell3" />,
    ///     <paramref name="cell4" />, <paramref name="cell5" />,
    ///     <paramref name="cell6" />, <paramref name="cell7" />,
    ///     <paramref name="cell8" />, or <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <c>Snapshot</c> gives the values of the cells from before the transaction.
    ///     This gives the new value of each cell that the same transaction updates,
    ///     and the current value of each cell that it does not update. Only this
    ///     stream causes the firing. An update of the cells alone does not. This
    ///     cannot close a loop, as <c>Snapshot</c> can. Do not give a cell that the
    ///     stream from this call updates in the same transaction.
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, T1, T2, T3, T4, T5, T6, T7, T8, TResult>(
        this Stream<T> stream,
        Cell<T1> cell1,
        Cell<T2> cell2,
        Cell<T3> cell3,
        Cell<T4> cell4,
        Cell<T5> cell5,
        Cell<T6> cell6,
        Cell<T7> cell7,
        Cell<T8> cell8,
        Func<T, T1, T2, T3, T4, T5, T6, T7, T8, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell1, paramName: nameof(cell1));
        ThrowHelper.ThrowIfNull(argument: cell2, paramName: nameof(cell2));
        ThrowHelper.ThrowIfNull(argument: cell3, paramName: nameof(cell3));
        ThrowHelper.ThrowIfNull(argument: cell4, paramName: nameof(cell4));
        ThrowHelper.ThrowIfNull(argument: cell5, paramName: nameof(cell5));
        ThrowHelper.ThrowIfNull(argument: cell6, paramName: nameof(cell6));
        ThrowHelper.ThrowIfNull(argument: cell7, paramName: nameof(cell7));
        ThrowHelper.ThrowIfNull(argument: cell8, paramName: nameof(cell8));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotLatestImpl(firstBehavior: cell1, secondBehavior: cell2, thirdBehavior: cell3, fourthBehavior: cell4, fifthBehavior: cell5, sixthBehavior: cell6, seventhBehavior: cell7, eighthBehavior: cell8, f: f);
    }

    /// <summary>
    ///     Gives a stream that fires the result of the given function on the fired
    ///     value and the latest values of the behaviors.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="T1">The type of the first behavior.</typeparam>
    /// <typeparam name="T2">The type of the second behavior.</typeparam>
    /// <typeparam name="T3">The type of the third behavior.</typeparam>
    /// <typeparam name="T4">The type of the fourth behavior.</typeparam>
    /// <typeparam name="T5">The type of the fifth behavior.</typeparam>
    /// <typeparam name="T6">The type of the sixth behavior.</typeparam>
    /// <typeparam name="T7">The type of the seventh behavior.</typeparam>
    /// <typeparam name="T8">The type of the eighth behavior.</typeparam>
    /// <typeparam name="TResult">The return type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior1">The first behavior to put together with this one.</param>
    /// <param name="behavior2">The second behavior to put together with this one.</param>
    /// <param name="behavior3">The third behavior to put together with this one.</param>
    /// <param name="behavior4">The fourth behavior to put together with this one.</param>
    /// <param name="behavior5">The fifth behavior to put together with this one.</param>
    /// <param name="behavior6">The sixth behavior to put together with this one.</param>
    /// <param name="behavior7">The seventh behavior to put together with this one.</param>
    /// <param name="behavior8">The eighth behavior to put together with this one.</param>
    /// <param name="f">
    ///     A function to change the stream value and behavior values into
    ///     a return value.
    /// </param>
    /// <returns>
    ///     A stream that fires the result of the given function on the fired value and
    ///     the latest values of the behaviors.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="behavior1" />,
    ///     <paramref name="behavior2" />, <paramref name="behavior3" />,
    ///     <paramref name="behavior4" />, <paramref name="behavior5" />,
    ///     <paramref name="behavior6" />, <paramref name="behavior7" />,
    ///     <paramref name="behavior8" />, or <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <c>Snapshot</c> gives the values of the behaviors from before the
    ///     transaction. This gives the new value of each behavior that the same
    ///     transaction updates, and the current value of each behavior that it does
    ///     not update. Only this stream causes the firing. An update of the behaviors
    ///     alone does not. This cannot close a loop, as <c>Snapshot</c> can. Do not
    ///     give a behavior that the stream from this call updates in the same
    ///     transaction.
    /// </remarks>
    public static Stream<TResult> SnapshotLatest<T, T1, T2, T3, T4, T5, T6, T7, T8, TResult>(
        this Stream<T> stream,
        Behavior<T1> behavior1,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Behavior<T4> behavior4,
        Behavior<T5> behavior5,
        Behavior<T6> behavior6,
        Behavior<T7> behavior7,
        Behavior<T8> behavior8,
        Func<T, T1, T2, T3, T4, T5, T6, T7, T8, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior1, paramName: nameof(behavior1));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: behavior4, paramName: nameof(behavior4));
        ThrowHelper.ThrowIfNull(argument: behavior5, paramName: nameof(behavior5));
        ThrowHelper.ThrowIfNull(argument: behavior6, paramName: nameof(behavior6));
        ThrowHelper.ThrowIfNull(argument: behavior7, paramName: nameof(behavior7));
        ThrowHelper.ThrowIfNull(argument: behavior8, paramName: nameof(behavior8));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.SnapshotLatestImpl(firstBehavior: behavior1, secondBehavior: behavior2, thirdBehavior: behavior3, fourthBehavior: behavior4, fifthBehavior: behavior5, sixthBehavior: behavior6, seventhBehavior: behavior7, eighthBehavior: behavior8, f: f);
    }

    /// <summary>
    ///     Merges this stream with a second stream and drops the value of the second
    ///     stream when they are simultaneous.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="stream2">The stream to merge with.</param>
    /// <returns>
    ///     A stream from a merge of this stream with a second stream. It drops the
    ///     value of the second stream when the two are simultaneous.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="stream2" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         Where two stream events are simultaneous, which means that the two are
    ///         in the same transaction, the event value from this stream has
    ///         precedence. The result drops the event value from
    ///         <paramref name="stream2" />. To specify a custom combining function, use
    ///         <see
    ///             cref="StreamExtensionMethods.Merge{T}(Stream{T}, Stream{T}, Func{T, T, T})" />
    ///         . s1.OrElse(s2) is equivalent to s1.Merge(s2, (l, r) =&gt; l).
    ///     </para>
    /// </remarks>
    public static Stream<T> OrElse<T>(this Stream<T> stream, Stream<T> stream2)
    {
        // This has the name OrElse and not Merge, to make it clear that a precaution is necessary,
        // because the result can drop a stream event.
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: stream2, paramName: nameof(stream2));

        return stream.OrElseImpl(stream2);
    }

    /// <summary>
    ///     Merges two streams of the same type into one. An event value on one input
    ///     goes to the stream from this call.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="stream2">The stream to merge this stream with.</param>
    /// <param name="f">
    ///     Function to put the values together. It can make FRP logic or use
    ///     <see cref="CellExtensionMethods.Sample{T}" />. Apart from this the function
    ///     must be pure.
    /// </param>
    /// <returns>
    ///     A stream which is the combination of event values from this stream and
    ///     stream <paramref name="stream2" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="stream2" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     The events are simultaneous when one event from this stream and one event
    ///     from <paramref name="stream2" /> occur in the same transaction. The given
    ///     function then puts the two together into one. Thus, the stream from this
    ///     call always has one event or none in each transaction. The event from this
    ///     stream goes to the left input of that function. The event from
    ///     <paramref name="stream2" /> goes to the right.
    /// </remarks>
    public static Stream<T> Merge<T>(this Stream<T> stream, Stream<T> stream2, Func<T, T, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: stream2, paramName: nameof(stream2));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.MergeImpl(stream: stream2, f: f);
    }

    /// <summary>
    ///     Merges this stream with a stream of a different type. The stream from this
    ///     call fires in each transaction in which one or more of the streams fire.
    /// </summary>
    /// <typeparam name="T">The type of this stream.</typeparam>
    /// <typeparam name="T2">The type of the second stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="stream2">The second stream to merge with this one.</param>
    /// <returns>
    ///     A stream of tuples with one element for each of the two streams, in the
    ///     sequence of the parameters. An element has the value of its stream if that
    ///     stream fired in the transaction, and no value if it did not.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="stream2" /> is null.
    /// </exception>
    /// <remarks>
    ///     One or more elements of each tuple have a value. No input has priority over
    ///     the other inputs. Thus, the sequence of the parameters changes only the
    ///     sequence of the elements.
    /// </remarks>
    public static Stream<(Maybe<T>, Maybe<T2>)> Merge<T, T2>(this Stream<T> stream, Stream<T2> stream2)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: stream2, paramName: nameof(stream2));

        return stream.MergeMaybesImpl(secondStream: stream2, f: static (m1, m2) => (ToMaybe(m1), ToMaybe(m2)));
    }

    /// <summary>
    ///     Merges this stream with two streams of other types. The stream from this
    ///     call fires in each transaction in which one or more of the three streams
    ///     fire.
    /// </summary>
    /// <typeparam name="T">The type of this stream.</typeparam>
    /// <typeparam name="T2">The type of the second stream.</typeparam>
    /// <typeparam name="T3">The type of the third stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="stream2">The second stream to merge with this one.</param>
    /// <param name="s3">The third stream to merge with this one.</param>
    /// <returns>
    ///     A stream of tuples with one element for each of the three streams, in the
    ///     sequence of the parameters. An element has the value of its stream if that
    ///     stream fired in the transaction, and no value if it did not.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="stream2" />, or
    ///     <paramref name="s3" /> is null.
    /// </exception>
    /// <remarks>
    ///     One or more elements of each tuple have a value. No input has priority over
    ///     the other inputs. Thus, the sequence of the parameters changes only the
    ///     sequence of the elements.
    /// </remarks>
    public static Stream<(Maybe<T>, Maybe<T2>, Maybe<T3>)> Merge<T, T2, T3>(
        this Stream<T> stream,
        Stream<T2> stream2,
        Stream<T3> s3)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: stream2, paramName: nameof(stream2));
        ThrowHelper.ThrowIfNull(argument: s3, paramName: nameof(s3));

        return stream.MergeMaybesImpl(
            secondStream: stream2,
            thirdStream: s3,
            f: static (m1, m2, m3) => (ToMaybe(m1), ToMaybe(m2), ToMaybe(m3)));
    }

    /// <summary>
    ///     Merges this stream with three streams of other types. The stream from this
    ///     call fires in each transaction in which one or more of the four streams
    ///     fire.
    /// </summary>
    /// <typeparam name="T">The type of this stream.</typeparam>
    /// <typeparam name="T2">The type of the second stream.</typeparam>
    /// <typeparam name="T3">The type of the third stream.</typeparam>
    /// <typeparam name="T4">The type of the fourth stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="stream2">The second stream to merge with this one.</param>
    /// <param name="s3">The third stream to merge with this one.</param>
    /// <param name="s4">The fourth stream to merge with this one.</param>
    /// <returns>
    ///     A stream of tuples with one element for each of the four streams, in the
    ///     sequence of the parameters. An element has the value of its stream if that
    ///     stream fired in the transaction, and no value if it did not.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="stream2" />,
    ///     <paramref name="s3" />, or <paramref name="s4" /> is null.
    /// </exception>
    /// <remarks>
    ///     One or more elements of each tuple have a value. No input has priority over
    ///     the other inputs. Thus, the sequence of the parameters changes only the
    ///     sequence of the elements.
    /// </remarks>
    public static Stream<(Maybe<T>, Maybe<T2>, Maybe<T3>, Maybe<T4>)> Merge<T, T2, T3, T4>(
        this Stream<T> stream,
        Stream<T2> stream2,
        Stream<T3> s3,
        Stream<T4> s4)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: stream2, paramName: nameof(stream2));
        ThrowHelper.ThrowIfNull(argument: s3, paramName: nameof(s3));
        ThrowHelper.ThrowIfNull(argument: s4, paramName: nameof(s4));

        return stream.MergeMaybesImpl(
            secondStream: stream2,
            thirdStream: s3,
            fourthStream: s4,
            f: static (m1, m2, m3, m4) => (ToMaybe(m1), ToMaybe(m2), ToMaybe(m3), ToMaybe(m4)));
    }

    /// <summary>
    ///     Merges this stream with four streams of other types. The stream from this
    ///     call fires in each transaction in which one or more of the five streams
    ///     fire.
    /// </summary>
    /// <typeparam name="T">The type of this stream.</typeparam>
    /// <typeparam name="T2">The type of the second stream.</typeparam>
    /// <typeparam name="T3">The type of the third stream.</typeparam>
    /// <typeparam name="T4">The type of the fourth stream.</typeparam>
    /// <typeparam name="T5">The type of the fifth stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="stream2">The second stream to merge with this one.</param>
    /// <param name="s3">The third stream to merge with this one.</param>
    /// <param name="s4">The fourth stream to merge with this one.</param>
    /// <param name="s5">The fifth stream to merge with this one.</param>
    /// <returns>
    ///     A stream of tuples with one element for each of the five streams, in the
    ///     sequence of the parameters. An element has the value of its stream if that
    ///     stream fired in the transaction, and no value if it did not.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="stream2" />,
    ///     <paramref name="s3" />, <paramref name="s4" />, or <paramref name="s5" />
    ///     is null.
    /// </exception>
    /// <remarks>
    ///     One or more elements of each tuple have a value. No input has priority over
    ///     the other inputs. Thus, the sequence of the parameters changes only the
    ///     sequence of the elements.
    /// </remarks>
    public static Stream<(Maybe<T>, Maybe<T2>, Maybe<T3>, Maybe<T4>, Maybe<T5>)> Merge<T, T2, T3, T4, T5>(
        this Stream<T> stream,
        Stream<T2> stream2,
        Stream<T3> s3,
        Stream<T4> s4,
        Stream<T5> s5)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: stream2, paramName: nameof(stream2));
        ThrowHelper.ThrowIfNull(argument: s3, paramName: nameof(s3));
        ThrowHelper.ThrowIfNull(argument: s4, paramName: nameof(s4));
        ThrowHelper.ThrowIfNull(argument: s5, paramName: nameof(s5));

        return stream.MergeMaybesImpl(
            secondStream: stream2,
            thirdStream: s3,
            fourthStream: s4,
            fifthStream: s5,
            f: static (m1, m2, m3, m4, m5) =>
                (ToMaybe(m1), ToMaybe(m2), ToMaybe(m3), ToMaybe(m4), ToMaybe(m5)));
    }

    /// <summary>
    ///     Merges this stream with five streams of other types. The stream from this
    ///     call fires in each transaction in which one or more of the six streams
    ///     fire.
    /// </summary>
    /// <typeparam name="T">The type of this stream.</typeparam>
    /// <typeparam name="T2">The type of the second stream.</typeparam>
    /// <typeparam name="T3">The type of the third stream.</typeparam>
    /// <typeparam name="T4">The type of the fourth stream.</typeparam>
    /// <typeparam name="T5">The type of the fifth stream.</typeparam>
    /// <typeparam name="T6">The type of the sixth stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="stream2">The second stream to merge with this one.</param>
    /// <param name="s3">The third stream to merge with this one.</param>
    /// <param name="s4">The fourth stream to merge with this one.</param>
    /// <param name="s5">The fifth stream to merge with this one.</param>
    /// <param name="s6">The sixth stream to merge with this one.</param>
    /// <returns>
    ///     A stream of tuples with one element for each of the six streams, in the
    ///     sequence of the parameters. An element has the value of its stream if that
    ///     stream fired in the transaction, and no value if it did not.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="stream2" />,
    ///     <paramref name="s3" />, <paramref name="s4" />, <paramref name="s5" />, or
    ///     <paramref name="s6" /> is null.
    /// </exception>
    /// <remarks>
    ///     One or more elements of each tuple have a value. No input has priority over
    ///     the other inputs. Thus, the sequence of the parameters changes only the
    ///     sequence of the elements.
    /// </remarks>
    public static Stream<(Maybe<T>, Maybe<T2>, Maybe<T3>, Maybe<T4>, Maybe<T5>, Maybe<T6>)>
        Merge<T, T2, T3, T4, T5, T6>(
            this Stream<T> stream,
            Stream<T2> stream2,
            Stream<T3> s3,
            Stream<T4> s4,
            Stream<T5> s5,
            Stream<T6> s6)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: stream2, paramName: nameof(stream2));
        ThrowHelper.ThrowIfNull(argument: s3, paramName: nameof(s3));
        ThrowHelper.ThrowIfNull(argument: s4, paramName: nameof(s4));
        ThrowHelper.ThrowIfNull(argument: s5, paramName: nameof(s5));
        ThrowHelper.ThrowIfNull(argument: s6, paramName: nameof(s6));

        return stream.MergeMaybesImpl(
            secondStream: stream2,
            thirdStream: s3,
            fourthStream: s4,
            fifthStream: s5,
            sixthStream: s6,
            f: static (m1, m2, m3, m4, m5, m6) =>
                (ToMaybe(m1), ToMaybe(m2), ToMaybe(m3), ToMaybe(m4), ToMaybe(m5), ToMaybe(m6)));
    }

    /// <summary>
    ///     Merges this stream with six streams of other types. The stream from this
    ///     call fires in each transaction in which one or more of the seven streams
    ///     fire.
    /// </summary>
    /// <typeparam name="T">The type of this stream.</typeparam>
    /// <typeparam name="T2">The type of the second stream.</typeparam>
    /// <typeparam name="T3">The type of the third stream.</typeparam>
    /// <typeparam name="T4">The type of the fourth stream.</typeparam>
    /// <typeparam name="T5">The type of the fifth stream.</typeparam>
    /// <typeparam name="T6">The type of the sixth stream.</typeparam>
    /// <typeparam name="T7">The type of the seventh stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="stream2">The second stream to merge with this one.</param>
    /// <param name="s3">The third stream to merge with this one.</param>
    /// <param name="s4">The fourth stream to merge with this one.</param>
    /// <param name="s5">The fifth stream to merge with this one.</param>
    /// <param name="s6">The sixth stream to merge with this one.</param>
    /// <param name="s7">The seventh stream to merge with this one.</param>
    /// <returns>
    ///     A stream of tuples with one element for each of the seven streams, in the
    ///     sequence of the parameters. An element has the value of its stream if that
    ///     stream fired in the transaction, and no value if it did not.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="stream2" />,
    ///     <paramref name="s3" />, <paramref name="s4" />, <paramref name="s5" />,
    ///     <paramref name="s6" />, or <paramref name="s7" /> is null.
    /// </exception>
    /// <remarks>
    ///     One or more elements of each tuple have a value. No input has priority over
    ///     the other inputs. Thus, the sequence of the parameters changes only the
    ///     sequence of the elements.
    /// </remarks>
    public static Stream<(Maybe<T>, Maybe<T2>, Maybe<T3>, Maybe<T4>, Maybe<T5>, Maybe<T6>, Maybe<T7>)>
        Merge<T, T2, T3, T4, T5, T6, T7>(
            this Stream<T> stream,
            Stream<T2> stream2,
            Stream<T3> s3,
            Stream<T4> s4,
            Stream<T5> s5,
            Stream<T6> s6,
            Stream<T7> s7)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: stream2, paramName: nameof(stream2));
        ThrowHelper.ThrowIfNull(argument: s3, paramName: nameof(s3));
        ThrowHelper.ThrowIfNull(argument: s4, paramName: nameof(s4));
        ThrowHelper.ThrowIfNull(argument: s5, paramName: nameof(s5));
        ThrowHelper.ThrowIfNull(argument: s6, paramName: nameof(s6));
        ThrowHelper.ThrowIfNull(argument: s7, paramName: nameof(s7));

        return stream.MergeMaybesImpl(
            secondStream: stream2,
            thirdStream: s3,
            fourthStream: s4,
            fifthStream: s5,
            sixthStream: s6,
            seventhStream: s7,
            f: static (m1, m2, m3, m4, m5, m6, m7) =>
                (ToMaybe(m1), ToMaybe(m2), ToMaybe(m3), ToMaybe(m4), ToMaybe(m5), ToMaybe(m6), ToMaybe(m7)));
    }

    /// <summary>
    ///     Merges this stream with seven streams of other types. The stream from this
    ///     call fires in each transaction in which one or more of the eight streams
    ///     fire.
    /// </summary>
    /// <typeparam name="T">The type of this stream.</typeparam>
    /// <typeparam name="T2">The type of the second stream.</typeparam>
    /// <typeparam name="T3">The type of the third stream.</typeparam>
    /// <typeparam name="T4">The type of the fourth stream.</typeparam>
    /// <typeparam name="T5">The type of the fifth stream.</typeparam>
    /// <typeparam name="T6">The type of the sixth stream.</typeparam>
    /// <typeparam name="T7">The type of the seventh stream.</typeparam>
    /// <typeparam name="T8">The type of the eighth stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="stream2">The second stream to merge with this one.</param>
    /// <param name="s3">The third stream to merge with this one.</param>
    /// <param name="s4">The fourth stream to merge with this one.</param>
    /// <param name="s5">The fifth stream to merge with this one.</param>
    /// <param name="s6">The sixth stream to merge with this one.</param>
    /// <param name="s7">The seventh stream to merge with this one.</param>
    /// <param name="s8">The eighth stream to merge with this one.</param>
    /// <returns>
    ///     A stream of tuples with one element for each of the eight streams, in the
    ///     sequence of the parameters. An element has the value of its stream if that
    ///     stream fired in the transaction, and no value if it did not.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="stream2" />,
    ///     <paramref name="s3" />, <paramref name="s4" />, <paramref name="s5" />,
    ///     <paramref name="s6" />, <paramref name="s7" />, or <paramref name="s8" />
    ///     is null.
    /// </exception>
    /// <remarks>
    ///     One or more elements of each tuple have a value. No input has priority over
    ///     the other inputs. Thus, the sequence of the parameters changes only the
    ///     sequence of the elements.
    /// </remarks>
    public static Stream<(Maybe<T>, Maybe<T2>, Maybe<T3>, Maybe<T4>, Maybe<T5>, Maybe<T6>, Maybe<T7>, Maybe<T8>)>
        Merge<T, T2, T3, T4, T5, T6, T7, T8>(
            this Stream<T> stream,
            Stream<T2> stream2,
            Stream<T3> s3,
            Stream<T4> s4,
            Stream<T5> s5,
            Stream<T6> s6,
            Stream<T7> s7,
            Stream<T8> s8)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: stream2, paramName: nameof(stream2));
        ThrowHelper.ThrowIfNull(argument: s3, paramName: nameof(s3));
        ThrowHelper.ThrowIfNull(argument: s4, paramName: nameof(s4));
        ThrowHelper.ThrowIfNull(argument: s5, paramName: nameof(s5));
        ThrowHelper.ThrowIfNull(argument: s6, paramName: nameof(s6));
        ThrowHelper.ThrowIfNull(argument: s7, paramName: nameof(s7));
        ThrowHelper.ThrowIfNull(argument: s8, paramName: nameof(s8));

        return stream.MergeMaybesImpl(
            secondStream: stream2,
            thirdStream: s3,
            fourthStream: s4,
            fifthStream: s5,
            sixthStream: s6,
            seventhStream: s7,
            eighthStream: s8,
            f: static (m1, m2, m3, m4, m5, m6, m7, m8) =>
            (
                ToMaybe(m1),
                ToMaybe(m2),
                ToMaybe(m3),
                ToMaybe(m4),
                ToMaybe(m5),
                ToMaybe(m6),
                ToMaybe(m7),
                ToMaybe(m8)));
    }

    private static Maybe<T> ToMaybe<T>(MaybeInternal<T> m) =>
        m.TryGetValue(out T value) ? Maybe.Some(value) : Maybe<T>.None;

    // HasValue and ValueOrDefault are public, and the JIT can inline each one. Thus, a call goes
    // through no delegate. Match calls a delegate, and SodaFlow.Functional does not show its
    // own TryGetValue to this assembly.
    private static MaybeInternal<T> ToMaybeInternal<T>(Maybe<T> m) =>
        m.HasValue()
            // ReSharper disable once NullableWarningSuppressionIsUsed - The value is null only when the Maybe holds no value, and this reads it only when it holds one.
            ? MaybeInternal.Some(m.ValueOrDefault()!)
            : MaybeInternal<T>.None;

    /// <summary>
    ///     Return a stream that only outputs events for which the predicate returns
    ///     <code>true</code>.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="predicate">The predicate used to filter the stream.</param>
    /// <returns>
    ///     A stream that only outputs events for which the predicate returns
    ///     <code>true</code>.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="predicate" /> is null.
    /// </exception>
    public static Stream<T> Filter<T>(this Stream<T> stream, Func<T, bool> predicate)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: predicate, paramName: nameof(predicate));

        return stream.FilterImpl(predicate);
    }

    /// <summary>
    ///     Return a stream that only outputs events from the input stream when the
    ///     specified cell's value is
    ///     <code>true</code>.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cell">The cell that acts as a gate.</param>
    /// <returns>
    ///     A stream that only outputs events from the input stream when the specified
    ///     cell's value is
    ///     <code>true</code>.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="cell" /> is null.
    /// </exception>
    public static Stream<T> Gate<T>(this Stream<T> stream, Cell<bool> cell)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: cell, paramName: nameof(cell));

        return stream.GateImpl(cell);
    }

    /// <summary>
    ///     Return a stream that only outputs events from the input stream when the
    ///     specified behavior's value is
    ///     <code>true</code>
    ///     .
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="behavior">The behavior that acts as a gate.</param>
    /// <returns>
    ///     A stream that only outputs events from the input stream when the specified
    ///     behavior's value is
    ///     <code>true</code>.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="behavior" /> is null.
    /// </exception>
    public static Stream<T> Gate<T>(this Stream<T> stream, Behavior<bool> behavior)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));

        return stream.GateImpl(behavior);
    }

    /// <summary>
    ///     Return a stream that sends only the events whose value is different from
    ///     the last value that it sent.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <returns>
    ///     A stream that sends only the events whose value is different from the
    ///     last value that it sent.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    public static Stream<T> Calm<T>(this Stream<T> stream)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        return stream.CalmImpl(EqualityComparer<T>.Default.Equals);
    }

    /// <summary>
    ///     Return a stream that sends only the events whose value is different from
    ///     the last value that it sent.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="comparer">
    ///     The equality comparer that gives true when two items are
    ///     equal.
    /// </param>
    /// <returns>
    ///     A stream that sends only the events whose value is different from the
    ///     last value that it sent.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="comparer" /> is null.
    /// </exception>
    public static Stream<T> Calm<T>(this Stream<T> stream, IEqualityComparer<T> comparer)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: comparer, paramName: nameof(comparer));

        return stream.CalmImpl(comparer.Equals);
    }

    /// <summary>
    ///     Return a stream that sends only the events whose value is different from
    ///     the last value that it sent.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="areEqual">The function that gives true when two items are equal.</param>
    /// <returns>
    ///     A stream that sends only the events whose value is different from the
    ///     last value that it sent.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="areEqual" /> is null.
    /// </exception>
    public static Stream<T> Calm<T>(this Stream<T> stream, Func<T, T, bool> areEqual)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: areEqual, paramName: nameof(areEqual));

        return stream.CalmImpl(areEqual);
    }

    /// <summary>
    ///     Transform a stream with a generalized state loop (a Mealy machine). This
    ///     calls the function with the input and the previous state, and the function
    ///     returns the new state and the output value.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="TState">The type of the state of the Mealy machine.</typeparam>
    /// <typeparam name="TReturn">The type of the return value.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="initialState">The initial state of the Mealy machine.</param>
    /// <param name="f">
    ///     Function to apply to update the state.  It can make FRP logic or use
    ///     <see cref="CellExtensionMethods.Sample{T}" />, and this is then equivalent
    ///     to snapshotting the cell with
    ///     <see cref="Snapshot{T, TReturn}(Stream{T}, Cell{TReturn})" />.  Apart from
    ///     this, the function must be pure.
    /// </param>
    /// <returns>
    ///     A stream resulting from the transformation of this stream by the Mealy
    ///     machine.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TReturn> Collect<T, TState, TReturn>(
        this Stream<T> stream,
        TState initialState,
        Func<T, TState, (TReturn ReturnValue, TState State)> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.CollectImpl(initialState: initialState, f: f);
    }

    /// <summary>
    ///     Transform a stream with a generalized state loop (a Mealy machine) using a
    ///     lazily evaluated initial state. This calls the function with the input and
    ///     the previous state, and the function returns the new state and the output
    ///     value.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="TState">The type of the state of the Mealy machine.</typeparam>
    /// <typeparam name="TReturn">The type of the return value.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="initialState">
    ///     The lazily evaluated initial state of the Mealy
    ///     machine.
    /// </param>
    /// <param name="f">
    ///     Function to apply to update the state.  It can make FRP logic or use
    ///     <see cref="CellExtensionMethods.Sample{T}" />, and this is then equivalent
    ///     to snapshotting the cell with
    ///     <see cref="Snapshot{T, TReturn}(Stream{T}, Cell{TReturn})" />.  Apart from
    ///     this, the function must be pure.
    /// </param>
    /// <returns>
    ///     A stream resulting from the transformation of this stream by the Mealy
    ///     machine.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="initialState" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    public static Stream<TReturn> CollectLazy<T, TState, TReturn>(
        this Stream<T> stream,
        LazySample<TState> initialState,
        Func<T, TState, (TReturn ReturnValue, TState State)> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: initialState, paramName: nameof(initialState));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.CollectLazyImpl(initialState: initialState, f: f);
    }

    /// <summary>
    ///     Accumulate on this stream, outputting the new state each time an event
    ///     fires.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="TReturn">The type of the accumulated state.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="initialState">The initial state.</param>
    /// <param name="f">
    ///     Function to apply to update the state.  It can make FRP logic or use
    ///     <see cref="CellExtensionMethods.Sample{T}" />, and this is then equivalent
    ///     to snapshotting the cell with
    ///     <see cref="Snapshot{T, TReturn}(Stream{T}, Cell{TReturn})" />.  Apart from
    ///     this, the function must be pure.
    /// </param>
    /// <returns>A cell holding the accumulated state of this stream.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="f" /> is null.
    /// </exception>
    public static Cell<TReturn> Accum<T, TReturn>(
        this Stream<T> stream,
        TReturn initialState,
        Func<T, TReturn, TReturn> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.AccumImpl(initialState: initialState, f: f);
    }

    /// <summary>
    ///     Accumulate on this stream, outputting the new state each time an event
    ///     fires using a lazily evaluated initial state.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="TReturn">The type of the accumulated state.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="initialState">The lazily evaluated initial state.</param>
    /// <param name="f">
    ///     Function to apply to update the state.  It can make FRP logic or use
    ///     <see cref="CellExtensionMethods.Sample{T}" />, and this is then equivalent
    ///     to snapshotting the cell with
    ///     <see cref="Snapshot{T, TReturn}(Stream{T}, Cell{TReturn})" />.  Apart from
    ///     this, the function must be pure.
    /// </param>
    /// <returns>A cell holding the accumulated state of this stream.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="initialState" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    public static Cell<TReturn> AccumLazy<T, TReturn>(
        this Stream<T> stream,
        LazySample<TReturn> initialState,
        Func<T, TReturn, TReturn> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: initialState, paramName: nameof(initialState));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.AccumLazyImpl(initialState: initialState, f: f);
    }

    /// <summary>
    ///     Return a stream that outputs only one value: the next event of the input
    ///     stream starting from the transaction of this call.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <returns>
    ///     A stream that outputs only one value: the next event of the input stream
    ///     starting from the transaction of this call.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    public static Stream<T> Once<T>(this Stream<T> stream)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        return stream.OnceImpl();
    }

    /// <summary>
    ///     Merges a collection of streams. When more than one of them fires in one
    ///     transaction, the result gives the value of the earliest stream in the
    ///     collection and drops the others.
    /// </summary>
    /// <param name="streams">
    ///     The collection of streams to merge, in order of preference.
    /// </param>
    /// <returns>
    ///     A stream that fires when a stream in the collection fires, at most one
    ///     time in each transaction, with the value of the earliest stream that
    ///     fires.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="streams" /> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    ///     <paramref name="streams" /> contains null.
    /// </exception>
    public static Stream<T> OrElse<T>(this IEnumerable<Stream<T>> streams)
    {
        ThrowHelper.ThrowIfNull(argument: streams, paramName: nameof(streams));

        return streams.OrElseImpl<T, Stream<T>>(paramName: nameof(streams));
    }

    /// <summary>
    ///     Merges a collection of streams of the same type into one. An event on each
    ///     input goes to the stream from this call.
    /// </summary>
    /// <param name="streams">The collection of streams to merge.</param>
    /// <param name="f">
    ///     Function to put the values together. It can make FRP logic or use
    ///     <see cref="CellExtensionMethods.Sample{T}" />. Apart from this the function
    ///     must be pure.
    /// </param>
    /// <returns>
    ///     A stream which is the combination of event values from the collection of
    ///     streams <paramref name="streams" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="streams" /> or <paramref name="f" /> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    ///     <paramref name="streams" /> contains null.
    /// </exception>
    /// <remarks>
    ///     The events are simultaneous when more than one stream has an event in the
    ///     same transaction. The given function then puts them together into one.
    ///     Thus, the stream from this call always has one event or none in each
    ///     transaction. The event from the stream earlier in the collection goes to
    ///     the left input of that function. The event from the stream after it goes to
    ///     the right.
    /// </remarks>
    public static Stream<T> Merge<T>(this IEnumerable<Stream<T>> streams, Func<T, T, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: streams, paramName: nameof(streams));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return streams.MergeImpl(f: f, paramName: nameof(streams));
    }

    /// <summary>
    ///     Merges a collection of streams of the same type, and keeps the value
    ///     of each stream that fires.
    /// </summary>
    /// <typeparam name="T">The type of the values of the streams.</typeparam>
    /// <param name="streams">The collection of streams to merge.</param>
    /// <returns>
    ///     A stream that fires one time in each transaction in which one or
    ///     more of the streams fire. The value is the list of their values, in
    ///     the order of <paramref name="streams" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="streams" /> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    ///     <paramref name="streams" /> contains null.
    /// </exception>
    /// <remarks>
    ///     To give each value a transaction of its own, give the result to
    ///     <see cref="Operational.Split{T, TCollection}(Stream{TCollection})" />.
    ///     For the streams of a collection that a cell holds, use
    ///     <see cref="CellExtensionMethods.MergeStreams{TItem, TEvent}" />. If you
    ///     must know which stream fired, or the types differ, use
    ///     <see cref="Merge{T, T2}(Stream{T}, Stream{T2})" />, which gives a
    ///     tuple for two to eight streams.
    /// </remarks>
    public static Stream<IReadOnlyList<T>> MergeToList<T>(this IEnumerable<Stream<T>> streams)
    {
        ThrowHelper.ThrowIfNull(argument: streams, paramName: nameof(streams));

        return streams.MergeToListImpl<T, Stream<T>>(paramName: nameof(streams));
    }

    /// <summary>
    ///     Return a stream that only outputs events that have values, removing the
    ///     <see cref="Maybe{T}" /> wrapper, and discarding <see cref="Maybe.None" />
    ///     values.
    /// </summary>
    /// <param name="stream">The stream of <see cref="Maybe{T}" /> values to filter.</param>
    /// <returns>
    ///     A stream that only outputs events that have values, removing the
    ///     <see cref="Maybe{T}" /> wrapper, and discarding <see cref="Maybe.None" />
    ///     values.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    public static Stream<T> FilterSome<T>(this Stream<Maybe<T>> stream)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        return stream.ChooseInternal(ToMaybeInternal);
    }

    /// <summary>
    ///     Transform the stream values with a function which can give no value, and
    ///     fire only the values it gives.
    /// </summary>
    /// <param name="stream">The stream to transform.</param>
    /// <param name="f">
    ///     Function to apply to each value. It can make FRP logic or use
    ///     <see cref="CellExtensionMethods.Sample{T}" />. Apart from this the function
    ///     must be pure.
    /// </param>
    /// <typeparam name="T">The type of the values fired by the stream to transform.</typeparam>
    /// <typeparam name="TResult">The type of the values fired by the returned stream.</typeparam>
    /// <returns>
    ///     A stream that fires the value from <paramref name="f" />, for each firing
    ///     of <paramref name="stream" /> that gives one. It does not fire for the other
    ///     firings.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     Maps and filters in one step. Use it for the usual condition where a test
    ///     of an event is the same work as the value that goes through. Examples are a
    ///     parse, a lookup, and a narrower type. This is <c>s.Map(f).FilterSome()</c>,
    ///     with the same transaction semantics.
    /// </remarks>
    public static Stream<TResult> Choose<T, TResult>(this Stream<T> stream, Func<T, Maybe<TResult>> f)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return stream.ChooseInternal<T, TResult>(value => ToMaybeInternal(f(value)));
    }

    /// <summary>
    ///     Gives one stream for each case of a stream of
    ///     <see cref="Either{T1, T2}" />.
    /// </summary>
    /// <typeparam name="T1">The type of the first case.</typeparam>
    /// <typeparam name="T2">The type of the second case.</typeparam>
    /// <param name="stream">The stream of values with two cases.</param>
    /// <returns>The streams of the values of each case, in the order of the cases.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    /// <remarks>
    ///     This is one
    ///     <see cref="Choose{T, TResult}(Stream{T}, Func{T, Maybe{TResult}})" />
    ///     for each case. Exactly one of the streams fires for each firing of
    ///     <paramref name="stream" />.
    /// </remarks>
    public static (Stream<T1> First, Stream<T2> Second) Partition<T1, T2>(
        this Stream<Either<T1, T2>> stream)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        return (
            First: stream.Choose(static either => either.TryGetFirst()),
            Second: stream.Choose(static either => either.TryGetSecond()));
    }

    /// <summary>
    ///     Gives one stream for each case of a stream of
    ///     <see cref="Either{T1, T2, T3}" />.
    /// </summary>
    /// <typeparam name="T1">The type of the first case.</typeparam>
    /// <typeparam name="T2">The type of the second case.</typeparam>
    /// <typeparam name="T3">The type of the third case.</typeparam>
    /// <param name="stream">The stream of values with three cases.</param>
    /// <returns>The streams of the values of each case, in the order of the cases.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    /// <remarks>
    ///     This is one
    ///     <see cref="Choose{T, TResult}(Stream{T}, Func{T, Maybe{TResult}})" />
    ///     for each case. Exactly one of the streams fires for each firing of
    ///     <paramref name="stream" />.
    /// </remarks>
    public static (Stream<T1> First, Stream<T2> Second, Stream<T3> Third) Partition<T1, T2, T3>(
        this Stream<Either<T1, T2, T3>> stream)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        return (
            First: stream.Choose(static either => either.TryGetFirst()),
            Second: stream.Choose(static either => either.TryGetSecond()),
            Third: stream.Choose(static either => either.TryGetThird()));
    }

    /// <summary>
    ///     Gives one stream for each case of a stream of
    ///     <see cref="Either{T1, T2, T3, T4}" />.
    /// </summary>
    /// <typeparam name="T1">The type of the first case.</typeparam>
    /// <typeparam name="T2">The type of the second case.</typeparam>
    /// <typeparam name="T3">The type of the third case.</typeparam>
    /// <typeparam name="T4">The type of the fourth case.</typeparam>
    /// <param name="stream">The stream of values with four cases.</param>
    /// <returns>The streams of the values of each case, in the order of the cases.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    /// <remarks>
    ///     This is one
    ///     <see cref="Choose{T, TResult}(Stream{T}, Func{T, Maybe{TResult}})" />
    ///     for each case. Exactly one of the streams fires for each firing of
    ///     <paramref name="stream" />.
    /// </remarks>
    public static (Stream<T1> First, Stream<T2> Second, Stream<T3> Third, Stream<T4> Fourth) Partition<T1, T2, T3, T4>(
        this Stream<Either<T1, T2, T3, T4>> stream)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        return (
            First: stream.Choose(static either => either.TryGetFirst()),
            Second: stream.Choose(static either => either.TryGetSecond()),
            Third: stream.Choose(static either => either.TryGetThird()),
            Fourth: stream.Choose(static either => either.TryGetFourth()));
    }

    /// <summary>
    ///     Gives one stream for each case of a stream of
    ///     <see cref="Either{T1, T2, T3, T4, T5}" />.
    /// </summary>
    /// <typeparam name="T1">The type of the first case.</typeparam>
    /// <typeparam name="T2">The type of the second case.</typeparam>
    /// <typeparam name="T3">The type of the third case.</typeparam>
    /// <typeparam name="T4">The type of the fourth case.</typeparam>
    /// <typeparam name="T5">The type of the fifth case.</typeparam>
    /// <param name="stream">The stream of values with five cases.</param>
    /// <returns>The streams of the values of each case, in the order of the cases.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    /// <remarks>
    ///     This is one
    ///     <see cref="Choose{T, TResult}(Stream{T}, Func{T, Maybe{TResult}})" />
    ///     for each case. Exactly one of the streams fires for each firing of
    ///     <paramref name="stream" />.
    /// </remarks>
    public static (
        Stream<T1> First,
        Stream<T2> Second,
        Stream<T3> Third,
        Stream<T4> Fourth,
        Stream<T5> Fifth) Partition<T1, T2, T3, T4, T5>(
        this Stream<Either<T1, T2, T3, T4, T5>> stream)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        return (
            First: stream.Choose(static either => either.TryGetFirst()),
            Second: stream.Choose(static either => either.TryGetSecond()),
            Third: stream.Choose(static either => either.TryGetThird()),
            Fourth: stream.Choose(static either => either.TryGetFourth()),
            Fifth: stream.Choose(static either => either.TryGetFifth()));
    }

    /// <summary>
    ///     Gives one stream for each case of a stream of
    ///     <see cref="Either{T1, T2, T3, T4, T5, T6}" />.
    /// </summary>
    /// <typeparam name="T1">The type of the first case.</typeparam>
    /// <typeparam name="T2">The type of the second case.</typeparam>
    /// <typeparam name="T3">The type of the third case.</typeparam>
    /// <typeparam name="T4">The type of the fourth case.</typeparam>
    /// <typeparam name="T5">The type of the fifth case.</typeparam>
    /// <typeparam name="T6">The type of the sixth case.</typeparam>
    /// <param name="stream">The stream of values with six cases.</param>
    /// <returns>The streams of the values of each case, in the order of the cases.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    /// <remarks>
    ///     This is one
    ///     <see cref="Choose{T, TResult}(Stream{T}, Func{T, Maybe{TResult}})" />
    ///     for each case. Exactly one of the streams fires for each firing of
    ///     <paramref name="stream" />.
    /// </remarks>
    public static (
        Stream<T1> First,
        Stream<T2> Second,
        Stream<T3> Third,
        Stream<T4> Fourth,
        Stream<T5> Fifth,
        Stream<T6> Sixth) Partition<T1, T2, T3, T4, T5, T6>(
        this Stream<Either<T1, T2, T3, T4, T5, T6>> stream)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        return (
            First: stream.Choose(static either => either.TryGetFirst()),
            Second: stream.Choose(static either => either.TryGetSecond()),
            Third: stream.Choose(static either => either.TryGetThird()),
            Fourth: stream.Choose(static either => either.TryGetFourth()),
            Fifth: stream.Choose(static either => either.TryGetFifth()),
            Sixth: stream.Choose(static either => either.TryGetSixth()));
    }

    /// <summary>
    ///     Gives one stream for each case of a stream of
    ///     <see cref="Either{T1, T2, T3, T4, T5, T6, T7}" />.
    /// </summary>
    /// <typeparam name="T1">The type of the first case.</typeparam>
    /// <typeparam name="T2">The type of the second case.</typeparam>
    /// <typeparam name="T3">The type of the third case.</typeparam>
    /// <typeparam name="T4">The type of the fourth case.</typeparam>
    /// <typeparam name="T5">The type of the fifth case.</typeparam>
    /// <typeparam name="T6">The type of the sixth case.</typeparam>
    /// <typeparam name="T7">The type of the seventh case.</typeparam>
    /// <param name="stream">The stream of values with seven cases.</param>
    /// <returns>The streams of the values of each case, in the order of the cases.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    /// <remarks>
    ///     This is one
    ///     <see cref="Choose{T, TResult}(Stream{T}, Func{T, Maybe{TResult}})" />
    ///     for each case. Exactly one of the streams fires for each firing of
    ///     <paramref name="stream" />.
    /// </remarks>
    public static (
        Stream<T1> First,
        Stream<T2> Second,
        Stream<T3> Third,
        Stream<T4> Fourth,
        Stream<T5> Fifth,
        Stream<T6> Sixth,
        Stream<T7> Seventh) Partition<T1, T2, T3, T4, T5, T6, T7>(
        this Stream<Either<T1, T2, T3, T4, T5, T6, T7>> stream)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        return (
            First: stream.Choose(static either => either.TryGetFirst()),
            Second: stream.Choose(static either => either.TryGetSecond()),
            Third: stream.Choose(static either => either.TryGetThird()),
            Fourth: stream.Choose(static either => either.TryGetFourth()),
            Fifth: stream.Choose(static either => either.TryGetFifth()),
            Sixth: stream.Choose(static either => either.TryGetSixth()),
            Seventh: stream.Choose(static either => either.TryGetSeventh()));
    }

    /// <summary>
    ///     Gives one stream for each case of a stream of
    ///     <see cref="Either{T1, T2, T3, T4, T5, T6, T7, T8}" />.
    /// </summary>
    /// <typeparam name="T1">The type of the first case.</typeparam>
    /// <typeparam name="T2">The type of the second case.</typeparam>
    /// <typeparam name="T3">The type of the third case.</typeparam>
    /// <typeparam name="T4">The type of the fourth case.</typeparam>
    /// <typeparam name="T5">The type of the fifth case.</typeparam>
    /// <typeparam name="T6">The type of the sixth case.</typeparam>
    /// <typeparam name="T7">The type of the seventh case.</typeparam>
    /// <typeparam name="T8">The type of the eighth case.</typeparam>
    /// <param name="stream">The stream of values with eight cases.</param>
    /// <returns>The streams of the values of each case, in the order of the cases.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    /// <remarks>
    ///     This is one
    ///     <see cref="Choose{T, TResult}(Stream{T}, Func{T, Maybe{TResult}})" />
    ///     for each case. Exactly one of the streams fires for each firing of
    ///     <paramref name="stream" />.
    /// </remarks>
    public static (
        Stream<T1> First,
        Stream<T2> Second,
        Stream<T3> Third,
        Stream<T4> Fourth,
        Stream<T5> Fifth,
        Stream<T6> Sixth,
        Stream<T7> Seventh,
        Stream<T8> Eighth) Partition<T1, T2, T3, T4, T5, T6, T7, T8>(
        this Stream<Either<T1, T2, T3, T4, T5, T6, T7, T8>> stream)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        return (
            First: stream.Choose(static either => either.TryGetFirst()),
            Second: stream.Choose(static either => either.TryGetSecond()),
            Third: stream.Choose(static either => either.TryGetThird()),
            Fourth: stream.Choose(static either => either.TryGetFourth()),
            Fifth: stream.Choose(static either => either.TryGetFifth()),
            Sixth: stream.Choose(static either => either.TryGetSixth()),
            Seventh: stream.Choose(static either => either.TryGetSeventh()),
            Eighth: stream.Choose(static either => either.TryGetEighth()));
    }

    /// <summary>
    ///     Fires the last value after a time with no other value. Each firing moves
    ///     the alarm out, thus a sequence of firings with no space between them gives
    ///     one value.
    /// </summary>
    /// <typeparam name="T">The type of the values fired by the stream.</typeparam>
    /// <typeparam name="TTime">
    ///     The type that the timer system uses for a point in
    ///     time.
    /// </typeparam>
    /// <param name="stream">The stream to debounce.</param>
    /// <param name="timers">The timer system that gives the clock and the alarms.</param>
    /// <param name="deadline">
    ///     The time to fire at, from the time of a firing. For a
    ///     <see cref="SystemClockTimerSystem" />, a quiet time of 300 milliseconds is
    ///     <c>static now =&gt; now.AddMilliseconds(300)</c>.
    /// </param>
    /// <returns>
    ///     A stream that fires the last value of <paramref name="stream" />, one time,
    ///     after a time with no other value.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="timers" />, or
    ///     <paramref name="deadline" /> is null.
    /// </exception>
    /// <remarks>
    ///     Each value that a quiet time follows fires one time, and the values before
    ///     it fire never.
    ///     A search box is the usual position for this: the text of each keystroke
    ///     goes in, and one search comes out.
    ///     <para>
    ///         The result is in a transaction of the alarm and never in the
    ///         transaction of a firing.
    ///         Thus, a graph that reads the two sees two instants.
    ///     </para>
    ///     <para>
    ///         This does not cancel work that started. Where each value starts an
    ///         operation, give a strategy to MapAsync that cancels the operation it
    ///         replaces, and debounce the input also. The first stops the requests
    ///         that no code wants, and the second stops the requests before they
    ///         start.
    ///     </para>
    ///     <para>
    ///         <paramref name="deadline" /> must give a time after the time that it
    ///         reads. An earlier time is a time that the clock went by, and it fires
    ///         at the next transaction.
    ///     </para>
    /// </remarks>
    public static Stream<T> Debounce<T, TTime>(
        this Stream<T> stream,
        ITimerSystem<TTime> timers,
        Func<TTime, TTime> deadline)
        where TTime : IComparable<TTime>
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: timers, paramName: nameof(timers));
        ThrowHelper.ThrowIfNull(argument: deadline, paramName: nameof(deadline));

        return stream.DebounceImpl(
            timeBehavior: timers.Time,
            at: timers.At,
            arm: now => Maybe.Some(deadline(now)),
            disarmed: Maybe<TTime>.None);
    }

    /// <summary>
    ///     Fires the last value after a quiet time with no other value. Each firing
    ///     moves the alarm out, thus a sequence of firings with no space between them
    ///     gives one value.
    /// </summary>
    /// <typeparam name="T">The type of the values fired by the stream.</typeparam>
    /// <param name="stream">The stream to debounce.</param>
    /// <param name="timers">
    ///     The timer system that gives the clock and the alarms, such as a
    ///     <see cref="UtcClockTimerSystem" />.
    /// </param>
    /// <param name="quietTime">
    ///     The time with no other value, after which the result fires the last value.
    /// </param>
    /// <returns>
    ///     A stream that fires the last value of <paramref name="stream" />, one time,
    ///     after <paramref name="quietTime" /> with no other value.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="timers" /> is null.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     <paramref name="quietTime" /> is negative.
    /// </exception>
    /// <remarks>
    ///     This is
    ///     <see cref="Debounce{T,TTime}(Stream{T}, ITimerSystem{TTime}, Func{TTime, TTime})" />
    ///     with a deadline of the time of the firing plus <paramref name="quietTime" />.
    ///     See that method for the transaction of the result. Use that method for a
    ///     deadline that is not a fixed time after the firing.
    /// </remarks>
    public static Stream<T> Debounce<T>(this Stream<T> stream, ITimerSystem<DateTime> timers, TimeSpan quietTime)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: timers, paramName: nameof(timers));

        if (quietTime < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(quietTime),
                actualValue: quietTime,
                message: "The quiet time cannot be negative.");
        }

        return stream.DebounceImpl(
            timeBehavior: timers.Time,
            at: timers.At,
            arm: now => Maybe.Some(now + quietTime),
            disarmed: Maybe<DateTime>.None);
    }

    /// <summary>
    ///     Fires the last value after a quiet time with no other value. Each firing
    ///     moves the alarm out, thus a sequence of firings with no space between them
    ///     gives one value.
    /// </summary>
    /// <typeparam name="T">The type of the values fired by the stream.</typeparam>
    /// <param name="stream">The stream to debounce.</param>
    /// <param name="timers">
    ///     The timer system that gives the clock and the alarms, such as a
    ///     <see cref="SecondsTimerSystem" />.
    /// </param>
    /// <param name="seconds">
    ///     The time with no other value, in seconds, after which the result fires the
    ///     last value.
    /// </param>
    /// <returns>
    ///     A stream that fires the last value of <paramref name="stream" />, one time,
    ///     after <paramref name="seconds" /> with no other value.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> or <paramref name="timers" /> is null.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     <paramref name="seconds" /> is negative, infinite, or not a number.
    /// </exception>
    /// <remarks>
    ///     This is
    ///     <see cref="Debounce{T,TTime}(Stream{T}, ITimerSystem{TTime}, Func{TTime, TTime})" />
    ///     with a deadline of the time of the firing plus <paramref name="seconds" />.
    ///     See that method for the transaction of the result. Use that method for a
    ///     deadline that is not a fixed time after the firing.
    /// </remarks>
    public static Stream<T> Debounce<T>(this Stream<T> stream, ITimerSystem<double> timers, double seconds)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: timers, paramName: nameof(timers));

        // A comparison with NaN is false, thus this test refuses NaN also.
        if (!(seconds >= 0.0) || double.IsInfinity(seconds))
        {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(seconds),
                actualValue: seconds,
                message: "The quiet time must be a finite number of seconds, zero or more.");
        }

        return stream.DebounceImpl(
            timeBehavior: timers.Time,
            at: timers.At,
            arm: now => Maybe.Some(now + seconds),
            disarmed: Maybe<double>.None);
    }
}
