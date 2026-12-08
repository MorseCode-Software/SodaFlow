using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace SodaFlow.Bindable.ObjectModel;

internal static partial class BindableCoreExtensionMethods
{
    /// <summary>
    ///     Shows a <see cref="Cell{T}" /> as a property that the view can set and
    ///     observe. The view sends its writes into the graph. The cell stays the
    ///     authority on the value.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The setter is optimistic. It writes the cached value immediately, thus
    ///         the binding engine reads back the value that it wrote and does not move
    ///         the caret of the user.
    ///         Then it sends the value into the graph. After the graph becomes stable,
    ///         a second pass samples the cell and corrects the cached value. The graph
    ///         can refuse the write or change it. An input mask that makes text
    ///         uppercase does this, and so does a rule that discards a value.
    ///     </para>
    ///     <para>
    ///         That pass also announces the stable value, and it announces the value
    ///         when the graph makes no change. The graph can accept a write with no
    ///         change, but each binding other than the one that wrote shows the
    ///         previous value. Thus, the write is a change to all of them. The
    ///         notification carries the value that the cell settled on and not the
    ///         optimistic value. Thus, it announces no value that the graph refused.
    ///     </para>
    ///     <para>
    ///         You can build this on any thread. The build takes the value of the cell.
    ///         See <see cref="SampleAtTheBuild{T}" />. The first handler of
    ///         <c>PropertyChanged</c> posts the link to the cell. The transaction of that
    ///         link samples the value when it closes, and the scheduler moves each
    ///         subsequent change to the binding thread. While no handler is attached, the
    ///         bindable is not in the graph. Then <c>Value</c> reads a sample of the cell,
    ///         and a set sends a value that is not equal to that sample. While the posted
    ///         link is in the queue, <c>Value</c> gives the last value that the bindable
    ///         gave, or the value at the build, and does not wait. A set then keeps its
    ///         value for the reads, and sends it as a set with no handler does. Only the code that
    ///         publishes the instance puts the building thread and the binding thread in
    ///         sequence. That code must do this in all conditions, because
    ///         <c>comparer</c> and <c>write</c> are usual fields that a reader needs.
    ///     </para>
    ///     <para>
    ///         The setter writes the cached value on the calling thread and does not
    ///         use the scheduler. It must do this, because the optimistic write lets
    ///         the binding engine read back the value that it wrote, and does not
    ///         wait. This is correct, because <see cref="Value" /> belongs to the
    ///         binding engine, which reads and writes it in one place only. See
    ///         <see cref="IWritableBindableValue{T}" />.
    ///     </para>
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class TwoWayBindableValue<T> : BindableValueBase, ITwoWayBindableValue<T>, ILastAction
    {
        private readonly IEqualityComparer<T> comparer;

        /// <summary>The one delegate that each refresh posts.</summary>
        private readonly Action refreshFromCell;

        /// <summary>
        ///     One while a posted refresh did not start. A refresh that finds it set
        ///     posts nothing. See <see cref="ScheduleRefreshFromCell" />.
        /// </summary>
        private int refreshPosted;

        /// <summary>
        ///     The outcome of the transaction of the newest update, for the refresh to
        ///     find that transaction open on its own thread. See
        ///     <see cref="ScheduleRefreshFromCell" />.
        /// </summary>
        private TransactionOutcome? latestUpdate;

        private readonly Action<T> write;

        /// <summary>
        ///     Gets each write that the graph threw on, on the binding thread. When this
        ///     is null, the scheduler throws the exception on the binding thread.
        /// </summary>
        private readonly Action<BindableWriteFailure>? handleWriteFailure;

        /// <summary>
        ///     The last value that the binding engine saw. Only the binding thread reads
        ///     and writes it, which is what lets it be a usual field. See
        ///     <see cref="IWritableBindableValue{T}" /> for the cause. Call
        ///     <see cref="ResolveInitialValue" /> before each use.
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
        ///     True when the bindable gave a value before the newest link. See
        ///     <see cref="OneWayBindableValue{T}.AnnounceLink" />. Only the binding thread
        ///     reads and writes it.
        /// </summary>
        private bool announceAtLink;

        /// <summary>
        ///     The last value that the bindable gave before the newest link. Only the
        ///     binding thread reads and writes it.
        /// </summary>
        private T valueBeforeLink;

        /// <summary>
        ///     The last value that <see cref="BindableValueBase.PropertyChanged" />
        ///     announced.
        ///     Each observer other than the one that wrote shows this value.
        /// </summary>
        /// <remarks>
        ///     This is different from <see cref="cachedValue" />, and the difference is
        ///     necessary. The setter writes the cached value optimistically. Thus, after
        ///     the graph accepts a write, the cache agrees with the cell, but each binding
        ///     on this property shows the previous value. When this code compares the cell
        ///     against the cache alone cannot find that condition, and reads it as no
        ///     change. Only the binding thread touches this field, for the cause that
        ///     applies to the cached value.
        /// </remarks>
        private T lastNotifiedValue;

        /// <summary>
        ///     The number of refresh operations that this object posted. See
        ///     <see cref="postsAtLastSample" />.
        /// </summary>
        private long refreshPosts;

        /// <summary>
        ///     The value of <see cref="refreshPosts" /> at the start of the last refresh
        ///     that sampled the cell. A smaller value than the count means that the cached
        ///     value can disagree with the cell. The equality test in the setter needs
        ///     the two to be equal before it can discard a write. Only the binding thread
        ///     reads and writes this field, for the cause that applies to the cached
        ///     value.
        /// </summary>
        /// <remarks>
        ///     Before, a count of the refresh operations in the queue did this, and only
        ///     a refresh took the count back. A scheduler that drops the post of a
        ///     transaction that fails then kept the count high permanently, and the
        ///     setter sent each write. A discard cannot take the count back. A scheduler
        ///     that keeps its contract runs the post after the discard, and that refresh
        ///     takes the count back a second time. This field changes only when a refresh
        ///     samples, thus the next refresh corrects it with each scheduler.
        /// </remarks>
        private long postsAtLastSample;

        /// <param name="cell">The authoritative value shown to the view.</param>
        /// <param name="write">
        ///     Gets the values that the view writes. This is usually <c>sink.Send</c>.
        ///     SodaFlow calls it in a transaction that <c>Transaction.Post</c> opens, and
        ///     not in a callback.
        /// </param>
        /// <param name="scheduler">
        ///     Moves notifications to the binding thread.
        /// </param>
        /// <param name="comparer">
        ///     Tells you if a value changed. A null value selects the default comparer.
        /// </param>
        /// <param name="handleWriteFailure">
        ///     Gets each write that the graph threw on. A null value lets the scheduler
        ///     throw the exception on the binding thread.
        /// </param>
        // ReSharper disable once InheritdocConsiderUsage - The base is a primary constructor, and its only documentation is the summary of BindableValueBase, which does not describe these parameters.
        internal TwoWayBindableValue(
            Cell<T> cell,
            Action<T> write,
            IBindingScheduler scheduler,
            IEqualityComparer<T>? comparer,
            Action<BindableWriteFailure>? handleWriteFailure)
            : base(scheduler)
        {
            this.Cell = cell ?? throw new ArgumentNullException(nameof(cell));
            this.write = write ?? throw new ArgumentNullException(nameof(write));
            this.comparer = comparer ?? EqualityComparer<T>.Default;
            this.handleWriteFailure = handleWriteFailure;

            // See OneWayBindableValue: a read while the link of the first handler is in the queue
            // gives this value, and does not wait.
            this.initialValue = SampleAtTheBuild(cell: cell, value: out this.cachedValue);
            this.hasValue = this.initialValue == null;
            this.lastNotifiedValue = this.cachedValue;

            // ReSharper disable once NullableWarningSuppressionIsUsed - Read only while announceAtLink is true.
            this.valueBeforeLink = default!;
            this.refreshFromCell = this.RefreshFromCell;
        }

        /// <inheritdoc />
        public Cell<T> Cell { get; }

        /// <inheritdoc />
        public T Value
        {
            get
            {
                this.Scheduler.VerifyAccess("ITwoWayBindableValue<T>.Value");

                // See OneWayBindableValue.Value: while a handler is attached, also before its
                // posted link runs, the read does not wait. With no handler, the value comes from
                // the cell.
                if (this.HasHandlers || this.IsDisposed)
                {
                    this.ResolveInitialValue();

                    return this.cachedValue;
                }

                return this.ReadUnlinked();
            }

            set
            {
                this.Scheduler.VerifyAccess("ITwoWayBindableValue<T>.Value");
                this.ThrowIfDisposed();

                if (!this.IsFollowed)
                {
                    // While the link of the first handler is in the queue, a read gives the cached
                    // value. Thus, the binding engine reads back the value that it wrote. No refresh
                    // corrects the value before the link, thus the send compares with the cell, as
                    // a set with no handler does. The link raises the event when the graph refused
                    // the value.
                    if (this.HasHandlers)
                    {
                        this.ResolveInitialValue();
                        this.cachedValue = value;
                    }

                    this.SetUnlinked(value);

                    return;
                }

                // This must occur before the equality test below, and not in it. While the queue
                // holds a refresh, that test does not run. If the setter writes the cached value
                // before it reads the sample, a subsequent read writes the sample over the write.
                this.ResolveInitialValue();

                // This code can discard a write when the cached value is equal, but only while
                // that cached value is the value of the cell. The cached value is a record of the
                // cell at the last sample. Thus, between an update and the refresh that it queues,
                // the two disagree, and this code can discard a write that is equal to the stale
                // value although the graph never got it. While a refresh came after the last
                // sample, send the value and let the refresh decide.
                if (Volatile.Read(ref this.refreshPosts) == this.postsAtLastSample
                    && this.comparer.Equals(x: this.cachedValue, y: value))
                {
                    return;
                }

                this.cachedValue = value;

                // This is null unless the write throws. It is not a Maybe, because this setter is
                // on the path that BindableRefreshBenchmarks measures.
                ExceptionDispatchInfo? failure = null;

                try
                {
                    // The state carries this object and the value, thus the post captures
                    // nothing. When no transaction is open, which is the usual condition, the
                    // write runs now and allocates nothing.
                    PostWrite(write: static s => s.Self.WriteToGraph(s.Value), state: (Self: this, Value: value));
                }
                catch (Exception e)
                {
                    // A throw arrives here only when no transaction is open, and then the graph
                    // threw. A binding engine catches a throw from a setter. Avalonia discards it,
                    // or shows it as a validation error that the refresh below then removes. A throw
                    // from the graph is a defect and not a validation result. Thus, the scheduler
                    // throws it on the binding thread, outside the binding engine. When a
                    // transaction is open, the write waits until that transaction releases the
                    // lock, and a throw goes to the code that opened the transaction.
                    failure = ExceptionDispatchInfo.Capture(e);
                }

                // This runs after a write that throws too, because the code above wrote the cached
                // value optimistically. A write that throws can leave that value with no correction,
                // and the equality test in the setter then discards a second attempt. That stops the
                // property permanently. A refresh in all conditions puts the value of the cell back
                // on the screen.
                //
                // This runs here, and not in the posted write. When no transaction is open, the
                // write runs in a transaction of its own, and a throw from the graph stops that
                // transaction. This code runs after that transaction closes. Thus, a scheduler that
                // drops the posts of a transaction that fails does not drop this refresh. When a
                // transaction is open, the write waits until that transaction releases the lock,
                // and the scheduler runs this refresh after the write.
                this.ScheduleRefreshFromCell();

                // The refresh comes first. Thus, the cached value agrees with the cell when the throw
                // occurs, also on a host that catches the throw and continues.
                if (failure != null)
                {
                    this.PostFailure(failure: failure, value: value);
                }
            }
        }

        /// <summary>
        ///     Sends a value while no handler is attached. No binding shows the value, thus
        ///     this keeps no cached value and posts no refresh. A value that is equal to
        ///     the cell is not sent, as the linked setter does not send it.
        /// </summary>
        private void SetUnlinked(T value)
        {
            if (this.comparer.Equals(x: this.Cell.SampleImpl(), y: value))
            {
                return;
            }

            try
            {
                PostWrite(write: static s => s.Self.WriteToGraph(s.Value), state: (Self: this, Value: value));
            }
            catch (Exception e)
            {
                // See the linked setter: the scheduler throws a failure of the graph on the binding
                // thread.
                this.PostFailure(failure: ExceptionDispatchInfo.Capture(e), value: value);
            }
        }

        // A handler of writes that failed gets the failure in place of the throw, also on the binding
        // thread and after the refresh. Thus, the handler finds the value of the cell on the
        // screen, as a throw does.
        private void PostFailure(ExceptionDispatchInfo failure, T value)
        {
            if (this.handleWriteFailure == null)
            {
                this.Scheduler.Post(failure.Throw);

                return;
            }

            Action<BindableWriteFailure> handler = this.handleWriteFailure;
            BindableWriteFailure writeFailure = new(exception: failure.SourceException, value: value);

            this.Scheduler.Post(() => handler(writeFailure));
        }

        /// <summary>
        ///     Sends a value that the view wrote into the graph.
        /// </summary>
        /// <remarks>
        ///     This code tests again here, and does not depend on the ThrowIfDisposed in
        ///     the setter. PostWrite defers while a transaction is open. Thus, a Dispose
        ///     between the two can let this write reach the graph.
        /// </remarks>
        private void WriteToGraph(T value)
        {
            if (this.IsDisposed)
            {
                return;
            }

            this.write(value);
        }

        /// <summary>
        ///     This method discards the value of the update and samples the cell. An
        ///     update carries the value that the cell held at the firing, and this method
        ///     runs after that, on the binding thread. The setter can write the cached
        ///     value in that interval, and a captured value can put a previous value on
        ///     the screen and not a newer one. A sample gets the value that is correct
        ///     now.
        /// </summary>
        /// <param name="newValue">Ignored. See the summary.</param>
        // ReSharper disable once UnusedParameter.Local - Required by the handler signature.
        private void OnSourceChanged(T newValue)
        {
            Volatile.Write(location: ref this.latestUpdate, value: TransactionInternal.CurrentOutcome());
            this.ScheduleRefreshFromCell();
        }

        /// <summary>
        ///     Brings the cached value back in line with the cell.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Each path that can make the cache disagree with the cell ends here.
        ///         This method samples and carries no value, thus the sequence of these
        ///         operations does not change the result. Each one of them gives the same
        ///         answer when it is last. This makes the queue safe, and you do not have
        ///         to know how a write and the update that it makes come together.
        ///     </para>
        ///     <para>
        ///         The sample has a cost, and you must know that cost before you remove
        ///         it.
        ///         Posted work runs after the transaction that sends closes. Thus, there
        ///         is no transaction to join and this method opens one. That measured 45ns
        ///         on .NET 8 and 62ns on .NET Framework, which is the cost of an empty
        ///         transaction on those platforms. The cost is the transaction and not the
        ///         sample. One complete update to a two-way value costs 492ns and 696ns,
        ///         thus the sample is approximately one tenth. A one-way value makes no
        ///         sample and pays none of this cost.
        ///     </para>
        ///     <para>
        ///         This does make an update take the transaction lock of the process two
        ///         times and not one time: one time to send, and one more time to sample.
        ///         That is a delay when threads compete for the lock, and not a cost in
        ///         throughput. Thus, do not change this unless a measurement tells you
        ///         differently. See BindableRefreshBenchmarks in SodaFlow.Benchmarks.
        ///     </para>
        ///     <para>
        ///         This method posts only when no refresh is in the queue. The refresh
        ///         operations in the queue give the same result, because they all sample
        ///         the same stable cell, thus one is sufficient. The flag is not what the
        ///         setter reads. The setter compares <see cref="refreshPosts" /> with
        ///         <see cref="postsAtLastSample" />. That tells it if the cache can disagree
        ///         with the cell, and not if a post is in the queue. The flag is
        ///         set with the post and cleared when the refresh starts, before the
        ///         sample, and the two are full fences. Thus, a cause that finds the flag
        ///         set comes before the sample of the refresh in the queue. A cause after
        ///         the clear posts again. A refresh that starts while the transaction
        ///         of the newest update is open on its own thread posts again after that
        ///         transaction releases the lock, also when that transaction fails. A
        ///         sample in that transaction gives the value before the update. That
        ///         occurs when a nested message loop runs the queue from a callback.
        ///     </para>
        /// </remarks>
        private void ScheduleRefreshFromCell()
        {
            if (Interlocked.Exchange(location1: ref this.refreshPosted, value: 1) != 0)
            {
                return;
            }

            // This counts before the post and not in it. Thus, a setter that runs between the
            // two sees that the refresh is in the queue.
            Interlocked.Increment(ref this.refreshPosts);

            // See OneWayBindableValue.PostRefresh: a transaction that fails can drop the post, and
            // its discard clears the flag.
            TransactionInternal.GetCurrentTransaction()?.Last(this);

            // One delegate for the life of this object. Before, each refresh allocated one.
            this.Scheduler.Post(this.refreshFromCell);
        }

        void ILastAction.Commit(TransactionInternal trans)
        {
        }

        void ILastAction.Discard(TransactionInternal trans) =>
            Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);

