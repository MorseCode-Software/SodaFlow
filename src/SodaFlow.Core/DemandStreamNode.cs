using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace SodaFlow;

/// <summary>
///     The node of a stream that links to its inputs only while it has a
///     listener.
/// </summary>
/// <remarks>
///     <para>
///         Each attached listener of this node must be the link of an input, and the
///         action of that link must be able to link again. A merge is such a stream.
///     </para>
///     <para>
///         The unlink is lazy. An unlisten does not unlink. The node unlinks when an
///         input fires and the node has no listener, at the end of that transaction.
///         Thus, a listener that goes and comes back before an input fires finds the
///         links that it left. The two then cost the same as with no unlink. A node
///         that nothing observes works one more time, and then stops.
///     </para>
///     <para>
///         The unlink occurs in the last phase of the transaction. Thus, a listener
///         that comes back in the same transaction finds the links that it left. A
///         replay then cannot give the firing of an input to the stream two times. An
///         unlink in the last phase also unlinks each node of this type below it
///         that loses its last listener. Thus, a chain unlinks in one transaction.
///     </para>
/// </remarks>
/// <typeparam name="T">The type of the values of the stream.</typeparam>
internal sealed class DemandStreamNode<T> : StreamNode<T>, ILastAction, IDemandNode
{
    // The count of the pins on this node. See Pin.
    private int pins;

    private bool unlinkQueued;

    // The depth of the calls that link the inputs of a node again. Past this depth, a loop does it.
    private const int MaxLinkDepth = 64;

    internal DemandStreamNode() => this.UnlinksOnDemand = true;

    /// <summary>True when this node has no link to its inputs.</summary>
    internal bool IsUnlinked { get; private set; }

    bool IDemandNode.IsUnlinked => this.IsUnlinked;

    object? IDemandNode.Owner => this.FirstAttached is Node.Target target ? target.ReachableAction : null;

    int IDemandNode.AttachedCount =>
        this.FirstAttached is null ? 0 : 1 + (this.MoreAttached?.Count ?? 0);

    void ILastAction.Commit(TransactionInternal transaction) => this.UnlinkIfUnused(transaction);

    // A transaction that failed did not unlink. The next firing with no listener tries again.
    void ILastAction.Discard(TransactionInternal transaction) => this.unlinkQueued = false;

    private protected override void FiredWithNoListener(TransactionInternal transaction)
    {
        if (this.IsUnlinked || this.unlinkQueued)
        {
            return;
        }

        this.unlinkQueued = true;
        transaction.Last(this);
    }

    // The first listener of a node that is unlinked links it to its inputs again, and each input that
    // is unlinked also. An input that links again must have its own inputs linked first, because the
    // owner reads its value from them. Thus, the inputs link from the top down. A call for each input
    // links a graph that is not deep, and allocates nothing. Past the depth limit, a loop with a
    // stack of its own does the work. Thus, a long chain of nodes does not overflow the stack.
    private protected override void FirstListenerLinked(TransactionInternal transaction)
    {
        if (this.IsUnlinked)
        {
            this.LinkFromTheTopInAWalk(transaction);
        }
    }

    // A node that is unlinked with a listener links again for its next listener, as for the first.
    // That occurs after a link of the inputs failed on a cycle, because the selection of a switch
    // keeps its link to this node. In a walk, a link to a node of the walk is part of that walk.
    // The selection of a switch that links again is such a link. A second walk from it enters the
    // first walk again, thus a walk that is open is the mark that stops it.
    private protected override void LaterListenerLinked(TransactionInternal transaction)
    {
        if (this.IsUnlinked && DemandWalks.Open == 0)
        {
            this.LinkFromTheTopInAWalk(transaction);
        }
    }

    private void LinkFromTheTopInAWalk(TransactionInternal transaction)
    {
        DemandWalks.Open++;

        try
        {
            LinkFromTheTop(node: this, transaction: transaction, depth: 0);
        }
        finally
        {
            DemandWalks.Open--;
        }
    }

    // Links each unlinked input of the node, then the node. A node that two paths get to links one
    // time, because the second path finds it linked.
    private static void LinkFromTheTop(IDemandNode node, TransactionInternal transaction, int depth)
    {
        for (int index = 0; index < node.AttachedCount; index++)
        {
            if (node.UnlinkedInputAt(index) is not { } input)
            {
                continue;
            }

            if (depth < MaxLinkDepth)
            {
                LinkFromTheTop(node: input, transaction: transaction, depth: depth + 1);
            }
            else
            {
                foreach (IDemandNode above in UnlinkedNodesFromTheTop(input))
                {
                    above.LinkAgain(transaction);
                }
            }
        }

        node.LinkAgain(transaction);
    }

