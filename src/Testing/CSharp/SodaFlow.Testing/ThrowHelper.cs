using System;

namespace SodaFlow.Testing;

// The runtime has ArgumentNullException.ThrowIfNull from net6.0, and ObjectDisposedException.ThrowIf
// from net7.0. The analyzers of the net8.0 build tell the code to use them, and not an explicit throw.
// The net472 and netstandard2.0 builds do not have them. SodaFlow.Core has the same helpers, but this
// package uses only the public API of SodaFlow.
internal static class ThrowHelper
{
    internal static void ThrowIfNull(object? argument, string paramName)
    {
#if NET6_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(argument: argument, paramName: paramName);
#else
        if (argument is null)
        {
            throw new ArgumentNullException(paramName);
        }
#endif
    }

    internal static void ThrowIfDisposed(bool condition, object instance)
    {
#if NET7_0_OR_GREATER
        ObjectDisposedException.ThrowIf(condition: condition, instance: instance);
#else
        if (condition)
        {
            throw new ObjectDisposedException(instance.GetType().FullName);
        }
#endif
    }
}
