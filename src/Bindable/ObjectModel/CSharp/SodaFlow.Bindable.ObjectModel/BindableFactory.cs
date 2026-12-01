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

    /// <inheritdoc />
    public IOneWayBindableValue<T> CreateOneWay<T>(Cell<T> cell) =>
        cell.ToOneWayImpl(scheduler: this.bindingScheduler, comparer: null);

    /// <inheritdoc />
    public IOneWayBindableValue<T> CreateOneWay<T>(Cell<T> cell, IEqualityComparer<T> comparer) =>
        cell.ToOneWayImpl(scheduler: this.bindingScheduler, comparer: RequireComparer(comparer));

    /// <inheritdoc />
    public ITwoWayBindableValue<T> CreateTwoWay<T>(Cell<T> cell, StreamSink<T> editsStreamSink) =>
        cell.ToTwoWayImpl(editsStreamSink: editsStreamSink, scheduler: this.bindingScheduler, comparer: null);

    /// <inheritdoc />
    public ITwoWayBindableValue<T> CreateTwoWay<T>(
        Cell<T> cell,
        StreamSink<T> editsStreamSink,
        IEqualityComparer<T> comparer) =>
        cell.ToTwoWayImpl(
            editsStreamSink: editsStreamSink,
            scheduler: this.bindingScheduler,
            comparer: RequireComparer(comparer));

    /// <inheritdoc />
    public ITwoWayBindableValue<T> CreateTwoWay<T>(CellSink<T> sink) =>
        sink.ToTwoWayImpl(scheduler: this.bindingScheduler, comparer: null);

    /// <inheritdoc />
    public ITwoWayBindableValue<T> CreateTwoWay<T>(CellSink<T> sink, IEqualityComparer<T> comparer) =>
        sink.ToTwoWayImpl(scheduler: this.bindingScheduler, comparer: RequireComparer(comparer));

    /// <inheritdoc />
    public IBindableAction<T> CreateBindableAction<T>(StreamSink<T> firingsStreamSink)
        where T : notnull =>
        firingsStreamSink.ToBindableActionImpl(scheduler: this.bindingScheduler, isEnabledCell: null);

    /// <inheritdoc />
    public IBindableAction<T> CreateBindableAction<T>(StreamSink<T> firingsStreamSink, Cell<bool> isEnabledCell)
        where T : notnull =>
        firingsStreamSink.ToBindableActionImpl(
            scheduler: this.bindingScheduler,
            isEnabledCell: RequireIsEnabledCell(isEnabledCell));

    /// <inheritdoc />
    public IBindableAction CreateBindableAction(StreamSink<Unit> firingsStreamSink) =>
        new BindableActions.BindableAction(
            firingsStreamSink: firingsStreamSink,
            isEnabledCell: null,
            scheduler: this.bindingScheduler);

    /// <inheritdoc />
    public IBindableAction CreateBindableAction(StreamSink<Unit> firingsStreamSink, Cell<bool> isEnabledCell) =>
        new BindableActions.BindableAction(
            firingsStreamSink: firingsStreamSink,
            isEnabledCell: RequireIsEnabledCell(isEnabledCell),
            scheduler: this.bindingScheduler);

    /// <inheritdoc />
    public IBindableAction<Maybe<T>> CreateBindableAction<T>(StreamSink<Maybe<T>> firingsStreamSink)
        where T : notnull =>
        new BindableActions.BindableMaybeAction<T>(
            firingsStreamSink: firingsStreamSink,
            isEnabledCell: null,
            scheduler: this.bindingScheduler);

    /// <inheritdoc />
    public IBindableAction<Maybe<T>> CreateBindableAction<T>(
        StreamSink<Maybe<T>> firingsStreamSink,
        Cell<bool> isEnabledCell)
        where T : notnull =>
        new BindableActions.BindableMaybeAction<T>(
            firingsStreamSink: firingsStreamSink,
            isEnabledCell: RequireIsEnabledCell(isEnabledCell),
            scheduler: this.bindingScheduler);

    // The members without the argument give null to the implementation, and the implementation uses
    // its default for null. Thus, a member that requires the argument throws for null. Otherwise, a
    // caller that ignores the annotations and gives null gets the default with no error.
    private static IEqualityComparer<T> RequireComparer<T>(IEqualityComparer<T> comparer) =>
        comparer ?? throw new ArgumentNullException(nameof(comparer));

    private static Cell<bool> RequireIsEnabledCell(Cell<bool> isEnabledCell) =>
        isEnabledCell ?? throw new ArgumentNullException(nameof(isEnabledCell));
}
