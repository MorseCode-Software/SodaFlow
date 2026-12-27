using System;
using System.Runtime.CompilerServices;
using JetBrains.Annotations;

namespace SodaFlow;

internal static class BehaviorInternal
{
    // The message of the throw of Behavior.PendingOrCurrent for an unlinked derived behavior.
    internal const string NoPendingPathForAnUnlinkedDerivation =
        "An unlinked derived behavior has no value at the end of this transaction. There is no such path. Only "
        + "the drain reads that value, and it reads only a linked behavior.";

    internal static Behavior<T> ConstantImpl<T>(T value) => new(value);

    internal static Behavior<T> ConstantLazyImpl<T>(LazySample<T> value) =>
        TransactionInternal.Apply(
            code: static (transaction, _, value) =>
                StreamInternal.NeverImpl<T>().HoldLazyInternal(transaction: transaction, initialValue: value),
            state: value);

    internal static BehaviorSink<T> CreateSinkImpl<T>(T initialValue) => new(initialValue);

    internal static BehaviorSink<T> CreateSinkImpl<T>(T initialValue, Func<T, T, T> coalesce) =>
        new(initialValue: initialValue, coalesce: coalesce);
}

/// <summary>
///     A value that changes with time.
/// </summary>
/// <typeparam name="T">The type of values in the behavior.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage - The type documents itself, and IBehavior<T> adds nothing to it.
public class Behavior<T> : ISampleSource<T>, ILastAction, IStreamAction<T>, ISampleAction, IDerivedInput, IBehavior<T>
{
    // A constant behavior and a derived behavior have no stream until a caller asks for the
    // updates. Most of them are only sampled or lifted. Updates makes the stream in the
    // transaction, as Cell.updates does. The field is volatile for the same cause: a reader must
    // not see the reference before the state of the stream. See the comment on that field.
    private volatile Stream<T>? stream;

    // The map or the lift that gives a derived behavior its values. See IDerivation.
    private readonly IDerivation<T>? derivation;

    private T valueProperty;
    private MaybeInternal<T> valueUpdate;

    // The initial value of a hold whose initial value is a LazySample, until a commit makes it
    // unnecessary. See EnsureValueIsCreated. A lazy cell and a lazy behavior use it, thus it is
    // here and not in a subclass. A cell is a behavior, thus one subclass cannot be the two.
    private LazySample<T>? lazyInitialValue;

    // True until a commit after the derivation gave the initial value. This is the flag of a
    // derived behavior where lazyInitialValue is the sample of a hold.
    private bool derivedInitialValuePending;

    // True while the derivation computes the initial value. A second force in that time is a
    // value that reads itself, as a lazy sample reports.
    private bool forcingDerivedInitialValue;

    // Three transaction ids: the last change of the committed value, the pending update, and the
    // force of the initial value. A derived behavior that is unlinked keeps its value for one version
    // of its inputs. Ids only increase, thus a new version is never an earlier one. The count stops
    // at its largest value and does not go back to a smaller one. See TransactionIdSequence.
    private long version;
    private long pendingVersion;
    private long forcedVersion;

    internal Behavior(T value) => this.valueProperty = value;

    internal Behavior(Stream<T> stream, T initialValue)
    {
        this.stream = stream;
        this.valueProperty = initialValue;
        this.UsingInitialValue = true;

        // SodaFlow gives this a value before Listen, because Listen can send the firings that
        // this transaction made in this transaction. Thus, the action below can run before the constructor
        // returns.
        TransactionInternal.Apply(
            code: static (transaction1, _, behavior) => behavior.ListenToStream(transaction1),
            state: this);
    }

    // The sample phase of this transaction forces the initial value, and so does a read that
    // comes first.
    internal Behavior(TransactionInternal transaction, Stream<T> stream, LazySample<T> lazyInitialValue)
        // ReSharper disable once NullableWarningSuppressionIsUsed - EnsureValueIsCreated replaces the value before a read.
        : this(stream: stream, initialValue: default!)
    {
        this.lazyInitialValue = lazyInitialValue;

        transaction.Sample(this);
    }

