/// <summary>
///     Calls the methods of a custom strategy directly, with no pipeline, for a unit test of that
///     strategy. This module is the F# equivalent of AsyncStrategyTesting in the
///     SodaFlow.Async.Testing namespace of SodaFlow.Async.Core.
/// </summary>
/// <remarks>
///     A pipeline makes each <c>AsyncQueuedItem</c> and each <c>AsyncTrackedItem</c>, and it calls
///     the methods of a strategy. A test cannot make these items, and cannot call these methods.
///     The functions here make the items and call the methods. Each function takes the strategy
///     first and the queue last. Thus, a test can apply a function to a strategy one time and use
///     the result for each step.
///
///     The test gives each queue. A pipeline gives <c>admit</c> the items that it tracks without
///     the new item. It gives <c>onCompleted</c> and <c>onCanceled</c> the items that it tracks
///     without the items that ended. Give the same queues in a test.
///
///     No function here opens a transaction. Thus, with no transaction open, <c>Cancel</c> on an
///     item from <c>createItem</c> cancels it immediately, and <c>IsCancelRequested</c> is then
///     true. No pipeline holds the item, thus the cancel ends nothing.
/// </remarks>
[<RequireQualifiedAccess>]
module SodaFlow.FSharp.AsyncStrategyTesting

open SodaFlow.Async

// The C# class has the same name as this module. Thus, each call below uses its full name.

/// <summary>
///     Makes an item with the Queued status and a new Id, as a pipeline makes one at an admission.
/// </summary>
/// <param name="value">The value of the item.</param>
/// <typeparam name="'T">The input type of the strategy.</typeparam>
/// <returns>The item.</returns>
let createItem (value: 'T) : AsyncQueuedItem<'T> =
    SodaFlow.Async.Testing.AsyncStrategyTesting.CreateItem value

/// <summary>
///     Gives an item with a status, as an entry of the queue that a pipeline gives to a strategy.
/// </summary>
/// <param name="status">The status of the item in the queue.</param>
/// <param name="item">The item, from <c>createItem</c>.</param>
/// <typeparam name="'T">The input type of the strategy.</typeparam>
/// <returns>The entry of the queue.</returns>
/// <remarks>
///     The status comes first. Thus, <c>List.map (AsyncStrategyTesting.track status)</c> gives one
///     status to each item of a list.
/// </remarks>
let track (status: AsyncItemStatus) (item: AsyncQueuedItem<'T>) : AsyncTrackedItem<'T> =
    SodaFlow.Async.Testing.AsyncStrategyTesting.Track(item, status)

/// <summary>Gives an item with the Running status. It is <c>track AsyncItemStatus.Running</c>.</summary>
/// <param name="item">The item, from <c>createItem</c>.</param>
/// <typeparam name="'T">The input type of the strategy.</typeparam>
/// <returns>The entry of the queue.</returns>
let running (item: AsyncQueuedItem<'T>) : AsyncTrackedItem<'T> = track AsyncItemStatus.Running item

/// <summary>Gives an item with the Queued status. It is <c>track AsyncItemStatus.Queued</c>.</summary>
/// <param name="item">The item, from <c>createItem</c>.</param>
/// <typeparam name="'T">The input type of the strategy.</typeparam>
/// <returns>The entry of the queue.</returns>
let queued (item: AsyncQueuedItem<'T>) : AsyncTrackedItem<'T> = track AsyncItemStatus.Queued item

/// <summary>Makes the first state of a strategy, as a pipeline does at its start.</summary>
/// <param name="strategy">The strategy to test.</param>
/// <typeparam name="'T">The input type of the strategy.</typeparam>
/// <typeparam name="'TState">The state type of the strategy.</typeparam>
/// <returns>The first state.</returns>
let createState (strategy: AsyncConcurrencyStrategy<'T, 'TState>) : 'TState =
    SodaFlow.Async.Testing.AsyncStrategyTesting.CreateState strategy

/// <summary>Calls <c>Admit</c> of a strategy.</summary>
/// <param name="strategy">The strategy to test.</param>
/// <param name="state">The state before the call.</param>
/// <param name="incoming">The new item, from <c>createItem</c>.</param>
/// <param name="tracked">The queue before the admission, without the new item.</param>
/// <typeparam name="'T">The input type of the strategy.</typeparam>
/// <typeparam name="'TState">The state type of the strategy.</typeparam>
/// <returns>What the strategy returns.</returns>
let admit
    (strategy: AsyncConcurrencyStrategy<'T, 'TState>)
    (state: 'TState)
    (incoming: AsyncQueuedItem<'T>)
    (tracked: AsyncTrackedItem<'T> list)
    : AsyncStrategyStep<'T, 'TState> =
    SodaFlow.Async.Testing.AsyncStrategyTesting.Admit(strategy, state, incoming, tracked)

/// <summary>Calls <c>OnCompleted</c> of a strategy.</summary>
/// <param name="strategy">The strategy to test.</param>
/// <param name="state">The state before the call.</param>
/// <param name="item">The item that ended.</param>
/// <param name="completion">
///     How the operation ended: <c>AsyncCompletion.Succeeded()</c> or <c>AsyncCompletion.Failed</c>.
/// </param>
/// <param name="tracked">The queue after the end, without the item that ended.</param>
/// <typeparam name="'T">The input type of the strategy.</typeparam>
/// <typeparam name="'TState">The state type of the strategy.</typeparam>
/// <returns>What the strategy returns.</returns>
let onCompleted
    (strategy: AsyncConcurrencyStrategy<'T, 'TState>)
    (state: 'TState)
    (item: AsyncQueuedItem<'T>)
    (completion: AsyncCompletion)
    (tracked: AsyncTrackedItem<'T> list)
    : AsyncStrategyResult<'T, 'TState> =
    SodaFlow.Async.Testing.AsyncStrategyTesting.OnCompleted(strategy, state, item, completion, tracked)

/// <summary>Calls <c>OnCanceled</c> of a strategy.</summary>
/// <param name="strategy">The strategy to test.</param>
/// <param name="state">The state before the call.</param>
/// <param name="canceled">The items that a cancellation ended.</param>
/// <param name="tracked">The queue after the ends, without the items that ended.</param>
/// <typeparam name="'T">The input type of the strategy.</typeparam>
/// <typeparam name="'TState">The state type of the strategy.</typeparam>
/// <returns>What the strategy returns.</returns>
let onCanceled
    (strategy: AsyncConcurrencyStrategy<'T, 'TState>)
    (state: 'TState)
    (canceled: AsyncQueuedItem<'T> list)
    (tracked: AsyncTrackedItem<'T> list)
    : AsyncStrategyStep<'T, 'TState> =
    SodaFlow.Async.Testing.AsyncStrategyTesting.OnCanceled(strategy, state, canceled, tracked)
