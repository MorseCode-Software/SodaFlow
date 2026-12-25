namespace SodaFlow.Bindable.ObjectModel;

/// <summary>
///     The target of the one refresh delegate that a bindable posts. A scheduler
///     calls <see cref="Dropped" /> when its context refuses an item that holds
///     that delegate.
/// </summary>
/// <remarks>
///     A bindable posts a refresh only when no refresh is in the queue. Only the
///     refresh or a discard tells it that the queue is empty again. After a
///     commit, a batch that the context refuses does not run the refresh, and no
///     discard runs. Without this call, the bindable then posts nothing at each
///     update after that.
/// </remarks>
internal interface IPostedRefresh
{
    /// <summary>
    ///     Tells the bindable that its posted refresh does not run. The next update
    ///     posts again.
    /// </summary>
    void Dropped();
}

/// <summary>
///     The refresh of a value that no view writes. A batch runs it before the
///     refresh of each value that a view can write. See
///     <see cref="SynchronizationContextBindingScheduler" />.
/// </summary>
// ReSharper disable once InheritdocConsiderUsage - The summary says when a batch runs this refresh.
internal interface IReadOnlyRefresh : IPostedRefresh;

/// <summary>
///     The refresh of a value that a view can write. See
///     <see cref="IReadOnlyRefresh" />.
/// </summary>
// ReSharper disable once InheritdocConsiderUsage - The summary says which values have this refresh.
internal interface IWritableRefresh : IPostedRefresh;

/// <summary>
///     The kind of bindable that posts a refresh. A batch reads it when it gets
///     the refresh, thus a batch in the correct sequence needs no test of each
///     action when it runs.
/// </summary>
internal enum RefreshKind
{
    ReadOnlyValue,
    WritableValue,
    Command
}
