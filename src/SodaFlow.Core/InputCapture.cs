namespace SodaFlow;

/// <summary>
///     One input of an operation that puts the firings of more than one input
///     together. It holds the slot for the captured value, and it is the action
///     that fills the slot and then calls the shared gate.
/// </summary>
/// <remarks>
///     Before, each input had a lambda that wrote its slot, and Capture wrapped
///     that lambda in a second one that called the gate. That was two closures
///     and two delegates for each input, and the slot sat in the closure of the
///     operation. This object holds the slot and the gate, and it is the action
///     and the listener of its link. Thus, each input costs one object. The step
///     that puts the inputs together reads the slot through one of the Take
///     methods.
/// </remarks>
/// <typeparam name="T">The type of the captured value.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
internal sealed class InputCapture<T> : StreamAction<T>, IDemandOwner, INamedOperator
{
    // The name of the operator in a cycle. See CycleDescription.
    string INamedOperator.OperatorName => "Lift";

    System.Delegate? INamedOperator.Function => null;

    private OnceGate? gate;
    private CaptureSlot<T> slot;

    /// <summary>
    ///     Gives this action, with <paramref name="gate" /> as the gate it calls. An
    ///     operation makes its gate after its inputs, thus the gate arrives here and
    ///     not in the constructor.
    /// </summary>
    internal InputCapture<T> Arm(OnceGate gate)
    {
        this.gate = gate;

        return this;
    }

    /// <summary>
    ///     Gives the value that <paramref name="transaction" /> captured, or the current
    ///     value of <paramref name="inputBehavior" />, and clears the slot. See
    ///     <see cref="Behavior{T}.Take{TInput}" />.
    /// </summary>
    internal T Take(Behavior<T> inputBehavior, TransactionInternal transaction) =>
        Behavior<T>.Take(pending: ref this.slot, inputBehavior: inputBehavior, transaction: transaction);

    /// <summary>
    ///     Gives the value that <paramref name="transaction" /> captured, when the input
    ///     fired in it, and clears the slot. See <see cref="CaptureSlot{T}.Take" />.
    /// </summary>
    internal MaybeInternal<T> Take(TransactionInternal transaction) => this.slot.Take(transaction);

    /// <summary>Clears the slot without a read of the input.</summary>
    internal void Clear() => this.slot.Clear();

    // The node of a lift finds the lift through its first capture.
    void IDemandOwner.Relinking(TransactionInternal transaction) => (this.gate as IDemandOwner)?.Relinking(transaction);

    void IDemandOwner.Unlinked(TransactionInternal transaction) => (this.gate as IDemandOwner)?.Unlinked(transaction);

    public override void Fire(TransactionInternal transaction, T value)
    {
        this.slot.Set(transaction: transaction, value: value);

        // ReSharper disable once NullableWarningSuppressionIsUsed - Arm set the gate before the input could fire,
        // because Capture arms this object and then links it.
        this.gate!.Arrived(transaction);
    }
}
