using System;
using System.Collections.Generic;
using System.Threading;

namespace SodaFlow.Bindable.ObjectModel;

internal static partial class BindableCoreExtensionMethods
{
    /// <summary>
    ///     Projects a <see cref="Cell{T}" /> onto
    ///     <see cref="System.ComponentModel.INotifyPropertyChanged" />.
    /// </summary>
    /// <remarks>
    ///     You can build this on any thread. The building transaction samples the
    ///     initial value when it closes, and the scheduler moves each subsequent
    ///     change to the binding thread. Thus, only the binding thread reads the
    ///     sample and writes the cached value. Only the code that publishes the
    ///     instance puts the building thread and the binding thread in sequence. That
    ///     code must do this in all conditions, because <c>comparer</c> and
    ///     <c>listener</c> are usual fields that a reader needs.
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class OneWayBindableValue<T>
        : BindableValueBase, IOneWayBindableValue<T>, ILastAction, IPostedRefresh
    {
        private readonly IEqualityComparer<T> comparer;

        /// <summary>
        ///     This field is necessary. The subscription is weak, thus this field keeps it
        ///     alive.
        ///     It also keeps the graph above it alive. Do not make it a local variable.
        /// </summary>
        private readonly IListener listener;

        /// <summary>
        ///     The value and the outcome of the newest update, for the posted refresh. See
        ///     <see cref="OnSourceChanged" />.
        /// </summary>
        private readonly SingleWriterSlot<(T Value, TransactionOutcome Outcome)> pending = new();

        /// <summary>The one delegate that each update posts.</summary>
        private readonly Action refresh;

        /// <summary>
        ///     One while a posted refresh did not start. An update that finds it set
        ///     posts nothing, because the refresh that is in the queue reads the slot
        ///     after that update wrote it. See <see cref="OnSourceChanged" />.
        /// </summary>
        private int refreshPosted;

        /// <summary>
        ///     The last value that the binding engine saw. Only the binding thread reads
        ///     and writes it. Call <see cref="ResolveInitialValue" /> before each use.
        /// </summary>
        private T cachedValue;

        /// <summary>
        ///     The sample from the constructor, until the first use of the cached value.
        ///     Then it is null. See <see cref="SampleAtCloseAndListenToUpdates{T}" /> for
        ///     the cause.
        /// </summary>
        private InitialSample<T>? initialValue;

        internal OneWayBindableValue(
            Cell<T> cell,
            IBindingScheduler scheduler,
            IEqualityComparer<T>? comparer)
            : base(scheduler)
        {
            this.Cell = cell ?? throw new ArgumentNullException(nameof(cell));
            this.comparer = comparer ?? EqualityComparer<T>.Default;

            // ReSharper disable once NullableWarningSuppressionIsUsed - Never read. ResolveInitialValue
            // replaces it with the sample before the first use of the cached value.
            this.cachedValue = default!;
            this.refresh = this.Refresh;

            // The attachment of the listener puts this object into the graph before the
            // constructor returns. Thus, the listener can fire while the constructor runs. This
            // occurs when SodaFlow builds this object in a transaction that then updates the
            // same cell. The structure makes this safe, and not the sequence of events.
            // OnSourceChanged does not touch the cached value. It only posts to the scheduler.
            // Thus, the listener cannot write over the sample that this code takes. The scheduled
            // work runs after that, on the binding thread, and a newer update wins.
            (this.initialValue, this.listener) =
                SampleAtCloseAndListenToUpdates(cell: cell, handler: this.OnSourceChanged);
        }

        /// <inheritdoc />
        public Cell<T> Cell { get; }

        /// <summary>True while a posted refresh did not start. A pair reads it.</summary>
        internal bool RefreshWaits => Volatile.Read(ref this.refreshPosted) != 0;

        /// <inheritdoc />
        public T Value
        {
            get
            {
                this.Scheduler.VerifyAccess("IOneWayBindableValue<T>.Value");
                this.ResolveInitialValue();

                return this.cachedValue;
            }
        }

        /// <summary>
        ///     Applies an update. This method always posts and never raises on the calling
        ///     thread, because the callback runs in a transaction. A binding engine that
        ///     responds immediately can come back into the graph from a callback.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         The callback runs while the transaction propagates, and the transaction
        ///         can fail after it. A failure during propagation discards the update of
        ///         the cell, thus the value here is not the value of the cell then. The
        ///         posted refresh asks the transaction for its outcome, and uses the value
        ///         here only when the outcome is known as committed. In each other state
        ///         it reads the cell. See <see cref="TransactionOutcome" /> for why the
        ///         read is correct in each condition, also where a scheduler runs the
        ///         action before the transaction ends.
        ///     </para>
        ///     <para>
        ///         The value and the outcome go into the slot, and the post is the one
        ///         delegate that this object keeps. Before, each update captured the two in
        ///         a closure, which was two objects for each change of each bound property.
        ///         Each refresh reads the newest pair, which can be newer than the update
        ///         that posted it. Thus, a sequence of updates that the binding thread
        ///         drains together announces one time, with the last value, as a two-way
        ///         value does. Before, each refresh carried its own value and the drain
        ///         announced each in sequence. A newer pair is correct at an older refresh.
        ///         The outcome of a transaction that did not end is not committed, thus the
        ///         refresh reads the cell, and the read waits for that transaction. The
        ///         refresh of the newer update then finds no change.
        ///     </para>
        ///     <para>
        ///         An update posts only when no refresh is in the queue. The flag is set
        ///         with the post and cleared when the refresh starts, before it reads the
        ///         slot, and the two are full fences. Thus, an update that finds the flag
        ///         set wrote the slot before the refresh reads it, and an update after the
        ///         clear posts again. A refresh that starts while the transaction of the
        ///         newest update is open on its own thread posts again after that
        ///         transaction releases the lock, also when that transaction fails. A read
        ///         of the cell in that transaction gives the value before the update. That
        ///         occurs when a nested message loop runs the queue from a callback.
        ///     </para>
        /// </remarks>
        private void OnSourceChanged(T newValue)
        {
            this.pending.Write((newValue, TransactionInternal.CurrentOutcome()));
            this.PostRefresh();
        }

        private void PostRefresh()
        {
            if (Interlocked.Exchange(location1: ref this.refreshPosted, value: 1) != 0)
            {
                return;
            }

            TransactionInternal? transaction = TransactionInternal.GetCurrentTransaction();

            if (transaction == null)
            {
                this.PostRefreshWithNoTransaction();

                return;
            }

            // A scheduler that drops the post of a transaction that fails breaks the contract on
            // IBindingScheduler.Post. The discard clears the flag, thus the next update posts again
            // also with such a scheduler. A scheduler that delivers the post after the failure runs
            // one refresh more, which finds no change.
            //
            // SynchronizationContextBindingScheduler needs no discard. It sends its batch also when
            // the transaction fails, and it tells each bindable of a batch that the context refused.
            // Thus, the refresh or Dropped clears the flag, and the transaction keeps no last action.
            if (this.Scheduler is not SynchronizationContextBindingScheduler)
            {
                transaction.Last(this);
            }

            this.Scheduler.Post(this.refresh);
        }

        // With no transaction open, the scheduler posts immediately, and a context can throw from
        // that post. Then no refresh is in the queue, and no discard clears the flag. Thus, the catch
        // clears it. The try is in a method of its own, thus the path in a transaction does not
        // change.
        private void PostRefreshWithNoTransaction()
        {
            try
            {
                this.Scheduler.Post(this.refresh);
            }
            catch
            {
                Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);

                throw;
            }
        }

