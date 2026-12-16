using System;

namespace SodaFlow;

/// <summary>
///     The derivation of a lift. It is the gate through which each input sends,
///     and it gives each value to the lifted behavior. A subclass for each arity
///     holds the inputs and the function, and gives the step that puts the inputs
///     together and the initial value.
/// </summary>
/// <remarks>
///     The gate makes one firing for a transaction that updates more than one
///     input. Each input captures its new value as that value moves through the
///     graph. The step that puts the inputs together reads the captures, which is
///     why it gets the transaction. Before, a static method took the step, the
///     initial value, and a factory of the listeners as three delegates, and the
///     factory made an array. Then this object took the step as a closure, and the
///     hold took the initial value as a second closure. Now the subclass gives the
///     two as methods. Thus, a lift has no closure and no delegate of its own. The
///     lift also had an output stream and a hold of it. The lifted behavior now
///     makes its stream only when a caller asks for the updates. See
///     <see cref="IDerivation{T}" />.
/// </remarks>
/// <typeparam name="TResult">The type of the lifted value.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
internal abstract class LiftOutput<TResult> : OnceGate, IDerivation<TResult>, IDemandOwner
{
    private DerivedCore<TResult> core;

    // The capture of the first input. It holds this gate, thus a stream of the updates that holds it
    // keeps the lift alive. See DerivedCore.CreateUpdates.
    private IListenerInternal? firstCaptureListener;

    private protected LiftOutput(IKeepListenersAlive keepListenersAlive) =>
        this.core = new DerivedCore<TResult>(keepListenersAlive: keepListenersAlive, node: new DemandStreamNode<TResult>());

    internal override Node Node => this.core.Node;

    /// <inheritdoc />
    public IKeepListenersAlive KeepListenersAlive => this.core.KeepListenersAlive;

    /// <summary>
    ///     Links one input into the node of the lift through the gate. The gate
    ///     holds the capture.
    /// </summary>
    private protected void Capture<TInput>(
        Behavior<TInput> inputBehavior,
        TransactionInternal transaction,
        InputCapture<TInput> capture) =>
        this.Attach(
            StreamInternal.Capture(
                inputStream: inputBehavior.Updates(),
                gate: this,
                transaction: transaction,
                capture: capture));

    /// <summary>
    ///     Keeps the link of one input. The lift of a list links its inputs through
    ///     an action of its own, and not through a capture.
    /// </summary>
    private protected void Attach(IListenerInternal listener)
    {
        this.firstCaptureListener ??= listener;

        // The registry stops the links when no behavior and no stream holds this lift. The weak view
        // of a capture is its target, thus the registry needs no handle.
        this.core.Node.Attach(stream: this, listener: listener.GetListenerWithWeakReference());
    }

    /// <summary>Makes the lifted behavior.</summary>
    internal Behavior<TResult> Hold(TransactionInternal transaction) => new(transaction: transaction, derivation: this);

    /// <summary>Makes the lifted cell, as <see cref="Hold" /> makes the behavior.</summary>
    internal Cell<TResult> HoldCell(TransactionInternal transaction) => new(transaction: transaction, derivation: this);

    /// <inheritdoc />
    public void Bind(Behavior<TResult> behavior) => this.core.Bind(behavior);

    /// <inheritdoc />
    TResult IDerivation<TResult>.Initial() => this.Initial();

    /// <inheritdoc />
    // A lift of no inputs has no link to keep.
    public Stream<TResult> CreateUpdates(TransactionInternal transaction) =>
        this.core.CreateUpdates(
            transaction: transaction,
            retainedListener: this.firstCaptureListener ?? ListenerInternal.EmptyInternal);

    /// <inheritdoc />
    public bool IsUnlinked => this.core.IsUnlinked;

    /// <inheritdoc />
    long IDerivation<TResult>.SourceVersion => this.KnownSourceVersion;

    /// <inheritdoc />
    bool IDerivation<TResult>.SourcesHavePending => this.SourcesHavePending;

    private protected abstract long SourceVersion { get; }

    private protected abstract int InputCount { get; }

    /// <inheritdoc />
    int IDerivation<TResult>.InputCount => this.InputCount;

    /// <inheritdoc />
    bool IDerivation<TResult>.SourceVersionIsKept => this.core.TryGetSourceVersion(out _);

    /// <inheritdoc />
    bool IDerivation<TResult>.HasKeptValue => this.core.TryGetSourceVersion(out long version) && this.core.HasCached(version);

    // The largest version of the inputs, from the value that the core keeps while no version changes.
    private long KnownSourceVersion =>
        this.core.TryGetSourceVersion(out long version) ? version : this.core.KeepSourceVersion(this.SourceVersion);

    private protected abstract bool SourcesHavePending { get; }

