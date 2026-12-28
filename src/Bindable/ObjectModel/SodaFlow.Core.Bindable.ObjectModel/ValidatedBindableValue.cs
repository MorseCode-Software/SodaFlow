using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;

namespace SodaFlow.Bindable.ObjectModel;

internal static partial class BindableCoreExtensionMethods
{
    /// <summary>This is cached, thus a change of the errors makes no allocation for its event.</summary>
    private static readonly DataErrorsChangedEventArgs ValueErrorsChangedEventArgs = new("Value");

    /// <summary>
    ///     Shows a cell sink as a two-way bindable property with its errors. The
    ///     value is the two-way value that <c>ToTwoWayImpl</c> gives.
    /// </summary>
    internal static IValidatedBindableValue<T> ToValidatedTwoWayImpl<T>(
        this CellSink<T> cellSink,
        Cell<IReadOnlyList<string>> errorsCell,
        IBindingScheduler scheduler,
        IEqualityComparer<T>? comparer = null,
        Action<BindableWriteFailure>? handleWriteFailure = null)
    {
        ThrowHelper.ThrowIfNull(argument: cellSink, paramName: nameof(cellSink));
        ThrowHelper.ThrowIfNull(argument: errorsCell, paramName: nameof(errorsCell));

        return new ValidatedBindableValue<T>(
            inner: cellSink.ToTwoWayImpl(
                scheduler: scheduler,
                comparer: comparer,
                handleWriteFailure: handleWriteFailure),
            errorsCell: errorsCell,
            scheduler: scheduler);
    }

    /// <summary>
    ///     Shows a cell as a two-way bindable property with its errors, and sends
    ///     the writes of the view into <paramref name="editsStreamSink" />.
    /// </summary>
    internal static IValidatedBindableValue<T> ToValidatedTwoWayImpl<T>(
        this Cell<T> cell,
        StreamSink<T> editsStreamSink,
        Cell<IReadOnlyList<string>> errorsCell,
        IBindingScheduler scheduler,
        IEqualityComparer<T>? comparer = null,
        Action<BindableWriteFailure>? handleWriteFailure = null)
    {
        ThrowHelper.ThrowIfNull(argument: errorsCell, paramName: nameof(errorsCell));

        return new ValidatedBindableValue<T>(
            inner: cell.ToTwoWayImpl(
                editsStreamSink: editsStreamSink,
                scheduler: scheduler,
                comparer: comparer,
                handleWriteFailure: handleWriteFailure),
            errorsCell: errorsCell,
            scheduler: scheduler);
    }

