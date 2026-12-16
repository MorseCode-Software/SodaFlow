using System;

namespace SodaFlow;

/// <summary>
///     The output of a merge of maybes, and its gate. A subclass for each arity
///     holds the captures of the inputs and the function.
/// </summary>
/// <remarks>
///     <para>
///         A merge of maybes uses the mechanism of
///         <see cref="LiftOutput{TResult}" />. Its inputs are streams, and not the
///         updates of behaviors. Each input captures its firing and calls the
///         gate. The gate queues its action at the output node, which ranks above
///         each input. Thus, the action runs after all the inputs that fire in the
///         transaction, and it makes one output firing from their captured values.
///         An input that does not fire gives an empty value. An input that fires
///         more than one time in a transaction gives the value of its last firing,
///         as a lifted input does.
///     </para>
///     <para>
///         This is less expensive than a merge of mapped streams. Each merge of two
///         streams makes a stream, a gate, and a node link, and each input must
///         have its own map. Also, the inputs have no left and no right, thus no
///         input has priority over the other inputs. Before, a function made the
///         links of the captures into an array, and a second function read the
///         captures and gave them to <c>f</c>. Each was a closure and a delegate.
///         The subclass gives the read as a method. A merge of two streams is
///         <see cref="MergeTwoMaybes{T1,T2,TResult}" />.
///     </para>
/// </remarks>
/// <typeparam name="TResult">The type of the values of the output stream.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
internal abstract class MergeMaybesOutput<TResult> : OnceGate
{
    private protected MergeMaybesOutput(IKeepListenersAlive keepListenersAlive) =>
        this.Out = new Stream<TResult>(keepListenersAlive: keepListenersAlive, node: new DemandStreamNode<TResult>());

    internal override Node Node => this.Out.Node;

    private protected Stream<TResult> Out { get; }

    /// <summary>Links one input into the output through the gate.</summary>
    private protected void Capture<TInput>(
        Stream<TInput> inputStream,
        TransactionInternal transaction,
        InputCapture<TInput> capture) =>
        this.Out.UnsafeAttachListener(
            StreamInternal.Capture(inputStream: inputStream, gate: this, transaction: transaction, capture: capture));

    /// <summary>Reads the captures of the transaction, clears them, and gives the output value.</summary>
    private protected abstract TResult Combine(TransactionInternal transaction);

    private protected override void Run(TransactionInternal transaction) =>
        this.Out.Send(transaction: transaction, a: this.Combine(transaction));
}

/// <inheritdoc />
internal sealed class MergeMaybesOutput<T1, T2, T3, TResult>(
    in Stream<T1> firstStream,
    in Stream<T2> secondStream,
    in Stream<T3> thirdStream,
    in Func<MaybeInternal<T1>, MaybeInternal<T2>, MaybeInternal<T3>, TResult> f)
    : MergeMaybesOutput<TResult>(
        KeepListenersAliveInternal.Combine(
            firstStream.KeepListenersAlive,
            secondStream.KeepListenersAlive,
            thirdStream.KeepListenersAlive))
{
    private readonly Func<MaybeInternal<T1>, MaybeInternal<T2>, MaybeInternal<T3>, TResult> f = f;
    private readonly InputCapture<T1> p1 = new();
    private readonly InputCapture<T2> p2 = new();
    private readonly InputCapture<T3> p3 = new();

    internal static Stream<TResult> Create(
        TransactionInternal transaction,
        Stream<T1> firstStream,
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Func<MaybeInternal<T1>, MaybeInternal<T2>, MaybeInternal<T3>, TResult> f)
    {
        MergeMaybesOutput<T1, T2, T3, TResult> merge =
            new(firstStream: firstStream, secondStream: secondStream, thirdStream: thirdStream, f: f);

        merge.Capture(inputStream: firstStream, transaction: transaction, capture: merge.p1);
        merge.Capture(inputStream: secondStream, transaction: transaction, capture: merge.p2);
        merge.Capture(inputStream: thirdStream, transaction: transaction, capture: merge.p3);

        return merge.Out;
    }

    private protected override TResult Combine(TransactionInternal transaction) =>
        this.f(
            arg1: this.p1.Take(transaction),
            arg2: this.p2.Take(transaction),
            arg3: this.p3.Take(transaction));
}

