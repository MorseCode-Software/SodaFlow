using System;

namespace SodaFlow;

// The name of an operator in the words of the API, and the function of the user that it runs. The
// message of a cycle reads these, and not the fields of the action. See Node.NamedCycle.
internal interface INamedOperator
{
    string OperatorName { get; }

    Delegate? Function { get; }
}

// Describes one link of a cycle. An action that names its operator gives that name and its function.
// Each other action gives the name of its type, with no generic part. A link whose action the
// collector removed says so.
internal static class CycleDescription
{
    internal static string Of(object? action, Type valueType)
    {
        string values = NameOf(valueType);

        switch (action)
        {
            case null:
                return "a link of " + values + " whose operator is gone";
            case INamedOperator named:
            {
                string text = named.OperatorName + " of " + values;

                return named.Function?.Method is { } method
                    ? text + " in " + (method.DeclaringType is { } type ? type.FullName + "." : string.Empty) + method.Name
                    : text;
            }
            default:
                return NameOf(action.GetType()) + " of " + values;
        }
    }

    private static string NameOf(System.Reflection.MemberInfo type)
    {
        string name = type.Name;
        int tick = name.IndexOf('`');

        // ReSharper disable once ReplaceSubstringWithRangeIndexer - net472 has no Range.
        return tick < 0 ? name : name.Substring(startIndex: 0, length: tick);
    }
}