    /// <inheritdoc />
    public TResult Pull(bool pending)
    {
        if (pending && this.SourcesHavePending)
        {
            return this.PendingValue();
        }

        long version = this.KnownSourceVersion;

        if (this.core.Cached(version).TryGetValue(out TResult cached))
        {
            return cached;
        }

        TResult value = this.Initial();
        this.core.SetCached(version: version, value: value);

        return value;
    }

    /// <inheritdoc />
    IDerivedInput IDerivation<TResult>.InputAt(int index) => this.InputAt(index);

    /// <inheritdoc />
    int IDerivation<TResult>.PendingInputCount(bool values) => this.InputCount;

    /// <inheritdoc />
    IDerivedInput IDerivation<TResult>.PendingInputAt(int index) => this.InputAt(index);

    void IDemandOwner.Relinking(TransactionInternal transaction) => this.core.Relinking();

    void IDemandOwner.Unlinked(TransactionInternal transaction) => this.core.Unlinked(transaction);

    private protected abstract TResult Recombine(TransactionInternal transaction);

    private protected abstract IDerivedInput InputAt(int index);

    private protected abstract TResult Initial();

    // The function over the value of each input at the end of this transaction.
    private protected abstract TResult PendingValue();

    private protected override void Run(TransactionInternal transaction) =>
        this.core.Arrive(transaction: transaction, value: this.Recombine(transaction));
}

/// <inheritdoc />
internal sealed class LiftOutput<T1, T2, TResult>(
    in Behavior<T1> firstBehavior,
    in Behavior<T2> secondBehavior,
    in Func<T1, T2, TResult> f)
    : LiftOutput<TResult>(
        KeepListenersAliveInternal.Combine(
            first: firstBehavior.KeepListenersAlive,
            second: secondBehavior.KeepListenersAlive))
{
    private readonly Behavior<T1> firstBehavior = firstBehavior;
    private readonly Behavior<T2> secondBehavior = secondBehavior;
    private readonly Func<T1, T2, TResult> f = f;
    private readonly InputCapture<T1> p1 = new();
    private readonly InputCapture<T2> p2 = new();

    internal static LiftOutput<TResult> Create(
        TransactionInternal transaction,
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Func<T1, T2, TResult> f)
    {
        LiftOutput<T1, T2, TResult> lift = new(firstBehavior: firstBehavior, secondBehavior: secondBehavior, f: f);

        lift.Capture(inputBehavior: firstBehavior, transaction: transaction, capture: lift.p1);
        lift.Capture(inputBehavior: secondBehavior, transaction: transaction, capture: lift.p2);

        return lift;
    }

    private protected override TResult Recombine(TransactionInternal transaction) =>
        this.f(
            arg1: this.p1.Take(inputBehavior: this.firstBehavior, transaction: transaction),
            arg2: this.p2.Take(inputBehavior: this.secondBehavior, transaction: transaction));

    private protected override TResult Initial() =>
        this.f(
            arg1: this.firstBehavior.SampleNoTransaction(),
            arg2: this.secondBehavior.SampleNoTransaction());

    private protected override int InputCount => 2;

    private protected override IDerivedInput InputAt(int index) =>
        index switch
        {
            0 => this.firstBehavior,
            _ => this.secondBehavior
        };

    private protected override long SourceVersion =>
        Math.Max(val1: this.firstBehavior.Version, val2: this.secondBehavior.Version);

    private protected override bool SourcesHavePending =>
        this.firstBehavior.HasPendingUpdate || this.secondBehavior.HasPendingUpdate;

    private protected override TResult PendingValue() =>
        this.f(
            arg1: this.firstBehavior.PendingOrCurrent(),
            arg2: this.secondBehavior.PendingOrCurrent());
}