/// <inheritdoc />
internal sealed class MergeMaybesOutput<T1, T2, T3, T4, TResult>(
    in Stream<T1> firstStream,
    in Stream<T2> secondStream,
    in Stream<T3> thirdStream,
    in Stream<T4> fourthStream,
    in Func<MaybeInternal<T1>, MaybeInternal<T2>, MaybeInternal<T3>, MaybeInternal<T4>, TResult> f)
    : MergeMaybesOutput<TResult>(
        KeepListenersAliveInternal.Combine(
            firstStream.KeepListenersAlive,
            secondStream.KeepListenersAlive,
            thirdStream.KeepListenersAlive,
            fourthStream.KeepListenersAlive))
{
    private readonly Func<MaybeInternal<T1>, MaybeInternal<T2>, MaybeInternal<T3>, MaybeInternal<T4>, TResult> f = f;
    private readonly InputCapture<T1> p1 = new();
    private readonly InputCapture<T2> p2 = new();
    private readonly InputCapture<T3> p3 = new();
    private readonly InputCapture<T4> p4 = new();

    internal static Stream<TResult> Create(
        TransactionInternal transaction,
        Stream<T1> firstStream,
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Stream<T4> fourthStream,
        Func<MaybeInternal<T1>, MaybeInternal<T2>, MaybeInternal<T3>, MaybeInternal<T4>, TResult> f)
    {
        MergeMaybesOutput<T1, T2, T3, T4, TResult> merge =
            new(
                firstStream: firstStream,
                secondStream: secondStream,
                thirdStream: thirdStream,
                fourthStream: fourthStream,
                f: f);

        merge.Capture(inputStream: firstStream, transaction: transaction, capture: merge.p1);
        merge.Capture(inputStream: secondStream, transaction: transaction, capture: merge.p2);
        merge.Capture(inputStream: thirdStream, transaction: transaction, capture: merge.p3);
        merge.Capture(inputStream: fourthStream, transaction: transaction, capture: merge.p4);

        return merge.Out;
    }

    private protected override TResult Combine(TransactionInternal transaction) =>
        this.f(
            arg1: this.p1.Take(transaction),
            arg2: this.p2.Take(transaction),
            arg3: this.p3.Take(transaction),
            arg4: this.p4.Take(transaction));
}

/// <inheritdoc />
internal sealed class MergeMaybesOutput<T1, T2, T3, T4, T5, TResult>(
    in Stream<T1> firstStream,
    in Stream<T2> secondStream,
    in Stream<T3> thirdStream,
    in Stream<T4> fourthStream,
    in Stream<T5> fifthStream,
    in Func<MaybeInternal<T1>, MaybeInternal<T2>, MaybeInternal<T3>, MaybeInternal<T4>, MaybeInternal<T5>, TResult> f)
    : MergeMaybesOutput<TResult>(
        KeepListenersAliveInternal.Combine(
            firstStream.KeepListenersAlive,
            secondStream.KeepListenersAlive,
            thirdStream.KeepListenersAlive,
            fourthStream.KeepListenersAlive,
            fifthStream.KeepListenersAlive))
{
    private readonly Func<
        MaybeInternal<T1>,
        MaybeInternal<T2>,
        MaybeInternal<T3>,
        MaybeInternal<T4>,
        MaybeInternal<T5>,
        TResult> f = f;

    private readonly InputCapture<T1> p1 = new();
    private readonly InputCapture<T2> p2 = new();
    private readonly InputCapture<T3> p3 = new();
    private readonly InputCapture<T4> p4 = new();
    private readonly InputCapture<T5> p5 = new();

    internal static Stream<TResult> Create(
        TransactionInternal transaction,
        Stream<T1> firstStream,
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Stream<T4> fourthStream,
        Stream<T5> fifthStream,
        Func<MaybeInternal<T1>, MaybeInternal<T2>, MaybeInternal<T3>, MaybeInternal<T4>, MaybeInternal<T5>, TResult> f)
    {
        MergeMaybesOutput<T1, T2, T3, T4, T5, TResult> merge =
            new(
                firstStream: firstStream,
                secondStream: secondStream,
                thirdStream: thirdStream,
                fourthStream: fourthStream,
                fifthStream: fifthStream,
                f: f);

        merge.Capture(inputStream: firstStream, transaction: transaction, capture: merge.p1);
        merge.Capture(inputStream: secondStream, transaction: transaction, capture: merge.p2);
        merge.Capture(inputStream: thirdStream, transaction: transaction, capture: merge.p3);
        merge.Capture(inputStream: fourthStream, transaction: transaction, capture: merge.p4);
        merge.Capture(inputStream: fifthStream, transaction: transaction, capture: merge.p5);

        return merge.Out;
    }

    private protected override TResult Combine(TransactionInternal transaction) =>
        this.f(
            arg1: this.p1.Take(transaction),
            arg2: this.p2.Take(transaction),
            arg3: this.p3.Take(transaction),
            arg4: this.p4.Take(transaction),
            arg5: this.p5.Take(transaction));
}

