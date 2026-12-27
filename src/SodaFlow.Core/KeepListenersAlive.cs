using System.Collections.Generic;

namespace SodaFlow;

/// <summary>
///     The set in which <c>ListenOnceAsync</c> roots its listener, and in which a
///     loop keeps its own set alive.
/// </summary>
/// <remarks>
///     <para>
///         Each root stream, which is a sink, a never stream, or a loop, owns one set.
///         A stream with one input shares the set of that input. A stream with more
///         than one input gets a fan-out over the sets of all of them. A switch gets a
///         set over its outer and the inner that it selects now. A target that a set
///         keeps alive goes into each root set that the set reaches. Thus, the target
///         lives while any of those roots lives.
///     </para>
///     <para>
///         A walk with a visited set finds the roots that a set reaches. It goes
///         through the members of each fan-out. It also goes through the outer of each
///         switch and the inner that the switch selects now. Through a loop, a set can
///         reach itself. The visited set ends the walk there, and
///         each root gets the target one time for each call. A switch that selects a
///         new inner walks again for each target that passes it, and changes only the
///         roots that changed. Before, each switch counted the targets that passed it
///         and sent the counts on. A count did not record its path. Thus, a move that
///         came back through a loop took away a count that a different path gave. A
///         later stop then left the target in the roots for good.
///     </para>
///     <para>
///         All the sets share one lock. The walk reads the sets of many streams, and a
///         lock for each set let two threads in the same loop wait for each other. No
///         code runs under this lock that gets a different lock.
///     </para>
///     <para>
///         The set of a loop goes to the roots of the stream that closes the loop,
///         and those roots keep it alive. It goes there when it gets its first
///         target, and not at the close, because a set with no target keeps nothing
///         alive. Thus, a graph with no wait gives no set to a root, and a switch in
///         it moves no target. See <see cref="LoopKeepListenersAlive" />.
///     </para>
/// </remarks>
internal interface IKeepListenersAlive
{
    /// <summary>
    ///     Keeps <paramref name="target" /> alive in each root that this set reaches.
    ///     The roots change when a switch on the way moves.
    /// </summary>
    void KeepAlive(object target);

    /// <summary>
    ///     Reverses one call to <see cref="KeepAlive" /> with the same target.
    /// </summary>
    void StopKeepingAlive(object target);
}

internal static class KeepListenersAliveInternal
{
    /// <summary>
    ///     The lock of every keep-alive set.
    /// </summary>
    internal static readonly object Lock = new();

    // The sets of loops that got their first target and are not in their roots yet. A set gets its
    // first target in the middle of a walk, and each walk uses the same collections. Thus, the set
    // stays here until the walks of the call that holds the lock are clear. The lock guards the
    // queue and the flag.
    private static readonly Queue<LoopKeepListenersAlive> PendingLoops = new();
    private static bool givesPendingLoops;

    // The caller holds the lock.
    internal static void AddPendingLoop(LoopKeepListenersAlive loop) => PendingLoops.Enqueue(loop);

    // Gives each pending set to the roots of the stream that closes its loop. The caller holds the
    // lock, and its walks are clear. One set can be the first target of a second set, thus this
    // continues until the queue is empty. The call that gives a set comes here again at its end.
    // The flag stops that call, and the loop here gives the next set. Thus, a chain of loops does
    // not make the stack deeper.
    internal static void GivePendingLoops()
    {
        if (givesPendingLoops)
        {
            return;
        }

        givesPendingLoops = true;

        try
        {
            while (PendingLoops.Count > 0)
            {
                PendingLoops.Dequeue().GoToRoots();
            }
        }
        finally
        {
            givesPendingLoops = false;
        }
    }

