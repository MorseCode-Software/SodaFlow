using System;
using System.Collections.Generic;

namespace SodaFlow.Bindable.ObjectModel;

/// <summary>
///     The constructions of each bindable, for the factories of the two language
///     surfaces. Each implementation is a nested type that is not public. Thus, a
///     caller sees a bindable only through its interfaces. The language packages
///     get to this class through InternalsVisibleTo.
/// </summary>
internal static partial class BindableCoreExtensionMethods
{
    /// <summary>Shows a cell as a bindable property that a caller cannot write.</summary>
    internal static IOneWayBindableValue<T> ToOneWayImpl<T>(
        this Cell<T> cell,
        IBindingScheduler scheduler,
        IEqualityComparer<T>? comparer = null) =>
        new OneWayBindableValue<T>(cell: cell, scheduler: scheduler, comparer: comparer);

    /// <summary>
    ///     Shows a cell sink as a two-way bindable property. This is the simplest
    ///     condition. The view is the only writer, and the sink holds the value that
    ///     is the authority.
    /// </summary>
    internal static ITwoWayBindableValue<T> ToTwoWayImpl<T>(
        this CellSink<T> sink,
        IBindingScheduler scheduler,
        IEqualityComparer<T>? comparer = null,
        Action<BindableWriteFailure>? handleWriteFailure = null) =>
        new TwoWayBindableValue<T>(
            cell: sink,
            write: sink.SendImpl,
            scheduler: scheduler,
            comparer: comparer,
            handleWriteFailure: handleWriteFailure);

    /// <summary>
    ///     Shows a cell as a two-way bindable property, and sends the writes of the
    ///     view into <paramref name="editsStreamSink" />.
    /// </summary>
    internal static ITwoWayBindableValue<T> ToTwoWayImpl<T>(
        this Cell<T> cell,
        StreamSink<T> editsStreamSink,
        IBindingScheduler scheduler,
        IEqualityComparer<T>? comparer = null,
        Action<BindableWriteFailure>? handleWriteFailure = null)
    {
        ThrowHelper.ThrowIfNull(argument: editsStreamSink, paramName: nameof(editsStreamSink));

        return new TwoWayBindableValue<T>(
            cell: cell,
            write: editsStreamSink.SendImpl,
            scheduler: scheduler,
            comparer: comparer,
            handleWriteFailure: handleWriteFailure);
    }

    /// <summary>
    ///     Shows a sink that exists as a command that carries its
    ///     <c>CommandParameter</c>.
    /// </summary>
    internal static IBindableAction<T> ToBindableActionImpl<T>(
        this StreamSink<T> firingsStreamSink,
        IBindingScheduler scheduler,
        Cell<bool>? isEnabledCell = null)
        where T : notnull =>
        new BindableAction<T>(
            firingsStreamSink: firingsStreamSink,
            isEnabledCell: isEnabledCell,
            scheduler: scheduler);

    /// <summary>
    ///     Listens to the updates of a cell only. It does not give the initial value,
    ///     because a caller samples that value in the same transaction.
    /// </summary>
    /// <remarks>
    ///     This subscription is weak, and that is deliberate. The node holds the
    ///     handler with a weak reference. Thus, the listener that this method gives
    ///     you is the only object that keeps the subscription alive. A caller MUST
    ///     keep it in a field and MUST NOT let it become a local variable that looks
    ///     unused. In exchange, the garbage collector removes a bindable that becomes
    ///     unreachable with no call to Dispose, and removes its subscription with it.
    ///     Without this, the sink keeps the bindable alive for the full life of the
    ///     sink. A second reference to the cell is not necessary, because the listener
    ///     references the stream that it listens to, and that stream keeps the objects
    ///     above it alive.
    /// </remarks>
    private static IListener ListenToUpdates<T>(Cell<T> cell, Action<T> handler) =>
        cell.UpdatesImpl.ListenImpl(handler);

