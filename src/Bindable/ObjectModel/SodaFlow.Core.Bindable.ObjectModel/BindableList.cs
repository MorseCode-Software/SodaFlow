using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Threading;

namespace SodaFlow.Bindable.ObjectModel;

internal static partial class BindableCoreExtensionMethods
{
    /// <summary>
    ///     The most operations that one job raises one at a time. A job with more
    ///     applies them with no event and raises one <c>Reset</c>.
    /// </summary>
    /// <remarks>
    ///     A control does work for each event, and a reset makes it build each row
    ///     that it shows again. Action 12 of the check on a real control sets this
    ///     number. In WPF, 256 single events cost less than one reset. In Avalonia,
    ///     they cost the same as one reset from 64 events on.
    /// </remarks>
    internal const int MaxOperationsOfAJob = 256;

    /// <summary>These are cached, thus a job allocates only the arguments of each operation.</summary>
    private static readonly NotifyCollectionChangedEventArgs ListResetEventArgs =
        new(NotifyCollectionChangedAction.Reset);

    private static readonly PropertyChangedEventArgs ListCountChangedEventArgs = new(nameof(ICollection.Count));
    private static readonly PropertyChangedEventArgs ListIndexerChangedEventArgs = new("Item[]");

    /// <summary>Shows a list that SodaFlow keeps to a list control.</summary>
    internal static IBindableList<T> ToBindableListImpl<T>(this ReactiveList<T> list, IBindingScheduler scheduler) =>
        new BindableList<T>(list: list, scheduler: scheduler);

