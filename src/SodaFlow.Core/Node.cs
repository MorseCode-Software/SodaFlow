using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace SodaFlow;

// A view of the cached listener snapshot of a node.
//
// This is a readonly struct with its own GetEnumerator, and not an IReadOnlyList<Target>. A
// foreach statement binds to this GetEnumerator before it examines IEnumerable<T>. Thus, a read
// of a snapshot compiles to an indexed loop on the array and allocates nothing. Through the
// interface, each read allocated an enumerator, and Send reads the listener set on each firing.
// The same accounting removed the closure in SendEntry.
//
// This also prevents a change by a caller. The array below is cached and shared by each reader.
// Thus, a write through it can damage the listener set for all readers, and not a private
// copy.
//
// That safety has no cost. Do not remove this wrapper and give out the Target[] array for
// speed, because a measurement shows no gain. One sink sent to eight mapped streams, each with
// a listener, for 200,000 sends. That measured 2312 bytes for each send through IReadOnlyList,
// 2024 bytes through this struct, and 2024 bytes through a Target[] array. The last two are
// equal, because a foreach on each one compiles to the same indexed loop. The times were
// 1319ns, 1252ns to 1274ns, and 1292ns for each send. Repeated runs of one variant differed
// more than the variants differed from each other. The full saving of 288 bytes is the
// enumerator of the interface: nine enumerators for each send here, one for each stream that
// fires.
internal readonly struct TargetSnapshot<TTarget>
    where TTarget : Node.Target
{
    private readonly TTarget[] targets;

    internal TargetSnapshot(TTarget[] targets) => this.targets = targets;

    internal int Count => this.targets?.Length ?? 0;

    // Node<T> holds a Node<T>.Target[] array, but the accessor of Node uses Node.Target.
    // Arrays are covariant, and no code writes through the reference. Thus, this wraps the same
    // array again. A struct is invariant and cannot make that conversion without a cast, but
    // IReadOnlyList<out T> can.
    // ReSharper disable once CoVariantArrayConversion - This is fine since the elements of this.targets are only read.
    internal TargetSnapshot<Node.Target> AsBaseTargets() => new(this.targets);

    public Enumerator GetEnumerator() => new(this.targets);

    // These members are public, because the foreach pattern needs them. The type is internal,
    // thus they do not make the surface of the assembly larger.
    internal struct Enumerator
    {
        private readonly TTarget[] targets;
        private int index;

        internal Enumerator(TTarget[] targets)
        {
            this.targets = targets;
            this.index = -1;
        }

        public readonly TTarget Current => this.targets[this.index];

        public bool MoveNext() => this.targets != null && ++this.index < this.targets.Length;
    }
}

internal abstract class Node
{
    public const int NullRank = int.MaxValue;

    // The one node for an entry at rank zero. Nothing links into it, thus its rank stays zero,
    // and an entry on it goes into no list. A value listener's initial value and a switch's
    // first selection queue on it. Before, each made a node of its own for that one entry. That
    // was a node, a list, and the list's array, for a rank that does not change.
    internal static readonly Node RankZero = new Node<UnitInternal>();

    // A small lock. It stops more than one thread from changing the listeners and the nodes.
    protected static readonly object ListenersLock = new();

    // The largest stack that a walk gives back to walkFrames, and the largest array that it gives
    // back to raisedRanks. A chain of this depth or less then allocates nothing for the stack of
    // the walk. A cascade that increases the rank of this number of nodes or less allocates nothing
    // for their ranks. One larger walk does not keep a large array for the life of the process.
    private const int MaxWalkFramesToKeep = 1024;

    // The stack of the walk in EnsureDescendantsBiggerThan. Only code that holds ListenersLock
    // walks, thus one array serves each walk, and no two walks use it at the same time.
    private static Frame[] walkFrames = [];

    // The links of the last cycle that a walk found, from the node of the walk back to that node.
    // Only the path of a failed link writes and reads it. See LinkAfterTheCycleBreaks.
    private static Target[] cyclePath = [];
    private static int cyclePathCount;

    // The links of a cycle that no link breaks. The link that fails takes them, and names them in
    // the message of its exception. See AddLink. Only the transaction that holds the lock writes and
    // reads this, and the take sets it to null, thus it keeps no node alive.
    private static Target[]? unbrokenCycle;

