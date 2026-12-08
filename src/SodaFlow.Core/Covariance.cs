using System;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     A <see cref="Behavior{T}" /> as a covariant type. A behavior of values of a
///     reference type is also an <see cref="IBehavior{T}" /> of each base type of that
///     type. The <c>Upcast</c> operation takes this interface.
/// </summary>
/// <remarks>
///     Do not implement this interface. <c>Upcast</c> throws
///     <see cref="ArgumentException" /> for an object that is not a
///     <see cref="Behavior{T}" />.
/// </remarks>
/// <typeparam name="T">The type of values in the behavior.</typeparam>
[PublicAPI]
public interface IBehavior<out T>;

/// <summary>
///     A <see cref="Cell{T}" /> as a covariant type. A cell of values of a reference
///     type is also an <see cref="ICell{T}" /> of each base type of that type. The
///     <c>Upcast</c> operation takes this interface.
/// </summary>
/// <remarks>
///     Do not implement this interface. <c>Upcast</c> throws
///     <see cref="ArgumentException" /> for an object that is not a
///     <see cref="Cell{T}" />.
/// </remarks>
/// <typeparam name="T">The type of the value.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
public interface ICell<out T> : IBehavior<T>;

/// <summary>
///     A <see cref="Stream{T}" /> as a covariant type. A stream of values of a
///     reference type is also an <see cref="IStream{T}" /> of each base type of that
///     type. The <c>Upcast</c> operation takes this interface.
/// </summary>
/// <remarks>
///     Do not implement this interface. <c>Upcast</c> throws
///     <see cref="ArgumentException" /> for an object that is not a
///     <see cref="Stream{T}" />.
/// </remarks>
/// <typeparam name="T">The type of values fired by the stream.</typeparam>
[PublicAPI]
public interface IStream<out T>;

// Behavior<T> implements this. The interface is not generic in T. Thus, code that has only an
// IBehavior<TBase> can make the map from T to TBase.
internal interface IUpcastBehavior
{
    Behavior<TBase> UpcastBehavior<TBase>();
}

// Cell<T> implements this. See IUpcastBehavior.
internal interface IUpcastCell
{
    Cell<TBase> UpcastCell<TBase>();
}

// Stream<T> implements this. See IUpcastBehavior.
internal interface IUpcastStream
{
    Stream<TBase> UpcastStream<TBase>();
}

internal static class UpcastInternal
{
    internal static Behavior<TBase> UpcastImpl<TBase>(this IBehavior<TBase> behavior) =>
        behavior is IUpcastBehavior upcast
            ? upcast.UpcastBehavior<TBase>()
            : throw NotFromSodaFlow(typeName: "Behavior<T>", paramName: nameof(behavior));

    internal static Cell<TBase> UpcastImpl<TBase>(this ICell<TBase> cell) =>
        cell is IUpcastCell upcast
            ? upcast.UpcastCell<TBase>()
            : throw NotFromSodaFlow(typeName: "Cell<T>", paramName: nameof(cell));

    internal static Stream<TBase> UpcastImpl<TBase>(this IStream<TBase> stream) =>
        stream is IUpcastStream upcast
            ? upcast.UpcastStream<TBase>()
            : throw NotFromSodaFlow(typeName: "Stream<T>", paramName: nameof(stream));

    // The function of the map that an upcast makes. The value is a T, and TBase is a base type of T.
    // Thus, the cast does not fail.
    // ReSharper disable once NullableWarningSuppressionIsUsed - A null of T is also a null of TBase.
    internal static TBase As<T, TBase>(T value) => (TBase)(object)value!;

    private static ArgumentException NotFromSodaFlow(string typeName, string paramName) =>
        new(message: $"Upcast takes only a {typeName} of SodaFlow.", paramName: paramName);
}