    /// <summary>
    ///     Shows a <see cref="ReactiveList{T}" /> to a list control, with one
    ///     <see cref="INotifyCollectionChanged.CollectionChanged" /> event for each
    ///     operation of each change.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The listener on the changes runs in the transaction. It keeps the change
    ///         as the change of the open transaction, registers a last action, and posts
    ///         the refresh as a read-only value posts it. The last action moves the
    ///         change to the queue of committed changes, and its discard drops it. Thus,
    ///         a change of a transaction that fails raises nothing.
    ///     </para>
    ///     <para>
    ///         The refresh is the job on the binding thread. It takes each committed
    ///         change, applies each operation to the copy of the list, and raises its
    ///         event. A job with a reset, or with more than
    ///         <see cref="MaxOperationsOfAJob" /> operations, applies them with no event
    ///         and raises one reset. The job then raises <c>"Count"</c>, where the count
    ///         changed, and <c>"Item[]"</c>.
    ///     </para>
    ///     <para>
    ///         A handler can run a nested message loop, which can run a second job
    ///         inside the first. The position of the next operation is a field, thus
    ///         the second job continues from it. Each operation then raises one event,
    ///         in sequence.
    ///     </para>
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class BindableList<T>
        : IBindableList<T>, IList, ILastAction, IReadOnlyRefresh
    {
        /// <summary>
        ///     The changes that committed and that no job took. The lock of this queue
        ///     also guards <see cref="uncommitted" />.
        /// </summary>
        private readonly Queue<ListChange<T>> committed = new();

        private readonly Cell<IReadOnlyList<T>> itemsCell;

        /// <summary>
        ///     The copy of the list that the control reads. Only the binding thread
        ///     reads and writes it.
        /// </summary>
        private readonly List<T> items = [];

        /// <summary>
        ///     This field is necessary. The subscription is weak, thus this field keeps it
        ///     alive. It also keeps the graph above it alive. Do not make it a local
        ///     variable.
        /// </summary>
        private readonly IListener listener;

        /// <summary>The one delegate that each change posts.</summary>
        private readonly Action refresh;

        /// <summary>The delegate of a post after the release of the lock.</summary>
        private readonly Action postRefresh;

        private readonly IBindingScheduler scheduler;

        /// <summary>
        ///     The changes that a job took and did not raise. Only the binding thread
        ///     reads and writes it, and also the fields below up to
        ///     <see cref="initialContent" />.
        /// </summary>
        private readonly Queue<ListChange<T>> taken = new();

        /// <summary>The position in the first change of <see cref="taken" /> of the next operation.</summary>
        private int nextOperation;

        /// <summary>The operations in <see cref="taken" /> that the list did not apply.</summary>
        private int remainingOperations;

        /// <summary>True while <see cref="taken" /> holds a reset.</summary>
        private bool takenHasReset;

        /// <summary>
        ///     The sample from the constructor, until the list copies it. Then it is
        ///     null.
        /// </summary>
        private InitialSample<IReadOnlyList<T>>? initialContent;

        /// <summary>
        ///     The change of the transaction that is open, until its last action or
        ///     its discard. One transaction runs at a time, thus one field is
        ///     sufficient.
        /// </summary>
        private ListChange<T>? uncommitted;

        /// <summary>
        ///     The transaction that builds the list. The initial sample holds its
        ///     change, thus the listener ignores that change.
        /// </summary>
        private long buildingTransactionId;

        /// <summary>The transaction that posted the refresh that is in the queue.</summary>
        private long postingTransactionId;

        /// <summary>One while a posted refresh did not start, as for a one-way value.</summary>
        private int refreshPosted;

        private int disposed;

        internal BindableList(ReactiveList<T> list, IBindingScheduler scheduler)
        {
            ThrowHelper.ThrowIfNull(argument: list, paramName: nameof(list));
            this.scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
            this.itemsCell = list.ItemsCell;
            this.refresh = this.Refresh;
            this.postRefresh = this.PostRefreshWithNoTransaction;

            // The sample and the listener are in one transaction. Thus, no change comes
            // between the two. The listener does not touch the copy of the list. It only
            // keeps the change and posts.
            (this.initialContent, this.listener) =
                TransactionInternal.Apply(
                    code: static (transaction, _, state) =>
                    {
                        state.Self.buildingTransactionId = transaction.Id;

                        return (InitialSample<IReadOnlyList<T>>.Take(
                                transaction: transaction,
                                cell: state.List.ItemsCell),
                            (IListener)state.List.ListChangesStream.ListenImpl(state.Self.OnListChanged));
                    },
                    state: (Self: this, List: list));
        }

        public event NotifyCollectionChangedEventHandler? CollectionChanged;

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <inheritdoc cref="IReadOnlyCollection{T}.Count" />
        public int Count => this.Content("IBindableList<T>.Count").Count;

        /// <inheritdoc />
        public T this[int index] => this.Content("IBindableList<T>.Item")[index];

        bool IList.IsFixedSize => true;

        bool IList.IsReadOnly => true;

        bool ICollection.IsSynchronized => false;

        object ICollection.SyncRoot => this;

        object? IList.this[int index]
        {
            get => this[index];
            set => throw ReadOnly();
        }

        private bool IsDisposed => Volatile.Read(ref this.disposed) != 0;

        // Stops the listener, and keeps the content for a control that reads it while it unbinds.
        // A job that is in the queue then does nothing. The source stays, because its owner
        // disposes it.
        public void Dispose()
        {
            if (Interlocked.Exchange(location1: ref this.disposed, value: 1) != 0)
            {
                return;
            }

            this.listener.Dispose();
            this.CollectionChanged = null;
            this.PropertyChanged = null;
        }

        /// <inheritdoc />
        public IEnumerator<T> GetEnumerator() => this.Content("IBindableList<T>.GetEnumerator").GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();

        int IList.Add(object? value) => throw ReadOnly();

        void IList.Clear() => throw ReadOnly();

        // ReSharper disable NullableWarningSuppressionIsUsed - IsItem lets null through only when T admits null.
        bool IList.Contains(object? value) =>
            IsItem(value) && Contains(content: this.Content("IList.Contains"), item: (T)value!);

        int IList.IndexOf(object? value) =>
            IsItem(value) ? IndexOf(content: this.Content("IList.IndexOf"), item: (T)value!) : -1;
        // ReSharper restore NullableWarningSuppressionIsUsed

        void IList.Insert(int index, object? value) => throw ReadOnly();

        void IList.Remove(object? value) => throw ReadOnly();

        void IList.RemoveAt(int index) => throw ReadOnly();

        void ICollection.CopyTo(Array array, int index)
        {
            IReadOnlyList<T> content = this.Content("ICollection.CopyTo");

            if (content is ICollection collection)
            {
                collection.CopyTo(array: array, index: index);

                return;
            }

            // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
            for (int position = 0; position < content.Count; position++)
            {
                array.SetValue(value: content[position], index: index + position);
            }
        }

        // A value of an incorrect type is not in the list, as for List<T>.
        // ReSharper disable once CompareNonConstrainedGenericWithNull - This asks if T admits null.
        private static bool IsItem(object? value) => value is T || (value == null && default(T) == null);

        private static bool Contains(IReadOnlyList<T> content, T item) => IndexOf(content: content, item: item) >= 0;

        private static int IndexOf(IReadOnlyList<T> content, T item)
        {
            EqualityComparer<T> comparer = EqualityComparer<T>.Default;

            for (int position = 0; position < content.Count; position++)
            {
                if (comparer.Equals(x: content[position], y: item))
                {
                    return position;
                }
            }

            return -1;
        }

        private static NotSupportedException ReadOnly() =>
            new("A bindable list is read-only. Change the collection below it in the graph.");

        // Checks the thread, and gives the copy of the list. A read in the building transaction, on
        // its thread, gives the items at that time. It does not copy them, because the close of
        // that transaction gives the first content.
        private IReadOnlyList<T> Content(string member)
        {
            this.scheduler.VerifyAccess(member);

            return this.ResolveInitialContent() ? this.items : this.ContentInTheBuildingTransaction();
        }

        private IReadOnlyList<T> ContentInTheBuildingTransaction() =>
            // ReSharper disable once NullableWarningSuppressionIsUsed - ResolveInitialContent gives false only while the sample is there.
            this.initialContent!.Read();

        /// <summary>
        ///     Copies the first content one time, on the binding thread. Gives false in
        ///     the building transaction, on its thread.
        /// </summary>
        /// <remarks>
        ///     The published sample is the content at the close of the building
        ///     transaction. Each committed change came after that close. Without the
        ///     published sample, the building transaction failed or did not close. Then
        ///     the list samples the cell and clears the committed changes, in one
        ///     transaction. The sample then holds each change that it clears.
        /// </remarks>
        private bool ResolveInitialContent()
        {
            if (this.initialContent is not { } sample)
            {
                return true;
            }

            if (sample.IsPublished)
            {
                this.items.AddRange(sample.Read());
                this.initialContent = null;

                return true;
            }

            if (TransactionInternal.GetCurrentTransaction() is { } transaction
                && transaction.Id == this.buildingTransactionId)
            {
                return false;
            }

            this.items.AddRange(
                TransactionInternal.Apply(
                    code: static (_, _, self) =>
                    {
                        IReadOnlyList<T> content = self.itemsCell.SampleImpl();

                        lock (self.committed)
                        {
                            self.committed.Clear();
                        }

                        return content;
                    },
                    state: this));

            this.initialContent = null;

            return true;
        }

        /// <summary>
        ///     Keeps the change of the open transaction, and posts the refresh. This
        ///     always posts and never raises on the calling thread, because the
        ///     listener runs in a transaction.
        /// </summary>
        private void OnListChanged(ListChange<T> change)
        {
            TransactionInternal transaction = TransactionInternal.CurrentTransaction();

            if (this.IsDisposed || transaction.Id == this.buildingTransactionId)
            {
                return;
            }

            lock (this.committed)
            {
                this.uncommitted = change;
            }

            transaction.Last(this);

            if (Interlocked.Exchange(location1: ref this.refreshPosted, value: 1) != 0)
            {
                return;
            }

            this.postingTransactionId = transaction.Id;

            SynchronizationContextBindingScheduler.PostRefresh(
                scheduler: this.scheduler,
                refresh: this.refresh,
                transaction: transaction,
                kind: RefreshKind.ReadOnlyValue);
        }

        // A post with no transaction open, after a job found the change of a transaction that was
        // open on its own thread. The context can throw from that post. Then no refresh is in the
        // queue, and no discard clears the flag. Thus, the catch clears it.
        private void PostRefreshWithNoTransaction()
        {
            if (Interlocked.Exchange(location1: ref this.refreshPosted, value: 1) != 0)
            {
                return;
            }

            try
            {
                SynchronizationContextBindingScheduler.PostRefresh(
                    scheduler: this.scheduler,
                    refresh: this.refresh,
                    transaction: null,
                    kind: RefreshKind.ReadOnlyValue);
            }
            catch
            {
                Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);

                throw;
            }
        }

