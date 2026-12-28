using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow.Async;

/// <summary>
///     A short shape for a strategy that reads no input, because the input type is
///     <see cref="Unit" />.
/// </summary>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public abstract class AsyncConcurrencyStrategy<TState>
    : AsyncConcurrencyStrategy<Unit, TState>;

/// <summary>
///     The entry point, which is not generic, for the strategies in the library:
///     Parallel, Queue, QueuePerGroup, SwitchLatest, DropWhileRunning, and
///     QueueLatest. Parallel has a form with a limit and a form with none. Each strategy except
///     QueuePerGroup uses only the schedule. It does not read the <c>TInput</c> of
///     the call, thus its input type is <see cref="Unit" />.
///     QueuePerGroup reads the input to find its group, thus its input type is the
///     <c>TInput</c> of the call.
///     <para>
///         This class and <see cref="AsyncConcurrencyStrategy{TState}" /> are
///         short versions of
///         <see cref="AsyncConcurrencyStrategy{TInput,TState}" /> in
///         SodaFlow.Core.Async, for a custom strategy that reads no input.
///         Subclass <see cref="AsyncConcurrencyStrategy{TState}" /> for such a
///         strategy with a state of its own, and this class for such a strategy
///         with no state. The short version gives <see cref="Unit" /> for each
///         type that the strategy does not use, thus the subclass does not write
///         it.
///     </para>
/// </summary>
[PublicAPI]
// The schedule of each strategy in the library is in one shared position, the internal
// AsyncConcurrencyStrategyFactory in SodaFlow.Core.Async. That factory is generic over the type of
// a value that a strategy does not use, because Core has no dependency on SodaFlow.Functional. The
// static methods below give Unit as that type argument. As a base class, this class has no
// relation to that shared factory.
// ReSharper disable once InheritdocConsiderUsage
public abstract class AsyncConcurrencyStrategy
    : AsyncConcurrencyStrategy<Unit, Unit>
{
    private const string ObsoleteHelperMessage =
        "Use QueuePerGroup(getGroup, groupComparer), with the type of the parameter of the lambda. "
        + "The next major version removes QueuePerGroupHelper.";

    private static readonly AsyncConcurrencyStrategyBase<Unit> ParallelInstance =
        AsyncConcurrencyStrategyFactory.Parallel(Unit.Value);

    private static readonly AsyncConcurrencyStrategyBase<Unit> QueueInstance =
        AsyncConcurrencyStrategyFactory.Queue<Unit>();

    private static readonly AsyncConcurrencyStrategyBase<Unit> SwitchLatestInstance =
        AsyncConcurrencyStrategyFactory.SwitchLatest<Unit>();

    private static readonly AsyncConcurrencyStrategyBase<Unit> DropWhileRunningInstance =
        AsyncConcurrencyStrategyFactory.DropWhileRunning<Unit>();

    private static readonly AsyncConcurrencyStrategyBase<Unit> QueueLatestInstance =
        AsyncConcurrencyStrategyFactory.QueueLatest<Unit>();

    /// <summary>
    ///     Each send starts its own operation immediately. The results come in the
    ///     sequence of their ends.
    /// </summary>
    public static AsyncConcurrencyStrategyBase<Unit> Parallel() => ParallelInstance;

    /// <summary>
    ///     At most <paramref name="maxConcurrency" /> operations run at a time. A send
    ///     above that limit goes to the queue, and the queue starts in sequence as
    ///     operations end. The results come in the sequence of their ends.
    /// </summary>
    /// <param name="maxConcurrency">
    ///     The most operations that run at one time. A value of one gives the
    ///     schedule of <see cref="Queue" />.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     <paramref name="maxConcurrency" /> is less than one.
    /// </exception>
    public static AsyncConcurrencyStrategyBase<Unit> Parallel(int maxConcurrency) =>
        AsyncConcurrencyStrategyFactory.ParallelWithLimit<Unit>(maxConcurrency);

    /// <summary>
    ///     One operation or no operation runs at a time. A subsequent send goes to the
    ///     queue, and the queue runs in sequence.
    /// </summary>
    public static AsyncConcurrencyStrategyBase<Unit> Queue() => QueueInstance;

    /// <summary>
    ///     One queue for each group. <paramref name="getGroup" /> puts each input in
    ///     a group. In one group, a subsequent send goes behind the sends before it,
    ///     as <see cref="Queue" /> does. Two different groups do not wait for each
    ///     other.
    /// </summary>
    /// <typeparam name="TInput">The type of the input.</typeparam>
    /// <typeparam name="TGroup">The type of the group key.</typeparam>
    /// <param name="getGroup">
    ///     Calculates the group key of an input value. It must give the same key
    ///     each time for the same input value. Give the type of the parameter of a
    ///     lambda, as in <c>(SaveRequest request) => request.DocumentId</c>, and the
    ///     compiler infers the two types.
    /// </param>
    /// <param name="groupComparer">
    ///     An optional equality comparer for the group keys. The default is
    ///     <see cref="EqualityComparer{TGroup}.Default" />.
    /// </param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="getGroup" /> is null.
    /// </exception>
    public static AsyncConcurrencyStrategyBase<TInput> QueuePerGroup<TInput, TGroup>(
        Func<TInput, TGroup> getGroup,
        IEqualityComparer<TGroup>? groupComparer = null)
        where TGroup : notnull
    {
        ThrowHelper.ThrowIfNull(argument: getGroup, paramName: nameof(getGroup));

        return AsyncConcurrencyStrategyFactory.QueuePerGroup<Unit, TInput, TGroup>(
            getGroup: getGroup,
            groupComparer: groupComparer);
    }

    /// <summary>
    ///     The entry point for a queue for each group. In one group, one operation or
    ///     no operation runs at a time, and two different groups run at the same time.
    ///     Call <see cref="QueuePerGroupHelper{TInput}.Create{TGroup}" /> on the
    ///     result to give the group function. <typeparamref name="TInput" /> here only
    ///     lets the compiler infer the input type of that call, and
    ///     <see cref="QueuePerGroupHelper{TInput}.Create{TGroup}" /> makes the
    ///     strategy.
    /// </summary>
    [Obsolete(ObsoleteHelperMessage)]
    public static QueuePerGroupHelper<TInput> QueuePerGroup<TInput>() => QueuePerGroupHelper<TInput>.Instance;

    /// <summary>A new send cancels the operation that runs and replaces it.</summary>
    public static AsyncConcurrencyStrategyBase<Unit> SwitchLatest() => SwitchLatestInstance;

    /// <summary>
    ///     One operation or no operation runs at a time. A send while an operation
    ///     runs does not start. It ends as canceled, thus its <c>Execute</c> Task is
    ///     canceled, and it sends nothing to the results or to the errors.
    /// </summary>
    public static AsyncConcurrencyStrategyBase<Unit> DropWhileRunning() => DropWhileRunningInstance;

    /// <summary>
    ///     One operation or no operation runs at a time, and only the newest send
    ///     waits. A send while an operation runs replaces the send that waits. The
    ///     replaced send ends as canceled, thus its <c>Execute</c> Task is canceled.
    ///     When the operation ends, the send that waits starts.
    /// </summary>
    public static AsyncConcurrencyStrategyBase<Unit> QueueLatest() => QueueLatestInstance;

    /// <summary>
    ///     This type lets <see cref="QueuePerGroup{TInput}" /> infer
    ///     <typeparamref name="TInput" />, and lets <see cref="Create{TGroup}" />
    ///     infer <c>TGroup</c>.
    /// </summary>
    // Without this type, C# cannot infer two type parameters from two different calls.
    [Obsolete(ObsoleteHelperMessage)]
    [PublicAPI]
    public sealed class QueuePerGroupHelper<TInput>
    {
        internal static readonly QueuePerGroupHelper<TInput> Instance = new();

        private QueuePerGroupHelper()
        {
        }

        /// <summary>
        ///     Builds a strategy with one queue for each group.
        ///     <paramref name="getGroup" /> puts each input in a group. In one group, a
        ///     subsequent send goes behind the sends before it, as <see cref="Queue" />
        ///     does. Two different groups do not wait for each other.
        /// </summary>
        /// <param name="getGroup">
        ///     Calculates the group key of an input value. It must give the same key
        ///     each time for the same input value.
        /// </param>
        /// <param name="groupComparer">
        ///     An optional equality comparer for the group keys. The default is
        ///     <see cref="EqualityComparer{TGroup}.Default" />.
        /// </param>
        /// <exception cref="ArgumentNullException">
        ///     <paramref name="getGroup" /> is null.
        /// </exception>
        public AsyncConcurrencyStrategyBase<TInput> Create<TGroup>(
            Func<TInput, TGroup> getGroup,
            IEqualityComparer<TGroup>? groupComparer = null)
            where TGroup : notnull
        {
            ThrowHelper.ThrowIfNull(argument: getGroup, paramName: nameof(getGroup));

            return QueuePerGroup(getGroup: getGroup, groupComparer: groupComparer);
        }
    }
}
