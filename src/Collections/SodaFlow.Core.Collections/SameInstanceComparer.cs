using System.Collections.Generic;
using System.Runtime.CompilerServices;
#if !NETFRAMEWORK
using System;
#endif

#if NET
using System.Runtime.InteropServices;

#elif NETSTANDARD
using System.Reflection;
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
///         .NET Framework, which cannot tell a type with no references, each value
///         type is never equal. The netstandard2.0 build asks the runtime, one time
///         for each type. A runtime that cannot tell gives the answer of .NET
///         Framework.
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

    /// <summary>
    ///     True when this comparer compares two values of the type by their bytes.
    ///     That is a value type with no references, on each runtime but .NET
    ///     Framework.
    /// </summary>
    /// <remarks>The JIT makes this property a constant for each type.</remarks>
    internal static bool ComparesBytes =>
#if NET
        typeof(T).IsValueType && !RuntimeHelpers.IsReferenceOrContainsReferences<T>();
#elif NETSTANDARD
        Layout.HasNoReferences;
#else
        false;
#endif

#if !NETFRAMEWORK
    /// <inheritdoc />
    /// <remarks>
    ///     The JIT removes each test of the type and of its size, thus a value type
    ///     gets no box, and the code for each type has one path.
    /// </remarks>
    public bool Equals(T? x, T? y) =>
        typeof(T).IsValueType ? ComparesBytes && HaveSameValue(x: ref x, y: ref y) : ReferenceEquals(objA: x, objB: y);

    /// <summary>
    ///     True when two values have the same bytes. Call this only when
    ///     <see cref="ComparesBytes" /> is true.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The Equals of a primitive integer, a char, and a Guid compares the
    ///         bytes. Such a type thus uses its default comparer, which is fastest.
    ///     </para>
    ///     <para>
    ///         The two values come by reference. A caller that has each value in a
    ///         local, such as an out parameter, gives that local. This code then
    ///         reads the bytes where they are, and the JIT does not copy them.
    ///     </para>
    ///     <para>
    ///         Each method of the comparison is inlined. The JIT removes the tests
    ///         of the type and of its size only after it inlines the method. Without
    ///         the attribute, it does not inline a method of this size, and each
    ///         comparison then costs a call.
    ///     </para>
    /// </remarks>
    // ReSharper disable NullableWarningSuppressionIsUsed - A value type is not null, and netstandard2.0 has no AllowNull on Equals.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool HaveSameValue(ref T? x, ref T? y) =>
        EqualsComparesBytes ? EqualityComparer<T>.Default.Equals(x: x!, y: y!) : HaveSameBytes(x: ref x, y: ref y);
    // ReSharper restore NullableWarningSuppressionIsUsed
#else
    /// <inheritdoc />
    /// <remarks>The JIT removes the test of the type, thus a value type gets no box.</remarks>
    public bool Equals(T? x, T? y) => !typeof(T).IsValueType && ReferenceEquals(objA: x, objB: y);
#endif

    /// <inheritdoc />
    public int GetHashCode(T obj) => typeof(T).IsValueType ? 0 : RuntimeHelpers.GetHashCode(obj);