/// <inheritdoc />
internal sealed class MergeMaybesOutput<T1, T2, T3, T4, T5, T6, TResult>(
    in Stream<T1> firstStream,
    in Stream<T2> secondStream,
    in Stream<T3> thirdStream,
    in Stream<T4> fourthStream,
    in Stream<T5> fifthStream,
    in Stream<T6> sixthStream,
    in Func<
        MaybeInternal<T1>,
        MaybeInternal<T2>,
        MaybeInternal<T3>,
        MaybeInternal<T4>,
        MaybeInternal<T5>,
        MaybeInternal<T6>,
        TResult> f)
    : MergeMaybesOutput<TResult>(
        KeepListenersAliveInternal.Combine(
            firstStream.KeepListenersAlive,
            secondStream.KeepListenersAlive,
            thirdStream.KeepListenersAlive,
            fourthStream.KeepListenersAlive,
            fifthStream.KeepListenersAlive,
            sixthStream.KeepListenersAlive))
{
    private readonly Func<
        MaybeInternal<T1>,
        MaybeInternal<T2>,
        MaybeInternal<T3>,
        MaybeInternal<T4>,
        MaybeInternal<T5>,
        MaybeInternal<T6>,
        TResult> f = f;

    private readonly InputCapture<T1> p1 = new();
    private readonly InputCapture<T2> p2 = new();
    private readonly InputCapture<T3> p3 = new();
    private readonly InputCapture<T4> p4 = new();
    private readonly InputCapture<T5> p5 = new();
    private readonly InputCapture<T6> p6 = new();

    internal static Stream<TResult> Create(
        TransactionInternal transaction,
        Stream<T1> firstStream,
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Stream<T4> fourthStream,
        Stream<T5> fifthStream,
        Stream<T6> sixthStream,
        Func<
            MaybeInternal<T1>,
            MaybeInternal<T2>,
            MaybeInternal<T3>,
            MaybeInternal<T4>,
            MaybeInternal<T5>,
            MaybeInternal<T6>,
            TResult> f)
    {
        MergeMaybesOutput<T1, T2, T3, T4, T5, T6, TResult> merge =
            new(
                firstStream: firstStream,
                secondStream: secondStream,
                thirdStream: thirdStream,
                fourthStream: fourthStream,
                fifthStream: fifthStream,
                sixthStream: sixthStream,
                f: f);

        merge.Capture(inputStream: firstStream, transaction: transaction, capture: merge.p1);
        merge.Capture(inputStream: secondStream, transaction: transaction, capture: merge.p2);
        merge.Capture(inputStream: thirdStream, transaction: transaction, capture: merge.p3);
        merge.Capture(inputStream: fourthStream, transaction: transaction, capture: merge.p4);
        merge.Capture(inputStream: fifthStream, transaction: transaction, capture: merge.p5);
        merge.Capture(inputStream: sixthStream, transaction: transaction, capture: merge.p6);

        return merge.Out;
    }

    private protected override TResult Combine(TransactionInternal transaction) =>
        this.f(
            arg1: this.p1.Take(transaction),
            arg2: this.p2.Take(transaction),
            arg3: this.p3.Take(transaction),
            arg4: this.p4.Take(transaction),
            arg5: this.p5.Take(transaction),
            arg6: this.p6.Take(transaction));
}