/// <inheritdoc />
internal sealed class LiftOutput<T1, T2, T3, TResult>(
    in Behavior<T1> firstBehavior,
    in Behavior<T2> secondBehavior,
    in Behavior<T3> thirdBehavior,
    in Func<T1, T2, T3, TResult> f)
    : LiftOutput<TResult>(
        KeepListenersAliveInternal.Combine(
            firstBehavior.KeepListenersAlive,
            secondBehavior.KeepListenersAlive,
            thirdBehavior.KeepListenersAlive))
{
    private readonly Behavior<T1> firstBehavior = firstBehavior;
    private readonly Behavior<T2> secondBehavior = secondBehavior;
    private readonly Behavior<T3> thirdBehavior = thirdBehavior;
    private readonly Func<T1, T2, T3, TResult> f = f;
    private readonly InputCapture<T1> p1 = new();
    private readonly InputCapture<T2> p2 = new();
    private readonly InputCapture<T3> p3 = new();

    internal static LiftOutput<TResult> Create(
        TransactionInternal transaction,
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Func<T1, T2, T3, TResult> f)
    {
        LiftOutput<T1, T2, T3, TResult> lift =
            new(firstBehavior: firstBehavior, secondBehavior: secondBehavior, thirdBehavior: thirdBehavior, f: f);

        lift.Capture(inputBehavior: firstBehavior, transaction: transaction, capture: lift.p1);
        lift.Capture(inputBehavior: secondBehavior, transaction: transaction, capture: lift.p2);
        lift.Capture(inputBehavior: thirdBehavior, transaction: transaction, capture: lift.p3);

        return lift;
    }

    private protected override TResult Recombine(TransactionInternal transaction) =>
        this.f(
            arg1: this.p1.Take(inputBehavior: this.firstBehavior, transaction: transaction),
            arg2: this.p2.Take(inputBehavior: this.secondBehavior, transaction: transaction),
            arg3: this.p3.Take(inputBehavior: this.thirdBehavior, transaction: transaction));

    private protected override TResult Initial() =>
        this.f(
            arg1: this.firstBehavior.SampleNoTransaction(),
            arg2: this.secondBehavior.SampleNoTransaction(),
            arg3: this.thirdBehavior.SampleNoTransaction());

    private protected override int InputCount => 3;

    private protected override IDerivedInput InputAt(int index) =>
        index switch
        {
            0 => this.firstBehavior,
            1 => this.secondBehavior,
            _ => this.thirdBehavior
        };

    private protected override long SourceVersion =>
        Math.Max(
            val1: Math.Max(val1: this.firstBehavior.Version, val2: this.secondBehavior.Version),
            val2: this.thirdBehavior.Version);

    private protected override bool SourcesHavePending =>
        this.firstBehavior.HasPendingUpdate
        || this.secondBehavior.HasPendingUpdate
        || this.thirdBehavior.HasPendingUpdate;

    private protected override TResult PendingValue() =>
        this.f(
            arg1: this.firstBehavior.PendingOrCurrent(),
            arg2: this.secondBehavior.PendingOrCurrent(),
            arg3: this.thirdBehavior.PendingOrCurrent());
}

/// <inheritdoc />
internal sealed class LiftOutput<T1, T2, T3, T4, TResult>(
    in Behavior<T1> firstBehavior,
    in Behavior<T2> secondBehavior,
    in Behavior<T3> thirdBehavior,
    in Behavior<T4> fourthBehavior,
    in Func<T1, T2, T3, T4, TResult> f)
    : LiftOutput<TResult>(
        KeepListenersAliveInternal.Combine(
            firstBehavior.KeepListenersAlive,
            secondBehavior.KeepListenersAlive,
            thirdBehavior.KeepListenersAlive,
            fourthBehavior.KeepListenersAlive))
{
    private readonly Behavior<T1> firstBehavior = firstBehavior;
    private readonly Behavior<T2> secondBehavior = secondBehavior;
    private readonly Behavior<T3> thirdBehavior = thirdBehavior;
    private readonly Behavior<T4> fourthBehavior = fourthBehavior;
    private readonly Func<T1, T2, T3, T4, TResult> f = f;
    private readonly InputCapture<T1> p1 = new();
    private readonly InputCapture<T2> p2 = new();
    private readonly InputCapture<T3> p3 = new();
    private readonly InputCapture<T4> p4 = new();

    internal static LiftOutput<TResult> Create(
        TransactionInternal transaction,
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Func<T1, T2, T3, T4, TResult> f)
    {
        LiftOutput<T1, T2, T3, T4, TResult> lift =
            new(
                firstBehavior: firstBehavior,
                secondBehavior: secondBehavior,
                thirdBehavior: thirdBehavior,
                fourthBehavior: fourthBehavior,
                f: f);

        lift.Capture(inputBehavior: firstBehavior, transaction: transaction, capture: lift.p1);
        lift.Capture(inputBehavior: secondBehavior, transaction: transaction, capture: lift.p2);
        lift.Capture(inputBehavior: thirdBehavior, transaction: transaction, capture: lift.p3);
        lift.Capture(inputBehavior: fourthBehavior, transaction: transaction, capture: lift.p4);

        return lift;
    }

    private protected override TResult Recombine(TransactionInternal transaction) =>
        this.f(
            arg1: this.p1.Take(inputBehavior: this.firstBehavior, transaction: transaction),
            arg2: this.p2.Take(inputBehavior: this.secondBehavior, transaction: transaction),
            arg3: this.p3.Take(inputBehavior: this.thirdBehavior, transaction: transaction),
            arg4: this.p4.Take(inputBehavior: this.fourthBehavior, transaction: transaction));

    private protected override TResult Initial() =>
        this.f(
            arg1: this.firstBehavior.SampleNoTransaction(),
            arg2: this.secondBehavior.SampleNoTransaction(),
            arg3: this.thirdBehavior.SampleNoTransaction(),
            arg4: this.fourthBehavior.SampleNoTransaction());

    private protected override int InputCount => 4;

    private protected override IDerivedInput InputAt(int index) =>
        index switch
        {
            0 => this.firstBehavior,
            1 => this.secondBehavior,
            2 => this.thirdBehavior,
            _ => this.fourthBehavior
        };

    private protected override long SourceVersion =>
        Math.Max(val1: Math.Max(val1: Math.Max(val1: this.firstBehavior.Version, val2: this.secondBehavior.Version), val2: this.thirdBehavior.Version), val2: this.fourthBehavior.Version);

    private protected override bool SourcesHavePending =>
        this.firstBehavior.HasPendingUpdate
        || this.secondBehavior.HasPendingUpdate
        || this.thirdBehavior.HasPendingUpdate
        || this.fourthBehavior.HasPendingUpdate;

    private protected override TResult PendingValue() =>
        this.f(
            arg1: this.firstBehavior.PendingOrCurrent(),
            arg2: this.secondBehavior.PendingOrCurrent(),
            arg3: this.thirdBehavior.PendingOrCurrent(),
            arg4: this.fourthBehavior.PendingOrCurrent());
}