    // The nodes whose rank a walk increased, each with its rank before the walk. A cycle puts each
    // rank back. Only code that holds ListenersLock walks, thus one array serves each walk, as
    // walkFrames does. Each walk clears the entries that it used, and keeps the array only up to
    // MaxWalkFramesToKeep.
    private static RankBefore[] raisedRanks = [];

    // SodaFlow allocates this on first use. Each stream owns a node, but a node needs this
    // only after SodaFlow queues work against it. The last node of a chain has no such
    // work.
    internal List<TransactionInternal.Entry>? Entries;

    // True after a removal moved an entry in Entries. The list then is not in the sequence of the
    // queue, and a change of rank reads the sequence from the queue. See
    // TransactionInternal.Entry.Dispose. The field takes no space, because it fills the padding
    // after the two bools below.
    internal bool EntriesMoved;

    // True while the node has a listener. Node<T> writes this while it holds ListenersLock. A
    // reader that holds a transaction can read it without the lock. See EnsureBiggerThan.
    protected bool HasListeners;

    // True on a demand node. This is a field and not a virtual call, because an input reads it for
    // each target of each firing. The field takes no space, because it fills the padding after the
    // bool above.
    private protected bool UnlinksOnDemand;

    internal int Rank;

    internal Node()
    {
    }

    protected Node(int rank) => this.Rank = rank;

    /// <summary>
    ///     An input of this node fires. A demand node with no listener unlinks from
    ///     its inputs at the end of the transaction. This also applies to a node
    ///     that does not send, such as a filter that drops the value.
    /// </summary>
    internal void InputFiring(TransactionInternal transaction)
    {
        if (this.UnlinksOnDemand && !this.HasListeners)
        {
            this.FiredWithNoListener(transaction);
        }
    }

    private protected virtual void FiredWithNoListener(TransactionInternal transaction)
    {
    }

    internal int AddEntry(TransactionInternal.Entry entry)
    {
        this.Entries ??= [];
        int index = this.Entries.Count;
        this.Entries.Add(entry);
        return index;
    }

    protected static void EnsureBiggerThan(TransactionInternal transaction, Node node, int limit)
    {
        if (node.Rank > limit)
        {
            return;
        }

        int rankBefore = node.Rank;
        node.Rank = limit + 1;

        if (node.Entries is { Count: > 0 })
        {
            transaction.AddRerankNode(node);
        }

        // A node with no listeners has no descendants, and the walk visits nothing. The target
        // of a link in a chain is a new node with no listeners. Thus, this read saves a lock
        // for each link. The read is safe without the lock. Only Link adds a listener, each
        // Link runs in a transaction, and the transaction lock orders this read after that
        // write. An unlisten can clear the flag at the same time. A stale true then causes a
        // walk that finds nothing.
        if (!node.HasListeners)
        {
            return;
        }

        lock (ListenersLock)
        {
            try
            {
                EnsureDescendantsBiggerThan(transaction: transaction, originalNode: node);
            }
            catch
            {
                // The walk put back the rank of each node that it increased. This node is the last.
                node.Rank = rankBefore;

                throw;
            }
        }
    }