        /// <summary>The posted part of <see cref="ScheduleRefreshFromCell" />.</summary>
        private void RefreshFromCell()
        {
            Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);

            // An unlink with this refresh in the queue does not stop it. The refresh then takes the
            // sample and the count of the posts at that sample. Thus, the next link does not send
            // again a value that the cell already has.
            if (this.IsDisposed)
            {
                return;
            }

            // See OneWayBindableValue.Refresh for the cause, for the wait in the transaction, and for
            // the post after the release of the lock.
            if (Volatile.Read(ref this.latestUpdate) is { Known: false }
                && TransactionInternal.GetCurrentTransaction() != null)
            {
                TransactionInternal.AfterReleaseImpl(this.ScheduleRefreshFromCell);

                return;
            }

            // The read comes after the clear of the flag, and the clear is a full fence. A post
            // after the read finds the flag clear, thus it posts a refresh that comes after this
            // one. A post before the read comes before the sample below, thus the sample covers
            // it.
            long posts = Volatile.Read(ref this.refreshPosts);

            this.ResolveInitialValue();

            T authoritative = this.Cell.SampleImpl();

            // Two values can be behind the cell, and each one is a cause to announce.
            // Thus, there is no work only when the two agree with the cell.
            //
            // The cached value is the value that the control wrote optimistically. It is
            // behind when the graph refused that write or changed it, which is the
            // condition that gives the correction back to the control.
            //
            // The last notified value is the value that each other observer got. It is
            // behind when the graph accepted a write with no change. The cache agrees
            // with the cell because the setter wrote it first, but no binding on this
            // property got a notification. A property that one control can write and
            // another cannot follow is not a bindable value, thus this condition must
            // announce.
            //
            // The short-circuit is deliberate. A first test that fails shows that
            // this is not the return above. Thus, the second test adds no answer,
            // and a comparer is code that this class does not control.
            if (this.comparer.Equals(x: this.cachedValue, y: authoritative)
                && this.comparer.Equals(x: this.lastNotifiedValue, y: authoritative))
            {
                this.postsAtLastSample = posts;

                return;
            }

