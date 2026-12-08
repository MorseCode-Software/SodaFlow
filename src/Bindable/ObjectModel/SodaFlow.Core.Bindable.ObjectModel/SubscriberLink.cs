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
        ///     its updates. SodaFlow calls this in a transaction, when the first handler
        ///     attaches.
        /// </summary>
        /// <returns>The listener that keeps the subscription alive.</returns>
        IListener Link();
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
    ///         Each change to the handlers runs in a transaction. The transaction lock
    ///         puts the changes in sequence, thus a link and an unlink on two threads
    ///         cannot occur in the incorrect sequence, and this code needs no lock of its
    ///         own. A second lock would also be a deadlock risk: a callback in a
    ///         transaction can dispose a bindable, and that thread already holds the
    ///         transaction lock.
    ///     </para>
    ///     <para>
    ///         The binding thread takes the transaction lock here, and in a sample of the
    ///         cell while no handler is attached. It already takes that lock in each
    ///         write of a value and in each click of a command. This is safe because no
    ///         code that holds the lock waits for the binding thread:
    ///         <see cref="IBindingScheduler.Post" /> must not wait for its action.
    ///     </para>
    /// </remarks>
    /// <typeparam name="THandler">The type of the handlers of the event.</typeparam>
    private sealed class SubscriberLink<THandler>(in ILinkedBindable owner)
        where THandler : Delegate
    {
        private readonly ILinkedBindable owner = owner;

        private THandler? handlers;

        private IListener? listener;

        /// <summary>The attached handlers, or null when none is attached.</summary>
        internal THandler? Handlers => Volatile.Read(ref this.handlers);

        /// <summary>This is true while the bindable listens to its cell.</summary>
        internal bool IsLinked => Volatile.Read(ref this.listener) != null;

        /// <summary>Attaches a handler, and links the bindable when it is the first.</summary>
        internal void Add(THandler? handler) => this.Change(handler: handler, add: true);

        /// <summary>Removes a handler, and unlinks the bindable when it is the last.</summary>
        internal void Remove(THandler? handler) => this.Change(handler: handler, add: false);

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

        private void Change(THandler? handler, bool add)
        {
            if (handler == null || this.owner.IsDisposed)
            {
                return;
            }

            TransactionInternal.Apply(
                code: static (_, _, s) =>
                {
                    s.Self.ChangeInTransaction(handler: s.Handler, add: s.Add);

                    return UnitInternal.Value;
                },
                state: (Self: this, Handler: handler, Add: add));
        }

        private void ChangeInTransaction(THandler handler, bool add)
        {
            if (this.owner.IsDisposed)
            {
                return;
            }

            THandler? before = this.handlers;

            THandler? after = add
                ? (THandler?)Delegate.Combine(a: before, b: handler)
                : (THandler?)Delegate.Remove(source: before, value: handler);

            Volatile.Write(location: ref this.handlers, value: after);

            if (before == null && after != null)
            {
                this.Link();
            }
            else if (before != null && after == null)
            {
                Interlocked.Exchange(location1: ref this.listener, value: null)?.Dispose();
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