        void ILastAction.Commit(TransactionInternal transaction)
        {
        }

        void ILastAction.Discard(TransactionInternal transaction) =>
            Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);

        // SynchronizationContextBindingScheduler calls this when the context refuses the batch that
        // holds the refresh.
        void IPostedRefresh.Dropped() => Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);

        private void Refresh()
        {
            Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);

            if (this.IsDisposed)
            {
                return;
            }

            (T newValue, TransactionOutcome outcome) = this.pending.Read();

            // The transaction that is open on this thread is the one that made the newest update.
            // Its outcome is not known, and one transaction runs at a time. A read of the cell in
            // it gives the value before the update, thus the post waits for its close. The
            // scheduler cannot hold the wait: a queue that a nested loop drains runs the post
            // again immediately, in the same transaction.
            //
            // The test is for an outcome that is not known, and not for one that did not commit. A
            // transaction that failed is over, thus a read in the open transaction gives the value
            // that committed. Before, the refresh waited also then, and a drain in a transaction
            // made no progress.
            //
            // The post again runs after the transaction releases the lock, also when it fails.
            // Before, it waited in the post queue of the transaction, and a failure discards that
            // queue. This refresh cleared the flag, and the update found the flag set and
            // registered no discard. Thus, nothing posted again, and the binding kept the value
            // from before the last commit until the next update. Only this rare path allocates the
            // delegate.
            if (!outcome.Known && TransactionInternal.GetCurrentTransaction() != null)
            {
                TransactionInternal.AfterReleaseImpl(this.PostRefresh);

                return;
            }

            this.ResolveInitialValue();
            T authoritative = outcome.Committed ? newValue : this.Cell.SampleImpl();

            if (this.comparer.Equals(x: this.cachedValue, y: authoritative))
            {
                return;
            }

            this.cachedValue = authoritative;
            this.RaiseValueChanged();
        }

        /// <summary>
        ///     Puts the sample from the constructor into the cached value, one time only.
        /// </summary>
        private void ResolveInitialValue()
        {
            if (this.initialValue == null)
            {
                return;
            }

            this.cachedValue = this.initialValue.Read();
            this.initialValue = null;
        }

        protected override void DisposeCore() => this.listener.Dispose();
    }
}
