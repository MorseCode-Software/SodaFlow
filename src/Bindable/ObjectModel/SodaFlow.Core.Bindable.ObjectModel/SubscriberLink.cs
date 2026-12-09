using System;
using System.Threading;

namespace SodaFlow.Bindable.ObjectModel;

internal static partial class BindableCoreExtensionMethods
{
    /// <summary>
    ///     The object that a <see cref="SubscriberLink{THandler}" /> links to the graph.
    /// </summary>
    private interface ILinkedBindable
    {
        /// <summary>This is true after the bindable was disposed.</summary>
        bool IsDisposed { get; }

        /// <summary>
        ///     Takes a sample of the cell at the close of the transaction and listens to
        ///     its updates. SodaFlow calls this in a transaction on the binding thread,
        ///     after the first handler attached.
        /// </summary>
        /// <returns>The listener that keeps the subscription alive.</returns>
        IListener Link();

        /// <summary>
        ///     Raises the event when the sample of the link differs from the last value
        ///     that the bindable gave. A binding that read before it attached, or that
        ///     read while the link was in the queue, then reads the value again. SodaFlow
        ///     calls this on the binding thread, after the transaction of
        ///     <see cref="Link" /> closed.
        /// </summary>
        void AnnounceLink();
    }

    /// <summary>
    ///     The handlers of the event of a bindable, and the listener on its cell while
    ///     one or more handlers are attached.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A bindable listens to its cell only while its event has a handler. Thus,
    ///         a bindable that no binding uses is not in the graph. While no handler is
    ///         attached, the bindable reads its value with a sample of the cell.
    ///     </para>
    ///     <para>
    ///         A change to the handlers takes no lock and does not wait. A binding engine
    ///         can attach a handler while it holds a lock of its own. A callback in a
    ///         transaction can wait for that lock. WPF does both with the table of its
    ///         weak events. Thus, the accessors change the list with an atomic exchange.
    ///         The first handler and the last only put the link in the batch of its
    ///         scheduler. See <see cref="LinkBatch" />.
    ///     </para>
    ///     <para>
    ///         The batch links or unlinks in a transaction, on the binding thread. It
    ///         opens that transaction only when the lock is free. Otherwise, it gives
    ///         its post to the thread that holds the lock, and returns. That thread
    ///         posts the batch again when it frees the lock. Thus, the binding thread
    ///         never waits for a transaction on a different thread. This is also true
    ///         with a scheduler that runs a post in the call. When the sample of the
    ///         link differs from the last value that the bindable gave, the batch
    ///         raises the event. Until the batch runs, a read gives that last value, or
    ///         the value at the construction, and waits for nothing.
    ///     </para>
    ///     <para>
    ///         The batch reads the handlers when it runs, in its transaction. It then
    ///         makes the link agree with them. Thus, a first handler and a last handler
    ///         give the same result in each sequence. The transaction lock puts two
    ///         runs on two threads in sequence. A post from a transaction waits until
    ///         that transaction releases the lock. Thus, a scheduler that drops the
    ///         posts of a failed transaction does not drop it.
    ///     </para>
    /// </remarks>
    /// <typeparam name="THandler">The type of the handlers of the event.</typeparam>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this class is. The interface says only what the batch needs from it.
    private sealed class SubscriberLink<THandler> : IBatchedLink
        where THandler : Delegate
    {
        private readonly ILinkedBindable owner;

        private readonly IBindingScheduler scheduler;

        // The batch of the scheduler. The first link or unlink finds it. Two threads find the
        // same batch, thus a race here has no effect.
        private LinkBatch? batch;

        private THandler? handlers;

        // One while the link is in its batch and the batch did not take it.
        private int inBatch;

        private IListener? listener;

        internal SubscriberLink(ILinkedBindable owner, IBindingScheduler scheduler)
        {
            this.owner = owner;
            this.scheduler = scheduler;
        }

        /// <inheritdoc />
        public IBatchedLink? NextInBatch { get; set; }

        /// <summary>The attached handlers, or null when none is attached.</summary>
        internal THandler? Handlers => Volatile.Read(ref this.handlers);

        /// <summary>This is true while the bindable listens to its cell.</summary>
        internal bool IsLinked => Volatile.Read(ref this.listener) != null;

        /// <summary>
        ///     This is true while a handler is attached and the bindable listens to its
        ///     cell. A read uses the cached value only then.
        /// </summary>
        internal bool IsFollowed => Volatile.Read(ref this.handlers) != null && Volatile.Read(ref this.listener) != null;

        /// <summary>
        ///     Attaches a handler, and puts the link in the batch when it is the first.
        /// </summary>
        internal void Add(THandler? handler)
        {
            if (handler == null || this.owner.IsDisposed)
            {
                return;
            }

            (THandler? before, _) = this.Change(handler: handler, add: true);

            // Dispose can run on a different thread. It records the disposal and then takes the
            // handlers. This code stores the handler and then reads the disposal. The two are full
            // fences, thus one of the two threads finds the handler of the other.
            if (this.owner.IsDisposed)
            {
                Interlocked.Exchange(location1: ref this.handlers, value: null);

                return;
            }

            if (before == null)
            {
                this.Enqueue();
            }
        }

        /// <summary>
        ///     Removes a handler, and puts the unlink in the batch when it is the last.
        /// </summary>
        internal void Remove(THandler? handler)
        {
            if (handler == null || this.owner.IsDisposed)
            {
                return;
            }

            (THandler? before, THandler? after) = this.Change(handler: handler, add: false);

            if (before != null && after == null)
            {
                this.Enqueue();
            }
        }

        /// <summary>
        ///     Unlinks the bindable and removes each handler. The owner calls this after it
        ///     records its disposal.
        /// </summary>
        /// <returns>The handlers that were attached.</returns>
        internal THandler? Dispose()
        {
            Interlocked.Exchange(location1: ref this.listener, value: null)?.Dispose();

            return Interlocked.Exchange(location1: ref this.handlers, value: null);
        }

        // Changes the list with an atomic exchange, and answers with the list before and after the
        // change.
        private (THandler? Before, THandler? After) Change(THandler handler, bool add)
        {
            THandler? before = Volatile.Read(ref this.handlers);

            while (true)
            {
                THandler? after = add
                    ? (THandler?)Delegate.Combine(a: before, b: handler)
                    : (THandler?)Delegate.Remove(source: before, value: handler);

                THandler? found =
                    Interlocked.CompareExchange(location1: ref this.handlers, value: after, comparand: before);

                if (ReferenceEquals(objA: found, objB: before))
                {
                    return (before, after);
                }

                before = found;
            }
        }

        /// <inheritdoc />
        public void Enqueue()
        {
            // A change of the handlers stores them and then sets this mark. The batch clears the
            // mark and then reads the handlers. The two are full fences, thus a change that finds
            // the mark set is read by the batch.
            if (Interlocked.Exchange(location1: ref this.inBatch, value: 1) != 0)
            {
                return;
            }

            (this.batch ??= LinkBatch.Of(this.scheduler)).Add(this);
        }

        /// <inheritdoc />
        public void LeaveBatch() => Interlocked.Exchange(location1: ref this.inBatch, value: 0);

        /// <inheritdoc />
        public void AnnounceLink() => this.owner.AnnounceLink();

        /// <inheritdoc />
        public void DropListener() => Interlocked.Exchange(location1: ref this.listener, value: null)?.Dispose();

        /// <inheritdoc />
        public bool SyncInTransaction()
        {
            if (this.owner.IsDisposed)
            {
                return false;
            }

            switch (Volatile.Read(ref this.handlers) != null)
            {
                case true when !this.IsLinked:
                    this.Link();

                    return !this.owner.IsDisposed;
                case true:
                    return false;
                default:
                    Interlocked.Exchange(location1: ref this.listener, value: null)?.Dispose();

                    return false;
            }
        }

        private void Link()
        {
            Interlocked.Exchange(location1: ref this.listener, value: this.owner.Link())?.Dispose();

            // Dispose can run on a different thread with no transaction. It records the disposal
            // and then removes the listener. This code stores the listener and then reads the
            // disposal. The two exchanges are full fences, thus one of the two threads finds the
            // listener of the other, and that thread disposes it.
            if (!this.owner.IsDisposed)
            {
                return;
            }

            // ReSharper disable once ConstantConditionalAccessQualifier - Dispose on a different thread can take the listener first.
            Interlocked.Exchange(location1: ref this.listener, value: null)?.Dispose();
            Interlocked.Exchange(location1: ref this.handlers, value: null);
        }
    }
}