    // A walk that goes deep first, with a stack of its own and not a recursion. The recursion used
    // one stack frame for each node in a chain. A chain of 10,000 nodes then stopped the process
    // with a stack overflow, and no code can catch that. This walk visits the nodes in the sequence
    // that the recursion used, and it reads the rank of the parent at the same point. Thus, each node
    // gets the same rank, and a cycle causes the same exception.
    private static void EnsureDescendantsBiggerThan(TransactionInternal transaction, Node originalNode)
    {
        Frame root = new(node: originalNode, targets: originalNode.GetListenerTargetsUnsafe().GetEnumerator());
        Frame[] frames = walkFrames;
        RankBefore[] raised = raisedRanks;
        int depth = 0;
        int usedFrames = 0;
        int raisedCount = 0;

        try
        {
            while (true)
            {
                ref Frame frame = ref depth == 0 ? ref root : ref frames[depth - 1];

                if (!frame.Targets.MoveNext())
                {
                    if (depth == 0)
                    {
                        return;
                    }

                    depth--;
                    continue;
                }

                Node node = frame.Targets.Current.Node;
                int limit = frame.Node.Rank;

                if (ReferenceEquals(objA: originalNode, objB: node))
                {
                    ThrowCycle(root: ref root, frames: frames, depth: depth);
                }

                if (node.Rank > limit)
                {
                    continue;
                }

                if (raisedCount == raised.Length)
                {
                    Array.Resize(array: ref raised, newSize: Math.Max(val1: 4, val2: raisedCount * 2));
                }

                raised[raisedCount++] = new RankBefore(node: node, rank: node.Rank);
                node.Rank = limit + 1;

                if (node.Entries is { Count: > 0 })
                {
                    transaction.AddRerankNode(node);
                }

                if (depth == frames.Length)
                {
                    Array.Resize(array: ref frames, newSize: Math.Max(val1: 4, val2: depth * 2));
                }

                frames[depth] = new Frame(node: node, targets: node.GetListenerTargetsUnsafe().GetEnumerator());
                depth++;
                usedFrames = Math.Max(val1: usedFrames, val2: depth);
            }
        }
        catch
        {
            // A link that fails leaves no link. Thus, each rank goes back, and the graph has the
            // ranks that it had before the link. A rank above the rank of a listener runs the two
            // nodes in the wrong sequence. A merge then fires two times in one transaction. The
            // last increase goes back first, thus a node that the walk increased two times gets its
            // first rank. A node that the walk gave to the transaction to rerank keeps its entries.
            // The rerank then moves them to the rank that they had.
            for (int i = raisedCount - 1; i >= 0; i--)
            {
                raised[i].Node.Rank = raised[i].Rank;
            }

            throw;
        }
        finally
        {
            // A frame refers to a node. Thus, an array that keeps its frames keeps those nodes alive.
            Array.Clear(array: frames, index: 0, length: usedFrames);
            Array.Clear(array: raised, index: 0, length: raisedCount);

            if (frames.Length <= MaxWalkFramesToKeep)
            {
                walkFrames = frames;
            }

            if (raised.Length <= MaxWalkFramesToKeep)
            {
                raisedRanks = raised;
            }
        }
    }

    // The walk found a cycle. Before the throw, this keeps the link that each frame follows. These
    // links go from the node of the walk back to that node. Not inlined, thus the walk stays small.
    [MethodImpl(MethodImplOptions.NoInlining)]
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the array, which the walk gives.
    private static void ThrowCycle(ref Frame root, Frame[] frames, int depth)
    {
        Target[] path = cyclePath.Length > depth ? cyclePath : new Target[depth + 1];
        path[0] = root.Targets.Current;

        for (int i = 0; i < depth; i++)
        {
            path[i + 1] = frames[i].Targets.Current;
        }

        cyclePath = path;
        cyclePathCount = depth + 1;

        throw new DependencyCycleException();
    }

    // A link made a cycle. A link on the path of the cycle can be a selection that a newer selection
    // of this transaction replaces. In the drain, it can also be the selection of a switch whose
    // outer value can still change. Such a link stops. See ICycleBreak. The walk then runs again.
    // Each break stops a different link, thus this ends. With no link to stop, the cycle is real.
    // The walk put back each rank before each throw.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected static bool LinkAfterTheCycleBreaks(TransactionInternal transaction, Node source, Node node)
    {
        while (BreakTheCycle(transaction))
        {
            try
            {
                EnsureBiggerThan(transaction: transaction, node: node, limit: source.Rank);

                return true;
            }
            catch (DependencyCycleException)
            {
                // The next pass reads the new path.
            }
        }

        return false;
    }