    IDemandNode? IDemandNode.UnlinkedInputAt(int index) =>
        (index == 0 ? this.FirstAttached : this.MoreAttached?[index - 1]) switch
        {
            Node.Target { SourceNode: IDemandNode { IsUnlinked: true } input } => input,
            Node.Target => null,

            // A switch links to its selection through a listener that is not a target. The owner gives
            // the node of the selection, thus the selection also links before the switch.
            _ => this.FirstAttached is Node.Target { ReachableAction: IDemandOwnerWithSelection owner }
                ? owner.UnlinkedSelection
                : null
        };

    // This node links to its inputs again. Each input that is a demand node is linked when this
    // runs. A throw from the owner leaves this node unlinked, and each node above it that linked in
    // this walk has no listener. The next firing of such a node unlinks it again.
    void IDemandNode.LinkAgain(TransactionInternal transaction) => this.LinkAgain(transaction);

    private void LinkAgain(TransactionInternal transaction)
    {
        if (!this.IsUnlinked)
        {
            return;
        }

        // The owner reads its value from the inputs before the links come back, because the node is
        // unlinked until the next statement. The node finds the owner through the action of its first
        // link, which it holds weakly. A strong reference kept each derived behavior alive through
        // the link from its source.
        if (this.FirstAttached is Node.Target { ReachableAction: IDemandOwner owner })
        {
            owner.Relinking(transaction);
        }

        this.IsUnlinked = false;
        this.UnlinkedWithAListener = false;

        try
        {
            this.FirstAttached = Relink(transaction: transaction, view: this.FirstAttached);

            if (this.MoreAttached != null)
            {
                for (int index = 0; index < this.MoreAttached.Count; index++)
                {
                    // ReSharper disable once NullableWarningSuppressionIsUsed - The list holds no null, and a link again gives a link.
                    this.MoreAttached[index] = Relink(transaction: transaction, view: this.MoreAttached[index])!;
                }
            }
        }
        catch
        {
            // The link of an input is the first link of that input when it is a node of this type.
            // The function of its owner can then throw. This node then has links to some inputs
            // only, and IsUnlinked is false. Thus, no subsequent first link links it again. The
            // unlink returns the node and its inputs to the state before this call. The unlisten
            // of a link that did not link again does nothing.
            this.Unlink(transaction);

            // A listener that stays, such as the link of a selection, does not link the node
            // again. Thus, the next listener must. See LaterListenerLinked.
            this.UnlinkedWithAListener = this.HasListeners;

            throw;
        }
    }

    /// <summary>
    ///     Links this node to its inputs when it is unlinked, and keeps it linked
    ///     until <see cref="Unpin" />, also while it has no listener.
    /// </summary>
    /// <remarks>
    ///     A caller that links this node in the last phase pins it in the drain.
    ///     The inputs then link again in the drain, where that code is correct. No
    ///     unlink in the last phase then comes before the link of the caller. A
    ///     throw from the link of the inputs adds no pin.
    /// </remarks>
    // Each selection of SwitchS calls this. With the count of the pins, the JIT of .NET 10 keeps the
    // call if the attribute is not there.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Pin(TransactionInternal transaction)
    {
        this.FirstListenerLinked(transaction);
        this.pins++;
        DemandPins.Count++;
    }

    /// <summary>
    ///     Removes one pin. A node with no listener stays linked until an input
    ///     fires, as after an unlisten.
    /// </summary>
    internal void Unpin()
    {
        this.pins--;
        DemandPins.Count--;
    }

    // Only an unlink above this node, in the last phase on this thread, unlinks it here. An
    // unlisten by a caller keeps the links until an input fires.
    //
    // The unlink goes in the queue of last actions and does not run here. The drain of that queue
    // runs an action that an action adds, thus a chain also unlinks in one transaction. A call
    // here makes one stack frame for each node, and a long chain then overflows the stack.
    private protected override void LastListenerRemoved()
    {
        if (DemandUnlinks.Unlinking is { } transaction
            && TransactionInternal.GetCurrentTransaction() == transaction
            && !this.unlinkQueued)
        {
            this.unlinkQueued = true;
            transaction.Last(this);
        }
    }

    // Each node that is unlinked and that the root gets to through unlinked inputs, the root also,
    // each after its inputs. The walk is a depth-first walk with a stack of its own, and a node
    // goes in the list after each of its inputs. A node that two paths get to goes in one time.
    private static List<IDemandNode> UnlinkedNodesFromTheTop(IDemandNode root)
    {
        List<IDemandNode> order = [];
        HashSet<IDemandNode> seen = [root];
        Stack<(IDemandNode Node, int Next)> walk = new();
        walk.Push((root, 0));

        while (walk.Count > 0)
        {
            (IDemandNode node, int next) = walk.Pop();

            if (next == node.AttachedCount)
            {
                order.Add(node);

                continue;
            }

            walk.Push((node, next + 1));

            if (node.UnlinkedInputAt(next) is { } input && seen.Add(input))
            {
                walk.Push((input, 0));
            }
        }

        return order;
    }

