using System;
using System.Collections.Generic;

namespace SodaFlow.Collections;

/// <summary>
///     The comparer of an order whose caller gives none.
/// </summary>
/// <remarks>
///     <para>
///         For a string it is <see cref="StringComparer.Ordinal" />, and for each
///         other type it is <see cref="Comparer{T}.Default" />. The default
///         comparer of a string reads the culture of the thread at each call. A
///         sorted view keeps its keys in a tree, in the order of the thread that
///         put each key in it. A thread with a different culture then searches that
///         tree with a different order. The search misses, and an edit fails or
///         puts its key in the tree a second time.
///     </para>
///     <para>
///         One type has one instance. Thus, two orders that take the comparer from
///         here are equivalent, and a view does not build again when it gets the
///         second one. A tuple or a record that holds a string still compares
///         that string with the culture of the thread. Give such an order a
///         comparer.
///     </para>
/// </remarks>
/// <typeparam name="T">The type of the sort values, or of the keys.</typeparam>
internal static class DefaultOrderComparer<T>
{
    internal static readonly IComparer<T> Instance =
        typeof(T) == typeof(string) ? (IComparer<T>)StringComparer.Ordinal : Comparer<T>.Default;
}
