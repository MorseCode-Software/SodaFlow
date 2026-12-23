namespace SodaFlow;

/// <summary>
///     A listener whose target can change while the listener itself stays the
///     same.
/// </summary>
/// <remarks>
///     A switch holds the link to its current inner source in one. The output of
///     the switch attaches it one time, and each selection calls
///     <see cref="SetListener" />.
/// </remarks>
internal sealed class MutableListener : IListenerInternal
{
    private readonly WeakMutableListener weakMutableListener = new();
    private IListenerInternal? listener;

    // False until the first SetListener. A switch reads it after a failed transaction, to find a
    // first selection that the failure discarded.
    internal bool HasListener => this.listener != null;

    public void Dispose() => this.listener?.Dispose();

    public IListenerWithWeakReference GetListenerWithWeakReference() => this.weakMutableListener;

    // The previous target stops after this code sets the new target. Thus, a reader of this
    // listener never finds it with no target between the two. A set of the target that this
    // listener holds now stops nothing. Otherwise, a second set of one listener stops it with no
    // message.
    internal void SetListener(IListenerInternal listener)
    {
        IListenerInternal? previousListener = this.listener;

        if (ReferenceEquals(objA: previousListener, objB: listener))
        {
            return;
        }

        this.listener = listener;
        this.weakMutableListener.WeakListener = listener.GetListenerWithWeakReference();
        previousListener?.Dispose();
    }

    internal bool Holds(IListenerInternal listener) => ReferenceEquals(objA: this.listener, objB: listener);

    // Stops the listener and holds no listener after it. A switch stops its previous selection before
    // the link of the new one, when the new link of a different switch made a cycle through it. See
    // ICycleBreak.
    internal void Release()
    {
        IListenerInternal? previousListener = this.listener;
        this.listener = null;
        this.weakMutableListener.WeakListener = null;
        previousListener?.Dispose();
    }

    private sealed class WeakMutableListener : IListenerWithWeakReference
    {
        public IListenerWithWeakReference? WeakListener;

        void IListenerWithWeakReference.Unlisten() => this.WeakListener?.Unlisten();
    }
}
