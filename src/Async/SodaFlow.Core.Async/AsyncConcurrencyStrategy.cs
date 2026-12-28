using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using JetBrains.Annotations;

namespace SodaFlow.Async;

/// <summary>
///     Removes the type of the state of a strategy. Thus,
///     <see cref="AsyncMapExecutionManager{TInput,TResult,TStrategyInput}" /> can
///     hold a strategy with its state, and that class is not generic over the
///     state. That keeps TState out of each MapAsync signature. See
///     <see cref="StateManager{TInput,TState}" />, which is the only
///     implementation.
/// </summary>
internal interface IStateManager<TInput>
{
    /// <summary>
    ///     Makes the empty index of the queue for the strategy, or gives null where
    ///     the strategy makes none. See <see cref="AsyncTrackedIndex{TInput}" />.
    /// </summary>
    AsyncTrackedIndex<TInput>? CreateIndex();

    /// <summary>
    ///     Sends the call to
    ///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.Admit" /> with the
    ///     current state, and keeps the state that the call returns.
    /// </summary>
    IReadOnlyList<AsyncToStart<TInput>> Admit(
        AsyncQueuedItem<TInput> incoming,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked);

    /// <summary>
    ///     Sends the call to
    ///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.OnCompleted" /> with the
    ///     current state, and keeps the state that the call returns.
    /// </summary>
    AsyncCompletionDecision<TInput> OnCompleted(
        AsyncQueuedItem<TInput> item,
        AsyncCompletion completion,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked);

    /// <summary>
    ///     Sends the call to
    ///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.OnCanceled" /> with the
    ///     current state, and keeps the state that the call returns.
    /// </summary>
    IReadOnlyList<AsyncToStart<TInput>> OnCanceled(
        IReadOnlyList<AsyncQueuedItem<TInput>> canceled,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked);
}

/// <summary>
///     Holds a strategy instance with the <typeparamref name="TState" /> of a
///     single MapAsync call. See
///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.CreateStateManager" />.
///     Thus, the execution engine can call each method of a strategy, and does not
///     know <typeparamref name="TState" />.
/// </summary>
/// <remarks>
///     <para>
///         A strategy does not change its state. It returns the next state, and
///         this object keeps it for the next call. Each call runs in a
///         transaction, and a listener can make that transaction fail after the
///         call. Thus, this object registers with the transaction at the first
///         call in it. A commit keeps the new state, and a discard keeps the
///         state from before the transaction. The state then agrees with the
///         queue of the pipeline, which is a cell and does the same.
///     </para>
///     <para>
///         The state is not in a cell. A read of a cell gives the value from the
///         start of the transaction. Two calls can come in one transaction: a
///         result can fire the input stream, thus OnCompleted and Admit run one
///         after the other. The second call must get the state from the first.
///         The engine keeps its queue for that same cause. See
///         completedQueueAndOwner.
///     </para>
/// </remarks>
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
file sealed class StateManager<TInput, TState>(
    in AsyncConcurrencyStrategy<TInput, TState> strategy,
    in TState state)
    : IStateManager<TInput>, ILastAction
{
    private readonly AsyncConcurrencyStrategy<TInput, TState> strategy = strategy;

    // The state from the last transaction that committed. It is equal to `state` where no open
    // transaction called the strategy.
    private TState committed = state;

    private bool isRegistered;

    private TState state = state;

    public AsyncTrackedIndex<TInput>? CreateIndex() => this.strategy.CreateIndex();

    public IReadOnlyList<AsyncToStart<TInput>> Admit(
        AsyncQueuedItem<TInput> incoming,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked)
    {
        AsyncStrategyStep<TInput, TState> step =
            this.strategy.Admit(state: this.state, incoming: incoming, tracked: tracked)
            ?? throw new InvalidOperationException("Admit returned null.");

        this.Keep(step.State);

        return step.Start;
    }

    public AsyncCompletionDecision<TInput> OnCompleted(
        AsyncQueuedItem<TInput> item,
        AsyncCompletion completion,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked)
    {
        AsyncStrategyResult<TInput, TState> result =
            this.strategy.OnCompleted(
                state: this.state,
                item: item,
                completion: completion,
                tracked: tracked)
            ?? throw new InvalidOperationException("OnCompleted returned null.");

        this.Keep(result.State);

        return new AsyncCompletionDecision<TInput>(publish: result.Publish, next: result.Next);
    }

    public IReadOnlyList<AsyncToStart<TInput>> OnCanceled(
        IReadOnlyList<AsyncQueuedItem<TInput>> canceled,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked)
    {
        AsyncStrategyStep<TInput, TState> step =
            this.strategy.OnCanceled(state: this.state, canceled: canceled, tracked: tracked)
            ?? throw new InvalidOperationException("OnCanceled returned null.");

        this.Keep(step.State);

        return step.Start;
    }

    void ILastAction.Commit(TransactionInternal transaction)
    {
        this.committed = this.state;
        this.isRegistered = false;
    }

    void ILastAction.Discard(TransactionInternal transaction)
    {
        this.state = this.committed;
        this.isRegistered = false;
    }

    // The engine calls a strategy only in a transaction. See AsyncMapExecutionManager.
    private void Keep(TState next)
    {
        if (!this.isRegistered)
        {
            this.isRegistered = true;
            TransactionInternal.CurrentTransaction().Last(this);
        }

        this.state = next;
    }
}

/// <summary>
///     The answer of a strategy for a new value, or for a cancellation. It holds
///     the state of the strategy after the call and the items to start. It has no
///     publish decision, because an admission and a cancellation publish nothing. See
///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.Admit" /> and
///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.OnCanceled" />.
/// </summary>
[PublicAPI]
public sealed class AsyncStrategyStep<TInput, TState>
{
    /// <summary>Builds the answer of a strategy from its next state and the items to start.</summary>
    /// <param name="state">
    ///     The state of the strategy after this call. The pipeline gives it to the
    ///     next call. Give the state that this call got where nothing changes.
    /// </param>
    /// <param name="start">
    ///     Tracked items to start now, or to promote now. Give
    ///     <see cref="AsyncToStart{TInput}.None" /> for no items.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="start" /> is null.</exception>
    public AsyncStrategyStep(TState state, IReadOnlyList<AsyncToStart<TInput>> start)
    {
        // A custom strategy makes this object. A null here fails in the engine, and the
        // message there names nothing that the author of that strategy can act on.
        this.State = state;
        this.Start = start ?? throw new ArgumentNullException(nameof(start));
    }

    /// <summary>The state of the strategy after this call.</summary>
    public TState State { get; }

    /// <summary>
    ///     Tracked items to start now, or to promote now, because of this
    ///     decision.
    /// </summary>
    public IReadOnlyList<AsyncToStart<TInput>> Start { get; }
}

