using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow.Bindable.ObjectModel;

/// <summary>
///     Factory methods that give you a bindable. A caller can supply an
///     <see cref="IBindingScheduler" /> through the constructor, thus a test can
///     replace it.
/// </summary>
/// <remarks>
///     A comparer and an enablement cell each have a pair of members. One member
///     does not take the argument, and the other member requires it. Thus, no
///     member uses <see langword="null" /> to mean a default.
/// </remarks>
[PublicAPI]
public interface IBindableFactory
{
    /// <summary>
    ///     Shows a cell as a bindable property that a caller cannot write. The default
    ///     equality comparer of <typeparamref name="T" /> tells if the value changed.
    /// </summary>
    /// <param name="cell">The cell that the property shows.</param>
    IOneWayBindableValue<T> CreateOneWay<T>(Cell<T> cell);

    /// <summary>
    ///     Shows a cell as a bindable property that a caller cannot write.
    /// </summary>
    /// <param name="cell">The cell that the property shows.</param>
    /// <param name="comparer">Tells if the value changed.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="comparer" /> is null.
    /// </exception>
    IOneWayBindableValue<T> CreateOneWay<T>(Cell<T> cell, IEqualityComparer<T> comparer);

    /// <summary>
    ///     Shows a cell as a two-way bindable property, and sends the writes of the
    ///     view into <paramref name="editsStreamSink" />. The default equality
    ///     comparer of <typeparamref name="T" /> tells if a value changed.
    /// </summary>
    /// <param name="cell">The cell that the property shows.</param>
    /// <param name="editsStreamSink">The sink that gets the writes of the view.</param>
    ITwoWayBindableValue<T> CreateTwoWay<T>(Cell<T> cell, StreamSink<T> editsStreamSink);

    /// <summary>
    ///     Shows a cell as a two-way bindable property, and sends the writes of the
    ///     view into <paramref name="editsStreamSink" />.
    /// </summary>
    /// <param name="cell">The cell that the property shows.</param>
    /// <param name="editsStreamSink">The sink that gets the writes of the view.</param>
    /// <param name="comparer">Tells if a value changed.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="comparer" /> is null.
    /// </exception>
    ITwoWayBindableValue<T> CreateTwoWay<T>(
        Cell<T> cell,
        StreamSink<T> editsStreamSink,
        IEqualityComparer<T> comparer);

    /// <summary>
    ///     Shows a cell sink as a two-way bindable property. This is the simplest
    ///     condition. The view is the only writer, and the sink holds the value that
    ///     is the authority. The default equality comparer of
    ///     <typeparamref name="T" /> tells if a value changed.
    /// </summary>
    /// <param name="cellSink">The sink that the property shows and writes.</param>
    ITwoWayBindableValue<T> CreateTwoWay<T>(CellSink<T> cellSink);

    /// <summary>
    ///     Shows a cell sink as a two-way bindable property. This is the simplest
    ///     condition. The view is the only writer, and the sink holds the value that
    ///     is the authority.
    /// </summary>
    /// <param name="cellSink">The sink that the property shows and writes.</param>
    /// <param name="comparer">Tells if a value changed.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="comparer" /> is null.
    /// </exception>
    ITwoWayBindableValue<T> CreateTwoWay<T>(CellSink<T> cellSink, IEqualityComparer<T> comparer);

    /// <summary>
    ///     Shows a cell as a two-way bindable property with its errors, and sends the
    ///     writes of the view into <paramref name="editsStreamSink" />. The default
    ///     equality comparer of <typeparamref name="T" /> tells if a value changed.
    /// </summary>
    /// <param name="cell">The cell that the property shows.</param>
    /// <param name="editsStreamSink">The sink that gets the writes of the view.</param>
    /// <param name="errorsCell">The errors of the value, which the graph decides.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="errorsCell" /> is null.
    /// </exception>
    /// <remarks>
    ///     The graph decides the errors. A wrong value stays in the cell, unless the
    ///     graph refuses it. The errors arrive in a job after the job of the value.
    ///     That is a second job for the transaction, where each other bindable gives
    ///     one job for each transaction and scheduler. Thus, a handler of
    ///     <c>PropertyChanged</c> of <c>Value</c> that reads the errors gets the
    ///     errors from before that transaction. Use one errors cell for each
    ///     validated property. A rule over two fields puts its error in the errors
    ///     cell of the property that shows it.
    /// </remarks>
    IValidatedBindableValue<T> CreateTwoWay<T>(
        Cell<T> cell,
        StreamSink<T> editsStreamSink,
        Cell<IReadOnlyList<string>> errorsCell);