    /// <summary>
    ///     Takes a sample of a cell at the close of the transaction and listens to its
    ///     updates, in one transaction. Thus, no update enters the interval between
    ///     the two.
    /// </summary>
    /// <remarks>
    ///     The code that publishes the bindable must do this after that transaction
    ///     closes. Then the first read on the binding thread gets the value
    ///     immediately, and no post is necessary. See <see cref="InitialSample{T}" />
    ///     for the cause of the wait for the close, and for the result of a read
    ///     before the close.
    /// </remarks>
    private static (InitialSample<T> InitialValue, IListener Listener) SampleAtCloseAndListenToUpdates<T>(
        Cell<T> cell,
        Action<T> handler) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                (InitialSample<T>.Take(transaction: transaction, cell: state.Cell),
                    ListenToUpdates(cell: state.Cell, handler: state.Handler)),
            state: (Cell: cell, Handler: handler));

    /// <summary>
    ///     The value of a cell for a bindable that its constructor builds. A read while
    ///     the link of the first handler is in the queue gives this value until the
    ///     bindable gives one of its own, thus that read never waits for a transaction.
    /// </summary>
    /// <remarks>
    ///     With no transaction open, this samples the cell now, and that sample waits
    ///     for a transaction that is open on a different thread. In a transaction, it
    ///     takes an <see cref="InitialSample{T}" /> that gets its value when that
    ///     transaction closes. Thus, a bindable over a cell loop that the same
    ///     transaction loops later gets the looped value. See
    ///     <see cref="InitialSample{T}" /> for a read before that close.
    /// </remarks>
    /// <param name="cell">The cell of the bindable.</param>
    /// <param name="value">The sample, when no transaction is open.</param>
    /// <returns>The sample at the close of the open transaction, or null when none is open.</returns>
    private static InitialSample<T>? SampleAtTheBuild<T>(Cell<T> cell, out T value)
    {
        if (TransactionInternal.HasCurrentTransaction())
        {
            // ReSharper disable once NullableWarningSuppressionIsUsed - The caller reads the sample that this gives, and not this value.
            value = default!;

            return TransactionInternal.Apply(
                code: static (transaction, _, state) => InitialSample<T>.Take(transaction: transaction, cell: state),
                state: cell);
        }

        value = cell.SampleImpl();

        return null;
    }

    /// <summary>
    ///     Sends a value into the graph after the current
    ///     <see cref="TransactionInternal" /> ends. Thus, the send cannot run in a
    ///     callback.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         When no transaction is open, this method opens one and runs
    ///         immediately, thus the behavior does not change. That is the usual
    ///         condition, a binding setter that an idle dispatcher calls. A throw
    ///         from the send then goes to the caller.
    ///     </para>
    ///     <para>
    ///         When a transaction is open, the send runs in a new transaction. This
    ///         method opens that transaction on the same thread, after the open
    ///         transaction releases the lock. This occurs also when the open
    ///         transaction fails. The write or the click has no connection to that
    ///         failure. A throw from the send then comes out of the code that
    ///         opened the transaction. When that transaction also failed, the two
    ///         exceptions come out together. A transaction is open only when a nested
    ///         message loop delivered the write from a callback. Do not call
    ///         <c>Send</c> on a sink directly from a binding setter.
    ///     </para>
    ///     <para>
    ///         Before, the send went into the post queue of the open transaction. A
    ///         transaction that fails discards that queue, thus the write or the
    ///         click did not reach the graph.
    ///     </para>
    ///     <para>
    ///         Each send runs as its own transaction. Thus, two writes cannot occur in
    ///         one transaction. For that cause a <c>StreamSink&lt;T&gt;</c> is
    ///         sufficient as a write target, and a variant that combines writes is
    ///         not necessary.
    ///     </para>
    /// </remarks>
    private static void PostWrite<TState>(Action<TState> write, TState state)
    {
        if (TransactionInternal.HasCurrentTransaction())
        {
            PostWriteAfterRelease(write: write, state: state);

            return;
        }

        WriteInNewTransaction(write: write, state: state);
    }

    // This is a different method from PostWrite, because a lambda that captures a parameter makes
    // its closure at the start of the method. Here, only the path with an open transaction makes
    // the closure. In PostWrite, the usual path with no open transaction also makes it.
    private static void PostWriteAfterRelease<TState>(Action<TState> write, TState state) =>
        TransactionInternal.AfterReleaseImpl(() => WriteInNewTransaction(write: write, state: state));

    // Each caller calls this only when no transaction is open. A write that runs in an open
    // transaction is the error that PostWrite prevents. Thus, ApplyInNewTransaction throws there,
    // and the write does not run in it.
    private static void WriteInNewTransaction<TState>(Action<TState> write, TState state) =>
        TransactionInternal.ApplyInNewTransaction(
            code: static (_, s) =>
            {
                s.Write(s.State);

                return UnitInternal.Value;
            },
            state: (Write: write, State: state));

    /// <summary>
    ///     Throws when the caller is not on the binding thread.
    /// </summary>
    /// <remarks>
    ///     The cached value below the <c>Value</c> property of each bindable is a
    ///     usual field.
    ///     It is safe because one thread touches the property. Before this method, no
    ///     code made that true. An incorrect thread gave a stale read, or an
    ///     incomplete read for a large struct. Both are silent, and you cannot make
    ///     either one occur on demand. This method makes an exception at the call site
    ///     that caused it.
    ///     It throws only when the scheduler is sure. See
    ///     <see cref="IBindingScheduler.CheckAccess()" />. Thus, it reports nothing
    ///     that it cannot show.
    /// </remarks>
    private static void VerifyAccess(this IBindingScheduler scheduler, string member)
    {
        if (scheduler.CheckAccess())
        {
            return;
        }

        throw new InvalidOperationException(
            $"{member} was accessed from a thread other than the binding thread. A bindable's "
            + "Value exists for the binding engine, and is read and written on the binding thread "
            + "only; the value behind it is not synchronized for anything else. To read or change "
            + "this from elsewhere, go through the FRP graph - sample the cell, or send to the "
            + "sink - rather than through this property.");
    }
}