    // The path is copied first, because a break can unlink nodes. The static array then holds no
    // node after this, and keeps no node alive.
    private static bool BreakTheCycle(TransactionInternal transaction)
    {
        Target[] path = new Target[cyclePathCount];
        Array.Copy(sourceArray: cyclePath, destinationArray: path, length: cyclePathCount);
        Array.Clear(array: cyclePath, index: 0, length: cyclePathCount);
        cyclePathCount = 0;

        // A cycle on a long chain gives a long path. The array does not keep that size.
        if (cyclePath.Length > MaxWalkFramesToKeep)
        {
            cyclePath = [];
        }

        // The action of the link can stop it. Otherwise, the owner of the node that the link goes
        // into can stop it. A switch of streams and a merge of a list own their output that way.
        foreach (Target link in path)
        {
            if ((link.ReachableAction as ICycleBreak ?? (link.Node as IDemandNode)?.Owner as ICycleBreak)
                    is { } cycleBreak
                && cycleBreak.TryBreak(transaction: transaction, link: link))
            {
                return true;
            }
        }

        unbrokenCycle = path;

        return false;
    }

    // The message names each link of the cycle, from the node of the walk back to that node: the
    // operator, the type of its values, and the method of the function of the user, where the
    // operator has one (G97). The text is made only for the exception that leaves AddLink, thus a
    // cycle that a break solves costs nothing here.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected static DependencyCycleException? NamedCycle()
    {
        Target[]? cycle = unbrokenCycle;
        unbrokenCycle = null;

        if (cycle == null)
        {
            return null;
        }

        System.Text.StringBuilder message = new(DependencyCycleException.DefaultMessage);
        message.Append(" The cycle goes through these operators:");

        foreach (Target link in cycle)
        {
            message.AppendLine().Append("  ").Append(link.Describe());
        }

        return new DependencyCycleException(message.ToString());
    }

    // This gives the targets and does not select their nodes. Thus, a read of them does not
    // allocate a LINQ iterator for each node in a rerank cascade.
    //
    // A rerank holds ListenersLock for its complete cascade. Thus, it could read the live HashSet
    // with the struct enumerator of that set and use no snapshot. A test of that measured no
    // difference, with fan-outs of 200 and 1000 and chains of 200 and 1000. Three of the four
    // tests allocated the same number of bytes. The snapshot has no cost here, because a node
    // with no listeners receives the shared NoListeners array, and a cascade during
    // construction reads only those new nodes. For no saving, that change adds a virtual
    // call for each node, make EnsureDescendantsBiggerThan protected, and make this condition
    // necessary: no code changes the listener set during a cascade. Today the snapshot lets a
    // reader see an older view, and the reader does not throw.
    protected abstract TargetSnapshot<Target> GetListenerTargetsUnsafe();

    // One level of the walk in EnsureDescendantsBiggerThan: a node, and the position in its targets.
    // The walk moves the enumerator through a ref, thus the field is not readonly.
    private struct Frame(in Node node, in TargetSnapshot<Target>.Enumerator targets)
    {
        public readonly Node Node = node;
        public TargetSnapshot<Target>.Enumerator Targets = targets;
    }

    // A node whose rank a walk increased, and its rank before the increase. See raisedRanks.
    private readonly struct RankBefore(in Node node, in int rank)
    {
        public readonly Node Node = node;
        public readonly int Rank = rank;
    }

    public abstract class Target(Node node, bool isActivated)
    {
        public readonly Node Node = node;
        public bool IsActivated = isActivated;

        // True when the action of this link is reachable. The registry asks this of the first
        // attached link of a stream, and not a weak handle to the stream. See
        // StreamNode<T>.Attach.
        internal abstract bool IsAlive { get; }

        // The operator of this link, for the message of a cycle. See CycleDescription.
        internal abstract string Describe();

        /// <summary>The action of this link, or null when the collector removed it.</summary>
        internal abstract object? ReachableAction { get; }

        /// <summary>The node that this link comes from: the input of the link.</summary>
        internal abstract Node SourceNode { get; }
    }
}

internal class Node<T> : Node
{
    public static readonly Node<T> Null = new(NullRank);

    private static readonly Target[] NoListeners = [];

    // A node holds its first listener in a field and allocates the set at the second link.
    // A HashSet is expensive, and a node in a chain has exactly one listener. After the
    // second link, the set holds all the listeners, and the field stays null.
    private Target? firstListener;
    private HashSet<Target>? listeners;
    private int listenersCapacity;

