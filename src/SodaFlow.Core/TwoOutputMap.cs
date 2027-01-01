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
///         The function runs for each value, as in other operators, with one
///         exception. While the second output has a listener and the first output
///         has none, a value that the second output does not take goes to no
///         output, and the function does not run for it. The map can stay in that
///         state for the life of a fold. This object keeps such a value until the
///         end of the transaction. A first listener of the first output in that
///         transaction gets the result then, as from a map whose output fired with
///         no listener.
///     </para>
///     <para>
///         The link to the source is on demand, as in
///         <see cref="DemandStreamNode{T}" />. When the source fires and neither
///         output has a listener, this object sends the result to the two outputs,
///         as each other operator does. It then unlinks at the end of that
///         transaction, if neither output has a listener then. Thus, at most one
///         run of the function is for no listener. An unlink below an output that
///         takes its last listener also makes this object test the listeners at the
///         end of the transaction. The first listener of an output links it again,
///         with the firings of the source in that transaction.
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
    private readonly Func<T, bool> predicate;
    private bool isUnlinked;
    private bool lastQueued;

    // The values of this transaction that went to no output, because only the second output had a
    // listener, and it does not take them. A first listener of the first output in the transaction gets
    // them, and the list is then empty. The list stays for the next transaction, and the end of each
    // transaction clears it.
    private List<T>? unsent;

    private TwoOutputMap(IKeepListenersAlive keepListenersAlive, Func<T, TResult> f, Func<T, bool> predicate)
    {
        this.f = f;
        this.predicate = predicate;
        this.AllStream = new Stream<TResult>(keepListenersAlive: keepListenersAlive, node: new OutputNode());
        this.ChosenStream = new Stream<TResult>(keepListenersAlive: keepListenersAlive, node: new OutputNode());
    }

    /// <summary>The output that takes each value.</summary>
    internal Stream<TResult> AllStream { get; }

    /// <summary>The output that takes each value that the filter chooses.</summary>
    internal Stream<TResult> ChosenStream { get; }

    void ILastAction.Commit(TransactionInternal transaction)
    {
        this.Forget();

        if (!this.isUnlinked && !HasListener(this.AllStream) && !HasListener(this.ChosenStream))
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
    /// <param name="sourceStream">The stream of the values.</param>
    /// <param name="f">The function that makes the result of a value.</param>
    /// <param name="predicate">True for a value that the second output takes.</param>
    internal static TwoOutputMap<T, TResult> Make(
        Stream<T> sourceStream,
        Func<T, TResult> f,
        Func<T, bool> predicate) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                Build(
                    transaction: transaction,
                    sourceStream: state.SourceStream,
                    f: state.F,
                    predicate: state.Predicate),
            state: (SourceStream: sourceStream, F: f, Predicate: predicate));

    private static TwoOutputMap<T, TResult> Build(
        TransactionInternal transaction,
        Stream<T> sourceStream,
        Func<T, TResult> f,
        Func<T, bool> predicate)
    {
        TwoOutputMap<T, TResult> map =
            new(keepListenersAlive: sourceStream.KeepListenersAlive, f: f, predicate: predicate);

        // The link to the source goes to a node of its own, which has a link to each output and never
        // sends. The walk of the ranks then puts the two outputs, and each node below them, after the
        // source. The links to the outputs carry no value, thus a firing costs no queue entry for them.
        Node<UnitInternal> rankNode = new();
        _ = rankNode.Link(transaction: transaction, action: map, target: map.AllStream.Node);
        _ = rankNode.Link(transaction: transaction, action: map, target: map.ChosenStream.Node);
        _ = sourceStream.Listen(target: rankNode, transaction: transaction, action: map, suppressEarlierFirings: false);
        _ = map.AllStream.UnsafeAttachListener(map);
        _ = map.ChosenStream.UnsafeAttachListener(map);

        return map;
    }

    /// <inheritdoc />
    public override void Fire(TransactionInternal transaction, T value)
    {
        bool allIsListened = HasListener(this.AllStream);
        bool chosenIsListened = HasListener(this.ChosenStream);
        bool isChosen = this.predicate(value);

        if (!allIsListened)
        {
            if (!chosenIsListened)
            {
                // No output has a listener. The map does what each other operator does. It unlinks at the end of
                // the transaction if no listener comes.
                this.QueueLast(transaction);
            }
            else if (!isChosen)
            {
                // Only the second output has a listener, and it does not take the value. The map keeps the value
                // for a first listener of the first output in this transaction, and does not run the function.
                // The end of the transaction clears the list.
                this.QueueLast(transaction);
                (this.unsent ??= []).Add(value);

                return;
            }
        }

        // An output with no listener also gets the result. It keeps it as a firing of this transaction,
        // thus a listener that comes later in the transaction gets it.
        TResult result = this.f(value);
        this.AllStream.Send(transaction: transaction, a: result);

        if (isChosen)
        {
            this.ChosenStream.Send(transaction: transaction, a: result);
        }
    }

    private static bool HasListener(Stream<TResult> stream) => ((OutputNode)stream.Node).IsListened;

    private void QueueLast(TransactionInternal transaction)
    {
        if (!this.lastQueued)
        {
            // The queue first, then the flag. An add that throws, as at an out-of-memory error, then
            // leaves no flag, and the next firing queues the last action again (B154).
            transaction.Last(this);
            this.lastQueued = true;
        }
    }

    private void Forget()
    {
        this.lastQueued = false;
        this.unsent?.Clear();
    }

    // The first listener of an output. The link of the listener runs this before it replays the firings
    // of the output. Thus, a result that this adds as a firing goes to the listener one time. The list
    // holds no value that the second output takes, thus only the first output gets its results. The list
    // is then empty, thus a second first listener of the first output does not add the values again.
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

        if (this.unsent is not { Count: > 0 } values || ReferenceEquals(objA: node, objB: this.ChosenStream.Node))
        {
            return;
        }

        foreach (T value in values)
        {
            this.AllStream.AddFiring(transaction: transaction, a: this.f(value));
        }

        values.Clear();
    }

    // An unlink below an output took its last listener. This map then unlinks in the same transaction,
    // as a demand node does.
    private void LastOutputListenerRemoved(TransactionInternal transaction) => this.QueueLast(transaction);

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