    /// <summary>
    ///     The largest fan-out that opens into a new set. A fan-out with more
    ///     members goes into the new set as one member.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A fan-out among the inputs opens into its members. Thus, a lift of
    ///         lifts over a few roots holds one flat list of those roots, with each
    ///         root one time. A walk from it visits only them.
    ///     </para>
    ///     <para>
    ///         A chain that adds one root at each step cannot keep a flat list. Step
    ///         <c>n</c> then copies <c>n</c> members and keeps them, which is
    ///         quadratic memory for the chain. Thus, a list stops at this length,
    ///         and the next set holds that list as one member. A walk goes through
    ///         such a member with its own stack and visits it one time.
    ///     </para>
    ///     <para>
    ///         The cost of the limit is in a deep chain over more different roots
    ///         than this number. A set cannot find a root that a member of a member
    ///         holds. Thus, such a chain adds roots again and nests, and a walk
    ///         from its end grows with the depth of the chain.
    ///     </para>
    /// </remarks>
    internal const int LargestOpenedFanOut = 32;

    // An array of inputs with more elements than this number finds each duplicate with a hash
    // set. A shorter array uses a linear search, which allocates nothing.
    private const int MostInputsForLinearSearch = 16;

    /// <summary>
    ///     The set for a stream with two inputs.
    /// </summary>
    /// <remarks>
    ///     When one input holds each member of the other input, the result is that
    ///     input and not a new set. A chain of lifts over the same roots thus holds
    ///     one set.
    /// </remarks>
    internal static IKeepListenersAlive Combine(IKeepListenersAlive first, IKeepListenersAlive second)
    {
        if (ReferenceEquals(objA: first, objB: second))
        {
            return first;
        }

        IKeepListenersAlive[]? firstMembers = OpenedMembers(first);
        IKeepListenersAlive[]? secondMembers = OpenedMembers(second);

        if (firstMembers == null && secondMembers == null)
        {
            return new FanOutKeepListenersAlive([first, second]);
        }

        // Bit i is set when member i of the second input is not in the first input.
        ulong fromSecond = Missing(set: second, members: secondMembers, other: first, otherMembers: firstMembers);

        if (fromSecond == 0)
        {
            return first;
        }

        if (HoldsAll(holder: second, holderMembers: secondMembers, set: first, members: firstMembers))
        {
            return second;
        }

        // The members of one input are different from each other. Thus, only a member of the
        // second input can be a duplicate, and only of a member of the first input.
        int firstCount = firstMembers?.Length ?? 1;
        IKeepListenersAlive[] members = new IKeepListenersAlive[firstCount + BitCount(fromSecond)];

        if (firstMembers == null)
        {
            members[0] = first;
        }
        else
        {
            firstMembers.CopyTo(array: members, index: 0);
        }

        int next = firstCount;

        if (secondMembers == null)
        {
            members[next] = second;
        }
        else
        {
#if NET6_0_OR_GREATER
            // Each step takes the lowest set bit, then clears it.
            while (fromSecond != 0)
            {
                members[next++] = secondMembers[System.Numerics.BitOperations.TrailingZeroCount(fromSecond)];
                fromSecond &= fromSecond - 1;
            }
#else
            for (int index = 0; fromSecond != 0; index++, fromSecond >>= 1)
            {
                if ((fromSecond & 1) != 0)
                {
                    members[next++] = secondMembers[index];
                }
            }
#endif
        }

        return new FanOutKeepListenersAlive(members);
    }

    /// <summary>
    ///     The set for a stream with more than two inputs.
    /// </summary>
    internal static IKeepListenersAlive Combine(params IKeepListenersAlive[] inputs)
    {
        if (inputs.Length == 2)
        {
            return Combine(first: inputs[0], second: inputs[1]);
        }

        List<IKeepListenersAlive> members = new(inputs.Length);
        HashSet<IKeepListenersAlive>? found = inputs.Length > MostInputsForLinearSearch ? [] : null;

        foreach (IKeepListenersAlive input in inputs)
        {
            IKeepListenersAlive[]? opened = OpenedMembers(input);

            if (opened == null)
            {
                AddMember(members: members, found: found, member: input);
            }
            else
            {
                foreach (IKeepListenersAlive member in opened)
                {
                    AddMember(members: members, found: found, member: member);
                }
            }
        }

        return members.Count == 1 ? members[0] : new FanOutKeepListenersAlive([.. members]);
    }

    // The members that a new set takes for the input, or null when the input goes in as one
    // member.
    private static IKeepListenersAlive[]? OpenedMembers(IKeepListenersAlive input) =>
        input is FanOutKeepListenersAlive { Members.Length: <= LargestOpenedFanOut } fanOut ? fanOut.Members : null;