        // The transaction committed. Its change goes to the queue of the jobs.
        void ILastAction.Commit(TransactionInternal transaction)
        {
            lock (this.committed)
            {
                if (this.uncommitted is { } change)
                {
                    this.committed.Enqueue(change);
                    this.uncommitted = null;
                }
            }
        }

        // The transaction failed. Its change goes away. Where it posted the refresh, the discard
        // clears the flag, as for a one-way value. Thus, a scheduler that drops that post does not
        // stop the next post.
        void ILastAction.Discard(TransactionInternal transaction)
        {
            lock (this.committed)
            {
                this.uncommitted = null;
            }

            if (transaction.Id == this.postingTransactionId)
            {
                Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);
            }
        }

        // SynchronizationContextBindingScheduler calls this when the context refuses the batch that
        // holds the refresh.
        void IPostedRefresh.Dropped() => Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);

        /// <summary>The job on the binding thread.</summary>
        /// <remarks>
        ///     <para>
        ///         The flag is cleared before the job takes the changes, and the two are
        ///         full fences. Thus, a change that finds the flag set is in the queue
        ///         before the job takes it, and a change after the clear posts again.
        ///     </para>
        ///     <para>
        ///         A change that did not commit belongs to the open transaction. On a
        ///         different thread, the job waits for that transaction and takes the
        ///         change after it. On this thread, a nested message loop runs the job
        ///         in that transaction. Then the job posts again after the transaction
        ///         releases the lock, also when it fails, as a one-way value does.
        ///     </para>
        /// </remarks>
        private void Refresh()
        {
            Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);

            if (this.IsDisposed)
            {
                return;
            }

            if (!this.ResolveInitialContent())
            {
                TransactionInternal.AfterReleaseImpl(this.postRefresh);

                return;
            }

            if (this.TakeCommittedChanges())
            {
                if (TransactionInternal.HasCurrentTransaction())
                {
                    TransactionInternal.AfterReleaseImpl(this.postRefresh);
                }
                else
                {
                    WaitForTheOpenTransaction();
                    this.TakeCommittedChanges();
                }
            }

            this.RaiseTheChanges();
        }

        // A transaction of this thread gets the lock after the open transaction releases it. The
        // last action of that transaction runs before the release.
        private static void WaitForTheOpenTransaction() =>
            TransactionInternal.Apply(code: static (_, _, unit) => unit, state: UnitInternal.Value);

        /// <summary>
        ///     Moves each committed change to the changes of the jobs. Gives true where
        ///     a change did not commit.
        /// </summary>
        private bool TakeCommittedChanges()
        {
            lock (this.committed)
            {
                while (this.committed.Count > 0)
                {
                    ListChange<T> change = this.committed.Dequeue();
                    this.taken.Enqueue(change);
                    this.remainingOperations += change.Operations.Count;
                    this.takenHasReset |= change.IsReset;
                }

                return this.uncommitted != null;
            }
        }

        private void RaiseTheChanges()
        {
            if (this.taken.Count == 0)
            {
                return;
            }

            int countBefore = this.items.Count;

            if (this.takenHasReset || this.remainingOperations > MaxOperationsOfAJob)
            {
                while (this.ApplyNext(makesArguments: false) != null)
                {
                }

                this.CollectionChanged?.Invoke(sender: this, e: ListResetEventArgs);
            }
            else
            {
                while (!this.IsDisposed
                       && this.ApplyNext(makesArguments: this.CollectionChanged != null) is { } eventArgs)
                {
                    this.CollectionChanged?.Invoke(sender: this, e: eventArgs);
                }
            }

            if (this.IsDisposed)
            {
                return;
            }

            if (this.items.Count != countBefore)
            {
                this.PropertyChanged?.Invoke(sender: this, e: ListCountChangedEventArgs);
            }

            this.PropertyChanged?.Invoke(sender: this, e: ListIndexerChangedEventArgs);
        }

        /// <summary>
        ///     Applies the next operation, or the next reset, to the copy of the list.
        ///     Gives the arguments of its event, or null when no change is left.
        /// </summary>
        /// <param name="makesArguments">
        ///     False where no handler gets the event, or where the job raises one reset.
        ///     Then the reset arguments stand for the arguments of each operation.
        /// </param>
        /// <remarks>
        ///     The caller raises the event after the list changed, thus a handler that
        ///     reads the list sees the state of that event.
        /// </remarks>
        private NotifyCollectionChangedEventArgs? ApplyNext(bool makesArguments)
        {
            while (this.taken.Count > 0)
            {
                ListChange<T> change = this.taken.Peek();

                if (change.IsReset)
                {
                    this.taken.Dequeue();
                    this.items.Clear();
                    this.items.AddRange(change.ResetItems);
                    this.EndTheChangesWhereNoneIsLeft();

                    return ListResetEventArgs;
                }

                if (this.nextOperation < change.Operations.Count)
                {
                    ListOperation<T> operation = change.Operations[this.nextOperation];
                    this.nextOperation++;
                    this.remainingOperations--;

                    return this.Apply(operation: operation, makesArguments: makesArguments);
                }

                this.taken.Dequeue();
                this.nextOperation = 0;
                this.EndTheChangesWhereNoneIsLeft();
            }

            return null;
        }

        private void EndTheChangesWhereNoneIsLeft()
        {
            if (this.taken.Count == 0)
            {
                this.takenHasReset = false;
            }
        }

        private NotifyCollectionChangedEventArgs Apply(ListOperation<T> operation, bool makesArguments)
        {
            switch (operation.Kind)
            {
                case ListOperationKind.Insert:
                    this.items.Insert(index: operation.Index, item: operation.Item);

                    return makesArguments
                        ? new NotifyCollectionChangedEventArgs(
                            action: NotifyCollectionChangedAction.Add,
                            changedItem: operation.Item,
                            index: operation.Index)
                        : ListResetEventArgs;
                case ListOperationKind.Remove:
                    this.items.RemoveAt(operation.Index);

                    return makesArguments
                        ? new NotifyCollectionChangedEventArgs(
                            action: NotifyCollectionChangedAction.Remove,
                            changedItem: operation.Item,
                            index: operation.Index)
                        : ListResetEventArgs;
                case ListOperationKind.Move:
                    this.items.RemoveAt(operation.OldIndex);
                    this.items.Insert(index: operation.Index, item: operation.Item);

                    return makesArguments
                        ? new NotifyCollectionChangedEventArgs(
                            action: NotifyCollectionChangedAction.Move,
                            changedItem: operation.Item,
                            index: operation.Index,
                            oldIndex: operation.OldIndex)
                        : ListResetEventArgs;
                case ListOperationKind.Replace:
                    this.items[operation.Index] = operation.Item;

                    return makesArguments
                        ? new NotifyCollectionChangedEventArgs(
                            action: NotifyCollectionChangedAction.Replace,
                            newItem: operation.Item,
                            oldItem: operation.OldItem,
                            index: operation.Index)
                        : ListResetEventArgs;
                default:
                    throw new InvalidOperationException("A list operation has a kind that this code does not know.");
            }
        }
    }
}