/// <inheritdoc />
internal sealed class MergeMaybesOutput<T1, T2, T3, T4, T5, T6, T7, TResult>(
    in Stream<T1> firstStream,
    in Stream<T2> secondStream,
    in Stream<T3> thirdStream,
    in Stream<T4> fourthStream,
    in Stream<T5> fifthStream,
    in Stream<T6> sixthStream,
    in Stream<T7> seventhStream,
    in Func<
        MaybeInternal<T1>,
        MaybeInternal<T2>,
        MaybeInternal<T3>,
        MaybeInternal<T4>,
        MaybeInternal<T5>,
        MaybeInternal<T6>,
        MaybeInternal<T7>,
        TResult> f)
    : MergeMaybesOutput<TResult>(
        KeepListenersAliveInternal.Combine(
            firstStream.KeepListenersAlive,
            secondStream.KeepListenersAlive,
            thirdStream.KeepListenersAlive,
            fourthStream.KeepListenersAlive,
            fifthStream.KeepListenersAlive,
            sixthStream.KeepListenersAlive,
            seventhStream.KeepListenersAlive))
{
    private readonly Func<
        MaybeInternal<T1>,
        MaybeInternal<T2>,
        MaybeInternal<T3>,
        MaybeInternal<T4>,
        MaybeInternal<T5>,
        MaybeInternal<T6>,
        MaybeInternal<T7>,
        TResult> f = f;

    private readonly InputCapture<T1> p1 = new();
    private readonly InputCapture<T2> p2 = new();
    private readonly InputCapture<T3> p3 = new();
    private readonly InputCapture<T4> p4 = new();
    private readonly InputCapture<T5> p5 = new();
    private readonly InputCapture<T6> p6 = new();
    private readonly InputCapture<T7> p7 = new();

    internal static Stream<TResult> Create(
        TransactionInternal transaction,
        Stream<T1> firstStream,
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Stream<T4> fourthStream,
        Stream<T5> fifthStream,
        Stream<T6> sixthStream,
        Stream<T7> seventhStream,
        Func<
            MaybeInternal<T1>,
            MaybeInternal<T2>,
            MaybeInternal<T3>,
            MaybeInternal<T4>,
            MaybeInternal<T5>,
            MaybeInternal<T6>,
            MaybeInternal<T7>,
            TResult> f)
    {
        MergeMaybesOutput<T1, T2, T3, T4, T5, T6, T7, TResult> merge =
            new(
                firstStream: firstStream,
                secondStream: secondStream,
                thirdStream: thirdStream,
                fourthStream: fourthStream,
                fifthStream: fifthStream,
                sixthStream: sixthStream,
                seventhStream: seventhStream,
                f: f);

        merge.Capture(inputStream: firstStream, transaction: transaction, capture: merge.p1);
        merge.Capture(inputStream: secondStream, transaction: transaction, capture: merge.p2);
        merge.Capture(inputStream: thirdStream, transaction: transaction, capture: merge.p3);
        merge.Capture(inputStream: fourthStream, transaction: transaction, capture: merge.p4);
        merge.Capture(inputStream: fifthStream, transaction: transaction, capture: merge.p5);
        merge.Capture(inputStream: sixthStream, transaction: transaction, capture: merge.p6);
        merge.Capture(inputStream: seventhStream, transaction: transaction, capture: merge.p7);

        return merge.Out;
    }

    private protected override TResult Combine(TransactionInternal transaction) =>
        this.f(
            arg1: this.p1.Take(transaction),
            arg2: this.p2.Take(transaction),
            arg3: this.p3.Take(transaction),
            arg4: this.p4.Take(transaction),
            arg5: this.p5.Take(transaction),
            arg6: this.p6.Take(transaction),
            arg7: this.p7.Take(transaction));
}

