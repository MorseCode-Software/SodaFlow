using System;

namespace SodaFlow;

/// <summary>
///     The merge of two streams of different types through one node. It holds
///     the output stream and the two slots, and it is the gate through which each
///     input sends.
/// </summary>
/// <remarks>
///     <para>
///         This object holds the two slots in fields, and it is the gate. The
///         semantics are those of <see cref="MergeMaybesOutput{TResult}" />. Each
///         slot keeps the last value that its input sent in the transaction. The
///         gate reads the two slots one time at the end of the sends. A slot knows
///         the transaction that filled it, thus a slot that a transaction filled
///         and then discarded gives no value.
///     </para>
///     <para>
///         An arity of <see cref="MergeMaybesOutput{TResult}" /> keeps each slot in
///         the <see cref="InputCapture{T}" /> of its input, and it holds a reference
///         to each capture. Here, the slots are fields of this object, and the
///         action of each input holds only a reference to this object. The count
///         of objects is the same, and this merge is 16 bytes smaller: 967 bytes
///         against 983. A merge of two is the usual case, thus it uses this class,
///         as <see cref="MergeTwo{T}" /> does.
///     </para>
/// </remarks>
/// <typeparam name="T1">The type of the values of the first stream.</typeparam>
/// <typeparam name="T2">The type of the values of the second stream.</typeparam>
/// <typeparam name="TResult">The type of the values of the output stream.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
internal sealed class MergeTwoMaybes<T1, T2, TResult> : OnceGate
{
    private readonly Func<MaybeInternal<T1>, MaybeInternal<T2>, TResult> f;
    private readonly Stream<TResult> outStream;
    private CaptureSlot<T1> left;
    private CaptureSlot<T2> right;

    private MergeTwoMaybes(
        IKeepListenersAlive keepListenersAlive,
        Func<MaybeInternal<T1>, MaybeInternal<T2>, TResult> f)
    {
        this.f = f;

        this.outStream =
            new Stream<TResult>(keepListenersAlive: keepListenersAlive, node: new DemandStreamNode<TResult>());
    }

    internal override Node Node => this.outStream.Node;

    /// <summary>
    ///     Links <paramref name="firstStream" /> and <paramref name="secondStream" /> into a new
    ///     output stream and gives that stream.
    /// </summary>
    internal static Stream<TResult> Create(
        TransactionInternal transaction,
        Stream<T1> firstStream,
        Stream<T2> secondStream,
        Func<MaybeInternal<T1>, MaybeInternal<T2>, TResult> f)
    {
        MergeTwoMaybes<T1, T2, TResult> merge =
            new(
                keepListenersAlive: KeepListenersAliveInternal.Combine(
                    first: firstStream.KeepListenersAlive,
                    second: secondStream.KeepListenersAlive),
                f: f);

        IListenerInternal firstListener =
            firstStream.Listen(
                target: merge.Node,
                transaction: transaction,
                action: new Left(merge),
                suppressEarlierFirings: false);

        IListenerInternal secondListener =
            secondStream.Listen(
                target: merge.Node,
                transaction: transaction,
                action: new Right(merge),
                suppressEarlierFirings: false);

        return merge.outStream.UnsafeAttachListener(firstListener).UnsafeAttachListener(secondListener);
    }

    // The actions of the two inputs. See MergeTwo.Input.
    private sealed class Left(in MergeTwoMaybes<T1, T2, TResult> merge) : StreamAction<T1>
    {
        private readonly MergeTwoMaybes<T1, T2, TResult> merge = merge;

        public override void Fire(TransactionInternal transaction, T1 value) =>
            this.merge.SetLeft(transaction: transaction, a: value);
    }

    private sealed class Right(in MergeTwoMaybes<T1, T2, TResult> merge) : StreamAction<T2>
    {
        private readonly MergeTwoMaybes<T1, T2, TResult> merge = merge;

        public override void Fire(TransactionInternal transaction, T2 value) =>
            this.merge.SetRight(transaction: transaction, a: value);
    }

    private void SetLeft(TransactionInternal transaction, T1 a)
    {
        this.left.Set(transaction: transaction, value: a);
        this.Arrived(transaction);
    }

    private void SetRight(TransactionInternal transaction, T2 a)
    {
        this.right.Set(transaction: transaction, value: a);
        this.Arrived(transaction);
    }

    private protected override void Run(TransactionInternal transaction) =>
        this.outStream.Send(
            transaction: transaction,
            a: this.f(arg1: this.left.Take(transaction), arg2: this.right.Take(transaction)));
}