/// <summary>
///     The answer of a strategy for one end that can send. It holds the state of
///     the strategy after the call, the publish decision for that outcome, and the
///     items to start next. A cancellation has no such answer, because it
///     publishes nothing. See
///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.OnCanceled" />, which
///     gives an <see cref="AsyncStrategyStep{TInput,TState}" />.
/// </summary>
[PublicAPI]
public sealed class AsyncStrategyResult<TInput, TState>
{
    /// <summary>Builds the answer of a strategy from its next state and its two decisions.</summary>
    /// <param name="state">
    ///     The state of the strategy after this call. The pipeline gives it to the
    ///     next call. Give the state that this call got where nothing changes.
    /// </param>
    /// <param name="publish">
    ///     True when the pipeline sends the outcome that ended now to the results or
    ///     to the errors. False is the same as a cancellation for a caller: the
    ///     pipeline sends nothing for that item.
    /// </param>
    /// <param name="next">
    ///     Tracked items to start now, or to promote now. Give
    ///     <see cref="AsyncToStart{TInput}.None" /> for no items.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="next" /> is null.</exception>
    public AsyncStrategyResult(TState state, bool publish, IReadOnlyList<AsyncToStart<TInput>> next)
    {
        // A custom strategy makes this object. A null here fails in the engine, and the
        // message there names nothing that the author of that strategy can act on.
        this.State = state;
        this.Publish = publish;
        this.Next = next ?? throw new ArgumentNullException(nameof(next));
    }

    /// <summary>The state of the strategy after this call.</summary>
    public TState State { get; }

    /// <summary>True when the pipeline sends the outcome that ended now.</summary>
    public bool Publish { get; }

    /// <summary>
    ///     Tracked items to start now, or to promote now, because of this
    ///     decision.
    /// </summary>
    public IReadOnlyList<AsyncToStart<TInput>> Next { get; }
}

/// <summary>
///     The face of a strategy that is not generic over <c>TState</c>. It is the
///     type that a MapAsync call accepts. Code out of this library cannot subclass
///     it directly. To write a custom strategy, subclass
///     <see cref="AsyncConcurrencyStrategy{TInput,TState}" />.
/// </summary>
[PublicAPI]
// This type keeps the TState of a strategy out of each MapAsync signature. A caller and the
// execution engine see only this type, and never AsyncConcurrencyStrategy<TInput, TState>. The
// internal constructor prevents an external subclass.
// ReSharper disable once InheritdocConsiderUsage
public abstract class AsyncConcurrencyStrategyBase<TInput>
{
    internal AsyncConcurrencyStrategyBase()
    {
    }

    /// <summary>
    ///     Makes the <see cref="IStateManager{TInput}" /> for one
    ///     MapAsync call. See
    ///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.CreateState" />.
    /// </summary>
    internal abstract IStateManager<TInput> CreateStateManager();
}

