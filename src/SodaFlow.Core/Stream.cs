using System;
using System.Collections.Generic;
using System.Threading;
using JetBrains.Annotations;

namespace SodaFlow;

internal static class StreamInternal
{
    internal static Stream<T> NeverImpl<T>() => new();
    internal static StreamSink<T> CreateSinkImpl<T>() => new();
    internal static StreamSink<T> CreateSinkImpl<T>(Func<T, T, T> coalesce) => new(coalesce);

    /// <summary>
    ///     Connects one input stream to a shared gate. Each firing of the input
    ///     fills the slot of <paramref name="capture" /> and then calls the gate.
    ///     Thus, the step that puts the inputs together reads the captured value,
    ///     and not the value of a behavior.
    /// </summary>
    /// <remarks>
    ///     LiftOutput, SnapshotLatestImpl, and MergeMaybesImpl use this. For a
    ///     behavior, give the stream of its updates.
    /// </remarks>
    internal static IListenerInternal Capture<TInput>(
        Stream<TInput> inputStream,
        OnceGate gate,
        TransactionInternal transaction,
        InputCapture<TInput> capture) =>
        inputStream.Listen(
            target: gate.Node,
            transaction: transaction,
            action: capture.Arm(gate),
            suppressEarlierFirings: false);

    /// <summary>
    ///     Calls an action with a value. The target of a link holds a delegate or
    ///     an <see cref="IStreamAction{T}" />, and this tests which.
    /// </summary>
    internal static void Fire<T>(object action, TransactionInternal transaction, T value)
    {
        if (action is IStreamAction<T> streamAction)
        {
            streamAction.Fire(transaction: transaction, value: value);
        }
        else
        {
            ((Action<TransactionInternal, T>)action)(arg1: transaction, arg2: value);
        }
    }
}

/// <summary>
///     A stream of discrete firings.
/// </summary>
/// <typeparam name="T">The type of values fired by the stream.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage - The type documents itself, and IStream<T> adds nothing to it.
public class Stream<T> : ILastAction, IStream<T>
{
    internal readonly IKeepListenersAlive KeepListenersAlive;
    internal readonly StreamNode<T> Node;

    // SodaFlow allocates the fields below on first use. It creates streams in large
    // numbers. One two-cell Lift builds approximately twenty streams. A stream that is only a
    // middle step in a chain does not send, does not receive a listener, and does not
    // receive a call to AttachListenerInternal. Thus, eager allocation of all three fields was
    // most of the cost to construct a stream.

    // The first attached listener sits in a field, because a stream in a chain has exactly one.
    // The list is for the second and later.
    // ReSharper disable once NotAccessedField.Local
    private IListenerInternal? attachedListener;

    // ReSharper disable once CollectionNeverQueried.Local
    private List<IListenerInternal>? attachedListeners;

    // SodaFlow caches this delegate with the firings. A method group conversion allocates a
    // new delegate each time, and Send gives this delegate to transaction.Last on the first firing of
    // each transaction.
    private List<T>? firings;

    internal Stream()
        : this(new KeepListenersAliveImplementation())
    {
    }

    internal Stream(IKeepListenersAlive keepListenersAlive)
    {
        this.KeepListenersAlive = keepListenersAlive;
        this.Node = new StreamNode<T>();
    }

    // The stream of the updates of a derived behavior, on the node that the inputs of the behavior
    // already link into. See IDerivation.
    internal Stream(IKeepListenersAlive keepListenersAlive, StreamNode<T> node)
    {
        this.KeepListenersAlive = keepListenersAlive;
        this.Node = node;
    }

    // SodaFlow creates this at the first read, as it does the other fields. It uses CompareExchange
    // and not a null test, because no other lock can stop more than one thread from creating this one.
    //
    // This field is not volatile. Cell.updates does the same lazy read and is volatile. There,
    // volatile makes the publication of an object with fields safe, because a reader must not
    // see the reference before the state of the object. This field holds an empty object with
    // no state, and the program uses it only as a monitor. Thus, a reader cannot see an
    // incomplete object. CompareExchange selects the winner, and all callers read that winner.
    //
    // Do not use this pattern for a field that holds state unless you add volatile. That makes
    // an explicit field necessary again, because you cannot make the backing field of the field
    // keyword volatile.
    private object AttachListenerLock
    {
        get
        {
            object? existing = field;

            if (existing != null)
            {
                return existing;
            }

            Interlocked.CompareExchange(
                location1: ref field,
                value: new object(),
                comparand: null);

            return field;
        }
    }

    // The handler goes behind one object, which is the action and the listener. Before, a
    // closure, a delegate, and a listener object stood between the node and the handler.
    internal IListenerInternal ListenImpl(Action<T> handler)
    {
        HandlerAction<T> action = new(handler);

        try
        {
            return this.Listen(target: Node<T>.Null, action: action);
        }
        catch
        {
            // The call threw, thus the caller has no listener to dispose. See StopTheLinkOfAFailedListen.
            StopTheLinkOfAFailedListen(action);

            throw;
        }
    }

    // A Listen that opened its transaction throws where the handler throws at a firing that the
    // call sends again, or where a posted handler throws after the commit. The caller then has no
    // listener, and the link must stop here. Otherwise, it stays until a garbage collection, and
    // each later send runs the handler again (B185). A Listen in an open transaction does not
    // throw for its handler, and its caller keeps the listener. A stop of a link that did not link
    // does nothing.
    internal static void StopTheLinkOfAFailedListen(IListener listener) => listener.Dispose();

    // For a caller that holds the transaction, such as a cell's Listen, which makes the value
    // stream and listens to it in one.
    internal IListenerInternal ListenImpl(TransactionInternal transaction, Action<T> handler) =>
        this.Listen(
            target: Node<T>.Null,
            transaction: transaction,
            action: new HandlerAction<T>(handler),
            suppressEarlierFirings: false);

    internal Stream<T> AttachListenerInternal(IListenerInternal listener)
    {
        lock (this.AttachListenerLock)
        {
            return this.UnsafeAttachListener(listener);
        }
    }

    internal IListener ListenOnceImpl(Action<T> handler) =>
        this.ListenOnce(
            listen: static (stream, transaction, action) =>
                stream.Listen(
                    target: Node<T>.Null,
                    transaction: transaction,
                    action: action,
                    suppressEarlierFirings: false),
            handler: handler);

    // The listener below gives the outcome of the transaction of the first firing. The task of
    // ListenOnceAsync needs it: a value only from a transaction that committed, and the exception
    // of a transaction that failed. See OnceWithOutcomeAction.
    internal IRootableListener ListenOnceWithOutcomeRootableImpl(Action<T> onCommitted, Action<Exception> onFailed) =>
        TransactionInternal.Apply(
            code: static IRootableListener (transaction, _, state) =>
            {
                OnceWithOutcomeAction<T> action = new(onCommitted: state.OnCommitted, onFailed: state.OnFailed);

                RootableListener listener =
                    new(
                        stream: state.Self,
                        listener: state.Self.Listen(
                            target: Node<T>.Null,
                            transaction: transaction,
                            action: action,
                            suppressEarlierFirings: false));

                action.Own(listener);

                return listener;
            },
            state: (Self: this, OnCommitted: onCommitted, OnFailed: onFailed));

    internal IRootableListener ListenOnceRootableImpl(Action<T> handler) =>
        this.ListenOnce<IRootableListener>(
            listen: static (stream, transaction, action) =>
                new RootableListener(
                    stream: stream,
                    listener: stream.Listen(
                        target: Node<T>.Null,
                        transaction: transaction,
                        action: action,
                        suppressEarlierFirings: false)),
            handler: handler);