/// <inheritdoc />
internal sealed class LiftOutput<T1, T2, T3, T4, T5, TResult>(
    in Behavior<T1> firstBehavior,
    in Behavior<T2> secondBehavior,
    in Behavior<T3> thirdBehavior,
    in Behavior<T4> fourthBehavior,
    in Behavior<T5> fifthBehavior,
    in Func<T1, T2, T3, T4, T5, TResult> f)
    : LiftOutput<TResult>(
        KeepListenersAliveInternal.Combine(
            firstBehavior.KeepListenersAlive,
            secondBehavior.KeepListenersAlive,
            thirdBehavior.KeepListenersAlive,
            fourthBehavior.KeepListenersAlive,
            fifthBehavior.KeepListenersAlive))
{
    private readonly Behavior<T1> firstBehavior = firstBehavior;
    private readonly Behavior<T2> secondBehavior = secondBehavior;
    private readonly Behavior<T3> thirdBehavior = thirdBehavior;
    private readonly Behavior<T4> fourthBehavior = fourthBehavior;
    private readonly Behavior<T5> fifthBehavior = fifthBehavior;
    private readonly Func<T1, T2, T3, T4, T5, TResult> f = f;
    private readonly InputCapture<T1> p1 = new();
    private readonly InputCapture<T2> p2 = new();
    private readonly InputCapture<T3> p3 = new();
    private readonly InputCapture<T4> p4 = new();
    private readonly InputCapture<T5> p5 = new();

    internal static LiftOutput<TResult> Create(
        TransactionInternal transaction,
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Func<T1, T2, T3, T4, T5, TResult> f)
    {
        LiftOutput<T1, T2, T3, T4, T5, TResult> lift =
            new(
                firstBehavior: firstBehavior,
                secondBehavior: secondBehavior,
                thirdBehavior: thirdBehavior,
                fourthBehavior: fourthBehavior,
                fifthBehavior: fifthBehavior,
                f: f);

        lift.Capture(inputBehavior: firstBehavior, transaction: transaction, capture: lift.p1);
        lift.Capture(inputBehavior: secondBehavior, transaction: transaction, capture: lift.p2);
        lift.Capture(inputBehavior: thirdBehavior, transaction: transaction, capture: lift.p3);
        lift.Capture(inputBehavior: fourthBehavior, transaction: transaction, capture: lift.p4);
        lift.Capture(inputBehavior: fifthBehavior, transaction: transaction, capture: lift.p5);

        return lift;
    }

    private protected override TResult Recombine(TransactionInternal transaction) =>
        this.f(
            arg1: this.p1.Take(inputBehavior: this.firstBehavior, transaction: transaction),
            arg2: this.p2.Take(inputBehavior: this.secondBehavior, transaction: transaction),
            arg3: this.p3.Take(inputBehavior: this.thirdBehavior, transaction: transaction),
            arg4: this.p4.Take(inputBehavior: this.fourthBehavior, transaction: transaction),
            arg5: this.p5.Take(inputBehavior: this.fifthBehavior, transaction: transaction));

    private protected override TResult Initial() =>
        this.f(
            arg1: this.firstBehavior.SampleNoTransaction(),
            arg2: this.secondBehavior.SampleNoTransaction(),
            arg3: this.thirdBehavior.SampleNoTransaction(),
            arg4: this.fourthBehavior.SampleNoTransaction(),
            arg5: this.fifthBehavior.SampleNoTransaction());

    private protected override int InputCount => 5;

    private protected override IDerivedInput InputAt(int index) =>
        index switch
        {
            0 => this.firstBehavior,
            1 => this.secondBehavior,
            2 => this.thirdBehavior,
            3 => this.fourthBehavior,
            _ => this.fifthBehavior
        };

    private protected override long SourceVersion =>
        Math.Max(val1: Math.Max(val1: Math.Max(val1: Math.Max(val1: this.firstBehavior.Version, val2: this.secondBehavior.Version), val2: this.thirdBehavior.Version), val2: this.fourthBehavior.Version), val2: this.fifthBehavior.Version);

    private protected override bool SourcesHavePending =>
        this.firstBehavior.HasPendingUpdate || this.secondBehavior.HasPendingUpdate || this.thirdBehavior.HasPendingUpdate || this.fourthBehavior.HasPendingUpdate || this.fifthBehavior.HasPendingUpdate;

    private protected override TResult PendingValue() =>
        this.f(
            arg1: this.firstBehavior.PendingOrCurrent(),
            arg2: this.secondBehavior.PendingOrCurrent(),
            arg3: this.thirdBehavior.PendingOrCurrent(),
            arg4: this.fourthBehavior.PendingOrCurrent(),
            arg5: this.fifthBehavior.PendingOrCurrent());
}

