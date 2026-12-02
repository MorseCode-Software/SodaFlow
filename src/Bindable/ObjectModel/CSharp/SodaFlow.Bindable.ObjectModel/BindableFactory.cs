using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow.Bindable.ObjectModel;

/// <summary>
///     The default <see cref="IBindableFactory" />. It holds one scheduler and
///     gives that scheduler to each object that it creates. Thus, a view model can
///     take the factory through its constructor, and a test can supply
///     <see cref="BindingScheduler.Immediate" /> without a copy of the true
///     scheduler.
/// </summary>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public class BindableFactory : IBindableFactory
{
    private readonly IBindingScheduler bindingScheduler;

    // Null keeps the throw of a write that failed on the binding thread.
    private readonly Action<BindableWriteFailure>? handleWriteFailure;

    /// <summary>
    ///     Creates an instance that builds bindable objects with the given scheduler.
    /// </summary>
    /// <param name="bindingScheduler">
    ///     Moves notifications to the binding thread. An application captures it on
    ///     the UI thread at its start, with
    ///     <see cref="SynchronizationContextBindingScheduler.Capture" />.
    ///     A test supplies <see cref="BindingScheduler.Immediate" />.
    /// </param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="bindingScheduler" /> is
    ///     null.
    /// </exception>
    public BindableFactory(IBindingScheduler bindingScheduler) =>
        this.bindingScheduler = bindingScheduler ?? throw new ArgumentNullException(nameof(bindingScheduler));

    /// <summary>
    ///     Creates an instance that builds bindable objects with the given scheduler,
    ///     and gives each write that failed in a two-way value to a handler.
    /// </summary>
    /// <param name="bindingScheduler">
    ///     Moves notifications to the binding thread. See
    ///     <see cref="BindableFactory(IBindingScheduler)" />.
    /// </param>
    /// <param name="handleWriteFailure">
    ///     Gets each write from the view that the graph threw on, on the binding
    ///     thread. When it returns, the application continues. When it throws, the
    ///     exception goes to the binding thread, as with no handler.
    /// </param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="bindingScheduler" /> or
    ///     <paramref name="handleWriteFailure" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         Without a handler, the scheduler throws a write that failed on the binding
    ///         thread. On a dispatcher, the exception then goes to the
    ///         unhandled-exception event, with each other throw. This handler gets only
    ///         the writes that failed, and the graph is in a correct state for each
    ///         of them. See <see cref="BindableWriteFailure" />.
    ///     </para>
    ///     <para>
    ///         A throw from a handler of <c>PropertyChanged</c> or
    ///         <c>CanExecuteChanged</c> does not come here. It goes to the binding
    ///         thread as usual.
    ///     </para>
    /// </remarks>
    public BindableFactory(IBindingScheduler bindingScheduler, Action<BindableWriteFailure> handleWriteFailure)
    {
        this.bindingScheduler = bindingScheduler ?? throw new ArgumentNullException(nameof(bindingScheduler));
        this.handleWriteFailure = handleWriteFailure ?? throw new ArgumentNullException(nameof(handleWriteFailure));
    }

    /// <inheritdoc />
    public IOneWayBindableValue<T> CreateOneWay<T>(Cell<T> cell, IEqualityComparer<T>? comparer = null) =>
        cell.ToOneWayImpl(scheduler: this.bindingScheduler, comparer: comparer);

    /// <inheritdoc />
    public ITwoWayBindableValue<T> CreateTwoWay<T>(
        Cell<T> cell,
        StreamSink<T> editsStreamSink,
        IEqualityComparer<T>? comparer = null) =>
        cell.ToTwoWayImpl(
            editsStreamSink: editsStreamSink,
            scheduler: this.bindingScheduler,
            comparer: comparer,
            handleWriteFailure: this.handleWriteFailure);

    /// <inheritdoc />
    public ITwoWayBindableValue<T> CreateTwoWay<T>(CellSink<T> sink, IEqualityComparer<T>? comparer = null) =>
        sink.ToTwoWayImpl(
            scheduler: this.bindingScheduler,
            comparer: comparer,
            handleWriteFailure: this.handleWriteFailure);

    /// <inheritdoc />
    public IBindableAction<T> CreateBindableAction<T>(
        StreamSink<T> firingsStreamSink,
        Cell<bool>? isEnabledCell = null)
        where T : notnull =>
        firingsStreamSink.ToBindableActionImpl(scheduler: this.bindingScheduler, isEnabledCell: isEnabledCell);

    /// <inheritdoc />
    public IBindableAction CreateBindableAction(StreamSink<Unit> firingsStreamSink, Cell<bool>? isEnabledCell = null) =>
        new BindableActions.BindableAction(
            firingsStreamSink: firingsStreamSink,
            isEnabledCell: isEnabledCell,
            scheduler: this.bindingScheduler);

    /// <inheritdoc />
    public IBindableAction<Maybe<T>> CreateBindableAction<T>(
        StreamSink<Maybe<T>> firingsStreamSink,
        Cell<bool>? isEnabledCell = null)
        where T : notnull =>
        new BindableActions.BindableMaybeAction<T>(
            firingsStreamSink: firingsStreamSink,
            isEnabledCell: isEnabledCell,
            scheduler: this.bindingScheduler);
}
