using System.Collections.Generic;

namespace SodaFlow;

/// <summary>
///     A behavior that a derivation reads, of a type that the walks of
///     <see cref="DerivedReads" /> do not know.
/// </summary>
internal interface IDerivedInput
{
    /// <summary>True when a read of the version of the behavior reads no input.</summary>
    bool VersionIsKept { get; }

    /// <summary>True when a read of the committed value of the behavior reads no input.</summary>
    bool ValueIsKept { get; }

    /// <summary>The count of the inputs of the derivation of the behavior, or zero.</summary>
    int InputCount { get; }

    /// <summary>One input of the derivation of the behavior.</summary>
    IDerivedInput InputAt(int index);

    /// <summary>Reads the version, which keeps it.</summary>
    void KeepVersion();

    /// <summary>Reads the committed value, which keeps it.</summary>
    void KeepValue();

    /// <summary>
    ///     The count of the inputs that a read of the pending update reads. With
    ///     <paramref name="values" />, the count for a read of the value at the end
    ///     of this transaction or of the first value. See
    ///     <see cref="PendingReads" />.
    /// </summary>
    int PendingInputCount(bool values);

    /// <summary>One input of a read that <see cref="PendingInputCount" /> counts.</summary>
    IDerivedInput PendingInputAt(int index, bool values);

    /// <summary>
    ///     True when that read of the behavior reads no input without an answer.
    ///     This occurs when the behavior has its answer or is not derived.
    /// </summary>
    bool PendingIsAnswered(bool values);

    /// <summary>Does that read, which keeps its answer.</summary>
    void AnswerPending(bool values);
}

/// <summary>
///     The reads of a chain of derived behaviors from the top down, in a loop.
/// </summary>
/// <remarks>
///     <para>
///         A derived behavior reads the version and the value of each input, and
///         a derived input reads its own inputs. If each such read is a call, a
///         read uses one stack frame for each behavior. Then a read at the end of a
///         long chain that nothing listens to overflows the stack.
///     </para>
///     <para>
///         Thus, a read that finds an input that does not keep its answer reads the
///         inputs first, each after its own inputs. A walk with a stack of its own
///         does these reads. Each of those reads then finds its inputs kept. A read with
///         each input kept does no walk and allocates nothing.
///     </para>
/// </remarks>
internal static class DerivedReads
{
    /// <summary>Makes each input of <paramref name="behavior" /> keep its version.</summary>
    internal static void KeepTheVersionsOfTheInputs(IDerivedInput behavior)
    {
        if (!HasAnInput(behavior: behavior, versions: true))
        {
            return;
        }

        foreach (IDerivedInput input in InputsFromTheTop(start: behavior, versions: true))
        {
            input.KeepVersion();
        }
    }

    /// <summary>Makes each input of <paramref name="behavior" /> keep its committed value.</summary>
    internal static void KeepTheValuesOfTheInputs(IDerivedInput behavior)
    {
        // The test of a kept value compares versions, thus each version is kept first.
        behavior.KeepVersion();

        if (!HasAnInput(behavior: behavior, versions: false))
        {
            return;
        }

        foreach (IDerivedInput input in InputsFromTheTop(start: behavior, versions: false))
        {
            input.KeepValue();
        }
    }

    // True when an input of the behavior does not keep the answer.
    private static bool HasAnInput(IDerivedInput behavior, bool versions)
    {
        for (int index = 0; index < behavior.InputCount; index++)
        {
            if (!IsKept(input: behavior.InputAt(index), versions: versions))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsKept(IDerivedInput input, bool versions) => versions ? input.VersionIsKept : input.ValueIsKept;

    // Each input that does not keep the answer, and each such input of those, each after its own
    // inputs. The start is not in the list. The walk is a depth-first walk with a stack of its own, and
    // a behavior that two paths get to goes in one time.
    private static List<IDerivedInput> InputsFromTheTop(IDerivedInput start, bool versions)
    {
        List<IDerivedInput> order = [];
        HashSet<IDerivedInput> seen = [start];
        Stack<(IDerivedInput Behavior, int Next)> walk = new();
        walk.Push((start, 0));

        while (walk.Count > 0)
        {
            (IDerivedInput behavior, int next) = walk.Pop();

            if (next == behavior.InputCount)
            {
                if (behavior != start)
                {
                    order.Add(behavior);
                }

                continue;
            }

            walk.Push((behavior, next + 1));

            IDerivedInput input = behavior.InputAt(next);

            if (!IsKept(input: input, versions: versions) && seen.Add(input))
            {
                walk.Push((input, 0));
            }
        }

        return order;
    }
}
