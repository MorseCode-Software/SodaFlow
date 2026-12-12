using System;

namespace SodaFlow.Functional;

// The runtime has ArgumentNullException.ThrowIfNull from net6.0. The analyzers of the net8.0 build tell
// the code to use it, and not an explicit throw. The net472 and netstandard2.0 builds do not have it.
// Thus, the helper calls the one of the runtime where it exists, and throws the same exception itself
// where it does not. SodaFlow.Core has the same helper. This package does not use SodaFlow.Core.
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
