namespace SodaFlow;

/// <summary>
///     The action of a link: what a node calls with each value that its stream
///     sends. The target of the link holds it through a weak reference.
/// </summary>
/// <remarks>
///     Before, each link held a lambda, which is a closure and a delegate. A
///     listener object kept the delegate alive for the weak reference. An
///     operator now gives one object that holds what the lambda captured, is the
///     action, and is the listener that the output stream attaches. Thus, a link
///     is one object where it was three. A handler that a caller gives to Listen
///     stays a delegate, behind a listener of its own. Thus, the target holds a
///     delegate or an action.
/// </remarks>
/// <typeparam name="T">The type of the values of the stream.</typeparam>
internal interface IStreamAction<in T>
{
    /// <summary>Takes one value of the stream, in the transaction that sends it.</summary>
    void Fire(TransactionInternal transaction, T value);
}

/// <summary>
///     The action of an operator's link, and the listener that the operator's
///     output attaches. <c>Listen</c> links it and sets its target.
/// </summary>
/// <remarks>
///     Dispose removes the target from the source node, and the weak view of
///     this listener is that target, as for a listener around a delegate. A
///     derived type holds the output and the function of its operator as fields.
///     The action also holds its source stream. The output holds the action,
///     thus the source lives while the output does. Then, the registry does not
///     release the source's own links while a consumer of it exists.
/// </remarks>
/// <typeparam name="T">The type of the values of the source stream.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
internal abstract class StreamAction<T> : IStreamAction<T>, IListenerInternal, IRelinkable
{
    // ReSharper disable once NotAccessedField.Local - Holds the source stream, see the remarks.
    private Stream<T>? sourceStream;

    private Node<T>.Target? target;

    /// <summary>
    ///     Records the link that <c>Listen</c> made: the source stream, and the
    ///     target in its node.
    /// </summary>
    internal void Linked(Stream<T> sourceStream, Node<T>.Target target)
    {
        this.sourceStream = sourceStream;
        this.target = target;
    }

    /// <inheritdoc />
    public abstract void Fire(TransactionInternal transaction, T value);

    /// <inheritdoc />
    public void Dispose() => this.target?.Unlisten();

    // ReSharper disable once NullableWarningSuppressionIsUsed - Listen links the action before it gives it to a
    // caller.
    public IListenerWithWeakReference GetListenerWithWeakReference() => this.target!;

    // Links this action to its source again, on the same target node, and gives the new link.
    IListenerWithWeakReference IRelinkable.Relink(TransactionInternal transaction)
    {
        // A stream attaches only an action that it linked, and a demand node links again only its attached
        // actions.
        if (this.sourceStream is not { } sourceStream || this.target is not { } target)
        {
            throw new System.InvalidOperationException("An action that was never linked cannot link again.");
        }

        sourceStream.RelinkAndReplay(transaction: transaction, link: target, action: this);

        return target;
    }
}

/// <summary>An action that can link to its source again.</summary>
internal interface IRelinkable
{
    IListenerWithWeakReference Relink(TransactionInternal transaction);
}

/// <summary>
///     The action that sends each value into a stream. A looped stream takes its
///     definition through one, and a switch of streams takes each inner through
///     one.
/// </summary>
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
internal sealed class SendInto<T>(in Stream<T> outStream) : StreamAction<T>
{
    private readonly Stream<T> outStream = outStream;

    /// <inheritdoc />
    public override void Fire(TransactionInternal transaction, T value) =>
        this.outStream.Send(transaction: transaction, a: value);
}

/// <summary>
///     The action around a handler that a caller gave to <c>Listen</c>. It holds
///     the handler, thus the handler lives while the caller holds this listener.
/// </summary>
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
internal sealed class HandlerAction<T>(in System.Action<T> handler) : StreamAction<T>
{
    private readonly System.Action<T> handler = handler;

    /// <inheritdoc />
    public override void Fire(TransactionInternal transaction, T value) => this.handler(value);
}

/// <summary>
///     The action of <c>ListenOnce</c>. It gives the first firing to the handler,
///     in the transaction of that firing, and stops at the commit.
/// </summary>
/// <remarks>
///     A transaction that fails did not occur. Thus, it does not use up the
///     listener, and the next firing goes to the handler. <c>Once</c> has the same
///     rule. See <c>OnceAction</c>.
/// </remarks>
/// <typeparam name="T">The type of the values of the stream.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
internal sealed class OnceHandlerAction<T>(in System.Action<T> handler) : StreamAction<T>, ILastAction
{
    private readonly System.Action<T> handler = handler;
    private bool fired;

    /// <inheritdoc />
    public override void Fire(TransactionInternal transaction, T value)
    {
        if (this.fired)
        {
            return;
        }

        // Before the handler. Thus, a handler that throws also clears the flag.
        this.fired = true;
        transaction.Last(this);
        this.handler(value);
    }

    void ILastAction.Commit(TransactionInternal transaction) => this.Dispose();

    void ILastAction.Discard(TransactionInternal transaction) => this.fired = false;
}

/// <summary>
///     The action of the one-shot listener of <c>ListenOnceAsync</c>. It gives the
///     first firing whose transaction commits, after that commit.
/// </summary>
/// <remarks>
///     A handler runs in the transaction of the firing, and that transaction can
///     fail after the handler. Thus, this action keeps the value until the
///     after-last actions, which run only when the transaction committed. A
///     transaction that fails drops the value, and the listener waits for the next
///     firing.
/// </remarks>
/// <typeparam name="T">The type of the values of the stream.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
internal sealed class OnceCommittedAction<T>(in System.Action<T> onCommitted) : StreamAction<T>, ILastAction
{
    private readonly System.Action<T> onCommitted = onCommitted;

    // The listener that a caller holds, which this action stops at the commit. It also takes the
    // listener out of the set of its root.
    private IListener? ownerListener;

    // The first firing of the open transaction, and none between two transactions.
    private MaybeInternal<T> firing;

    /// <summary>Gives this action the listener to stop at the commit.</summary>
    internal void Own(IListener listener) => this.ownerListener = listener;

    /// <inheritdoc />
    public override void Fire(TransactionInternal transaction, T value)
    {
        if (this.firing.TryGetValue(out _))
        {
            return;
        }

        this.firing = MaybeInternal.Some(value);
        transaction.AfterLast(this);
    }

    void ILastAction.Commit(TransactionInternal transaction)
    {
        if (!this.firing.TryGetValue(out T value))
        {
            return;
        }

        this.firing = MaybeInternal<T>.None;
        this.ownerListener?.Dispose();
        this.onCommitted(value);
    }

    void ILastAction.Discard(TransactionInternal transaction) => this.firing = MaybeInternal<T>.None;
}