    /// <summary>
    ///     Shows a cell as a two-way bindable property with its errors, and sends the
    ///     writes of the view into <paramref name="editsStreamSink" />.
    /// </summary>
    /// <param name="cell">The cell that the property shows.</param>
    /// <param name="editsStreamSink">The sink that gets the writes of the view.</param>
    /// <param name="comparer">Tells if a value changed.</param>
    /// <param name="errorsCell">The errors of the value, which the graph decides.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="comparer" /> or <paramref name="errorsCell" /> is null.
    /// </exception>
    /// <remarks>
    ///     The graph decides the errors. A wrong value stays in the cell, unless the
    ///     graph refuses it. The errors arrive in a job after the job of the value.
    ///     That is a second job for the transaction, where each other bindable gives
    ///     one job for each transaction and scheduler. Thus, a handler of
    ///     <c>PropertyChanged</c> of <c>Value</c> that reads the errors gets the
    ///     errors from before that transaction. Use one errors cell for each
    ///     validated property. A rule over two fields puts its error in the errors
    ///     cell of the property that shows it.
    /// </remarks>
    IValidatedBindableValue<T> CreateTwoWay<T>(
        Cell<T> cell,
        StreamSink<T> editsStreamSink,
        IEqualityComparer<T> comparer,
        Cell<IReadOnlyList<string>> errorsCell);

    /// <summary>
    ///     Shows a cell sink as a two-way bindable property with its errors. The view
    ///     is the only writer, and the sink holds the value that is the authority.
    ///     The default equality comparer of <typeparamref name="T" /> tells if a value
    ///     changed.
    /// </summary>
    /// <param name="cellSink">The sink that the property shows and writes.</param>
    /// <param name="errorsCell">The errors of the value, which the graph decides.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="errorsCell" /> is null.
    /// </exception>
    /// <remarks>
    ///     The graph decides the errors. A wrong value stays in the cell, unless the
    ///     graph refuses it. The errors arrive in a job after the job of the value.
    ///     That is a second job for the transaction, where each other bindable gives
    ///     one job for each transaction and scheduler. Thus, a handler of
    ///     <c>PropertyChanged</c> of <c>Value</c> that reads the errors gets the
    ///     errors from before that transaction. Use one errors cell for each
    ///     validated property. A rule over two fields puts its error in the errors
    ///     cell of the property that shows it.
    /// </remarks>
    IValidatedBindableValue<T> CreateTwoWay<T>(CellSink<T> cellSink, Cell<IReadOnlyList<string>> errorsCell);

    /// <summary>
    ///     Shows a cell sink as a two-way bindable property with its errors. The view
    ///     is the only writer, and the sink holds the value that is the authority.
    /// </summary>
    /// <param name="cellSink">The sink that the property shows and writes.</param>
    /// <param name="comparer">Tells if a value changed.</param>
    /// <param name="errorsCell">The errors of the value, which the graph decides.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="comparer" /> or <paramref name="errorsCell" /> is null.
    /// </exception>
    /// <remarks>
    ///     The graph decides the errors. A wrong value stays in the cell, unless the
    ///     graph refuses it. The errors arrive in a job after the job of the value.
    ///     That is a second job for the transaction, where each other bindable gives
    ///     one job for each transaction and scheduler. Thus, a handler of
    ///     <c>PropertyChanged</c> of <c>Value</c> that reads the errors gets the
    ///     errors from before that transaction. Use one errors cell for each
    ///     validated property. A rule over two fields puts its error in the errors
    ///     cell of the property that shows it.
    /// </remarks>
    IValidatedBindableValue<T> CreateTwoWay<T>(
        CellSink<T> cellSink,
        IEqualityComparer<T> comparer,
        Cell<IReadOnlyList<string>> errorsCell);

    /// <summary>
    ///     Shows a list, such as the result of <c>Map</c>, to a list control. The control
    ///     gets each change by position, on the binding thread, and keeps the rows, the
    ///     selection, and the scroll position of each item that stays.
    /// </summary>
    /// <param name="list">The list to show.</param>
    /// <exception cref="ArgumentNullException"><paramref name="list" /> is null.</exception>
    /// <remarks>
    ///     Bind <c>ItemsSource</c> to the result, with no <c>.Value</c>. The list does not
    ///     own <paramref name="list" />: dispose the two.
    /// </remarks>
    IBindableList<T> CreateList<T>(ReactiveList<T> list);

