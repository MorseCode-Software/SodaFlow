using System;
using System.Collections.Generic;

namespace SodaFlow.Collections;

/// <summary>
///     The merge of one stream from each object of a list that a cell holds. See
///     <see cref="MappedItems{TResult}.MergeStreams{TEvent}" />.
/// </summary>
internal static class MergedItemStreams
{
    internal static Stream<TEvent> Create<TItem, TEvent>(
        Cell<IReadOnlyList<TItem>> items,
        Func<TItem, Stream<TEvent>> selector) =>
        TransactionInternal.Apply(
            code: static (trans, _, state) =>
                MergedItemStreams<TItem, TEvent>.Create(trans: trans, items: state.Items, selector: state.Selector),
            state: (Items: items, Selector: selector));
}

/// <summary>
///     The merge of one stream from each object of a list that a cell holds. It
///     gives what <c>items.Map(list => list.Select(selector).OrElse()).SwitchS()</c>
///     gives. A new list keeps the link of each stream that stays in it.
/// </summary>
/// <remarks>
///     <para>
///         The switch of a merge builds a new merge at each new list. That is one
///         link for each object of the list, and the switch then removes each link
///         of the previous merge. Here, a new list links only each stream that is
///         new, and removes only each stream that left. A stream that stays keeps
///         its link and gets its new position. A list that changes a few rows of
///         many thus costs a few links and not many.
///     </para>
///     <para>
///         The timing is the timing of the switch. A new list takes effect at the
///         commit of its transaction. Thus, a stream that left gives its firing of
///         that transaction, and a stream that came gives none. Where two streams
///         fire in one transaction, the stream earlier in the list wins, as in an
///         <c>OrElse</c>. A stream that fires two times in one transaction gives
///         its first firing. A stream that two objects give is one link, at the
///         position of the first of them.
///     </para>
///     <para>
///         The output is a demand node, as the output of the switch is. While no
///         listener uses it, it can unlink from the list and from each stream. The
///         next listener links it again, and the selector then runs on each object
///         of the list. The output holds each link with a weak view, as each
///         operator does. Thus, a stream of an object does not keep the merge
///         alive.
///     </para>
/// </remarks>
/// <typeparam name="TItem">The type of the objects of the list.</typeparam>
/// <typeparam name="TEvent">The type of the values of the streams.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
internal sealed class MergedItemStreams<TItem, TEvent>
    : StreamAction<IReadOnlyList<TItem>>, IDemandOwner, ILastAction, IAfterFailure
{
    private readonly Gate gate;
    private readonly Cell<IReadOnlyList<TItem>> items;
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

    /// <summary>The streams of the newest list of the open transaction.</summary>
    private readonly List<Stream<TEvent>> pending = [];

    /// <summary>The link of each stream, and its position in the list.</summary>
    private readonly Dictionary<Stream<TEvent>, Input> current = [];

    /// <summary>The streams that left the list, while a new list applies.</summary>
    private readonly List<Stream<TEvent>> left = [];

    /// <summary>
    ///     The count of the lists that this code applied. A link that a list reaches
    ///     takes its number. Thus, a link with an earlier number left that list.
    /// </summary>
    private int generation;

    /// <summary>The set of the switch while no stream is linked.</summary>
    private IKeepListenersAlive? noInner;

    private bool selectionQueued;

    private MergedItemStreams(
        Stream<TEvent> @out,
        Cell<IReadOnlyList<TItem>> items,
        Func<TItem, Stream<TEvent>> selector,
        SwitchKeepListenersAlive keepListenersAlive)
    {
        this.gate = new Gate(@out);
        this.items = items;
        this.selector = selector;
        this.keepListenersAlive = keepListenersAlive;
    }

    private Stream<TEvent> Out => this.gate.Out;

    // The shape of SwitchS. The first selection is an entry on the shared rank-zero node, and the
    // link of the list gets a node of its own. Each subsequent list links its new streams in the
    // last phase. See SwitchS.
    internal static Stream<TEvent> Create(
        TransactionInternal trans,
        Cell<IReadOnlyList<TItem>> items,
        Func<TItem, Stream<TEvent>> selector)
    {
        SwitchKeepListenersAlive keepListenersAlive = new(items.KeepListenersAlive);
        Stream<TEvent> @out = new(keepListenersAlive: keepListenersAlive, node: new DemandStreamNode<TEvent>());
        MergedItemStreams<TItem, TEvent> merge = new(@out: @out, items: items, selector: selector, keepListenersAlive: keepListenersAlive);

        trans.Prioritized(new FirstSelection(merge));

        IListenerInternal outer =
            items.Updates().Listen(target: new Node<TEvent>(), trans: trans, action: merge, suppressEarlierFirings: false);

        // The link of the list is the first, thus the output node finds this object as its owner.
        return @out.UnsafeAttachListener(outer).UnsafeAttachListener(new LinksListener(merge));
    }

    // A new list. The selector runs here, in the drain, thus a throw fails the transaction. This
    // code pins each new stream that is a demand node. Thus, its inputs link again in the drain, and
    // its link in the last phase links no input. See SwitchSAction.Fire.
    public override void Fire(TransactionInternal trans, IReadOnlyList<TItem> value)
    {
        if (!this.selectionQueued)
        {
            this.selectionQueued = true;
            trans.Last(this);
        }

        this.pending.Clear();

        // ReSharper disable once LoopCanBePartlyConvertedToQuery - A query allocates at each new list, and this runs at each one.
        foreach (TItem item in value)
        {
            Stream<TEvent> stream = this.selector(item);
            this.pending.Add(stream);

            if (!this.current.ContainsKey(stream) && stream.Node is DemandStreamNode<TEvent> node)
            {
                node.Pin(trans);
                this.pinned.Add(node);
            }
        }
    }

    // An unlink in the last phase sometimes comes before this commit. Then this code links nothing,
    // and the next link of the output selects from the list. See SwitchSAction.Selection.
    void ILastAction.Commit(TransactionInternal trans)
    {
        try
        {
            if (this.Out.Node is not DemandStreamNode<TEvent> { IsUnlinked: true })
            {
                this.Apply(trans: trans, streams: this.pending, suppressEarlierFirings: true);
            }
        }
        finally
        {
            this.EndSelection();
        }
    }

    // A transaction that fails keeps the list from before, thus the merge keeps its links.
    void ILastAction.Discard(TransactionInternal trans) => this.EndSelection();

    // The output links again. Each link went at the unlink, thus each stream of the list is new.
    void IDemandOwner.Relinking(TransactionInternal trans) => this.SelectFromTheList(trans);

    // The unlink stopped each link through the weak view. Thus, this code forgets them. The switch
    // then gets the set with no root. Otherwise, a listener that roots itself in the merge before
    // the next list stays in the sets of the streams that left.
    void IDemandOwner.Unlinked(TransactionInternal trans)
    {
        this.current.Clear();
        this.links.Clear();

        if (this.innerSets.Count > 0)
        {
            this.innerSets.Clear();
            this.keepListenersAlive.SetInner(this.InnerSet());
        }
    }

    // The transaction that made the merge failed before its first selection ran. The failed body
    // can link the output again, and that link selects. This selection then keeps each link that
    // the list reaches. A merge whose output has no link selects when it links again. See
    // IDemandOwner.Relinking. Where the cell reads a loop that the failed body did not define, the
    // cell has no value. The merge then stays with no link. See SwitchFailure.SampleOuter.
    void IAfterFailure.AfterFailure(TransactionInternal trans)
    {
        if (this.Out.Node is DemandStreamNode<TEvent> { IsUnlinked: true })
        {
            return;
        }

        if (SwitchFailure.SampleOuter(this.items).TryGetValue(out IReadOnlyList<TItem> list))
        {
            this.SelectFrom(trans: trans, list: list);
        }
    }

    private void EndSelection()
    {
        this.selectionQueued = false;
        this.pending.Clear();

        foreach (DemandStreamNode<TEvent> node in this.pinned)
        {
            node.Unpin();
        }

        this.pinned.Clear();
    }

    private void SelectFromTheList(TransactionInternal trans) =>
        this.SelectFrom(trans: trans, list: this.items.SampleNoTransaction());

    // The selector runs on each object before this code changes a link. Thus, a throw leaves the
    // links as they were. This runs at the build, after a failure, and at a link again. Thus, the
    // list is not a field, and the merge does not hold its capacity.
    private void SelectFrom(TransactionInternal trans, IReadOnlyCollection<TItem> list)
    {
        List<Stream<TEvent>> streams = new(list.Count);

        // ReSharper disable once LoopCanBeConvertedToQuery - The list gets its capacity one time, which a query does not give.
        foreach (TItem item in list)
        {
            streams.Add(this.selector(item));
        }

        this.Apply(trans: trans, streams: streams, suppressEarlierFirings: false);
    }

    // Links each new stream, gives each stream that stays its new position, and stops each stream
    // that left. One dictionary holds the links, and a link that the new list reaches takes the
    // number of that list. Thus, a list that moves its streams allocates nothing. If a link throws,
    // the catch gives each stream that this code did not get to a position after the streams that it
    // got to. No test reaches this catch.
    private void Apply(TransactionInternal trans, List<Stream<TEvent>> streams, bool suppressEarlierFirings)
    {
        int reached = ++this.generation;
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
            foreach (Stream<TEvent> stream in streams)
            {
                if (this.current.TryGetValue(key: stream, value: out Input? input))
                {
                    if (input.Generation == reached)
                    {
                        continue;
                    }

                    input.Generation = reached;
                    input.Position = position++;

                    continue;
                }

                input = new Input(gate: this.gate, position: position, generation: reached);

                _ = stream.Listen(
                    target: this.Out.Node,
                    trans: trans,
                    action: input,
                    suppressEarlierFirings: suppressEarlierFirings);

                position++;
                this.current.Add(key: stream, value: input);
                this.links.Add(input.GetListenerWithWeakReference());
                setsChanged |= this.AddSet(stream.KeepListenersAlive);
            }

            // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator - A query allocates at each new list.
            foreach (KeyValuePair<Stream<TEvent>, Input> link in this.current)
            {
                if (link.Value.Generation != reached)
                {
                    this.left.Add(link.Key);
                }
            }

            foreach (Stream<TEvent> stream in this.left)
            {
                Input input = this.current[stream];
                _ = this.current.Remove(stream);
                this.links.Remove(input.GetListenerWithWeakReference());
                input.Dispose();
                setsChanged |= this.RemoveSet(stream.KeepListenersAlive);
            }
        }
        catch
        {
            // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator - The catch changes each input that it finds.
            foreach (Input input in this.current.Values)
            {
                if (input.Generation != reached)
                {
                    input.Generation = reached;
                    input.Position = position++;
                }
            }

            throw;
        }
        finally
        {
            this.left.Clear();

            if (setsChanged)
            {
                this.keepListenersAlive.SetInner(this.InnerSet());
            }
        }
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
    private sealed class FirstSelection(in MergedItemStreams<TItem, TEvent> owner) : TransactionInternal.Entry
    {
        private readonly MergedItemStreams<TItem, TEvent> owner = owner;

        public override void Execute(TransactionInternal trans) => this.owner.SelectFromTheList(trans);

        public override void Discard(Exception cause) => TransactionInternal.AfterFailureImpl(this.owner);
    }

    /// <summary>
    ///     The output and the firing that wins the transaction: the first firing of
    ///     the stream at the lowest position. Thus, it holds one value, whatever the
    ///     number of streams.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this gate keeps, which the base does not.
    private sealed class Gate(in Stream<TEvent> @out) : OnceGate
    {
        internal readonly Stream<TEvent> Out = @out;

        private int position = int.MaxValue;
        private TEvent? value;

        internal override Node Node => this.Out.Node;

        internal void Fire(TransactionInternal trans, int at, TEvent fired)
        {
            if (at < this.position)
            {
                this.position = at;
                this.value = fired;
            }

            this.Arrived(trans);
        }

        private protected override void Run(TransactionInternal trans)
        {
            // ReSharper disable once NullableWarningSuppressionIsUsed - Run comes only after Fire, which sets the value.
            TEvent fired = this.value!;
            this.Discard();
            this.Out.Send(trans: trans, a: fired);
        }

        private protected override void Discard()
        {
            this.position = int.MaxValue;
            this.value = default;
        }
    }

    /// <summary>The link of one stream, at its position in the list.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this link is here, which the base does not.
    private sealed class Input(in Gate gate, in int position, in int generation) : StreamAction<TEvent>
    {
        private readonly Gate gate = gate;

        /// <summary>The number of the newest list that holds this stream.</summary>
        internal int Generation { get; set; } = generation;

        /// <summary>A new list changes this at its commit, after each firing of that transaction.</summary>
        internal int Position { get; set; } = position;

        public override void Fire(TransactionInternal trans, TEvent value) =>
            this.gate.Fire(trans: trans, at: this.Position, fired: value);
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
    private sealed class LinksListener(in MergedItemStreams<TItem, TEvent> merge) : IListenerInternal
    {
        private readonly MergedItemStreams<TItem, TEvent> merge = merge;

        public void Dispose() => this.merge.links.Unlisten();

        public IListenerWithWeakReference GetListenerWithWeakReference() => this.merge.links;
    }
}