    // A snapshot of the listeners. SodaFlow builds it again when a caller asks for it. Send reads the
    // listener set on each firing, but the set changes only when SodaFlow connects the graph
    // or removes a dead weak reference. Without this snapshot, each firing allocated a new
    // array. A null array is stale, and an empty array is correct. Each write holds
    // ListenersLock and is a volatile write. GetListenersCopy reads it without the lock.
    private Target[]? listenersSnapshot;

    internal Node()
    {
    }

    private Node(int rank)
        : base(rank)
    {
    }

    /// <summary>
    ///     Links an action and a target node to this node.
    /// </summary>
    /// <param name="transaction">The current transaction.</param>
    /// <param name="action">The action to link to this node.</param>
    /// <param name="target">The target node to link to this node.</param>
    /// <returns>
    ///     A tuple. It tells you if the node rank changed, and it contains the
    ///     <see cref="Target" /> object for this link.
    /// </returns>
    internal Target Link(TransactionInternal transaction, object action, Node target)
    {
        Target t = new(action: action, source: this, node: target, isActivated: transaction.TargetsAreActivated);
        this.AddLink(transaction: transaction, t: t);

        return t;
    }

    /// <summary>
    ///     Adds a link that a demand node removed back to this node. The link keeps
    ///     its target object, thus a link again allocates nothing.
    /// </summary>
    /// <param name="transaction">The current transaction.</param>
    /// <param name="t">The link that <see cref="Target.Unlisten" /> stopped.</param>
    internal void Relink(TransactionInternal transaction, Target t)
    {
        t.Restart(transaction.TargetsAreActivated);
        this.AddLink(transaction: transaction, t: t);
    }

    private void AddLink(TransactionInternal transaction, Target t)
    {
        if (!transaction.TargetsAreActivated)
        {
            transaction.AddTargetToActivate(t);
        }

        bool first;

        lock (ListenersLock)
        {
            first = !this.HasListeners;

            if (this.listeners != null)
            {
                this.listeners.Add(t);
                this.listenersCapacity++;
            }
            else if (this.firstListener == null)
            {
                this.firstListener = t;
            }
            else
            {
                this.listeners = [this.firstListener, t];
                this.listenersCapacity = 2;
                this.firstListener = null;
            }

            this.HasListeners = true;
            Volatile.Write(location: ref this.listenersSnapshot, value: null);
        }

        // No lock on the ranks. Each caller holds a transaction, and a transaction holds the
        // transaction lock. Thus, no two walks run at the same time, and no code reads a rank on
        // a different thread. ListenersLock stays, because an unlisten can run with no
        // transaction open.
        try
        {
            EnsureBiggerThan(transaction: transaction, node: t.Node, limit: this.Rank);
        }
        catch (Exception e)
        {
            // A link that makes a cycle throws DependencyCycleException. The caller then gets no
            // listener, thus no code removes this target. With the target in the set, the cycle is
            // live, and one firing goes around it again and again. Thus, the target goes out here,
            // and a link that fails leaves no link. A demand node did not link its inputs again
            // yet. The walk puts back each rank that it increased before it throws. See
            // EnsureDescendantsBiggerThan.
            if (e is not DependencyCycleException
                || !LinkAfterTheCycleBreaks(transaction: transaction, source: this, node: t.Node))
            {
                // A first link did not link the inputs again, thus its removal must not ask for an
                // unlink. A later link leaves other targets, thus RemoveListener does not call
                // LastListenerRemoved either. That call queues an unlink only inside an unlink of
                // this transaction. Thus, no test tells the two branches apart.
                if (first)
                {
                    this.RemoveListenerCore(t);
                }
                else
                {
                    this.RemoveListener(t);
                }

                // The caller gets the same type of exception, with the operators of the cycle. The try
                // above links nothing, thus each cycle that it throws comes from the walk, which keeps
                // the path. Where no path is kept, the caught exception goes on as it is, thus a name
                // that an inner link gave stays.
                if (e is DependencyCycleException && NamedCycle() is { } named)
                {
                    throw named;
                }

                throw;
            }
        }

        // A demand node links its inputs again after the new target has its rank. A link of an input
        // walks through this node to the target, and that walk needs a graph where each target ranks
        // above its node. Before, the inputs linked first, and a walk in the drain then met a target
        // that ranked below this node. That walk did not end, or it found a false cycle (B158).
        if (first)
        {
            try
            {
                this.FirstListenerLinked(transaction);
            }
            catch
            {
                // The link of the inputs runs the function of a derived cell, and that function can
                // throw. The caller then gets no listener, thus no code removes this target. With
                // the target in the set, no subsequent link is the first one, and the node does not
                // link its inputs again. Thus, the target goes out here. The transaction keeps it
                // in its list to activate, which only sets a flag on it.
                this.RemoveListenerCore(t);

                throw;
            }
        }
    }

