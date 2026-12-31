namespace SodaFlow.Bindable.ObjectModel;

/// <summary>
///     The target of the one refresh delegate that a bindable posts. A scheduler
///     calls <see cref="Dropped" /> when its context refuses an item that holds
///     that delegate.
/// </summary>
/// <remarks>
///     A bindable posts a refresh only when no refresh is in the queue. Only the
///     refresh, a discard, or this call tells it that the queue is empty again.
///     A bindable of <see cref="SynchronizationContextBindingScheduler" />
///     registers no discard, because the scheduler sends its batch also after a
///     failure. A batch that the context refuses does not run the refresh.
///     Without this call, the bindable then posts nothing at each update after
///     that.
/// </remarks>
internal interface IPostedRefresh
{
    /// <summary>
    ///     Tells the bindable that its posted refresh does not run. The next update
    ///     posts again.
    /// </summary>
    void Dropped();
}