/// <summary>
///     The base class of a MapAsync scheduling strategy, which is the admission
///     and the sequence of a stream of async requests. A strategy answers two
///     questions, and each answer is data.
///     <see cref="Admit" /> answers "which items start now for this new tracked
///     value?" and <see cref="OnCompleted" /> answers "which items start next for
///     this outcome, and does the pipeline publish it?". A strategy answers only
///     from a <typeparamref name="TState" /> that it gets with each call, and each
///     answer gives the state for the next call. A strategy does not change the
///     state that it gets, and a strategy instance holds no state of its own.
///     <see cref="CreateState" /> makes the first state for each MapAsync call.
///     Thus, more than one MapAsync call can use the same strategy instance
///     safely, at the same time. The execution engine of a MapAsync call holds
///     the <typeparamref name="TState" /> of each call. It is the only code that
///     gives that state back to the strategy. <see cref="Admit" /> and
///     <see cref="OnCompleted" /> cannot use the result sink, the error sink, or a
///     Task, and cannot start a Task. The two methods give a description of the
///     necessary operations, and the execution engine does them. The one
///     imperative operation is
///     <see cref="AsyncQueuedItem{TInput}.Cancel" />, which cancels
///     an item that the strategy controls. It publishes nothing and starts
///     nothing. It goes to the cancellation path of an external cancelAll stream,
///     thus the item ends through <see cref="OnCanceled" /> as each other
///     canceled item does. The identity of an item at its end is the item that
///     the strategy got in <see cref="Admit" />. There is no second handle. Keep
///     the item in <typeparamref name="TState" /> to identify it again after this.
///     <para>
///         The state follows the transactions of the pipeline. Each method runs in
///         a transaction, and a listener can make that transaction fail after the
///         call. The pipeline then discards the state that the call returned, with
///         its edit of the queue. The next call gets the state from before that
///         transaction. This holds for a state that is a value. A strategy
///         that changes an object in its state, and returns that same object,
///         keeps the change after a failure.
///     </para>
/// </summary>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public abstract class AsyncConcurrencyStrategy<TInput, TState>
    : AsyncConcurrencyStrategyBase<TInput>
{
    internal override IStateManager<TInput> CreateStateManager() =>
        new StateManager<TInput, TState>(strategy: this, state: this.CreateState());

    // The first state, for AsyncStrategyTesting. CreateState is protected, thus that class cannot
    // call it.
    internal TState CreateFirstState() => this.CreateState();

    // The index of the queue that a strategy of the library keeps, for each MapAsync call. A
    // custom strategy cannot override this, thus it gets null. See AsyncTrackedIndex.
    internal virtual AsyncTrackedIndex<TInput>? CreateIndex() => null;

    /// <summary>
    ///     Makes the first scheduling state of one MapAsync call. The engine calls this
    ///     one time for each call. Thus, two pipelines with the same strategy instance never read the state of
    ///     the other, also when the two run at the same time.
    /// </summary>
    protected abstract TState CreateState();

    /// <summary>
    ///     Gives the items to start now for a new admitted value, and the state of
    ///     the strategy after that admission. The pipeline tracks that value with the
    ///     Queued status. See
    ///     <see cref="AsyncQueuedItem{TInput}" />. The engine always
    ///     calls this in a SodaFlow transaction, thus one call at a time reads the
    ///     state. Return an
    ///     <see cref="AsyncToStart{TInput}" /> with
    ///     <paramref name="incoming" /> to start it immediately. Without that, the
    ///     item keeps the Queued status. To start a Queued item after this, keep
    ///     <paramref name="incoming" /> in the state that this call returns, and not
    ///     only its Value. That keeps its identity and its cancellation during the
    ///     wait, and it is the value that <see cref="OnCompleted" /> gives back.
    ///     <paramref name="tracked" /> gives the same items, thus a strategy that
    ///     reads only the queue of the pipeline can keep no queue of its own.
    ///     <para>
    ///         A cancel from this call waits for the commit of its transaction. See
    ///         <see cref="AsyncQueuedItem{TInput}.Cancel" />.
    ///     </para>
    /// </summary>
    /// <param name="state">
    ///     The scheduling state of this MapAsync call, as the last call returned it.
    ///     Do not change it. Return the next state.
    /// </param>
    /// <param name="incoming">The value that the pipeline admits now.</param>
    /// <param name="tracked">
    ///     Each item that the pipeline tracks, Queued or Running, in the sequence of
    ///     their admissions. It does not hold <paramref name="incoming" />, which the
    ///     pipeline adds after this call. It holds each other item that the pipeline
    ///     tracks at this moment, with the status that item has now. An earlier edit
    ///     of this same transaction is in it. For example, an item that ended in this
    ///     transaction is gone, and an item that <see cref="OnCompleted" /> started in
    ///     this transaction is Running. This list does not change while this method
    ///     runs.
    /// </param>
    /// <returns>The state for the next call, and the tracked items to start now.</returns>
    protected internal abstract AsyncStrategyStep<TInput, TState> Admit(
        TState state,
        AsyncQueuedItem<TInput> incoming,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked);

    /// <summary>
    ///     Gives three answers for one item whose operation returned or threw. The
    ///     answers are the state of the strategy after that end, the publish decision
    ///     for that outcome, and the tracked items to start. For
    ///     example, the next Queued item can start because of that end. The engine
    ///     always calls this in a SodaFlow transaction, as it calls
    ///     <see cref="Admit" />. Each <see cref="AsyncToStart{TInput}" />
    ///     from this method must contain an
    ///     <see cref="AsyncQueuedItem{TInput}" /> from a previous
    ///     <see cref="Admit" /> call. There is no path for a value with no admission.
    ///     <para>
    ///         One item, and never two. A stream carries one value for each
    ///         transaction, thus a transaction holds one such end at the most. A
    ///         cancellation is the one end that comes in a group, and it goes to
    ///         <see cref="OnCanceled" />.
    ///     </para>
    ///     <para>
    ///         The engine can call this method more than one time for one item. A
    ///         listener that throws in the transaction of the first call makes that
    ///         transaction fail. The engine then ends the item again in a new
    ///         transaction, and publishes nothing from that second call. The decision
    ///         and the state of the first call go with that transaction. Thus, the
    ///         second call gets the state that the first call got, and a strategy that
    ///         reads only its arguments gives the same answer.
    ///     </para>
    ///     <para>
    ///         Where the second transaction fails also, the engine ends the item again
    ///         after each subsequent transaction of the pipeline, until one commits.
    ///         Each of these calls publishes nothing, and gets the state that the last
    ///         call in a committed transaction returned. After a disposal, the engine
    ///         tries one more time.
    ///     </para>
    /// </summary>
    /// <param name="state">
    ///     The scheduling state of this MapAsync call, as the last call returned it.
    ///     Do not change it. Return the next state.
    /// </param>
    /// <param name="item">
    ///     The item that ended. It is the instance that this strategy got for that
    ///     value in <see cref="Admit" />. It is the same instance, thus
    ///     ReferenceEquals against an item in <paramref name="state" /> tells you if
    ///     that item is the current run.
    /// </param>
    /// <param name="completion">
    ///     How the operation ended: it returned, or it threw. A cancellation is not
    ///     one of these ends. See <see cref="OnCanceled" />.
    /// </param>
    /// <param name="tracked">
    ///     Each item that the pipeline tracks, Queued or Running, in the sequence of
    ///     their admissions. It holds no <paramref name="item" />: the pipeline
    ///     removes that item before this call. Thus, a strategy can select the first
    ///     Queued item with no test against it. It holds each other item that the
    ///     pipeline tracks at this moment, with the status that item has now, and an
    ///     earlier edit of this same transaction is in it. An item that this decision
    ///     starts is Queued in it, and not Running. This list does not change while
    ///     this method runs.
    /// </param>
    protected internal abstract AsyncStrategyResult<TInput, TState> OnCompleted(
        TState state,
        AsyncQueuedItem<TInput> item,
        AsyncCompletion completion,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked);

    /// <summary>
    ///     Gives the tracked items to start because a cancellation ended one item or
    ///     more, and the state of the strategy after it. There is no publish decision
    ///     here: a canceled item sends nothing to
    ///     the results and nothing to the errors. A cancellation is always an expected
    ///     end with no message. Its source is external code, a strategy that replaces
    ///     its own previous run, or a Queued item that a cancellation removes before
    ///     its turn.
    ///     <para>
    ///         The engine calls this one time for the cancellations of one
    ///         transaction. One send of a cancellation stream can end each Queued item
    ///         and each Running item whose operation observes its token, all at one
    ///         instant. One call gives one decision over the queue that holds no item
    ///         of those ends. Thus, a strategy does not start an item that is about to
    ///         end.
    ///     </para>
    ///     <para>
    ///         A strategy that holds its current run in its state returns a state
    ///         with no such item here. Otherwise, the last value stays in memory
    ///         after the pipeline becomes empty.
    ///     </para>
    ///     <para>
    ///         The engine can call this method more than one time for the same items,
    ///         for the causes that <see cref="OnCompleted" /> gives.
    ///     </para>
    /// </summary>
    /// <param name="state">
    ///     The scheduling state of this MapAsync call, as the last call returned it.
    ///     Do not change it. Return the next state.
    /// </param>
    /// <param name="canceled">
    ///     Each item that a cancellation ended now, in the sequence of their
    ///     admissions. Each one is the instance that this strategy got in
    ///     <see cref="Admit" />.
    /// </param>
    /// <param name="tracked">
    ///     The queue of this pipeline, in the sequence of the admissions. It holds no
    ///     item of <paramref name="canceled" />: the pipeline removes each of those
    ///     before this call. The other rules of the <see cref="OnCompleted" /> list
    ///     hold here also.
    /// </param>
    /// <returns>
    ///     The state for the next call, and the tracked items to start now, or to
    ///     promote now. Give <see cref="AsyncToStart{TInput}.None" />
    ///     for no items.
    /// </returns>
    protected internal abstract AsyncStrategyStep<TInput, TState> OnCanceled(
        TState state,
        IReadOnlyList<AsyncQueuedItem<TInput>> canceled,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked);
}