    /// <summary>
    ///     Shows a sink that exists as a command that carries its
    ///     <c>CommandParameter</c>. The command is always available.
    /// </summary>
    /// <param name="firingsStreamSink">The sink that gets each parameter.</param>
    /// <remarks>
    ///     <para>
    ///         For a <c>StreamSink&lt;Unit&gt;</c> the compiler selects the overload
    ///         with no type parameter, whose command ignores its
    ///         <c>CommandParameter</c>. For a <c>StreamSink&lt;Maybe&lt;T&gt;&gt;</c>
    ///         it selects the overload whose command accepts a null, a value, or a
    ///         <see cref="Maybe{T}" />.
    ///     </para>
    ///     <para>
    ///         A method that is generic in <typeparamref name="T" />, or a call with
    ///         the type argument written, comes to this overload with each type. A
    ///         command whose parameter must be a <c>Unit</c> or a
    ///         <see cref="Maybe{T}" /> throws at each <c>Execute</c> from a view,
    ///         because no binding gives such a parameter. Thus,
    ///         <see cref="BindableFactory" /> builds the command that ignores its
    ///         parameter for <c>Unit</c>, and throws for a <see cref="Maybe{T}" />.
    ///     </para>
    /// </remarks>
    /// <exception cref="System.ArgumentException">
    ///     <typeparamref name="T" /> is a <see cref="Maybe{T}" />. Call the overload
    ///     for a <c>StreamSink&lt;Maybe&lt;T&gt;&gt;</c>.
    /// </exception>
    IBindableAction<T> CreateBindableAction<T>(StreamSink<T> firingsStreamSink)
        where T : notnull;

    /// <summary>
    ///     Shows a sink that exists as a command that carries its
    ///     <c>CommandParameter</c>.
    /// </summary>
    /// <param name="firingsStreamSink">The sink that gets each parameter.</param>
    /// <param name="isEnabledCell">Tells when the command is available.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="isEnabledCell" /> is null.
    /// </exception>
    /// <exception cref="System.ArgumentException">
    ///     <typeparamref name="T" /> is a <see cref="Maybe{T}" />. Call the overload
    ///     for a <c>StreamSink&lt;Maybe&lt;T&gt;&gt;</c>.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         For a <c>StreamSink&lt;Unit&gt;</c> the compiler selects the overload
    ///         with no type parameter, whose command ignores its
    ///         <c>CommandParameter</c>. For a <c>StreamSink&lt;Maybe&lt;T&gt;&gt;</c>
    ///         it selects the overload whose command accepts a null, a value, or a
    ///         <see cref="Maybe{T}" />.
    ///     </para>
    ///     <para>
    ///         A method that is generic in <typeparamref name="T" />, or a call with
    ///         the type argument written, comes to this overload with each type. A
    ///         command whose parameter must be a <c>Unit</c> or a
    ///         <see cref="Maybe{T}" /> throws at each <c>Execute</c> from a view,
    ///         because no binding gives such a parameter. Thus,
    ///         <see cref="BindableFactory" /> builds the command that ignores its
    ///         parameter for <c>Unit</c>, and throws for a <see cref="Maybe{T}" />.
    ///     </para>
    /// </remarks>
    IBindableAction<T> CreateBindableAction<T>(StreamSink<T> firingsStreamSink, Cell<bool> isEnabledCell)
        where T : notnull;

    /// <summary>
    ///     Shows a sink that exists as a command with no parameter. Use this when you
    ///     build the graph on the sink and then attach the command to it. The command
    ///     is always available.
    /// </summary>
    /// <param name="firingsStreamSink">The sink that gets a value for each firing.</param>
    IBindableAction CreateBindableAction(StreamSink<Unit> firingsStreamSink);

    /// <summary>
    ///     Shows a sink that exists as a command with no parameter. Use this when you
    ///     build the graph on the sink and then attach the command to it.
    /// </summary>
    /// <param name="firingsStreamSink">The sink that gets a value for each firing.</param>
    /// <param name="isEnabledCell">Tells when the command is available.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="isEnabledCell" /> is null.
    /// </exception>
    IBindableAction CreateBindableAction(StreamSink<Unit> firingsStreamSink, Cell<bool> isEnabledCell);

    /// <summary>
    ///     Shows a sink that exists as a command with an optional parameter. The
    ///     <c>CommandParameter</c> can be <see langword="null" />, an object of type
    ///     <typeparamref name="T" />, or a <see cref="Maybe{T}" />. The command is
    ///     always available.
    /// </summary>
    /// <param name="firingsStreamSink">The sink that gets each parameter.</param>
    IBindableAction<Maybe<T>> CreateBindableAction<T>(StreamSink<Maybe<T>> firingsStreamSink)
        where T : notnull;

    /// <summary>
    ///     Shows a sink that exists as a command with an optional parameter. The
    ///     <c>CommandParameter</c> can be <see langword="null" />, an object of type
    ///     <typeparamref name="T" />, or a <see cref="Maybe{T}" />.
    /// </summary>
    /// <param name="firingsStreamSink">The sink that gets each parameter.</param>
    /// <param name="isEnabledCell">Tells when the command is available.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="isEnabledCell" /> is null.
    /// </exception>
    IBindableAction<Maybe<T>> CreateBindableAction<T>(
        StreamSink<Maybe<T>> firingsStreamSink,
        Cell<bool> isEnabledCell)
        where T : notnull;
}
