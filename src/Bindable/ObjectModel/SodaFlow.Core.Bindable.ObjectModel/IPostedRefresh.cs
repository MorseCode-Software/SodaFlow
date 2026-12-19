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
