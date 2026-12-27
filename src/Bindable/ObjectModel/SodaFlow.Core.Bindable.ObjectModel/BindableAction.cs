using System;
using System.Threading;
using System.Windows.Input;
using JetBrains.Annotations;

namespace SodaFlow.Bindable.ObjectModel;

[PublicAPI]
internal static partial class BindableCoreExtensionMethods
{
    /// <summary>
    ///     An <see cref="ICommand" /> that moves its <c>CommandParameter</c> to the
    ///     stream. A <see cref="Cell{T}" /> of <see cref="bool" /> controls when the
    ///     command is available.
    /// </summary>
    /// <remarks>
    ///     You can build this on any thread. The building transaction samples the
    ///     availability when it closes, and the binding thread reads that sample. The
    ///     scheduler moves each subsequent change to the binding thread.
    ///     <see cref="Dispose" /> can run on any thread, thus only atomic operations
    ///     change the field that holds the availability.
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    internal class BindableAction<T> : IBindableAction<T>, ILastAction, IPostedRefresh
        where T : notnull
    {
        private const int NotSampled = 0;

        private const int NotExecutable = 1;

        private const int Executable = 2;

#if NET
        private const int NullNotTested = 0;

        private const int NullAccepted = 1;

        private const int NullRefused = 2;
#endif

        private readonly StreamSink<T> firingsStreamSink;

        /// <summary>
        ///     The sample from the constructor. See
        ///     <see cref="SampleAtCloseAndListenToUpdates{T}" /> for the cause.
        ///     <see cref="ReadCanExecute" /> reads it one time only.
        /// </summary>
        private readonly InitialSample<bool> initialCanExecute;

        /// <summary>
        ///     This field is necessary. The subscription to the availability cell is weak,
        ///     thus this field keeps it alive.
        /// </summary>
        private readonly IListener listener;

        /// <summary>
        ///     The availability and the outcome of the newest update, for the posted
        ///     refresh. See <see cref="OnIsEnabledChanged" />.
        /// </summary>
        private readonly SingleWriterSlot<(bool Value, TransactionOutcome Outcome)> pending = new();

        /// <summary>The one delegate that each update posts.</summary>
        private readonly Action refresh;

        private readonly IBindingScheduler scheduler;

        /// <summary>
        ///     <see cref="NotSampled" />, <see cref="NotExecutable" />, or
        ///     <see cref="Executable" />. Read it with <see cref="ReadCanExecute" />.
        /// </summary>
        private int canExecute;

        private int disposed;

        /// <summary>
        ///     One while a posted refresh did not start. An update that finds it set
        ///     posts nothing. See <see cref="OnIsEnabledChanged" />.
        /// </summary>
        private int refreshPosted;

#if NET
        /// <summary>
        ///     The answer of <see cref="ValidateParameter" /> to a null parameter, one of
        ///     <see cref="NullNotTested" />, <see cref="NullAccepted" />, and
        ///     <see cref="NullRefused" />.
        /// </summary>
        private int nullParameter;
#endif

        internal BindableAction(
            StreamSink<T> firingsStreamSink,
            Cell<bool>? isEnabledCell,
            IBindingScheduler scheduler)
        {
            this.firingsStreamSink =
                firingsStreamSink
                ?? throw new ArgumentNullException(nameof(firingsStreamSink));

            this.scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));

            Cell<bool> resolvedIsEnabledCell = isEnabledCell ?? CellInternal.ConstantImpl(true);
            this.refresh = this.Refresh;

            (this.initialCanExecute, this.listener) =
                SampleAtCloseAndListenToUpdates(cell: resolvedIsEnabledCell, handler: this.OnIsEnabledChanged);

