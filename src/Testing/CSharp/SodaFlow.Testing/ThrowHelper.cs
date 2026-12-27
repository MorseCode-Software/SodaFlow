using System;

namespace SodaFlow.Testing;

// The runtime has ArgumentNullException.ThrowIfNull from net6.0. The net472 and netstandard2.0 builds
// do not have it. SodaFlow.Core has the same helper, but this package uses only the public API of
// SodaFlow.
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
}