    // Bit i is set when member i of the set is not in the other input. A set that does not open
    // is one member, bit 0. An opened fan-out has at most LargestOpenedFanOut members. Thus, each
    // member has a bit while that limit is 64 or less.
    private static ulong Missing(
        IKeepListenersAlive set,
        // ReSharper disable once SuggestBaseTypeForParameter - An array is read with no interface call.
        IKeepListenersAlive[]? members,
        IKeepListenersAlive other,
        IKeepListenersAlive[]? otherMembers)
    {
        if (members == null)
        {
            return Holds(set: other, members: otherMembers, member: set) ? 0UL : 1UL;
        }

        ulong missing = 0;

        for (int index = 0; index < members.Length; index++)
        {
            if (!Holds(set: other, members: otherMembers, member: members[index]))
            {
                missing |= 1UL << index;
            }
        }

        return missing;
    }

    private static bool HoldsAll(
        IKeepListenersAlive holder,
        IKeepListenersAlive[]? holderMembers,
        IKeepListenersAlive set,
        IKeepListenersAlive[]? members)
    {
        if (members == null)
        {
            return Holds(set: holder, members: holderMembers, member: set);
        }

        // ReSharper disable once LoopCanBeConvertedToQuery - A query allocates for each construction.
        foreach (IKeepListenersAlive member in members)
        {
            if (!Holds(set: holder, members: holderMembers, member: member))
            {
                return false;
            }
        }

        return true;
    }

    // The runtime has BitOperations from .NET Core 3.0. The net472 and netstandard2.0 builds do not have it.
    private static int BitCount(ulong bits)
    {
#if NET6_0_OR_GREATER
        return System.Numerics.BitOperations.PopCount(bits);
#else
        int count = 0;

        while (bits != 0)
        {
            bits &= bits - 1;
            count++;
        }

        return count;
#endif
    }

    private static bool Holds(IKeepListenersAlive set, IKeepListenersAlive[]? members, IKeepListenersAlive member)
    {
        if (members == null)
        {
            return ReferenceEquals(objA: set, objB: member);
        }

        // ReSharper disable once LoopCanBeConvertedToQuery - A query allocates for each construction.
        foreach (IKeepListenersAlive held in members)
        {
            if (ReferenceEquals(objA: held, objB: member))
            {
                return true;
            }
        }

        return false;
    }

    // ReSharper disable SuggestBaseTypeForParameter - CA1859 asks for the concrete types, which the one caller gives, and a call on them is direct.
    private static void AddMember(
        List<IKeepListenersAlive> members,
        HashSet<IKeepListenersAlive>? found,
        IKeepListenersAlive member)
    // ReSharper restore SuggestBaseTypeForParameter
    {
        // No set here has its own Equals, thus the hash set compares references.
        if (found?.Add(member) ?? !members.Contains(member))
        {
            members.Add(member);
        }
    }
}

// The set of a root stream. It holds each target, and counts the calls that gave it. A target
// that a fan-out gives from two of its inputs, which share this root, stays until both stop.
internal class KeepListenersAliveImplementation : IKeepListenersAlive
{
    // SodaFlow makes one of these for each root stream, and many streams get no target. Thus,
    // the dictionary waits until the code needs it.
    private Dictionary<object, int>? targets;

    public void KeepAlive(object target)
    {
        using (InnerLock.Enter(KeepListenersAliveInternal.Lock))
        {
            this.Add(target);
            KeepListenersAliveInternal.GivePendingLoops();
        }
    }

    public void StopKeepingAlive(object target)
    {
        using (InnerLock.Enter(KeepListenersAliveInternal.Lock))
        {
            this.Remove(target);
        }
    }

    // The caller holds the lock.
    internal virtual void Add(object target)
    {
        this.targets ??= [];
        this.targets.TryGetValue(key: target, value: out int count);
        this.targets[target] = count + 1;
    }

    // The caller holds the lock.
    internal void Remove(object target)
    {
        if (this.targets == null || !this.targets.TryGetValue(key: target, value: out int count))
        {
            return;
        }

        if (count == 1)
        {
            this.targets.Remove(target);
        }
        else
        {
            this.targets[target] = count - 1;
        }
    }
}

