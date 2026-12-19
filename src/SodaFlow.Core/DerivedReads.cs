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
    ///     True when a read of the value of the behavior reads no input. This
    ///     occurs when the behavior is not derived, has its first value, or keeps
    ///     its committed value. See <see cref="PendingReads" />.
    /// </summary>
    bool FirstValueIsAnswered { get; }

    /// <summary>
    ///     Reads the value of the behavior, which keeps it. A linked behavior
    ///     forces its first value, and an unlinked behavior keeps its committed
    ///     value.
    /// </summary>
    void AnswerFirstValue();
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
    //
    // A switch that selects a behavior of its own output makes a cycle. A linked switch finds the cycle
    // when it links, but an unlinked switch does not link. Without a test here, each read in the cycle
    // starts a walk again, until the stack overflows. Thus, the walk throws when it gets to the start
    // again, as Node.EnsureDescendantsBiggerThan does. Where a cycle does not include the start, the
    // first behavior of the cycle in the list has an input that it does not keep. Thus, the read of
    // that behavior starts a walk that gets to that behavior again, and that walk throws. The test
    // uses no memory.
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

            if (IsKept(input: input, versions: versions))
            {
                continue;
            }

            if (seen.Add(input))
            {
                walk.Push((input, 0));
            }
            else if (input == start)
            {
                throw new DependencyCycleException();
            }
        }

        return order;
    }
}