            this.IsEnabledCell = resolvedIsEnabledCell;
        }

        public event EventHandler? CanExecuteChanged;

        /// <inheritdoc />
        public Stream<T> FiringsStream => this.firingsStreamSink;

        /// <inheritdoc />
        public Cell<bool> IsEnabledCell { get; }

        // A binding gives a null parameter while its source has no value, such as a selection that
        // is empty. A command whose type cannot hold null then answers that it is not available.
        // Thus, the button is disabled, and a click cannot throw out of the event of the control.
        // .NET Framework WPF does not ask again when only the parameter changes. Thus, that build
        // keeps the earlier answer, so that a command does not stay disabled for a new parameter.
        public bool CanExecute(object? parameter) =>
            Volatile.Read(ref this.disposed) == 0
#if NET
            && (parameter is not null || this.TakesNull())
#endif
            && this.ReadCanExecute();

#if NET
        // The subclasses of the language wrappers say in ValidateParameter which values they take.
        // Thus, this code asks that method one time, at the first null, and keeps the answer.
        private bool TakesNull()
        {
            int answer = Volatile.Read(ref this.nullParameter);

            if (answer == NullNotTested)
            {
                try
                {
                    this.ValidateParameter(null);
                    answer = NullAccepted;
                }
                catch (InvalidOperationException)
                {
                    answer = NullRefused;
                }

                Volatile.Write(location: ref this.nullParameter, value: answer);
            }

            return answer == NullAccepted;
        }
