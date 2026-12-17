using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using JetBrains.Annotations;

namespace SodaFlow.Async.Testing;

/// <summary>
///     Calls the methods of a custom strategy directly, with no pipeline, for a unit
///     test of that strategy.
/// </summary>
/// <remarks>
///     <para>
///         A pipeline makes each <see cref="AsyncQueuedItem{TInput}" /> and each
///         <see cref="AsyncTrackedItem{TInput}" />, and it calls the methods of a
///         strategy. A test cannot make these items, and cannot call these methods.
///         This class makes the items and calls the methods. Thus, a
///         test can give a strategy a queue, call one method, and read the state and
///         the items that the method returns.
///     </para>
///     <para>
///         This class does not open a transaction, and a pipeline calls each method
///         in one. Thus, with no transaction open,
///         <see cref="AsyncQueuedItem{TInput}.Cancel" /> on an item of this class
///         cancels it immediately, and
///         <see cref="AsyncQueuedItem{TInput}.IsCancelRequested" /> is then true. No
///         pipeline holds the item, thus the cancel ends nothing, and no method of the
///         strategy runs for it.
///     </para>
///     <para>
///         The test gives each queue. A pipeline gives Admit the items that it tracks
///         without the new item. It gives OnCompleted and OnCanceled the items that it
///         tracks without the items that ended. Give the same queues in a test.
///     </para>
/// </remarks>
[PublicAPI]
public static class AsyncStrategyTesting
{
    /// <summary>
    ///     Makes an item with the Queued status and a new <see cref="AsyncQueuedItem{TInput}.Id" />,
    ///     as a pipeline makes one at an admission.
    /// </summary>
    /// <param name="value">The value of the item.</param>
    /// <typeparam name="TInput">The input type of the strategy.</typeparam>
    /// <returns>The item.</returns>
    public static AsyncQueuedItem<TInput> CreateItem<TInput>(TInput value) =>
        new(
            id: Guid.NewGuid(),
            sequence: 0,
            indexKey: null,
            value: value,
            cancellation: new AsyncItemCancellationSource(),
            reportCancelFailure: static failure => ExceptionDispatchInfo.Capture(failure).Throw(),
            endIfQueued: static _ =>
            {
            });

    /// <summary>
    ///     Gives <paramref name="item" /> with a status, as an entry of the queue that
    ///     a pipeline gives to a strategy.
    /// </summary>
    /// <param name="item">The item, from <see cref="CreateItem{TInput}" />.</param>
    /// <param name="status">The status of the item in the queue.</param>
    /// <typeparam name="TInput">The input type of the strategy.</typeparam>
    /// <returns>The entry of the queue.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="item" /> is null.</exception>
    public static AsyncTrackedItem<TInput> Track<TInput>(AsyncQueuedItem<TInput> item, AsyncItemStatus status) =>
        new(item: item ?? throw new ArgumentNullException(nameof(item)), status: status);

    /// <summary>
    ///     Makes the first state of <paramref name="strategy" />, as a pipeline does at
    ///     its start.
    /// </summary>
    /// <param name="strategy">The strategy to test.</param>
    /// <typeparam name="TInput">The input type of the strategy.</typeparam>
    /// <typeparam name="TState">The state type of the strategy.</typeparam>
    /// <returns>The first state.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="strategy" /> is null.</exception>
    public static TState CreateState<TInput, TState>(AsyncConcurrencyStrategy<TInput, TState> strategy) =>
        (strategy ?? throw new ArgumentNullException(nameof(strategy))).CreateFirstState();

    /// <summary>
    ///     Calls <see cref="AsyncConcurrencyStrategy{TInput,TState}.Admit" /> of
    ///     <paramref name="strategy" />.
    /// </summary>
    /// <param name="strategy">The strategy to test.</param>
    /// <param name="state">The state before the call.</param>
    /// <param name="incoming">The new item, from <see cref="CreateItem{TInput}" />.</param>
    /// <param name="tracked">The queue before the admission, without <paramref name="incoming" />.</param>
    /// <typeparam name="TInput">The input type of the strategy.</typeparam>
    /// <typeparam name="TState">The state type of the strategy.</typeparam>
    /// <returns>What the strategy returns.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="strategy" />, <paramref name="incoming" />, or <paramref name="tracked" /> is null.
    /// </exception>
    public static AsyncStrategyStep<TInput, TState> Admit<TInput, TState>(
        AsyncConcurrencyStrategy<TInput, TState> strategy,
        TState state,
        AsyncQueuedItem<TInput> incoming,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked) =>
        (strategy ?? throw new ArgumentNullException(nameof(strategy))).Admit(
            state: state,
            incoming: incoming ?? throw new ArgumentNullException(nameof(incoming)),
            tracked: tracked ?? throw new ArgumentNullException(nameof(tracked)));

    /// <summary>
    ///     Calls <see cref="AsyncConcurrencyStrategy{TInput,TState}.OnCompleted" /> of
    ///     <paramref name="strategy" />.
    /// </summary>
    /// <param name="strategy">The strategy to test.</param>
    /// <param name="state">The state before the call.</param>
    /// <param name="item">The item that ended.</param>
    /// <param name="completion">
    ///     How the operation ended: <see cref="AsyncCompletion.Succeeded" /> or
    ///     <see cref="AsyncCompletion.Failed" />.
    /// </param>
    /// <param name="tracked">The queue after the end, without <paramref name="item" />.</param>
    /// <typeparam name="TInput">The input type of the strategy.</typeparam>
    /// <typeparam name="TState">The state type of the strategy.</typeparam>
    /// <returns>What the strategy returns.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="strategy" />, <paramref name="item" />, <paramref name="completion" />, or
    ///     <paramref name="tracked" /> is null.
    /// </exception>
    public static AsyncStrategyResult<TInput, TState> OnCompleted<TInput, TState>(
        AsyncConcurrencyStrategy<TInput, TState> strategy,
        TState state,
        AsyncQueuedItem<TInput> item,
        AsyncCompletion completion,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked) =>
        (strategy ?? throw new ArgumentNullException(nameof(strategy))).OnCompleted(
            state: state,
            item: item ?? throw new ArgumentNullException(nameof(item)),
            completion: completion ?? throw new ArgumentNullException(nameof(completion)),
            tracked: tracked ?? throw new ArgumentNullException(nameof(tracked)));

    /// <summary>
    ///     Calls <see cref="AsyncConcurrencyStrategy{TInput,TState}.OnCanceled" /> of
    ///     <paramref name="strategy" />.
    /// </summary>
    /// <param name="strategy">The strategy to test.</param>
    /// <param name="state">The state before the call.</param>
    /// <param name="canceled">The items that a cancellation ended.</param>
    /// <param name="tracked">The queue after the ends, without the items of <paramref name="canceled" />.</param>
    /// <typeparam name="TInput">The input type of the strategy.</typeparam>
    /// <typeparam name="TState">The state type of the strategy.</typeparam>
    /// <returns>What the strategy returns.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="strategy" />, <paramref name="canceled" />, or <paramref name="tracked" /> is null.
    /// </exception>
    public static AsyncStrategyStep<TInput, TState> OnCanceled<TInput, TState>(
        AsyncConcurrencyStrategy<TInput, TState> strategy,
        TState state,
        IReadOnlyList<AsyncQueuedItem<TInput>> canceled,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked) =>
        (strategy ?? throw new ArgumentNullException(nameof(strategy))).OnCanceled(
            state: state,
            canceled: canceled ?? throw new ArgumentNullException(nameof(canceled)),
            tracked: tracked ?? throw new ArgumentNullException(nameof(tracked)));
}