/// <inheritdoc />
internal sealed class LiftOutput<T1, T2, T3, T4, T5, T6, TResult>(
    in Behavior<T1> firstBehavior,
    in Behavior<T2> secondBehavior,
    in Behavior<T3> thirdBehavior,
    in Behavior<T4> fourthBehavior,
    in Behavior<T5> fifthBehavior,
    in Behavior<T6> sixthBehavior,
    in Func<T1, T2, T3, T4, T5, T6, TResult> f)
    : LiftOutput<TResult>(
        KeepListenersAliveInternal.Combine(
            firstBehavior.KeepListenersAlive,
            secondBehavior.KeepListenersAlive,
            thirdBehavior.KeepListenersAlive,
            fourthBehavior.KeepListenersAlive,
            fifthBehavior.KeepListenersAlive,
            sixthBehavior.KeepListenersAlive))
{
    private readonly Behavior<T1> firstBehavior = firstBehavior;
    private readonly Behavior<T2> secondBehavior = secondBehavior;
    private readonly Behavior<T3> thirdBehavior = thirdBehavior;
    private readonly Behavior<T4> fourthBehavior = fourthBehavior;
    private readonly Behavior<T5> fifthBehavior = fifthBehavior;
    private readonly Behavior<T6> sixthBehavior = sixthBehavior;
    private readonly Func<T1, T2, T3, T4, T5, T6, TResult> f = f;
    private readonly InputCapture<T1> p1 = new();
    private readonly InputCapture<T2> p2 = new();
    private readonly InputCapture<T3> p3 = new();
    private readonly InputCapture<T4> p4 = new();
    private readonly InputCapture<T5> p5 = new();
    private readonly InputCapture<T6> p6 = new();

    internal static LiftOutput<TResult> Create(
        TransactionInternal transaction,
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Func<T1, T2, T3, T4, T5, T6, TResult> f)
    {
        LiftOutput<T1, T2, T3, T4, T5, T6, TResult> lift =
            new(
                firstBehavior: firstBehavior,
                secondBehavior: secondBehavior,
                thirdBehavior: thirdBehavior,
                fourthBehavior: fourthBehavior,
                fifthBehavior: fifthBehavior,
                sixthBehavior: sixthBehavior,
                f: f);

        lift.Capture(inputBehavior: firstBehavior, transaction: transaction, capture: lift.p1);
        lift.Capture(inputBehavior: secondBehavior, transaction: transaction, capture: lift.p2);
        lift.Capture(inputBehavior: thirdBehavior, transaction: transaction, capture: lift.p3);
        lift.Capture(inputBehavior: fourthBehavior, transaction: transaction, capture: lift.p4);
        lift.Capture(inputBehavior: fifthBehavior, transaction: transaction, capture: lift.p5);
        lift.Capture(inputBehavior: sixthBehavior, transaction: transaction, capture: lift.p6);

        return lift;
    }

    private protected override TResult Recombine(TransactionInternal transaction) =>
        this.f(
            arg1: this.p1.Take(inputBehavior: this.firstBehavior, transaction: transaction),
            arg2: this.p2.Take(inputBehavior: this.secondBehavior, transaction: transaction),
            arg3: this.p3.Take(inputBehavior: this.thirdBehavior, transaction: transaction),
            arg4: this.p4.Take(inputBehavior: this.fourthBehavior, transaction: transaction),
            arg5: this.p5.Take(inputBehavior: this.fifthBehavior, transaction: transaction),
            arg6: this.p6.Take(inputBehavior: this.sixthBehavior, transaction: transaction));

    private protected override TResult Initial() =>
        this.f(
            arg1: this.firstBehavior.SampleNoTransaction(),
            arg2: this.secondBehavior.SampleNoTransaction(),
            arg3: this.thirdBehavior.SampleNoTransaction(),
            arg4: this.fourthBehavior.SampleNoTransaction(),
            arg5: this.fifthBehavior.SampleNoTransaction(),
            arg6: this.sixthBehavior.SampleNoTransaction());

    private protected override int InputCount => 6;

    private protected override IDerivedInput InputAt(int index) =>
        index switch
        {
            0 => this.firstBehavior,
            1 => this.secondBehavior,
            2 => this.thirdBehavior,
            3 => this.fourthBehavior,
            4 => this.fifthBehavior,
            _ => this.sixthBehavior
        };

    private protected override long SourceVersion =>
        Math.Max(val1: Math.Max(val1: Math.Max(val1: Math.Max(val1: Math.Max(val1: this.firstBehavior.Version, val2: this.secondBehavior.Version), val2: this.thirdBehavior.Version), val2: this.fourthBehavior.Version), val2: this.fifthBehavior.Version), val2: this.sixthBehavior.Version);

    private protected override bool SourcesHavePending =>
        this.firstBehavior.HasPendingUpdate || this.secondBehavior.HasPendingUpdate || this.thirdBehavior.HasPendingUpdate || this.fourthBehavior.HasPendingUpdate || this.fifthBehavior.HasPendingUpdate || this.sixthBehavior.HasPendingUpdate;

    private protected override TResult PendingValue() =>
        this.f(
            arg1: this.firstBehavior.PendingOrCurrent(),
            arg2: this.secondBehavior.PendingOrCurrent(),
            arg3: this.thirdBehavior.PendingOrCurrent(),
            arg4: this.fourthBehavior.PendingOrCurrent(),
            arg5: this.fifthBehavior.PendingOrCurrent(),
            arg6: this.sixthBehavior.PendingOrCurrent());
}

