using System;
using System.Collections.Generic;

namespace SodaFlow;

/// <summary>
///     A map of one stream to two streams. The first output takes each value, and
///     the second output takes each value that a filter chooses. The function runs
///     one time for each value, and the two outputs get the same result.
/// </summary>
/// <remarks>
///     <para>
///         Two maps of one source are two targets of the source, and each target
///         costs a queue entry at each firing. This object is one target. It sends
///         the result into the two outputs itself.
///     </para>
///     <para>
///         The function runs only when an output that takes the value has a
///         listener. This object then keeps the value until the end of the
///         transaction. An output that gets its first listener in that
///         transaction gets the result then, as from a map whose output fired with
///         no listener.
///     </para>
///     <para>
///         The link to the source is on demand, as in
///         <see cref="DemandStreamNode{T}" />. When the source fires and no output
///         has a listener, this object unlinks at the end of that transaction. The
///         first listener of an output then links it again, with the firings of
///         the source in that transaction.
///     </para>
///     <para>
///         Each output holds this object, and this object holds the two outputs
///         and the source. The source gets to this object only through a weak view.
///         Thus, one output that a caller holds keeps this object, and the other
///         output, alive. When a caller holds no output, the three go together.
///     </para>
/// </remarks>
/// <typeparam name="T">The type of the values of the source.</typeparam>
/// <typeparam name="TResult">The type of the values of the two outputs.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
internal sealed class TwoOutputMap<T, TResult> : StreamAction<T>, ILastAction
{
    private readonly Func<T, TResult> f;
    private readonly Func<T, bool> choose;
    private bool isUnlinked;
    private bool lastQueued;
    private bool unlinkQueued;

    // The values of this transaction that went to no output, because no output that takes them had a
    // listener. The list stays for the next transaction, and the end of each transaction clears it.
    private List<T>? unsent;

    private TwoOutputMap(IKeepListenersAlive keepListenersAlive, in Func<T, TResult> f, in Func<T, bool> choose)
    {
        this.f = f;
        this.choose = choose;
        this.All = new Stream<TResult>(keepListenersAlive: keepListenersAlive, node: new OutputNode());
        this.Chosen = new Stream<TResult>(keepListenersAlive: keepListenersAlive, node: new OutputNode());
    }

    /// <summary>The output that takes each value.</summary>
    internal Stream<TResult> All { get; }

    /// <summary>The output that takes each value that the filter chooses.</summary>
    internal Stream<TResult> Chosen { get; }

    void ILastAction.Commit(TransactionInternal transaction)
    {
        bool unlinks = this.unlinkQueued;
        this.Forget();

        if (unlinks && !this.isUnlinked && !HasListener(this.All) && !HasListener(this.Chosen))
        {
            this.Unlink(transaction);
        }
    }

    // A transaction that failed did not unlink. The next firing with no listener tries again.
    void ILastAction.Discard(TransactionInternal transaction) => this.Forget();

