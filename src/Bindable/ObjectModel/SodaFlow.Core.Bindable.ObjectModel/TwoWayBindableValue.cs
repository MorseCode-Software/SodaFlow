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
    ///         You can build this on any thread. The building transaction samples the
    ///         initial value when it closes, and the scheduler moves each subsequent
    ///         change to the binding thread. Only the code that publishes the instance
    ///         puts the building thread and the binding thread in sequence. That code
    ///         must do this in all conditions, because <c>comparer</c>,
    ///         <c>listener</c>, and <c>write</c> are usual fields that a reader needs.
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
    private sealed class TwoWayBindableValue<T>
        : BindableValueBase, ITwoWayBindableValue<T>, ILastAction, IWritableRefresh
    {
        private readonly IEqualityComparer<T> comparer;

        /// <summary>
        ///     This field is necessary. The subscription is weak, thus this field keeps it
        ///     alive. Do not make it a local variable.
        /// </summary>
        private readonly IListener listener;

        /// <summary>The one delegate that each refresh posts.</summary>
        private readonly Action refreshFromCell;

        /// <summary>
        ///     Not zero while a posted refresh did not start. A refresh that finds it set
        ///     posts nothing. See <see cref="ScheduleRefreshFromCell" />. The value tells
        ///     the setter the cause of that refresh.
        /// </summary>
        private int refreshPosted;

        // The refresh in the queue is only for a write of the setter of this value. It is the
        // refresh that each write ends with, or the update that the write made.
        private const int PostedForAWrite = 1;

        // An update that no write of this setter made has a refresh in the queue. The control did
        // not see that update.
        private const int PostedForTheGraph = 2;

        // The thread on which the setter writes to the graph now, or zero. An update that arrives
        // on that thread in that time is the answer of the graph to the write. Only the binding
        // thread writes this field. A different thread can read a stale value, but each value
        // that it can read is not its own number.
        private int writingThread;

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
        ///     The sample from the constructor, until the first use of the cached value.
        ///     Then it is null. See <see cref="SampleAtCloseAndListenToUpdates{T}" /> for
        ///     the cause. Only the binding thread touches this field, for the cause that
        ///     applies to the cached value.
        /// </summary>
        private InitialSample<T>? initialValue;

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

        // A sample of the cell that the setter took, and the newest update at that time. A sample
        // costs a transaction, thus the setter and the refresh use this one while that update is
        // still the newest. Each change of the cell is an update, thus the cell then has this
        // value. Null where there is no such sample. Only the binding thread touches the two.
        private T keptSample;

        private TransactionOutcome? keptSampleUpdate;

        // True when the write that takes its own sample got to its send. A throw before that
        // point is from the sample or the comparer, and not from the graph. Only the binding
        // thread touches this field.
        private bool sendStarted;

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

            // ReSharper disable once NullableWarningSuppressionIsUsed - Never read. ResolveInitialValue
            // replaces it with the sample before the first use of the cached value.
            this.cachedValue = default!;

            // ReSharper disable once NullableWarningSuppressionIsUsed - As above.
            this.lastNotifiedValue = default!;

            // ReSharper disable once NullableWarningSuppressionIsUsed - Never read while keptSampleUpdate is null.
            this.keptSample = default!;
            this.refreshFromCell = this.RefreshFromCell;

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

        /// <inheritdoc />
        public T Value
        {
            get
            {
                this.Scheduler.VerifyAccess("ITwoWayBindableValue<T>.Value");
                this.ResolveInitialValue();

                return this.cachedValue;
            }

            set
            {
                this.Scheduler.VerifyAccess("ITwoWayBindableValue<T>.Value");
                this.ThrowIfDisposed();

                // This must occur before the equality test below, and not in it. While the queue
                // holds a refresh, that test does not run. If the setter writes the cached value
                // before it reads the sample, a subsequent read writes the sample over the write.
                this.ResolveInitialValue();

                // A control can write this value while it applies a different value of the graph. An
                // example is a list box: it gets a new list that does not hold its selected item, and
                // it writes null. The graph can also have a new value for this value on its way. The
                // control did not see that value, and the write is not from the user. Thus, the graph
                // does not get it. The cached value takes it, because the control shows it. The refresh
                // then finds that the two disagree, and gives the control the value of the graph.
                //
                // Two refreshes in the queue are not such a value (B176). The first is the refresh that
                // a write of this setter posts. A control can write two times while it applies one
                // value. A list box of Avalonia that gets a new list writes null. It then writes its
                // item again where the new list holds it. The graph must get the second write too. The
                // second is an update that gives the value that the control has. A cell that is a map
                // of a larger state fires at each change of that state. There the null of the list box
                // is the answer to the list, and the graph must get it.
                //
                // The test needs the value of the cell, and a sample costs a transaction. Thus, this
                // code opens no transaction only for the sample. An open transaction gives the
                // sample, or a sample that this setter kept does. If not, the write takes the sample
                // in its own transaction.
                bool samplesInTheWrite = false;
                TransactionOutcome? update = null;

                if (Volatile.Read(ref this.refreshPosted) == PostedForTheGraph && this.IsApplyingUpdates)
                {
                    update = Volatile.Read(ref this.latestUpdate);

                    if (TransactionInternal.HasCurrentTransaction())
                    {
                        if (!this.comparer.Equals(x: this.cachedValue, y: this.Cell.SampleImpl()))
                        {
                            this.cachedValue = value;

                            return;
                        }
                    }
                    else if (this.keptSampleUpdate is { } keptUpdate && ReferenceEquals(objA: keptUpdate, objB: update))
                    {
                        if (!this.comparer.Equals(x: this.cachedValue, y: this.keptSample))
                        {
                            this.cachedValue = value;

                            return;
                        }
                    }
                    else
                    {
                        samplesInTheWrite = true;
                    }
                }

                if (!samplesInTheWrite)
                {
                    // This code can discard a write when the cached value is equal, but only while
                    // that cached value is the value of the cell. The cached value is a record of
                    // the cell at the last sample. Thus, between an update and the refresh that it
                    // queues, the two disagree, and this code can discard a write that is equal to
                    // the stale value although the graph never got it. While a refresh came after
                    // the last sample, send the value and let the refresh decide.
                    if (Volatile.Read(ref this.refreshPosts) == this.postsAtLastSample
                        && this.comparer.Equals(x: this.cachedValue, y: value))
                    {
                        return;
                    }

                    this.cachedValue = value;
                }

                // This is null unless the write throws. It is not a Maybe, because this setter is
                // on the path that BindableRefreshBenchmarks measures.
                ExceptionDispatchInfo? failure = null;

                try
                {
                    // When no transaction is open, which is the usual condition, the write runs
                    // now and allocates nothing.
                    if (samplesInTheWrite)
                    {
                        if (!this.WriteAsTheWriterAfterASample(value: value, update: update))
                        {
                            return;
                        }
                    }
                    else if (TransactionInternal.HasCurrentTransaction())
                    {
                        this.WriteAfterRelease(value);
                    }
                    else
                    {
                        this.WriteAsTheWriter(value);
                    }
                }
                catch (Exception e) when (!samplesInTheWrite || this.sendStarted)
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
                if (failure == null)
                {
                    this.ScheduleRefreshFromCell();

                    return;
                }

                this.ScheduleRefreshAndPostFailure(failure: failure, value: value);
            }
        }

        // The refresh comes first. Thus, the cached value agrees with the cell when the throw
        // occurs, also on a host that catches the throw and continues.
        //
        // The post of the refresh can throw, as a WinForms control does after its handle is gone.
        // The throw of the graph then must not go away. This method is apart from the setter, thus
        // the try costs nothing on a write that succeeds.
        private void ScheduleRefreshAndPostFailure(ExceptionDispatchInfo failure, T value)
        {
            try
            {
                this.ScheduleRefreshFromCell();
            }
            catch (Exception postException)
            {
                // The setter is on the binding thread. Thus, a handler of failed writes gets the
                // throw of the graph now, and needs no post. The setter then throws the refusal.
                if (this.handleWriteFailure != null)
                {
                    this.handleWriteFailure(new BindableWriteFailure(exception: failure.SourceException, value: value));

                    throw;
                }

                // With no handler, the caller gets the two. The throw of the graph is first,
                // because it is the cause of the write that failed.
                throw new AggregateException(failure.SourceException, postException);
            }

            this.PostFailure(failure: failure, value: value);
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

        // See PostWrite, which this method and the setter replace for this class. The closure is
        // made here, and not in the setter, for the cause that PostWriteAfterRelease gives.
        private void WriteAfterRelease(T value) =>
            TransactionInternal.AfterReleaseImpl(() => this.WriteAsTheWriter(value));

        // The transaction of the write closes in this method, and its listeners run in that close.
        // Thus, the mark stays for the full call, and WriteToGraph cannot set it. A nested message
        // loop can deliver a write inside a write. Thus, this method puts the mark of the outer
        // write back, and does not clear it.
        private void WriteAsTheWriter(T value)
        {
            int outerWritingThread = this.writingThread;

            this.writingThread = Environment.CurrentManagedThreadId;

            try
            {
                // The state carries this object and the value, thus the call captures nothing.
                WriteInNewTransaction(
                    write: static s => s.Self.WriteToGraph(s.Value),
                    state: (Self: this, Value: value));
            }
            finally
            {
                this.writingThread = outerWritingThread;
            }
        }

        // As WriteAsTheWriter, for a write that comes while a refresh for the graph is in the queue
        // and no transaction is open. One transaction holds the sample and the write, thus this
        // path opens as many transactions as a write with no such refresh. The result is false
        // when the value did not go to the graph.
        private bool WriteAsTheWriterAfterASample(T value, TransactionOutcome? update)
        {
            int outerWritingThread = this.writingThread;

            this.writingThread = Environment.CurrentManagedThreadId;
            this.sendStarted = false;

            try
            {
                // The setter found no open transaction, and no code of a different owner ran after
                // that test.
                return TransactionInternal.ApplyInNewTransaction(
                    code: static (_, s) => s.Self.SampleAndWrite(value: s.Value, update: s.Update),
                    state: (Self: this, Value: value, Update: update));
            }
            finally
            {
                this.writingThread = outerWritingThread;
            }
        }

        // The steps of the setter, in a transaction that this object opened for them. See the
        // setter for the cause of each step. The result is false when the value did not go to the
        // graph.
        private bool SampleAndWrite(T value, TransactionOutcome? update)
        {
            // A transaction is open, thus this is the sample of SampleImpl without its test for one.
            T sample = this.Cell.SampleNoTransaction();

            // The caller read the update before it opened this transaction. An update between the
            // two is in the sample, but it is not that update. The kept sample then goes unused,
            // which is safe.
            this.keptSample = sample;
            this.keptSampleUpdate = update;

            if (!this.comparer.Equals(x: this.cachedValue, y: sample))
            {
                this.cachedValue = value;

                return false;
            }

            if (Volatile.Read(ref this.refreshPosts) == this.postsAtLastSample
                && this.comparer.Equals(x: this.cachedValue, y: value))
            {
                return false;
            }

            this.cachedValue = value;
            this.sendStarted = true;
            this.WriteToGraph(value);

            return true;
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

            // The usual condition is that no write runs, and then this reads one field.
            int writer = this.writingThread;

            if (writer != 0 && writer == Environment.CurrentManagedThreadId)
            {
                this.ScheduleRefreshFromCell();

                return;
            }

            this.ScheduleRefreshForTheGraph();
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
            // A refresh for the graph in the queue stays one for the graph.
            if (Interlocked.CompareExchange(location1: ref this.refreshPosted, value: PostedForAWrite, comparand: 0)
                != 0)
            {
                return;
            }

            this.PostRefresh();
        }

        // As ScheduleRefreshFromCell, for an update that no write of this setter made. A refresh in
        // the queue for a write becomes one for the graph, and the setter then knows of the update.
        private void ScheduleRefreshForTheGraph()
        {
            if (Interlocked.Exchange(location1: ref this.refreshPosted, value: PostedForTheGraph) != 0)
            {
                return;
            }

            this.PostRefresh();
        }

        private void PostRefresh()
        {
            // This counts before the post and not in it. Thus, a setter that runs between the
            // two sees that the refresh is in the queue.
            //
            // The setter compares the count only for equality, thus a wrap does no harm before
            // 2^64 posts. No process gets to long.MaxValue, thus the count fails as each other
            // count of the library. Interlocked.Increment has no checked form. The count starts at
            // zero and only increases, thus a negative result shows that this call wrapped it.
            if (Interlocked.Increment(ref this.refreshPosts) < 0)
            {
                throw new OverflowException();
            }

            TransactionInternal? transaction = TransactionInternal.GetCurrentTransaction();

            if (transaction == null)
            {
                this.PostRefreshWithNoTransaction();

                return;
            }

            // See OneWayBindableValue.PostRefresh: a transaction that fails can drop the post, and
            // its discard clears the flag.
            transaction.Last(this);

            // One delegate for the life of this object. Before, each refresh allocated one.
            SynchronizationContextBindingScheduler.PostRefresh(
                scheduler: this.Scheduler,
                refresh: this.refreshFromCell,
                transaction: transaction,
                kind: RefreshKind.WritableValue);
        }

        // See OneWayBindableValue.PostRefreshWithNoTransaction. The setter gets to this path.
        private void PostRefreshWithNoTransaction()
        {
            try
            {
                SynchronizationContextBindingScheduler.PostRefresh(
                    scheduler: this.Scheduler,
                    refresh: this.refreshFromCell,
                    transaction: null,
                    kind: RefreshKind.WritableValue);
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

        // See OneWayBindableValue.
        void IPostedRefresh.Dropped() => Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);

        /// <summary>The posted part of <see cref="ScheduleRefreshFromCell" />.</summary>
        private void RefreshFromCell()
        {
            int posted = Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);

            if (this.IsDisposed)
            {
                return;
            }

            // See OneWayBindableValue.Refresh for the cause, for the wait in the transaction, and for
            // the post after the release of the lock.
            if (Volatile.Read(ref this.latestUpdate) is { Known: false }
                && TransactionInternal.GetCurrentTransaction() != null)
            {
                // The refresh that comes in its place has the same cause.
                TransactionInternal.AfterReleaseImpl(
                    posted == PostedForTheGraph ? this.ScheduleRefreshForTheGraph : this.ScheduleRefreshFromCell);

                return;
            }

            // The read comes after the clear of the flag, and the clear is a full fence. A post
            // after the read finds the flag clear, thus it posts a refresh that comes after this
            // one. A post before the read comes before the sample below, thus the sample covers
            // it.
            long posts = Volatile.Read(ref this.refreshPosts);

            this.ResolveInitialValue();

            T authoritative = this.TakeKeptSampleOrSample();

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

        // The sample that the setter kept, while the update that it saw is still the newest. If
        // not, a new sample. A refresh uses a kept sample one time.
        private T TakeKeptSampleOrSample()
        {
            TransactionOutcome? keptUpdate = this.keptSampleUpdate;

            if (keptUpdate == null)
            {
                return this.Cell.SampleImpl();
            }

            T kept = this.keptSample;

            // ReSharper disable once NullableWarningSuppressionIsUsed - Never read while keptSampleUpdate is null.
            this.keptSample = default!;
            this.keptSampleUpdate = null;

            // An update that comes after this read finds the flag clear, because the refresh cleared
            // it before this point. Thus, that update posts a refresh that comes after this one.
            return ReferenceEquals(objA: keptUpdate, objB: Volatile.Read(ref this.latestUpdate))
                ? kept
                : this.Cell.SampleImpl();
        }

        /// <summary>
        ///     Puts the sample from the constructor into the cached value and the last
        ///     notified value, one time only.
        /// </summary>
        /// <remarks>
        ///     This announces nothing, and it must announce nothing. A binding reads the
        ///     property when it attaches, thus the binding sees the initial value.
        /// </remarks>
        private void ResolveInitialValue()
        {
            if (this.initialValue == null)
            {
                return;
            }

            this.cachedValue = this.initialValue.Read();
            this.lastNotifiedValue = this.cachedValue;
            this.initialValue = null;
        }

        protected override void DisposeCore() => this.listener.Dispose();
    }
}