    // A derived behavior. As for a lazy hold, the sample phase of this transaction forces the
    // initial value, and so does a read that comes first.
    internal Behavior(TransactionInternal transaction, IDerivation<T> derivation)
    {
        // ReSharper disable once NullableWarningSuppressionIsUsed - EnsureValueIsCreated replaces the value before a read.
        this.valueProperty = default!;
        this.UsingInitialValue = true;
        this.derivedInitialValuePending = true;
        this.derivation = derivation;
        derivation.Bind(this);

        transaction.Sample(this);
    }

    // The behavior is the action of its link. The node holds it through the weak reference of
    // the target. Thus, nothing here keeps the link, and the behavior lives while its owner
    // holds it. Before, a listener object held a delegate to a method here.
    // The unit is for Apply, which gives a result, as RunVoid does.
    private UnitInternal ListenToStream(TransactionInternal transaction1)
    {
        // ReSharper disable once NullableWarningSuppressionIsUsed - The constructor sets the stream before this call.
        this.stream!.Listen(
            target: Node<T>.Null,
            transaction: transaction1,
            action: this,
            suppressEarlierFirings: false);

        return UnitInternal.Value;
    }

    void IStreamAction<T>.Fire(TransactionInternal transaction, T value) =>
        this.OnFiring(transaction2: transaction, a: value);

    private void OnFiring(TransactionInternal transaction2, T a)
    {
        // This does not use MatchNone or MatchSome, because they take callbacks. This code runs
        // on each firing of each cell, thus the necessary closures were a large part of the cost
        // of one Send.
        if (!this.valueUpdate.HasValue())
        {
            transaction2.Last(this);
        }

        this.valueUpdate = MaybeInternal.Some(a);
        this.pendingVersion = transaction2.Id;
    }

    // A derived behavior gives the set of its derivation, and does not make its stream for that.
    internal IKeepListenersAlive KeepListenersAlive =>
        this.derivation?.KeepListenersAlive ?? this.Updates().KeepListenersAlive;

    // The update of a derived behavior arrives on the null rank, after all the ranked entries. The
    // firing of a held stream arrived there through the link of the hold. Thus, a lift or a
    // snapshot that reads this behavior in the drain reads the value from before the transaction.
    internal void QueueUpdate(TransactionInternal transaction, T value) =>
        transaction.Prioritized(new UpdateEntry(behavior: this, value: value));

    /// <summary>
    ///     Gets or sets the value this behavior reports when sampled not in a
    ///     transaction.
    /// </summary>
    /// <value>The current value of the behavior.</value>
    /// <remarks>
    ///     A set of this property clears <see cref="UsingInitialValue" />, because a
    ///     behavior with a new value does not use the value from its construction.
    ///     Write through this property and not through the backing field, to keep
    ///     that flag correct.
    /// </remarks>
    private T ValueProperty
    {
        get => this.valueProperty;
        set
        {
            this.valueProperty = value;
            this.UsingInitialValue = false;
        }
    }

    /// <summary>
    ///     Tells you if this behavior gives the value from its construction, and not a
    ///     value that it received later.
    /// </summary>
    /// <value>
    ///     <see langword="true" /> until <see cref="ValueProperty" /> is assigned, and
    ///     <see langword="false" /> afterward.
    /// </value>
    private bool UsingInitialValue { get; set; }

    private void ApplyValueUpdate()
    {
        if (this.valueUpdate.TryGetValue(out T v))
        {
            this.ValueProperty = v;
            this.version = this.pendingVersion;
            BehaviorVersions.Changed();
        }

        this.valueUpdate = MaybeInternal<T>.None;
    }

    // A transaction that fails does not apply its update. The update must also go, because the
    // handler queues the apply action only when it has no update.
    private void DiscardValueUpdate() => this.valueUpdate = MaybeInternal<T>.None;