    /// <summary>
    ///     Makes the map, links it to the source, and attaches it to the two
    ///     outputs, in one transaction. See <c>Stream.LinkAndAttach</c>.
    /// </summary>
    /// <param name="source">The stream of the values.</param>
    /// <param name="f">The function that makes the result of a value.</param>
    /// <param name="choose">True for a value that the second output takes.</param>
    internal static TwoOutputMap<T, TResult> Make(Stream<T> source, Func<T, TResult> f, Func<T, bool> choose) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                Build(transaction: transaction, source: state.Source, f: state.F, choose: state.Choose),
            state: (Source: source, F: f, Choose: choose));

    private static TwoOutputMap<T, TResult> Build(
        TransactionInternal transaction,
        Stream<T> source,
        Func<T, TResult> f,
        Func<T, bool> choose)
    {
        TwoOutputMap<T, TResult> map = new(keepListenersAlive: source.KeepListenersAlive, f: f, choose: choose);

        // The link to the source goes to a node of its own, which has a link to each output and never
        // sends. The walk of the ranks then puts the two outputs, and each node below them, after the
        // source. The links to the outputs carry no value, thus a firing costs no queue entry for them.
        Node<UnitInternal> rankNode = new();
        _ = rankNode.Link(transaction: transaction, action: map, target: map.All.Node);
        _ = rankNode.Link(transaction: transaction, action: map, target: map.Chosen.Node);
        _ = source.Listen(target: rankNode, transaction: transaction, action: map, suppressEarlierFirings: false);
        _ = map.All.UnsafeAttachListener(map);
        _ = map.Chosen.UnsafeAttachListener(map);

        return map;
    }

    /// <inheritdoc />
    public override void Fire(TransactionInternal transaction, T value)
    {
        bool allIsListened = HasListener(this.All);
        bool chosenIsListened = HasListener(this.Chosen);
        bool isChosen = this.choose(value);

        if (!allIsListened && !(isChosen && chosenIsListened))
        {
            (this.unsent ??= []).Add(value);
            this.QueueLast(transaction);

            if (!chosenIsListened)
            {
                this.unlinkQueued = true;
            }

            return;
        }

        // An output with no listener also gets the result. It keeps it as a firing of this transaction,
        // thus a listener that comes later in the transaction gets it.
        TResult result = this.f(value);
        this.All.Send(transaction: transaction, a: result);

        if (isChosen)
        {
            this.Chosen.Send(transaction: transaction, a: result);
        }
    }

    private static bool HasListener(Stream<TResult> stream) => ((OutputNode)stream.Node).IsListened;

    private void QueueLast(TransactionInternal transaction)
    {
        if (!this.lastQueued)
        {
            this.lastQueued = true;
            transaction.Last(this);
        }
    }

    private void Forget()
    {
        this.lastQueued = false;
        this.unlinkQueued = false;
        this.unsent?.Clear();
    }

    // The first listener of an output. The link of the listener runs this before it replays the firings
    // of the output. Thus, a result that this adds as a firing goes to the listener one time.
    private void OutputListened(TransactionInternal transaction, OutputNode node)
    {
        if (this.isUnlinked)
        {
            // No value of this transaction came here while the map was unlinked. The link again replays
            // the firings of the source in this transaction, and each output then gets its values.
            this.isUnlinked = false;

            try
            {
                _ = ((IRelinkable)this).Relink(transaction);
            }
            catch
            {
                this.isUnlinked = true;

                throw;
            }

            return;
        }

        if (this.unsent is not { Count: > 0 } values)
        {
            return;
        }

        Stream<TResult> stream = ReferenceEquals(objA: node, objB: this.All.Node) ? this.All : this.Chosen;
        bool takesEach = ReferenceEquals(objA: stream, objB: this.All);

        // ReSharper disable once ForCanBeConvertedToForeach - A foreach asks for a query, which allocates.
        for (int index = 0; index < values.Count; index++)
        {
            T value = values[index];

            if (takesEach || this.choose(value))
            {
                stream.AddFiring(transaction: transaction, a: this.f(value));
            }
        }
    }

    // An unlink below an output took its last listener. This map then unlinks in the same transaction,
    // as a demand node does.
    private void LastOutputListenerRemoved(TransactionInternal transaction)
    {
        this.unlinkQueued = true;
        this.QueueLast(transaction);
    }

    private void Unlink(TransactionInternal transaction)
    {
        this.isUnlinked = true;
        TransactionInternal? outer = DemandUnlinks.Unlinking;
        DemandUnlinks.Unlinking = transaction;

        try
        {
            this.Dispose();
        }
        finally
        {
            DemandUnlinks.Unlinking = outer;
        }
    }

    /// <summary>The node of an output. It tells the map of its listeners.</summary>
    /// <remarks>
    ///     The node finds the map through the weak view of the link, as a demand
    ///     node finds its owner. A strong reference kept the map alive through the
    ///     rank node, which the source holds.
    /// </remarks>
    private sealed class OutputNode : StreamNode<TResult>
    {
        internal bool IsListened => this.HasListeners;

        private TwoOutputMap<T, TResult>? Map =>
            this.FirstAttached is Node.Target { ReachableAction: TwoOutputMap<T, TResult> map } ? map : null;

        private protected override void FirstListenerLinked(TransactionInternal transaction) =>
            this.Map?.OutputListened(transaction: transaction, node: this);

        // Only an unlink below this node, in the last phase on this thread, unlinks the map here. An
        // unlisten by a caller keeps the link until the source fires. See DemandStreamNode.
        private protected override void LastListenerRemoved()
        {
            if (DemandUnlinks.Unlinking is { } transaction
                && TransactionInternal.GetCurrentTransaction() == transaction)
            {
                this.Map?.LastOutputListenerRemoved(transaction);
            }
        }
    }
}
