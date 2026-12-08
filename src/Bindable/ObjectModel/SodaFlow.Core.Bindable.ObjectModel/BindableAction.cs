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
    ///     You can build this on any thread. The build takes the availability. See
    ///     <see cref="SampleAtTheBuild{T}" />. The first handler of
    ///     <see cref="CanExecuteChanged" /> posts the link to the availability cell.
    ///     The transaction of that link samples the availability when it closes, and
    ///     the binding thread reads that sample. The scheduler moves each subsequent
    ///     change to the binding thread. While no handler is attached, the command is
    ///     not in the graph, and <see cref="CanExecute" /> reads a sample of the cell.
    ///     While the posted link is in the queue, <see cref="CanExecute" /> gives the
    ///     last availability that the command gave, or the availability at the build,
    ///     and does not wait.
    ///     <see cref="Dispose" /> can run on any thread, thus only atomic operations
    ///     change the field that holds the availability.
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    internal class BindableAction<T> : IBindableAction<T>, ILastAction, ILinkedBindable
        where T : notnull
    {
        private const int NotSampled = 0;

        private const int NotExecutable = 1;

        private const int Executable = 2;

        private readonly StreamSink<T> firingsStreamSink;

        /// <summary>
        ///     The handlers of <see cref="CanExecuteChanged" />, and the listener on the
        ///     availability cell while one or more is attached.
        /// </summary>
        private readonly SubscriberLink<EventHandler> link;

        /// <summary>
        ///     The availability, the outcome, and the link of the newest update, for the
        ///     posted refresh. See <see cref="OnIsEnabledChanged" />.
        /// </summary>
        private readonly SingleWriterSlot<(bool Value, TransactionOutcome Outcome, int Link)> pending = new();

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
        ///     The availability that the command gave before the newest link, as
        ///     <see cref="canExecute" /> holds it. See <see cref="AnnounceLink" />. Only
        ///     the binding thread reads and writes it.
        /// </summary>
        private int givenBeforeLink;

        /// <summary>
        ///     The sample from the newest link. See
        ///     <see cref="SampleAtCloseAndListenToUpdates{T}" /> for the cause.
        ///     <see cref="ReadCanExecute" /> reads it one time for each link.
        /// </summary>
        private InitialSample<bool>? initialCanExecute;

        /// <summary>
        ///     The count of the links. See <see cref="OneWayBindableValue{T}" />: a refresh
        ///     ignores an update from a previous link.
        /// </summary>
        private int links;

        /// <summary>
        ///     One while a posted refresh did not start. An update that finds it set
        ///     posts nothing. See <see cref="OnIsEnabledChanged" />.
        /// </summary>
        private int refreshPosted;

        internal BindableAction(
            StreamSink<T> firingsStreamSink,
            Cell<bool>? isEnabledCell,
            IBindingScheduler scheduler)
        {
            this.firingsStreamSink =
                firingsStreamSink
                ?? throw new ArgumentNullException(nameof(firingsStreamSink));

            this.scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));

            this.IsEnabledCell = isEnabledCell ?? CellInternal.ConstantImpl(true);

            // See OneWayBindableValue: a read while the link of the first handler is in the queue
            // gives this availability, and does not wait. In a transaction, it comes at the close,
            // and ReadCanExecute takes it while the field holds NotSampled.
            this.initialCanExecute = SampleAtTheBuild(cell: this.IsEnabledCell, value: out bool atTheBuild);

            if (this.initialCanExecute == null)
            {
                this.canExecute = atTheBuild ? Executable : NotExecutable;
            }

            this.refresh = this.Refresh;
            this.link = new SubscriberLink<EventHandler>(owner: this, scheduler: this.scheduler);
        }

        /// <summary>
        ///     The first handler posts the link of this command to its availability cell,
        ///     and the last handler to go posts the unlink. The accessors take no lock.
        ///     See <see cref="SubscriberLink{THandler}" />.
        /// </summary>
        // ReSharper disable once InheritdocConsiderUsage - The link to the cell is what this event adds to the interface.
        public event EventHandler? CanExecuteChanged
        {
            add => this.link.Add(value);
            remove => this.link.Remove(value);
        }

        /// <inheritdoc />
        public Stream<T> FiringsStream => this.firingsStreamSink;

        /// <inheritdoc />
        public Cell<bool> IsEnabledCell { get; }

        /// <inheritdoc />
        public bool IsDisposed => Volatile.Read(ref this.disposed) != 0;

        // While a handler is attached, also before its posted link runs, this gives the field and
        // does not wait. See OneWayBindableValue.Value for the cause. With no handler, no update
        // reaches this object, thus the availability comes from the cell, and the sample waits for
        // a transaction that is open on a different thread. The field keeps the sample, thus the
        // link can tell if the availability changed after this read, and a Dispose can tell if the
        // binding showed the command as available.
        public bool CanExecute(object? parameter)
        {
            if (this.IsDisposed)
            {
                return false;
            }

            if (this.link.Handlers != null)
            {
                return this.ReadCanExecute();
            }

            bool sampled = this.IsEnabledCell.SampleImpl();
            Volatile.Write(location: ref this.canExecute, value: sampled ? Executable : NotExecutable);

            return sampled;
        }

        /// <inheritdoc />
        public IListener Link()
        {
            Interlocked.Increment(ref this.links);

            (InitialSample<bool> sample, IListener listener) =
                SampleAtCloseAndListenToUpdates(cell: this.IsEnabledCell, handler: this.OnIsEnabledChanged);

            // The field holds the availability that the command gave last: from a read, a
            // previous link, or the build. It holds NotSampled when nothing read it since a build
            // in a transaction, and then the link announces nothing. The next read takes this
            // sample. Dispose writes the field too, and CanExecute tests the disposal
            // first, thus that write needs no protection here.
            Volatile.Write(location: ref this.initialCanExecute, value: sample);
            this.givenBeforeLink = Interlocked.Exchange(location1: ref this.canExecute, value: NotSampled);

            return listener;
        }

        /// <inheritdoc />
        public void AnnounceLink()
        {
            int before = this.givenBeforeLink;
            this.givenBeforeLink = NotSampled;

            // The read puts the sample of the link into the field, also when nothing was given
            // before. The next link then compares with it.
            bool now = this.ReadCanExecute();

            if (before == NotSampled || this.IsDisposed || now == (before == Executable))
            {
                return;
            }

            this.link.Handlers?.Invoke(sender: this, e: EventArgs.Empty);
        }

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

            // This code unlinks the command and removes the handlers before it raises the
            // notification. Thus, a handler cannot attach again and cannot run two times. The local
            // variable keeps the one notification that this command must still send. With no
            // handler, no binding holds an availability to correct.
            EventHandler? handler = this.link.Dispose();

            if (handler == null)
            {
                return;
            }

            // This reads the sample first, thus the exchange gives a value and not NotSampled.
            // A binding engine can attach to CanExecuteChanged before it calls CanExecute, and
            // that engine must also get the notification.
            _ = this.ReadCanExecute();

            bool wasExecutable =
                Interlocked.Exchange(location1: ref this.canExecute, value: NotExecutable) == Executable;

            if (!wasExecutable)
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
            this.pending.Write((value, TransactionInternal.CurrentOutcome(), Volatile.Read(ref this.links)));
            this.PostRefresh();
        }

        private void PostRefresh()
        {
            if (Interlocked.Exchange(location1: ref this.refreshPosted, value: 1) != 0)
            {
                return;
            }

            // See OneWayBindableValue.PostRefresh: a transaction that fails can drop the post, and
            // its discard clears the flag.
            TransactionInternal.GetCurrentTransaction()?.Last(this);
            this.scheduler.Post(this.refresh);
        }

        void ILastAction.Commit(TransactionInternal trans)
        {
        }

        void ILastAction.Discard(TransactionInternal trans) =>
            Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);

        // A transaction that fails after the update can discard the change of the cell. Thus, this
        // uses the value of the update only when the outcome is known as committed, and reads the
        // cell in each other state.
        private void Refresh()
        {
            Interlocked.Exchange(location1: ref this.refreshPosted, value: 0);

            if (this.IsDisposed)
            {
                return;
            }

            (bool value, TransactionOutcome outcome, int link) = this.pending.Read();

            // See OneWayBindableValue.Refresh. An update from a previous link can be older than
            // the sample of this link. With no link, no handler gets the notification.
            if (link != Volatile.Read(ref this.links) || !this.link.IsLinked)
            {
                return;
            }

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
            this.link.Handlers?.Invoke(sender: this, e: EventArgs.Empty);
        }

        /// <summary>
        ///     Gives the availability, and puts the sample from the newest link into the
        ///     field on the first read after that link.
        /// </summary>
        private bool ReadCanExecute()
        {
            int state = Volatile.Read(ref this.canExecute);

            if (state == NotSampled)
            {
                // A Dispose that runs while a link stores its sample can find no sample. The
                // command is then disposed, and is not executable.
                int sampled = Volatile.Read(ref this.initialCanExecute)?.Read() == true ? Executable : NotExecutable;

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