/// <summary>
///     The container of the strategies in the library: Parallel, Queue,
///     QueuePerGroup, and SwitchLatest. Each one uses only the schedule, and not
///     the <c>TInput</c> or the <c>TResult</c> of the call. Thus, each one is
///     generic over a <c>TUnit</c> from the caller. QueuePerGroup is generic over
///     the input type also, because it calculates a group key from the input. No
///     strategy has one fixed type for a value that it does not use. Thus, one
///     shared implementation of the schedule serves each language wrapper, and
///     each wrapper gives the type that is natural for it as <c>TUnit</c>. The C#
///     wrapper gives <c>SodaFlow.Functional.Unit</c>, and the F# wrapper gives its
///     own <c>unit</c>. The alternatives are a public type in Core, which is not
///     possible because Core has no dependency on SodaFlow.Functional, or the same
///     logic in each wrapper.
///     This class is internal and not public. Each method here is generic, thus
///     the class does not be. An internal class lets each language wrapper build
///     its own public interface with its own types above it, and does not show
///     this generic surface. The wrappers are SodaFlow.Async and
///     SodaFlow.FSharp.Async, and the two are friend assemblies through IVT.
///     The name is different from
///     <see cref="AsyncConcurrencyStrategy{TInput,TState}" />, and this class is
///     not a subclass of that class. F# does not always resolve a bare type name
///     across two generic arities of the same name, also with a full
///     qualification. The short hierarchy in the C# wrapper has the same name and
///     is correct, because a type in the consuming assembly has priority above a
///     type of the same name from a reference. The F# wrapper has no type of its
///     own for that priority. Thus, this class keeps a name that is not ambiguous,
///     and does not overload "AsyncConcurrencyStrategy" by arity. The nested
///     strategies below never have that ambiguity, because they always name
///     <see cref="AsyncConcurrencyStrategy{TInput,TState}" /> with its three type
///     arguments, and that gives the arity at each other use of the name.
/// </summary>
internal static class AsyncConcurrencyStrategyFactory
{
    /// <summary>
    ///     Each send starts its own operation immediately. The results come in the
    ///     sequence of their ends.
    /// </summary>
    /// <typeparam name="TUnit">
    ///     The type of the calling wrapper for a value that this strategy does not
    ///     use. It replaces the input type and the result type. The C# wrapper gives
    ///     <c>SodaFlow.Functional.Unit</c>, and the F# wrapper gives its own
    ///     <c>unit</c>. This strategy never reads a value of it.
    /// </typeparam>
    /// <param name="unitValue">
    ///     The one value of <typeparamref name="TUnit" />. It is the state of this
    ///     strategy for each call, and no code reads it.
    /// </param>
    /// <returns>A strategy instance with no state, for use by more than one call.</returns>
    internal static AsyncConcurrencyStrategyBase<TUnit> Parallel<TUnit>(TUnit unitValue) =>
        new ParallelStrategy<TUnit>(unitValue);

    /// <summary>
    ///     One operation or no operation runs at a time. A subsequent send goes to the
    ///     queue, and the queue runs in sequence.
    /// </summary>
    /// <typeparam name="TUnit">
    ///     The type of the calling wrapper for a value that this strategy does not
    ///     use. See <see cref="Parallel{TUnit}" />.
    /// </typeparam>
    /// <returns>A strategy instance with no state, for use by more than one call.</returns>
    internal static AsyncConcurrencyStrategyBase<TUnit> Queue<TUnit>() => QueueStrategy<TUnit>.Instance;

    /// <summary>
    ///     Builds a strategy with one queue for each group.
    ///     <paramref name="getGroup" /> puts each input in a group. In one group, a
    ///     subsequent send goes behind the sends before it, as <see cref="Queue" />
    ///     does. Two different groups do not wait for each other.
    /// </summary>
    /// <typeparam name="TUnit">
    ///     The type of the calling wrapper for a value that this strategy does not
    ///     use. It replaces the result type only, because this strategy uses its input
    ///     to calculate a group key. See <see cref="Parallel{TUnit}" />.
    /// </typeparam>
    /// <typeparam name="TInput">The input type of <paramref name="getGroup" />.</typeparam>
    /// <typeparam name="TGroup">The type of the group key.</typeparam>
    /// <param name="getGroup">
    ///     Calculates the group key of an input value. It must give the same key
    ///     each time for the same input value. The strategy can call it more than
    ///     once for a value, or use the key from an earlier call.
    /// </param>
    /// <param name="groupComparer">
    ///     An optional equality comparer for the group keys. The default is
    ///     <see cref="EqualityComparer{TGroup}.Default" />.
    /// </param>
    /// <returns>A strategy instance with no state, for use by more than one call.</returns>
    internal static AsyncConcurrencyStrategyBase<TInput> QueuePerGroup<TUnit, TInput, TGroup>(
        Func<TInput, TGroup> getGroup,
        IEqualityComparer<TGroup>? groupComparer = null)
        where TGroup : notnull =>
        new QueuePerGroupStrategy<TUnit, TInput, TGroup>(getGroup: getGroup, groupComparer: groupComparer);

    /// <summary>A new send cancels the operation that runs and replaces it.</summary>
    /// <typeparam name="TUnit">
    ///     The type of the calling wrapper for a value that this strategy does not
    ///     use. See <see cref="Parallel{TUnit}" />.
    /// </typeparam>
    /// <returns>A strategy instance with no state, for use by more than one call.</returns>
    internal static AsyncConcurrencyStrategyBase<TUnit> SwitchLatest<TUnit>() => SwitchLatestStrategy<TUnit>.Instance;