    // Send calls this for each stream that fires. Thus, a read of a current snapshot does not get
    // ListenersLock. Only a stale snapshot gets the lock, to build a new array. The volatile write
    // of a new array occurs after the writes of its elements. Thus, a reader that gets the array
    // also gets its elements. A Link occurs in a transaction, and the transaction lock orders it
    // before each subsequent Send. Thus, a Send sees each link. An unlisten can occur on a
    // different thread with no transaction. A Send can then read the previous array, as a Send
    // that got the lock immediately before the unlisten did. A queued SendEntry also delivers to a
    // target that an unlisten removes after the Send.
    internal TargetSnapshot<Target> GetListenersCopy()
    {
        if (Volatile.Read(location: ref this.listenersSnapshot) is { } snapshot)
        {
            return new TargetSnapshot<Target>(snapshot);
        }

        lock (ListenersLock)
        {
            return this.GetListenersSnapshotUnsafe();
        }
    }

    internal void RemoveListener(Target target)
    {
        if (this.RemoveListenerCore(target))
        {
            this.LastListenerRemoved();
        }
    }

    /// <summary>
    ///     A link to this node that had no listener. Only a demand node does
    ///     something here. See <see cref="DemandStreamNode{T}" />.
    /// </summary>
    private protected virtual void FirstListenerLinked(TransactionInternal transaction)
    {
    }

    /// <summary>
    ///     The removal of the last listener of this node. Only a demand node does
    ///     something here. See <see cref="DemandStreamNode{T}" />.
    /// </summary>
    private protected virtual void LastListenerRemoved()
    {
    }

    // True when this removal took the last listener.
    private bool RemoveListenerCore(Target target)
    {
        lock (ListenersLock)
        {
            if (this.listeners == null)
            {
                if (this.firstListener == target)
                {
                    this.firstListener = null;
                    this.HasListeners = false;
                    Volatile.Write(location: ref this.listenersSnapshot, value: null);

                    return true;
                }

                return false;
            }

            bool removed = this.listeners.Remove(target);
            this.HasListeners = this.listeners.Count > 0;
            Volatile.Write(location: ref this.listenersSnapshot, value: null);

            // A HashSet does not release space after a removal. Thus, make a new HashSet when
            // that releases a large quantity of space
            if (this.listenersCapacity > 100 && this.listeners.Count < this.listenersCapacity / 2)
            {
                this.listeners = [.. this.listeners];
                this.listenersCapacity = this.listeners.Count;
            }

            return removed && !this.HasListeners;
        }
    }

    // A caller must hold ListenersLock. TargetSnapshot gives no method to change the array,
    // and each snapshot is immutable after SodaFlow builds it. Thus, a caller that
    // reads a previous snapshot after an invalidation sees the listener set from the start of
    // that read. The previous copy for each call gave the same behavior.
    private TargetSnapshot<Target> GetListenersSnapshotUnsafe()
    {
        if (this.listenersSnapshot is not { } snapshot)
        {
            if (this.listeners is { Count: > 0 })
            {
                snapshot = new Target[this.listeners.Count];
                this.listeners.CopyTo(snapshot);
            }
            else if (this.firstListener != null)
            {
                snapshot = [this.firstListener];
            }
            else
            {
                snapshot = NoListeners;
            }

            Volatile.Write(location: ref this.listenersSnapshot, value: snapshot);
        }

        return new TargetSnapshot<Target>(snapshot);
    }

    protected override TargetSnapshot<Node.Target> GetListenerTargetsUnsafe() =>
        this.GetListenersSnapshotUnsafe().AsBaseTargets();

