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
    ///     <paramref name="sink" /> is null.
    /// </exception>
    public ITwoWayBindableValue<T> CreateTwoWay<T>(CellSink<T> sink)
    {
        ThrowHelper.ThrowIfNull(argument: sink, paramName: nameof(sink));

        return sink.ToTwoWayImpl(
            scheduler: this.bindingScheduler,
            comparer: null,
            handleWriteFailure: this.handleWriteFailure);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="sink" /> or <paramref name="comparer" /> is null.
    /// </exception>
    public ITwoWayBindableValue<T> CreateTwoWay<T>(CellSink<T> sink, IEqualityComparer<T> comparer)
    {
        ThrowHelper.ThrowIfNull(argument: sink, paramName: nameof(sink));
        ThrowHelper.ThrowIfNull(argument: comparer, paramName: nameof(comparer));

        return sink.ToTwoWayImpl(
            scheduler: this.bindingScheduler,
            comparer: comparer,
            handleWriteFailure: this.handleWriteFailure);
    }

    /// <summary>
    ///     Shows a list cell and a cell sink as a list and its selection, as one pair.
    ///     The view writes the selection into the sink, and so does the correction of
    ///     the pair.
    /// </summary>
    /// <param name="itemsCell">The list, for the items of the control.</param>
    /// <param name="selectedCellSink">The selection, for the selected item of the control.</param>
    /// <returns>The pair. Dispose it.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="itemsCell" /> or <paramref name="selectedCellSink" /> is null.
    /// </exception>
    /// <remarks>
    ///     This member is on this class only, and not on <see cref="IBindableFactory" />.
    ///     A new member of an interface breaks each implementation of it.
    /// </remarks>
    public IBindableSelection<T> CreateSelection<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        CellSink<Maybe<T>> selectedCellSink)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: selectedCellSink, paramName: nameof(selectedCellSink));

        return BindableSelection<T>.Create(
            itemsCell: itemsCell,
            selectedCell: selectedCellSink,
            write: selectedCellSink.Send,
            scheduler: this.bindingScheduler,
            comparer: null,
            handleWriteFailure: this.handleWriteFailure,
            chooseSelection: null);
    }

    /// <summary>
    ///     Shows a list cell and a cell sink as a list and its selection, as one pair.
    ///     The view writes the selection into the sink, and so does the correction of
    ///     the pair.
    /// </summary>
    /// <param name="itemsCell">The list, for the items of the control.</param>
    /// <param name="selectedCellSink">The selection, for the selected item of the control.</param>
    /// <param name="comparer">Compares two items. Two lists compare by reference.</param>
    /// <returns>The pair. Dispose it.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="itemsCell" />, <paramref name="selectedCellSink" />, or <paramref name="comparer" /> is null.
    /// </exception>
    /// <remarks>
    ///     This member is on this class only, and not on <see cref="IBindableFactory" />.
    ///     A new member of an interface breaks each implementation of it.
    /// </remarks>
    public IBindableSelection<T> CreateSelection<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        CellSink<Maybe<T>> selectedCellSink,
        IEqualityComparer<T> comparer)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: selectedCellSink, paramName: nameof(selectedCellSink));
        ThrowHelper.ThrowIfNull(argument: comparer, paramName: nameof(comparer));

        return BindableSelection<T>.Create(
            itemsCell: itemsCell,
            selectedCell: selectedCellSink,
            write: selectedCellSink.Send,
            scheduler: this.bindingScheduler,
            comparer: comparer,
            handleWriteFailure: this.handleWriteFailure,
            chooseSelection: null);
    }

    /// <summary>
    ///     Shows a list cell and a cell sink as a list and its selection, as one pair.
    ///     The view writes the selection into the sink, and so does the correction of
    ///     the pair.
    ///     The selection is not empty while the list holds an item.
    /// </summary>
    /// <param name="itemsCell">The list, for the items of the control.</param>
    /// <param name="selectedCellSink">The selection, for the selected item of the control.</param>
    /// <param name="chooseSelection">
    ///     Gives the item to select where the selection is not valid. The pair calls it
    ///     only for a list that is not empty, in the transaction of the change. It must
    ///     give an item of the list, or the transaction throws.
    /// </param>
    /// <returns>The pair. Dispose it.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="itemsCell" />, <paramref name="selectedCellSink" />, or <paramref name="chooseSelection" /> is null.
    /// </exception>
    /// <remarks>
    ///     This member is on this class only, and not on <see cref="IBindableFactory" />.
    ///     A new member of an interface breaks each implementation of it.
    /// </remarks>
    public IBindableSelection<T> CreateSelection<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        CellSink<Maybe<T>> selectedCellSink,
        Func<SelectionFallback<T>, T> chooseSelection)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: selectedCellSink, paramName: nameof(selectedCellSink));
        ThrowHelper.ThrowIfNull(argument: chooseSelection, paramName: nameof(chooseSelection));

        return BindableSelection<T>.Create(
            itemsCell: itemsCell,
            selectedCell: selectedCellSink,
            write: selectedCellSink.Send,
            scheduler: this.bindingScheduler,
            comparer: null,
            handleWriteFailure: this.handleWriteFailure,
            chooseSelection: chooseSelection);
    }

    /// <summary>
    ///     Shows a list cell and a cell sink as a list and its selection, as one pair.
    ///     The view writes the selection into the sink, and so does the correction of
    ///     the pair.
    ///     The selection is not empty while the list holds an item.
    /// </summary>
    /// <param name="itemsCell">The list, for the items of the control.</param>
    /// <param name="selectedCellSink">The selection, for the selected item of the control.</param>
    /// <param name="chooseSelection">
    ///     Gives the item to select where the selection is not valid. The pair calls it
    ///     only for a list that is not empty, in the transaction of the change. It must
    ///     give an item of the list, or the transaction throws.
    /// </param>
    /// <param name="comparer">Compares two items. Two lists compare by reference.</param>
    /// <returns>The pair. Dispose it.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="itemsCell" />, <paramref name="selectedCellSink" />, <paramref name="chooseSelection" />, or <paramref name="comparer" /> is null.
    /// </exception>
    /// <remarks>
    ///     This member is on this class only, and not on <see cref="IBindableFactory" />.
    ///     A new member of an interface breaks each implementation of it.
    /// </remarks>
    public IBindableSelection<T> CreateSelection<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        CellSink<Maybe<T>> selectedCellSink,
        Func<SelectionFallback<T>, T> chooseSelection,
        IEqualityComparer<T> comparer)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: selectedCellSink, paramName: nameof(selectedCellSink));
        ThrowHelper.ThrowIfNull(argument: chooseSelection, paramName: nameof(chooseSelection));
        ThrowHelper.ThrowIfNull(argument: comparer, paramName: nameof(comparer));

        return BindableSelection<T>.Create(
            itemsCell: itemsCell,
            selectedCell: selectedCellSink,
            write: selectedCellSink.Send,
            scheduler: this.bindingScheduler,
            comparer: comparer,
            handleWriteFailure: this.handleWriteFailure,
            chooseSelection: chooseSelection);
    }

    /// <summary>
    ///     Shows a list cell and a selection cell as a list and its selection, as one
    ///     pair. The view writes the selection into <paramref name="editsStreamSink" />,
    ///     and so does the correction of the pair.
    /// </summary>
    /// <param name="itemsCell">The list, for the items of the control.</param>
    /// <param name="selectedCell">The selection, for the selected item of the control.</param>
    /// <param name="editsStreamSink">Gets each selection that the view writes, and each correction.</param>
    /// <returns>The pair. Dispose it.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="itemsCell" />, <paramref name="selectedCell" />, or <paramref name="editsStreamSink" /> is null.
    /// </exception>
    /// <remarks>
    ///     This member is on this class only, and not on <see cref="IBindableFactory" />.
    ///     A new member of an interface breaks each implementation of it.
    /// </remarks>
    public IBindableSelection<T> CreateSelection<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        Cell<Maybe<T>> selectedCell,
        StreamSink<Maybe<T>> editsStreamSink)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: selectedCell, paramName: nameof(selectedCell));
        ThrowHelper.ThrowIfNull(argument: editsStreamSink, paramName: nameof(editsStreamSink));

        return BindableSelection<T>.Create(
            itemsCell: itemsCell,
            selectedCell: selectedCell,
            write: editsStreamSink.Send,
            scheduler: this.bindingScheduler,
            comparer: null,
            handleWriteFailure: this.handleWriteFailure,
            chooseSelection: null);
    }

    /// <summary>
    ///     Shows a list cell and a selection cell as a list and its selection, as one
    ///     pair. The view writes the selection into <paramref name="editsStreamSink" />,
    ///     and so does the correction of the pair.
    /// </summary>
    /// <param name="itemsCell">The list, for the items of the control.</param>
    /// <param name="selectedCell">The selection, for the selected item of the control.</param>
    /// <param name="editsStreamSink">Gets each selection that the view writes, and each correction.</param>
    /// <param name="comparer">Compares two items. Two lists compare by reference.</param>
    /// <returns>The pair. Dispose it.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="itemsCell" />, <paramref name="selectedCell" />, <paramref name="editsStreamSink" />, or <paramref name="comparer" /> is null.
    /// </exception>
    /// <remarks>
    ///     This member is on this class only, and not on <see cref="IBindableFactory" />.
    ///     A new member of an interface breaks each implementation of it.
    /// </remarks>
    public IBindableSelection<T> CreateSelection<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        Cell<Maybe<T>> selectedCell,
        StreamSink<Maybe<T>> editsStreamSink,
        IEqualityComparer<T> comparer)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: selectedCell, paramName: nameof(selectedCell));
        ThrowHelper.ThrowIfNull(argument: editsStreamSink, paramName: nameof(editsStreamSink));
        ThrowHelper.ThrowIfNull(argument: comparer, paramName: nameof(comparer));

        return BindableSelection<T>.Create(
            itemsCell: itemsCell,
            selectedCell: selectedCell,
            write: editsStreamSink.Send,
            scheduler: this.bindingScheduler,
            comparer: comparer,
            handleWriteFailure: this.handleWriteFailure,
            chooseSelection: null);
    }

    /// <summary>
    ///     Shows a list cell and a selection cell as a list and its selection, as one
    ///     pair. The view writes the selection into <paramref name="editsStreamSink" />,
    ///     and so does the correction of the pair.
    ///     The selection is not empty while the list holds an item.
    /// </summary>
    /// <param name="itemsCell">The list, for the items of the control.</param>
    /// <param name="selectedCell">The selection, for the selected item of the control.</param>
    /// <param name="editsStreamSink">Gets each selection that the view writes, and each correction.</param>
    /// <param name="chooseSelection">
    ///     Gives the item to select where the selection is not valid. The pair calls it
    ///     only for a list that is not empty, in the transaction of the change. It must
    ///     give an item of the list, or the transaction throws.
    /// </param>
    /// <returns>The pair. Dispose it.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="itemsCell" />, <paramref name="selectedCell" />, <paramref name="editsStreamSink" />, or <paramref name="chooseSelection" /> is null.
    /// </exception>
    /// <remarks>
    ///     This member is on this class only, and not on <see cref="IBindableFactory" />.
    ///     A new member of an interface breaks each implementation of it.
    /// </remarks>
    public IBindableSelection<T> CreateSelection<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        Cell<Maybe<T>> selectedCell,
        StreamSink<Maybe<T>> editsStreamSink,
        Func<SelectionFallback<T>, T> chooseSelection)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: selectedCell, paramName: nameof(selectedCell));
        ThrowHelper.ThrowIfNull(argument: editsStreamSink, paramName: nameof(editsStreamSink));
        ThrowHelper.ThrowIfNull(argument: chooseSelection, paramName: nameof(chooseSelection));

        return BindableSelection<T>.Create(
            itemsCell: itemsCell,
            selectedCell: selectedCell,
            write: editsStreamSink.Send,
            scheduler: this.bindingScheduler,
            comparer: null,
            handleWriteFailure: this.handleWriteFailure,
            chooseSelection: chooseSelection);
    }

    /// <summary>
    ///     Shows a list cell and a selection cell as a list and its selection, as one
    ///     pair. The view writes the selection into <paramref name="editsStreamSink" />,
    ///     and so does the correction of the pair.
    ///     The selection is not empty while the list holds an item.
    /// </summary>
    /// <param name="itemsCell">The list, for the items of the control.</param>
    /// <param name="selectedCell">The selection, for the selected item of the control.</param>
    /// <param name="editsStreamSink">Gets each selection that the view writes, and each correction.</param>
    /// <param name="chooseSelection">
    ///     Gives the item to select where the selection is not valid. The pair calls it
    ///     only for a list that is not empty, in the transaction of the change. It must
    ///     give an item of the list, or the transaction throws.
    /// </param>
    /// <param name="comparer">Compares two items. Two lists compare by reference.</param>
    /// <returns>The pair. Dispose it.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="itemsCell" />, <paramref name="selectedCell" />, <paramref name="editsStreamSink" />, <paramref name="chooseSelection" />, or <paramref name="comparer" /> is null.
    /// </exception>
    /// <remarks>
    ///     This member is on this class only, and not on <see cref="IBindableFactory" />.
    ///     A new member of an interface breaks each implementation of it.
    /// </remarks>
    public IBindableSelection<T> CreateSelection<T>(
        Cell<IReadOnlyList<T>> itemsCell,
        Cell<Maybe<T>> selectedCell,
        StreamSink<Maybe<T>> editsStreamSink,
        Func<SelectionFallback<T>, T> chooseSelection,
        IEqualityComparer<T> comparer)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: selectedCell, paramName: nameof(selectedCell));
        ThrowHelper.ThrowIfNull(argument: editsStreamSink, paramName: nameof(editsStreamSink));
        ThrowHelper.ThrowIfNull(argument: chooseSelection, paramName: nameof(chooseSelection));
        ThrowHelper.ThrowIfNull(argument: comparer, paramName: nameof(comparer));

        return BindableSelection<T>.Create(
            itemsCell: itemsCell,
            selectedCell: selectedCell,
            write: editsStreamSink.Send,
            scheduler: this.bindingScheduler,
            comparer: comparer,
            handleWriteFailure: this.handleWriteFailure,
            chooseSelection: chooseSelection);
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