    // The plain and the rootable one-shot listeners do the same thing with a different listener
    // type. The transaction holds the lock until the listener has a value. Thus, no firing on a
    // different thread and no firing that Listen sends again can find the listener without its
    // value. The listen function takes that transaction and does not open a nested one. A nested
    // transaction costs a closure and a delegate for each call.
    private TListener ListenOnce<TListener>(
        Func<Stream<T>, TransactionInternal, Action<TransactionInternal, T>, TListener> listen,
        Action<T> handler)
        where TListener : class, IListener =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.ListenOnce(transaction: transaction, listen: state.Listen, handler: state.Handler),
            state: (Self: this, Listen: listen, Handler: handler));

    private TListener ListenOnce<TListener>(
        TransactionInternal transaction,
        Func<Stream<T>, TransactionInternal, Action<TransactionInternal, T>, TListener> listen,
        Action<T> handler)
        where TListener : class, IListener
    {
        TListener? listener = null;

        TListener listenerToReturn =
            listen(
                arg1: this,
                arg2: transaction,
                arg3: (_, a) =>
                {
                    // The first firing stops the listener. A stopped link gets none of the firings
                    // that are in the queue or in the loop of Listen, thus no second value comes.
                    // A firing runs only after listen returns. Thus, listener has its value here.
                    // ReSharper disable once AccessToModifiedClosure - The assignment below
                    // gives listener its value after listen returns, and this closure must read
                    // the value it holds at the time the stream fires.
                    listener?.Dispose();
                    handler(a);
                });

        listener = listenerToReturn;
        return listenerToReturn;
    }

    // A static lambda with a state: no closure and no delegate for the call that each
    // single-input operator makes. See SendImpl in StreamSink.
    internal IListenerInternal Listen(Node target, Action<TransactionInternal, T> action) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Stream.Listen(
                    target: state.Target,
                    transaction: transaction,
                    action: state.Action,
                    suppressEarlierFirings: false),
            state: (Stream: this, Target: target, Action: action));

    internal IListenerInternal Listen(
        Node target,
        TransactionInternal transaction,
        Action<TransactionInternal, T> action,
        bool suppressEarlierFirings) =>
        new ListenerImplementation(
            stream: this,
            action: action,
            target: this.LinkAndReplay(
                target: target,
                transaction: transaction,
                action: action,
                suppressEarlierFirings: suppressEarlierFirings));

    /// <summary>
    ///     Links an operator's action, which is also the listener that the operator's
    ///     output attaches, and gives it back with its target set. The static lambda
    ///     with a state is as for a delegate.
    /// </summary>
    internal StreamAction<T> Listen(Node target, StreamAction<T> action) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Stream.Listen(
                    target: state.Target,
                    transaction: transaction,
                    action: state.Action,
                    suppressEarlierFirings: false),
            state: (Stream: this, Target: target, Action: action));

    internal StreamAction<T> Listen(
        Node target,
        TransactionInternal transaction,
        StreamAction<T> action,
        bool suppressEarlierFirings)
    {
        action.Linked(
            sourceStream: this,
            target: this.LinkAndReplay(
                target: target,
                transaction: transaction,
                action: action,
                suppressEarlierFirings: suppressEarlierFirings));

        return action;
    }

    /// <summary>
    ///     The same for an object that is not attached. A behavior is one: the node
    ///     reaches it through the target only. A map of a behavior is one, and keeps
    ///     the target as its weak view.
    /// </summary>
    internal Node<T>.Target Listen(
        Node target,
        TransactionInternal transaction,
        IStreamAction<T> action,
        bool suppressEarlierFirings) =>
        this.LinkAndReplay(
            target: target,
            transaction: transaction,
            action: action,
            suppressEarlierFirings: suppressEarlierFirings);

    private Node<T>.Target LinkAndReplay(
        Node target,
        TransactionInternal transaction,
        object action,
        bool suppressEarlierFirings)
    {
        Node<T>.Target nodeTarget = this.Node.Link(transaction: transaction, action: action, target: target);

        // Copy the firings only when the program will send them again. Before, the program
        // made this copy on each call to listen. That includes the most frequent
        // condition, a stream that did not fire in this transaction.
        if (!suppressEarlierFirings && this.firings is { Count: > 0 })
        {
            transaction.Prioritized(
                new ReplayEntry(target: target, action: action, link: nodeTarget, firings: [.. this.firings]));
        }

        return nodeTarget;
    }

    // Adds a link that a demand node removed back to this stream, with the same replay as a new
    // link.
    internal void RelinkAndReplay(TransactionInternal transaction, Node<T>.Target link, object action)
    {
        this.Node.Relink(transaction: transaction, t: link);

        if (this.firings is { Count: > 0 })
        {
            transaction.Prioritized(new ReplayEntry(target: link.Node, action: action, link: link, firings: [.. this.firings]));
        }
    }

    // Sends a new listener the values that this transaction sent before the listener came. This
    // removes the sequence dependency between send and listen. An entry and not a lambda:
    // the entry holds what the lambda captured, and it can tell the action of a discard.
    // The link is the link of the listener on this stream, which a stop marks. The router of the
    // per-key cells gives no link, because its listener is on a different stream, and a stop there
    // removes the route.
    private sealed class ReplayEntry(in Node target, in object action, in Node<T>.Target? link, in List<T> firings)
        : TransactionInternal.Entry(target)
    {
        private readonly object action = action;
        private readonly List<T> firings = firings;
        private readonly Node<T>.Target? link = link;

        public override void Execute(TransactionInternal transaction)
        {
            foreach (T a in this.firings)
            {
                // A listener that one of these values stops gets none of the values after it.
                if (this.link is { IsStopped: true })
                {
                    return;
                }

                transaction.InCallback++;

                try
                {
                    // A transaction must not change the internal parts of SodaFlow.
                    StreamInternal.Fire(action: this.action, transaction: transaction, value: a);
                }
                catch (Exception e) when (SwitchFailure.IsLoopNotDefined(e))
                {
                    // The action reads a loop that has no definition. See SendEntry.Execute.
                    this.link?.Unlisten();

                    return;
                }
                finally
                {
                    transaction.InCallback--;
                }
            }
        }

        public override void Discard(Exception cause)
        {
            if (this.link is not { IsStopped: true })
            {
                (this.action as IFailedFiringAction)?.FiringFailed(cause);
            }
        }
    }

    /// <summary>
    ///     Sends a new listener the first <paramref name="count" /> values that this
    ///     transaction sent, as a call to listen does for each value.
    /// </summary>
    /// <remarks>
    ///     This is for a listener that links to a different stream than the stream
    ///     that sends its values. The router of the per-key cells of a collection is
    ///     one: it sends each change to the cells of the keys that the change names.
    ///     The count is the number of values that the router sent. A value that the
    ///     router sends after this call goes to the new listener from the router.
    /// </remarks>
    internal void ReplayEarlierFirings(TransactionInternal transaction, Node target, IStreamAction<T> action, int count)
    {
        if (count > 0 && this.firings is { Count: > 0 } current)
        {
            transaction.Prioritized(
                new ReplayEntry(
                    target: target,
                    action: action,
                    link: null,
                    firings: current.GetRange(index: 0, count: Math.Min(val1: count, val2: current.Count))));
        }
    }

    // Links the action of an operator to this stream, and attaches it to the output, in one
    // transaction. A send on a different thread can get to the node of the output between the link and
    // the attach. A demand node then unlinks, but the unlink finds no attached link to stop, and the
    // node stays linked with no listener. The transaction lock keeps that send out until the attach is
    // done. See UnsafeAttachListener.
    internal Stream<TResult> LinkAndAttach<TResult>(Stream<TResult> outStream, StreamAction<T> action) =>
        this.LinkAndAttach(outStream: outStream, target: outStream.Node, action: action);

    // The same, for an operator whose link goes to a node that is not the node of the output.
    internal Stream<TResult> LinkAndAttach<TResult>(Stream<TResult> outStream, Node target, StreamAction<T> action) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Out.UnsafeAttachListener(
                    state.Self.Listen(
                        target: state.Target,
                        transaction: transaction,
                        action: state.Action,
                        suppressEarlierFirings: false)),
            state: (Self: this, Out: outStream, Target: target, Action: action));

    internal Stream<TResult> MapImpl<TResult>(Func<T, TResult> f)
    {
        Stream<TResult> outStream =
            new(keepListenersAlive: this.KeepListenersAlive, node: new DemandStreamNode<TResult>());

        return this.LinkAndAttach(outStream: outStream, action: new MapAction<TResult>(outStream: outStream, f: f));
    }

    internal Stream<TResult> MapToImpl<TResult>(TResult value) => this.MapImpl(_ => value);

    // IStream<TBase> lets a caller give this stream only if TBase is a base type of T.
    // Widen to the type itself gives this stream, and makes no map.
    Stream<TBase> IStream<T>.WidenStream<TBase>() =>
        this as Stream<TBase> ?? this.MapImpl(WidenInternal.As<T, TBase>);

    internal Cell<T> HoldImpl(T initialValue) => new(stream: this, initialValue: initialValue);

    internal Behavior<T> HoldInternal(T initialValue) => new(stream: this, initialValue: initialValue);

    internal Cell<T> HoldLazyImpl(LazySample<T> initialValue) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.HoldLazyCellInternal(transaction: transaction, initialValue: state.InitialValue),
            state: (Self: this, InitialValue: initialValue));

    internal Behavior<T> HoldLazyInternal(TransactionInternal transaction, LazySample<T> initialValue) =>
        new(transaction: transaction, stream: this, lazyInitialValue: initialValue);

    internal Cell<T> HoldLazyCellInternal(TransactionInternal transaction, LazySample<T> initialValue) =>
        new(transaction: transaction, stream: this, lazyInitialValue: initialValue);

    internal Stream<TResult> SnapshotImpl<TResult>(Behavior<TResult> behavior) =>
        this.SnapshotImpl(behavior: behavior, f: static (_, a) => a);

    internal Stream<TResult> SnapshotImpl<T1, TResult>(Behavior<T1> behavior, Func<T, T1, TResult> f)
    {
        Stream<TResult> outStream =
            new(keepListenersAlive: this.KeepListenersAlive, node: new DemandStreamNode<TResult>());

        return this.LinkAndAttach(
            outStream: outStream,
            action: new SnapshotAction<T1, TResult>(
                outStream: outStream,
                firstBehavior: behavior,
                f: f));
    }

    internal Stream<TResult> SnapshotImpl<T1, T2, TResult>(
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Func<T, T1, T2, TResult> f)
    {
        Stream<TResult> outStream =
            new(keepListenersAlive: this.KeepListenersAlive, node: new DemandStreamNode<TResult>());

        return this.LinkAndAttach(
            outStream: outStream,
            action: new SnapshotAction<T1, T2, TResult>(
                outStream: outStream,
                firstBehavior: firstBehavior,
                secondBehavior: secondBehavior,
                f: f));
    }

    internal Stream<TResult> SnapshotImpl<T1, T2, T3, TResult>(
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Func<T, T1, T2, T3, TResult> f)
    {
        Stream<TResult> outStream =
            new(keepListenersAlive: this.KeepListenersAlive, node: new DemandStreamNode<TResult>());

        return this.LinkAndAttach(
            outStream: outStream,
            action: new SnapshotAction<T1, T2, T3, TResult>(
                outStream: outStream,
                firstBehavior: firstBehavior,
                secondBehavior: secondBehavior,
                thirdBehavior: thirdBehavior,
                f: f));
    }

    internal Stream<TResult> SnapshotImpl<T1, T2, T3, T4, TResult>(
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Func<T, T1, T2, T3, T4, TResult> f)
    {
        Stream<TResult> outStream =
            new(keepListenersAlive: this.KeepListenersAlive, node: new DemandStreamNode<TResult>());

        return this.LinkAndAttach(
            outStream: outStream,
            action: new SnapshotAction<T1, T2, T3, T4, TResult>(
                outStream: outStream,
                firstBehavior: firstBehavior,
                secondBehavior: secondBehavior,
                thirdBehavior: thirdBehavior,
                fourthBehavior: fourthBehavior,
                f: f));
    }

    internal Stream<TResult> SnapshotImpl<T1, T2, T3, T4, T5, TResult>(
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Func<T, T1, T2, T3, T4, T5, TResult> f)
    {
        Stream<TResult> outStream =
            new(keepListenersAlive: this.KeepListenersAlive, node: new DemandStreamNode<TResult>());

        return this.LinkAndAttach(
            outStream: outStream,
            action: new SnapshotAction<T1, T2, T3, T4, T5, TResult>(
                outStream: outStream,
                firstBehavior: firstBehavior,
                secondBehavior: secondBehavior,
                thirdBehavior: thirdBehavior,
                fourthBehavior: fourthBehavior,
                fifthBehavior: fifthBehavior,
                f: f));
    }

    internal Stream<TResult> SnapshotImpl<T1, T2, T3, T4, T5, T6, TResult>(
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Func<T, T1, T2, T3, T4, T5, T6, TResult> f)
    {
        Stream<TResult> outStream =
            new(keepListenersAlive: this.KeepListenersAlive, node: new DemandStreamNode<TResult>());

        return this.LinkAndAttach(
            outStream: outStream,
            action: new SnapshotAction<T1, T2, T3, T4, T5, T6, TResult>(
                outStream: outStream,
                firstBehavior: firstBehavior,
                secondBehavior: secondBehavior,
                thirdBehavior: thirdBehavior,
                fourthBehavior: fourthBehavior,
                fifthBehavior: fifthBehavior,
                sixthBehavior: sixthBehavior,
                f: f));
    }

    internal Stream<TResult> SnapshotImpl<T1, T2, T3, T4, T5, T6, T7, TResult>(
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Behavior<T7> seventhBehavior,
        Func<T, T1, T2, T3, T4, T5, T6, T7, TResult> f)
    {
        Stream<TResult> outStream =
            new(keepListenersAlive: this.KeepListenersAlive, node: new DemandStreamNode<TResult>());

        return this.LinkAndAttach(
            outStream: outStream,
            action: new SnapshotAction<T1, T2, T3, T4, T5, T6, T7, TResult>(
                outStream: outStream,
                firstBehavior: firstBehavior,
                secondBehavior: secondBehavior,
                thirdBehavior: thirdBehavior,
                fourthBehavior: fourthBehavior,
                fifthBehavior: fifthBehavior,
                sixthBehavior: sixthBehavior,
                seventhBehavior: seventhBehavior,
                f: f));
    }

    internal Stream<TResult> SnapshotImpl<T1, T2, T3, T4, T5, T6, T7, T8, TResult>(
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Behavior<T7> seventhBehavior,
        Behavior<T8> eighthBehavior,
        Func<T, T1, T2, T3, T4, T5, T6, T7, T8, TResult> f)
    {
        Stream<TResult> outStream =
            new(keepListenersAlive: this.KeepListenersAlive, node: new DemandStreamNode<TResult>());

        return this.LinkAndAttach(
            outStream: outStream,
            action: new SnapshotAction<T1, T2, T3, T4, T5, T6, T7, T8, TResult>(
                outStream: outStream,
                firstBehavior: firstBehavior,
                secondBehavior: secondBehavior,
                thirdBehavior: thirdBehavior,
                fourthBehavior: fourthBehavior,
                fifthBehavior: fifthBehavior,
                sixthBehavior: sixthBehavior,
                seventhBehavior: seventhBehavior,
                eighthBehavior: eighthBehavior,
                f: f));
    }

    internal Stream<TResult> SnapshotLatestImpl<TResult>(Behavior<TResult> behavior) =>
        this.SnapshotLatestImpl(behavior: behavior, f: static (_, a) => a);

    internal Stream<TResult> SnapshotLatestImpl<T1, TResult>(Behavior<T1> behavior, Func<T, T1, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.SnapshotLatest(transaction: transaction, behavior: state.B, f: state.F),
            state: (Self: this, B: behavior, F: f));

    private Stream<TResult> SnapshotLatest<T1, TResult>(
        TransactionInternal transaction,
        Behavior<T1> behavior,
        Func<T, T1, TResult> f) =>
        SnapshotLatestOutput<T, T1, TResult>.Create(
            transaction: transaction,
            stream: this,
            firstBehavior: behavior,
            f: f);

    internal Stream<TResult> SnapshotLatestImpl<T1, T2, TResult>(
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Func<T, T1, T2, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.SnapshotLatest(
                    transaction: transaction,
                    firstBehavior: state.B1,
                    secondBehavior: state.B2,
                    f: state.F),
            state: (Self: this, B1: firstBehavior, B2: secondBehavior, F: f));

    private Stream<TResult> SnapshotLatest<T1, T2, TResult>(
        TransactionInternal transaction,
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Func<T, T1, T2, TResult> f) =>
        SnapshotLatestOutput<T, T1, T2, TResult>.Create(
            transaction: transaction,
            stream: this,
            firstBehavior: firstBehavior,
            secondBehavior: secondBehavior,
            f: f);

    internal Stream<TResult> SnapshotLatestImpl<T1, T2, T3, TResult>(
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Func<T, T1, T2, T3, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.SnapshotLatest(
                    transaction: transaction,
                    firstBehavior: state.B1,
                    secondBehavior: state.B2,
                    thirdBehavior: state.B3,
                    f: state.F),
            state: (Self: this, B1: firstBehavior, B2: secondBehavior, B3: thirdBehavior, F: f));

    private Stream<TResult> SnapshotLatest<T1, T2, T3, TResult>(
        TransactionInternal transaction,
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Func<T, T1, T2, T3, TResult> f) =>
        SnapshotLatestOutput<T, T1, T2, T3, TResult>.Create(
            transaction: transaction,
            stream: this,
            firstBehavior: firstBehavior,
            secondBehavior: secondBehavior,
            thirdBehavior: thirdBehavior,
            f: f);

    internal Stream<TResult> SnapshotLatestImpl<T1, T2, T3, T4, TResult>(
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Func<T, T1, T2, T3, T4, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.SnapshotLatest(
                    transaction: transaction,
                    firstBehavior: state.B1,
                    secondBehavior: state.B2,
                    thirdBehavior: state.B3,
                    fourthBehavior: state.B4,
                    f: state.F),
            state: (Self: this, B1: firstBehavior, B2: secondBehavior, B3: thirdBehavior, B4: fourthBehavior, F: f));

    private Stream<TResult> SnapshotLatest<T1, T2, T3, T4, TResult>(
        TransactionInternal transaction,
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Func<T, T1, T2, T3, T4, TResult> f) =>
        SnapshotLatestOutput<T, T1, T2, T3, T4, TResult>.Create(
            transaction: transaction,
            stream: this,
            firstBehavior: firstBehavior,
            secondBehavior: secondBehavior,
            thirdBehavior: thirdBehavior,
            fourthBehavior: fourthBehavior,
            f: f);

    internal Stream<TResult> SnapshotLatestImpl<T1, T2, T3, T4, T5, TResult>(
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Func<T, T1, T2, T3, T4, T5, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.SnapshotLatest(
                    transaction: transaction,
                    firstBehavior: state.B1,
                    secondBehavior: state.B2,
                    thirdBehavior: state.B3,
                    fourthBehavior: state.B4,
                    fifthBehavior: state.B5,
                    f: state.F),
            state: (Self: this, B1: firstBehavior, B2: secondBehavior, B3: thirdBehavior, B4: fourthBehavior,
                B5: fifthBehavior, F: f));

    private Stream<TResult> SnapshotLatest<T1, T2, T3, T4, T5, TResult>(
        TransactionInternal transaction,
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Func<T, T1, T2, T3, T4, T5, TResult> f) =>
        SnapshotLatestOutput<T, T1, T2, T3, T4, T5, TResult>.Create(
            transaction: transaction,
            stream: this,
            firstBehavior: firstBehavior,
            secondBehavior: secondBehavior,
            thirdBehavior: thirdBehavior,
            fourthBehavior: fourthBehavior,
            fifthBehavior: fifthBehavior,
            f: f);

    internal Stream<TResult> SnapshotLatestImpl<T1, T2, T3, T4, T5, T6, TResult>(
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Func<T, T1, T2, T3, T4, T5, T6, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.SnapshotLatest(
                    transaction: transaction,
                    firstBehavior: state.B1,
                    secondBehavior: state.B2,
                    thirdBehavior: state.B3,
                    fourthBehavior: state.B4,
                    fifthBehavior: state.B5,
                    sixthBehavior: state.B6,
                    f: state.F),
            state: (Self: this, B1: firstBehavior, B2: secondBehavior, B3: thirdBehavior, B4: fourthBehavior,
                B5: fifthBehavior, B6: sixthBehavior, F: f));

    private Stream<TResult> SnapshotLatest<T1, T2, T3, T4, T5, T6, TResult>(
        TransactionInternal transaction,
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Func<T, T1, T2, T3, T4, T5, T6, TResult> f) =>
        SnapshotLatestOutput<T, T1, T2, T3, T4, T5, T6, TResult>.Create(
            transaction: transaction,
            stream: this,
            firstBehavior: firstBehavior,
            secondBehavior: secondBehavior,
            thirdBehavior: thirdBehavior,
            fourthBehavior: fourthBehavior,
            fifthBehavior: fifthBehavior,
            sixthBehavior: sixthBehavior,
            f: f);

    internal Stream<TResult> SnapshotLatestImpl<T1, T2, T3, T4, T5, T6, T7, TResult>(
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Behavior<T7> seventhBehavior,
        Func<T, T1, T2, T3, T4, T5, T6, T7, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.SnapshotLatest(
                    transaction: transaction,
                    firstBehavior: state.B1,
                    secondBehavior: state.B2,
                    thirdBehavior: state.B3,
                    fourthBehavior: state.B4,
                    fifthBehavior: state.B5,
                    sixthBehavior: state.B6,
                    seventhBehavior: state.B7,
                    f: state.F),
            state: (Self: this, B1: firstBehavior, B2: secondBehavior, B3: thirdBehavior, B4: fourthBehavior,
                B5: fifthBehavior, B6: sixthBehavior, B7: seventhBehavior, F: f));

    private Stream<TResult> SnapshotLatest<T1, T2, T3, T4, T5, T6, T7, TResult>(
        TransactionInternal transaction,
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Behavior<T7> seventhBehavior,
        Func<T, T1, T2, T3, T4, T5, T6, T7, TResult> f) =>
        SnapshotLatestOutput<T, T1, T2, T3, T4, T5, T6, T7, TResult>.Create(
            transaction: transaction,
            stream: this,
            firstBehavior: firstBehavior,
            secondBehavior: secondBehavior,
            thirdBehavior: thirdBehavior,
            fourthBehavior: fourthBehavior,
            fifthBehavior: fifthBehavior,
            sixthBehavior: sixthBehavior,
            seventhBehavior: seventhBehavior,
            f: f);

    internal Stream<TResult> SnapshotLatestImpl<T1, T2, T3, T4, T5, T6, T7, T8, TResult>(
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Behavior<T7> seventhBehavior,
        Behavior<T8> eighthBehavior,
        Func<T, T1, T2, T3, T4, T5, T6, T7, T8, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.SnapshotLatest(
                    transaction: transaction,
                    firstBehavior: state.B1,
                    secondBehavior: state.B2,
                    thirdBehavior: state.B3,
                    fourthBehavior: state.B4,
                    fifthBehavior: state.B5,
                    sixthBehavior: state.B6,
                    seventhBehavior: state.B7,
                    eighthBehavior: state.B8,
                    f: state.F),
            state: (Self: this, B1: firstBehavior, B2: secondBehavior, B3: thirdBehavior, B4: fourthBehavior,
                B5: fifthBehavior, B6: sixthBehavior, B7: seventhBehavior, B8: eighthBehavior, F: f));

    private Stream<TResult> SnapshotLatest<T1, T2, T3, T4, T5, T6, T7, T8, TResult>(
        TransactionInternal transaction,
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Behavior<T7> seventhBehavior,
        Behavior<T8> eighthBehavior,
        Func<T, T1, T2, T3, T4, T5, T6, T7, T8, TResult> f) =>
        SnapshotLatestOutput<T, T1, T2, T3, T4, T5, T6, T7, T8, TResult>.Create(
            transaction: transaction,
            stream: this,
            firstBehavior: firstBehavior,
            secondBehavior: secondBehavior,
            thirdBehavior: thirdBehavior,
            fourthBehavior: fourthBehavior,
            fifthBehavior: fifthBehavior,
            sixthBehavior: sixthBehavior,
            seventhBehavior: seventhBehavior,
            eighthBehavior: eighthBehavior,
            f: f);

    internal Stream<T> OrElseImpl(Stream<T> stream) => this.MergeImpl(stream: stream, f: static (left, _) => left);

    internal Stream<T> MergeImpl(Stream<T> stream, Func<T, T, T> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.Merge(transaction: transaction, stream: state.S, f: state.F),
            state: (Self: this, S: stream, F: f));

    // One node, with the two slots in fields. Before, this went through the list merge with an array
    // of two, and MergeTwo says what that cost. Before that, it was the merge without a function,
    // which fires one time for each input, and a coalesce operation after it: two nodes.
    internal Stream<T> Merge(TransactionInternal transaction, Stream<T> stream, Func<T, T, T> f) =>
        MergeTwo<T>.Create(transaction: transaction, firstStream: this, secondStream: stream, f: f);

    internal Stream<TResult> MergeMaybesImpl<T2, TResult>(
        Stream<T2> secondStream,
        Func<MaybeInternal<T>, MaybeInternal<T2>, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.MergeMaybes(transaction: transaction, secondStream: state.S2, f: state.F),
            state: (Self: this, S2: secondStream, F: f));

    // One node, with the two slots in fields. MergeTwoMaybes tells why two inputs do not use
    // MergeMaybesOutput.
    private Stream<TResult> MergeMaybes<T2, TResult>(
        TransactionInternal transaction,
        Stream<T2> secondStream,
        Func<MaybeInternal<T>, MaybeInternal<T2>, TResult> f) =>
        MergeTwoMaybes<T, T2, TResult>.Create(
            transaction: transaction,
            firstStream: this,
            secondStream: secondStream,
            f: f);

    internal Stream<TResult> MergeMaybesImpl<T2, T3, TResult>(
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Func<MaybeInternal<T>, MaybeInternal<T2>, MaybeInternal<T3>, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.MergeMaybes(
                    transaction: transaction,
                    secondStream: state.S2,
                    thirdStream: state.S3,
                    f: state.F),
            state: (Self: this, S2: secondStream, S3: thirdStream, F: f));

    private Stream<TResult> MergeMaybes<T2, T3, TResult>(
        TransactionInternal transaction,
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Func<MaybeInternal<T>, MaybeInternal<T2>, MaybeInternal<T3>, TResult> f) =>
        MergeMaybesOutput<T, T2, T3, TResult>.Create(
            transaction: transaction,
            firstStream: this,
            secondStream: secondStream,
            thirdStream: thirdStream,
            f: f);

    internal Stream<TResult> MergeMaybesImpl<T2, T3, T4, TResult>(
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Stream<T4> fourthStream,
        Func<MaybeInternal<T>, MaybeInternal<T2>, MaybeInternal<T3>, MaybeInternal<T4>, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.MergeMaybes(
                    transaction: transaction,
                    secondStream: state.S2,
                    thirdStream: state.S3,
                    fourthStream: state.S4,
                    f: state.F),
            state: (Self: this, S2: secondStream, S3: thirdStream, S4: fourthStream, F: f));

    private Stream<TResult> MergeMaybes<T2, T3, T4, TResult>(
        TransactionInternal transaction,
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Stream<T4> fourthStream,
        Func<MaybeInternal<T>, MaybeInternal<T2>, MaybeInternal<T3>, MaybeInternal<T4>, TResult> f) =>
        MergeMaybesOutput<T, T2, T3, T4, TResult>.Create(
            transaction: transaction,
            firstStream: this,
            secondStream: secondStream,
            thirdStream: thirdStream,
            fourthStream: fourthStream,
            f: f);

    internal Stream<TResult> MergeMaybesImpl<T2, T3, T4, T5, TResult>(
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Stream<T4> fourthStream,
        Stream<T5> fifthStream,
        Func<
            MaybeInternal<T>,
            MaybeInternal<T2>,
            MaybeInternal<T3>,
            MaybeInternal<T4>,
            MaybeInternal<T5>,
            TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.MergeMaybes(
                    transaction: transaction,
                    secondStream: state.S2,
                    thirdStream: state.S3,
                    fourthStream: state.S4,
                    fifthStream: state.S5,
                    f: state.F),
            state: (Self: this, S2: secondStream, S3: thirdStream, S4: fourthStream, S5: fifthStream, F: f));

    private Stream<TResult> MergeMaybes<T2, T3, T4, T5, TResult>(
        TransactionInternal transaction,
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Stream<T4> fourthStream,
        Stream<T5> fifthStream,
        Func<
            MaybeInternal<T>,
            MaybeInternal<T2>,
            MaybeInternal<T3>,
            MaybeInternal<T4>,
            MaybeInternal<T5>,
            TResult> f) =>
        MergeMaybesOutput<T, T2, T3, T4, T5, TResult>.Create(
            transaction: transaction,
            firstStream: this,
            secondStream: secondStream,
            thirdStream: thirdStream,
            fourthStream: fourthStream,
            fifthStream: fifthStream,
            f: f);

    internal Stream<TResult> MergeMaybesImpl<T2, T3, T4, T5, T6, TResult>(
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Stream<T4> fourthStream,
        Stream<T5> fifthStream,
        Stream<T6> sixthStream,
        Func<
            MaybeInternal<T>,
            MaybeInternal<T2>,
            MaybeInternal<T3>,
            MaybeInternal<T4>,
            MaybeInternal<T5>,
            MaybeInternal<T6>,
            TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.MergeMaybes(
                    transaction: transaction,
                    secondStream: state.S2,
                    thirdStream: state.S3,
                    fourthStream: state.S4,
                    fifthStream: state.S5,
                    sixthStream: state.S6,
                    f: state.F),
            state: (Self: this, S2: secondStream, S3: thirdStream, S4: fourthStream, S5: fifthStream, S6: sixthStream,
                F: f));

    private Stream<TResult> MergeMaybes<T2, T3, T4, T5, T6, TResult>(
        TransactionInternal transaction,
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Stream<T4> fourthStream,
        Stream<T5> fifthStream,
        Stream<T6> sixthStream,
        Func<
            MaybeInternal<T>,
            MaybeInternal<T2>,
            MaybeInternal<T3>,
            MaybeInternal<T4>,
            MaybeInternal<T5>,
            MaybeInternal<T6>,
            TResult> f) =>
        MergeMaybesOutput<T, T2, T3, T4, T5, T6, TResult>.Create(
            transaction: transaction,
            firstStream: this,
            secondStream: secondStream,
            thirdStream: thirdStream,
            fourthStream: fourthStream,
            fifthStream: fifthStream,
            sixthStream: sixthStream,
            f: f);

    internal Stream<TResult> MergeMaybesImpl<T2, T3, T4, T5, T6, T7, TResult>(
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Stream<T4> fourthStream,
        Stream<T5> fifthStream,
        Stream<T6> sixthStream,
        Stream<T7> seventhStream,
        Func<
            MaybeInternal<T>,
            MaybeInternal<T2>,
            MaybeInternal<T3>,
            MaybeInternal<T4>,
            MaybeInternal<T5>,
            MaybeInternal<T6>,
            MaybeInternal<T7>,
            TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.MergeMaybes(
                    transaction: transaction,
                    secondStream: state.S2,
                    thirdStream: state.S3,
                    fourthStream: state.S4,
                    fifthStream: state.S5,
                    sixthStream: state.S6,
                    seventhStream: state.S7,
                    f: state.F),
            state: (Self: this, S2: secondStream, S3: thirdStream, S4: fourthStream, S5: fifthStream, S6: sixthStream,
                S7: seventhStream, F: f));

    private Stream<TResult> MergeMaybes<T2, T3, T4, T5, T6, T7, TResult>(
        TransactionInternal transaction,
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Stream<T4> fourthStream,
        Stream<T5> fifthStream,
        Stream<T6> sixthStream,
        Stream<T7> seventhStream,
        Func<
            MaybeInternal<T>,
            MaybeInternal<T2>,
            MaybeInternal<T3>,
            MaybeInternal<T4>,
            MaybeInternal<T5>,
            MaybeInternal<T6>,
            MaybeInternal<T7>,
            TResult> f) =>
        MergeMaybesOutput<T, T2, T3, T4, T5, T6, T7, TResult>.Create(
            transaction: transaction,
            firstStream: this,
            secondStream: secondStream,
            thirdStream: thirdStream,
            fourthStream: fourthStream,
            fifthStream: fifthStream,
            sixthStream: sixthStream,
            seventhStream: seventhStream,
            f: f);

    internal Stream<TResult> MergeMaybesImpl<T2, T3, T4, T5, T6, T7, T8, TResult>(
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Stream<T4> fourthStream,
        Stream<T5> fifthStream,
        Stream<T6> sixthStream,
        Stream<T7> seventhStream,
        Stream<T8> eighthStream,
        Func<
            MaybeInternal<T>,
            MaybeInternal<T2>,
            MaybeInternal<T3>,
            MaybeInternal<T4>,
            MaybeInternal<T5>,
            MaybeInternal<T6>,
            MaybeInternal<T7>,
            MaybeInternal<T8>,
            TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.MergeMaybes(
                    transaction: transaction,
                    secondStream: state.S2,
                    thirdStream: state.S3,
                    fourthStream: state.S4,
                    fifthStream: state.S5,
                    sixthStream: state.S6,
                    seventhStream: state.S7,
                    eighthStream: state.S8,
                    f: state.F),
            state: (Self: this, S2: secondStream, S3: thirdStream, S4: fourthStream, S5: fifthStream, S6: sixthStream,
                S7: seventhStream, S8: eighthStream, F: f));

    private Stream<TResult> MergeMaybes<T2, T3, T4, T5, T6, T7, T8, TResult>(
        TransactionInternal transaction,
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Stream<T4> fourthStream,
        Stream<T5> fifthStream,
        Stream<T6> sixthStream,
        Stream<T7> seventhStream,
        Stream<T8> eighthStream,
        Func<
            MaybeInternal<T>,
            MaybeInternal<T2>,
            MaybeInternal<T3>,
            MaybeInternal<T4>,
            MaybeInternal<T5>,
            MaybeInternal<T6>,
            MaybeInternal<T7>,
            MaybeInternal<T8>,
            TResult> f) =>
        MergeMaybesOutput<T, T2, T3, T4, T5, T6, T7, T8, TResult>.Create(
            transaction: transaction,
            firstStream: this,
            secondStream: secondStream,
            thirdStream: thirdStream,
            fourthStream: fourthStream,
            fifthStream: fifthStream,
            sixthStream: sixthStream,
            seventhStream: seventhStream,
            eighthStream: eighthStream,
            f: f);

    internal Stream<T> Coalesce(TransactionInternal transaction1, Func<T, T, T> f)
    {
        // A demand node only over a demand node. A binding listens to the coalesce of the updates of a
        // cell. Over a source that never unlinks, such as a sink, a demand node saves nothing, and a
        // link again costs each bind.
        Stream<T> outStream = this.Node is DemandStreamNode<T>
            ? new Stream<T>(keepListenersAlive: this.KeepListenersAlive, node: new DemandStreamNode<T>())
            : new Stream<T>(this.KeepListenersAlive);

        return outStream.UnsafeAttachListener(
            this.Listen(
                target: outStream.Node,
                transaction: transaction1,
                action: new CoalesceAction<T>(f: f, outStream: outStream),
                suppressEarlierFirings: false));
    }

    internal Stream<T> FilterImpl(Func<T, bool> predicate)
    {
        Stream<T> outStream = new(keepListenersAlive: this.KeepListenersAlive, node: new DemandStreamNode<T>());

        return this.LinkAndAttach(
            outStream: outStream,
            action: new FilterAction(outStream: outStream, predicate: predicate));
    }

    internal Stream<T> GateImpl(Behavior<bool> behavior) =>
        this.SnapshotImpl(
                behavior: behavior,
                f: static (a, pred) => pred ? MaybeInternal.Some(a) : MaybeInternal<T>.None)
            .FilterSomeInternal();

    internal Stream<T> CalmImpl(Func<T, T, bool> areEqual) =>
        this.Calm(init: new LazySample<MaybeInternal<T>>(static _ => MaybeInternal<T>.None), areEqual: areEqual);

    /// <summary>
    ///     Removes a firing that is equal to the last firing that this stream sent.
    /// </summary>
    /// <remarks>
    ///     This method uses CarryState, because it needs that state protocol. The
    ///     protocol keeps the last value that the stream sent, moves it between
    ///     firings, and commits it at the transaction boundary. Before, this method
    ///     kept its own copy of the protocol. A correction to one copy could miss the
    ///     other copy, and the deferral is sufficiently subtle to make that a risk.
    ///     Cost kept the two copies separate. CollectLazyImpl needs a looped stream, a
    ///     behavior to hold the state, a snapshot, two maps, and a filter on the
    ///     output. That is six streams to keep one value. CarryState costs no more,
    ///     because the emit flag removes the firing without a copy. Thus, this method
    ///     is one output stream.
    ///     The state is a MaybeInternal and not a T, because there can be no previous
    ///     value.
    ///     None is also a correct initial value. Thus, CarryState needs its own
    ///     initialized flag and must not read an empty state as "not started".
    /// </remarks>
    internal Stream<T> Calm(LazySample<MaybeInternal<T>> init, Func<T, T, bool> areEqual) =>
        TransactionInternal.Apply(
            code: static (transaction1, _, state) =>
                state.Stream.Calm(transaction1: transaction1, init: state.Init, areEqual: state.AreEqual),
            state: (Stream: this, Init: init, AreEqual: areEqual));

    internal Stream<T> Calm(
        TransactionInternal transaction1,
        LazySample<MaybeInternal<T>> init,
        Func<T, T, bool> areEqual) =>
        this.CarryState(
            transaction1: transaction1,
            initialState: init,
            f: (a, last) =>
            {
                bool emit = !(last.TryGetValue(out T previous) && areEqual(arg1: previous, arg2: a));

                // The state carries forward unchanged for a suppressed firing rather than being
                // cleared, matching what feeding state back through Collect used to give.
                return (emit, a, emit ? MaybeInternal.Some(a) : last);
            });

    internal Stream<TReturn> CollectImpl<TState, TReturn>(
        TState initialState,
        Func<T, TState, (TReturn ReturnValue, TState State)> f) =>
        this.CollectLazyImpl(initialState: new LazySample<TState>(_ => initialState), f: f);

    internal Stream<TReturn> CollectLazyImpl<TState, TReturn>(
        LazySample<TState> initialState,
        Func<T, TState, (TReturn ReturnValue, TState State)> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.CollectLazy(transaction: transaction, initialState: state.InitialState, f: state.F),
            state: (Self: this, InitialState: initialState, F: f));

    private Stream<TReturn> CollectLazy<TState, TReturn>(
        TransactionInternal transaction,
        LazySample<TState> initialState,
        Func<T, TState, (TReturn ReturnValue, TState State)> f) =>
        this.CarryState(
            transaction1: transaction,
            initialState: initialState,
            f: (a, s) =>
            {
                (TReturn returnValue, TState state) = f(arg1: a, arg2: s);
                return (true, returnValue, state);
            });

    internal Cell<TReturn> AccumImpl<TReturn>(TReturn initialState, Func<T, TReturn, TReturn> f) =>
        this.AccumLazyImpl(initialState: new LazySample<TReturn>(_ => initialState), f: f);

    // The hold takes the same transaction as CarryState. Before, HoldLazyImpl opened its own
    // Apply in this one, which found the transaction open and allocated a closure for nothing.
    internal Cell<TReturn> AccumLazyImpl<TReturn>(LazySample<TReturn> initialState, Func<T, TReturn, TReturn> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.AccumLazy(transaction: transaction, initialState: state.InitialState, f: state.F),
            state: (Self: this, InitialState: initialState, F: f));

    private Cell<TReturn> AccumLazy<TReturn>(
        TransactionInternal transaction,
        LazySample<TReturn> initialState,
        Func<T, TReturn, TReturn> f) =>
        this.CarryState(
                transaction1: transaction,
                initialState: initialState,
                f: (a, s) =>
                {
                    TReturn next = f(arg1: a, arg2: s);
                    return (true, next, next);
                })
            .HoldLazyCellInternal(transaction: transaction, initialValue: initialState);

    /// <summary>
    ///     Runs <paramref name="f" /> on each firing and moves state between the
    ///     firings. See <see cref="CarriedState{T,TState,TReturn}" /> for the
    ///     protocol.
    /// </summary>
    private Stream<TReturn> CarryState<TState, TReturn>(
        TransactionInternal transaction1,
        LazySample<TState> initialState,
        Func<T, TState, (bool Emit, TReturn ReturnValue, TState State)> f)
    {
        Stream<TReturn> outStream = new(this.KeepListenersAlive);
        CarriedState<T, TState, TReturn> state = new(outStream: outStream, initialState: initialState, f: f);

        // SodaFlow forces the initial state in the sample phase, and a firing reads it until the
        // first commit. A sample that a failed transaction forced forgets its value by itself.
        transaction1.Sample(state);

        return outStream.UnsafeAttachListener(
            this.Listen(
                target: outStream.Node,
                transaction: transaction1,
                action: state,
                suppressEarlierFirings: false));
    }

    internal Stream<T> OnceImpl()
    {
        Stream<T> outStream = new(this.KeepListenersAlive);

        return this.LinkAndAttach(outStream: outStream, action: new OnceAction(outStream));
    }

    // This method is not thread-safe. The caller is in a transaction, which locks out all other
    // threads, and Node.Attach throws if no transaction is open. An operator links to its input before
    // this call. Thus, a send on a different thread can get to the new node before the operator
    // returns the stream. A demand node acts on that firing: it unlinks, and the unlink reads the
    // attached links. Build the link and this call in one transaction, as LinkAndAttach does.
    internal Stream<T> UnsafeAttachListener(IListenerInternal cleanupListener)
    {
        if (this.attachedListener == null)
        {
            this.attachedListener = cleanupListener;
        }
        else
        {
            this.attachedListeners ??= [];
            this.attachedListeners.Add(cleanupListener);
        }

        this.Node.Attach(stream: this, listener: cleanupListener.GetListenerWithWeakReference());
        return this;
    }

    /// <summary>
    ///     Holds a listener, as an attach does, but does not attach its weak view to
    ///     the node. The stream of the updates of a derived behavior holds the
    ///     derivation this way. The derivation attached its own links to the node
    ///     when it was made.
    /// </summary>
    internal void Retain(IListenerInternal listener) => this.attachedListener = listener;

    // The firings of a transaction go at its end, whichever way it ends. See Send.
    void ILastAction.Commit(TransactionInternal transaction) => this.firings?.Clear();

    void ILastAction.Discard(TransactionInternal transaction) => this.firings?.Clear();

    internal void Send(TransactionInternal transaction, T a)
    {
        this.firings ??= [];

        if (this.firings.Count < 1)
        {
            // A transaction that fails must also clear the firings. Otherwise, the count stays above
            // zero, no subsequent transaction queues the clear, and each subsequent Listen sends the
            // stale firings. The stream is its own last action, thus this allocates no delegate.
            transaction.Last(this);
        }

        this.firings.Add(a);
        this.Node.Sending(transaction);

        foreach (Node<T>.Target target in this.Node.GetListenersCopy())
        {
            target.Node.InputFiring(transaction);

            // This uses SendEntry and not a lambda. This code runs for each target of each
            // firing. A closure costs a display class and a delegate, and SodaFlow must
            // allocate the queue entry in all conditions. The entry holds the three values as
            // fields, thus SodaFlow makes only one allocation.
            transaction.Prioritized(new SendEntry(stream: this, target: target, value: a));
        }
    }

    /// <summary>
    ///     Keeps a value as a firing of this transaction, and sends it to no
    ///     listener.
    /// </summary>
    /// <remarks>
    ///     A stream with no listener gets this in place of a send. A listener that
    ///     comes later in the transaction then gets the value from the replay of the
    ///     firings, as from a send with no listener. See
    ///     <see cref="TwoOutputMap{T,TResult}" />.
    /// </remarks>
    internal void AddFiring(TransactionInternal transaction, T a)
    {
        this.firings ??= [];

        if (this.firings.Count < 1)
        {
            transaction.Last(this);
        }

        this.firings.Add(a);
    }

    private sealed class MapAction<TResult>(in Stream<TResult> outStream, in Func<T, TResult> f) : StreamAction<T>
    {
        private readonly Func<T, TResult> f = f;
        private readonly Stream<TResult> outStream = outStream;

        public override void Fire(TransactionInternal transaction, T value) =>
            this.outStream.Send(transaction: transaction, a: this.f(value));
    }

    private sealed class SnapshotAction<T1, TResult>(
        in Stream<TResult> outStream,
        in Behavior<T1> firstBehavior,
        in Func<T, T1, TResult> f)
        : StreamAction<T>
    {
        private readonly Behavior<T1> firstBehavior = firstBehavior;
        private readonly Func<T, T1, TResult> f = f;
        private readonly Stream<TResult> outStream = outStream;

        public override void Fire(TransactionInternal transaction, T value) =>
            this.outStream.Send(
                transaction: transaction,
                a: this.f(
                    arg1: value,
                    arg2: this.firstBehavior.SampleNoTransaction()));
    }

    private sealed class SnapshotAction<T1, T2, TResult>(
        in Stream<TResult> outStream,
        in Behavior<T1> firstBehavior,
        in Behavior<T2> secondBehavior,
        in Func<T, T1, T2, TResult> f)
        : StreamAction<T>
    {
        private readonly Behavior<T1> firstBehavior = firstBehavior;
        private readonly Behavior<T2> secondBehavior = secondBehavior;
        private readonly Func<T, T1, T2, TResult> f = f;
        private readonly Stream<TResult> outStream = outStream;

        public override void Fire(TransactionInternal transaction, T value) =>
            this.outStream.Send(
                transaction: transaction,
                a: this.f(
                    arg1: value,
                    arg2: this.firstBehavior.SampleNoTransaction(),
                    arg3: this.secondBehavior.SampleNoTransaction()));
    }

    private sealed class SnapshotAction<T1, T2, T3, TResult>(
        in Stream<TResult> outStream,
        in Behavior<T1> firstBehavior,
        in Behavior<T2> secondBehavior,
        in Behavior<T3> thirdBehavior,
        in Func<T, T1, T2, T3, TResult> f)
        : StreamAction<T>
    {
        private readonly Behavior<T1> firstBehavior = firstBehavior;
        private readonly Behavior<T2> secondBehavior = secondBehavior;
        private readonly Behavior<T3> thirdBehavior = thirdBehavior;
        private readonly Func<T, T1, T2, T3, TResult> f = f;
        private readonly Stream<TResult> outStream = outStream;

        public override void Fire(TransactionInternal transaction, T value) =>
            this.outStream.Send(
                transaction: transaction,
                a: this.f(
                    arg1: value,
                    arg2: this.firstBehavior.SampleNoTransaction(),
                    arg3: this.secondBehavior.SampleNoTransaction(),
                    arg4: this.thirdBehavior.SampleNoTransaction()));
    }

    private sealed class SnapshotAction<T1, T2, T3, T4, TResult>(
        in Stream<TResult> outStream,
        in Behavior<T1> firstBehavior,
        in Behavior<T2> secondBehavior,
        in Behavior<T3> thirdBehavior,
        in Behavior<T4> fourthBehavior,
        in Func<T, T1, T2, T3, T4, TResult> f)
        : StreamAction<T>
    {
        private readonly Behavior<T1> firstBehavior = firstBehavior;
        private readonly Behavior<T2> secondBehavior = secondBehavior;
        private readonly Behavior<T3> thirdBehavior = thirdBehavior;
        private readonly Behavior<T4> fourthBehavior = fourthBehavior;
        private readonly Func<T, T1, T2, T3, T4, TResult> f = f;
        private readonly Stream<TResult> outStream = outStream;

        public override void Fire(TransactionInternal transaction, T value) =>
            this.outStream.Send(
                transaction: transaction,
                a: this.f(
                    arg1: value,
                    arg2: this.firstBehavior.SampleNoTransaction(),
                    arg3: this.secondBehavior.SampleNoTransaction(),
                    arg4: this.thirdBehavior.SampleNoTransaction(),
                    arg5: this.fourthBehavior.SampleNoTransaction()));
    }

    private sealed class SnapshotAction<T1, T2, T3, T4, T5, TResult>(
        in Stream<TResult> outStream,
        in Behavior<T1> firstBehavior,
        in Behavior<T2> secondBehavior,
        in Behavior<T3> thirdBehavior,
        in Behavior<T4> fourthBehavior,
        in Behavior<T5> fifthBehavior,
        in Func<T, T1, T2, T3, T4, T5, TResult> f)
        : StreamAction<T>
    {
        private readonly Behavior<T1> firstBehavior = firstBehavior;
        private readonly Behavior<T2> secondBehavior = secondBehavior;
        private readonly Behavior<T3> thirdBehavior = thirdBehavior;
        private readonly Behavior<T4> fourthBehavior = fourthBehavior;
        private readonly Behavior<T5> fifthBehavior = fifthBehavior;
        private readonly Func<T, T1, T2, T3, T4, T5, TResult> f = f;
        private readonly Stream<TResult> outStream = outStream;

        public override void Fire(TransactionInternal transaction, T value) =>
            this.outStream.Send(
                transaction: transaction,
                a: this.f(
                    arg1: value,
                    arg2: this.firstBehavior.SampleNoTransaction(),
                    arg3: this.secondBehavior.SampleNoTransaction(),
                    arg4: this.thirdBehavior.SampleNoTransaction(),
                    arg5: this.fourthBehavior.SampleNoTransaction(),
                    arg6: this.fifthBehavior.SampleNoTransaction()));
    }

    private sealed class SnapshotAction<T1, T2, T3, T4, T5, T6, TResult>(
        in Stream<TResult> outStream,
        in Behavior<T1> firstBehavior,
        in Behavior<T2> secondBehavior,
        in Behavior<T3> thirdBehavior,
        in Behavior<T4> fourthBehavior,
        in Behavior<T5> fifthBehavior,
        in Behavior<T6> sixthBehavior,
        in Func<T, T1, T2, T3, T4, T5, T6, TResult> f)
        : StreamAction<T>
    {
        private readonly Behavior<T1> firstBehavior = firstBehavior;
        private readonly Behavior<T2> secondBehavior = secondBehavior;
        private readonly Behavior<T3> thirdBehavior = thirdBehavior;
        private readonly Behavior<T4> fourthBehavior = fourthBehavior;
        private readonly Behavior<T5> fifthBehavior = fifthBehavior;
        private readonly Behavior<T6> sixthBehavior = sixthBehavior;
        private readonly Func<T, T1, T2, T3, T4, T5, T6, TResult> f = f;
        private readonly Stream<TResult> outStream = outStream;

        public override void Fire(TransactionInternal transaction, T value) =>
            this.outStream.Send(
                transaction: transaction,
                a: this.f(
                    arg1: value,
                    arg2: this.firstBehavior.SampleNoTransaction(),
                    arg3: this.secondBehavior.SampleNoTransaction(),
                    arg4: this.thirdBehavior.SampleNoTransaction(),
                    arg5: this.fourthBehavior.SampleNoTransaction(),
                    arg6: this.fifthBehavior.SampleNoTransaction(),
                    arg7: this.sixthBehavior.SampleNoTransaction()));
    }

    private sealed class SnapshotAction<T1, T2, T3, T4, T5, T6, T7, TResult>(
        in Stream<TResult> outStream,
        in Behavior<T1> firstBehavior,
        in Behavior<T2> secondBehavior,
        in Behavior<T3> thirdBehavior,
        in Behavior<T4> fourthBehavior,
        in Behavior<T5> fifthBehavior,
        in Behavior<T6> sixthBehavior,
        in Behavior<T7> seventhBehavior,
        in Func<T, T1, T2, T3, T4, T5, T6, T7, TResult> f)
        : StreamAction<T>
    {
        private readonly Behavior<T1> firstBehavior = firstBehavior;
        private readonly Behavior<T2> secondBehavior = secondBehavior;
        private readonly Behavior<T3> thirdBehavior = thirdBehavior;
        private readonly Behavior<T4> fourthBehavior = fourthBehavior;
        private readonly Behavior<T5> fifthBehavior = fifthBehavior;
        private readonly Behavior<T6> sixthBehavior = sixthBehavior;
        private readonly Behavior<T7> seventhBehavior = seventhBehavior;
        private readonly Func<T, T1, T2, T3, T4, T5, T6, T7, TResult> f = f;
        private readonly Stream<TResult> outStream = outStream;

        public override void Fire(TransactionInternal transaction, T value) =>
            this.outStream.Send(
                transaction: transaction,
                a: this.f(
                    arg1: value,
                    arg2: this.firstBehavior.SampleNoTransaction(),
                    arg3: this.secondBehavior.SampleNoTransaction(),
                    arg4: this.thirdBehavior.SampleNoTransaction(),
                    arg5: this.fourthBehavior.SampleNoTransaction(),
                    arg6: this.fifthBehavior.SampleNoTransaction(),
                    arg7: this.sixthBehavior.SampleNoTransaction(),
                    arg8: this.seventhBehavior.SampleNoTransaction()));
    }

    private sealed class SnapshotAction<T1, T2, T3, T4, T5, T6, T7, T8, TResult>(
        in Stream<TResult> outStream,
        in Behavior<T1> firstBehavior,
        in Behavior<T2> secondBehavior,
        in Behavior<T3> thirdBehavior,
        in Behavior<T4> fourthBehavior,
        in Behavior<T5> fifthBehavior,
        in Behavior<T6> sixthBehavior,
        in Behavior<T7> seventhBehavior,
        in Behavior<T8> eighthBehavior,
        in Func<T, T1, T2, T3, T4, T5, T6, T7, T8, TResult> f)
        : StreamAction<T>
    {
        private readonly Behavior<T1> firstBehavior = firstBehavior;
        private readonly Behavior<T2> secondBehavior = secondBehavior;
        private readonly Behavior<T3> thirdBehavior = thirdBehavior;
        private readonly Behavior<T4> fourthBehavior = fourthBehavior;
        private readonly Behavior<T5> fifthBehavior = fifthBehavior;
        private readonly Behavior<T6> sixthBehavior = sixthBehavior;
        private readonly Behavior<T7> seventhBehavior = seventhBehavior;
        private readonly Behavior<T8> eighthBehavior = eighthBehavior;
        private readonly Func<T, T1, T2, T3, T4, T5, T6, T7, T8, TResult> f = f;
        private readonly Stream<TResult> outStream = outStream;

        public override void Fire(TransactionInternal transaction, T value) =>
            this.outStream.Send(
                transaction: transaction,
                a: this.f(
                    arg1: value,
                    arg2: this.firstBehavior.SampleNoTransaction(),
                    arg3: this.secondBehavior.SampleNoTransaction(),
                    arg4: this.thirdBehavior.SampleNoTransaction(),
                    arg5: this.fourthBehavior.SampleNoTransaction(),
                    arg6: this.fifthBehavior.SampleNoTransaction(),
                    arg7: this.sixthBehavior.SampleNoTransaction(),
                    arg8: this.seventhBehavior.SampleNoTransaction(),
                    arg9: this.eighthBehavior.SampleNoTransaction()));
    }

    private sealed class FilterAction(in Stream<T> outStream, in Func<T, bool> predicate) : StreamAction<T>
    {
        private readonly Stream<T> outStream = outStream;
        private readonly Func<T, bool> predicate = predicate;

        public override void Fire(TransactionInternal transaction, T value)
        {
            if (this.predicate(value))
            {
                this.outStream.Send(transaction: transaction, a: value);
            }
        }
    }

    // The first firing sends and sets the fired flag. The action ignores each firing while the flag
    // is set, thus no second value comes. The link stops only when the transaction commits. A
    // transaction that fails clears the flag, thus the next firing goes through.
    private sealed class OnceAction(in Stream<T> outStream) : StreamAction<T>, ILastAction
    {
        private readonly Stream<T> outStream = outStream;

        private bool fired;

        public override void Fire(TransactionInternal transaction, T value)
        {
            if (this.fired)
            {
                return;
            }

            // Before the send. Thus, a send that throws also clears the flag.
            this.fired = true;
            transaction.Last(this);
            this.outStream.Send(transaction: transaction, a: value);
        }

        void ILastAction.Commit(TransactionInternal transaction) => this.Dispose();

        void ILastAction.Discard(TransactionInternal transaction) => this.fired = false;
    }

    private sealed class SendEntry(Stream<T> stream, Node<T>.Target target, T value)
        : TransactionInternal.Entry(target.Node)
    {
        // ReSharper disable once ReplaceWithPrimaryConstructorParameter - This field is needed so action is not
        // captured into a mutable variable.
        private readonly Stream<T> stream = stream;

        // ReSharper disable once ReplaceWithPrimaryConstructorParameter - This field is needed so action is not
        // captured into a mutable variable.
        private readonly Node<T>.Target target = target;

        // ReSharper disable once ReplaceWithPrimaryConstructorParameter - This field is needed so action is not
        // captured into a mutable variable.
        private readonly T value = value;

        public override void Execute(TransactionInternal transaction)
        {
            transaction.InCallback++;

            try
            {
                // A transaction must not change the internal parts of SodaFlow.
                // Read the weak reference.
                if (this.target.Action.TryGetTarget(out object? action))
                {
                    // The garbage collector did not remove the action, thus call it. A link that
                    // stopped after the stream fired gets nothing. See Node<T>.Target.
                    if (this.target is { IsActivated: true, IsStopped: false })
                    {
                        StreamInternal.Fire(action: action, transaction: transaction, value: this.value);
                    }
                }
                else
                {
                    // The garbage collector removed the action, thus remove the target.
                    this.stream.Node.RemoveListener(this.target);
                }
            }
            catch (Exception e) when (SwitchFailure.IsLoopNotDefined(e))
            {
                // The action reads a loop that has no definition. A loop block that threw leaves
                // its loop so, and no later code can define that loop. The firing then gives no
                // value, as a switch does, and the link stops. See SwitchFailure.SampleOuter.
                // Without this, each later firing of the stream fails its transaction.
                this.target.Unlisten();
            }
            finally
            {
                transaction.InCallback--;
            }
        }

        // The stream fired, and the transaction failed before this entry ran. An action that
        // gives the outcome of that transaction gets the exception here. Each other action
        // ignores a firing that it did not get.
        public override void Discard(Exception cause)
        {
            if (this.target is { IsActivated: true, IsStopped: false }
                && this.target.Action.TryGetTarget(out object? action)
                && action is IFailedFiringAction failed)
            {
                failed.FiringFailed(cause);
            }
        }
    }

    // The lock on this object makes Root and Dispose atomic. Thus, a Root on one thread and the
    // first firing on a different thread cannot keep a listener that stopped in the set. The set
    // gets its own lock inside this one, and never the reverse.
    private sealed class RootableListener(in Stream<T> stream, in IListenerInternal listener) : IRootableListener
    {
        private readonly IListenerInternal listener = listener;
        private readonly Stream<T> stream = stream;
        private bool rooted;
        private bool stopped;

        public void Root()
        {
            lock (this)
            {
                if (this.rooted || this.stopped)
                {
                    return;
                }

                this.rooted = true;
                this.stream.KeepListenersAlive.KeepAlive(this);
            }
        }

        public void Dispose()
        {
            this.listener.Dispose();

            lock (this)
            {
                this.stopped = true;

                if (this.rooted)
                {
                    this.rooted = false;
                    this.stream.KeepListenersAlive.StopKeepingAlive(this);
                }
            }
        }

        public IListenerWithWeakReference GetListenerWithWeakReference() =>
            this.listener.GetListenerWithWeakReference();
    }

    // The listener around a delegate. An operator's action is its own listener. See StreamAction.
    private sealed class ListenerImplementation(
        in Stream<T> stream,
        in Action<TransactionInternal, T> action,
        in Node<T>.Target target)
        : IListenerInternal
    {
        // This field keeps the action alive, because the node uses a weak reference.
        // ReSharper disable once UnusedMember.Local
        private readonly Action<TransactionInternal, T> action = action;

        // This field keeps the listener alive while the caller holds the listener. Thus, the
        // garbage collector does not remove it.
        // ReSharper disable once UnusedMember.Local
        private readonly Stream<T> stream = stream;

        // The target is the weak view of this listener. See Node<T>.Target.
        private readonly Node<T>.Target target = target;

        public void Dispose() => this.target.Unlisten();

        public IListenerWithWeakReference GetListenerWithWeakReference() => this.target;
    }
}
