using System;
using JetBrains.Annotations;

namespace SodaFlow;

internal static class LazySampleInternal
{
    internal static LazySample<T> DeferImpl<T>(Func<T> f) =>
        f == null ? throw new ArgumentNullException(nameof(f)) : new LazySample<T>(_ => f());

    internal static LazySample<TResult> LiftImpl<T1, T2, TResult>(
        LazySample<T1> sample1,
        LazySample<T2> sample2,
        Func<T1, T2, TResult> f) =>
        f == null
            ? throw new ArgumentNullException(nameof(f))
            : new LazySample<TResult>(transaction =>
                f(arg1: sample1.Force(transaction), arg2: sample2.Force(transaction)));

    internal static LazySample<TResult> LiftImpl<T1, T2, T3, TResult>(
        LazySample<T1> sample1,
        LazySample<T2> sample2,
        LazySample<T3> sample3,
        Func<T1, T2, T3, TResult> f) =>
        f == null
            ? throw new ArgumentNullException(nameof(f))
            : new LazySample<TResult>(transaction =>
                f(
                    arg1: sample1.Force(transaction),
                    arg2: sample2.Force(transaction),
                    arg3: sample3.Force(transaction)));

    internal static LazySample<TResult> LiftImpl<T1, T2, T3, T4, TResult>(
        LazySample<T1> sample1,
        LazySample<T2> sample2,
        LazySample<T3> sample3,
        LazySample<T4> sample4,
        Func<T1, T2, T3, T4, TResult> f) =>
        f == null
            ? throw new ArgumentNullException(nameof(f))
            : new LazySample<TResult>(transaction =>
                f(
                    arg1: sample1.Force(transaction),
                    arg2: sample2.Force(transaction),
                    arg3: sample3.Force(transaction),
                    arg4: sample4.Force(transaction)));

    internal static LazySample<TResult> LiftImpl<T1, T2, T3, T4, T5, TResult>(
        LazySample<T1> sample1,
        LazySample<T2> sample2,
        LazySample<T3> sample3,
        LazySample<T4> sample4,
        LazySample<T5> sample5,
        Func<T1, T2, T3, T4, T5, TResult> f) =>
        f == null
            ? throw new ArgumentNullException(nameof(f))
            : new LazySample<TResult>(transaction =>
                f(
                    arg1: sample1.Force(transaction),
                    arg2: sample2.Force(transaction),
                    arg3: sample3.Force(transaction),
                    arg4: sample4.Force(transaction),
                    arg5: sample5.Force(transaction)));

    internal static LazySample<TResult> LiftImpl<T1, T2, T3, T4, T5, T6, TResult>(
        LazySample<T1> sample1,
        LazySample<T2> sample2,
        LazySample<T3> sample3,
        LazySample<T4> sample4,
        LazySample<T5> sample5,
        LazySample<T6> sample6,
        Func<T1, T2, T3, T4, T5, T6, TResult> f) =>
        f == null
            ? throw new ArgumentNullException(nameof(f))
            : new LazySample<TResult>(transaction =>
                f(
                    arg1: sample1.Force(transaction),
                    arg2: sample2.Force(transaction),
                    arg3: sample3.Force(transaction),
                    arg4: sample4.Force(transaction),
                    arg5: sample5.Force(transaction),
                    arg6: sample6.Force(transaction)));

    internal static LazySample<TResult> LiftImpl<T1, T2, T3, T4, T5, T6, T7, TResult>(
        LazySample<T1> sample1,
        LazySample<T2> sample2,
        LazySample<T3> sample3,
        LazySample<T4> sample4,
        LazySample<T5> sample5,
        LazySample<T6> sample6,
        LazySample<T7> sample7,
        Func<T1, T2, T3, T4, T5, T6, T7, TResult> f) =>
        f == null
            ? throw new ArgumentNullException(nameof(f))
            : new LazySample<TResult>(transaction =>
                f(
                    arg1: sample1.Force(transaction),
                    arg2: sample2.Force(transaction),
                    arg3: sample3.Force(transaction),
                    arg4: sample4.Force(transaction),
                    arg5: sample5.Force(transaction),
                    arg6: sample6.Force(transaction),
                    arg7: sample7.Force(transaction)));

