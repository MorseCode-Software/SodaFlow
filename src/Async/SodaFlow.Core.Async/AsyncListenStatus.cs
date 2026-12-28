using System;
using System.Threading;
using System.Threading.Tasks;
using JetBrains.Annotations;

namespace SodaFlow.Async;

/// <summary>
///     The status of a ListenAsync pipeline, without the part that the input type
///     decides. It tells if a handler runs, and it is the only handle to stop the
///     pipeline. See <see cref="Dispose" />. A caller that does not read
///     <see cref="AsyncListenStatus{TInput}.ItemsCell" /> and does not call
///     Execute can hold this type, and does not have to name the input type.
///     <see cref="AsyncListenStatus{TInput}" /> is the type that ListenAsync
///     returns.
/// </summary>
/// <remarks>
///     A ListenAsync pipeline is a MapAsync pipeline with no results. This type
///     has no relation to <see cref="AsyncMapStatus" />.
/// </remarks>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public abstract class AsyncListenStatus : IDisposable
{
    private readonly AsyncMapStatus status;

    // private protected, and not internal: AsyncListenStatus<TInput> is the one subclass, and it is
    // in this assembly. This prevents a subclass by external code, as AsyncMapStatus does.
    private protected AsyncListenStatus(AsyncMapStatus status) => this.status = status;

    /// <summary>
    ///     True while one item or more has Status == Running. An item with the Queued
    ///     status does not count. This cell updates only when its value changes. See
    ///     <see cref="AsyncMapStatus.IsRunningCell" />.
    /// </summary>
    public Cell<bool> IsRunningCell => this.status.IsRunningCell;

    /// <summary>
    ///     The value of <see cref="IsRunningCell" />. This cell updates at each change
    ///     of the queue, also when its value stays the same.
    /// </summary>
    public Cell<bool> IsRunning => this.status.IsRunning;

    /// <summary>
    ///     Stops this pipeline. The pipeline admits no more values from the source
    ///     stream. The rules of <see cref="AsyncMapStatus.Dispose" /> apply, with
    ///     the handler in the position of the operation. A second call is safe.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    public void Dispose()
    {
        this.status.Dispose();

        // This type has no finalizer, but it is a base class. CA1816 asks for this call on each
        // IDisposable type that other types can extend. See AsyncMapStatus.Dispose.
        GC.SuppressFinalize(this);
    }
}

