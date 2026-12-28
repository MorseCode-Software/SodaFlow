using System;

namespace ListProbe;

/// <summary>The bytes that the UI thread allocated.</summary>
/// <remarks>
///     On .NET 10 this is the count of the thread. .NET Framework has no count for one
///     thread, thus the net481 head reads the count of the application domain. Other
///     threads add to it there, thus a number of that head is an upper bound.
/// </remarks>
public static class Allocation
{
    public static bool IsPerThread =>
#if NET
        true;
#else
        false;
#endif

    public static void Start()
    {
#if !NET
        AppDomain.MonitoringIsEnabled = true;
#endif
    }

    public static long Now() =>
#if NET
        GC.GetAllocatedBytesForCurrentThread();
#else
        AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
#endif
}