#endif

        public void Execute(object? parameter)
        {
            if (!this.CanExecute(parameter))
            {
                return;
            }

            // This code tests the value here and not in the posted action. The test of the type
            // is a diagnostic for the author of the XAML, and it must throw where that person can
            // see it. When a transaction is open, PostWrite defers the send until that transaction
            // releases the lock. A throw from the deferred send then comes out of the code that
            // opened that transaction, which has no connection to this command.
            this.ValidateParameter(parameter);

            // The state carries this object and the parameter, thus the post captures nothing.
            PostWrite(write: static s => s.Self.SendIfEnabled(s.Parameter), state: (Self: this, Parameter: parameter));
        }

        // CanExecute reads a copy of the availability that the scheduler moves to the binding
        // thread, and that copy can be older than the cell. Thus, the send reads the cell again in
        // its own transaction, as Gate does, and a disabled command sends nothing.
        //
        // The send also tests the disposal again, as the WriteToGraph of a two-way value does.
        // PostWrite defers while a transaction is open. Thus, a Dispose between the Execute and the
        // send comes first, and the send must not fire. Before, such a command fired.
        private void SendIfEnabled(object? parameter)
        {
            if (Volatile.Read(ref this.disposed) != 0 || !this.IsEnabledCell.SampleImpl())
            {
                return;
            }

            this.SendValue(streamSink: this.firingsStreamSink, value: parameter);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(location1: ref this.disposed, value: 1) != 0)
            {
                return;
            }

            this.listener.Dispose();

            // This reads the sample first, thus the exchange gives a value and not NotSampled.
            // A binding engine can attach to CanExecuteChanged before it calls CanExecute, and
            // that engine must also get the notification.
            _ = this.ReadCanExecute();

            bool wasExecutable =
                Interlocked.Exchange(location1: ref this.canExecute, value: NotExecutable) == Executable;

            // This code removes the handlers before it raises the notification. Thus, a handler
            // cannot attach again and cannot run two times. The local variable keeps the one
            // notification that this command must still send.
            EventHandler? handler = this.CanExecuteChanged;
            this.CanExecuteChanged = null;

            if (!wasExecutable || handler == null)
            {
                return;
            }

            // A binding engine caches the last result of CanExecute and asks again only when
            // this command tells it to. Without this notification, a command that a caller
            // disposed looks available. A user can click it, and the click does nothing. This
            // code posts the notification and does not raise it on the calling thread, because a
            // caller can call Dispose from any thread.
            this.scheduler.Post(() => handler(sender: this, e: EventArgs.Empty));
        }

        // The message names the type that the binding supplied, thus the author of the XAML can
        // find the incorrect binding without a debugger.
        private static InvalidOperationException GetInvalidTypeException(object? value) =>
            new(
                "The command parameter must be of type "
                + typeof(T).FullName
                + ", but it is "
                + (value?.GetType().FullName ?? "null")
                + ".");

        /// <summary>
        ///     Prevents a binding from the author of the XAML that gives a
        ///     <c>CommandParameter</c> of an incorrect type. This runs before the send
        ///     goes into the queue, thus the exception reaches the caller of
        ///     <see cref="Execute" />.
        /// </summary>
        /// <param name="value">The command parameter, as the binding engine supplied it.</param>
        /// <exception cref="InvalidOperationException">
        ///     <paramref name="value" /> is not a <typeparamref name="T" />, and it is not
        ///     a null that <typeparamref name="T" /> can hold.
        /// </exception>
        protected virtual void ValidateParameter(object? value)
        {
            if (value is T)
            {
                return;
            }

            throw GetInvalidTypeException(value);
        }

        /// <summary>
        ///     Sends the parameter into the stream. <see cref="ValidateParameter" />
        ///     accepted it before this point, thus the conversion here cannot fail.
        /// </summary>
        protected virtual void SendValue(StreamSink<T> streamSink, object? value) =>
            streamSink.SendImpl(
                value switch
                {
                    T typedValue => typedValue,
                    _ => throw GetInvalidTypeException(value)
                });

        // The same structure as OneWayBindableValue.OnSourceChanged, which gives each cause. The
        // update and the outcome of its transaction go into the slot, and the post is the one
        // delegate that this command keeps. Before, each update posted a closure of its own. Thus,
        // a sequence of updates that the binding thread drains together announces one time at most.
        private void OnIsEnabledChanged(bool value)
        {
            this.pending.Write((value, TransactionInternal.CurrentOutcome()));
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

            // See OneWayBindableValue.PostRefresh: a transaction that fails can drop the post, and
            // its discard clears the flag.
            transaction.Last(this);

            SynchronizationContextBindingScheduler.PostRefresh(
                scheduler: this.scheduler,
                refresh: this.refresh,
                transaction: transaction,
                kind: RefreshKind.Command);
        }

        // See OneWayBindableValue.PostRefreshWithNoTransaction.
        private void PostRefreshWithNoTransaction()
        {
            try
            {
                SynchronizationContextBindingScheduler.PostRefresh(
                    scheduler: this.scheduler,
                    refresh: this.refresh,
                    transaction: null,
                    kind: RefreshKind.Command);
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

        // A transaction that fails after the update can discard the change of the cell. Thus, this
        // uses the value of the update only when the outcome is known as committed, and reads the
        // cell in each other state.
        private void Refresh()
        {
            Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);

            if (Volatile.Read(ref this.disposed) != 0)
            {
                return;
            }

            (bool value, TransactionOutcome outcome) = this.pending.Read();

            // See OneWayBindableValue.Refresh for the cause, for the wait in the transaction, and for
            // the post after the release of the lock.
            if (!outcome.Known && TransactionInternal.GetCurrentTransaction() != null)
            {
                TransactionInternal.AfterReleaseImpl(this.PostRefresh);

                return;
            }

            bool authoritative = outcome.Committed ? value : this.IsEnabledCell.SampleImpl();

            if (this.ReadCanExecute() == authoritative)
            {
                return;
            }

            Volatile.Write(location: ref this.canExecute, value: authoritative ? Executable : NotExecutable);
            this.CanExecuteChanged?.Invoke(sender: this, e: EventArgs.Empty);
        }

        /// <summary>
        ///     Gives the availability, and puts the sample from the constructor into the
        ///     field on the first read.
        /// </summary>
        private bool ReadCanExecute()
        {
            int state = Volatile.Read(ref this.canExecute);

            if (state == NotSampled)
            {
                int sampled = this.initialCanExecute.Read() ? Executable : NotExecutable;

                // Dispose can write the field between the read above and this line. Its value
                // is newer than the sample, thus it wins.
                int previous =
                    Interlocked.CompareExchange(location1: ref this.canExecute, value: sampled, comparand: NotSampled);

                state = previous == NotSampled ? sampled : previous;
            }

            return state == Executable;
        }
    }
}