    // A target is also the weak view of the listener that made its link. It holds the source
    // node, thus it can remove itself from that node. It holds the action through a weak
    // reference only, thus it does not keep the listener or the stream alive. Before, an
    // object of its own held the source node and the target for that, one for each link.
    //
    // The action is an IStreamAction<T> or an Action<TransactionInternal, T>, and the code that
    // calls it tests the type. See IStreamAction<T>.
    public new sealed class Target(
        in object action,
        in Node<T> source,
        in Node node,
        in bool isActivated)
        : Node.Target(node: node, isActivated: isActivated), IListenerWithWeakReference
    {
        public readonly WeakReference<object> Action = new(action);

        private readonly Node<T> source = source;

        // Set by Unlisten. A firing that the transaction queued for this link before the stop
        // reads it, and does not run the action. The removal from the node stops only the firings
        // after it. A different thread can stop the link while a queued firing waits, thus it is
        // volatile.
        private volatile bool stopped;

        internal override bool IsAlive => this.Action.TryGetTarget(out _);

        internal override string Describe() => CycleDescription.Of(action: this.ReachableAction, valueType: typeof(T));

        internal override object? ReachableAction => this.Action.TryGetTarget(out object? action) ? action : null;

        internal override Node SourceNode => this.source;

        /// <summary>Gets a value that is true after <see cref="Unlisten" />.</summary>
        internal bool IsStopped => this.stopped;

        // The start of a link again. The unlink and the link again each occur in a transaction, and
        // the queue of a transaction is empty at its end. Thus, no firing that a transaction queued
        // before the stop reads the flag after this.
        internal void Restart(bool isActivated)
        {
            this.IsActivated = isActivated;
            this.stopped = false;
        }

        public void Unlisten()
        {
            // Before the removal. Thus, a firing that reads the flag after this call returns sees
            // the stop.
            this.stopped = true;
            this.source.RemoveListener(this);
        }
    }
}

// The node of a stream. It holds the registry entry of that stream: a weak handle to the
// stream and the weak views of the listeners attached to the stream. The registry holds the
// node, and the sweep reads the handle from it. A node outlives its stream, because the
// targets of the nodes above it hold it. Thus, it can hold the entry. Before, an object of its
// own held the handle and the views, one for each stream. A node that no stream owns, such as
// the node of a gate, is a plain Node<T> and does not pay for the entry. The handle is weak,
// thus the registry does not keep a stream alive. Release frees it.
//
// The node registers on the first attach, and not when the stream is built. The registry
// exists to stop the attached listeners of a dead stream, which unlinks its node from the
// nodes above it. A stream with no attached listener has nothing to stop, and before, its entry
// cost a handle and a registry slot for nothing. The registry also holds the node, and with it
// each target below the node, from a collection to the sweep after it. For a stream with an
// attached listener, the entry held those targets before, through the views. For a sink or a
// stream that is only listened to, it held 40 bytes. A draft that registered each stream made
// each such stream survive a collection with its node. A listener on one stream then cost
// 371 to 521 microseconds per thousand, and a sink 392 to 416. The lazy registration takes
// that back and more, because a sink then allocates no handle at all.
//
// The entry allocates no handle at all when the first attached listener is the target of a link,
// which is the case for each operator. The action of that link is an object that holds the
// stream, and the stream holds the action. Thus, the action is
// reachable when and only when the stream is, and the weak reference in the target answers for
// the stream. This is an invariant that no compiler checks: an operator's output and its first
// attached action must hold each other. If the output does not hold the action, the sweep
// releases the links of a live stream, and the stream stops with no message. If the action does
// not hold the output, and other code keeps the action, the links of a dead stream stay. Each
// action in StreamAction.cs and beside the operators holds its output, and an attach makes the
// output hold the action. The memory test AliveOperatorStreamsSurviveTheSweep holds each shape.
// A first listener that is not a target, such as the composite listener of a lift of a list, keeps
// the handle.
internal class StreamNode<T> : Node<T>, StreamListenerManager.IEntry, IAttachedListeners
{
    private GCHandle streamHandle;

