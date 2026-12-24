using System;
using System.Collections.Generic;
using System.Linq;

namespace SodaFlow;

internal static partial class BehaviorExtensionMethodsInternal
{
    internal static Behavior<T> SwitchBImpl<T, T2>(this Behavior<T2> bbaBehavior)
        where T2 : Behavior<T> =>
        TransactionInternal.Apply(
            code: static (transaction, _, bbaBehavior) =>
                new Behavior<T>(
                    transaction: transaction,
                    derivation: BehaviorSwitch<T, T2>.Create(
                        transaction: transaction,
                        outerBehavior: bbaBehavior,
                        select: static ba => ba)),
            state: bbaBehavior);

    internal static Cell<T> SwitchCImpl<T, T2>(this Behavior<T2> bcaBehavior)
        where T2 : Cell<T> =>
        TransactionInternal.Apply(
            code: static (transaction, _, bcaBehavior) =>
                new Cell<T>(
                    transaction: transaction,
                    derivation: BehaviorSwitch<T, T2>.Create(
                        transaction: transaction,
                        outerBehavior: bcaBehavior,
                        select: static c => c)),
            state: bcaBehavior);

    internal static Stream<T> SwitchSImpl<T, T2>(this Behavior<T2> bsaBehavior)
        where T2 : Stream<T> =>
        TransactionInternal.Apply(
            code: static (transaction1, _, stateBehavior) =>
                SwitchS<T, T2>(transaction1: transaction1, bsaBehavior: stateBehavior),
            state: bsaBehavior);

    private static Stream<T> SwitchS<T, T2>(TransactionInternal transaction1, Behavior<T2> bsaBehavior)
        where T2 : Stream<T>
    {
        SwitchKeepListenersAlive keepListenersAlive = new(bsaBehavior.KeepListenersAlive);

        // A demand node. The inner link is a mutable listener, which the node cannot link again.
        // Thus, the action owns the node, and selects again when the node links again.
        Stream<T> outStream = new(keepListenersAlive: keepListenersAlive, node: new DemandStreamNode<T>());

        SwitchSAction<T, T2> action =
            new(outStream: outStream, outerBehavior: bsaBehavior, keepListenersAlive: keepListenersAlive);

        // The first selection queues on the shared rank-zero node, and the outer link gets a new
        // node. The output node, which SwitchB links its outer behavior to, is not one of them.
        // The action links the output in transaction.LastLink, after each prioritized action of the
        // transaction. Thus, the outer update needs no rank below the output, and the first
        // selection samples the outer behavior out of the rank order too. A link from the outer
        // behavior to the output node puts the output in the rank graph of its own selector. A
        // selector that holds the output through a loop is a legal graph. The hold breaks the
        // dependency in time and not in the links. With that link, TestCellLoopSwitchS throws
        // DependencyCycleException. SwitchB reads the new inner behavior in the same prioritized
        // step as the outer update, thus its rank is necessary.
        //
        // A transaction that fails before this selection runs discards it, but it keeps the switch.
        // The switch then selects in the transaction that the failure opens. A selection that runs
        // and throws fails the transaction itself, and the switch does not select again. See
        // SwitchSAction.FirstSelection.
        transaction1.Prioritized(new SwitchSAction<T, T2>.FirstSelection(action));

        IListenerInternal firstListener =
            bsaBehavior.Updates()
                .Listen(
                    target: new Node<T>(),
                    transaction: transaction1,
                    action: action,
                    suppressEarlierFirings: false);

        return outStream.UnsafeAttachListener(firstListener).UnsafeAttachListener(action.Current);
    }

    // The cell is an ICell, thus a cell of each class of collection binds. The visitor gives the cell
    // as a cell of its own type, thus the merge needs no map and no copy.
    internal static Stream<TEvent> OrElseStreamsImpl<TItem, TEvent>(
        this ICell<IReadOnlyList<TItem>> items,
        Func<TItem, Stream<TEvent>> selector) =>
        items.Accept(new OrElseStreamsVisitor<TItem, TEvent>(selector));

