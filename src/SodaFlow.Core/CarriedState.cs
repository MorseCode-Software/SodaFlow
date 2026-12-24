using System;

namespace SodaFlow;

// The state that Collect, Accum, and Calm move between the firings of a stream, with the actions
// that the transaction runs on it.
//
// Before, FRP primitives made this. A looped stream moved the state back, a behavior held the
// state, a snapshot read it, and one map served each output. That is four streams for Collect
// and two for Accum, to move one value between firings. Then, a method with local variables and
// closures did the same with one output stream. It allocated a delegate in each transaction that
// fired, because its commit captured the locals. This object holds the state as fields and is
// its own sample action and last action. Thus, a transaction that fires allocates nothing for
// the protocol.
//
// The behavior supplied two fields, and the division between them is important. A snapshot reads
// a behavior with SampleNoTransaction. Thus, each firing in a transaction saw the state from the
// start of that transaction, and the behavior committed the result of the last firing. One field
// with an update without a copy lets a later firing in the same transaction see an earlier one.
// That is a different fold, and the caller function f can find it.
//
// Failure shows the deferral. A transaction that throws discards its last queue. Thus, a firing
// in that transaction does not commit, and the state stays as it was before. This is the one
// difference from a commit without a copy.
// CalmTests.AFailedTransactionDoesNotCommitTheRememberedValue holds this behavior. All other
// tests pass with one of the two methods.
//
// The emit flag lets Calm use this. A Maybe result with a filter costs a second stream and a
// node in the rank graph. Calm exists to prevent that cost. A bool in a tuple that is already a
// struct costs one branch, and the processor predicts that branch.
internal sealed class CarriedState<T, TState, TReturn>(
    in Stream<TReturn> outStream,
    in LazySample<TState> initialState,
    in Func<T, TState, (bool Emit, TReturn ReturnValue, TState State)> f)
    : StreamAction<T>, ISampleAction, ILastAction
{
    private readonly Func<T, TState, (bool Emit, TReturn ReturnValue, TState State)> f = f;
    private readonly Stream<TReturn> outStream = outStream;

    // The state until the first commit is the initial sample, read at each firing. The sample
    // keeps its value, also when the transaction that forced it fails. Thus, this object keeps no
    // copy. A failure after the first commit cannot put the initial value back.
    //
    // The first commit sets the sample to null, because no code reads it after that commit. The
    // initial value can be a cell or a different part of the graph. Without this, the fold keeps
    // that part for its life.
    private LazySample<TState>? initialState = initialState;
    private TState? committed;
    private bool committedIsSet;
    private bool hasPending;
    private TState? pending;

    /// <inheritdoc />
    public override void Fire(TransactionInternal transaction, T a)
    {
        TState current = this.committedIsSet
            // ReSharper disable once NullableWarningSuppressionIsUsed - committed is set when committedIsSet is true.
            ? this.committed!
            // ReSharper disable once NullableWarningSuppressionIsUsed - initialState is set until committedIsSet is true.
            : this.initialState!.Force(transaction);

        (bool emit, TReturn returnValue, TState state) = this.f(arg1: a, arg2: current);

        if (!this.hasPending)
        {
            this.hasPending = true;
            transaction.Last(this);
        }

        this.pending = state;

        if (emit)
        {
            this.outStream.Send(transaction: transaction, a: returnValue);
        }
    }

    // SodaFlow forces the initial state in the sample phase of the construction transaction. The
    // behavior that this code replaced forced its lazy initial value in that phase, also when
    // nothing fired.
    void ISampleAction.Sample(TransactionInternal transaction)
    {
        if (!this.committedIsSet)
        {
            // ReSharper disable once NullableWarningSuppressionIsUsed - initialState is set until committedIsSet is true.
            this.initialState!.Force(transaction);
        }
    }

    // The first firing forces the initial state, which keeps its value through the failure.
    void ISampleAction.Discard(bool samplePhaseThrew)
    {
    }

    void ILastAction.Commit(TransactionInternal transaction)
    {
        this.committed = this.pending;
        this.committedIsSet = true;
        this.hasPending = false;
        this.initialState = null;
    }

    // A transaction that fails does not commit its state, and it must also clear hasPending.
    // Otherwise, no subsequent transaction queues the commit.
    void ILastAction.Discard(TransactionInternal transaction)
    {
        this.hasPending = false;
        this.pending = default;
    }
}
