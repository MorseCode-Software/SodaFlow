using System;
using System.ComponentModel;
using System.Threading;

namespace SodaFlow.Bindable.ObjectModel;

internal static partial class BindableCoreExtensionMethods
{
    /// <summary>
    ///     The shared parts of the implementations that give a notification. It
    ///     supplies one <c>"Value"</c> property-changed notification, access to the
    ///     scheduler, and a Dispose method that a caller can call more than one time.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private abstract class BindableValueBase(in IBindingScheduler scheduler)
        : INotifyPropertyChanged, IDisposable
    {
        /// <summary>This is cached, thus each notification makes no allocation.</summary>
        private static readonly PropertyChangedEventArgs ValueChangedEventArgs = new("Value");

        // The notifications that run on this thread, for a scheduler from outside this package. A
        // handler can raise a second one inside the first, thus this is a count.
        [ThreadStatic]
        private static int notifications;

        // The schedulers of this package do not need the count. One knows when it runs a refresh, and
        // the other one has no controls. The count made a refresh about 2% slower on .NET 10.
        private readonly bool countsNotifications =
            scheduler is not (SynchronizationContextBindingScheduler or ImmediateBindingScheduler);

        private int disposed;

        /// <summary>The scheduler that moves a notification to the binding thread.</summary>
        protected IBindingScheduler Scheduler { get; } =
            scheduler ?? throw new ArgumentNullException(nameof(scheduler));

        /// <summary>
        ///     True while the binding thread applies updates of the graph. A write that
        ///     comes in that time is the answer of a control to an update, and not a write
        ///     of the user.
        /// </summary>
        protected bool IsApplyingUpdates =>
            this.countsNotifications
                ? notifications > 0
                : this.Scheduler is SynchronizationContextBindingScheduler { IsRefreshing: true };

        /// <summary>This is true after <see cref="Dispose" /> runs.</summary>
        protected bool IsDisposed => Volatile.Read(ref this.disposed) != 0;

        public void Dispose()
        {
            if (Interlocked.Exchange(location1: ref this.disposed, value: 1) != 0)
            {
                return;
            }

            this.DisposeCore();
            this.PropertyChanged = null;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>
        ///     Raises <see cref="PropertyChanged" /> for <c>Value</c>. Call this on
        ///     the binding thread.
        /// </summary>
        protected void RaiseValueChanged()
        {
            if (this.countsNotifications)
            {
                this.RaiseAndCount();

                return;
            }

            this.PropertyChanged?.Invoke(sender: this, e: ValueChangedEventArgs);
        }

        private void RaiseAndCount()
        {
            notifications++;

            try
            {
                this.PropertyChanged?.Invoke(sender: this, e: ValueChangedEventArgs);
            }
            finally
            {
                notifications--;
            }
        }

        protected void ThrowIfDisposed() => ThrowHelper.ThrowIfDisposed(condition: this.IsDisposed, instance: this);

        /// <summary>Stops the subscription to the FRP graph. SodaFlow calls this one time.</summary>
        protected abstract void DisposeCore();
    }
}
