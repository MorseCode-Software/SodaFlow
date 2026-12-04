using System.Collections.Generic;

namespace SodaFlow;

/// <summary>
///     The reads of a chain of derived behaviors that are not committed reads.
///     These are the pending update of an unlinked behavior, its value at the end
///     of this transaction, and the first value of a derived behavior.
/// </summary>
/// <remarks>
///     <para>
///         Each of these reads reads the same read of each input, and a derived
///         input reads its own inputs. Each such read is a call. Thus, a read at the
///         end of a long chain uses some stack frames for each behavior, and
///         overflows the stack.
///     </para>
///     <para>
///         A read that is not deep is a call, as before, and allocates nothing.
///         After the depth limit, a read reads the inputs first, each after its own
///         inputs, with a stack of its own. It keeps each answer, thus each of those
///         reads finds the answers of its inputs.
///     </para>
///     <para>
///         The answers are correct until the outermost read ends. Each read runs
///         in a callback, thus no send can change a pending update in that time.
///         At the end of the outermost read, the answers go.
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
    // The depth of the reads in the calls. After this depth, a walk reads the inputs.
    private const int MaxDepth = 64;

    private static int depth;

    // The answers of the reads after the depth limit, until the outermost read ends.
    private static Dictionary<IDerivedInput, Answer>? answers;

    /// <summary>
    ///     True when an input of the unlinked derived behavior has an update in
    ///     this transaction.
    /// </summary>
    internal static bool HasPendingUpdate<T>(Behavior<T> behavior)
    {
        if (answers != null && answers.TryGetValue(key: behavior, value: out Answer? known) && known.HasPendingIsKnown)
        {
            return known.HasPending;
        }

        if (depth >= MaxDepth && HasAnInputToRead(behavior: behavior, values: false))
        {
            ReadTheInputs(start: behavior, values: false);
        }

        depth++;

        try
        {
            bool hasPending = behavior.SourcesHavePending;

            if (answers != null)
            {
                AnswerOf(behavior).SetHasPending(hasPending);
            }

            return hasPending;
        }
        finally
        {
            Leave();
        }
    }

    /// <summary>The value of the unlinked derived behavior at the end of this transaction.</summary>
    internal static T PendingOrCurrent<T>(Behavior<T> behavior)
    {
        if (answers != null && answers.TryGetValue(key: behavior, value: out Answer? known) && known.HasValue)
        {
            // ReSharper disable once NullableWarningSuppressionIsUsed - The answer holds a value of T when HasValue is true.
            return (T)known.Value!;
        }

        if (depth >= MaxDepth && HasAnInputToRead(behavior: behavior, values: true))
        {
            ReadTheInputs(start: behavior, values: true);
        }

        depth++;

        try
        {
            T value = behavior.PullPending();

            if (answers != null)
            {
                AnswerOf(behavior).SetValue(value);
            }

            return value;
        }
        finally
        {
            Leave();
        }
    }

    /// <summary>Gives the derived behavior its first value.</summary>
    internal static void ForceFirstValue<T>(Behavior<T> behavior)
    {
        if (depth >= MaxDepth && HasAnInputToRead(behavior: behavior, values: true))
        {
            ReadTheInputs(start: behavior, values: true);
        }

        depth++;

        try
        {
            behavior.ForceValue();
        }
        finally
        {
            Leave();
        }
    }

    /// <summary>
    ///     True when a read of the unlinked derived behavior finds its answer. See
    ///     <see cref="IDerivedInput.PendingIsAnswered" />.
    /// </summary>
    internal static bool IsAnswered(IDerivedInput behavior, bool values) =>
        answers != null
        && answers.TryGetValue(key: behavior, value: out Answer? known)
        && (values ? known.HasValue : known.HasPendingIsKnown);

    private static void Leave()
    {
        depth--;

        if (depth == 0)
        {
            answers = null;
        }
    }

    private static Answer AnswerOf(IDerivedInput behavior)
    {
        // ReSharper disable once NullableWarningSuppressionIsUsed - Each caller tests the answers first.
        Dictionary<IDerivedInput, Answer> known = answers!;

        if (!known.TryGetValue(key: behavior, value: out Answer? answer))
        {
            answer = new Answer();
            known.Add(key: behavior, value: answer);
        }

        return answer;
    }

    // True when an input of the behavior does not have its answer. Each read in a walk finds each of
    // its inputs answered, thus it starts no walk of its own.
    private static bool HasAnInputToRead(IDerivedInput behavior, bool values)
    {
        for (int index = 0; index < behavior.PendingInputCount(values); index++)
        {
            if (!behavior.PendingInputAt(index: index, values: values).PendingIsAnswered(values))
            {
                return true;
            }
        }

        return false;
    }

    // Reads each input of the start that does not have its answer, and each such input of those, each
    // after its own inputs. The walk is a depth-first walk with a stack of its own. It reads a behavior
    // when it leaves it. Thus, a behavior can read an input from an earlier input, as a switch reads
    // its selection from its outer behavior. A behavior that two paths get to is read one time.
    private static void ReadTheInputs(IDerivedInput start, bool values)
    {
        answers ??= [];

        HashSet<IDerivedInput> seen = [start];
        Stack<(IDerivedInput Behavior, int Next)> walk = new();
        walk.Push((start, 0));

        while (walk.Count > 0)
        {
            (IDerivedInput behavior, int next) = walk.Pop();

            if (next == behavior.PendingInputCount(values))
            {
                if (behavior != start)
                {
                    behavior.AnswerPending(values);
                }

                continue;
            }

            walk.Push((behavior, next + 1));

            IDerivedInput input = behavior.PendingInputAt(index: next, values: values);

            if (!input.PendingIsAnswered(values) && seen.Add(input))
            {
                walk.Push((input, 0));
            }
        }
    }

    // The answers of one unlinked derived behavior. The value is an object, because the behaviors of
    // a chain have different types. Only a deep read keeps an answer.
    private sealed class Answer
    {
        internal bool HasPendingIsKnown { get; private set; }

        internal bool HasPending { get; private set; }

        internal bool HasValue { get; private set; }

        internal object? Value { get; private set; }

        internal void SetHasPending(bool hasPending)
        {
            this.HasPending = hasPending;
            this.HasPendingIsKnown = true;
        }

        internal void SetValue(object? value)
        {
            this.Value = value;
            this.HasValue = true;
        }
    }
}