// The set of a loop stream. The roots of the stream that closes the loop keep this set alive, and
// this set keeps its targets alive. A set with no target keeps nothing alive. Thus, this set goes
// to those roots when it gets its first target. When a target comes before the close, it goes at
// the close. It stays in the roots after its last target leaves. Before, each loop gave its set at
// the close. A loop through a switch then had a registration with no wait in it, and each move of
// the switch walked for that registration.
internal sealed class LoopKeepListenersAlive : KeepListenersAliveImplementation
{
    // The set of the stream that closes the loop, from the close until this set goes to its roots.
    // This set does not use it after that. The lock guards the two fields.
    private IKeepListenersAlive? closing;

    // True from the first target.
    private bool hasTarget;

    // The caller holds the lock. It gives the pending sets after its walks are clear.
    internal override void Add(object target)
    {
        base.Add(target);

        if (this.hasTarget)
        {
            return;
        }

        this.hasTarget = true;

        if (this.closing != null)
        {
            KeepListenersAliveInternal.AddPendingLoop(this);
        }
    }

    /// <summary>
    ///     Records the set of the stream that closes the loop. This set goes to the
    ///     roots of that set now, when it already has a target.
    /// </summary>
    internal void Close(IKeepListenersAlive closingSet)
    {
        using (InnerLock.Enter(KeepListenersAliveInternal.Lock))
        {
            this.closing = closingSet;

            if (!this.hasTarget)
            {
                return;
            }

            KeepListenersAliveInternal.AddPendingLoop(this);
            KeepListenersAliveInternal.GivePendingLoops();
        }
    }

    // Gives this set to the roots that the stream that closes the loop reaches now. A switch on the
    // way gives it a registration, which each move of that switch keeps correct. The caller holds
    // the lock, and no walk is in use.
    internal void GoToRoots()
    {
        // ReSharper disable once NullableWarningSuppressionIsUsed - A set is pending only after its loop closed, and it goes one time.
        IKeepListenersAlive closingSet = this.closing!;
        this.closing = null;
        closingSet.KeepAlive(this);
    }
}

// The set of a stream that is not a root: a fan-out or a switch. A target whose roots can change,
// because a switch is on the way, gets a registration that remembers its roots. A target whose walk
// finds no switch reaches the same roots each time, thus it needs no registration.
internal abstract class CompositeKeepListenersAlive : IKeepListenersAlive
{
    // Most sets keep one target or none. Thus, the first registration has a field, and the
    // dictionary waits for a second. The lock guards both.
    private Registration? first;
    private Dictionary<object, Registration>? more;

    public void KeepAlive(object target)
    {
        using (InnerLock.Enter(KeepListenersAliveInternal.Lock))
        {
            Registration? found = this.Find(target);

            if (found != null)
            {
                found.Count++;
                return;
            }

            Walk walk = Walk.From(this);

            try
            {
                if (walk.Switches.Count == 0)
                {
                    foreach (KeepListenersAliveImplementation root in walk.Roots)
                    {
                        root.Add(target);
                    }

                    return;
                }

                Registration registration = new(origin: this, target: target);
                registration.Start(walk);

                if (this.first == null)
                {
                    this.first = registration;
                }
                else
                {
                    this.more ??= [];
                    this.more[target] = registration;
                }
            }
            finally
            {
                walk.Clear();
                KeepListenersAliveInternal.GivePendingLoops();
            }
        }
    }

    public void StopKeepingAlive(object target)
    {
        using (InnerLock.Enter(KeepListenersAliveInternal.Lock))
        {
            Registration? found = this.Find(target);

            if (found != null)
            {
                if (--found.Count == 0)
                {
                    if (ReferenceEquals(objA: found, objB: this.first))
                    {
                        this.first = null;
                    }
                    else
                    {
                        this.more?.Remove(target);
                    }

                    found.Release();
                }

                return;
            }

            // A target with no registration found no switch. The members of a fan-out do not change,
            // thus the same walk finds the same roots.
            Walk walk = Walk.From(this);

            try
            {
                foreach (KeepListenersAliveImplementation root in walk.Roots)
                {
                    root.Remove(target);
                }
            }
            finally
            {
                walk.Clear();
            }
        }
    }