    // The behavior is its own last action, thus a hold allocates no delegate for the commit of
    // its update. A derived behavior with a lazy initial value adds its own work to each.
    void ILastAction.Commit(TransactionInternal transaction) => this.CommitLast();

    void ILastAction.Discard(TransactionInternal transaction) => this.DiscardLast();

    // The commit also releases the lazy initial value, which the behavior does not need after a
    // value. A transaction that forced the sample and also updated the behavior queued it two
    // times, and the second run finds nothing to do.
    private void CommitLast()
    {
        this.ApplyValueUpdate();
        this.lazyInitialValue = null;
        this.derivedInitialValuePending = false;
    }

    // The lazy initial value stays, thus the next read forces it again. A behavior that released
    // it in an earlier transaction has a value, and keeps it.
    private void DiscardLast()
    {
        this.DiscardValueUpdate();

        if (this.lazyInitialValue != null || this.derivedInitialValuePending)
        {
            this.UsingInitialValue = true;

            // A value that the failed transaction read from this behavior is stale.
            this.version = this.forcedVersion;
            BehaviorVersions.Changed();
        }
    }

    // The committed value, as Sample gives it. A lazy sample reads this in the sample phase. Thus, a
    // hold that starts from SampleLazy starts from the value that a hold from Sample starts from.
    T ISampleSource<T>.Read() => this.SampleNoTransaction();

    // The committed value, where the behavior has one. A derivation that unlinks keeps it for the
    // first read. Thus, that read gives the same value, and the function does not run again.
    internal MaybeInternal<T> Committed =>
        this.UsingInitialValue || this.derivedInitialValuePending || this.valueUpdate.HasValue()
            ? MaybeInternal<T>.None
            : MaybeInternal.Some(this.valueProperty);

    /// <summary>
    ///     The value of a linked behavior at the end of this transaction: the update
    ///     in this transaction, or the committed value.
    /// </summary>
    /// <remarks>
    ///     The drain reads this, because the last phase reads no value. An unlinked
    ///     derived behavior gets no update, and SodaFlow does not read it here. Thus,
    ///     there is no such path, and a read of it throws.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    ///     The behavior is an unlinked derived behavior.
    /// </exception>
    internal T PendingOrCurrent()
    {
        if (this.derivation is { IsUnlinked: true })
        {
            ThrowNoPendingPathForAnUnlinkedDerivation();
        }

        return this.valueUpdate.TryGetValue(out T v) ? v : this.SampleNoTransaction();
    }

    // Not inlined, thus PendingOrCurrent stays small.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowNoPendingPathForAnUnlinkedDerivation() =>
        throw new InvalidOperationException(BehaviorInternal.NoPendingPathForAnUnlinkedDerivation);

    /// <summary>
    ///     A number that changes when the committed value changes. For a derived
    ///     behavior, it is the largest version of its inputs, or a larger one.
    /// </summary>
    internal long Version
    {
        get
        {
            if (this.derivation is null)
            {
                return this.version;
            }

            if (!this.derivation.SourceVersionIsKept)
            {
                DerivedReads.KeepTheVersionsOfTheInputs(this);
            }

            return Math.Max(val1: this.version, val2: this.derivation.SourceVersion);
        }
    }

    bool IDerivedInput.VersionIsKept => this.derivation is null || this.derivation.SourceVersionIsKept;

    bool IDerivedInput.ValueIsKept => this.derivation is not { IsUnlinked: true } || this.derivation.HasKeptValue;

    int IDerivedInput.InputCount => this.derivation?.InputCount ?? 0;

    // ReSharper disable once NullableWarningSuppressionIsUsed - Only a derived behavior has an input.
    IDerivedInput IDerivedInput.InputAt(int index) => this.derivation!.InputAt(index);

    void IDerivedInput.KeepVersion() => _ = this.Version;

    void IDerivedInput.KeepValue() => _ = this.SampleNoTransaction();