    internal static LazySample<TResult> LiftImpl<T1, T2, T3, T4, T5, T6, T7, T8, TResult>(
        LazySample<T1> sample1,
        LazySample<T2> sample2,
        LazySample<T3> sample3,
        LazySample<T4> sample4,
        LazySample<T5> sample5,
        LazySample<T6> sample6,
        LazySample<T7> sample7,
        LazySample<T8> sample8,
        Func<T1, T2, T3, T4, T5, T6, T7, T8, TResult> f) =>
        f == null
            ? throw new ArgumentNullException(nameof(f))
            : new LazySample<TResult>(transaction =>
                f(
                    arg1: sample1.Force(transaction),
                    arg2: sample2.Force(transaction),
                    arg3: sample3.Force(transaction),
                    arg4: sample4.Force(transaction),
                    arg5: sample5.Force(transaction),
                    arg6: sample6.Force(transaction),
                    arg7: sample7.Force(transaction),
                    arg8: sample8.Force(transaction)));
}

// A Lazy<T> keeps the first value that it gave, which is why this type exists.
/// <summary>
///     A value that SodaFlow reads one time in the transaction that asked for
///     it. <c>SampleLazy</c> gives one, and <c>HoldLazy</c>, <c>AccumLazy</c>,
///     <c>CollectLazy</c>, and <c>ConstantLazy</c> take one.
/// </summary>
/// <remarks>
///     <para>
///         SodaFlow reads the sample one time in the transaction. Each cell that
///         starts from the sample gets that value. A sample of a cell or a behavior
///         gives its committed value, which is the value that <c>Sample</c> gives.
///         Thus, the time of the read does not change the value.
///     </para>
///     <para>
///         The sample keeps its value also when the transaction fails. Thus, a cell
///         that a failed transaction built starts from the value at the build, as a
///         cell from <c>Sample</c> does. A read that throws gives the sample no
///         value, and the next read tries again. If the transaction failed for a
///         different cause, SodaFlow reads the sample after the failure. The caller
///         then gets the exception of that read after the exception that failed the
///         transaction, in one AggregateException. A read of a loop that the failed
///         transaction did not define gives no exception.
///     </para>
///     <para>
///         SodaFlow runs a function given to <c>LazySample.Defer</c>, <c>Map</c>, or
///         <c>Lift</c> when it reads the sample. The time of that read is not
///         defined, and a function that throws runs again at the next read. Thus, the
///         function must be pure, and it must not send into the graph.
///     </para>
/// </remarks>
/// <typeparam name="T">The type of the value.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public sealed class LazySample<T> : ISampleAction, IAfterFailure
{
    internal const string SelfReference =
        "This lazy sample forces itself. The loop that it samples is not closed, or the initial value of a cell reads "
        + "that cell.";

    // One of the two is set. A sample of a behavior reads through the source, which is the
    // behavior itself or one small object for a map. A sample from a function, a map on a
    // sample, or a lift of samples runs the function. The transaction is the one that forces the
    // sample. A sample made from another sample forces that sample in it. Thus, no level of a
    // chain of samples has to find the transaction again.
    //
    // Capture sets the two to null. A sample with a value reads neither of them again. A cell that
    // starts from the sample keeps the sample for its life. Thus, without this, the cell keeps the
    // behavior or the function, and each node that they hold.
    private Func<TransactionInternal, T>? compute;
    private ISampleSource<T>? source;

    private bool forcing;

    // True after a read of this sample threw, or after a sample phase threw before it read this
    // sample. The caller of that transaction got that exception, or code that read the sample caught
    // it. Thus, the read after a failure gives no exception again.
    private bool throwIsKnown;

    private bool resolved;

    // ReSharper disable once NullableWarningSuppressionIsUsed - Read only while resolved is true, and Capture writes it before it sets resolved.
    private T value = default!;

    internal LazySample(ISampleSource<T> source) => this.source = source;

    internal LazySample(Func<TransactionInternal, T> compute) => this.compute = compute;

    /// <summary>
    ///     Gives the value, in a transaction of its own or in the one that is open on
    ///     this thread.
    /// </summary>
    internal T Force() =>
        TransactionInternal.Apply(code: static (transaction, _, sample) => sample.Force(transaction), state: this);

    /// <summary>
    ///     Gives the value. Only SodaFlow calls this, in a transaction.
    /// </summary>
    /// <remarks>
    ///     A sample that has a value gives it. A sample that has none computes it: a
    ///     sample of a behavior reads the behavior, and a sample from a function runs
    ///     the function. The sample then keeps the value, also when the transaction
    ///     fails. Thus, the function runs one time for each value, however many cells
    ///     start from the sample.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The sample forces itself.</exception>
    internal T Force(TransactionInternal transaction)
    {
        if (this.resolved)
        {
            return this.value;
        }

        if (this.forcing)
        {
            throw new InvalidOperationException(SelfReference);
        }

        this.forcing = true;

        try
        {
            T computed = this.Read(transaction);

            this.Capture(computed);

            return computed;
        }
        catch
        {
            this.throwIsKnown = true;

            throw;
        }
        finally
        {
            this.forcing = false;
        }
    }

    // A failure does not change a committed value, and a sample reads only committed values. Thus,
    // the value stays through a failure. A cell that a failed transaction built then starts from the
    // value at the build, as a hold of Sample does.
    //
    // Each read of the source and of the function tests resolved first, thus no read comes after
    // this. Each read and this write occur in a transaction, and the lock of the transactions orders
    // them between threads.
    private void Capture(T captured)
    {
        this.value = captured;
        this.resolved = true;
        this.source = null;
        this.compute = null;
    }

    /// <inheritdoc />
    // The sample phase of the transaction that asked for this sample. The source gives the committed
    // value of the behavior, as Sample gives it. The function of a mapped source runs here,
    // and a transaction must not change the internal parts of SodaFlow from it. Thus, a send
    // from the function throws, as it did when the function ran in a force.
    void ISampleAction.Sample(TransactionInternal transaction)
    {
        // If a cell that starts from the sample read it before this phase, the sample has a value.
        // The sample keeps that value. Thus, each cell that starts from it gets the same value.
        if (this.resolved)
        {
            return;
        }

        transaction.InCallback++;

        // A throw here stops the sample phase. The discard of the failure then sets throwIsKnown.
        try
        {
            this.Capture(this.Read(transaction));
        }
        finally
        {
            transaction.InCallback--;
        }
    }

    /// <inheritdoc />
    // The transaction failed before this sample read its value. Without a value, the first read after
    // the failure gives the value at the time of that read. Thus, the sample reads in the transaction
    // that the failure opens, before a different transaction can change a committed value.
    //
    // A sample after the action that threw in the sample phase can read the same function. An
    // example is a map and a sample of that map. Its throw then repeats the exception that the caller
    // gets.
    void ISampleAction.Discard(bool samplePhaseThrew)
    {
        if (this.resolved)
        {
            return;
        }

        if (samplePhaseThrew)
        {
            this.throwIsKnown = true;
        }

        TransactionInternal.AfterFailureImpl(this);
    }

    /// <inheritdoc />
    // A read of a loop that the failed body did not define gives no value. No later code can define
    // that loop. Thus, the sample stays with no value and gives no exception, as a switch does. See
    // SwitchFailure.SampleOuter. A different throw goes to the caller after the cause, unless that
    // exception is known. A sample that has no value reads again at the next force.
    void IAfterFailure.AfterFailure(TransactionInternal transaction)
    {
        // A force in the read below can set the field when it throws, thus the filter reads this copy.
        bool known = this.throwIsKnown;

        try
        {
            ((ISampleAction)this).Sample(transaction);
        }
        catch (Exception e) when (known || SwitchFailure.IsLoopNotDefined(e))
        {
            // The sample stays with no value.
        }
    }

    private T Read(TransactionInternal transaction) =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - The constructor that sets no source sets compute.
        this.source != null ? this.source.Read() : this.compute!(transaction);

    internal LazySample<TResult> MapImpl<TResult>(Func<T, TResult> f) =>
        f == null
            ? throw new ArgumentNullException(nameof(f))
            : new LazySample<TResult>(transaction => f(this.Force(transaction)));
}

/// <summary>
///     What a lazy sample of a behavior reads: the behavior, or the behavior through
///     a function. The read gives the committed value, as <c>Sample</c> does.
/// </summary>
internal interface ISampleSource<out T>
{
    T Read();
}

// A sample of a behavior through a function, as one object. Before, this was a sample of the
// behavior and a map on it: two samples, each with its own closure and delegate.
internal sealed class MappedSampleSource<TSource, T>(in Behavior<TSource> behavior, in Func<TSource, T> f)
    : ISampleSource<T>
{
    private readonly Behavior<TSource> behavior = behavior;
    private readonly Func<TSource, T> f = f;

    public T Read() => this.f(this.behavior.SampleNoTransaction());
}
