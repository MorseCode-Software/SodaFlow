using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     A <see cref="Behavior{T}" /> as a covariant type. A behavior of values of a
///     reference type is also an <see cref="IBehavior{T}" /> of each base type of that
///     type. The <c>Widen</c> operation takes this interface.
/// </summary>
/// <remarks>
///     Only <see cref="Behavior{T}" /> implements this interface. It has an internal
///     member, thus a type outside SodaFlow cannot implement it.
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
///     Only <see cref="Cell{T}" /> implements this interface. It has an internal
///     member, thus a type outside SodaFlow cannot implement it.
/// </remarks>
/// <typeparam name="T">The type of the value.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
public interface ICell<out T> : IBehavior<T>
{
    // Gives this cell as a cell of TBase. See IBehavior<T>.
    internal Cell<TBase> WidenCell<TBase>();
}

/// <summary>
///     A <see cref="Stream{T}" /> as a covariant type. A stream of values of a
///     reference type is also an <see cref="IStream{T}" /> of each base type of that
///     type. The <c>Widen</c> operation takes this interface.
/// </summary>
/// <remarks>
///     Only <see cref="Stream{T}" /> implements this interface. It has an internal
///     member, thus a type outside SodaFlow cannot implement it.
/// </remarks>
/// <typeparam name="T">The type of values fired by the stream.</typeparam>
[PublicAPI]
public interface IStream<out T>
{
    // Gives this stream as a stream of TBase. See IBehavior<T>.
    internal Stream<TBase> WidenStream<TBase>();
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