    // A behavior that is not derived reads no input. A linked one reads its inputs only for its first
    // value. A first value reads the committed value of an unlinked input, and the derivation keeps
    // that value.
    bool IDerivedInput.FirstValueIsAnswered =>
        this.derivation is null
        || (this.derivation.IsUnlinked ? this.derivation.HasKeptValue : !this.FirstValueIsPending);

    void IDerivedInput.AnswerFirstValue()
    {
        if (this.derivation is { IsUnlinked: true })
        {
            _ = this.SampleNoTransaction();
        }
        else
        {
            this.EnsureValueIsCreated();
        }
    }

    /// <summary>
    ///     The derivation of this behavior unlinked, and computed a value of a newer
    ///     version. The stored value is from the unlink, and no read gives it after
    ///     this. <see cref="EnterLinked" /> stores a new value.
    /// </summary>
    internal void ForgetTheValueOfTheUnlink() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - No read gives this value again.
        this.valueProperty = default!;

    /// <summary>
    ///     The derivation links again. The stored value is stale, thus it comes
    ///     from the inputs, and the links give each change after this.
    /// </summary>
    internal void EnterLinked()
    {
        // ReSharper disable once NullableWarningSuppressionIsUsed - Only a derivation links again, and it binds this behavior.
        this.ValueProperty = this.PullDerived(this.derivation!);
        this.valueUpdate = MaybeInternal<T>.None;
        this.derivedInitialValuePending = false;
    }

    // The function of a derivation runs in a callback, as it does when it forces the initial value.
    private T PullDerived(IDerivation<T> derivation)
    {
        TransactionInternal transaction = TransactionInternal.CurrentTransaction();
        transaction.InCallback++;

        try
        {
            return derivation.Pull();
        }
        finally
        {
            transaction.InCallback--;
        }
    }

    // A static lambda with the behavior as the state. A lambda that captured this allocated a
    // delegate for each sample made when no transaction was open, such as a two-way value's refresh.
    internal T SampleImpl() =>
        TransactionInternal.Apply(code: static (_, _, behavior) => behavior.SampleNoTransaction(), state: this);

    internal LazySample<T> SampleLazyImpl() =>
        TransactionInternal.Apply(
            code: static (transaction, _, behavior) => behavior.SampleLazy(transaction),
            state: this);

    internal LazySample<T> SampleLazy(TransactionInternal transaction)
    {
        LazySample<T> s = new(source: this);

        // The sample phase reads the committed value. Thus, a send in this transaction does not
        // change the value that the sample gets. The sample reads for itself, thus this allocates
        // no closure.
        transaction.Sample(s);

        return s;
    }

