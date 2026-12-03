using System.Collections.Generic;
using JetBrains.Annotations;
using SodaFlow.Functional;

namespace SodaFlow.Bindable.ObjectModel;

/// <summary>
///     Factory methods that give you a bindable. A caller can supply an
///     <see cref="IBindingScheduler" /> through the constructor, thus a test can
///     replace it.
/// </summary>
[PublicAPI]
public interface IBindableFactory
{
    /// <summary>Shows a cell as a bindable property that a caller cannot write.</summary>
    IOneWayBindableValue<T> CreateOneWay<T>(Cell<T> cell, IEqualityComparer<T>? comparer = null);

    /// <summary>
    ///     Shows a cell as a two-way bindable property, and sends the writes of the
    ///     view into <paramref name="editsStreamSink" />.
    /// </summary>
    ITwoWayBindableValue<T> CreateTwoWay<T>(
        Cell<T> cell,
        StreamSink<T> editsStreamSink,
        IEqualityComparer<T>? comparer = null);

    /// <summary>
    ///     Shows a cell sink as a two-way bindable property. This is the simplest
    ///     condition. The view is the only writer, and the sink holds the value that
    ///     is the authority.
    /// </summary>
    ITwoWayBindableValue<T> CreateTwoWay<T>(CellSink<T> sink, IEqualityComparer<T>? comparer = null);

    /// <summary>
    ///     Shows a sink that exists as a command that carries its
    ///     <c>CommandParameter</c>.
    /// </summary>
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
    IBindableAction<T> CreateBindableAction<T>(StreamSink<T> firingsStreamSink, Cell<bool>? isEnabledCell = null)
        where T : notnull;

    /// <summary>
    ///     Shows a sink that exists as a command with no parameter. Use this when you
    ///     build the graph on the sink and then attach the command to it.
    /// </summary>
    IBindableAction CreateBindableAction(StreamSink<Unit> firingsStreamSink, Cell<bool>? isEnabledCell = null);

    /// <summary>
    ///     Shows a sink that exists as a command with an optional parameter. The
    ///     <c>CommandParameter</c> can be <see langword="null" />, an object of type
    ///     <typeparamref name="T" />, or a <see cref="Maybe{T}" />.
    /// </summary>
    IBindableAction<Maybe<T>> CreateBindableAction<T>(
        StreamSink<Maybe<T>> firingsStreamSink,
        Cell<bool>? isEnabledCell = null)
        where T : notnull;
}
