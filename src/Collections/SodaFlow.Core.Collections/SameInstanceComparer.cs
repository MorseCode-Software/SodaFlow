using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace SodaFlow.Collections;

/// <summary>
///     The comparer of the values in the maps of the store. Two values are equal
///     only when they are one instance. Two values of a value type are never
///     equal.
/// </summary>
/// <remarks>
///     <para>
///         An immutable dictionary keeps the value that it holds when a write of
///         its key gives an equal value. The default comparer of a type whose
///         Equals compares only an id then keeps the old state after an update,
///         and the readers of the store disagree. With this comparer, a write of
///         a new instance always replaces the value. A write of the same instance
///         changes nothing, and allocates nothing, as before.
///     </para>
///     <para>
///         This comparer also does not call Equals of the type. Thus, a write costs
///         one reference test in place of a call that can compare each field.
///     </para>
/// </remarks>
/// <typeparam name="T">The type of the values.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The summary says what this comparer is for, and the interface's summary does not.
internal sealed class SameInstanceComparer<T> : IEqualityComparer<T>
{
    internal static readonly SameInstanceComparer<T> Instance = new();

    private SameInstanceComparer()
    {
    }

    /// <inheritdoc />
    /// <remarks>The JIT removes the test of the type, thus a value type gets no box.</remarks>
    public bool Equals(T? x, T? y) => !typeof(T).IsValueType && ReferenceEquals(objA: x, objB: y);

    /// <inheritdoc />
    public int GetHashCode(T obj) => typeof(T).IsValueType ? 0 : RuntimeHelpers.GetHashCode(obj);
}
