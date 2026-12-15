using System;

namespace SodaFlow;

// The check of the elements of a list argument. A null element gives ArgumentException that names the
// argument and the index. Without the check, some operations throw NullReferenceException from inside
// SodaFlow, and others keep the null. The assemblies that see the internals of SodaFlow.Core use this
// check also.
internal static class Elements
{
    // The operation copies its list to an array at the call, and this method reads that copy. Thus, a
    // sequence is read one time. Also, a change to the list after the check cannot put a null in the copy.
    internal static void ThrowIfAnyNull<T>(T[] items, string paramName)
        where T : class
    {
        for (int index = 0; index < items.Length; index++)
        {
            if (items[index] == null)
            {
                throw new ArgumentException(message: $"The element at index {index} is null.", paramName: paramName);
            }
        }
    }
}