#if !NETFRAMEWORK
    /// <summary>True when the default Equals of the type compares its bytes.</summary>
    private static bool EqualsComparesBytes =>
        typeof(T) == typeof(int)
        || typeof(T) == typeof(uint)
        || typeof(T) == typeof(long)
        || typeof(T) == typeof(ulong)
        || typeof(T) == typeof(short)
        || typeof(T) == typeof(ushort)
        || typeof(T) == typeof(byte)
        || typeof(T) == typeof(sbyte)
        || typeof(T) == typeof(char)
        || typeof(T) == typeof(nint)
        || typeof(T) == typeof(nuint)
        || typeof(T) == typeof(Guid);

    /// <summary>True when the bytes of two values of a type with no references are the same.</summary>
    /// <remarks>
    ///     A type of 1, 2, 4, or 8 bytes compares as one integer. A type of 12
    ///     bytes compares as an integer of 8 bytes and one of 4 bytes, and a type
    ///     of 16 bytes as two integers of 8 bytes. Each other size compares as a
    ///     span of bytes, or on netstandard2.0, which cannot make a span of a
    ///     reference, as integers of 8 bytes and then single bytes.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HaveSameBytes(ref T? x, ref T? y)
    {
        ref byte left = ref Unsafe.As<T?, byte>(ref x);
        ref byte right = ref Unsafe.As<T?, byte>(ref y);

        return Unsafe.SizeOf<T>() switch
        {
            1 => left == right,
            2 => Read<ushort>(source: ref left, offset: 0) == Read<ushort>(source: ref right, offset: 0),
            4 => Read<uint>(source: ref left, offset: 0) == Read<uint>(source: ref right, offset: 0),
            8 => Read<ulong>(source: ref left, offset: 0) == Read<ulong>(source: ref right, offset: 0),
            12 => ((Read<ulong>(source: ref left, offset: 0) ^ Read<ulong>(source: ref right, offset: 0))
                    | (Read<uint>(source: ref left, offset: 8) ^ Read<uint>(source: ref right, offset: 8)))
                == 0,
            16 => ((Read<ulong>(source: ref left, offset: 0) ^ Read<ulong>(source: ref right, offset: 0))
                    | (Read<ulong>(source: ref left, offset: 8) ^ Read<ulong>(source: ref right, offset: 8)))
                == 0,
#if NET
            _ => MemoryMarshal.CreateReadOnlySpan(reference: ref left, length: Unsafe.SizeOf<T>())
                .SequenceEqual(MemoryMarshal.CreateReadOnlySpan(reference: ref right, length: Unsafe.SizeOf<T>()))
#else
            _ => HaveSameBytes(left: ref left, right: ref right, length: Unsafe.SizeOf<T>())
#endif
        };
    }
#if NETSTANDARD

    /// <summary>True when the bytes at the two places are the same, over the length.</summary>
    private static bool HaveSameBytes(ref byte left, ref byte right, int length)
    {
        int offset = 0;

        for (; offset + sizeof(ulong) <= length; offset += sizeof(ulong))
        {
            if (Read<ulong>(source: ref left, offset: offset) != Read<ulong>(source: ref right, offset: offset))
            {
                return false;
            }
        }

        for (; offset < length; offset++)
        {
            if (Unsafe.Add(source: ref left, elementOffset: offset)
                != Unsafe.Add(source: ref right, elementOffset: offset))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    ///     The answer of the runtime for the type, read one time. The static field
    ///     of a generic class has one value for each type, and the JIT reads it as
    ///     a constant after the first use.
    /// </summary>
    private static class Layout
    {
        internal static readonly bool HasNoReferences =
            typeof(T).IsValueType && !RuntimeReferences.Contain(typeof(T));
    }
#endif

    /// <summary>Reads an integer at the offset in bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TInteger Read<TInteger>(ref byte source, int offset)
        where TInteger : unmanaged =>
        Unsafe.ReadUnaligned<TInteger>(source: ref Unsafe.Add(source: ref source, elementOffset: offset));
#endif
}
#if NETSTANDARD

/// <summary>
///     Asks the runtime whether a type holds references, where the runtime can
///     tell. .NET Core 2.0 and later have the method that answers. netstandard2.0
///     does not have it, thus this code finds it by reflection, one time.
/// </summary>
file static class RuntimeReferences
{
    // The method of the runtime, or null where the runtime does not have it, as on an old Mono.
    private static readonly MethodInfo? IsReferenceOrContainsReferences =
        typeof(RuntimeHelpers).GetMethod(
            name: "IsReferenceOrContainsReferences",
            bindingAttr: BindingFlags.Public | BindingFlags.Static);

    /// <summary>
    ///     True when the type is a reference or holds one, and also when the runtime
    ///     cannot tell. The careful answer keeps the comparison of .NET Framework.
    /// </summary>
    internal static bool Contain(Type type)
    {
        if (IsReferenceOrContainsReferences is not { IsGenericMethodDefinition: true } method)
        {
            return true;
        }

        try
        {
            return method.MakeGenericMethod(type).Invoke(obj: null, parameters: null) is not false;
        }
        catch (Exception exception) when (exception is InvalidOperationException
                                              or NotSupportedException
                                              or TargetInvocationException
                                              or ArgumentException)
        {
            return true;
        }
    }
}
#endif
