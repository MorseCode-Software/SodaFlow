using System.Collections.Generic;

namespace SodaFlow;

/// <summary>
///     The reads of the first value of a chain of derived behaviors. A derived
///     behavior that nothing forced has its first value pending.
/// </summary>
/// <remarks>
///     <para>
///         A first value reads the committed value of each input, and a derived
///         input with its first value pending forces it first. Each such force is
///         a call. Thus, a force at the end of a long chain uses some stack frames
///         for each behavior, and overflows the stack.
///     </para>
///     <para>
///         A force that is not deep is a call, as before, and allocates nothing.
///         After the depth limit, a force reads the inputs first, each after its
///         own inputs, with a stack of its own. A linked input keeps its first
///         value, and an unlinked input keeps its committed value. Thus, each of
///         those reads finds the values of its inputs.
///     </para>
///     <para>
///         An unlinked derived behavior has no value at the end of this
///         transaction. Before, this type also read that value and kept each
///         answer. Only the last phase read it, and the last phase reads no value.
///         See <see cref="Behavior{T}.PendingOrCurrent" />.
///     </para>
///     <para>
///         This is static state of the full process, as
///         <see cref="BehaviorVersions" /> is. Only a thread that holds the
///         transaction lock does these reads. Thus, the transaction lock guards the
///         state. A field of each transaction costs each transaction memory for a
///         read that only a deep graph does.
///     </para>
/// </remarks>
internal static class PendingReads
{
    // The depth of the forces in the calls. After this depth, a walk reads the inputs.
    private const int MaxDepth = 64;

    private static int depth;

    /// <summary>Gives the derived behavior its first value.</summary>
    internal static void ForceFirstValue<T>(Behavior<T> behavior)
    {
        if (depth >= MaxDepth && HasAnInputToRead(behavior))
        {
            ReadTheInputs(behavior);
        }

        depth++;

        try
        {
            behavior.ForceValue();
        }
        finally
        {
            depth--;
        }
    }

    // True when an input of the behavior does not have its value. Each read in a walk finds each of
    // its inputs answered, thus it starts no walk of its own.
    private static bool HasAnInputToRead(IDerivedInput behavior)
    {
        for (int index = 0; index < behavior.InputCount; index++)
        {
            if (!behavior.InputAt(index).FirstValueIsAnswered)
            {
                return true;
            }
        }

        return false;
    }

    // Reads each input of the start that does not have its value, and each such input of those, each
    // after its own inputs. The walk is a depth-first walk with a stack of its own. It reads a behavior
    // when it leaves it. Thus, a behavior can read an input from an earlier input, as a switch reads
    // its selection from its outer behavior. A behavior that two paths get to is read one time.
    private static void ReadTheInputs(IDerivedInput start)
    {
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
                    behavior.AnswerFirstValue();
                }

                continue;
            }

            walk.Push((behavior, next + 1));

            IDerivedInput input = behavior.InputAt(next);

            if (!input.FirstValueIsAnswered && seen.Add(input))
            {
                walk.Push((input, 0));
            }
        }
    }
}