    private sealed class ParallelStrategy<TUnit>(in TUnit unitValue)
        : AsyncConcurrencyStrategy<TUnit, TUnit>
    {
        private readonly TUnit unitValue = unitValue;

        protected override TUnit CreateState() => this.unitValue;

        protected internal override AsyncStrategyStep<TUnit, TUnit> Admit(
            TUnit state,
            AsyncQueuedItem<TUnit> incoming,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(state: state, start: [new AsyncToStart<TUnit>(incoming)]);

        protected internal override AsyncStrategyResult<TUnit, TUnit> OnCompleted(
            TUnit state,
            AsyncQueuedItem<TUnit> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(state: state, publish: true, next: AsyncToStart<TUnit>.None);

        // Each item starts at its admission, thus a cancellation frees nothing to start.
        protected internal override AsyncStrategyStep<TUnit, TUnit> OnCanceled(
            TUnit state,
            IReadOnlyList<AsyncQueuedItem<TUnit>> canceled,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(state: state, start: AsyncToStart<TUnit>.None);
    }

    private sealed class QueueStrategy<TUnit>
        : AsyncConcurrencyStrategy<TUnit, object?>
    {
        internal static readonly QueueStrategy<TUnit> Instance = new();

        private QueueStrategy()
        {
        }

        // This strategy holds no state of its own. The queue that it reads is the queue of the
        // pipeline, which keeps each item that no code started in the sequence of the admissions.
        protected override object? CreateState() => null;

        protected internal override AsyncStrategyStep<TUnit, object?> Admit(
            object? state,
            AsyncQueuedItem<TUnit> incoming,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(
                state: state,
                start: IsBusy(tracked)

                    // The item keeps the Queued status, and a cancellation can remove it during
                    // the wait. The pipeline holds it, thus this strategy does not.
                    ? AsyncToStart<TUnit>.None
                    : [new AsyncToStart<TUnit>(incoming)]);

        protected internal override AsyncStrategyResult<TUnit, object?> OnCompleted(
            object? state,
            AsyncQueuedItem<TUnit> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(state: state, publish: true, next: StartOne(tracked));

        protected internal override AsyncStrategyStep<TUnit, object?> OnCanceled(
            object? state,
            IReadOnlyList<AsyncQueuedItem<TUnit>> canceled,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(state: state, start: StartOne(tracked));

        // One item starts, whatever the count of the ends. A cancellation can end the item that
        // runs and some items that wait, and one item runs at a time.
        //
        // `tracked` holds no item that ended, thus the test for the next item takes the first
        // Queued item. The sequence of `tracked` is the sequence of the admissions.
        private static IReadOnlyList<AsyncToStart<TUnit>> StartOne(IReadOnlyList<AsyncTrackedItem<TUnit>> tracked)
        {
            AsyncTrackedItem<TUnit>? next = IsBusy(tracked) ? null : FirstQueued(tracked);

            return next is null
                ? AsyncToStart<TUnit>.None
                : [new AsyncToStart<TUnit>(next.Item)];
        }

        private static bool IsBusy(IReadOnlyList<AsyncTrackedItem<TUnit>> tracked)
        {
            // The queue of the pipeline counts its Running items. A list from a test has no count,
            // thus the loop below reads it.
            if (tracked is IAsyncTrackedQueue<TUnit> queue)
            {
                return queue.HasRunning;
            }

            // An indexed loop, and not Any: the Running item is the oldest item of the pipeline, thus
            // it is at the start of the list.
            // ReSharper disable once LoopCanBeConvertedToQuery - Done for performance reasons.
            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < tracked.Count; i++)
            {
                if (tracked[i].Status == AsyncItemStatus.Running)
                {
                    return true;
                }
            }

            return false;
        }

        private static AsyncTrackedItem<TUnit>? FirstQueued(IReadOnlyList<AsyncTrackedItem<TUnit>> tracked)
        {
            if (tracked is IAsyncTrackedQueue<TUnit> queue)
            {
                return queue.FirstQueued;
            }

            // ReSharper disable once LoopCanBeConvertedToQuery - Done for performance reasons.
            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < tracked.Count; i++)
            {
                if (tracked[i].Status == AsyncItemStatus.Queued)
                {
                    return tracked[i];
                }
            }

            return null;
        }
    }

    /// <summary>
    ///     One queue for each group, in the style of
    ///     <see cref="QueueStrategy{TUnit}" />. Each queue operates independently. A
    ///     group selector puts each input in a group.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class QueuePerGroupStrategy<TUnit, TInput, TGroup>(
        in Func<TInput, TGroup> getGroup,
        in IEqualityComparer<TGroup>? groupComparer)
        : AsyncConcurrencyStrategy<TInput, QueuePerGroupStrategy<TUnit, TInput, TGroup>.State>
        where TGroup : notnull
    {
        private readonly Func<TInput, TGroup> getGroup = getGroup;
        private readonly IEqualityComparer<TGroup>? groupComparer = groupComparer;

        protected override State CreateState() => new(this.groupComparer);

        // The pipeline keeps this index with its queue. Thus, a decision reads the Running count
        // and the first Queued item of one group, and does not walk the queue. A list from a test
        // has no index, and the walks below read it.
        internal override AsyncTrackedIndex<TInput> CreateIndex() =>
            new GroupIndex(owner: this, comparer: this.groupComparer ?? EqualityComparer<TGroup>.Default);

        protected internal override AsyncStrategyStep<TInput, State> Admit(
            State state,
            AsyncQueuedItem<TInput> incoming,
            IReadOnlyList<AsyncTrackedItem<TInput>> tracked)
        {
            GroupIndex? index = this.IndexOf(tracked);
            TGroup group = this.GroupOf(incoming);

            return new AsyncStrategyStep<TInput, State>(
                state: state,
                start: index?.IsBusy(group) ?? this.IsBusy(tracked: tracked, state: state, group: group)

                    // The item keeps the Queued status, and a cancellation can remove it during
                    // the wait. The pipeline holds it, thus this strategy does not.
                    ? AsyncToStart<TInput>.None
                    : [new AsyncToStart<TInput>(incoming)]);
        }

        protected internal override AsyncStrategyResult<TInput, State> OnCompleted(
            State state,
            AsyncQueuedItem<TInput> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<TInput>> tracked)
        {
            GroupIndex? index = this.IndexOf(tracked);
            TGroup group = this.GroupOf(item);

            if (index?.IsBusy(group) ?? this.IsBusy(tracked: tracked, state: state, group: group))
            {
                return new AsyncStrategyResult<TInput, State>(
                    state: state,
                    publish: true,
                    next: AsyncToStart<TInput>.None);
            }

            // `tracked` holds no item that ended, thus this takes the first Queued item of the
            // group. The sequence of `tracked` is the sequence of the admissions, and a different
            // group between two items of this group does not change that sequence.
            AsyncQueuedItem<TInput>? first =
                index != null
                    ? index.FirstQueued(group)
                    : this.FirstQueued(tracked: tracked, state: state, group: group)?.Item;

            return new AsyncStrategyResult<TInput, State>(
                state: state,
                publish: true,
                next: first is null
                    ? AsyncToStart<TInput>.None
                    : [new AsyncToStart<TInput>(first)]);
        }

        protected internal override AsyncStrategyStep<TInput, State> OnCanceled(
            State state,
            IReadOnlyList<AsyncQueuedItem<TInput>> canceled,
            IReadOnlyList<AsyncTrackedItem<TInput>> tracked)
        {
            // One item starts for each group of the canceled items that becomes free. With no
            // tracked item, no item can start.
            if (tracked.Count == 0)
            {
                return new AsyncStrategyStep<TInput, State>(state: state, start: AsyncToStart<TInput>.None);
            }

            if (this.IndexOf(tracked) is { } groupIndex)
            {
                return new AsyncStrategyStep<TInput, State>(
                    state: state,
                    start: this.StartTheFreeGroups(
                        canceled: canceled,
                        index: groupIndex,
                        comparer: state.GroupComparer));
            }

            // Each group of the canceled items, one time each, in the sequence of the canceled
            // items. The starts keep that sequence.
            GroupScans scans = new(capacity: canceled.Count, comparer: state.GroupComparer);

            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < canceled.Count; i++)
            {
                scans.Add(this.GroupOf(canceled[i]));
            }

            // One walk of the queue finds, for each of these groups, a running item and the first
            // item that waits. Before, each canceled item walked the queue two times. Each running
            // item gives its group, because a running item makes its group busy. An item that
            // waits gives its group only while a group has no answer. A busy group is a final
            // answer, thus the walk stops when each group is busy.
            int open = scans.Count;
            int free = scans.Count;

            for (int i = 0; i < tracked.Count && free > 0; i++)
            {
                AsyncTrackedItem<TInput> item = tracked[i];
                bool running = item.Status == AsyncItemStatus.Running;

                if (!running && (open == 0 || item.Status != AsyncItemStatus.Queued))
                {
                    continue;
                }

                int index = scans.IndexOf(this.GroupOf(item.Item));

                if (index < 0)
                {
                    continue;
                }

                ref GroupScan scan = ref scans[index];
                bool answered = scan.Busy || scan.First is not null;

                if (running)
                {
                    if (!scan.Busy)
                    {
                        scan.Busy = true;
                        free--;
                    }
                }
                else if (scan.First is null)
                {
                    scan.First = item;
                }

                if (!answered)
                {
                    open--;
                }
            }

            List<AsyncToStart<TInput>>? next = null;

            for (int i = 0; i < scans.Count; i++)
            {
                if (scans[i] is { Busy: false, First: { } first })
                {
                    (next ??= []).Add(new AsyncToStart<TInput>(first.Item));
                }
            }

            return new AsyncStrategyStep<TInput, State>(state: state, start: next ?? AsyncToStart<TInput>.None);
        }

        // The index of the pipeline, where `tracked` is the queue of a pipeline of this strategy.
        private GroupIndex? IndexOf(IEnumerable<AsyncTrackedItem<TInput>> tracked) =>
            tracked is IAsyncTrackedQueue<TInput> { Index: GroupIndex index }
            && ReferenceEquals(objA: index.Owner, objB: this)
                ? index
                : null;

        // The group of an item. An item that a long queue admitted has its group as its key, thus
        // this does not call getGroup again. Other items have no key.
        private TGroup GroupOf(AsyncQueuedItem<TInput> item) =>
            item.IndexKey is TGroup key ? key : this.getGroup(item.Value);

        // Each group of the canceled items, one time each, in the sequence of the canceled items.
        // A group with no Running item starts its first Queued item. The starts keep that sequence.
        private IReadOnlyList<AsyncToStart<TInput>> StartTheFreeGroups(
            IReadOnlyList<AsyncQueuedItem<TInput>> canceled,
            GroupIndex index,
            IEqualityComparer<TGroup> comparer)
        {
            GroupScans seen = new(capacity: canceled.Count, comparer: comparer);
            List<AsyncToStart<TInput>>? next = null;

            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < canceled.Count; i++)
            {
                TGroup group = this.GroupOf(canceled[i]);

                if (seen.IndexOf(group) >= 0)
                {
                    continue;
                }

                seen.Add(group);

                if (!index.IsBusy(group) && index.FirstQueued(group) is { } first)
                {
                    (next ??= []).Add(new AsyncToStart<TInput>(first));
                }
            }

            return next ?? AsyncToStart<TInput>.None;
        }

        private bool IsBusy(IReadOnlyList<AsyncTrackedItem<TInput>> tracked, State state, TGroup group)
        {
            // ReSharper disable once LoopCanBeConvertedToQuery - Done for performance reasons.
            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < tracked.Count; i++)
            {
                if (tracked[i].Status == AsyncItemStatus.Running
                    && state.GroupComparer.Equals(x: this.GroupOf(tracked[i].Item), y: group))
                {
                    return true;
                }
            }

            return false;
        }

        private AsyncTrackedItem<TInput>? FirstQueued(
            IReadOnlyList<AsyncTrackedItem<TInput>> tracked,
            State state,
            TGroup group)
        {
            // ReSharper disable once LoopCanBeConvertedToQuery - Done for performance reasons.
            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < tracked.Count; i++)
            {
                if (tracked[i].Status == AsyncItemStatus.Queued
                    && state.GroupComparer.Equals(x: this.GroupOf(tracked[i].Item), y: group))
                {
                    return tracked[i];
                }
            }

            return null;
        }