    private static IListenerWithWeakReference?
        Relink(TransactionInternal transaction, IListenerWithWeakReference? view) =>
        view is Node.Target { ReachableAction: IRelinkable action } ? action.Relink(transaction) : view;

    private void UnlinkIfUnused(TransactionInternal transaction)
    {
        this.unlinkQueued = false;

        if (this.HasListeners || this.IsUnlinked || this.pins > 0)
        {
            return;
        }

        this.Unlink(transaction);
    }

    private void Unlink(TransactionInternal transaction)
    {
        this.IsUnlinked = true;
        TransactionInternal? outer = DemandUnlinks.Unlinking;
        DemandUnlinks.Unlinking = transaction;

        // The cleanup thread can release this node at this time. Thus, each field is read one time.
        // See the fields in StreamNode.
        IListenerWithWeakReference? first = this.FirstAttached;
        List<IListenerWithWeakReference>? more = this.MoreAttached;

        try
        {
            first?.Unlisten();

            if (more != null)
            {
                foreach (IListenerWithWeakReference l in more)
                {
                    l.Unlisten();
                }
            }
        }
        finally
        {
            DemandUnlinks.Unlinking = outer;
        }

        if (first is Node.Target { ReachableAction: IDemandOwner owner })
        {
            owner.Unlinked(transaction);
        }
    }
}

/// <summary>
///     The owner of a <see cref="DemandStreamNode{T}" /> whose stored value becomes
///     stale while the node is unlinked. A derived behavior is such an owner.
/// </summary>
internal interface IDemandOwner
{
    /// <summary>
    ///     The node links again. The owner reads its value from its inputs and
    ///     keeps it, because the links give it only the changes after this. A
    ///     switch of streams selects again.
    /// </summary>
    void Relinking(TransactionInternal transaction);

    /// <summary>
    ///     The node unlinked in this transaction. A derived behavior keeps its
    ///     committed value for the first read after this.
    /// </summary>
    void Unlinked(TransactionInternal transaction);
}

/// <summary>
///     The owner of a <see cref="DemandStreamNode{T}" /> that links to an input
///     through a listener that is not a <see cref="Node.Target" />. A switch links
///     to its selection through such a listener.
/// </summary>
internal interface IDemandOwnerWithSelection
{
    /// <summary>
    ///     The node of the selection when it is a demand node that is unlinked,
    ///     and otherwise null.
    /// </summary>
    IDemandNode? UnlinkedSelection { get; }
}

/// <summary>
///     A <see cref="DemandStreamNode{T}" /> of a type that the walk of a link
///     again does not know.
/// </summary>
internal interface IDemandNode
{
    /// <summary>True when the node has no link to its inputs.</summary>
    bool IsUnlinked { get; }

    /// <summary>The count of the attached links of the node.</summary>
    int AttachedCount { get; }

    /// <summary>
    ///     The action of the first attached link, or null. That action owns the node.
    ///     See <see cref="IDemandOwner" />.
    /// </summary>
    object? Owner { get; }

    /// <summary>
    ///     The input of an attached link when that input is a demand node that is
    ///     unlinked, and otherwise null.
    /// </summary>
    IDemandNode? UnlinkedInputAt(int index);

    /// <summary>
    ///     Links the node to its inputs again, when it is unlinked. Each unlinked
    ///     input must be linked first.
    /// </summary>
    void LinkAgain(TransactionInternal transaction);
}

/// <summary>The state of an unlink across the nodes of a chain.</summary>
/// <summary>
///     The count of the pins on all <see cref="DemandStreamNode{T}" /> nodes.
/// </summary>
/// <remarks>
///     Only the thread that holds the transaction lock writes it. A pin stays only
///     in the transaction that adds it. Thus, each transaction starts with zero.
///     After each test, the tests read it at the start of a transaction. A value
///     that is not zero shows a pin that a transaction did not remove. The node
///     is generic, thus the count is in a class of its own.
/// </remarks>
internal static class DemandPins
{
    internal static int Count;
}

file static class DemandWalks
{
    /// <summary>
    ///     The count of the walks that link demand nodes again and that did not
    ///     end. Each walk runs in a transaction, thus only the thread that holds
    ///     the transaction lock reads or writes it.
    /// </summary>
    internal static int Open;
}

internal static class DemandUnlinks
{
    /// <summary>
    ///     The transaction that unlinks a <see cref="DemandStreamNode{T}" /> or a
    ///     <see cref="TwoOutputMap{T,TResult}" /> now, or null. Only the thread
    ///     that holds the transaction lock writes it. A different thread can read
    ///     it, and does not find its own transaction there.
    /// </summary>
    /// <remarks>
    ///     A static field and not a field of the transaction, because a field of
    ///     the transaction cost each transaction 8 bytes.
    /// </remarks>
    internal static TransactionInternal? Unlinking;
}