    // The first attached listener sits in a field, because a stream in a chain has exactly one.
    // The list is for the second and later. A demand node links them again and changes them.
    //
    // Two threads read these fields with no lock. The thread of a send reads them in the unlink of
    // a demand node, and the cleanup thread reads them in Release. The unlink and Release read each
    // field into a local one time, and they do not write to the fields. Release does not write null
    // to them. If it did, an unlink that reads the list two times can get null at the second read.
    // LinkAgain reads MoreAttached at each step of its loop. IsStreamAlive, AttachedCount, and
    // UnlinkedInputAt read a field with no local. This is safe, because they do not run at the same
    // time as Release. The sweep calls IsStreamAlive before Release, on the same thread.
    //
    // The fields are not volatile, and Release needs no other order. Because of the registry lock,
    // the sweep sees the first write of Attach. See the comment in Attach. A thread that holds the
    // stream does each subsequent write: a second Attach, or the link again of a demand node.
    // Release runs only after a collection removed the stream. A collection stops each managed
    // thread, thus each such write comes before Release.
    private protected IListenerWithWeakReference? FirstAttached;
    private protected List<IListenerWithWeakReference>? MoreAttached;

    public bool IsStreamAlive =>
        this.FirstAttached is Node.Target target
            ? target.IsAlive
            : this.streamHandle is { IsAllocated: true, Target: not null };

    /// <summary>
    ///     The stream of this node sends a value. A demand node with no listener
    ///     unlinks from its inputs at the end of the transaction.
    /// </summary>
    internal void Sending(TransactionInternal transaction)
    {
        if (!this.HasListeners)
        {
            this.FiredWithNoListener(transaction);
        }
    }

    // The stream is complete when this runs, because a caller attaches a listener to a stream
    // that exists. Thus, the registry cannot find an incomplete stream through the handle.
    internal void Attach(object stream, IListenerWithWeakReference listener)
    {
        // The unlink of a demand node reads these fields on the thread of a send. Only the
        // transaction lock puts that read after this write. Each node keeps the same rule, thus the
        // rule is also correct for a new type of node. See UnsafeAttachListener in Stream.
        if (!TransactionInternal.HasCurrentTransaction())
        {
            throw new InvalidOperationException("A stream attaches its listeners only in a transaction.");
        }

        if (this.FirstAttached == null)
        {
            // The listener and the handle go in before the registration, and not after it. The
            // sweep reads them out of any lock after it finds the node in the registry. Before,
            // a sweep between the registration and the store found no listener and no handle,
            // and read the stream as dead. Its release then stopped the listener that the store
            // put there after that: the link of a live stream. The registration takes the
            // registry lock, which the sweep holds, thus the sweep sees the two stores.
            this.FirstAttached = listener;

            if (listener is not Node.Target)
            {
                this.streamHandle = GCHandle.Alloc(value: stream, type: GCHandleType.Weak);
            }

            StreamListenerManager.Register(this);
        }
        else
        {
            this.MoreAttached ??= [];
            this.MoreAttached.Add(listener);
        }
    }

    // Stops the attached listeners, which disconnects this node from the nodes above it. The stream
    // can still live, and it gets no value after this. An operator whose step reads a loop with no
    // definition stops this way. See OnceGate.
    public void UnlistenAttached()
    {
        this.FirstAttached?.Unlisten();

        List<IListenerWithWeakReference>? more = this.MoreAttached;

        if (more != null)
        {
            foreach (IListenerWithWeakReference l in more)
            {
                l.Unlisten();
            }
        }
    }

    // The sweep calls this after the garbage collector removed the stream. It stops the attached
    // listeners, which disconnects this node from the nodes above it. A stop is safe two times,
    // thus an unlink on a different thread can stop the same listeners at the same time.
    //
    // The fields keep the listeners. The registry no longer holds this node, and the stops remove
    // the links from the nodes above it. Thus, the node and its listeners become garbage together.
    public void Release()
    {
        this.UnlistenAttached();

        if (this.streamHandle.IsAllocated)
        {
            this.streamHandle.Free();
        }
    }
}

// The listeners that a stream attached to its node. An operator whose step reads a loop with no
// definition stops them through this. The node of an operator is a stream node, and the gate has
// only the base type. See OnceGate.
internal interface IAttachedListeners
{
    void UnlistenAttached();
}
