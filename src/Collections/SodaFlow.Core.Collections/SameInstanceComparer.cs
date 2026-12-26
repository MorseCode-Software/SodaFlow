using System.Collections.Generic;
using System.Runtime.CompilerServices;
#if NET
using System;
using System.Runtime.InteropServices;
#endif

namespace SodaFlow.Collections;

/// <summary>
///     The comparer of the values in the maps of the store. Two values of a class
///     are equal only when they are one instance. Two values of a value type with
///     no references are equal only when their bytes are the same.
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
///         A value type has no instance. When it holds no references, the same
///         bytes are the same value, whatever its Equals tells. Thus, a write of
///         the same bytes changes nothing, and a write of different bytes replaces
///         the value. Bytes of padding that differ cause a write, which is
///         harmless. A value type that holds references is never equal, because
///         the garbage collector can move an object between the two reads. On
///         .NET Framework and .NET Standard, which cannot tell a type with no
///         references, each value type is never equal.
///     </para>
///     <para>
///         This comparer also does not call Equals of the type. Thus, a write costs
///         one reference test, or one comparison of bytes, in place of a call that
///         can compare each field.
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

#if NET
    /// <inheritdoc />
    /// <remarks>
    ///     The JIT removes each test of the type and of its size, thus a value type
    ///     gets no box, and the code for each type has one path.
    /// </remarks>
    public bool Equals(T? x, T? y) =>
        typeof(T).IsValueType
            ? !RuntimeHelpers.IsReferenceOrContainsReferences<T>() && HaveSameBytes(x: ref x, y: ref y)
            : ReferenceEquals(objA: x, objB: y);
#else
    /// <inheritdoc />
    /// <remarks>The JIT removes the test of the type, thus a value type gets no box.</remarks>
    public bool Equals(T? x, T? y) => !typeof(T).IsValueType && ReferenceEquals(objA: x, objB: y);
#endif

    /// <inheritdoc />
    public int GetHashCode(T obj) => typeof(T).IsValueType ? 0 : RuntimeHelpers.GetHashCode(obj);

#if NET
    /// <summary>True when the bytes of two values of a type with no references are the same.</summary>
    /// <remarks>
    ///     A type of 1, 2, 4, or 8 bytes compares as one integer. Each other size
    ///     compares as a span of bytes.
    /// </remarks>
    private static bool HaveSameBytes(ref T? x, ref T? y)
    {
        ref byte left = ref Unsafe.As<T?, byte>(ref x);
        ref byte right = ref Unsafe.As<T?, byte>(ref y);

        return Unsafe.SizeOf<T>() switch
        {
            1 => left == right,
            2 => Unsafe.ReadUnaligned<ushort>(ref left) == Unsafe.ReadUnaligned<ushort>(ref right),
            4 => Unsafe.ReadUnaligned<uint>(ref left) == Unsafe.ReadUnaligned<uint>(ref right),
            8 => Unsafe.ReadUnaligned<ulong>(ref left) == Unsafe.ReadUnaligned<ulong>(ref right),
            _ => MemoryMarshal.CreateReadOnlySpan(reference: ref left, length: Unsafe.SizeOf<T>())
                .SequenceEqual(MemoryMarshal.CreateReadOnlySpan(reference: ref right, length: Unsafe.SizeOf<T>()))
        };
    }
#endif
}