/// <summary>
///     The status of a ListenAsync pipeline, with the Execute methods. ListenAsync
///     answers with this type. A caller that wants only
///     <see cref="AsyncListenStatus.IsRunningCell" /> and the disposal holds
///     <see cref="AsyncListenStatus" />. Thus, the count of the type parameters
///     that a caller keeps tells what that caller does with the pipeline, as for
///     <see cref="AsyncMapStatus{TInput,TResult}" />.
/// </summary>
/// <typeparam name="TInput">The type of the input values.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public sealed class AsyncListenStatus<TInput> : AsyncListenStatus
{
    // The result type of the pipeline is UnitInternal, which no caller sees. Execute gives the Task
    // of the pipeline as a Task, thus its end, its fault, and its cancellation do not change.
    private readonly AsyncMapStatus<TInput, UnitInternal> status;

    internal AsyncListenStatus(AsyncMapStatus<TInput, UnitInternal> status)
        : base(status) =>
        this.status = status;

    /// <summary>
    ///     Each value that the pipeline tracks now, Queued or Running. See
    ///     <see cref="AsyncMapStatus{TInput}.ItemsCell" />.
    /// </summary>
    public Cell<AsyncItemsSnapshot<TInput>> ItemsCell => this.status.ItemsCell;

    /// <summary>The same cell as <see cref="ItemsCell" />.</summary>
    public Cell<AsyncItemsSnapshot<TInput>> Items => this.ItemsCell;

    /// <summary>
    ///     Puts one value into this pipeline and answers with the Task of that value
    ///     alone. The Task ends when the handler of the value ends.
    ///     <para>
    ///         This method has one purpose. The operation of a MapAsync pipeline, or
    ///         the handler of a ListenAsync pipeline, calls this pipeline with it. It
    ///         then waits for the end of that one value. Other code sends the value on
    ///         the source stream of the pipeline.
    ///     </para>
    ///     <para>
    ///         The Task obeys the rules of
    ///         <see cref="AsyncMapStatus{TInput,TResult}.Execute(TInput)" />, with the
    ///         handler in the position of the operation. It completes where the
    ///         handler completes. It carries the exception where the handler throws,
    ///         and handleException gets the same exception. The conditions that
    ///         cancel the Task of that method cancel this Task.
    ///     </para>
    /// </summary>
    /// <param name="value">The value to put into the pipeline.</param>
    /// <returns>The Task of this value alone.</returns>
    public Task Execute(TInput value) => this.status.Execute(value);

    /// <summary>
    ///     Puts the value of a cell into this pipeline and answers with the Task of
    ///     that value alone. This method reads the cell in the transaction that puts
    ///     the value in, as
    ///     <see cref="AsyncMapStatus{TInput,TResult}.Execute(Cell{TInput})" /> does.
    ///     The Task obeys the rules of <see cref="Execute(TInput)" />.
    /// </summary>
    /// <param name="value">The cell to read.</param>
    /// <returns>The Task of the value that the cell gives.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value" /> is null.</exception>
    public Task Execute(Cell<TInput> value) => this.status.Execute(value);

    /// <summary>
    ///     This is <see cref="Execute(TInput)" /> with a token that cancels
    ///     this one value. A handler gives its own token here. Thus, a
    ///     cancellation of its item also cancels the work that it waits for.
    /// </summary>
    /// <remarks>
    ///     A cancellation of the token cancels the value as a cancellation stream of
    ///     the pipeline does. It cancels the Task also, and the Task then carries the
    ///     token. Where a cancellation of the token comes before the call, the
    ///     pipeline admits nothing. In an open transaction, the cancellation occurs
    ///     after that transaction. After the end of the value, the token has no effect.
    /// </remarks>
    /// <param name="value">The value to put into the pipeline.</param>
    /// <param name="token">
    ///     Cancels this one value. An item that waits does not start, and the handler of
    ///     an item that runs gets the cancellation through its own token. The
    ///     pipeline never publishes the outcome.
    /// </param>
    /// <returns>The Task of this value alone.</returns>
    public Task Execute(TInput value, CancellationToken token) => this.status.Execute(value: value, token: token);

    /// <summary>
    ///     This is <see cref="Execute(Cell{TInput})" /> with a token that cancels
    ///     this one value. A handler gives its own token here. Thus, a
    ///     cancellation of its item also cancels the work that it waits for.
    /// </summary>
    /// <remarks>
    ///     A cancellation of the token cancels the value as a cancellation stream of
    ///     the pipeline does. It cancels the Task also, and the Task then carries the
    ///     token. Where a cancellation of the token comes before the call, the
    ///     pipeline admits nothing. In an open transaction, the cancellation occurs
    ///     after that transaction. After the end of the value, the token has no effect.
    /// </remarks>
    /// <param name="value">The cell to read.</param>
    /// <param name="token">
    ///     Cancels this one value. An item that waits does not start, and the handler of
    ///     an item that runs gets the cancellation through its own token. The
    ///     pipeline never publishes the outcome.
    /// </param>
    /// <returns>The Task of the value that the cell gives.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value" /> is null.</exception>
    public Task Execute(Cell<TInput> value, CancellationToken token) =>
        this.status.Execute(value: value, token: token);

    // The Execute path for an input that can be missing. This assembly cannot refer to the Maybe
    // type of each language, thus each wrapper adds the public overload and calls this method.
    // `read` runs in the transaction of the send. The Task gives true where `read` gives a value and
    // the handler of that value completes. It gives false where `read` gives no value, and then the
    // pipeline admits nothing. See AsyncMapStatus<TInput, TResult>.ExecuteIfSome.
    internal Task<bool> ExecuteIfSome(Func<MaybeInternal<TInput>> read, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return Task.FromCanceled<bool>(token);
        }

        ExecuteCompletion<UnitInternal, bool> completion =
            ExecuteCompletion<UnitInternal, bool>.Create(toOutput: static _ => true, token: token);

        this.status.ExecuteIfSome(read: read, completion: completion, onNone: () => completion.TrySetOutput(false));

        return completion.Task;
    }

    // SodaFlow.Async and SodaFlow.FSharp.Async 6.1.0 and 6.1.1 call this overload, and they accept a 6.x core.
    // Keep it until 7.0.0. See "Why a wrapper and its core move together" in CONTRIBUTING.md.
    [Obsolete(
        "Give the token. SodaFlow.Async and SodaFlow.FSharp.Async 6.1 call this overload. "
        + "The next major version removes it.")]
    internal Task<bool> ExecuteIfSome(Func<MaybeInternal<TInput>> read) =>
        this.ExecuteIfSome(read: read, token: CancellationToken.None);
}
