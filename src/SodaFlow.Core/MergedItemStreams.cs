using System;
using System.Collections.Generic;

namespace SodaFlow;

/// <summary>
///     The merge of one stream from each object of a collection that a cell holds.
///     It gives what the switch of a merge gives. A new collection keeps the link of
///     each stream that stays in it.
/// </summary>
/// <remarks>
///     <para>
///         The switch of a merge builds a new merge at each new collection. That is
///         one link for each object, and the switch then removes each link of the
///         previous merge. Here, a new collection links only each stream that is new,
///         and removes only each stream that left. A stream that stays keeps its link
///         and gets its new position. A collection that changes a few rows of many
///         thus costs a few links and not many.
///     </para>
///     <para>
///         The timing is the timing of the switch. A new collection takes effect at
///         the commit of its transaction. Thus, a stream that left gives its firing
///         of that transaction, and a stream that came gives none. The gate makes the
///         output from the firings of the transaction. A stream that two objects give
///         is one link, at the position of the first of them.
///     </para>
///     <para>
///         The output is a demand node, as the output of the switch is. While no
///         listener uses it, it can unlink from the cell and from each stream. The
///         next listener links it again, and the selector then runs on each object
///         of the collection. The output holds each link with a weak view, as each
///         operator does. Thus, a stream of an object does not keep the merge alive.
///     </para>
/// </remarks>
/// <typeparam name="TList">The type of the collections that the cell holds.</typeparam>
/// <typeparam name="TItem">The type of the objects of the collection.</typeparam>
/// <typeparam name="TEvent">The type of the values of the streams.</typeparam>
/// <typeparam name="TOut">The type of the values of the output.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
internal sealed class MergedItemStreams<TList, TItem, TEvent, TOut>
    : StreamAction<TList>, IDemandOwner, ILinkAction, ILastAction, IAfterFailure, ICycleBreak
    where TList : IReadOnlyCollection<TItem>
{
    private readonly MergeGate<TEvent, TOut> gate;
    private readonly Cell<TList> itemsCell;
    private readonly SwitchKeepListenersAlive keepListenersAlive;
    private readonly Func<TItem, Stream<TEvent>> selector;

    /// <summary>The weak view of each link to a stream, which the output node holds.</summary>
    private readonly Links links = new();

    /// <summary>
    ///     The count of the linked streams for each set that keeps listeners alive.
    ///     Many streams can share one set. Thus, the set of the switch changes only
    ///     when a set comes or goes.
    /// </summary>
    private readonly Dictionary<IKeepListenersAlive, int> innerSets = [];

    /// <summary>The demand nodes that a new list pinned until its commit.</summary>
    private readonly List<DemandStreamNode<TEvent>> pinned = [];

    /// <summary>
    ///     The streams of the newest list of the open transaction. After the link
    ///     of that list, until the transaction closes, the streams of the list
    ///     before it, for the undo.
    /// </summary>
    private List<Stream<TEvent>> pending = [];

    /// <summary>
    ///     The streams of the list that the links show, in its sequence. The two
    ///     lists change places at each link. Thus, the undo has the previous list,
    ///     and a new list copies nothing.
    /// </summary>
    private List<Stream<TEvent>> applied = [];

    /// <summary>The link of each stream, and its position in the list.</summary>
    private readonly Dictionary<Stream<TEvent>, Input> current = [];

    /// <summary>The streams whose links go, while a new list applies.</summary>
    private readonly List<Stream<TEvent>> left = [];

    /// <summary>The set of the switch while no stream is linked.</summary>
    private IKeepListenersAlive? noInner;

    private bool selectionQueued;

    /// <summary>
    ///     True from <see cref="ICycleBreak.TryBreak" /> until the transaction
    ///     closes. A failure then links the previous list again.
    /// </summary>
    private bool detached;

    /// <summary>
    ///     True from a <see cref="ICycleBreak.TryBreak" /> that removed a set until the
    ///     next change of the keep-alive set. The break does not change that set,
    ///     because the link of the new list changes it again.
    /// </summary>
    private bool setsChangedAtDetach;

    /// <summary>True while a selection runs. See <see cref="SelectFrom" />.</summary>
    private bool selecting;

    private MergedItemStreams(
        MergeGate<TEvent, TOut> gate,
        Cell<TList> itemsCell,
        Func<TItem, Stream<TEvent>> selector,
        SwitchKeepListenersAlive keepListenersAlive)
    {
        this.gate = gate;
        this.itemsCell = itemsCell;
        this.selector = selector;
        this.keepListenersAlive = keepListenersAlive;
    }

    private Stream<TOut> Out => this.gate.Out;

    // The shape of SwitchS. The first selection is an entry on the shared rank-zero node, and the
    // link of the list gets a node of its own. Each subsequent list links its new streams in the
    // link phase. See SwitchS.
    internal static Stream<TOut> Create(
        TransactionInternal transaction,
        Cell<TList> itemsCell,
        Func<TItem, Stream<TEvent>> selector,
        Func<Stream<TOut>, MergeGate<TEvent, TOut>> gate)
    {
        SwitchKeepListenersAlive keepListenersAlive = new(itemsCell.KeepListenersAlive);
        Stream<TOut> outStream = new(keepListenersAlive: keepListenersAlive, node: new DemandStreamNode<TOut>());

        MergedItemStreams<TList, TItem, TEvent, TOut> merge =
            new(
                gate: gate(outStream),
                itemsCell: itemsCell,
                selector: selector,
                keepListenersAlive: keepListenersAlive);

        transaction.Prioritized(new FirstSelection(merge));

        IListenerInternal outerListener = itemsCell.Updates().Listen(
            target: new Node<TOut>(),
            transaction: transaction,
            action: merge,
            suppressEarlierFirings: false);

        // The link of the list is the first, thus the output node finds this object as its owner.
        return outStream.UnsafeAttachListener(outerListener).UnsafeAttachListener(new LinksListener(merge));
    }

    // A new list. The selector runs here, in the drain, thus a throw fails the transaction. This
    // code pins each new stream that is a demand node. Thus, its inputs link again in the drain, and
    // its link in the last phase links no input. See SwitchSAction.Fire.
    public override void Fire(TransactionInternal transaction, TList value)
    {
        if (!this.selectionQueued)
        {
            this.selectionQueued = true;
            transaction.LastLink(this);
        }

        this.pending.Clear();

        // ReSharper disable once LoopCanBePartlyConvertedToQuery - A query allocates at each new list, and this runs at each one.
        foreach (TItem item in value)
        {
            Stream<TEvent> stream = this.selector(item);
            this.pending.Add(stream);

            if (!this.current.ContainsKey(stream) && stream.Node is DemandStreamNode<TEvent> node)
            {
                node.Pin(transaction);
                this.pinned.Add(node);
            }
        }
    }

    // The link action of a new list. An unlink in the last phase sometimes comes before it. Then
    // this code links nothing, and the next link of the output selects from the list. See
    // SwitchSAction.Link. After the link, the pending list holds the previous list for the undo.
    // The last action clears it when the transaction closes. Thus, the merge keeps no stream that
    // left.
    object? ILinkAction.Link(TransactionInternal transaction)
    {
        bool linked = false;

        try
        {
            if (this.Out.Node is not DemandStreamNode<TOut> { IsUnlinked: true })
            {
                this.Apply(transaction: transaction, streams: this.pending, suppressEarlierFirings: true);
                (this.applied, this.pending) = (this.pending, this.applied);
                linked = true;
            }
        }
        finally
        {
            this.Unpin();

            if (!linked)
            {
                this.pending.Clear();
            }
        }

        if (!linked)
        {
            return null;
        }

        transaction.Last(this);

        return this.pending;
    }

    // A later link of the transaction threw. The merge links the streams of its previous list
    // again, as the cell keeps its previous list. The undo is the previous list. This code applies
    // the undo and not the pending field. Thus, a change to that field cannot break the undo. An
    // output that has no link keeps no link. Its next link selects from the list. See
    // IDemandOwner.Relinking.
    //
    // A stream that a break of a cycle stopped links again in Reattach, after each new link of the
    // transaction goes. Thus, this code then applies only the streams that the new list kept.
    void ILinkAction.Unlink(TransactionInternal transaction, object undo)
    {
        if (this.Out.Node is DemandStreamNode<TOut> { IsUnlinked: true })
        {
            return;
        }

        List<Stream<TEvent>> previous = (List<Stream<TEvent>>)undo;

        this.Apply(
            transaction: transaction,
            streams: this.detached ? this.Kept(previous) : previous,
            suppressEarlierFirings: true);

        this.pending = this.applied;
        this.applied = previous;
    }

    // The streams of the list that have a link now.
    private List<Stream<TEvent>> Kept(List<Stream<TEvent>> streams)
    {
        List<Stream<TEvent>> kept = new(streams.Count);

        // ReSharper disable once ForeachCanBeConvertedToQueryUsingAnotherGetEnumerator - A query does not give the list its capacity.
        foreach (Stream<TEvent> stream in streams)
        {
            if (this.current.ContainsKey(stream))
            {
                kept.Add(stream);
            }
        }

        return kept;
    }

    // The new link of a different switch made a cycle through a link of this merge. The merge did
    // not link its new list yet, and that list does not keep the stream of the link. Thus, each
    // stream that leaves stops here, before the new link. A stream that the new list keeps stays
    // linked. In the drain, a stream that leaves still fires, thus its link stays.
    bool ICycleBreak.TryBreak(TransactionInternal transaction, Node.Target link)
    {
        if (!transaction.InLastPhase
            || !this.selectionQueued
            || this.detached
            || this.Out.Node is DemandStreamNode<TOut> { IsUnlinked: true }
            || !this.Leaves(link.SourceNode))
        {
            return false;
        }

        this.Detach();

        return this.detached;
    }

    // True when a linked stream of this node is not in the new list.
    private bool Leaves(Node node)
    {
        // ReSharper disable once ForeachCanBeConvertedToQueryUsingAnotherGetEnumerator - A query allocates.
        foreach (Stream<TEvent> stream in this.current.Keys)
        {
            if (ReferenceEquals(objA: stream.Node, objB: node) && !this.pending.Contains(stream))
            {
                return true;
            }
        }

        return false;
    }

    // Each stream that leaves stops. A stream that the new list keeps stays linked. The mark tells
    // the kept streams. Sweep and Undo expect each mark to be zero again after this.
    private void Detach()
    {
        try
        {
            // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator - A query allocates.
            foreach (Stream<TEvent> stream in this.pending)
            {
                if (this.current.TryGetValue(key: stream, value: out Input? input))
                {
                    input.Mark = 1;
                }
            }

            // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator - It sets each mark.
            foreach (KeyValuePair<Stream<TEvent>, Input> link in this.current)
            {
                if (link.Value.Mark == 0)
                {
                    this.left.Add(link.Key);
                }

                link.Value.Mark = 0;
            }

            if (this.left.Count == 0)
            {
                return;
            }

            this.detached = true;
            this.setsChangedAtDetach |= this.RemoveLeft();
        }
        finally
        {
            this.left.Clear();
        }
    }

    // A link action threw, and each new link of the transaction went before this call. Thus, the
    // previous list links again with no cycle. The applied list is the previous list here. An Unlink
    // or a Link that threw leaves it so. A Link that did not run did not change it.
    void ILinkAction.Reattach(TransactionInternal transaction)
    {
        if (!this.detached)
        {
            return;
        }

        this.detached = false;

        if (this.Out.Node is not DemandStreamNode<TOut> { IsUnlinked: true })
        {
            this.Apply(transaction: transaction, streams: this.applied, suppressEarlierFirings: true);
        }
    }

    // A transaction that fails keeps the list from before, thus the merge keeps its links.
    void ILinkAction.Discard()
    {
        this.Unpin();
        this.pending.Clear();
    }

    // The transaction closed after the link. The pending list holds the list that the undo did not
    // use.
    void ILastAction.Commit(TransactionInternal transaction)
    {
        this.detached = false;
        this.pending.Clear();
    }

    void ILastAction.Discard(TransactionInternal transaction)
    {
        this.detached = false;
        this.pending.Clear();
    }

    // The output links again. Each link went at the unlink, thus each stream of the list is new.
    void IDemandOwner.Relinking(TransactionInternal transaction) => this.SelectFromTheList(transaction);

    // The unlink stopped each link through the weak view. Thus, this code forgets them. The switch
    // then gets the set with no root. Otherwise, a listener that roots itself in the merge before
    // the next list stays in the sets of the streams that left.
    void IDemandOwner.Unlinked(TransactionInternal transaction)
    {
        this.current.Clear();
        this.links.Clear();
        this.applied.Clear();

        if (this.innerSets.Count > 0 || this.setsChangedAtDetach)
        {
            this.innerSets.Clear();
            this.setsChangedAtDetach = false;
            this.keepListenersAlive.SetInner(this.InnerSet());
        }
    }

    // The transaction that made the merge failed before its first selection ran. The failed body
    // can link the output again, and that link selects. This selection then keeps each link that
    // the list reaches. A merge whose output has no link selects when it links again. See
    // IDemandOwner.Relinking. Where the cell reads a loop that the failed body did not define, the
    // cell has no value. The merge then stays with no link. See SwitchFailure.SampleOuter.
    void IAfterFailure.AfterFailure(TransactionInternal transaction)
    {
        if (this.Out.Node is DemandStreamNode<TOut> { IsUnlinked: true })
        {
            return;
        }

        if (SwitchFailure.SampleOuter(this.itemsCell).TryGetValue(out TList list))
        {
            this.SelectFrom(transaction: transaction, list: list);
        }
    }

    private void Unpin()
    {
        this.selectionQueued = false;

        foreach (DemandStreamNode<TEvent> node in this.pinned)
        {
            node.Unpin();
        }

        this.pinned.Clear();
    }

    private void SelectFromTheList(TransactionInternal transaction) =>
        this.SelectFrom(transaction: transaction, list: this.itemsCell.SampleNoTransaction());

    // The selector runs on each object before this code changes a link. Thus, a throw leaves the
    // links as they were. This runs at the build, after a failure, and at a link again. The new list
    // becomes the applied list.
    //
    // A selection at a link again links each stream. A stream that depends on the output links the
    // output again, and that link selects again inside this selection. That stream is a cycle, and
    // its link throws after the inner selection. Thus, the inner selection does nothing. Otherwise,
    // it takes the links of this selection, and the undo of Apply does not find them.
    private void SelectFrom(TransactionInternal transaction, IReadOnlyCollection<TItem> list)
    {
        if (this.selecting)
        {
            return;
        }

        this.selecting = true;

        try
        {
            List<Stream<TEvent>> streams = new(list.Count);

            // ReSharper disable once LoopCanBeConvertedToQuery - A query does not give the list its capacity.
            foreach (TItem item in list)
            {
                streams.Add(this.selector(item));
            }

            this.Apply(transaction: transaction, streams: streams, suppressEarlierFirings: false);
            this.applied = streams;
        }
        finally
        {
            this.selecting = false;
        }
    }

    // Links each new stream, gives each stream of the list its position, and stops each stream that
    // left. One dictionary holds the links. The first pass looks up each stream one time, links each
    // new stream, and gives each link that the list reaches a mark. The mark holds the position that
    // the link takes. Thus, a list that moves its streams allocates nothing. If a link throws, this
    // code removes each new link, clears each mark, and rethrows. The merge then keeps the positions
    // of the list that the cell keeps. The positions and the sets change only after each link succeeds.
    private void Apply(TransactionInternal transaction, List<Stream<TEvent>> streams, bool suppressEarlierFirings)
    {
        int position = 0;
        bool setsChanged = false;

#if NET6_0_OR_GREATER
        // The first list links each of its streams. A capacity set one time costs no growth of the
        // collections, which otherwise allocate about two times their final size.
        if (this.current.Count == 0)
        {
            _ = this.current.EnsureCapacity(streams.Count);
            _ = this.links.EnsureCapacity(streams.Count);
        }
#endif

        try
        {
            // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator - A query allocates.
            foreach (Stream<TEvent> stream in streams)
            {
                // A stream that comes two times keeps its first position.
                if (this.current.TryGetValue(key: stream, value: out Input? input))
                {
                    if (input.Mark == 0)
                    {
                        input.Mark = ++position;
                    }

                    continue;
                }

                // A new link takes its position now. Thus, a firing that its link gives here keeps
                // the order of the list.
                input = new Input(gate: this.gate, position: position, mark: -++position);

                _ = stream.Listen(
                    target: this.Out.Node,
                    transaction: transaction,
                    action: input,
                    suppressEarlierFirings: suppressEarlierFirings);

                this.current.Add(key: stream, value: input);
                this.links.Add(input.GetListenerWithWeakReference());
                setsChanged |= this.AddSet(stream.KeepListenersAlive);
            }
        }
        catch
        {
            this.Undo();

            throw;
        }

        setsChanged |= this.Sweep();

        if (setsChanged || this.setsChangedAtDetach)
        {
            this.setsChangedAtDetach = false;
            this.keepListenersAlive.SetInner(this.InnerSet());
        }
    }

    // Removes each new link of the first pass, and clears the mark of each link that was there. Each
    // count of the sets goes back to its value before the pass. Thus, the set of the switch stays as
    // it was.
    private void Undo()
    {
        try
        {
            // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator - It sets each mark.
            foreach (KeyValuePair<Stream<TEvent>, Input> link in this.current)
            {
                if (link.Value.Mark < 0)
                {
                    this.left.Add(link.Key);
                }

                link.Value.Mark = 0;
            }

            _ = this.RemoveLeft();
        }
        finally
        {
            this.left.Clear();
        }
    }

    // Gives each link that the list reached the position of its mark, and removes each other link.
    // Gives true if a set came or went.
    private bool Sweep()
    {
        try
        {
            // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator - It sets each mark.
            foreach (KeyValuePair<Stream<TEvent>, Input> link in this.current)
            {
                if (link.Value.Mark == 0)
                {
                    this.left.Add(link.Key);

                    continue;
                }

                link.Value.Position = Math.Abs(link.Value.Mark) - 1;
                link.Value.Mark = 0;
            }

            return this.RemoveLeft();
        }
        finally
        {
            this.left.Clear();
        }
    }

    // Removes the link of each stream in the left list. Gives true if a set came or went.
    private bool RemoveLeft()
    {
        bool setsChanged = false;

        foreach (Stream<TEvent> stream in this.left)
        {
            Input input = this.current[stream];
            _ = this.current.Remove(stream);
            this.links.Remove(input.GetListenerWithWeakReference());
            input.Dispose();
            setsChanged |= this.RemoveSet(stream.KeepListenersAlive);
        }

        return setsChanged;
    }

    private bool AddSet(IKeepListenersAlive set)
    {
        if (this.innerSets.TryGetValue(key: set, value: out int count))
        {
            this.innerSets[set] = count + 1;

            return false;
        }

        this.innerSets.Add(key: set, value: 1);

        return true;
    }

    private bool RemoveSet(IKeepListenersAlive set)
    {
        if (!this.innerSets.TryGetValue(key: set, value: out int count))
        {
            return false;
        }

        if (count > 1)
        {
            this.innerSets[set] = count - 1;

            return false;
        }

        _ = this.innerSets.Remove(set);

        return true;
    }

    // The set over each linked stream. A switch with no stream gets a set with no root, thus it
    // keeps nothing alive through a stream that left. The keys are different sets, thus the fan-out
    // takes them as they are. Combine looks for the same set two times, and that costs a hash set
    // and a list for each new set.
    private IKeepListenersAlive InnerSet()
    {
        switch (this.innerSets.Count)
        {
            case 0:
                return this.noInner ??= new KeepListenersAliveImplementation();
            case 1:
                foreach (IKeepListenersAlive only in this.innerSets.Keys)
                {
                    return only;
                }

                break;
        }

        IKeepListenersAlive[] sets = new IKeepListenersAlive[this.innerSets.Count];
        this.innerSets.Keys.CopyTo(array: sets, index: 0);

        return new FanOutKeepListenersAlive(sets);
    }

    // The first selection, on the shared rank-zero node. It samples the list when it runs. A
    // failure that comes before it gives the merge to the transaction that the failure opens. An
    // entry of its own allocates less than a delegate with its closure.
    private sealed class FirstSelection(in MergedItemStreams<TList, TItem, TEvent, TOut> owner)
        : TransactionInternal.Entry
    {
        private readonly MergedItemStreams<TList, TItem, TEvent, TOut> owner = owner;

        public override void Execute(TransactionInternal transaction) => this.owner.SelectFromTheList(transaction);

        public override void Discard(Exception cause) => TransactionInternal.AfterFailureImpl(this.owner);
    }

    /// <summary>The link of one stream, at its position in the list.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this link is here, which the base does not.
    private sealed class Input(in MergeGate<TEvent, TOut> gate, in int position, in int mark)
        : StreamAction<TEvent>
    {
        private readonly MergeGate<TEvent, TOut> gate = gate;

        /// <summary>
        ///     Zero between lists. While a list applies, the position that the list
        ///     gives this link, plus one. The mark is negative if that list made the link.
        /// </summary>
        internal int Mark { get; set; } = mark;

        /// <summary>A new list changes this at its commit, after each firing of that transaction.</summary>
        internal int Position { get; set; } = position;

        public override void Fire(TransactionInternal transaction, TEvent value) =>
            this.gate.Fire(transaction: transaction, at: this.Position, fired: value);
    }

    /// <summary>
    ///     The weak view of each link: the target of each link in the node of its
    ///     stream. The output node holds this. A target holds its action weakly, thus
    ///     this view does not keep the merge alive.
    /// </summary>
    private sealed class Links : IListenerWithWeakReference
    {
        private readonly HashSet<IListenerWithWeakReference> targets = [];

        public void Unlisten()
        {
            foreach (IListenerWithWeakReference target in this.targets)
            {
                target.Unlisten();
            }
        }

        internal void Add(IListenerWithWeakReference target) => this.targets.Add(target);

        internal void Remove(IListenerWithWeakReference target) => this.targets.Remove(target);

        internal void Clear() => this.targets.Clear();

#if NET6_0_OR_GREATER
        internal int EnsureCapacity(int capacity) => this.targets.EnsureCapacity(capacity);
#endif
    }

    /// <summary>
    ///     The listener that the output attaches for the links to the streams. The
    ///     output holds it, and thus the merge.
    /// </summary>
    private sealed class LinksListener(in MergedItemStreams<TList, TItem, TEvent, TOut> merge) : IListenerInternal
    {
        private readonly MergedItemStreams<TList, TItem, TEvent, TOut> merge = merge;

        public void Dispose() => this.merge.links.Unlisten();

        public IListenerWithWeakReference GetListenerWithWeakReference() => this.merge.links;
    }
}
