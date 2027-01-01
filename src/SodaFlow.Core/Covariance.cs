using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     A <see cref="Behavior{T}" /> as a covariant type. A behavior of values of a
///     reference type is also an <see cref="IBehavior{T}" /> of each base type of that
///     type. The <c>Widen</c> operation takes this interface.
/// </summary>
/// <remarks>
///     Only <see cref="Behavior{T}" /> implements this interface. A type outside
///     SodaFlow cannot implement it.
/// </remarks>
/// <typeparam name="T">The type of values in the behavior.</typeparam>
[PublicAPI]
public interface IBehavior<out T>
{
    // Gives this behavior as a behavior of TBase. The variance of the interface lets a caller have
    // an IBehavior<TBase> only if TBase is a base type of T.
    internal Behavior<TBase> WidenBehavior<TBase>();
}

/// <summary>
///     A <see cref="Cell{T}" /> as a covariant type. A cell of values of a reference
///     type is also an <see cref="ICell{T}" /> of each base type of that type. The
///     <c>Widen</c> operation takes this interface.
/// </summary>
/// <remarks>
///     Only <see cref="Cell{T}" /> implements this interface. A type outside
///     SodaFlow cannot implement it.
/// </remarks>
/// <typeparam name="T">The type of the value.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
public interface ICell<out T> : IBehavior<T>
{
    // Gives this cell as a cell of TBase. See IBehavior<T>.
    internal Cell<TBase> WidenCell<TBase>();

    // Gives this cell to the visitor as a cell of its own type. Thus, an operator that takes an
    // ICell<T> uses the cell with no map and no copy.
    internal TResult Accept<TResult>(ICellVisitor<T, TResult> visitor);
}

/// <summary>
///     An operation on a cell, generic over the type of the values of that cell.
///     <see cref="ICell{T}" /> gives the cell as a <see cref="Cell{T}" /> of its own
///     type. Thus, the operation needs no map to <typeparamref name="T" />.
/// </summary>
/// <typeparam name="T">The type that the values of the cell have.</typeparam>
/// <typeparam name="TResult">The type of the result of the operation.</typeparam>
internal interface ICellVisitor<in T, out TResult>
{
    TResult Visit<TActual>(Cell<TActual> cell)
        where TActual : T;
}

/// <summary>
///     A <see cref="Stream{T}" /> as a covariant type. A stream of values of a
///     reference type is also an <see cref="IStream{T}" /> of each base type of that
///     type. The <c>Widen</c> operation takes this interface.
/// </summary>
/// <remarks>
///     Only <see cref="Stream{T}" /> implements this interface. A type outside
///     SodaFlow cannot implement it.
/// </remarks>
/// <typeparam name="T">The type of values fired by the stream.</typeparam>
[PublicAPI]
public interface IStream<out T>
{
    // Gives this stream as a stream of TBase. See IBehavior<T>.
    internal Stream<TBase> WidenStream<TBase>();

    // Gives this stream to the visitor as a stream of its own type. See ICell<T>.
    internal TResult Accept<TResult>(IStreamVisitor<T, TResult> visitor);
}

/// <summary>
///     An operation on a stream, generic over the type of the values of that
///     stream. <see cref="IStream{T}" /> gives the stream as a
///     <see cref="Stream{T}" /> of its own type. Thus, the operation needs no
///     map to <typeparamref name="T" />.
/// </summary>
/// <typeparam name="T">The type that the values of the stream have.</typeparam>
/// <typeparam name="TResult">The type of the result of the operation.</typeparam>
internal interface IStreamVisitor<in T, out TResult>
{
    TResult Visit<TActual>(Stream<TActual> stream)
        where TActual : T;
}

internal static class WidenInternal
{
    internal static Behavior<TBase> WidenImpl<TBase>(this IBehavior<TBase> behavior) => behavior.WidenBehavior<TBase>();

    internal static Cell<TBase> WidenImpl<TBase>(this ICell<TBase> cell) => cell.WidenCell<TBase>();

    internal static Stream<TBase> WidenImpl<TBase>(this IStream<TBase> stream) => stream.WidenStream<TBase>();

    // The function of the map that Widen makes. The value is a T, and TBase is a base type of T.
    // Thus, the cast does not fail.
    // ReSharper disable once NullableWarningSuppressionIsUsed - A null of T is also a null of TBase.
    internal static TBase As<T, TBase>(T value) => (TBase)(object)value!;
}