        // What the walk of the queue in OnCanceled found for one group: a running item, and the
        // first item that waits.
        private struct GroupScan(in TGroup group)
        {
            public readonly TGroup Group = group;
            public bool Busy;
            public AsyncTrackedItem<TInput>? First;
        }

        // The groups of the canceled items of one OnCanceled call, one time each, in the sequence
        // of their addition. A linear search of a large set of groups costs the square of the
        // number of groups. Thus, above a small number, a dictionary with the comparer of the
        // groups finds them.
        private sealed class GroupScans(in int capacity, in IEqualityComparer<TGroup> comparer)
        {
            private const int LinearSearchLimit = 8;

            private readonly IEqualityComparer<TGroup> comparer = comparer;
            private readonly GroupScan[] scans = new GroupScan[capacity];
            private Dictionary<TGroup, int>? indexes;

            public int Count { get; private set; }

            public ref GroupScan this[int index] => ref this.scans[index];

            public void Add(TGroup group)
            {
                if (this.IndexOf(group) >= 0)
                {
                    return;
                }

                if (this.indexes is null && this.Count == LinearSearchLimit)
                {
                    this.indexes = new Dictionary<TGroup, int>(capacity: this.scans.Length, comparer: this.comparer);

                    for (int i = 0; i < this.Count; i++)
                    {
                        this.indexes.Add(key: this.scans[i].Group, value: i);
                    }
                }

                this.indexes?.Add(key: group, value: this.Count);
                this.scans[this.Count] = new GroupScan(group);
                this.Count++;
            }

            public int IndexOf(TGroup group)
            {
                if (this.indexes is not null)
                {
                    // ReSharper disable once CanSimplifyDictionaryTryGetValueWithGetValueOrDefault - GetValueOrDefault
                    // does not exist on net472 and netstandard2.0, and this compiles for them as well.
                    return this.indexes.TryGetValue(key: group, value: out int index) ? index : -1;
                }

                for (int i = 0; i < this.Count; i++)
                {
                    if (this.comparer.Equals(x: this.scans[i].Group, y: group))
                    {
                        return i;
                    }
                }

                return -1;
            }
        }

        // The Running count and the Queued items of each group of the queue of a pipeline. The
        // groups are in a tree with the hash code of the group as the key. Groups with the same
        // hash code share one array. A group with no item leaves the tree, thus the tree holds only
        // the groups that the queue holds.
        private sealed class GroupIndex : AsyncTrackedIndex<TInput>
        {
            private readonly IEqualityComparer<TGroup> comparer;
            private readonly SequenceTree<GroupRecord[], NoSequenceMark<GroupRecord[]>> groups;

            public GroupIndex(QueuePerGroupStrategy<TUnit, TInput, TGroup> owner, IEqualityComparer<TGroup> comparer)
                : this(owner: owner, comparer: comparer, groups: default)
            {
            }

            private GroupIndex(
                QueuePerGroupStrategy<TUnit, TInput, TGroup> owner,
                IEqualityComparer<TGroup> comparer,
                SequenceTree<GroupRecord[], NoSequenceMark<GroupRecord[]>> groups)
            {
                this.Owner = owner;
                this.comparer = comparer;
                this.groups = groups;
            }

            // The strategy that made this index. Its getGroup and its comparer made the keys.
            public QueuePerGroupStrategy<TUnit, TInput, TGroup> Owner { get; }