/// <inheritdoc />
internal sealed class LiftOutput<T1, T2, T3, T4, T5, T6, T7, TResult>(
    in Behavior<T1> firstBehavior,
    in Behavior<T2> secondBehavior,
    in Behavior<T3> thirdBehavior,
    in Behavior<T4> fourthBehavior,
    in Behavior<T5> fifthBehavior,
    in Behavior<T6> sixthBehavior,
    in Behavior<T7> seventhBehavior,
    in Func<T1, T2, T3, T4, T5, T6, T7, TResult> f)
    : LiftOutput<TResult>(
        KeepListenersAliveInternal.Combine(
            firstBehavior.KeepListenersAlive,
            secondBehavior.KeepListenersAlive,
            thirdBehavior.KeepListenersAlive,
            fourthBehavior.KeepListenersAlive,
            fifthBehavior.KeepListenersAlive,
            sixthBehavior.KeepListenersAlive,
            seventhBehavior.KeepListenersAlive))
{
    private readonly Behavior<T1> firstBehavior = firstBehavior;
    private readonly Behavior<T2> secondBehavior = secondBehavior;
    private readonly Behavior<T3> thirdBehavior = thirdBehavior;
    private readonly Behavior<T4> fourthBehavior = fourthBehavior;
    private readonly Behavior<T5> fifthBehavior = fifthBehavior;
    private readonly Behavior<T6> sixthBehavior = sixthBehavior;
    private readonly Behavior<T7> seventhBehavior = seventhBehavior;
    private readonly Func<T1, T2, T3, T4, T5, T6, T7, TResult> f = f;
    private readonly InputCapture<T1> p1 = new();
    private readonly InputCapture<T2> p2 = new();
    private readonly InputCapture<T3> p3 = new();
    private readonly InputCapture<T4> p4 = new();
    private readonly InputCapture<T5> p5 = new();
    private readonly InputCapture<T6> p6 = new();
    private readonly InputCapture<T7> p7 = new();

    internal static LiftOutput<TResult> Create(
        TransactionInternal transaction,
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Behavior<T7> seventhBehavior,
        Func<T1, T2, T3, T4, T5, T6, T7, TResult> f)
    {
        LiftOutput<T1, T2, T3, T4, T5, T6, T7, TResult> lift =
            new(
                firstBehavior: firstBehavior,
                secondBehavior: secondBehavior,
                thirdBehavior: thirdBehavior,
                fourthBehavior: fourthBehavior,
                fifthBehavior: fifthBehavior,
                sixthBehavior: sixthBehavior,
                seventhBehavior: seventhBehavior,
                f: f);

        lift.Capture(inputBehavior: firstBehavior, transaction: transaction, capture: lift.p1);
        lift.Capture(inputBehavior: secondBehavior, transaction: transaction, capture: lift.p2);
        lift.Capture(inputBehavior: thirdBehavior, transaction: transaction, capture: lift.p3);
        lift.Capture(inputBehavior: fourthBehavior, transaction: transaction, capture: lift.p4);
        lift.Capture(inputBehavior: fifthBehavior, transaction: transaction, capture: lift.p5);
        lift.Capture(inputBehavior: sixthBehavior, transaction: transaction, capture: lift.p6);
        lift.Capture(inputBehavior: seventhBehavior, transaction: transaction, capture: lift.p7);

        return lift;
    }

    private protected override TResult Recombine(TransactionInternal transaction) =>
        this.f(
            arg1: this.p1.Take(inputBehavior: this.firstBehavior, transaction: transaction),
            arg2: this.p2.Take(inputBehavior: this.secondBehavior, transaction: transaction),
            arg3: this.p3.Take(inputBehavior: this.thirdBehavior, transaction: transaction),
            arg4: this.p4.Take(inputBehavior: this.fourthBehavior, transaction: transaction),
            arg5: this.p5.Take(inputBehavior: this.fifthBehavior, transaction: transaction),
            arg6: this.p6.Take(inputBehavior: this.sixthBehavior, transaction: transaction),
            arg7: this.p7.Take(inputBehavior: this.seventhBehavior, transaction: transaction));

    private protected override TResult Initial() =>
        this.f(
            arg1: this.firstBehavior.SampleNoTransaction(),
            arg2: this.secondBehavior.SampleNoTransaction(),
            arg3: this.thirdBehavior.SampleNoTransaction(),
            arg4: this.fourthBehavior.SampleNoTransaction(),
            arg5: this.fifthBehavior.SampleNoTransaction(),
            arg6: this.sixthBehavior.SampleNoTransaction(),
            arg7: this.seventhBehavior.SampleNoTransaction());

    private protected override int InputCount => 7;

    private protected override IDerivedInput InputAt(int index) =>
        index switch
        {
            0 => this.firstBehavior,
            1 => this.secondBehavior,
            2 => this.thirdBehavior,
            3 => this.fourthBehavior,
            4 => this.fifthBehavior,
            5 => this.sixthBehavior,
            _ => this.seventhBehavior
        };

    private protected override long SourceVersion =>
        Math.Max(val1: Math.Max(val1: Math.Max(val1: Math.Max(val1: Math.Max(val1: Math.Max(val1: this.firstBehavior.Version, val2: this.secondBehavior.Version), val2: this.thirdBehavior.Version), val2: this.fourthBehavior.Version), val2: this.fifthBehavior.Version), val2: this.sixthBehavior.Version), val2: this.seventhBehavior.Version);

    private protected override bool SourcesHavePending =>
        this.firstBehavior.HasPendingUpdate || this.secondBehavior.HasPendingUpdate || this.thirdBehavior.HasPendingUpdate || this.fourthBehavior.HasPendingUpdate || this.fifthBehavior.HasPendingUpdate || this.sixthBehavior.HasPendingUpdate || this.seventhBehavior.HasPendingUpdate;

    private protected override TResult PendingValue() =>
        this.f(
            arg1: this.firstBehavior.PendingOrCurrent(),
            arg2: this.secondBehavior.PendingOrCurrent(),
            arg3: this.thirdBehavior.PendingOrCurrent(),
            arg4: this.fourthBehavior.PendingOrCurrent(),
            arg5: this.fifthBehavior.PendingOrCurrent(),
            arg6: this.sixthBehavior.PendingOrCurrent(),
            arg7: this.seventhBehavior.PendingOrCurrent());
}