            // This code writes the field only on the path that announces. On the early
            // return the cached value is equal, and a write there replaces the value of
            // the control with the value of the graph and tells no observer. A comparer
            // that ignores part of a value shows that difference. A comparer
            // that ignores letter case is such a comparer, and nothing corrects the
            // difference.
            this.cachedValue = authoritative;
            this.lastNotifiedValue = authoritative;

            // This comes before the notification. A handler that writes the property then finds
            // that the cache agrees with the cell.
            this.postsAtLastSample = posts;
            this.RaiseValueChanged();
        }

        /// <summary>
        ///     Gives the value while no handler is attached: a sample of the cell. See
        ///     <see cref="OneWayBindableValue{T}" />: this discards a sample that no read
        ///     used.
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
        ///     Puts the sample from the newest link into the cached value and the last
        ///     notified value, one time for each link.
        /// </summary>
        /// <remarks>
        ///     This announces nothing, and it must announce nothing. A binding reads the
        ///     property when it attaches, thus the binding sees the initial value.
        /// </remarks>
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
            this.lastNotifiedValue = this.cachedValue;
        }

        /// <summary>
        ///     Takes a sample of the cell at the close of the transaction and listens to
        ///     its updates. See <see cref="OneWayBindableValue{T}.Link" />: the listener can
        ///     fire before this method returns, and it only posts.
        /// </summary>
        /// <returns>The listener, which keeps the subscription alive.</returns>
        // ReSharper disable once InheritdocConsiderUsage - This states what the base does not: the listener can fire before the return.
        public override IListener Link()
        {
            // See OneWayBindableValue.Link.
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
    }
}