            public bool IsBusy(TGroup group) => this.Find(group) is { Running: > 0 };

            public AsyncQueuedItem<TInput>? FirstQueued(TGroup group) =>
                this.Find(group)?.Queued.FindFirst()?.Value;

            internal override object KeyOf(TInput value) => this.Owner.getGroup(value);

            internal override AsyncTrackedIndex<TInput> Add(AsyncQueuedItem<TInput> item)
            {
                TGroup group = this.Owner.GroupOf(item);
                GroupRecord? record = this.Find(group);

                return this.With(
                    group: group,
                    running: record?.Running ?? 0,
                    queued: (record?.Queued ?? default).Add(key: item.Sequence, value: item));
            }

            internal override AsyncTrackedIndex<TInput> Promote(AsyncQueuedItem<TInput> item)
            {
                TGroup group = this.Owner.GroupOf(item);

                return this.Find(group) is { } record
                    ? this.With(group: group, running: record.Running + 1, queued: record.Queued.Remove(item.Sequence))
                    : this;
            }

            internal override AsyncTrackedIndex<TInput> Remove(AsyncQueuedItem<TInput> item, AsyncItemStatus status)
            {
                TGroup group = this.Owner.GroupOf(item);

                if (this.Find(group) is not { } record)
                {
                    return this;
                }

                return status == AsyncItemStatus.Running
                    ? this.With(group: group, running: record.Running - 1, queued: record.Queued)
                    : this.With(group: group, running: record.Running, queued: record.Queued.Remove(item.Sequence));
            }

            // Makes each tree from a sorted run. Thus, the cost is linear in the count of the items, and
            // a sort of the groups adds to it. A sequence of calls of Add copies one path for each item.
            internal override AsyncTrackedIndex<TInput> Rebuild(IReadOnlyCollection<AsyncTrackedItem<TInput>> items)
            {
                // The first walk counts the items of each group. The second walk puts the Queued
                // items of each group in an array of the correct length.
                Dictionary<TGroup, GroupBuild> found = new(comparer: this.comparer);
                List<GroupBuild> builds = [];

                foreach (AsyncTrackedItem<TInput> tracked in items)
                {
                    TGroup group = this.Owner.GroupOf(tracked.Item);

                    if (!found.TryGetValue(key: group, value: out GroupBuild? build))
                    {
                        build = new GroupBuild(group);
                        found.Add(key: group, value: build);
                        builds.Add(build);
                    }

                    if (tracked.Status == AsyncItemStatus.Running)
                    {
                        build.Running++;
                    }
                    else
                    {
                        build.QueuedCount++;
                    }
                }

                foreach (GroupBuild build in builds)
                {
                    build.Queued = new AsyncQueuedItem<TInput>[build.QueuedCount];
                }

                foreach (AsyncTrackedItem<TInput> tracked in items)
                {
                    if (tracked.Status != AsyncItemStatus.Running)
                    {
                        GroupBuild build = found[this.Owner.GroupOf(tracked.Item)];
                        build.Queued[build.Filled++] = tracked.Item;
                    }
                }

                // The high half of a sort key is the hash code, and the low half is the position of
                // the group. Thus, the groups of one hash code keep the sequence of their first items.
                long[] sortKeys = new long[builds.Count];
                GroupRecord[] records = new GroupRecord[builds.Count];

                for (int i = 0; i < builds.Count; i++)
                {
                    GroupBuild build = builds[i];

                    records[i] = new GroupRecord(
                        group: build.Group,
                        running: build.Running,
                        queued: SequenceTree<AsyncQueuedItem<TInput>, NoSequenceMark<AsyncQueuedItem<TInput>>>
                            .FromSorted(values: build.Queued, keyOf: static item => item.Sequence));

                    sortKeys[i] = ((long)this.comparer.GetHashCode(build.Group) << 32) | (uint)i;
                }

                Array.Sort(keys: sortKeys, items: records);

                // A bucket holds the groups of one hash code. Thus, the count of buckets is not
                // more than the count of groups, and usually is the same.
                GroupRecord[][] bucketArray = new GroupRecord[records.Length][];
                int buckets = 0;

                for (int start = 0; start < sortKeys.Length;)
                {
                    int end = start + 1;

                    while (end < sortKeys.Length && sortKeys[end] >> 32 == sortKeys[start] >> 32)
                    {
                        end++;
                    }

                    GroupRecord[] bucket = new GroupRecord[end - start];

                    Array.Copy(
                        sourceArray: records,
                        sourceIndex: start,
                        destinationArray: bucket,
                        destinationIndex: 0,
                        length: end - start);

                    bucketArray[buckets++] = bucket;
                    start = end;
                }

                Array.Resize(array: ref bucketArray, newSize: buckets);

                return new GroupIndex(
                    owner: this.Owner,
                    comparer: this.comparer,
                    groups: SequenceTree<GroupRecord[], NoSequenceMark<GroupRecord[]>>.FromSorted(
                        values: bucketArray,
                        keyOf: bucket => this.comparer.GetHashCode(bucket[0].Group)));
            }

            // Each group, with its Running count and the sequence numbers of its Queued items. The
            // groups are in the sequence of their hash codes, and in the sequence of their text for
            // one hash code. The sequence in a bucket comes from the edits of the index, thus a test
            // that compares two indexes uses this text.
            public override string ToString()
            {
                List<string> texts = [];

                foreach (GroupRecord[] bucket in this.groups)
                {
                    List<string> inBucket = [];

                    foreach (GroupRecord record in bucket)
                    {
                        StringBuilder text =
                            new StringBuilder()
                                .Append(Convert.ToString(value: record.Group, provider: CultureInfo.InvariantCulture))
                                .Append(" (")
                                .Append(record.Running.ToString(CultureInfo.InvariantCulture))
                                .Append(" Running, Queued:");

                        foreach (AsyncQueuedItem<TInput> item in record.Queued)
                        {
                            text.Append(' ').Append(item.Sequence.ToString(CultureInfo.InvariantCulture));
                        }

                        inBucket.Add(text.Append(')').ToString());
                    }

                    inBucket.Sort(StringComparer.Ordinal);
                    texts.AddRange(inBucket);
                }

                return string.Join(separator: ", ", values: texts);
            }

            private GroupRecord? Find(TGroup group)
            {
                if (this.groups.Find(this.comparer.GetHashCode(group)) is not { Value: var bucket })
                {
                    return null;
                }

                // ReSharper disable once LoopCanBeConvertedToQuery - Done for performance reasons.
                foreach (GroupRecord record in bucket)
                {
                    if (this.comparer.Equals(x: record.Group, y: group))
                    {
                        return record;
                    }
                }

                return null;
            }