    // The caller holds the lock.
    private Registration? Find(object target)
    {
        if (this.first != null && Equals(objA: this.first.Target, objB: target))
        {
            return this.first;
        }

        return this.more != null && this.more.TryGetValue(key: target, value: out Registration? found) ? found : null;
    }
}

// The set of a stream with more than one input: its roots are the roots of each input.
internal sealed class FanOutKeepListenersAlive(in IKeepListenersAlive[] members) : CompositeKeepListenersAlive
{
    internal IKeepListenersAlive[] Members { get; } = members;
}

// The set of a switch: the set of the outer, and the set of the inner that the switch selects now.
// When the outer is a constant, the inner is the only way to a root.
internal sealed class SwitchKeepListenersAlive(in IKeepListenersAlive outer) : CompositeKeepListenersAlive
{
    // The registrations whose walk passes this switch. Most switches have one or none. Thus, the
    // first has a field, and the set waits for a second. The lock guards both.
    private Registration? firstPassing;
    private HashSet<Registration>? morePassing;

    internal IKeepListenersAlive Outer { get; } = outer;

    // The lock guards this.
    internal IKeepListenersAlive? Inner { get; private set; }

    /// <summary>
    ///     Selects the next inner, and moves each registration that passes this switch
    ///     to the roots that it reaches through the next inner.
    /// </summary>
    /// <remarks>
    ///     The switch calls this when a transaction commits the inner that it selects.
    ///     A transaction that fails keeps the previous inner, thus it does not call
    ///     this.
    /// </remarks>
    internal void SetInner(IKeepListenersAlive next)
    {
        using (InnerLock.Enter(KeepListenersAliveInternal.Lock))
        {
            IKeepListenersAlive? previous = this.Inner;

            if (ReferenceEquals(objA: previous, objB: next))
            {
                return;
            }

            if (this.morePassing == null || this.morePassing.Count == 0)
            {
                if (this.firstPassing != null)
                {
                    this.Move(registration: this.firstPassing, previous: previous, next: next);
                }

                this.Inner = next;
                KeepListenersAliveInternal.GivePendingLoops();
                return;
            }

            // A move changes the registrations of the switches on the way. Thus, the loop reads a
            // copy.
            Registration? firstCopy = this.firstPassing;
            Registration[] copy = new Registration[this.morePassing.Count];
            this.morePassing.CopyTo(copy);

            if (firstCopy != null)
            {
                this.Move(registration: firstCopy, previous: previous, next: next);
            }

            foreach (Registration registration in copy)
            {
                this.Move(registration: registration, previous: previous, next: next);
            }

            this.Inner = next;
            KeepListenersAliveInternal.GivePendingLoops();
        }
    }

    // The caller holds the lock.
    internal void Pass(Registration registration)
    {
        if (this.firstPassing == null)
        {
            this.firstPassing = registration;
            return;
        }

        this.morePassing ??= [];
        this.morePassing.Add(registration);
    }

    // The caller holds the lock.
    internal void Leave(Registration registration)
    {
        if (ReferenceEquals(objA: this.firstPassing, objB: registration))
        {
            this.firstPassing = null;
        }
        else
        {
            this.morePassing?.Remove(registration);
        }
    }

    // Walks from the origin of the registration with the previous inner and with the next one, and
    // applies the difference. The caller holds the lock, and sets the next inner after the moves.
    private void Move(Registration registration, IKeepListenersAlive? previous, IKeepListenersAlive next)
    {
        this.Inner = previous;
        Walk before = Walk.Before(registration.Origin);
        this.Inner = next;
        Walk after = Walk.From(registration.Origin);

        try
        {
            registration.Apply(before: before, after: after);
        }
        finally
        {
            before.Clear();
            after.Clear();
        }
    }
}

// One target that a composite set keeps alive through a switch. It stores no roots. The walk from
// its origin finds the roots that it reaches now. Only the move of a switch on the way can change
// what that walk finds, and each move applies the change. Thus, a walk at the stop finds the same
// roots as the walks before it gave the target to.
internal sealed class Registration(CompositeKeepListenersAlive origin, object target)
{
    internal CompositeKeepListenersAlive Origin { get; } = origin;