    internal LazySample<TResult> SampleLazyMappedImpl<TResult>(Func<T, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) => state.Self.SampleLazyMapped(transaction: transaction, f: state.F),
            state: (Self: this, F: f));

    // A sample of this behavior through f: one sample and one small object. Before, this was
    // a sample and a map on it: two samples, each with its own closure and delegate. The function
    // runs in the sample phase, one time for each value, as it did through the map.
    internal LazySample<TResult> SampleLazyMapped<TResult>(TransactionInternal transaction, Func<T, TResult> f)
    {
        LazySample<TResult> s = new(source: new MappedSampleSource<T, TResult>(behavior: this, f: f));
        transaction.Sample(s);
        return s;
    }

    internal virtual T SampleNoTransaction()
    {
        if (this.derivation is { IsUnlinked: true })
        {
            if (!this.derivation.HasKeptValue)
            {
                DerivedReads.KeepTheValuesOfTheInputs(this);
            }

            return this.PullDerived(this.derivation);
        }

        this.EnsureValueIsCreated();

        return this.ValueProperty;
    }

    // A looped behavior gets its lazy initial value when the loop closes, and not when it is built.
    private protected void SetLazyInitialValue(LazySample<T> sample) => this.lazyInitialValue = sample;

    // The force queues this behavior as a last action, and its commit releases the sample. A
    // transaction that fails commits nothing. Thus, its discard makes the behavior use its initial
    // value again, and the next read forces the sample again. The sample keeps its value through
    // the failure, thus that read gives the same value.
    private void EnsureValueIsCreated()
    {
        if (!this.UsingInitialValue)
        {
            return;
        }

        if (this.lazyInitialValue != null)
        {
            this.ForceValue();
        }
        else if (this.derivedInitialValuePending)
        {
            // The first value reads the value of each input, and an input can force its own first
            // value. See PendingReads.
            PendingReads.ForceFirstValue(this);
        }
    }

    /// <summary>
    ///     True while a derived behavior has no value, because nothing forced its
    ///     first value.
    /// </summary>
    private bool FirstValueIsPending => this.UsingInitialValue && this.derivedInitialValuePending;

    /// <summary>
    ///     Forces the initial value: the lazy sample of a hold, or the first value
    ///     of a derived behavior. <see cref="PendingReads" /> calls this for a
    ///     derived behavior.
    /// </summary>
    internal void ForceValue()
    {
        LazySample<T>? sample = this.lazyInitialValue;

        // Each caller runs in a transaction: the sample phase, or a read through SampleImpl.
        TransactionInternal transaction = TransactionInternal.CurrentTransaction();

        // The force reads a value, and the last phase reads no value.
        transaction.ThrowIfInLastPhase();
        this.forcedVersion = transaction.Id;

        // A transaction must not change the internal parts of SodaFlow.
        transaction.InCallback++;

        try
        {
            this.ValueProperty = sample != null ? sample.Force(transaction) : this.ForceDerivedInitialValue();
        }
        finally
        {
            transaction.InCallback--;
        }

        transaction.Last(this);
    }

    private T ForceDerivedInitialValue()
    {
        if (this.forcingDerivedInitialValue)
        {
            throw new InvalidOperationException(LazySample<T>.SelfReference);
        }

        this.forcingDerivedInitialValue = true;

        try
        {
            // ReSharper disable once NullableWarningSuppressionIsUsed - Only the constructor that sets the derivation sets the flag.
            return this.derivation!.Initial();
        }
        finally
        {
            this.forcingDerivedInitialValue = false;
        }
    }

    void ISampleAction.Sample(TransactionInternal transaction) => this.EnsureValueIsCreated();

    // The next read forces the initial value. A lazy sample keeps its value through the failure,
    // thus that read gives the value at the build.
    void ISampleAction.Discard(bool samplePhaseThrew)
    {
    }

    // A constant makes its never stream here, at the first ask. SodaFlow creates it in the
    // transaction. Thus, the test and the set are safe while they hold no lock of their own.
    // The library runs one transaction at a time across the process, thus only one thread can
    // be here. See the remarks on SodaFlow.Transaction.
    internal Stream<T> Updates() =>
        this.stream
        ?? TransactionInternal.Apply(
            code: static (transaction, _, behavior) =>
                // ReSharper disable once NonAtomicCompoundOperator - This is fine since the stream field is only
                // set within a Transaction.
                behavior.stream ??= behavior.derivation?.CreateUpdates(transaction) ?? new Stream<T>(),
            state: this);

    /// <summary>
    ///     The stream of the value of this behavior. It gives the current value in
    ///     this transaction, and then each update.
    /// </summary>
    /// <remarks>
    ///     This is a <see cref="ValueListener{T}" /> whose consumer is the output
    ///     stream. That class holds the ranks and the cause of each. The coalesce
    ///     handler and the action at rank zero were closures here before. The
    ///     handler allocated a delegate for the send in each transaction that
    ///     fired.
    /// </remarks>
    internal Stream<T> Value(TransactionInternal transaction1)
    {
        // A demand node. Without it, the link from the updates stays after the last listener of this
        // stream goes, until a sweep. Then a derived behavior never unlinks.
        Stream<T> outStream =
            new(keepListenersAlive: this.Updates().KeepListenersAlive, node: new DemandStreamNode<T>());

        return outStream.UnsafeAttachListener(
            new ValueStream(transaction: transaction1, sourceBehavior: this, outStream: outStream));
    }

    internal Behavior<TResult> MapImpl<TResult>(Func<T, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) => state.Self.Map(transaction: transaction, f: state.F),
            state: (Self: this, F: f));

    // IBehavior<TBase> lets a caller give this behavior only if TBase is a base type of T.
    // Widen to the type itself gives this behavior, and makes no map.
    Behavior<TBase> IBehavior<T>.WidenBehavior<TBase>() =>
        this as Behavior<TBase> ?? this.MapImpl(WidenInternal.As<T, TBase>);

    private Behavior<TResult> Map<TResult>(TransactionInternal transaction, Func<T, TResult> f) =>
        new(
            transaction: transaction,
            derivation: MapDerivation<T, TResult>.Create(transaction: transaction, sourceBehavior: this, f: f));

    // Lift no longer uses Apply. One call to ApplyImpl for each additional input made each
    // input pay for a Value(), which is a spark stream, a snapshot, a merge, and a coalesce
    // operation. Thus, a six-way lift built approximately fifty streams and cost approximately
    // 87KB. This method builds one stream for all arities: the output. Each input sends into it
    // through an OnceGate, which queues one action for the transaction, and that action puts the
    // inputs together again. Before the gate, there was a pulse stream and a coalesce operation
    // before the output, thus three streams. The IEnumerable overload in
    // BehaviorExtensionMethods already used this method.
    //
    // SodaFlow captures the new value of each input as that value moves through the graph,
    // and does not read the value from the behavior after that. A behavior applies its update
    // through a listener on Node<T>.Null. The priority queue drains the entries with a null
    // rank only after all the ranked entries. Thus, the behaviors hold their previous
    // values when the action of the gate runs. The sequence of the ranks makes the capture
    // safe, because each input links into the output node. Thus, the output node ranks above
    // all of them, and SodaFlow fills each slot before the action of the gate can run.

    internal Behavior<TResult> LiftImpl<T2, TResult>(Behavior<T2> secondBehavior, Func<T, T2, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.Lift(transaction: transaction, secondBehavior: state.B2, f: state.F),
            state: (Self: this, B2: secondBehavior, F: f));

    private Behavior<TResult> Lift<T2, TResult>(
        TransactionInternal transaction,
        Behavior<T2> secondBehavior,
        Func<T, T2, TResult> f) =>
        LiftOutput<T, T2, TResult>.Create(
                transaction: transaction,
                firstBehavior: this,
                secondBehavior: secondBehavior,
                f: f)
            .Hold(transaction);

    internal Behavior<TResult> LiftImpl<T2, T3, TResult>(
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Func<T, T2, T3, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.Lift(
                    transaction: transaction,
                    secondBehavior: state.B2,
                    thirdBehavior: state.B3,
                    f: state.F),
            state: (Self: this, B2: secondBehavior, B3: thirdBehavior, F: f));

    private Behavior<TResult> Lift<T2, T3, TResult>(
        TransactionInternal transaction,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Func<T, T2, T3, TResult> f) =>
        LiftOutput<T, T2, T3, TResult>.Create(
                transaction: transaction,
                firstBehavior: this,
                secondBehavior: secondBehavior,
                thirdBehavior: thirdBehavior,
                f: f)
            .Hold(transaction);

    internal Behavior<TResult> LiftImpl<T2, T3, T4, TResult>(
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Func<T, T2, T3, T4, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.Lift(
                    transaction: transaction,
                    secondBehavior: state.B2,
                    thirdBehavior: state.B3,
                    fourthBehavior: state.B4,
                    f: state.F),
            state: (Self: this, B2: secondBehavior, B3: thirdBehavior, B4: fourthBehavior, F: f));

    private Behavior<TResult> Lift<T2, T3, T4, TResult>(
        TransactionInternal transaction,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Func<T, T2, T3, T4, TResult> f) =>
        LiftOutput<T, T2, T3, T4, TResult>.Create(
                transaction: transaction,
                firstBehavior: this,
                secondBehavior: secondBehavior,
                thirdBehavior: thirdBehavior,
                fourthBehavior: fourthBehavior,
                f: f)
            .Hold(transaction);

    internal Behavior<TResult> LiftImpl<T2, T3, T4, T5, TResult>(
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Func<T, T2, T3, T4, T5, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.Lift(
                    transaction: transaction,
                    secondBehavior: state.B2,
                    thirdBehavior: state.B3,
                    fourthBehavior: state.B4,
                    fifthBehavior: state.B5,
                    f: state.F),
            state: (Self: this, B2: secondBehavior, B3: thirdBehavior, B4: fourthBehavior, B5: fifthBehavior, F: f));

    private Behavior<TResult> Lift<T2, T3, T4, T5, TResult>(
        TransactionInternal transaction,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Func<T, T2, T3, T4, T5, TResult> f) =>
        LiftOutput<T, T2, T3, T4, T5, TResult>.Create(transaction: transaction, firstBehavior: this, secondBehavior: secondBehavior, thirdBehavior: thirdBehavior, fourthBehavior: fourthBehavior, fifthBehavior: fifthBehavior, f: f).Hold(transaction);

    internal Behavior<TResult> LiftImpl<T2, T3, T4, T5, T6, TResult>(
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Func<T, T2, T3, T4, T5, T6, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.Lift(
                    transaction: transaction,
                    secondBehavior: state.B2,
                    thirdBehavior: state.B3,
                    fourthBehavior: state.B4,
                    fifthBehavior: state.B5,
                    sixthBehavior: state.B6,
                    f: state.F),
            state: (Self: this, B2: secondBehavior, B3: thirdBehavior, B4: fourthBehavior, B5: fifthBehavior,
                B6: sixthBehavior, F: f));

    private Behavior<TResult> Lift<T2, T3, T4, T5, T6, TResult>(
        TransactionInternal transaction,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Func<T, T2, T3, T4, T5, T6, TResult> f) =>
        LiftOutput<T, T2, T3, T4, T5, T6, TResult>.Create(
            transaction: transaction,
            firstBehavior: this,
            secondBehavior: secondBehavior,
            thirdBehavior: thirdBehavior,
            fourthBehavior: fourthBehavior,
            fifthBehavior: fifthBehavior,
            sixthBehavior: sixthBehavior,
            f: f).Hold(transaction);

    internal Behavior<TResult> LiftImpl<T2, T3, T4, T5, T6, T7, TResult>(
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Behavior<T7> seventhBehavior,
        Func<T, T2, T3, T4, T5, T6, T7, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.Lift(
                    transaction: transaction,
                    secondBehavior: state.B2,
                    thirdBehavior: state.B3,
                    fourthBehavior: state.B4,
                    fifthBehavior: state.B5,
                    sixthBehavior: state.B6,
                    seventhBehavior: state.B7,
                    f: state.F),
            state: (Self: this, B2: secondBehavior, B3: thirdBehavior, B4: fourthBehavior, B5: fifthBehavior,
                B6: sixthBehavior, B7: seventhBehavior, F: f));

    private Behavior<TResult> Lift<T2, T3, T4, T5, T6, T7, TResult>(
        TransactionInternal transaction,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Behavior<T7> seventhBehavior,
        Func<T, T2, T3, T4, T5, T6, T7, TResult> f) =>
        LiftOutput<T, T2, T3, T4, T5, T6, T7, TResult>.Create(
            transaction: transaction,
            firstBehavior: this,
            secondBehavior: secondBehavior,
            thirdBehavior: thirdBehavior,
            fourthBehavior: fourthBehavior,
            fifthBehavior: fifthBehavior,
            sixthBehavior: sixthBehavior,
            seventhBehavior: seventhBehavior,
            f: f).Hold(transaction);

    internal Behavior<TResult> LiftImpl<T2, T3, T4, T5, T6, T7, T8, TResult>(
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Behavior<T7> seventhBehavior,
        Behavior<T8> eighthBehavior,
        Func<T, T2, T3, T4, T5, T6, T7, T8, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.Lift(
                    transaction: transaction,
                    secondBehavior: state.B2,
                    thirdBehavior: state.B3,
                    fourthBehavior: state.B4,
                    fifthBehavior: state.B5,
                    sixthBehavior: state.B6,
                    seventhBehavior: state.B7,
                    eighthBehavior: state.B8,
                    f: state.F),
            state: (Self: this, B2: secondBehavior, B3: thirdBehavior, B4: fourthBehavior, B5: fifthBehavior,
                B6: sixthBehavior, B7: seventhBehavior, B8: eighthBehavior, F: f));

    private Behavior<TResult> Lift<T2, T3, T4, T5, T6, T7, T8, TResult>(
        TransactionInternal transaction,
        Behavior<T2> secondBehavior,
        Behavior<T3> thirdBehavior,
        Behavior<T4> fourthBehavior,
        Behavior<T5> fifthBehavior,
        Behavior<T6> sixthBehavior,
        Behavior<T7> seventhBehavior,
        Behavior<T8> eighthBehavior,
        Func<T, T2, T3, T4, T5, T6, T7, T8, TResult> f) =>
        LiftOutput<T, T2, T3, T4, T5, T6, T7, T8, TResult>.Create(
            transaction: transaction,
            firstBehavior: this,
            secondBehavior: secondBehavior,
            thirdBehavior: thirdBehavior,
            fourthBehavior: fourthBehavior,
            fifthBehavior: fifthBehavior,
            sixthBehavior: sixthBehavior,
            seventhBehavior: seventhBehavior,
            eighthBehavior: eighthBehavior,
            f: f).Hold(transaction);

    /// <summary>
    ///     Reads the value of an input for this firing. If the input updated in this
    ///     transaction, this is the captured value. If it did not, this is the current
    ///     value of the behavior.
    /// </summary>
    /// <remarks>
    ///     The slot gives its value only to the transaction that filled it. A
    ///     transaction that failed after the capture left a value that the input
    ///     never committed. The next firing then put the inputs together with it.
    ///     The current value of the behavior is correct in that case, because a
    ///     transaction that fails discards the update of the behavior. See
    ///     <see cref="CaptureSlot{T}" />.
    /// </remarks>
    internal static TInput Take<TInput>(
        ref CaptureSlot<TInput> pending,
        Behavior<TInput> inputBehavior,
        TransactionInternal transaction) =>
        pending.Take(transaction).TryGetValue(out TInput captured) ? captured : inputBehavior.SampleNoTransaction();

    // A lift of the function and the argument. Before, each input came in through Value, which
    // is an output stream and a coalesce operation, and the output had a coalesce operation of
    // its own: six nodes where the lift has one.
    internal Behavior<TResult> ApplyImpl<TResult>(Behavior<Func<T, TResult>> functionBehavior) =>
        functionBehavior.LiftImpl(secondBehavior: this, f: static (function, value) => function(value));

    // The update of a derived behavior on the null rank. See QueueUpdate.
    private sealed class UpdateEntry(in Behavior<T> behavior, in T value) : TransactionInternal.Entry(Node<T>.Null)
    {
        private readonly Behavior<T> behavior = behavior;
        private readonly T value = value;

        public override void Execute(TransactionInternal transaction) =>
            this.behavior.OnFiring(transaction2: transaction, a: this.value);
    }

    private sealed class ValueStream(
        in TransactionInternal transaction,
        in Behavior<T> sourceBehavior,
        in Stream<T> outStream)
        : ValueListener<T>(
            transaction: transaction,
            sourceBehavior: sourceBehavior,
            target: outStream.Node,
            giveInitial: true)
    {
        private readonly Stream<T> outStream = outStream;

        // Values gives the initial value too, thus this sends each value.
        protected override void Consume(TransactionInternal transaction, T value, bool onlyTheInitialValue) =>
            this.outStream.Send(transaction: transaction, a: value);
    }
}
