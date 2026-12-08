using System;
using System.ComponentModel;
using System.Threading;

namespace SodaFlow.Bindable.ObjectModel;

internal static partial class BindableCoreExtensionMethods
{
    /// <summary>
    ///     The shared parts of the implementations that give a notification. It
    ///     supplies one <c>"Value"</c> property-changed notification and access to the
    ///     scheduler. It also supplies the link to the graph while a handler is
    ///     attached, and a Dispose method. A caller can call that Dispose more than
    ///     one time.
    /// </summary>
    /// <remarks>
    ///     The bindable listens to its cell only while <see cref="PropertyChanged" />
    ///     has a handler. While no handler is attached, <c>Value</c> reads a sample of
    ///     the cell. While the link of the first handler is in the queue, <c>Value</c>
    ///     gives the last value that the bindable gave, or its value at the build. See
    ///     <see cref="SubscriberLink{THandler}" />.
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    private abstract class BindableValueBase : INotifyPropertyChanged, IDisposable, ILinkedBindable
    {
        /// <summary>This is cached, thus each notification makes no allocation.</summary>
        private static readonly PropertyChangedEventArgs ValueChangedEventArgs = new("Value");

        private readonly SubscriberLink<PropertyChangedEventHandler> link;

        private int disposed;

        protected BindableValueBase(IBindingScheduler scheduler)
        {
            this.Scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
            this.link = new SubscriberLink<PropertyChangedEventHandler>(owner: this, scheduler: this.Scheduler);
        }

        /// <summary>The scheduler that moves a notification to the binding thread.</summary>
        protected IBindingScheduler Scheduler { get; }

        /// <summary>This is true while the bindable listens to its cell.</summary>
        protected bool IsLinked => this.link.IsLinked;

        /// <summary>
        ///     This is true while a handler is attached and the bindable listens to its
        ///     cell.
        /// </summary>
        protected bool IsFollowed => this.link.IsFollowed;

        /// <summary>
        ///     This is true while a handler is attached, also before its posted link
        ///     runs. A read then gives the cached value and does not wait, and the link
        ///     corrects that value. With no handler, a read samples the cell.
        /// </summary>
        protected bool HasHandlers => this.link.Handlers != null;

        /// <inheritdoc />
        public bool IsDisposed => Volatile.Read(ref this.disposed) != 0;

        public void Dispose()
        {
            if (Interlocked.Exchange(location1: ref this.disposed, value: 1) != 0)
            {
                return;
            }

            _ = this.link.Dispose();
        }

        /// <summary>
        ///     The first handler posts the link of this bindable to its cell, and the last
        ///     handler to go posts the unlink. The accessors take no lock. See
        ///     <see cref="SubscriberLink{THandler}" />.
        /// </summary>
        // ReSharper disable once InheritdocConsiderUsage - The link to the cell is what this event adds to the interface.
        public event PropertyChangedEventHandler? PropertyChanged
        {
            add => this.link.Add(value);
            remove => this.link.Remove(value);
        }

        /// <inheritdoc />
        public abstract IListener Link();

        /// <inheritdoc />
        public abstract void AnnounceLink();

        /// <summary>
        ///     Raises <see cref="PropertyChanged" /> for <c>Value</c>. Call this on
        ///     the binding thread.
        /// </summary>
        protected void RaiseValueChanged() => this.link.Handlers?.Invoke(sender: this, e: ValueChangedEventArgs);

        protected void ThrowIfDisposed() => ThrowHelper.ThrowIfDisposed(condition: this.IsDisposed, instance: this);
    }
}