            // Gives the index with this record for `group`. A record with no item leaves the index.
            private GroupIndex With(
                TGroup group,
                int running,
                SequenceTree<AsyncQueuedItem<TInput>, NoSequenceMark<AsyncQueuedItem<TInput>>> queued)
            {
                long hash = this.comparer.GetHashCode(group);
                bool empty = running == 0 && queued.Count == 0;
                // The index removes a bucket with no record, thus an empty bucket is one that the
                // index does not hold.
                GroupRecord[] bucket = this.groups.Find(hash)?.Value ?? [];
                int position = -1;

                for (int i = 0; i < bucket.Length; i++)
                {
                    if (this.comparer.Equals(x: bucket[i].Group, y: group))
                    {
                        position = i;

                        break;
                    }
                }

                GroupRecord record = new(group: group, running: running, queued: queued);
                GroupRecord[] next;

                if (position < 0)
                {
                    if (empty)
                    {
                        return this;
                    }

                    next = [.. bucket, record];
                }
                else if (empty)
                {
                    next = [.. bucket.Take(position), .. bucket.Skip(position + 1)];
                }
                else
                {
                    next = [.. bucket];
                    next[position] = record;
                }

                SequenceTree<GroupRecord[], NoSequenceMark<GroupRecord[]>> groupsAfter =
                    next.Length == 0
                        ? this.groups.Remove(hash)
                        : bucket.Length > 0
                            ? this.groups.SetValue(key: hash, value: next)
                            : this.groups.Add(key: hash, value: next);

                return new GroupIndex(owner: this.Owner, comparer: this.comparer, groups: groupsAfter);
            }
        }

        // One group of the index: the count of its Running items, and its Queued items in the
        // sequence of the admissions.
        private sealed class GroupRecord(
            in TGroup group,
            in int running,
            in SequenceTree<AsyncQueuedItem<TInput>, NoSequenceMark<AsyncQueuedItem<TInput>>> queued)
        {
            public TGroup Group { get; } = group;

            public int Running { get; } = running;

            public SequenceTree<AsyncQueuedItem<TInput>, NoSequenceMark<AsyncQueuedItem<TInput>>> Queued { get; } =
                queued;
        }

        // One group while GroupIndex.Rebuild makes the index: the counts of its items, and its
        // Queued items in the sequence of the admissions.
        private sealed class GroupBuild(in TGroup group)
        {
            public TGroup Group { get; } = group;

            public int Running { get; set; }

            public int QueuedCount { get; set; }

            public AsyncQueuedItem<TInput>[] Queued { get; set; } = [];

            public int Filled { get; set; }
        }

        /// <summary>
        ///     The comparer for the group keys. This strategy holds no queue: the queue of
        ///     the pipeline holds each item, and a group is a test on that queue. Thus,
        ///     each call returns the state that it got.
        /// </summary>
        public sealed class State(in IEqualityComparer<TGroup>? groupComparer)
        {
            internal readonly IEqualityComparer<TGroup> GroupComparer =
                groupComparer ?? EqualityComparer<TGroup>.Default;
        }
    }

    // The state is the run in flight, where there is one. Each new send replaces it. The state is a
    // value, and each method returns the next one, thus the pipeline puts it back where a
    // transaction fails. Before, the state was an object that this strategy changed, and the
    // strategy registered with the transaction to put its own change back.
    private sealed class SwitchLatestStrategy<TUnit>
        : AsyncConcurrencyStrategy<TUnit, MaybeInternal<AsyncQueuedItem<TUnit>>>
    {
        internal static readonly SwitchLatestStrategy<TUnit> Instance = new();

        private static readonly MaybeInternal<AsyncQueuedItem<TUnit>> NoRun =
            MaybeInternal<AsyncQueuedItem<TUnit>>.None;

        private SwitchLatestStrategy()
        {
        }

        protected override MaybeInternal<AsyncQueuedItem<TUnit>> CreateState() => NoRun;

        protected internal override AsyncStrategyStep<TUnit, MaybeInternal<AsyncQueuedItem<TUnit>>> Admit(
            MaybeInternal<AsyncQueuedItem<TUnit>> state,
            AsyncQueuedItem<TUnit> incoming,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked)
        {
            // This cancels the item that the new item replaces, through the cancellation of that
            // item. This code makes no second CancellationTokenSource, and holds and disposes
            // none. The call is safe when that item ended before now. The cancel waits for the
            // commit. See AsyncQueuedItem.Cancel.
            if (state.TryGetValue(out AsyncQueuedItem<TUnit> replaced))
            {
                replaced.Cancel();
            }

            return new AsyncStrategyStep<TUnit, MaybeInternal<AsyncQueuedItem<TUnit>>>(
                state: MaybeInternal.Some(incoming),
                start: [new AsyncToStart<TUnit>(incoming)]);
        }

        protected internal override AsyncStrategyResult<TUnit, MaybeInternal<AsyncQueuedItem<TUnit>>> OnCompleted(
            MaybeInternal<AsyncQueuedItem<TUnit>> state,
            AsyncQueuedItem<TUnit> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked)
        {
            // Publish only the run that no newer run replaced. An older run that a new send
            // replaced ends here also, and no code wants its result.
            bool active = IsTheRun(state: state, item: item);

            // Nothing starts at an end. The Admit above promotes each item that it admits, thus
            // no item waits with the Queued status, and the queue holds nothing to start. The test
            // SwitchLatest_LeavesNoItemQueued reads each value of the cell and holds that rule.
            return new AsyncStrategyResult<TUnit, MaybeInternal<AsyncQueuedItem<TUnit>>>(
                state: active ? NoRun : state,
                publish: active,
                next: AsyncToStart<TUnit>.None);
        }

        protected internal override AsyncStrategyStep<TUnit, MaybeInternal<AsyncQueuedItem<TUnit>>> OnCanceled(
            MaybeInternal<AsyncQueuedItem<TUnit>> state,
            IReadOnlyList<AsyncQueuedItem<TUnit>> canceled,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked)
        {
            // The state after the end of the current run holds no item. Thus, the last
            // QueuedItem, and its value, do not stay in memory after the pipeline becomes empty.
            // A cancellation of more than one item can hold the current run and the runs that it
            // replaced.
            MaybeInternal<AsyncQueuedItem<TUnit>> next = state;

            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < canceled.Count; i++)
            {
                if (IsTheRun(state: state, item: canceled[i]))
                {
                    next = NoRun;
                }
            }

            // A cancellation starts nothing, for the cause that OnCompleted above gives: this
            // strategy keeps no queue, because Admit promotes each item.
            return new AsyncStrategyStep<TUnit, MaybeInternal<AsyncQueuedItem<TUnit>>>(
                state: next,
                start: AsyncToStart<TUnit>.None);
        }

        // An equal Id, and not an equal reference. See the remarks of AsyncQueuedItem.
        private static bool IsTheRun(MaybeInternal<AsyncQueuedItem<TUnit>> state, AsyncQueuedItem<TUnit> item) =>
            state.TryGetValue(out AsyncQueuedItem<TUnit> run) && run.Id == item.Id;
    }
}
