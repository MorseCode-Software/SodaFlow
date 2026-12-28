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

        private int disposed;

        /// <summary>The scheduler that moves a notification to the binding thread.</summary>
        protected IBindingScheduler Scheduler { get; } =
            scheduler ?? throw new ArgumentNullException(nameof(scheduler));

        /// <summary>
        ///     True where a write that comes now is the answer of a control to an update
        ///     of the graph, and not a write of the user. A scheduler from outside this
        ///     package does not tell, and then this is false.
        /// </summary>
        protected bool IsApplyingUpdates =>
            this.Scheduler is SynchronizationContextBindingScheduler
            && SynchronizationContextBindingScheduler.IsAnswerOfAControl;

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
        protected void RaiseValueChanged() => this.PropertyChanged?.Invoke(sender: this, e: ValueChangedEventArgs);

        protected void ThrowIfDisposed() => ThrowHelper.ThrowIfDisposed(condition: this.IsDisposed, instance: this);

        /// <summary>Stops the subscription to the FRP graph. SodaFlow calls this one time.</summary>
        protected abstract void DisposeCore();
    }
}
