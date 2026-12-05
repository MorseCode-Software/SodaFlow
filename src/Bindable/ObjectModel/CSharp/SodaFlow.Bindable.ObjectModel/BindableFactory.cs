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
public sealed class BindableFactory : IBindableFactory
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
        this.CreateGenericBindableAction(firingsStreamSink: firingsStreamSink, isEnabledCell: null);

    /// <inheritdoc />
    public IBindableAction<T> CreateBindableAction<T>(StreamSink<T> firingsStreamSink, Cell<bool> isEnabledCell)
        where T : notnull =>
        this.CreateGenericBindableAction(
            firingsStreamSink: firingsStreamSink,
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

    // The two generic members of CreateBindableAction come here. A null cell makes a command that is
    // always available, as the member without a cell requires.
    private IBindableAction<T> CreateGenericBindableAction<T>(
        StreamSink<T> firingsStreamSink,
        Cell<bool>? isEnabledCell)
        where T : notnull
    {
        // The compiler selects a different overload for a sink of Unit or of a Maybe when it knows
        // the type of the sink. A method that is generic in T, or a call with the type argument
        // written, comes here with those types. The command of this overload accepts only a T as
        // its parameter. A binding gives a null, or a value of the inner type of a Maybe, and each
        // Execute from a view then throws.
        if (typeof(T) == typeof(Unit))
        {
            // The command with no parameter is an IBindableAction<Unit>, and it ignores its
            // parameter. No reflection is necessary, thus this builds it.
            return (IBindableAction<T>)(object)new BindableActions.BindableAction(
                firingsStreamSink: (StreamSink<Unit>)(object)firingsStreamSink,
                isEnabledCell: isEnabledCell,
                scheduler: this.bindingScheduler);
        }

        if (typeof(T).IsGenericType && typeof(T).GetGenericTypeDefinition() == typeof(Maybe<>))
        {
            // The command for a Maybe has the inner type as its type argument. Only reflection can
            // make it from here, and native AOT cannot make a generic type that the compiler did
            // not see. Thus, this refuses the sink at the construction, and not at the first click.
            throw new ArgumentException(
                message:
                $"CreateBindableAction<T> got {typeof(T)} as T. Its command accepts only a Maybe as its "
                + "parameter, and throws for a null and for a value of the inner type, which is what a binding "
                + "gives. Call CreateBindableAction with a sink whose type is StreamSink<Maybe<T>> at the call, "
                + "and with no type argument. The compiler then selects the overload whose command accepts a null, "
                + "a value, or a Maybe. A method that is generic in T cannot call that overload for its T.",
                paramName: nameof(firingsStreamSink));
        }

        return firingsStreamSink.ToBindableActionImpl(scheduler: this.bindingScheduler, isEnabledCell: isEnabledCell);
    }

    // The members without the argument give null to the implementation, and the implementation uses
    // its default for null. Thus, a member that requires the argument throws for null. Otherwise, a
    // caller that ignores the annotations and gives null gets the default with no error.
    private static IEqualityComparer<T> RequireComparer<T>(IEqualityComparer<T> comparer) =>
        comparer ?? throw new ArgumentNullException(nameof(comparer));

    private static Cell<bool> RequireIsEnabledCell(Cell<bool> isEnabledCell) =>
        isEnabledCell ?? throw new ArgumentNullException(nameof(isEnabledCell));
}