/// <inheritdoc />
internal sealed class MergeMaybesOutput<T1, T2, T3, T4, T5, T6, T7, T8, TResult>(
    in Stream<T1> firstStream,
    in Stream<T2> secondStream,
    in Stream<T3> thirdStream,
    in Stream<T4> fourthStream,
    in Stream<T5> fifthStream,
    in Stream<T6> sixthStream,
    in Stream<T7> seventhStream,
    in Stream<T8> eighthStream,
    in Func<
        MaybeInternal<T1>,
        MaybeInternal<T2>,
        MaybeInternal<T3>,
        MaybeInternal<T4>,
        MaybeInternal<T5>,
        MaybeInternal<T6>,
        MaybeInternal<T7>,
        MaybeInternal<T8>,
        TResult> f)
    : MergeMaybesOutput<TResult>(
        KeepListenersAliveInternal.Combine(
            firstStream.KeepListenersAlive,
            secondStream.KeepListenersAlive,
            thirdStream.KeepListenersAlive,
            fourthStream.KeepListenersAlive,
            fifthStream.KeepListenersAlive,
            sixthStream.KeepListenersAlive,
            seventhStream.KeepListenersAlive,
            eighthStream.KeepListenersAlive))
{
    private readonly Func<
        MaybeInternal<T1>,
        MaybeInternal<T2>,
        MaybeInternal<T3>,
        MaybeInternal<T4>,
        MaybeInternal<T5>,
        MaybeInternal<T6>,
        MaybeInternal<T7>,
        MaybeInternal<T8>,
        TResult> f = f;

    private readonly InputCapture<T1> p1 = new();
    private readonly InputCapture<T2> p2 = new();
    private readonly InputCapture<T3> p3 = new();
    private readonly InputCapture<T4> p4 = new();
    private readonly InputCapture<T5> p5 = new();
    private readonly InputCapture<T6> p6 = new();
    private readonly InputCapture<T7> p7 = new();
    private readonly InputCapture<T8> p8 = new();

    internal static Stream<TResult> Create(
        TransactionInternal transaction,
        Stream<T1> firstStream,
        Stream<T2> secondStream,
        Stream<T3> thirdStream,
        Stream<T4> fourthStream,
        Stream<T5> fifthStream,
        Stream<T6> sixthStream,
        Stream<T7> seventhStream,
        Stream<T8> eighthStream,
        Func<
            MaybeInternal<T1>,
            MaybeInternal<T2>,
            MaybeInternal<T3>,
            MaybeInternal<T4>,
            MaybeInternal<T5>,
            MaybeInternal<T6>,
            MaybeInternal<T7>,
            MaybeInternal<T8>,
            TResult> f)
    {
        MergeMaybesOutput<T1, T2, T3, T4, T5, T6, T7, T8, TResult> merge =
            new(
                firstStream: firstStream,
                secondStream: secondStream,
                thirdStream: thirdStream,
                fourthStream: fourthStream,
                fifthStream: fifthStream,
                sixthStream: sixthStream,
                seventhStream: seventhStream,
                eighthStream: eighthStream,
                f: f);

        merge.Capture(inputStream: firstStream, transaction: transaction, capture: merge.p1);
        merge.Capture(inputStream: secondStream, transaction: transaction, capture: merge.p2);
        merge.Capture(inputStream: thirdStream, transaction: transaction, capture: merge.p3);
        merge.Capture(inputStream: fourthStream, transaction: transaction, capture: merge.p4);
        merge.Capture(inputStream: fifthStream, transaction: transaction, capture: merge.p5);
        merge.Capture(inputStream: sixthStream, transaction: transaction, capture: merge.p6);
        merge.Capture(inputStream: seventhStream, transaction: transaction, capture: merge.p7);
        merge.Capture(inputStream: eighthStream, transaction: transaction, capture: merge.p8);

        return merge.Out;
    }

    private protected override TResult Combine(TransactionInternal transaction) =>
        this.f(
            arg1: this.p1.Take(transaction),
            arg2: this.p2.Take(transaction),
            arg3: this.p3.Take(transaction),
            arg4: this.p4.Take(transaction),
            arg5: this.p5.Take(transaction),
            arg6: this.p6.Take(transaction),
            arg7: this.p7.Take(transaction),
            arg8: this.p8.Take(transaction));
}
