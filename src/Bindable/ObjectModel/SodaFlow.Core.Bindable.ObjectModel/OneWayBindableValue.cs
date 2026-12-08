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
    ///     You can build this on any thread. The build takes the value of the cell. See
    ///     <see cref="SampleAtTheBuild{T}" />. The first handler of
    ///     <c>PropertyChanged</c> posts the link to the cell. The transaction of that
    ///     link samples the value when it closes, and the scheduler moves each
    ///     subsequent change to the binding thread. Thus, only the binding thread reads
    ///     the sample and writes the cached value. While no handler is attached, the
    ///     bindable is not in the graph, and <c>Value</c> reads a sample of the cell.
    ///     While the posted link is in the queue, <c>Value</c> gives the last value
    ///     that the bindable gave, or the value at the build, and does not wait.
    ///     Only the code that publishes the instance puts the building thread and the
    ///     binding thread in sequence. That code must do this in all conditions,
    ///     because <c>comparer</c> is a usual field that a reader needs.
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class OneWayBindableValue<T> : BindableValueBase, IOneWayBindableValue<T>, ILastAction
    {
        private readonly IEqualityComparer<T> comparer;

        /// <summary>
        ///     The value, the outcome, and the link of the newest update, for the posted
        ///     refresh. See <see cref="OnSourceChanged" />.
        /// </summary>
        private readonly SingleWriterSlot<(T Value, TransactionOutcome Outcome, int Link)> pending = new();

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
        ///     True after <see cref="cachedValue" /> got a value from a sample or a link.
        ///     Only the binding thread reads and writes it.
        /// </summary>
        private bool hasValue;

        /// <summary>
        ///     The sample from the newest link, until the first use of the cached value
        ///     after that link. Then it is null. See
        ///     <see cref="SampleAtCloseAndListenToUpdates{T}" /> for the cause. A link can
        ///     occur on any thread, thus each access is atomic.
        /// </summary>
        private InitialSample<T>? initialValue;

        /// <summary>
        ///     True when the bindable gave a value before the newest link, and the link
        ///     must announce a sample that differs from it. See <see cref="AnnounceLink" />.
        ///     Only the binding thread reads and writes it.
        /// </summary>
        private bool announceAtLink;

        /// <summary>
        ///     The last value that the bindable gave before the newest link. Only the
        ///     binding thread reads and writes it.
        /// </summary>
        private T valueBeforeLink;

        /// <summary>
        ///     The count of the links. An update records the link that it came from, and a
        ///     refresh ignores an update from a previous link. That update can be older
        ///     than the sample of the newest link.
        /// </summary>
        private int links;

        internal OneWayBindableValue(
            Cell<T> cell,
            IBindingScheduler scheduler,
            IEqualityComparer<T>? comparer)
            : base(scheduler)
        {
            this.Cell = cell ?? throw new ArgumentNullException(nameof(cell));
            this.comparer = comparer ?? EqualityComparer<T>.Default;

            // A read while the link of the first handler is in the queue gives this value, and
            // does not wait. In a transaction, the value comes at its close, and
            // ResolveInitialValue puts it here before the first use.
            this.initialValue = SampleAtTheBuild(cell: cell, value: out this.cachedValue);
            this.hasValue = this.initialValue == null;

            // ReSharper disable once NullableWarningSuppressionIsUsed - Read only while announceAtLink is true.
            this.valueBeforeLink = default!;
            this.refresh = this.Refresh;
        }

        /// <inheritdoc />
        public Cell<T> Cell { get; }

        /// <inheritdoc />
        public T Value
        {
            get
            {
                this.Scheduler.VerifyAccess("IOneWayBindableValue<T>.Value");

                // A binding engine reads right after it attaches its handler, before the posted
                // link runs. That read gives the last value given, or the value at the build. It
                // does not wait for a transaction on a different thread. A layout pass waits for
                // that read. Thus, a wait there holds the view for the full time of a long
                // transaction. The link then raises the event when its sample differs. A disposed
                // bindable does not follow its cell, thus it gives the same value.
                if (this.HasHandlers || this.IsDisposed)
                {
                    this.ResolveInitialValue();

                    return this.cachedValue;
                }

                // With no handler, no update reaches this object and nothing corrects a value
                // that it keeps. Thus, the value comes from the cell, and the sample waits for a
                // transaction that is open on a different thread. The same holds after the last
                // handler, until its posted unlink runs.
                return this.ReadUnlinked();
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
            this.pending.Write((newValue, TransactionInternal.CurrentOutcome(), Volatile.Read(ref this.links)));
            this.PostRefresh();
        }

        /// <summary>
        ///     Takes a sample of the cell at the close of the transaction and listens to
        ///     its updates. The attachment of the listener can make it fire before this
        ///     method returns, when the transaction then updates the same cell.
        ///     <see cref="OnSourceChanged" /> does not touch the cached value. It only
        ///     posts to the scheduler. Thus, the listener cannot write over the sample. The
        ///     scheduled work runs after that, on the binding thread, and a newer update
        ///     wins.
        /// </summary>
        /// <returns>The listener, which keeps the subscription alive.</returns>
        // ReSharper disable once InheritdocConsiderUsage - This states what the base does not: the listener can fire before the return.
        public override IListener Link()
        {
            Interlocked.Increment(ref this.links);

            // The value that the bindable gave last, before the link writes over it. A read with
            // no handler gave a sample, and a previous link gave its own values. A read while
            // this link was in the queue gave the value at the build, and put it here. With no
            // read since a build in a transaction, nothing was given, and the link announces
            // nothing.
            this.announceAtLink = this.hasValue;
            this.valueBeforeLink = this.cachedValue;

            (InitialSample<T> sample, IListener listener) =
                SampleAtCloseAndListenToUpdates(cell: this.Cell, handler: this.OnSourceChanged);

            Interlocked.Exchange(location1: ref this.initialValue, value: sample);

            return listener;
        }

        /// <inheritdoc />
        public override void AnnounceLink()
        {
            if (!this.announceAtLink)
            {
                return;
            }

            this.announceAtLink = false;
            this.ResolveInitialValue();

            T before = this.valueBeforeLink;

            // ReSharper disable once NullableWarningSuppressionIsUsed - The field keeps no value alive after this.
            this.valueBeforeLink = default!;

            if (this.comparer.Equals(x: before, y: this.cachedValue))
            {
                return;
            }

            this.RaiseValueChanged();
        }

        private void PostRefresh()
        {
            if (Interlocked.Exchange(location1: ref this.refreshPosted, value: 1) != 0)
            {
                return;
            }

            // A scheduler that drops the post of a transaction that fails breaks the contract on
            // IBindingScheduler.Post. The discard clears the flag, thus the next update posts again
            // also with such a scheduler. A scheduler that delivers the post after the failure runs
            // one refresh more, which finds no change.
            TransactionInternal.GetCurrentTransaction()?.Last(this);
            this.Scheduler.Post(this.refresh);
        }

        void ILastAction.Commit(TransactionInternal trans)
        {
        }

        void ILastAction.Discard(TransactionInternal trans) =>
            Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);

        private void Refresh()
        {
            Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);

            if (this.IsDisposed)
            {
                return;
            }

            (T newValue, TransactionOutcome outcome, int link) = this.pending.Read();

            // An update from a previous link can be older than the sample of this link. With
            // no link, no handler gets the notification, and Value reads the cell.
            if (link != Volatile.Read(ref this.links) || !this.IsLinked)
            {
                return;
            }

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
        ///     Gives the value while no handler is attached: a sample of the cell. The
        ///     sample is newer than a sample of the build or of a previous link that no
        ///     read used, thus this discards that one.
        /// </summary>
        private T ReadUnlinked()
        {
            if (Volatile.Read(ref this.initialValue) != null)
            {
                Interlocked.Exchange(location1: ref this.initialValue, value: null);
            }

            this.cachedValue = this.Cell.SampleImpl();
            this.hasValue = true;

            return this.cachedValue;
        }

        /// <summary>
        ///     Puts the sample from the newest link into the cached value, one time for each link.
        /// </summary>
        private void ResolveInitialValue()
        {
            // A volatile read costs less than the exchange, and each linked read comes here.
            if (Volatile.Read(ref this.initialValue) == null)
            {
                return;
            }

            InitialSample<T>? sample = Interlocked.Exchange(location1: ref this.initialValue, value: null);

            if (sample == null)
            {
                return;
            }

            this.cachedValue = sample.Read();
            this.hasValue = true;
        }
    }
}