/// <inheritdoc />
internal sealed class LiftOutput<T1, T2, T3, T4, T5, T6, T7, T8, TResult>(
    in Behavior<T1> firstBehavior,
    in Behavior<T2> secondBehavior,
    in Behavior<T3> thirdBehavior,
    in Behavior<T4> fourthBehavior,
    in Behavior<T5> fifthBehavior,
    in Behavior<T6> sixthBehavior,
    in Behavior<T7> seventhBehavior,
    in Behavior<T8> eighthBehavior,
    in Func<T1, T2, T3, T4, T5, T6, T7, T8, TResult> f)
    : LiftOutput<TResult>(
        KeepListenersAliveInternal.Combine(
            firstBehavior.KeepListenersAlive,
            secondBehavior.KeepListenersAlive,
            thirdBehavior.KeepListenersAlive,
            fourthBehavior.KeepListenersAlive,
            fifthBehavior.KeepListenersAlive,
            sixthBehavior.KeepListenersAlive,
            seventhBehavior.KeepListenersAlive,
            eighthBehavior.KeepListenersAlive))
{
    private readonly Behavior<T1> firstBehavior = firstBehavior;
    private readonly Behavior<T2> secondBehavior = secondBehavior;
    private readonly Behavior<T3> thirdBehavior = thirdBehavior;
    private readonly Behavior<T4> fourthBehavior = fourthBehavior;
    private readonly Behavior<T5> fifthBehavior = fifthBehavior;
    private readonly Behavior<T6> sixthBehavior = sixthBehavior;
    private readonly Behavior<T7> seventhBehavior = seventhBehavior;
    private readonly Behavior<T8> eighthBehavior = eighthBehavior;
    private readonly Func<T1, T2, T3, T4, T5, T6, T7, T8, TResult> f = f;
    private readonly InputCapture<T1> p1 = new();
    private readonly InputCapture<T2> p2 = new();
    private readonly InputCapture<T3> p3 = new();
    private readonly InputCapture<T4> p4 = new();
    private readonly InputCapture<T5> p5 = new();
    private readonly InputCapture<T6> p6 = new();
    private readonly InputCapture<T7> p7 = new();
    private readonly InputCapture<T8> p8 = new();

    internal static LiftOutput<TResult> Create(
        TransactionInternal transaction,
        Behavior<T1> firstBehavior,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Behavior<T7> seventhBehavior,
        Behavior<T8> eighthBehavior,
        Func<T1, T2, T3, T4, T5, T6, T7, T8, TResult> f)
    {
        LiftOutput<T1, T2, T3, T4, T5, T6, T7, T8, TResult> lift =
            new(
                firstBehavior: firstBehavior,
                secondBehavior: secondBehavior,
                thirdBehavior: thirdBehavior,
                fourthBehavior: fourthBehavior,
                fifthBehavior: fifthBehavior,
                sixthBehavior: sixthBehavior,
                seventhBehavior: seventhBehavior,
                eighthBehavior: eighthBehavior,
                f: f);

        lift.Capture(inputBehavior: firstBehavior, transaction: transaction, capture: lift.p1);
        lift.Capture(inputBehavior: secondBehavior, transaction: transaction, capture: lift.p2);
        lift.Capture(inputBehavior: thirdBehavior, transaction: transaction, capture: lift.p3);
        lift.Capture(inputBehavior: fourthBehavior, transaction: transaction, capture: lift.p4);
        lift.Capture(inputBehavior: fifthBehavior, transaction: transaction, capture: lift.p5);
        lift.Capture(inputBehavior: sixthBehavior, transaction: transaction, capture: lift.p6);
        lift.Capture(inputBehavior: seventhBehavior, transaction: transaction, capture: lift.p7);
        lift.Capture(inputBehavior: eighthBehavior, transaction: transaction, capture: lift.p8);

        return lift;
    }

    private protected override TResult Recombine(TransactionInternal transaction) =>
        this.f(
            arg1: this.p1.Take(inputBehavior: this.firstBehavior, transaction: transaction),
            arg2: this.p2.Take(inputBehavior: this.secondBehavior, transaction: transaction),
            arg3: this.p3.Take(inputBehavior: this.thirdBehavior, transaction: transaction),
            arg4: this.p4.Take(inputBehavior: this.fourthBehavior, transaction: transaction),
            arg5: this.p5.Take(inputBehavior: this.fifthBehavior, transaction: transaction),
            arg6: this.p6.Take(inputBehavior: this.sixthBehavior, transaction: transaction),
            arg7: this.p7.Take(inputBehavior: this.seventhBehavior, transaction: transaction),
            arg8: this.p8.Take(inputBehavior: this.eighthBehavior, transaction: transaction));

    private protected override TResult Initial() =>
        this.f(
            arg1: this.firstBehavior.SampleNoTransaction(),
            arg2: this.secondBehavior.SampleNoTransaction(),
            arg3: this.thirdBehavior.SampleNoTransaction(),
            arg4: this.fourthBehavior.SampleNoTransaction(),
            arg5: this.fifthBehavior.SampleNoTransaction(),
            arg6: this.sixthBehavior.SampleNoTransaction(),
            arg7: this.seventhBehavior.SampleNoTransaction(),
            arg8: this.eighthBehavior.SampleNoTransaction());

    private protected override int InputCount => 8;

    private protected override IDerivedInput InputAt(int index) =>
        index switch
        {
            0 => this.firstBehavior,
            1 => this.secondBehavior,
            2 => this.thirdBehavior,
            3 => this.fourthBehavior,
            4 => this.fifthBehavior,
            5 => this.sixthBehavior,
            6 => this.seventhBehavior,
            _ => this.eighthBehavior
        };

    private protected override long SourceVersion =>
        Math.Max(val1: Math.Max(val1: Math.Max(val1: Math.Max(val1: Math.Max(val1: Math.Max(val1: Math.Max(val1: this.firstBehavior.Version, val2: this.secondBehavior.Version), val2: this.thirdBehavior.Version), val2: this.fourthBehavior.Version), val2: this.fifthBehavior.Version), val2: this.sixthBehavior.Version), val2: this.seventhBehavior.Version), val2: this.eighthBehavior.Version);

    private protected override bool SourcesHavePending =>
        this.firstBehavior.HasPendingUpdate || this.secondBehavior.HasPendingUpdate || this.thirdBehavior.HasPendingUpdate || this.fourthBehavior.HasPendingUpdate || this.fifthBehavior.HasPendingUpdate || this.sixthBehavior.HasPendingUpdate || this.seventhBehavior.HasPendingUpdate || this.eighthBehavior.HasPendingUpdate;

    private protected override TResult PendingValue() =>
        this.f(
            arg1: this.firstBehavior.PendingOrCurrent(),
            arg2: this.secondBehavior.PendingOrCurrent(),
            arg3: this.thirdBehavior.PendingOrCurrent(),
            arg4: this.fourthBehavior.PendingOrCurrent(),
            arg5: this.fifthBehavior.PendingOrCurrent(),
            arg6: this.sixthBehavior.PendingOrCurrent(),
            arg7: this.seventhBehavior.PendingOrCurrent(),
            arg8: this.eighthBehavior.PendingOrCurrent());
}