    /// <summary>
    ///     A two-way value with the errors of a cell, through
    ///     <see cref="INotifyDataErrorInfo" />.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The value is an inner two-way value, with no change. This object raises
    ///         its <see cref="INotifyPropertyChanged.PropertyChanged" /> again, with
    ///         itself as the sender. Thus, an edit costs what the two-way value costs,
    ///         and one call more.
    ///     </para>
    ///     <para>
    ///         The listener on the errors runs in the transaction. It keeps the errors
    ///         as the errors of the open transaction, and registers a last action. The
    ///         commit of that action moves them to the committed errors, and asks for a
    ///         post after the release of the lock. The discard drops them. Thus, a
    ///         transaction that fails raises nothing.
    ///     </para>
    ///     <para>
    ///         The post has no transaction, thus it comes after the batch of the
    ///         transaction. The refresh of a read-only value runs first in a batch, and
    ///         a post in the batch puts the errors before the value. A control must get
    ///         the value first. The job takes the committed errors, compares their
    ///         strings with the errors that it has, and raises
    ///         <see cref="ErrorsChanged" /> only for a change.
    ///     </para>
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class ValidatedBindableValue<T> : IValidatedBindableValue<T>, ILastAction
    {
        private readonly ITwoWayBindableValue<T> inner;

        private readonly Cell<IReadOnlyList<string>> errorsCell;

        /// <summary>
        ///     This field is necessary. The subscription is weak, thus this field keeps it
        ///     alive. It also keeps the graph above it alive. Do not make it a local
        ///     variable.
        /// </summary>
        private readonly IListener listener;

        /// <summary>The one delegate that each change of the errors posts.</summary>
        private readonly Action refresh;

        /// <summary>The delegate of a post after the release of the lock.</summary>
        private readonly Action postRefresh;

        private readonly IBindingScheduler scheduler;

        /// <summary>
        ///     The errors that the binding engine reads. Only the binding thread reads and
        ///     writes this field, and also <see cref="initialErrors" />. One field holds the
        ///     errors, thus <see cref="HasErrors" /> and <see cref="GetErrors" /> always
        ///     agree.
        /// </summary>
        private IReadOnlyList<string> errors = [];

        /// <summary>
        ///     The sample from the constructor, until the first use of the errors. Then it
        ///     is null.
        /// </summary>
        private InitialSample<IReadOnlyList<string>>? initialErrors;

        /// <summary>
        ///     The errors of the transaction that is open, until its last action or its
        ///     discard. One transaction runs at a time, and only a thread in a
        ///     transaction touches this field. Thus, it is a usual field.
        /// </summary>
        private IReadOnlyList<string>? uncommitted;

        /// <summary>
        ///     The newest errors that committed and that no job took. The commit writes
        ///     them, and a job takes them with an exchange.
        /// </summary>
        private IReadOnlyList<string>? committed;

        /// <summary>
        ///     The transaction that builds this value. The initial sample holds its
        ///     errors, thus the listener ignores them.
        /// </summary>
        private long buildingTransactionId;

        /// <summary>One while a posted refresh did not start, as for a one-way value.</summary>
        private int refreshPosted;

        private int disposed;

        internal ValidatedBindableValue(
            ITwoWayBindableValue<T> inner,
            Cell<IReadOnlyList<string>> errorsCell,
            IBindingScheduler scheduler)
        {
            this.inner = inner ?? throw new ArgumentNullException(nameof(inner));
            this.errorsCell = errorsCell ?? throw new ArgumentNullException(nameof(errorsCell));
            this.scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
            this.refresh = this.Refresh;
            this.postRefresh = this.PostRefreshWithNoTransaction;

            // The sample and the listener are in one transaction. Thus, no change comes between
            // the two. The listener does not touch the errors that the binding engine reads. It
            // only keeps the errors of the transaction.
            (this.initialErrors, this.listener) =
                TransactionInternal.Apply(
                    code: static (transaction, _, self) =>
                    {
                        self.buildingTransactionId = transaction.Id;

                        return (InitialSample<IReadOnlyList<string>>.Take(
                                transaction: transaction,
                                cell: self.errorsCell),
                            ListenToUpdates(cell: self.errorsCell, handler: self.OnErrorsUpdated));
                    },
                    state: this);

            this.inner.PropertyChanged += this.OnInnerPropertyChanged;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;

        /// <inheritdoc />
        public Cell<T> Cell => this.inner.Cell;

        /// <inheritdoc cref="ITwoWayBindableValue{T}.Value" />
        public T Value
        {
            get => this.inner.Value;
            set => this.inner.Value = value;
        }

        /// <inheritdoc />
        public bool HasErrors => this.Errors("IValidatedBindableValue<T>.HasErrors").Count > 0;

        private bool IsDisposed => Volatile.Read(ref this.disposed) != 0;

        // Stops the value and the listener on the errors. A job that is in the queue then does
        // nothing, and the errors stay for a control that reads them while it unbinds.
        public void Dispose()
        {
            if (Interlocked.Exchange(location1: ref this.disposed, value: 1) != 0)
            {
                return;
            }

            this.inner.Dispose();
            this.listener.Dispose();
            this.PropertyChanged = null;
            this.ErrorsChanged = null;
        }

        /// <inheritdoc />
        public IEnumerable GetErrors(string? propertyName)
        {
            IReadOnlyList<string> current = this.Errors("IValidatedBindableValue<T>.GetErrors");

            return string.IsNullOrEmpty(propertyName) || propertyName == nameof(this.Value)
                ? current
                : [];
        }

        private static IReadOnlyList<string> NoErrorsForNull(IReadOnlyList<string>? newErrors) =>
            newErrors ?? [];

        private static bool HaveTheSameStrings(IReadOnlyList<string> first, IReadOnlyList<string> second)
        {
            if (ReferenceEquals(objA: first, objB: second))
            {
                return true;
            }

            if (first.Count != second.Count)
            {
                return false;
            }

            // ReSharper disable once LoopCanBeConvertedToQuery - A for loop makes no enumerator.
            for (int position = 0; position < first.Count; position++)
            {
                if (!string.Equals(a: first[position], b: second[position], comparisonType: StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        // The value raises its event on the binding thread, thus this raises it there also.
        private void OnInnerPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
            this.PropertyChanged?.Invoke(sender: this, e: e);

        // Checks the thread, and gives the errors. A read in the building transaction, on its
        // thread, gives the errors at that time. It does not keep them, because the close of that
        // transaction gives the first errors.
        private IReadOnlyList<string> Errors(string member)
        {
            this.scheduler.VerifyAccess(member);

            return this.ResolveInitialErrors() ? this.errors : this.ErrorsInTheBuildingTransaction();
        }

        private IReadOnlyList<string> ErrorsInTheBuildingTransaction() =>
            // ReSharper disable once NullableWarningSuppressionIsUsed - ResolveInitialErrors gives false only while the sample is there.
            NoErrorsForNull(this.initialErrors!.Read());

        /// <summary>
        ///     Keeps the first errors one time, on the binding thread. Gives false in the
        ///     building transaction, on its thread.
        /// </summary>
        /// <remarks>
        ///     The published sample is the errors at the close of the building
        ///     transaction. Each committed change came after that close. Without the
        ///     published sample, the building transaction failed or did not close. Then
        ///     this samples the cell and clears the committed errors, in one
        ///     transaction. The sample is then at least as new as the errors that it
        ///     clears.
        /// </remarks>
        private bool ResolveInitialErrors()
        {
            if (this.initialErrors is not { } sample)
            {
                return true;
            }

            if (sample.IsPublished)
            {
                this.errors = NoErrorsForNull(sample.Read());
                this.initialErrors = null;

                return true;
            }

            if (TransactionInternal.GetCurrentTransaction() is { } transaction
                && transaction.Id == this.buildingTransactionId)
            {
                return false;
            }

            this.errors = NoErrorsForNull(
                TransactionInternal.Apply(
                    code: static (_, _, self) =>
                    {
                        IReadOnlyList<string> current = self.errorsCell.SampleImpl();
                        Interlocked.Exchange(location1: ref self.committed, value: null);

                        return current;
                    },
                    state: this));

            this.initialErrors = null;

            return true;
        }

        /// <summary>
        ///     Keeps the errors of the open transaction, and registers the last action.
        ///     This never posts, because the post comes after the release of the lock.
        /// </summary>
        private void OnErrorsUpdated(IReadOnlyList<string> newErrors)
        {
            TransactionInternal transaction = TransactionInternal.CurrentTransaction();

            if (this.IsDisposed || transaction.Id == this.buildingTransactionId)
            {
                return;
            }

            this.uncommitted = NoErrorsForNull(newErrors);
            transaction.Last(this);
        }

        // The transaction committed. Its errors become the committed errors, and the post waits for
        // the release of the lock. The last actions run before the release. Thus, the post comes
        // after the batch of the value, and after each post that a listener made with Immediate.
        void ILastAction.Commit(TransactionInternal transaction)
        {
            if (this.uncommitted is not { } newErrors)
            {
                return;
            }

            this.uncommitted = null;
            Volatile.Write(location: ref this.committed, value: newErrors);
            TransactionInternal.AfterReleaseImpl(this.postRefresh);
        }

        // The transaction failed. Its errors go away, and nothing posts.
        void ILastAction.Discard(TransactionInternal transaction) => this.uncommitted = null;

        // A post with no transaction open. The context can throw from that post. Then no refresh is
        // in the queue, and no discard clears the flag. Thus, the catch clears it.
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

        /// <summary>The job on the binding thread.</summary>
        /// <remarks>
        ///     The flag is cleared before the job takes the errors, and the two are full
        ///     fences. Thus, where a post finds the flag set, the job in the queue takes
        ///     the errors of that commit. A post after the clear puts a new job in the
        ///     queue. The committed errors are always errors of a transaction that
        ///     committed. Thus, a job in a nested message loop, in an open transaction,
        ///     takes no errors of that transaction. That transaction posts again at its
        ///     commit.
        /// </remarks>
        private void Refresh()
        {
            Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);

            // The listener ignores the building transaction, thus no job runs in it.
            if (this.IsDisposed || !this.ResolveInitialErrors())
            {
                return;
            }

            if (Interlocked.Exchange(location1: ref this.committed, value: null) is not { } newErrors
                || HaveTheSameStrings(first: this.errors, second: newErrors))
            {
                return;
            }

            this.errors = newErrors;
            this.ErrorsChanged?.Invoke(sender: this, e: ValueErrorsChangedEventArgs);
        }
    }
}
