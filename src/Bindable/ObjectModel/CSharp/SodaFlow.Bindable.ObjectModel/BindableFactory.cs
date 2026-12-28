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
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="cell" /> is null.
    /// </exception>
    public IOneWayBindableValue<T> CreateOneWay<T>(Cell<T> cell)
    {
        ThrowHelper.ThrowIfNull(argument: cell, paramName: nameof(cell));

        return cell.ToOneWayImpl(scheduler: this.bindingScheduler, comparer: null);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="cell" /> or <paramref name="comparer" /> is null.
    /// </exception>
    public IOneWayBindableValue<T> CreateOneWay<T>(Cell<T> cell, IEqualityComparer<T> comparer)
    {
        ThrowHelper.ThrowIfNull(argument: cell, paramName: nameof(cell));
        ThrowHelper.ThrowIfNull(argument: comparer, paramName: nameof(comparer));

        return cell.ToOneWayImpl(scheduler: this.bindingScheduler, comparer: comparer);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="cell" /> or <paramref name="editsStreamSink" /> is null.
    /// </exception>
    public ITwoWayBindableValue<T> CreateTwoWay<T>(Cell<T> cell, StreamSink<T> editsStreamSink)
    {
        ThrowHelper.ThrowIfNull(argument: cell, paramName: nameof(cell));
        ThrowHelper.ThrowIfNull(argument: editsStreamSink, paramName: nameof(editsStreamSink));

        return cell.ToTwoWayImpl(
            editsStreamSink: editsStreamSink,
            scheduler: this.bindingScheduler,
            comparer: null,
            handleWriteFailure: this.handleWriteFailure);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="cell" />, <paramref name="editsStreamSink" />, or
    ///     <paramref name="comparer" /> is null.
    /// </exception>
    public ITwoWayBindableValue<T> CreateTwoWay<T>(
        Cell<T> cell,
        StreamSink<T> editsStreamSink,
        IEqualityComparer<T> comparer)
    {
        ThrowHelper.ThrowIfNull(argument: cell, paramName: nameof(cell));
        ThrowHelper.ThrowIfNull(argument: editsStreamSink, paramName: nameof(editsStreamSink));
        ThrowHelper.ThrowIfNull(argument: comparer, paramName: nameof(comparer));

        return cell.ToTwoWayImpl(
            editsStreamSink: editsStreamSink,
            scheduler: this.bindingScheduler,
            comparer: comparer,
            handleWriteFailure: this.handleWriteFailure);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="cellSink" /> is null.
    /// </exception>
    public ITwoWayBindableValue<T> CreateTwoWay<T>(CellSink<T> cellSink)
    {
        ThrowHelper.ThrowIfNull(argument: cellSink, paramName: nameof(cellSink));

        return cellSink.ToTwoWayImpl(
            scheduler: this.bindingScheduler,
            comparer: null,
            handleWriteFailure: this.handleWriteFailure);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="cellSink" /> or <paramref name="comparer" /> is null.
    /// </exception>
    public ITwoWayBindableValue<T> CreateTwoWay<T>(CellSink<T> cellSink, IEqualityComparer<T> comparer)
    {
        ThrowHelper.ThrowIfNull(argument: cellSink, paramName: nameof(cellSink));
        ThrowHelper.ThrowIfNull(argument: comparer, paramName: nameof(comparer));

        return cellSink.ToTwoWayImpl(
            scheduler: this.bindingScheduler,
            comparer: comparer,
            handleWriteFailure: this.handleWriteFailure);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="cell" />, <paramref name="editsStreamSink" />, or
    ///     <paramref name="errorsCell" /> is null.
    /// </exception>
    public IValidatedBindableValue<T> CreateTwoWay<T>(
        Cell<T> cell,
        StreamSink<T> editsStreamSink,
        Cell<IReadOnlyList<string>> errorsCell)
    {
        ThrowHelper.ThrowIfNull(argument: cell, paramName: nameof(cell));
        ThrowHelper.ThrowIfNull(argument: editsStreamSink, paramName: nameof(editsStreamSink));
        ThrowHelper.ThrowIfNull(argument: errorsCell, paramName: nameof(errorsCell));

        return cell.ToValidatedTwoWayImpl(
            editsStreamSink: editsStreamSink,
            errorsCell: errorsCell,
            scheduler: this.bindingScheduler,
            comparer: null,
            handleWriteFailure: this.handleWriteFailure);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="cell" />, <paramref name="editsStreamSink" />,
    ///     <paramref name="comparer" />, or <paramref name="errorsCell" /> is null.
    /// </exception>
    public IValidatedBindableValue<T> CreateTwoWay<T>(
        Cell<T> cell,
        StreamSink<T> editsStreamSink,
        IEqualityComparer<T> comparer,
        Cell<IReadOnlyList<string>> errorsCell)
    {
        ThrowHelper.ThrowIfNull(argument: cell, paramName: nameof(cell));
        ThrowHelper.ThrowIfNull(argument: editsStreamSink, paramName: nameof(editsStreamSink));
        ThrowHelper.ThrowIfNull(argument: comparer, paramName: nameof(comparer));
        ThrowHelper.ThrowIfNull(argument: errorsCell, paramName: nameof(errorsCell));

        return cell.ToValidatedTwoWayImpl(
            editsStreamSink: editsStreamSink,
            errorsCell: errorsCell,
            scheduler: this.bindingScheduler,
            comparer: comparer,
            handleWriteFailure: this.handleWriteFailure);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="cellSink" /> or <paramref name="errorsCell" /> is null.
    /// </exception>
    public IValidatedBindableValue<T> CreateTwoWay<T>(CellSink<T> cellSink, Cell<IReadOnlyList<string>> errorsCell)
    {
        ThrowHelper.ThrowIfNull(argument: cellSink, paramName: nameof(cellSink));
        ThrowHelper.ThrowIfNull(argument: errorsCell, paramName: nameof(errorsCell));

        return cellSink.ToValidatedTwoWayImpl(
            errorsCell: errorsCell,
            scheduler: this.bindingScheduler,
            comparer: null,
            handleWriteFailure: this.handleWriteFailure);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="cellSink" />, <paramref name="comparer" />, or
    ///     <paramref name="errorsCell" /> is null.
    /// </exception>
    public IValidatedBindableValue<T> CreateTwoWay<T>(
        CellSink<T> cellSink,
        IEqualityComparer<T> comparer,
        Cell<IReadOnlyList<string>> errorsCell)
    {
        ThrowHelper.ThrowIfNull(argument: cellSink, paramName: nameof(cellSink));
        ThrowHelper.ThrowIfNull(argument: comparer, paramName: nameof(comparer));
        ThrowHelper.ThrowIfNull(argument: errorsCell, paramName: nameof(errorsCell));

        return cellSink.ToValidatedTwoWayImpl(
            errorsCell: errorsCell,
            scheduler: this.bindingScheduler,
            comparer: comparer,
            handleWriteFailure: this.handleWriteFailure);
    }

    /// <inheritdoc />
    public IBindableList<T> CreateList<T>(ReactiveList<T> list)
    {
        ThrowHelper.ThrowIfNull(argument: list, paramName: nameof(list));

        return list.ToBindableListImpl(scheduler: this.bindingScheduler);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="firingsStreamSink" /> is null.
    /// </exception>
    public IBindableAction<T> CreateBindableAction<T>(StreamSink<T> firingsStreamSink)
        where T : notnull
    {
        ThrowHelper.ThrowIfNull(argument: firingsStreamSink, paramName: nameof(firingsStreamSink));

        return this.CreateGenericBindableAction(firingsStreamSink: firingsStreamSink, isEnabledCell: null);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="firingsStreamSink" /> or <paramref name="isEnabledCell" />
    ///     is null.
    /// </exception>
    public IBindableAction<T> CreateBindableAction<T>(StreamSink<T> firingsStreamSink, Cell<bool> isEnabledCell)
        where T : notnull
    {
        ThrowHelper.ThrowIfNull(argument: firingsStreamSink, paramName: nameof(firingsStreamSink));
        ThrowHelper.ThrowIfNull(argument: isEnabledCell, paramName: nameof(isEnabledCell));

        return this.CreateGenericBindableAction(
            firingsStreamSink: firingsStreamSink,
            isEnabledCell: isEnabledCell);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="firingsStreamSink" /> is null.
    /// </exception>
    public IBindableAction CreateBindableAction(StreamSink<Unit> firingsStreamSink)
    {
        ThrowHelper.ThrowIfNull(argument: firingsStreamSink, paramName: nameof(firingsStreamSink));

        return new BindableActions.BindableAction(
            firingsStreamSink: firingsStreamSink,
            isEnabledCell: null,
            scheduler: this.bindingScheduler);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="firingsStreamSink" /> or <paramref name="isEnabledCell" />
    ///     is null.
    /// </exception>
    public IBindableAction CreateBindableAction(StreamSink<Unit> firingsStreamSink, Cell<bool> isEnabledCell)
    {
        ThrowHelper.ThrowIfNull(argument: firingsStreamSink, paramName: nameof(firingsStreamSink));
        ThrowHelper.ThrowIfNull(argument: isEnabledCell, paramName: nameof(isEnabledCell));

        return new BindableActions.BindableAction(
            firingsStreamSink: firingsStreamSink,
            isEnabledCell: isEnabledCell,
            scheduler: this.bindingScheduler);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="firingsStreamSink" /> is null.
    /// </exception>
    public IBindableAction<Maybe<T>> CreateBindableAction<T>(StreamSink<Maybe<T>> firingsStreamSink)
        where T : notnull
    {
        ThrowHelper.ThrowIfNull(argument: firingsStreamSink, paramName: nameof(firingsStreamSink));

        return new BindableActions.BindableMaybeAction<T>(
            firingsStreamSink: firingsStreamSink,
            isEnabledCell: null,
            scheduler: this.bindingScheduler);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="firingsStreamSink" /> or <paramref name="isEnabledCell" />
    ///     is null.
    /// </exception>
    public IBindableAction<Maybe<T>> CreateBindableAction<T>(
        StreamSink<Maybe<T>> firingsStreamSink,
        Cell<bool> isEnabledCell)
        where T : notnull
    {
        ThrowHelper.ThrowIfNull(argument: firingsStreamSink, paramName: nameof(firingsStreamSink));
        ThrowHelper.ThrowIfNull(argument: isEnabledCell, paramName: nameof(isEnabledCell));

        return new BindableActions.BindableMaybeAction<T>(
            firingsStreamSink: firingsStreamSink,
            isEnabledCell: isEnabledCell,
            scheduler: this.bindingScheduler);
    }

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
}