    internal static Stream<IReadOnlyCollection<TEvent>> MergeStreamsImpl<TItem, TEvent>(
        this ICell<IReadOnlyCollection<TItem>> items,
        Func<TItem, Stream<TEvent>> selector) =>
        items.Accept(new MergeStreamsVisitor<TItem, TEvent>(selector));

    // The forms for a cell of its own type of collection. F# calls these, because F# does not
    // convert a cell to a covariant interface. A struct collection binds here also.
    // ReSharper disable once MemberCanBePrivate.Global - SodaFlow.FSharp calls it, which the inspection does not see.
    internal static Stream<TEvent> OrElseStreamsImpl<TList, TItem, TEvent>(
        this Cell<TList> itemsCell,
        Func<TItem, Stream<TEvent>> selector)
        where TList : IReadOnlyList<TItem> =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                MergedItemStreams<TList, TItem, TEvent, TEvent>.Create(
                    transaction: transaction,
                    itemsCell: state.Items,
                    selector: state.Selector,
                    gate: static outStream => new FirstFiringGate<TEvent>(outStream)),
            state: (Items: itemsCell, Selector: selector));

    // ReSharper disable once MemberCanBePrivate.Global - SodaFlow.FSharp calls it, which the inspection does not see.
    internal static Stream<IReadOnlyCollection<TEvent>> MergeStreamsImpl<TList, TItem, TEvent>(
        this Cell<TList> itemsCell,
        Func<TItem, Stream<TEvent>> selector)
        where TList : IReadOnlyCollection<TItem> =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                MergedItemStreams<TList, TItem, TEvent, IReadOnlyCollection<TEvent>>.Create(
                    transaction: transaction,
                    itemsCell: state.Items,
                    selector: state.Selector,
                    gate: static outStream => new AllFiringsGate<TEvent>(outStream)),
            state: (Items: itemsCell, Selector: selector));

    private sealed class OrElseStreamsVisitor<TItem, TEvent>(in Func<TItem, Stream<TEvent>> selector)
        : ICellVisitor<IReadOnlyList<TItem>, Stream<TEvent>>
    {
        private readonly Func<TItem, Stream<TEvent>> selector = selector;

        // The implementation is explicit, thus it takes the constraint of the interface as it is.
        Stream<TEvent> ICellVisitor<IReadOnlyList<TItem>, Stream<TEvent>>.Visit<TList>(Cell<TList> cell) =>
            cell.OrElseStreamsImpl(this.selector);
    }

    private sealed class MergeStreamsVisitor<TItem, TEvent>(in Func<TItem, Stream<TEvent>> selector)
        : ICellVisitor<IReadOnlyCollection<TItem>, Stream<IReadOnlyCollection<TEvent>>>
    {
        private readonly Func<TItem, Stream<TEvent>> selector = selector;

        // The implementation is explicit, thus it takes the constraint of the interface as it is.
        Stream<IReadOnlyCollection<TEvent>>
            ICellVisitor<IReadOnlyCollection<TItem>, Stream<IReadOnlyCollection<TEvent>>>.Visit<TList>(Cell<TList> cell) =>
            cell.MergeStreamsImpl(this.selector);
    }

    // The action of the outer link of a switch of streams. It holds the output, the mutable
    // listener that holds the inner link, and the keep-alive set of the switch.
    private sealed class SwitchSAction<T, T2>(
        in Stream<T> outStream,
        in Behavior<T2> outerBehavior,
        in SwitchKeepListenersAlive keepListenersAlive)
        : StreamAction<T2>, IDemandOwner, IAfterFailure, ILinkAction, ICycleBreak
        where T2 : Stream<T>
    {
        private readonly SwitchKeepListenersAlive keepListenersAlive = keepListenersAlive;
        private readonly Stream<T> outStream = outStream;
        private readonly Behavior<T2> outerBehavior = outerBehavior;

        internal MutableListener Current { get; } = new();

        // The switch is the link action of its selection, thus a selection allocates no object. The
        // pending stream is the stream that the link action links. The selected stream is the stream
        // of the current link, which the link action gives to the transaction for an undo.
        private Stream<T>? pendingStream;
        private Stream<T>? selectedStream;

        // The previous stream from a break of a cycle until the link of the pending stream, and again
        // after an Unlink until Reattach.
        private Stream<T>? detachedStream;

        // A stream that disconnected links its inputs again when it gets its first link. That code
        // reads committed values and queues a replay, thus it is correct only in the drain. A
        // function that throws there fails the full transaction. Thus, the selection pins the new
        // stream here, in the drain. The pin links the inputs again, and keeps them linked until
        // the commit. Only a demand node disconnects, thus a different node needs no pin.
        //
        // The link into the output stays in the last phase, because it can increase the rank of the
        // output and of each node after it. A node that ran some of its entries must not change
        // rank: the change loses the sequence of the entries that stay.
        public override void Fire(TransactionInternal transaction, T2 value)
        {
            (value.Node as DemandStreamNode<T>)?.Pin(transaction);

            // The updates of the outer behavior fire one time in a transaction, thus a second firing
            // does not occur now. If it occurs, the last stream replaces the pending stream, as the
            // last selection did before. The switch stays queued one time, and the pins stay balanced.
            if (this.pendingStream is { } replacedStream)
            {
                (replacedStream.Node as DemandStreamNode<T>)?.Unpin();
                this.pendingStream = value;

                return;
            }

            this.pendingStream = value;
            transaction.LastLink(this);
        }

        // The switch selects from the value of the outer behavior immediately, and not at rank zero
        // as the first selection does. A transaction that fails discards a queued step, but it keeps
        // the listener that linked the switch again. The firings of the inner stream in this
        // transaction come in a queued replay, thus no value goes to the output two times.
        void IDemandOwner.Relinking(TransactionInternal transaction) =>
            this.Select(
                transaction: transaction,
                stream: this.outerBehavior.SampleNoTransaction(),
                suppressEarlierFirings: false);

        // A stream holds no value, thus nothing goes stale.
        void IDemandOwner.Unlinked(TransactionInternal transaction)
        {
        }

        // The transaction that made the switch failed before its first selection ran. The output
        // links before that selection, and it fires only through a selection. Thus, the output has
        // its link here, and the switch has no selection. No path gets here with a selection or
        // with no link. Each check keeps this step correct if a different path gets here. An output
        // with no link selects when it links again. See IDemandOwner.Relinking. A switch with a
        // selection keeps it, because a second selection gives an equal stream. BehaviorSwitch has
        // the same two checks. Where the outer behavior reads a loop that the failed body did not
        // define, the outer behavior has no value. The switch then stays with no selection. See
        // SwitchFailure.SampleOuter.
        void IAfterFailure.AfterFailure(TransactionInternal transaction)
        {
            if (this.Current.HasListener || this.outStream.Node is DemandStreamNode<T> { IsUnlinked: true })
            {
                return;
            }

            if (SwitchFailure.SampleOuter(this.outerBehavior).TryGetValue(out T2 sa))
            {
                this.Select(transaction: transaction, stream: sa, suppressEarlierFirings: false);
            }
        }

        // Each set stops the previous listener, which the mutable listener holds. The keep-alive
        // set moves its listeners to the root of the new stream at the same time. A listen that
        // throws keeps the previous stream and its name. Before, the name changed first. The undo
        // of a later transaction then linked the stream that did not link.
        private void Select(TransactionInternal transaction, Stream<T> stream, bool suppressEarlierFirings)
        {
            this.Current.SetListener(
                stream.Listen(
                    target: this.outStream.Node,
                    transaction: transaction,
                    action: new SendInto<T>(this.outStream),
                    suppressEarlierFirings: suppressEarlierFirings));

            this.selectedStream = stream;
            this.keepListenersAlive.SetInner(stream.KeepListenersAlive);
        }

        // The first selection, on the shared rank-zero node. It samples the outer behavior when it
        // runs. A failure that comes before it gives the switch to the transaction that the failure
        // opens. A switch that has a selection gives nothing, as in BehaviorSwitch. Thus, the
        // failure opens no transaction for that switch. An entry of its own allocates less than a
        // delegate with its closure.
        internal sealed class FirstSelection(in SwitchSAction<T, T2> owner) : TransactionInternal.Entry
        {
            private readonly SwitchSAction<T, T2> owner = owner;

            public override void Execute(TransactionInternal transaction) =>
                this.owner.Select(
                    transaction: transaction,
                    stream: this.owner.outerBehavior.SampleNoTransaction(),
                    suppressEarlierFirings: false);

            public override void Discard(Exception cause)
            {
                if (!this.owner.Current.HasListener)
                {
                    TransactionInternal.AfterFailureImpl(this.owner);
                }
            }
        }

        // The new link of a different switch made a cycle through the link of this switch. This
        // switch did not link its new stream yet, thus the outer value of the transaction removes
        // its previous stream. That link stops here, before the new link. A stream that the new
        // selection keeps stays linked. Only the inner link goes into the output. In the drain, the
        // previous stream still fires, thus the link stays.
        bool ICycleBreak.TryBreak(TransactionInternal transaction, Node.Target link)
        {
            if (!transaction.InLastPhase
                || this.pendingStream is not { } pendingStreamLocal
                || this.selectedStream is not { } previousStream
                || ReferenceEquals(objA: previousStream, objB: pendingStreamLocal)
                || !ReferenceEquals(objA: link.SourceNode, objB: previousStream.Node)
                || !this.Current.HasListener)
            {
                return false;
            }

            this.detachedStream = previousStream;
            this.Current.Release();

            return true;
        }

        // A selection after the first: the link action that links the output. The pin of Fire
        // keeps the new stream linked until this point. Thus, the link into the output links no
        // input again. An unlink in the last phase sometimes comes before this commit. A selection
        // after the unlink links an inner stream to a switch with no listener, and nothing unlinks
        // it after that. Thus, the selection stops there, and the next link of the switch selects
        // from the outer behavior.
        object? ILinkAction.Link(TransactionInternal transaction)
        {
            // ReSharper disable once NullableWarningSuppressionIsUsed - Fire sets it before it queues this.
            Stream<T> selectedStreamLocal = this.pendingStream!;
            Stream<T>? previousStream = null;

            if (this.outStream.Node is not DemandStreamNode<T> { IsUnlinked: true })
            {
                previousStream = this.detachedStream ?? this.selectedStream;

                // A throw here leaves the stream pending and keeps the detached stream. The
                // transaction then links the detached stream again, and the discard removes the pin.
                this.Select(transaction: transaction, stream: selectedStreamLocal, suppressEarlierFirings: true);
                this.detachedStream = null;
            }

            this.pendingStream = null;
            (selectedStreamLocal.Node as DemandStreamNode<T>)?.Unpin();

            return previousStream;
        }

        // A later link of the transaction threw, and the outer behavior keeps its previous value. A
        // previous stream that a break of a cycle stopped links again in Reattach, after each new
        // link goes. A previous stream that the new selection kept links again here.
        void ILinkAction.Unlink(TransactionInternal transaction, object undo)
        {
            Stream<T> previousStream = (Stream<T>)undo;

            if (ReferenceEquals(objA: previousStream, objB: this.selectedStream))
            {
                this.Select(transaction: transaction, stream: previousStream, suppressEarlierFirings: true);

                return;
            }

            this.Current.Release();
            this.selectedStream = previousStream;
            this.detachedStream = previousStream;
        }

        void ILinkAction.Reattach(TransactionInternal transaction)
        {
            if (this.detachedStream is { } previousStream)
            {
                this.detachedStream = null;
                this.Select(transaction: transaction, stream: previousStream, suppressEarlierFirings: true);
            }
        }

        // A transaction that fails discards the update of the outer behavior. Thus, the switch
        // keeps its stream, and the new stream loses its pin.
        void ILinkAction.Discard()
        {
            if (this.pendingStream is { } selectedStreamLocal)
            {
                this.pendingStream = null;
                (selectedStreamLocal.Node as DemandStreamNode<T>)?.Unpin();
            }
        }
    }

    // Each public caller gives a list from its own caller. Thus, these overloads check the copy for a
    // null element, and paramName is the name of the argument of the public caller.
    internal static Behavior<TResult> LiftBehaviorsImpl<T, T2, TResult>(
        this IEnumerable<T2> b,
        Func<IReadOnlyList<T>, TResult> f,
        string paramName)
        where T2 : Behavior<T>
    {
        T2[] inputs = [.. b];
        Elements.ThrowIfAnyNull(items: inputs, paramName: paramName);

        return LiftBehaviorsImpl(inputs: inputs, f: f);
    }

    internal static Behavior<TResult> LiftBehaviorsImpl<T, T2, TResult>(
        this IReadOnlyCollection<T2> b,
        Func<IReadOnlyList<T>, TResult> f,
        string paramName)
        where T2 : Behavior<T>
    {
        T2[] inputs = [.. b];
        Elements.ThrowIfAnyNull(items: inputs, paramName: paramName);

        return LiftBehaviorsImpl(inputs: inputs, f: f);
    }

    // SodaFlow 6.0.0 and SodaFlow.FSharp 6.0.0 call these two overloads, and they accept a 6.x core. Keep them until
    // 7.0.0. See "Why a wrapper and its core move together" in CONTRIBUTING.md.
    [Obsolete(PublishedWrappers.ObsoleteOverloadMessage)]
    internal static Behavior<TResult> LiftBehaviorsImpl<T, T2, TResult>(
        this IEnumerable<T2> b,
        Func<IReadOnlyList<T>, TResult> f)
        where T2 : Behavior<T> =>
        b.LiftBehaviorsImpl(f: f, paramName: "behaviors");

    [Obsolete(PublishedWrappers.ObsoleteOverloadMessage)]
    internal static Behavior<TResult> LiftBehaviorsImpl<T, T2, TResult>(
        this IReadOnlyCollection<T2> b,
        Func<IReadOnlyList<T>, TResult> f)
        where T2 : Behavior<T> =>
        b.LiftBehaviorsImpl(f: f, paramName: "behaviors");

    // The array is the lift's own copy. A caller gives it through one of the overloads above,
    // which copy one time. Before, the enumerable overload copied to an array, and this method
    // copied that array again. This is not an extension method. Thus, a caller can give a
    // collection expression, and a call on an array does not go to the collection overload.
    internal static Behavior<TResult> LiftBehaviorsImpl<T, T2, TResult>(
        T2[] inputs,
        Func<IReadOnlyList<T>, TResult> f)
        where T2 : Behavior<T> =>
        TransactionInternal.Apply(
            code: static (transaction1, _, state) =>
                LiftBehaviors(transaction1: transaction1, inputs: state.Inputs, f: state.F).Hold(transaction1),
            state: (Inputs: inputs, F: f));

    // The lift of a list is a derivation, as the lift of a fixed number of inputs is.
    // LiftBehaviorsImpl holds it in a behavior, and LiftCellsImpl holds it in a cell. Before, the
    // lift was a stream, and a hold kept its value. A hold cannot unlink, because its value then
    // becomes stale.
    internal static LiftOutput<TResult> LiftBehaviors<T, T2, TResult>(
        TransactionInternal transaction1,
        T2[] inputs,
        Func<IReadOnlyList<T>, TResult> f)
        where T2 : Behavior<T>
    {
        IKeepListenersAlive[] roots = [.. inputs.Select(static behavior => behavior.KeepListenersAlive)];
        ListLift<T, T2, TResult> lift = new(keepListenersAlive: KeepListenersAliveInternal.Combine(roots), inputs: inputs, f: f);
        lift.Link(transaction1);

        return lift;
    }

    // The mechanism of Behavior.LiftImpl, with a slot for each input in an array. Before, each
    // update sent a closure that wrote its index, a coalesce operation added the closures into one
    // delegate, and a map ran it. A transaction that updated k inputs allocated about 2k delegates.
    // This object is the output, the slots, and the gate, and the source of the initial value.
    private sealed class ListLift<T, T2, TResult>(
        in IKeepListenersAlive keepListenersAlive,
        in T2[] inputs,
        in Func<IReadOnlyList<T>, TResult> f)
        : LiftOutput<TResult>(keepListenersAlive)
        where T2 : Behavior<T>
    {
        // The link of an input holds its action only through a weak reference. Thus, the lift holds
        // the action of each input, as a lift of a fixed number of inputs holds each capture.
        // ReSharper disable once CollectionNeverQueried.Local - The array holds the actions alive, because each link holds its action only weakly.
        private readonly LiftInput<T, T2, TResult>[] actions = new LiftInput<T, T2, TResult>[inputs.Length];

        private readonly Func<IReadOnlyList<T>, TResult> f = f;
        private readonly T2[] inputs = inputs;
        private readonly CaptureSlot<T>[] slots = new CaptureSlot<T>[inputs.Length];

        internal void Link(TransactionInternal transaction)
        {
            for (int i = 0; i < this.inputs.Length; i++)
            {
                LiftInput<T, T2, TResult> action = new(lift: this, index: i);
                this.actions[i] = action;

                this.Attach(
                    this.inputs[i]
                        .Updates()
                        .Listen(
                            target: this.Node,
                            transaction: transaction,
                            action: action,
                            suppressEarlierFirings: false));
            }
        }

        internal void Capture(TransactionInternal transaction, int index, T value)
        {
            this.slots[index].Set(transaction: transaction, value: value);
            this.Arrived(transaction);
        }

        private protected override int InputCount => this.inputs.Length;

        private protected override IDerivedInput InputAt(int index) => this.inputs[index];

        private protected override long SourceVersion
        {
            get
            {
                long version = 0;

                // ReSharper disable once LoopCanBeConvertedToQuery - Each read of an unlinked lift comes here, and on .NET Framework the query allocates an enumerator.
                foreach (T2 input in this.inputs)
                {
                    version = Math.Max(val1: version, val2: input.Version);
                }

                return version;
            }
        }

        private protected override TResult Recombine(TransactionInternal transaction)
        {
            T[] values = new T[this.inputs.Length];

            for (int i = 0; i < this.inputs.Length; i++)
            {
                values[i] =
                    Behavior<T>.Take(
                        pending: ref this.slots[i],
                        inputBehavior: this.inputs[i],
                        transaction: transaction);
            }

            return this.f(values);
        }

        private protected override TResult Initial() =>
            this.f([.. this.inputs.Select(static behavior => behavior.SampleNoTransaction())]);
    }

    // The action of one input of the list lift: it fills the slot at its index and calls the
    // gate. Before, a lambda captured the index, the slots, and the gate.
    // It is also the owner that the demand node finds through its first link, as a capture is.
    private sealed class LiftInput<T, T2, TResult>(in ListLift<T, T2, TResult> lift, in int index)
        : StreamAction<T>, IDemandOwner
        where T2 : Behavior<T>
    {
        private readonly int index = index;
        private readonly ListLift<T, T2, TResult> lift = lift;

        void IDemandOwner.Relinking(TransactionInternal transaction) =>
            ((IDemandOwner)this.lift).Relinking(transaction);

        void IDemandOwner.Unlinked(TransactionInternal transaction) => ((IDemandOwner)this.lift).Unlinked(transaction);

        public override void Fire(TransactionInternal transaction, T value) =>
            this.lift.Capture(transaction: transaction, index: this.index, value: value);
    }
}