    internal object Target { get; } = target;

    // The number of calls with this target to the origin. The lock guards it.
    internal int Count { get; set; } = 1;

    // The caller holds the lock.
    internal void Start(Walk walk)
    {
        foreach (KeepListenersAliveImplementation root in walk.Roots)
        {
            root.Add(this.Target);
        }

        foreach (SwitchKeepListenersAlive @switch in walk.Switches)
        {
            @switch.Pass(this);
        }
    }

    // The caller holds the lock.
    internal void Release()
    {
        Walk walk = Walk.From(this.Origin);

        try
        {
            foreach (KeepListenersAliveImplementation root in walk.Roots)
            {
                root.Remove(this.Target);
            }

            foreach (SwitchKeepListenersAlive @switch in walk.Switches)
            {
                @switch.Leave(this);
            }
        }
        finally
        {
            walk.Clear();
        }
    }

    // The target goes into each root that the walk after reaches and the walk before did not. It
    // leaves each root that the walk before reached and the walk after does not. The same for the
    // switches. A root that both reach does not change. The caller holds the lock.
    internal void Apply(Walk before, Walk after)
    {
        // ReSharper disable LoopCanBePartlyConvertedToQuery, ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator - A query allocates for each move of a switch.
        foreach (KeepListenersAliveImplementation root in after.Roots)
        {
            if (!before.Reached(root))
            {
                root.Add(this.Target);
            }
        }

        foreach (KeepListenersAliveImplementation root in before.Roots)
        {
            if (!after.Reached(root))
            {
                root.Remove(this.Target);
            }
        }

        foreach (SwitchKeepListenersAlive @switch in after.Switches)
        {
            if (!before.Reached(@switch))
            {
                @switch.Pass(this);
            }
        }

        foreach (SwitchKeepListenersAlive @switch in before.Switches)
        {
            if (!after.Reached(@switch))
            {
                @switch.Leave(this);
            }
        }
        // ReSharper restore LoopCanBePartlyConvertedToQuery, ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator
    }
}

// The sets that one set reaches: the roots, the switches, and every set on the way. A move needs
// two walks at the same time, thus there are two of these. Each walk uses the same collections,
// which the lock guards, and allocates nothing after the first. The caller clears the walk when it
// is done, because the collections otherwise keep the sets of the last walk in memory.
internal sealed class Walk
{
    private static readonly Walk Primary = new();
    private static readonly Walk Secondary = new();

    private readonly Stack<IKeepListenersAlive> pending = new();
    private readonly HashSet<IKeepListenersAlive> visited = [];

    private Walk()
    {
    }

    internal List<KeepListenersAliveImplementation> Roots { get; } = [];

    internal List<SwitchKeepListenersAlive> Switches { get; } = [];

    // The caller holds the lock.
    internal static Walk From(IKeepListenersAlive start) => Primary.Run(start);

    // The walk before a move, which the caller keeps while it makes the walk after. The caller holds
    // the lock.
    internal static Walk Before(IKeepListenersAlive start) => Secondary.Run(start);

    internal bool Reached(IKeepListenersAlive set) => this.visited.Contains(set);

    // The caller holds the lock.
    internal void Clear()
    {
        this.visited.Clear();
        this.Roots.Clear();
        this.Switches.Clear();
    }

    private Walk Run(IKeepListenersAlive start)
    {
        this.pending.Push(start);

        while (this.pending.Count > 0)
        {
            IKeepListenersAlive set = this.pending.Pop();

            if (!this.visited.Add(set))
            {
                continue;
            }

            switch (set)
            {
                case KeepListenersAliveImplementation root:
                    this.Roots.Add(root);
                    break;
                case SwitchKeepListenersAlive @switch:
                    this.Switches.Add(@switch);
                    this.pending.Push(@switch.Outer);

                    if (@switch.Inner != null)
                    {
                        this.pending.Push(@switch.Inner);
                    }

                    break;
                case FanOutKeepListenersAlive fanOut:
                    foreach (IKeepListenersAlive member in fanOut.Members)
                    {
                        this.pending.Push(member);
                    }

                    break;
            }
        }

        return this;
    }
}
