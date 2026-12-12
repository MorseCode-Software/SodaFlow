using System;
using System.Collections.Generic;

namespace SodaFlow;

// The check of the elements of a list argument. A null element gives ArgumentException that
// names the argument and the index. Without the check, some operations throw
// NullReferenceException from inside SodaFlow, and others keep the null.
internal static class Elements
{
    // Gives the elements in sequence, and throws at the first null. The operation in Core copies its
    // list at the call, before the transaction starts. Thus, the check runs at the call. The sequence
    // is read one time, and only the copy of the operation is made.
    internal static IEnumerable<T> CheckEach<T>(IEnumerable<T> items, string paramName)
        where T : class
    {
        int index = 0;

        foreach (T? item in items)
        {
            yield return item ?? throw NullElement(index: index, paramName: paramName);

            index++;
        }
    }

    // A collection keeps its elements. Thus, the check reads it, and the operation reads it again.
    internal static void ThrowIfAnyNull<T>(IEnumerable<T> items, string paramName)
        where T : class
    {
        int index = 0;

        foreach (object? item in items)
        {
            if (item == null)
            {
                throw NullElement(index: index, paramName: paramName);
            }

            index++;
        }
    }

    private static ArgumentException NullElement(int index, string paramName) =>
        new(message: $"The element at index {index} is null.", paramName: paramName);
}
