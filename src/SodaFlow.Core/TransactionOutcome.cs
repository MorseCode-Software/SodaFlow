using System.Threading;

namespace SodaFlow;

/// <summary>
///     The outcome of one transaction, for code that runs after the transaction on a
///     different thread.
/// </summary>
/// <remarks>
///     <para>
///         The outcome has three states. It is unknown until the transaction ran
///         each last action or started its failure path. A transaction sets
///         <see cref="Committed" /> after its last actions ran, before it runs an
///         after-last action. It sets <see cref="Failed" /> at the start of its
///         failure path, before it runs a release or a discard action. A throw from
///         a last action or an after-last action does not fail the transaction.
///         The after-last actions and the posted actions run, and then the caller
///         gets the throw. However, a last action that threw can leave its cell
///         without the value that the transaction computed. Thus, the outcome is
///         then <see cref="Failed" />, also where the transaction committed. A throw
///         from an after-last action keeps <see cref="Committed" />, because an
///         after-last action commits no value. After the after-last actions, a
///         check fails the transaction where a last action or an after-last action
///         queued work. That failure replaces <see cref="Committed" /> with
///         <see cref="Failed" />.
///     </para>
///     <para>
///         Code that carries a value from the transaction uses that value only when
///         the outcome is <see cref="Committed" />. In each other state it reads the
///         cell, and that read is correct in each condition. A read while the
///         outcome is unknown opens a transaction, thus it waits until the
///         transaction that made the value ends. A transaction that failed during
///         propagation ran no last action, thus each cell holds its old value. A
///         transaction that failed after the last actions ran does not change them.
///         Thus, each cell holds its new value, and the read gives the carried value.
///         Where a last action threw, the read gives the value that its cell holds.
///     </para>
///     <para>
///         An after-last action can queue a last action, and that last action
///         commits after the outcome became <see cref="Committed" />. A throw from it
///         changes the outcome to <see cref="Failed" />. A reader that read
///         <see cref="Committed" /> before the throw uses the carried value. Today,
///         only the scheduler of a binding queues such a last action.
///     </para>
///     <para>
///         The unknown state is important where a scheduler gives an action to the
///         binding thread before the transaction ends. The schedulers in
///         SodaFlow.Core.Bindable.ObjectModel send after the outcome is known,
///         through <see cref="TransactionInternal.AfterLast(System.Action, System.Action)" />. A scheduler that a
///         consumer writes can run the action immediately on a different thread,
///         and the read keeps the value correct there also.
///     </para>
/// </remarks>
internal sealed class TransactionOutcome
{
    private const int UnknownState = 0;
    private const int CommittedState = 1;
    private const int FailedState = 2;

    private int state;

    /// <summary>Whether the transaction set its outcome.</summary>
    internal bool Known => Volatile.Read(ref this.state) != UnknownState;

    /// <summary>
    ///     Whether the transaction ran each last action, no last action threw, and the
    ///     transaction did not fail. A value carried from the transaction is then the
    ///     value of its cell.
    /// </summary>
    internal bool Committed => Volatile.Read(ref this.state) == CommittedState;

    /// <summary>
    ///     Whether the transaction failed or a last action threw. A value carried
    ///     from the transaction can then be stale.
    /// </summary>
    internal bool Failed => Volatile.Read(ref this.state) == FailedState;

    /// <summary>
    ///     Sets the outcome after the last actions ran. The outcome is
    ///     <see cref="Failed" /> where a last action threw, and else
    ///     <see cref="Committed" />.
    /// </summary>
    internal void MarkLastActionsRan(bool lastActionThrew) =>
        Volatile.Write(location: ref this.state, value: lastActionThrew ? FailedState : CommittedState);

    internal void MarkFailed() => Volatile.Write(location: ref this.state, value: FailedState);
}
