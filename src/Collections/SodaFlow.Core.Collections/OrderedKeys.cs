using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using JetBrains.Annotations;

namespace SodaFlow.Collections;

// The sort key type is not in this interface. It stays a generic parameter of
// the implementation. Thus, an order with one level or two levels keeps and
// compares each sort value as its own type, and boxes none of them. The chain
// composes at this interface, and the type of the interface does not become
// larger at each stage.
/// <summary>
///     An immutable ordered set of keys. Each stage of a view chain holds one of
///     these sets.
/// </summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public abstract class OrderedKeys<TKey, TIdentity, TState> : IReadOnlyList<TKey>, IIndexedItems<TKey>
    where TKey : notnull
    where TIdentity : notnull
{
    /// <summary>
    ///     This is internal, thus only this assembly can make one. A key set is the
    ///     record of one stage, and the members below that build the next version of a
    ///     set are the protocol between two stages. A consumer must not call them.
    /// </summary>
    internal OrderedKeys()
    {
    }

    /// <summary>The order of the keys in this set.</summary>
    internal abstract KeyOrder<TKey, TIdentity, TState> Order { get; }

    /// <inheritdoc />
    public abstract int Count { get; }

    /// <inheritdoc />
    public abstract TKey this[int index] { get; }

    /// <inheritdoc />
    public abstract IEnumerator<TKey> GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();

    /// <summary>True when a key is in this set.</summary>
    /// <param name="key">The key to look for.</param>
    /// <returns><see langword="true" /> when the key is available.</returns>
    public abstract bool Contains(TKey key);

    /// <summary>The position of a key in this set.</summary>
    /// <param name="key">The key to look for.</param>
    /// <returns>Its position, or -1 when the key is missing.</returns>
    /// <remarks>
    ///     This answers -1 and not an optional value, for two causes. This assembly
    ///     does not reference SodaFlow.Functional, and -1 is the convention of each
    ///     <c>IndexOf</c> in the framework. It is internal because that value is an
    ///     agreement between this assembly and the language surfaces, and a caller
    ///     must not know it. Each surface has its own <c>IndexOf</c> that answers with
    ///     the optional type of that language.
    /// </remarks>
    internal abstract int IndexOfInternal(TKey key);

    /// <summary>
    ///     The keys from one key to a different one, in the order of this set. A list
    ///     that a user extends with a Shift click selects these keys.
    /// </summary>
    /// <param name="first">
    ///     The key at one end, such as the row of the last click with no Shift key.
    /// </param>
    /// <param name="second">
    ///     The key at the other end, such as the row of the Shift click. It can come
    ///     before <paramref name="first" />.
    /// </param>
    /// <returns>
    ///     The keys, with the two ends. When this set does not have
    ///     <paramref name="first" />, the result is <paramref name="second" /> only.
    ///     When it does not have <paramref name="second" />, the result is empty.
    /// </returns>
    public IReadOnlyList<TKey> Between(TKey first, TKey second)
    {
        int secondIndex = this.IndexOfInternal(second);

        if (secondIndex < 0)
        {
            return [];
        }

        int firstIndex = this.IndexOfInternal(first);
        int start = firstIndex < 0 ? secondIndex : Math.Min(val1: firstIndex, val2: secondIndex);
        int end = firstIndex < 0 ? secondIndex : Math.Max(val1: firstIndex, val2: secondIndex);

        return [.. Enumerable.Range(start: start, count: end - start + 1).Select(index => this[index])];
    }

    /// <summary>
    ///     Puts the key at the sort value that this order makes from
    ///     <paramref name="snapshot" />. This code does not add a key that the
    ///     snapshot does not hold.
    /// </summary>
    /// <param name="key">The key to add.</param>
    /// <param name="snapshot">The collection that gives the sort value.</param>
    /// <returns>
    ///     The set with the key in it. For a key that the set holds, this is the
    ///     same set when the comparer finds the new sort value equal to the
    ///     filed sort value.
    /// </returns>
    /// <remarks>
    ///     This method moves a key that the set holds to its new sort value, and
    ///     does not add it a second time. A stage sorts a key again with one call
    ///     to this method.
    /// </remarks>
    internal abstract OrderedKeys<TKey, TIdentity, TState> Add(
        TKey key,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot);

    /// <summary>Removes a key.</summary>
    /// <param name="key">The key to remove.</param>
    /// <returns>The set without that key.</returns>
    internal abstract OrderedKeys<TKey, TIdentity, TState> Remove(TKey key);

    /// <summary>
    ///     The keys of this set that <paramref name="keeps" /> accepts, in this
    ///     order. A filter builds its set with this method.
    /// </summary>
    /// <param name="keeps">The test of each key.</param>
    /// <param name="snapshot">The collection that gives the sort value of each key that passes.</param>
    /// <returns>A set that holds the keys that pass.</returns>
    /// <remarks>
    ///     A filter keeps the order of the stage above it, and does not know that
    ///     order. This form builds a new set in this order from the keys that pass. A
    ///     set that holds its entries can do less, because each entry that a filter
    ///     keeps is the same entry as in this set.
    /// </remarks>
    internal virtual OrderedKeys<TKey, TIdentity, TState> Keep(
        Func<TKey, bool> keeps,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot) =>
        this.Order.CreateFrom(keys: this.Where(keeps), snapshot: snapshot);

    /// <summary>
    ///     This set with the members of <paramref name="members" />, from edits of this
    ///     set. The answer is null when a new build costs less, or when this form has
    ///     no entries to keep.
    /// </summary>
    /// <param name="members">The keys that the result holds, in any order.</param>
    /// <param name="snapshot">The collection that gives the sort value of each key that comes.</param>
    /// <returns>The set, or null for a new build.</returns>
    /// <remarks>
    ///     A sort calls this at a reset from the stage above, in a transaction that
    ///     edited no item. No sort value changed, thus each key that stays keeps its
    ///     entry. This form answers null.
    /// </remarks>
    internal virtual OrderedKeys<TKey, TIdentity, TState>? Rebase(
        OrderedKeys<TKey, TIdentity, TState> members,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot) =>
        null;

    /// <summary>
    ///     Each key of this set with its arrival number, in no specified sequence.
    ///     The answer is null when this set does not hold those numbers.
    /// </summary>
    /// <returns>The pairs, or null.</returns>
    /// <remarks>
    ///     A new build of a set that reads the arrival numbers calls this on the set
    ///     that gives it the keys. Each number then costs one read of an entry, and
    ///     not one lookup in the snapshot. A key has one arrival number from its
    ///     arrival to its removal. Thus, the number in an entry is the number in
    ///     the snapshot of the same instant.
    /// </remarks>
    internal virtual IEnumerable<KeyValuePair<TKey, long>>? Arrivals() => null;

    /// <summary>
    ///     Finds a key, and gives it in the spelling of this set. A comparer that
    ///     ignores case makes two spellings one key.
    /// </summary>
    internal virtual bool TryGetKey(TKey named, out TKey key)
    {
        int index = this.IndexOfInternal(named);
        key = index < 0 ? named : this[index];

        return index >= 0;
    }

    /// <summary>
    ///     The answer for a selection of one key, and for the control that shows it.
    ///     Each one asks this version of the keys, with no search.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says who asks, which the interface does not.
    int IIndexedItems<TKey>.IndexOf(TKey value) => this.IndexOfInternal(value);
}

/// <summary>A key with the sort value of its position.</summary>
/// <remarks>
///     This code keeps the sort value with the key, and that makes a second sort
///     cost <c>O(log n)</c>. It removes the previous entry with the comparer that
///     put it there, and does not search for it after its sort value changed.
/// </remarks>
internal sealed class SortedEntry<TKey, TSortKey>
    where TKey : notnull
{
    internal SortedEntry(TKey key, TSortKey sortValue, long arrival)
    {
        this.Key = key;
        this.SortValue = sortValue;
        this.Arrival = arrival;
    }

    internal TKey Key { get; }

    internal TSortKey SortValue { get; }

    /// <summary>
    ///     The number of the arrival of the key, for an order that puts keys with
    ///     equal sort values in the sequence of their arrival. Each other order
    ///     gives <see cref="SortedEntry.NoArrival" />, and gives the number only
    ///     to the entries of a tie. See
    ///     <see cref="SortedEntryComparer{TKey,TSortKey}" />. A probe of
    ///     <see cref="SortedRuns" /> has <see cref="long.MinValue" /> or
    ///     <see cref="long.MaxValue" />.
    /// </summary>
    internal long Arrival { get; }

    /// <summary>True when this entry holds the arrival number of its key.</summary>
    internal bool HoldsArrival => this.Arrival >= 0;
}

/// <summary>The values of <see cref="SortedEntry{TKey,TSortKey}.Arrival" /> that are not numbers of an arrival.</summary>
file static class SortedEntry
{
    /// <summary>The arrival of an entry that does not hold the number of its key.</summary>
    internal const long NoArrival = -1;

    /// <summary>
    ///     The arrival of an entry of a tie whose key the snapshot does not hold. Such
    ///     a key leaves the set in the same change.
    /// </summary>
    internal const long LeavingArrival = long.MaxValue - 1;

    /// <summary>True when an arrival is that of a probe of <see cref="SortedRuns" />.</summary>
    internal static bool IsProbe(long arrival) => arrival is long.MinValue or long.MaxValue;
}

/// <summary>
///     The key comparer of an order that puts two keys with equal sort values in
///     the sequence of their arrival, and compares no two keys.
/// </summary>
/// <remarks>
///     <para>
///         An order with no key comparer from the caller has this one. Thus, the
///         type of the keys needs no order of its own. Two keys with equal sort
///         values stay in the sequence of their arrival, as a stable sort keeps
///         them. A key that an edit removes and then adds is a new arrival.
///     </para>
///     <para>
///         This is one instance for each key type, because two orders are the same
///         order only when their key comparers are the same instance.
///         <see cref="SortedEntryComparer{TKey,TSortKey}" /> reads the arrival
///         numbers of the two entries where it finds this instance, and does not
///         call it.
///     </para>
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class ArrivalTieBreak<TKey> : IComparer<TKey>
{
    internal static readonly ArrivalTieBreak<TKey> Instance = new();

    private ArrivalTieBreak()
    {
    }

    public int Compare(TKey? x, TKey? y) =>
        throw new InvalidOperationException(
            $"The keys {x} and {y} have equal sort values in an order that breaks a tie by arrival, "
            + "and the arrival numbers of their entries decide it. No code compares the keys.");
}

internal sealed class SortedEntryComparer<TKey, TSortKey> : IComparer<SortedEntry<TKey, TSortKey>>
    where TKey : notnull
{
    internal SortedEntryComparer(
        IComparer<TSortKey> sortComparer,
        IComparer<TKey> keyComparer,
        bool isDescending)
    {
        this.SortComparer = sortComparer;
        this.KeyComparer = keyComparer;
        this.IsDescending = isDescending;
        this.TiesByArrival = ReferenceEquals(objA: keyComparer, objB: ArrivalTieBreak<TKey>.Instance);
    }

    public IComparer<TSortKey> SortComparer { get; }
    public IComparer<TKey> KeyComparer { get; }

    /// <summary>
    ///     True when the arrival numbers give the sequence of two entries with equal
    ///     sort values, and this comparer compares no two keys. See
    ///     <see cref="ArrivalTieBreak{TKey}" />.
    /// </summary>
    public bool TiesByArrival { get; }

    private bool IsDescending { get; }

    public int Compare(SortedEntry<TKey, TSortKey>? left, SortedEntry<TKey, TSortKey>? right)
    {
        if (ReferenceEquals(objA: left, objB: right))
        {
            return 0;
        }

        // This code applies a direction with an interchange of the two operands, and does not
        // negate the result. A negation of int.MinValue gives a negative value, thus a comparer
        // that returns it sorts in the same direction at each value of isDescending. An
        // interchange cannot have that error.
        //
        // ReSharper disable NullableWarningSuppressionIsUsed - The set only ever holds entries
        // filed by Add, and nothing outside this file constructs one, so neither side is null.
        int result =
            this.IsDescending
                ? this.SortComparer.Compare(x: right!.SortValue, y: left!.SortValue)
                : this.SortComparer.Compare(x: left!.SortValue, y: right!.SortValue);
        // ReSharper restore NullableWarningSuppressionIsUsed

        if (result != 0)
        {
            return result;
        }

        // The key, or the arrival of the key, is the last level. The arrival is ascending in each
        // direction of the sort values, as the key is.
        long leftArrival = left.Arrival;
        long rightArrival = right.Arrival;

        if (this.TiesByArrival)
        {
            return leftArrival.CompareTo(rightArrival);
        }

        // An order that compares keys gives each entry no arrival. Thus, the usual comparison here
        // costs what it cost before ties had arrivals: one test of the two arrivals, and the key
        // comparer.
        if (leftArrival == rightArrival)
        {
            return this.KeyComparer.Compare(x: left.Key, y: right.Key);
        }

        // The arrival of a probe of SortedRuns puts the probe at one end of the run of its sort value.
        if (SortedEntry.IsProbe(leftArrival) || SortedEntry.IsProbe(rightArrival))
        {
            return leftArrival.CompareTo(rightArrival);
        }

        // A key comparer can rank two different keys equal, such as a comparer that ignores case.
        // The entries of such a tie hold their arrival numbers, and the arrivals put them in the
        // sequence of their arrival, as a stable sort does. An entry with no arrival ranks equal to
        // each entry of its tie. The set then does not take it, and ProjectedKeyOrder.FileTie gives
        // it its arrival. Thus, a tie of two or more entries in a set holds each arrival.
        int byKey = this.KeyComparer.Compare(x: left.Key, y: right.Key);

        return byKey != 0 || !left.HoldsArrival || !right.HoldsArrival
            ? byKey
            : leftArrival.CompareTo(rightArrival);
    }
}

/// <summary>
///     Two sort values, compared one level at a time. An order with two levels
///     uses this type as the sort value of a key.
/// </summary>
/// <remarks>
///     <para>
///         This struct holds the two levels as their own types. Thus, an order
///         with two levels keeps the sort value type of each level to its comparer,
///         and boxes no value.
///     </para>
///     <para>
///         A pair never holds a pair. A pair in a pair gives a type for each count
///         of levels, and each level then makes a deeper generic type. The native
///         AOT compiler makes the code of each generic type before the app runs.
///         It stops at a depth, and an order with more levels than that depth
///         throws. An order with three levels or more uses
///         <see cref="SortValues" />.
///     </para>
/// </remarks>
/// <typeparam name="TFirst">The type of the level that decides first.</typeparam>
/// <typeparam name="TSecond">
///     The type of the level that selects between the keys that the first level
///     ranks equal.
/// </typeparam>
file readonly struct SortPair<TFirst, TSecond>
{
    internal SortPair(TFirst first, TSecond second)
    {
        this.First = first;
        this.Second = second;
    }

    internal TFirst First { get; }

    internal TSecond Second { get; }
}

/// <summary>
///     Compares two <see cref="SortPair{TFirst,TSecond}" /> values: the first
///     level, then the second.
/// </summary>
/// <remarks>
///     Each level holds its own direction, because a second level uses the
///     direction that the caller gave, at each direction of the level above it.
///     This code applies a direction with an interchange of the two operands, for
///     the cause in <see cref="SortedEntryComparer{TKey,TSortKey}" />.
/// </remarks>
/// <typeparam name="TFirst">The type of the level that decides first.</typeparam>
/// <typeparam name="TSecond">
///     The type of the level that selects between the keys that the first level
///     ranks equal.
/// </typeparam>
// ReSharper disable once InheritdocConsiderUsage
file sealed class SortPairComparer<TFirst, TSecond> : IComparer<SortPair<TFirst, TSecond>>
{
    private readonly IComparer<TFirst> first;
    private readonly bool firstIsDescending;
    private readonly IComparer<TSecond> second;
    private readonly bool secondIsDescending;

    internal SortPairComparer(
        IComparer<TFirst> first,
        bool firstIsDescending,
        IComparer<TSecond> second,
        bool secondIsDescending)
    {
        this.first = first;
        this.firstIsDescending = firstIsDescending;
        this.second = second;
        this.secondIsDescending = secondIsDescending;
    }

    public int Compare(SortPair<TFirst, TSecond> left, SortPair<TFirst, TSecond> right)
    {
        int result =
            this.firstIsDescending
                ? this.first.Compare(x: right.First, y: left.First)
                : this.first.Compare(x: left.First, y: right.First);

        if (result != 0)
        {
            return result;
        }

        return this.secondIsDescending
            ? this.second.Compare(x: right.Second, y: left.Second)
            : this.second.Compare(x: left.Second, y: right.Second);
    }
}

/// <summary>
///     The sort values of a key in an order with three levels or more, one for
///     each level.
/// </summary>
/// <remarks>
///     This type holds the value of each level as an object and has no type
///     parameter, thus each count of levels uses the same code. A level whose sort
///     value is a value type boxes it one time for each key that the order sorts.
///     A comparison allocates nothing.
/// </remarks>
file readonly struct SortValues
{
    private readonly object?[] values;

    internal SortValues(object?[] values) => this.values = values;

    internal object? this[int level] => this.values[level];
}

/// <summary>
///     Compares two <see cref="SortValues" /> values one level at a time.
/// </summary>
/// <remarks>
///     Each level holds its own direction and applies it, for the cause in
///     <see cref="SortPairComparer{TFirst,TSecond}" />.
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
// ReSharper disable once InheritdocConsiderUsage
file sealed class SortValuesComparer<TKey, TIdentity, TState> : IComparer<SortValues>
    where TKey : notnull
    where TIdentity : notnull
{
    private readonly ImmutableArray<SortLevel<TKey, TIdentity, TState>> levels;

    internal SortValuesComparer(ImmutableArray<SortLevel<TKey, TIdentity, TState>> levels) => this.levels = levels;

    public int Compare(SortValues left, SortValues right)
    {
        // ReSharper disable once LoopCanBeConvertedToQuery - The query allocates at each comparison, and one sort makes many comparisons.
        for (int index = 0; index < this.levels.Length; index++)
        {
            int result = this.levels[index].Compare(left: left[level: index], right: right[level: index]);

            if (result != 0)
            {
                return result;
            }
        }

        return 0;
    }
}

/// <summary>
///     Makes the order of three levels or more.
/// </summary>
file static class SortValuesOrder
{
    /// <summary>An order that sorts on each of the levels in sequence.</summary>
    /// <typeparam name="TKey">The type of the keys.</typeparam>
    /// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
    /// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
    /// <param name="levels">The levels, from the level that decides first.</param>
    /// <param name="keyComparer">Compares two keys that each level ranks equal.</param>
    /// <param name="keyEqualityComparer">The equality of the keys.</param>
    /// <returns>The order.</returns>
    /// <remarks>
    ///     The order uses the identity only when each level uses the identity only, and
    ///     that makes <c>DependsOnState</c> correct for it. One level that reads the
    ///     state makes the full order read the state.
    /// </remarks>
    internal static KeyOrder<TKey, TIdentity, TState> Create<TKey, TIdentity, TState>(
        ImmutableArray<SortLevel<TKey, TIdentity, TState>> levels,
        IComparer<TKey> keyComparer,
        IEqualityComparer<TKey> keyEqualityComparer)
        where TKey : notnull
        where TIdentity : notnull
    {
        // Each level holds its direction, thus the entry comparer above the levels compares in the
        // ascending direction. The key is the last level.
        SortedEntryComparer<TKey, SortValues> entryComparer =
            new(
                sortComparer: new SortValuesComparer<TKey, TIdentity, TState>(levels),
                keyComparer: keyComparer,
                isDescending: false);

        if (levels.Any(static level => level.ReadsState))
        {
            return new SortKeyOrder<TKey, TIdentity, TState, SortValues>(
                selector: (key, identity, state) =>
                {
                    object?[] values = new object?[levels.Length];

                    for (int index = 0; index < values.Length; index++)
                    {
                        values[index] = levels[index].Project(key: key, identity: identity, state: state);
                    }

                    return new SortValues(values);
                },
                identitySelector: null,
                levels: levels,
                entryComparer: entryComparer,
                keyEqualityComparer: keyEqualityComparer);
        }

        return new SortKeyOrder<TKey, TIdentity, TState, SortValues>(
            selector: null,
            identitySelector: (key, identity) =>
            {
                object?[] values = new object?[levels.Length];

                for (int index = 0; index < values.Length; index++)
                {
                    values[index] = levels[index].ProjectFromIdentity(key: key, identity: identity);
                }

                return new SortValues(values);
            },
            levels: levels,
            entryComparer: entryComparer,
            keyEqualityComparer: keyEqualityComparer);
    }
}

/// <summary>
///     One level of an order. Two orders are the same order, or the reverse of
///     each other, when their levels agree.
/// </summary>
/// <remarks>
///     <para>
///         An order with more than one level has a comparer that is a new instance
///         at each construction. Thus, a comparison of the comparers cannot identify
///         two such orders. A level holds the comparer and the selector that the
///         caller gave, and those are the same instances at each construction from
///         the same code.
///     </para>
///     <para>
///         This type has no parameter for the type of the sort value. Thus, an order
///         can hold a list of levels of different types. An order with three levels
///         or more reads and compares the sort values through this type, as objects.
///     </para>
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
internal abstract class SortLevel<TKey, TIdentity, TState>
    where TKey : notnull
    where TIdentity : notnull
{
    /// <summary>The selector from the caller. This code compares two orders with this reference.</summary>
    internal abstract object Selector { get; }

    /// <summary>The comparer from the caller. This code compares two orders with this reference.</summary>
    internal abstract object Comparer { get; }

    internal abstract bool IsDescending { get; }

    /// <summary>True when the selector of this level receives the state.</summary>
    internal abstract bool ReadsState { get; }

    /// <summary>The sort value of this level for an item, as an object.</summary>
    internal abstract object? Project(TKey key, TIdentity identity, TState state);

    /// <summary>
    ///     The sort value of this level for a key and an identity, as an object. Only a
    ///     level that does not read the state has one.
    /// </summary>
    /// <exception cref="InvalidOperationException">This level reads the state.</exception>
    internal abstract object? ProjectFromIdentity(TKey key, TIdentity identity);

    /// <summary>Compares two sort values of this level, in the direction of this level.</summary>
    internal abstract int Compare(object? left, object? right);

    /// <summary>The order of two levels: this level, and then <paramref name="next" />.</summary>
    /// <typeparam name="TNext">The type of the sort value of the next level.</typeparam>
    /// <param name="next">The level that selects between the keys that this level ranks equal.</param>
    /// <param name="keyComparer">Compares two keys that the two levels rank equal.</param>
    /// <param name="keyEqualityComparer">The equality of the keys.</param>
    /// <returns>The order.</returns>
    /// <remarks>
    ///     This method is generic, because only a level knows the type of its own sort
    ///     value. The pair of two levels needs the two types for a compare operation
    ///     with no boxing.
    /// </remarks>
    internal abstract KeyOrder<TKey, TIdentity, TState> PairWith<TNext>(
        SortLevel<TKey, TIdentity, TState, TNext> next,
        IComparer<TKey> keyComparer,
        IEqualityComparer<TKey> keyEqualityComparer);
}

/// <summary>One level of an order, with the type of its sort value.</summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
/// <typeparam name="TSortKey">The type of the sort value of the level.</typeparam>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class SortLevel<TKey, TIdentity, TState, TSortKey> : SortLevel<TKey, TIdentity, TState>
    where TKey : notnull
    where TIdentity : notnull
{
    /// <summary>Makes a level from one of the two selectors.</summary>
    /// <param name="selector">Makes the sort value from a full item, or null.</param>
    /// <param name="identitySelector">Makes it from the key and the identity only, or null.</param>
    /// <param name="selectorReference">
    ///     The selector from the caller. Give the delegate that the caller wrote, and
    ///     not a delegate from it, for the cause in the constructors of
    ///     <see cref="SortKeyOrder{TKey,TIdentity,TState,TSortKey}" />.
    /// </param>
    /// <param name="comparer">Compares two sort values of the level.</param>
    /// <param name="isDescending">True when the level uses the opposite direction.</param>
    /// <remarks>
    ///     One of the two selectors has a value. A level on the identity never
    ///     receives the state, thus an order of such levels can say that it does not
    ///     read the state.
    /// </remarks>
    internal SortLevel(
        Func<TKey, TIdentity, TState, TSortKey>? selector,
        Func<TKey, TIdentity, TSortKey>? identitySelector,
        object selectorReference,
        IComparer<TSortKey> comparer,
        bool isDescending)
    {
        this.IdentitySelector = identitySelector;
        this.Selector = selectorReference;
        this.SortComparer = comparer;
        this.IsDescending = isDescending;

        this.WholeItemSelector =
            identitySelector is null
                // ReSharper disable once NullableWarningSuppressionIsUsed - exactly one of the two is set,
                // and identitySelector being null is what says it is this one.
                ? selector!
                : (key, identity, _) => identitySelector(arg1: key, arg2: identity);
    }

    // The selector on the key and the identity only, or null.
    private Func<TKey, TIdentity, TSortKey>? IdentitySelector { get; }

    // The level as a function from the full item, at each type of its construction.
    private Func<TKey, TIdentity, TState, TSortKey> WholeItemSelector { get; }

    private IComparer<TSortKey> SortComparer { get; }

    /// <inheritdoc />
    internal override object Selector { get; }

    /// <inheritdoc />
    internal override object Comparer => this.SortComparer;

    /// <inheritdoc />
    internal override bool IsDescending { get; }

    /// <inheritdoc />
    internal override bool ReadsState => this.IdentitySelector is null;

    /// <inheritdoc />
    internal override object? Project(TKey key, TIdentity identity, TState state) =>
        this.WholeItemSelector(arg1: key, arg2: identity, arg3: state);

    /// <inheritdoc />
    internal override object? ProjectFromIdentity(TKey key, TIdentity identity) =>
        this.IdentitySelector is null
            ? throw new InvalidOperationException(
                "This level reads the state, so it has no sort value from the key and the identity only. "
                + "An order reads a level this way only when each of its levels uses the identity only.")
            : this.IdentitySelector(arg1: key, arg2: identity);

    /// <inheritdoc />
    /// <remarks>
    ///     This code applies the direction with an interchange of the two operands,
    ///     for the cause in <see cref="SortedEntryComparer{TKey,TSortKey}" />.
    /// </remarks>
    // ReSharper disable NullableWarningSuppressionIsUsed - Each value comes from Project or
    // ProjectFromIdentity of this level, thus it has the type of the level. It is null only when the
    // selector gave null, and the comparer from the caller then gets that null as the selector gave it.
    internal override int Compare(object? left, object? right) =>
        this.IsDescending
            ? this.SortComparer.Compare(x: (TSortKey)right!, y: (TSortKey)left!)
            : this.SortComparer.Compare(x: (TSortKey)left!, y: (TSortKey)right!);
    // ReSharper restore NullableWarningSuppressionIsUsed

    /// <inheritdoc />
    internal override KeyOrder<TKey, TIdentity, TState> PairWith<TNext>(
        SortLevel<TKey, TIdentity, TState, TNext> next,
        IComparer<TKey> keyComparer,
        IEqualityComparer<TKey> keyEqualityComparer)
    {
        // The pair holds the direction of each of the two levels, thus the entry comparer above it
        // compares in the ascending direction. The key is the last level. One more level refines the
        // order and does not change the level that makes the order total.
        SortedEntryComparer<TKey, SortPair<TSortKey, TNext>> entryComparer =
            new(
                sortComparer: new SortPairComparer<TSortKey, TNext>(
                    first: this.SortComparer,
                    firstIsDescending: this.IsDescending,
                    second: next.SortComparer,
                    secondIsDescending: next.IsDescending),
                keyComparer: keyComparer,
                isDescending: false);

        ImmutableArray<SortLevel<TKey, TIdentity, TState>> levels = [this, next];

        // The order uses the identity only when each level uses the identity only, and that makes
        // DependsOnState correct for the combined order. One level that reads the state makes the
        // full order read the state.
        if (this.IdentitySelector is not null && next.IdentitySelector is not null)
        {
            Func<TKey, TIdentity, TSortKey> firstIdentity = this.IdentitySelector;
            Func<TKey, TIdentity, TNext> nextIdentity = next.IdentitySelector;

            return new SortKeyOrder<TKey, TIdentity, TState, SortPair<TSortKey, TNext>>(
                selector: null,
                identitySelector: (key, identity) =>
                    new SortPair<TSortKey, TNext>(
                        first: firstIdentity(arg1: key, arg2: identity),
                        second: nextIdentity(arg1: key, arg2: identity)),
                levels: levels,
                entryComparer: entryComparer,
                keyEqualityComparer: keyEqualityComparer);
        }

        Func<TKey, TIdentity, TState, TSortKey> firstWhole = this.WholeItemSelector;
        Func<TKey, TIdentity, TState, TNext> nextWhole = next.WholeItemSelector;

        return new SortKeyOrder<TKey, TIdentity, TState, SortPair<TSortKey, TNext>>(
            selector: (key, identity, state) =>
                new SortPair<TSortKey, TNext>(
                    first: firstWhole(arg1: key, arg2: identity, arg3: state),
                    second: nextWhole(arg1: key, arg2: identity, arg3: state)),
            identitySelector: null,
            levels: levels,
            entryComparer: entryComparer,
            keyEqualityComparer: keyEqualityComparer);
    }
}

/// <summary>
///     An order that puts each key at a sort value that it makes for that key from
///     a snapshot.
/// </summary>
/// <remarks>
///     This is the part that is the same in the two types of order, and a sorted
///     key set needs only this part from each one. It gives the sort value of a
///     key, and it compares two entries with their sort values. An order on the
///     items makes the sort value from an item, and the arrival order makes it
///     from the time of the arrival of the key.
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
/// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
// ReSharper disable once InheritdocConsiderUsage
internal abstract class ProjectedKeyOrder<TKey, TIdentity, TState, TSortKey>(
    in IEqualityComparer<TKey> keyEqualityComparer)
    : KeyOrder<TKey, TIdentity, TState>
    where TKey : notnull
    where TIdentity : notnull
{
    /// <summary>Compares two entries in this order.</summary>
    protected internal abstract SortedEntryComparer<TKey, TSortKey> EntryComparer { get; }

    protected IEqualityComparer<TKey> KeyEqualityComparer { get; } = keyEqualityComparer;

    /// <summary>The sort value of <paramref name="key" /> in this order.</summary>
    /// <param name="key">A key that the snapshot holds.</param>
    /// <param name="snapshot">The snapshot that gives the sort value.</param>
    /// <returns>The sort value.</returns>
    /// <exception cref="InvalidOperationException">The snapshot does not hold the key.</exception>
    /// <remarks>
    ///     Each caller adds only the keys that the snapshot holds. Those are the keys
    ///     from that snapshot, the keys that the caller tested against it, and the
    ///     keys in an operation of the stage above, which the snapshot of that stage
    ///     accepts. A key that the snapshot does not hold has no sort value, and a
    ///     read of one is a defect in the stage that does it.
    /// </remarks>
    internal abstract TSortKey Project(TKey key, CollectionSnapshot<TKey, TIdentity, TState> snapshot);

    /// <summary>
    ///     The arrival number of <paramref name="key" />, for an order that reads it.
    ///     See <see cref="ArrivalTieBreak{TKey}" />. Each other order makes no read
    ///     for it, and gets <see cref="SortedEntry.NoArrival" />.
    /// </summary>
    /// <param name="key">A key that the snapshot holds.</param>
    /// <param name="snapshot">The snapshot that gives the arrival.</param>
    /// <returns>The arrival number, or <see cref="SortedEntry.NoArrival" />.</returns>
    /// <exception cref="InvalidOperationException">The snapshot does not hold the key.</exception>
    internal long ArrivalOf(TKey key, CollectionSnapshot<TKey, TIdentity, TState> snapshot)
    {
        if (!this.EntryComparer.TiesByArrival)
        {
            return SortedEntry.NoArrival;
        }

        return snapshot.TryGetArrival(key: key, arrival: out long arrival) ? arrival : throw KeyNotInSnapshot(key);
    }

    /// <summary>
    ///     Files an entry that the set did not take. The key comparer ranks the key of
    ///     the entry equal to the key of an entry of the set, and the two keys are
    ///     different keys. Each entry of the tie then gets its arrival number.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Only a tie pays for the lookups of the arrival numbers. An order with
    ///         the default comparer of the key type has no tie, thus it reads no
    ///         arrival.
    ///     </para>
    ///     <para>
    ///         A tie of two or more entries in a set holds each arrival. Thus, an
    ///         entry that ranks equal to this one, with its arrival, is the one
    ///         entry of its tie, and it has no arrival. This code files that entry
    ///         again with its arrival.
    ///     </para>
    /// </remarks>
    /// <param name="ordering">The set, which did not take the entry.</param>
    /// <param name="map">The map of the entries of the set by key.</param>
    /// <param name="entry">The entry.</param>
    /// <param name="snapshot">The snapshot that gives the arrivals.</param>
    /// <returns>The entry that the set holds for the key. The caller puts it in the map.</returns>
    /// <exception cref="InvalidOperationException">The set does not take the entry with its arrival.</exception>
    internal SortedEntry<TKey, TSortKey> FileTie(
        ImmutableSortedSet<SortedEntry<TKey, TSortKey>>.Builder ordering,
        ImmutableDictionary<TKey, SortedEntry<TKey, TSortKey>>.Builder map,
        SortedEntry<TKey, TSortKey> entry,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
    {
        SortedEntry<TKey, TSortKey> filed = entry.HoldsArrival ? entry : WithArrival(entry: entry, snapshot: snapshot);

        if (!ReferenceEquals(objA: filed, objB: entry) && ordering.Add(filed))
        {
            return filed;
        }

        if (!ordering.TryGetValue(equalValue: filed, actualValue: out SortedEntry<TKey, TSortKey> tied) || tied.HoldsArrival)
        {
            throw new InvalidOperationException(
                $"The key {filed.Key} ties with an entry that holds its arrival. The key comparer does not give "
                + "a consistent order, or this set was not built by this library.");
        }

        ordering.Remove(tied);
        SortedEntry<TKey, TSortKey> refiled = WithArrival(entry: tied, snapshot: snapshot);

        if (!ordering.Add(refiled) || !ordering.Add(filed))
        {
            throw new InvalidOperationException(
                $"The keys {tied.Key} and {filed.Key} tie, and the set does not take them with their arrivals. "
                + "The key comparer does not give a consistent order, or this set was not built by this library.");
        }

        map[refiled.Key] = refiled;

        return filed;
    }

    /// <summary>The entry with the arrival number of its key.</summary>
    private static SortedEntry<TKey, TSortKey> WithArrival(
        SortedEntry<TKey, TSortKey> entry,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot) =>
        new(
            key: entry.Key,
            sortValue: entry.SortValue,
            arrival: snapshot.TryGetArrival(key: entry.Key, arrival: out long arrival)
                ? arrival
                : SortedEntry.LeavingArrival);

    /// <summary>
    ///     True when each entry of a set in this order holds the arrival number of
    ///     its key.
    /// </summary>
    internal virtual bool EntriesHoldArrivals => this.EntryComparer.TiesByArrival;

    /// <summary>
    ///     The arrival number that an entry of this order holds. Call this only
    ///     when <see cref="EntriesHoldArrivals" /> is true.
    /// </summary>
    /// <param name="entry">An entry that this order made.</param>
    /// <returns>The arrival number.</returns>
    internal virtual long ArrivalIn(SortedEntry<TKey, TSortKey> entry) => entry.Arrival;

    /// <summary>The entry of <paramref name="key" /> in this order.</summary>
    /// <param name="key">A key that the snapshot holds.</param>
    /// <param name="snapshot">The snapshot that gives the sort value and the arrival.</param>
    /// <returns>The entry.</returns>
    /// <exception cref="InvalidOperationException">The snapshot does not hold the key.</exception>
    internal SortedEntry<TKey, TSortKey> EntryOf(TKey key, CollectionSnapshot<TKey, TIdentity, TState> snapshot) =>
        new(
            key: key,
            sortValue: this.Project(key: key, snapshot: snapshot),
            arrival: this.ArrivalOf(key: key, snapshot: snapshot));

    /// <summary>
    ///     The exception that <see cref="Project" /> throws for a key that the
    ///     snapshot does not hold.
    /// </summary>
    protected static InvalidOperationException KeyNotInSnapshot(TKey key) =>
        new(
            $"The snapshot does not hold the key {key}, so it has no sort value to file it under. "
            + "A stage only files keys its snapshot holds, so the stage that asked is at fault.");

    /// <inheritdoc />
    internal sealed override OrderedKeys<TKey, TIdentity, TState> CreateFrom(
        IEnumerable<TKey> keys,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
    {
        ImmutableSortedSet<SortedEntry<TKey, TSortKey>>.Builder entries =
            ImmutableSortedSet.CreateBuilder(this.EntryComparer);

        ImmutableDictionary<TKey, SortedEntry<TKey, TSortKey>>.Builder byKey =
            ImmutableDictionary.CreateBuilder<TKey, SortedEntry<TKey, TSortKey>>(this.KeyEqualityComparer);

        // The set of the stage above usually holds the arrival numbers. It is in the sequence of
        // the arrivals, or it is a sort that reads them. A read from its entries costs less than
        // one lookup in the snapshot for each key. See OrderedKeys.Arrivals.
        IEnumerable<KeyValuePair<TKey, long>>? arrivals =
            this.EntryComparer.TiesByArrival && keys is OrderedKeys<TKey, TIdentity, TState> set
                ? set.Arrivals()
                : null;

        if (arrivals is null)
        {
            foreach (TKey key in keys)
            {
                SortedEntry<TKey, TSortKey> entry = this.EntryOf(key: key, snapshot: snapshot);

                if (!entries.Add(entry))
                {
                    entry = this.FileTie(ordering: entries, map: byKey, entry: entry, snapshot: snapshot);
                }

                byKey[key] = entry;
            }
        }
        else
        {
            foreach (KeyValuePair<TKey, long> arrival in arrivals)
            {
                SortedEntry<TKey, TSortKey> entry =
                    new(
                        key: arrival.Key,
                        sortValue: this.Project(key: arrival.Key, snapshot: snapshot),
                        arrival: arrival.Value);

                entries.Add(entry);
                byKey[arrival.Key] = entry;
            }
        }

        return new SortedKeys<TKey, TIdentity, TState, TSortKey>(
            order: this,
            entries: entries.ToImmutable(),
            byKey: byKey.ToImmutable());
    }
}

/// <summary>
///     The sequence of the arrival of the items, which is the order of the
///     collection.
///     <c>ByArrival</c> returns it.
/// </summary>
/// <remarks>
///     <para>
///         This code gives a number to each key one time, at its arrival. Thus,
///         two keys never have the same sort value, and this code never compares
///         the keys. For that cause a collection can list keys of a type with no
///         order of its own.
///     </para>
///     <para>
///         For the same cause, this code never reads a second level. Thus,
///         <see cref="Then{TNext}" /> answers with this order, and does not add
///         a level with no effect. This order also never reads the state, because
///         an update is not an arrival.
///     </para>
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class ArrivalOrder<TKey, TIdentity, TState> : ProjectedKeyOrder<TKey, TIdentity, TState, long>
    where TKey : notnull
    where TIdentity : notnull
{
    internal static readonly ArrivalOrder<TKey, TIdentity, TState> Instance = new(EqualityComparer<TKey>.Default);

    private ArrivalOrder(IEqualityComparer<TKey> keyEqualityComparer)
        : base(keyEqualityComparer)
    {
    }

    /// <inheritdoc />
    internal override bool DependsOnState => false;

    /// <inheritdoc />
    protected internal override SortedEntryComparer<TKey, long> EntryComparer { get; } =
        new(sortComparer: Comparer<long>.Default, keyComparer: NoTieComparer<TKey>.Instance, isDescending: false);

    /// <inheritdoc />
    internal override bool IsEquivalentTo(KeyOrder<TKey, TIdentity, TState> other) =>
        other is ArrivalOrder<TKey, TIdentity, TState> otherTyped
        && ReferenceEquals(objA: this.KeyEqualityComparer, objB: otherTyped.KeyEqualityComparer);

    /// <inheritdoc />
    internal override bool TryReverse(
        OrderedKeys<TKey, TIdentity, TState> keys,
        [NotNullWhen(true)] out OrderedKeys<TKey, TIdentity, TState>? reversedKeys)
    {
        reversedKeys = null;
        return false;
    }

    /// <inheritdoc />
    internal override KeyOrder<TKey, TIdentity, TState> Then<TNext>(SortLevel<TKey, TIdentity, TState, TNext> next) =>
        this;

    /// <inheritdoc />
    internal override KeyOrder<TKey, TIdentity, TState> With(IEqualityComparer<TKey> keyEqualityComparer) =>
        new ArrivalOrder<TKey, TIdentity, TState>(keyEqualityComparer);

    /// <inheritdoc />
    internal override long Project(TKey key, CollectionSnapshot<TKey, TIdentity, TState> snapshot) =>
        snapshot.TryGetArrival(key: key, arrival: out long arrival) ? arrival : throw KeyNotInSnapshot(key);

    /// <inheritdoc />
    /// <remarks>The sort value of this order is the arrival number.</remarks>
    internal override bool EntriesHoldArrivals => true;

    /// <inheritdoc />
    internal override long ArrivalIn(SortedEntry<TKey, long> entry) => entry.SortValue;
}

/// <summary>
///     The second level of an order whose sort values are never equal. Such an
///     order needs no second level.
/// </summary>
/// <remarks>
///     This throws an exception and does not answer. A call to it means that two
///     keys have the same sort value, and this code gives each sort value one
///     time. Such a set is incorrect, and an answer hides that.
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class NoTieComparer<TKey> : IComparer<TKey>
{
    internal static readonly NoTieComparer<TKey> Instance = new();

    private NoTieComparer()
    {
    }

    public int Compare(TKey? x, TKey? y) =>
        throw new InvalidOperationException(
            $"The keys {x} and {y} were filed under the same arrival, which is only ever given to one key. "
            + "This set was not built by this library.");
}

/// <summary>
///     An order that puts each key at a value from its item.
/// </summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
/// <typeparam name="TSortKey">The type of the projected sort value.</typeparam>
/// <remarks>
///     This is internal, because code out of this assembly cannot put an order
///     into a view. Each sort stage builds its own order from the selector that it
///     receives.
///     <see cref="KeyOrder{TKey,TIdentity,TState}" /> is public because
///     <see cref="OrderedKeys{TKey,TIdentity,TState}.Order" /> answers with one.
///     Thus, other code can read an order and cannot give one, and that lets a
///     reader test the statement of <see cref="DependsOnState" />. An order from
///     external code can make that statement incorrectly, and a view then stops
///     its sorts and gives no message.
/// </remarks>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class SortKeyOrder<TKey, TIdentity, TState, TSortKey>
    : ProjectedKeyOrder<TKey, TIdentity, TState, TSortKey>
    where TKey : notnull
    where TIdentity : notnull
{
    /// <summary>
    ///     One of these two fields has a value, and <see cref="DependsOnState" />
    ///     gives which one.
    ///     That is deliberate. An order cannot say that it does not read the state and
    ///     then read the state, because the selector that says it receives no state.
    /// </summary>
    private readonly Func<TKey, TIdentity, TSortKey>? identitySelector;

    /// <summary>
    ///     The levels of this order, as the references from the caller. Each level
    ///     holds the selector and the comparer that the caller gave, and its
    ///     direction.
    /// </summary>
    /// <remarks>
    ///     <see cref="IsEquivalentTo" /> and <see cref="TryReverse" /> compare two
    ///     orders with these levels, and <see cref="Then{TNext}" /> makes the next
    ///     order from them. The changed selector is a new delegate at each
    ///     construction of an order, thus two of them are never equal. The selector
    ///     from the caller is the same instance at each construction from the same
    ///     lambda. The comparer from the caller is also the same instance. An order
    ///     with more than one level has a combined comparer that is new at each
    ///     construction. Thus, its levels identify it and that comparer does not.
    /// </remarks>
    private readonly ImmutableArray<SortLevel<TKey, TIdentity, TState>> levels;

    /// <summary>
    ///     One of these two fields has a value, and <see cref="DependsOnState" />
    ///     gives which one.
    ///     That is deliberate. An order cannot say that it does not read the state and
    ///     then read the state, because the selector that says it receives no state.
    /// </summary>
    private readonly Func<TKey, TIdentity, TState, TSortKey>? selector;

    /// <summary>Makes an order whose sort value comes from the full item.</summary>
    /// <param name="selector">Projects the sort value from a key and its item.</param>
    /// <param name="originalSelectorReference">
    ///     The selector from the caller. This code compares two orders with it.
    /// </param>
    /// <param name="sortComparer">Compares two projected sort values.</param>
    /// <param name="keyComparer">
    ///     Compares two keys with equal sort values. Two keys that this comparer
    ///     ranks equal stay in the sequence of their arrival.
    /// </param>
    /// <param name="isDescending">True when the sort uses the opposite direction.</param>
    /// <remarks>
    ///     Give the reference from a position as near to the code of the caller as
    ///     possible, which is the delegate that the caller wrote and not a delegate
    ///     from it. This code reads two orders as the same order only when these
    ///     references are the same instance.
    /// </remarks>
    public SortKeyOrder(
        Func<TKey, TIdentity, TState, TSortKey> selector,
        object originalSelectorReference,
        IComparer<TSortKey> sortComparer,
        IComparer<TKey> keyComparer,
        bool isDescending)
        : this(
            selector: selector,
            identitySelector: null,
            levels:
            [
                new SortLevel<TKey, TIdentity, TState, TSortKey>(
                    selector: selector,
                    identitySelector: null,
                    selectorReference: originalSelectorReference,
                    comparer: sortComparer,
                    isDescending: isDescending)
            ],
            entryComparer: new SortedEntryComparer<TKey, TSortKey>(
                sortComparer: sortComparer,
                keyComparer: keyComparer,
                isDescending: isDescending),
            keyEqualityComparer: EqualityComparer<TKey>.Default)
    {
    }

    /// <summary>
    ///     Makes an order whose sort value comes from the key and the immutable part
    ///     only. A state edit cannot change the key or that part.
    /// </summary>
    /// <param name="selector">Projects the sort value from a key and its identity.</param>
    /// <param name="originalSelectorReference">
    ///     The selector from the caller. This code compares two orders with it.
    /// </param>
    /// <param name="sortComparer">Compares two projected sort values.</param>
    /// <param name="keyComparer">
    ///     Compares two keys with equal sort values. Two keys that this comparer
    ///     ranks equal stay in the sequence of their arrival.
    /// </param>
    /// <param name="isDescending">True when the sort uses the opposite direction.</param>
    /// <remarks>
    ///     <para>
    ///         <see cref="DependsOnState" /> gives the benefit. A stage in this order
    ///         does not sort a key again at a state edit, and the construction of a
    ///         stage does not read the state map.
    ///     </para>
    ///     <para>
    ///         Give the reference from a position as near to the code of the caller as
    ///         possible, for the cause in the other constructor.
    ///     </para>
    /// </remarks>
    public SortKeyOrder(
        Func<TKey, TIdentity, TSortKey> selector,
        object originalSelectorReference,
        IComparer<TSortKey> sortComparer,
        IComparer<TKey> keyComparer,
        bool isDescending)
        : this(
            selector: null,
            identitySelector: selector,
            levels:
            [
                new SortLevel<TKey, TIdentity, TState, TSortKey>(
                    selector: null,
                    identitySelector: selector,
                    selectorReference: originalSelectorReference,
                    comparer: sortComparer,
                    isDescending: isDescending)
            ],
            entryComparer: new SortedEntryComparer<TKey, TSortKey>(
                sortComparer: sortComparer,
                keyComparer: keyComparer,
                isDescending: isDescending),
            keyEqualityComparer: EqualityComparer<TKey>.Default)
    {
    }

    // Makes an order from its parts. An order with more than one level uses this. One of the two
    // selectors has a value.
    internal SortKeyOrder(
        Func<TKey, TIdentity, TState, TSortKey>? selector,
        Func<TKey, TIdentity, TSortKey>? identitySelector,
        ImmutableArray<SortLevel<TKey, TIdentity, TState>> levels,
        SortedEntryComparer<TKey, TSortKey> entryComparer,
        IEqualityComparer<TKey> keyEqualityComparer)
        : base(keyEqualityComparer)
    {
        this.selector = selector;
        this.identitySelector = identitySelector;
        this.levels = levels;
        this.EntryComparer = entryComparer;
    }

    /// <inheritdoc />
    internal override bool DependsOnState => this.identitySelector is null;

    /// <inheritdoc />
    protected internal override SortedEntryComparer<TKey, TSortKey> EntryComparer { get; }

    /// <summary>
    ///     True when <paramref name="other" /> sorts on the same values with the same
    ///     comparers at each level. The direction is the same at each level, or it is
    ///     the opposite at each level.
    /// </summary>
    /// <param name="other">The order to compare against.</param>
    /// <param name="isSameDirection">
    ///     True when each level of the two orders has the same direction. It has a
    ///     value only when the two orders agree.
    /// </param>
    /// <returns>True when the direction is the only difference between the two orders.</returns>
    /// <remarks>
    ///     <para>
    ///         This code compares references only. It does not identify two orders
    ///         that use two equal comparers with different instances, or two lambdas
    ///         that read the same field. That costs one build that the stage can
    ///         omit, and it never puts a list in an incorrect order.
    ///     </para>
    ///     <para>
    ///         Two orders whose levels change direction one by one are different
    ///         orders. The keys that one level ranks equal keep their sequence from
    ///         the next level. No read of the set from its end gives that sequence.
    ///     </para>
    /// </remarks>
    private bool SortsTheSameValueAs(KeyOrder<TKey, TIdentity, TState> other, out bool isSameDirection)
    {
        isSameDirection = false;

        if (other is not SortKeyOrder<TKey, TIdentity, TState, TSortKey> otherTyped
            || !ReferenceEquals(objA: this.KeyEqualityComparer, objB: otherTyped.KeyEqualityComparer)
            || !ReferenceEquals(objA: this.EntryComparer.KeyComparer, objB: otherTyped.EntryComparer.KeyComparer)
            || this.levels.Length != otherTyped.levels.Length)
        {
            return false;
        }

        bool isEachSame = true;
        bool isEachOpposite = true;

        for (int index = 0; index < this.levels.Length; index++)
        {
            SortLevel<TKey, TIdentity, TState> level = this.levels[index];
            SortLevel<TKey, TIdentity, TState> otherLevel = otherTyped.levels[index];

            if (!ReferenceEquals(objA: level.Selector, objB: otherLevel.Selector)
                || !ReferenceEquals(objA: level.Comparer, objB: otherLevel.Comparer))
            {
                return false;
            }

            if (level.IsDescending == otherLevel.IsDescending)
            {
                isEachOpposite = false;
            }
            else
            {
                isEachSame = false;
            }
        }

        isSameDirection = isEachSame;

        return isEachSame || isEachOpposite;
    }

    /// <inheritdoc />
    internal override bool IsEquivalentTo(KeyOrder<TKey, TIdentity, TState> other) =>
        this.SortsTheSameValueAs(other: other, isSameDirection: out bool isSameDirection) && isSameDirection;

    /// <inheritdoc />
    internal override bool TryReverse(
        OrderedKeys<TKey, TIdentity, TState> keys,
        [NotNullWhen(true)] out OrderedKeys<TKey, TIdentity, TState>? reversedKeys)
    {
        if (this.SortsTheSameValueAs(other: keys.Order, isSameDirection: out bool isSameDirection)
            && !isSameDirection)
        {
            // This code reads a set in its own direction from its end. A set that it reads from its
            // end goes back to its own direction. Neither copies the set.
            switch (keys)
            {
                case SortedKeys<TKey, TIdentity, TState, TSortKey> sortedKeys:
                    reversedKeys =
                        new ReversedKeys<TKey, TIdentity, TState, TSortKey>(source: sortedKeys, order: this);

                    return true;
                case ReversedKeys<TKey, TIdentity, TState, TSortKey> reversedSortedKeys:
                    reversedKeys = reversedSortedKeys.Source.WithOrder(this);
                    return true;
            }
        }

        reversedKeys = null;
        return false;
    }

    /// <inheritdoc />
    /// <remarks>
    ///     The second level makes a pair of the two sort value types. The third level
    ///     and each level after it make an order that holds the sort values as objects.
    ///     A deeper pair for each level makes a deeper generic type for each level, and
    ///     the native AOT compiler stops at a depth.
    /// </remarks>
    internal override KeyOrder<TKey, TIdentity, TState> Then<TNext>(SortLevel<TKey, TIdentity, TState, TNext> next) =>
        this.levels.Length == 1
            ? this.levels[0]
                .PairWith(
                    next: next,
                    keyComparer: this.EntryComparer.KeyComparer,
                    keyEqualityComparer: this.KeyEqualityComparer)
            : SortValuesOrder.Create(
                levels: this.levels.Add(next),
                keyComparer: this.EntryComparer.KeyComparer,
                keyEqualityComparer: this.KeyEqualityComparer);

    /// <inheritdoc />
    internal override KeyOrder<TKey, TIdentity, TState> With(IEqualityComparer<TKey> keyEqualityComparer) =>
        new SortKeyOrder<TKey, TIdentity, TState, TSortKey>(
            selector: this.selector,
            identitySelector: this.identitySelector,
            levels: this.levels,
            entryComparer: this.EntryComparer,
            keyEqualityComparer: keyEqualityComparer);

    /// <inheritdoc />
    /// <remarks>
    ///     An order that does not read the state also does not read the state map,
    ///     which is one lookup less for each key. A new build does this for each key
    ///     that it keeps.
    ///     The two paths give different answers only for a key that the identity map
    ///     holds and the state map does not hold. <c>Resolve</c> writes the two maps
    ///     together, thus that condition cannot occur.
    /// </remarks>
    internal override TSortKey Project(TKey key, CollectionSnapshot<TKey, TIdentity, TState> snapshot)
    {
        if (this.identitySelector is not null)
        {
            return snapshot.TryGetIdentity(key: key, identity: out TIdentity? identityOnly)
                ? this.identitySelector(arg1: key, arg2: identityOnly)
                : throw KeyNotInSnapshot(key);
        }

        return snapshot.TryGetHalves(key: key, identity: out TIdentity? identity, state: out TState? state)
            // ReSharper disable once NullableWarningSuppressionIsUsed - exactly one of the two
            // selectors is set, and identitySelector being null is what says it is this one.
            ? this.selector!(arg1: key, arg2: identity, arg3: state)
            : throw KeyNotInSnapshot(key);
    }
}

file sealed class SortedKeys<TKey, TIdentity, TState, TSortKey> : OrderedKeys<TKey, TIdentity, TState>
    where TKey : notnull
    where TIdentity : notnull
{
    /// <summary>
    ///     The largest number of entries that fail that <see cref="Keep" /> keeps
    ///     in a list. After that number, it keeps the positions of the next entries
    ///     that fail in a <see cref="PositionSet" />.
    /// </summary>
    /// <remarks>
    ///     A list of each entry that fails used 2 MB when 100,000 keys failed. A
    ///     position costs a lookup of <c>O(log n)</c> when the code removes its
    ///     entry, and those lookups made the filter slower on 7,000 keys. Thus, the
    ///     list keeps a usual filter fast, and the positions keep the memory of a
    ///     large filter small. A list of this size holds an array of 64 KB in a
    ///     64-bit process. The runtime puts an array of 85,000 bytes or more on the
    ///     large object heap.
    /// </remarks>
    private const int LargestFailedList = 8_192;

    private readonly ImmutableDictionary<TKey, SortedEntry<TKey, TSortKey>> byKey;
    private readonly ImmutableSortedSet<SortedEntry<TKey, TSortKey>> entries;
    private readonly ProjectedKeyOrder<TKey, TIdentity, TState, TSortKey> order;

    internal SortedKeys(
        ProjectedKeyOrder<TKey, TIdentity, TState, TSortKey> order,
        ImmutableSortedSet<SortedEntry<TKey, TSortKey>> entries,
        ImmutableDictionary<TKey, SortedEntry<TKey, TSortKey>> byKey)
    {
        this.order = order;
        this.entries = entries;
        this.byKey = byKey;
    }

    internal override KeyOrder<TKey, TIdentity, TState> Order => this.order;

    public override int Count => this.entries.Count;

    public override TKey this[int index] => this.entries[index].Key;

    public override bool Contains(TKey key) => this.byKey.ContainsKey(key);

    internal override bool TryGetKey(TKey named, out TKey key) =>
        this.byKey.TryGetKey(equalKey: named, actualKey: out key);

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">
    ///     The map holds the key and the ordering does not hold its entry. That
    ///     condition cannot occur, and it means an incorrect build of this set.
    /// </exception>
    /// <remarks>
    ///     The two answers here are different types of answer. A key that this set
    ///     does not hold is missing, which is the meaning of -1 and the meaning that
    ///     each caller reads. A key that the map holds, and whose entry is not in the
    ///     ordering, is not an answer. This code writes the map and the ordering
    ///     together, thus one with a key that the other does not have means that the
    ///     two are no longer equal. An answer of -1 reports an incorrect set as a
    ///     usual missing key, and a stage then adds keys to a set that is incorrect.
    /// </remarks>
    internal override int IndexOfInternal(TKey key)
    {
        if (!this.byKey.TryGet(key: key, value: out SortedEntry<TKey, TSortKey>? entry))
        {
            return -1;
        }

        int index = this.entries.IndexOf(entry);

        return index >= 0
            ? index
            : throw new InvalidOperationException(
                $"The key {key} is filed under a sort value that is not in the ordering. The two "
                + "are only ever written together, so this set was not built by this library.");
    }

    internal override OrderedKeys<TKey, TIdentity, TState> Add(
        TKey key,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot) =>
        this.AddSorted(key: key, snapshot: snapshot);

    internal override OrderedKeys<TKey, TIdentity, TState> Remove(TKey key) => this.RemoveSorted(key);

    public override IEnumerator<TKey> GetEnumerator() => this.entries.Select(static entry => entry.Key).GetEnumerator();

    /// <summary>
    ///     Compares two sort values. A set read from its end uses this to find the
    ///     two ends of a run of equal sort values.
    /// </summary>
    internal IComparer<TSortKey> SortComparer => this.order.EntryComparer.SortComparer;

    /// <inheritdoc />
    internal override IEnumerable<KeyValuePair<TKey, long>>? Arrivals() =>
        this.order.EntriesHoldArrivals ? this.ArrivalsOfEntries() : null;

    private IEnumerable<KeyValuePair<TKey, long>> ArrivalsOfEntries()
    {
        // ReSharper disable once ForeachCanBeConvertedToQueryUsingAnotherGetEnumerator - A query reads the
        // set through IEnumerable, which boxes its enumerator, and allocates a closure.
        foreach (SortedEntry<TKey, TSortKey> entry in this.entries)
        {
            yield return new KeyValuePair<TKey, long>(key: entry.Key, value: this.order.ArrivalIn(entry));
        }
    }

    /// <summary>The entry at a position, at a cost of <c>O(log n)</c>.</summary>
    internal SortedEntry<TKey, TSortKey> EntryAt(int index) => this.entries[index];

    /// <summary>The entries from the last to the first, with no copy.</summary>
    internal IEnumerable<SortedEntry<TKey, TSortKey>> EntriesFromEnd() => this.entries.Reverse();

    /// <summary>
    ///     The first and the last position of the run of equal sort values that holds
    ///     a position. See <see cref="SortedRuns.Around{TKey,TSortKey}" />.
    /// </summary>
    internal (int First, int Last) RunAround(int index) =>
        SortedRuns.Around(entries: this.entries, comparer: this.SortComparer, index: index);

    /// <summary>
    ///     This set with a different order. The order must put the entries in the
    ///     sequence that they have, because the entries keep the comparer of their
    ///     construction. A set read from its end and then from its start again gets
    ///     the order of that second change through this method.
    /// </summary>
    internal SortedKeys<TKey, TIdentity, TState, TSortKey> WithOrder(
        ProjectedKeyOrder<TKey, TIdentity, TState, TSortKey> order) =>
        new(order: order, entries: this.entries, byKey: this.byKey);

    /// <inheritdoc />
    /// <remarks>
    ///     <para>
    ///         An entry that a filter keeps has the key and the sort value of the
    ///         entry here, because a filter keeps this order. Thus, this code makes
    ///         no entry and reads no sort value. It tests each key one time, and
    ///         keeps a list of the entries that fail, up to
    ///         <see cref="LargestFailedList" />. After that, it keeps the positions
    ///         of the entries that fail.
    ///     </para>
    ///     <para>
    ///         When no key fails, the result is this set, and a filter that is off
    ///         costs one test for each key. When few keys fail, the result is this
    ///         set without them, which one builder for each tree removes. When many
    ///         keys fail, the result is a new build of the entries that pass. A
    ///         removal writes a path through each tree, and the paths of two near
    ///         keys share nodes. A test compared the two forms on 7,000 entries and
    ///         on 100,000 entries, with the failed keys spread through the order. Up
    ///         to a third of the keys, the removal cost less time and less memory.
    ///         From a half, it cost more. Thus, this code removes up to two failed
    ///         keys for each three keys that pass, which is 40 percent.
    ///     </para>
    /// </remarks>
    internal override OrderedKeys<TKey, TIdentity, TState> Keep(
        Func<TKey, bool> keeps,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot) =>
        this.KeepSorted(keeps);

    /// <summary>
    ///     <see cref="Keep" />, with the result as this type. This form reads no sort
    ///     value, thus it needs no snapshot.
    /// </summary>
    internal SortedKeys<TKey, TIdentity, TState, TSortKey> KeepSorted(Func<TKey, bool> keeps)
    {
        List<SortedEntry<TKey, TSortKey>>? failed = null;
        PositionSet? later = null;

        // One walk gives the entries and then their positions. A using statement makes the enumerator
        // read-only. Thus, MoveNext changes a copy, and the walk does not move.
        ImmutableSortedSet<SortedEntry<TKey, TSortKey>>.Enumerator walk = this.entries.GetEnumerator();

        try
        {
            while (walk.MoveNext())
            {
                SortedEntry<TKey, TSortKey> entry = walk.Current;

                if (keeps(entry.Key))
                {
                    continue;
                }

                if ((failed ??= []).Count < LargestFailedList)
                {
                    failed.Add(entry);
                    continue;
                }

                int position = this.entries.IndexOf(entry);
                later = new PositionSet(length: this.entries.Count);
                later.Add(position);

                while (walk.MoveNext())
                {
                    position++;

                    if (!keeps(walk.Current.Key))
                    {
                        later.Add(position);
                    }
                }
            }
        }
        finally
        {
            walk.Dispose();
        }

        if (failed is null)
        {
            return this;
        }

        int failedCount = failed.Count + (later?.Count ?? 0);
        int kept = this.entries.Count - failedCount;

        // When no key passes, the result is empty, and a walk of the entries finds nothing to keep.
        if (kept == 0)
        {
            return new SortedKeys<TKey, TIdentity, TState, TSortKey>(
                order: this.order,
                entries: this.entries.Clear(),
                byKey: this.byKey.Clear());
        }

        return failedCount * 3 <= kept * 2
            ? this.Without(failed: failed, later: later)
            : this.OnlyAround(failed: failed, later: later);
    }

    /// <inheritdoc />
    internal override OrderedKeys<TKey, TIdentity, TState>? Rebase(
        OrderedKeys<TKey, TIdentity, TState> members,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot) =>
        this.RebaseSorted(members: members, snapshot: snapshot);

    /// <summary><see cref="Rebase" />, with the result as this type.</summary>
    /// <remarks>
    ///     <para>
    ///         This code removes each entry whose key is not in the members. It adds
    ///         an entry for each member that this set does not hold. One builder for
    ///         each tree does the two. A key that comes costs a sort value, an entry,
    ///         and a path through each tree, and a key that leaves costs a path only.
    ///     </para>
    ///     <para>
    ///         A test compared the edits against a build of the new set. It used 7,000
    ///         entries and 100,000 entries, with the keys spread through the order.
    ///         Keys that leave cost less as edits up to a half of the set, and about
    ///         the same at a half. Keys that come cost less as edits up to two thirds
    ///         of the set, and each one cost about two keys that leave. Thus, this code
    ///         counts one for each key that leaves and two for each key that comes. It
    ///         stops, and answers null, when the count passes the number of members.
    ///     </para>
    /// </remarks>
    internal SortedKeys<TKey, TIdentity, TState, TSortKey>? RebaseSorted(
        OrderedKeys<TKey, TIdentity, TState> members,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
    {
        int cost = 0;
        List<SortedEntry<TKey, TSortKey>>? leaving = null;

        // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator - The loop
        // stops when the count passes its limit. A query reads the set through IEnumerable, which
        // boxes its enumerator, and allocates a closure.
        foreach (SortedEntry<TKey, TSortKey> entry in this.entries)
        {
            if (members.Contains(entry.Key))
            {
                continue;
            }

            if (++cost > members.Count)
            {
                return null;
            }

            (leaving ??= []).Add(entry);
        }

        List<TKey>? coming = null;

        // ReSharper disable once LoopCanBePartlyConvertedToQuery - The loop stops when the count
        // passes its limit, and a query allocates a closure.
        foreach (TKey key in members)
        {
            if (this.byKey.ContainsKey(key))
            {
                continue;
            }

            cost += 2;

            if (cost > members.Count)
            {
                return null;
            }

            (coming ??= []).Add(key);
        }

        if (leaving is null && coming is null)
        {
            return this;
        }

        ImmutableSortedSet<SortedEntry<TKey, TSortKey>>.Builder ordering = this.entries.ToBuilder();
        ImmutableDictionary<TKey, SortedEntry<TKey, TSortKey>>.Builder map = this.byKey.ToBuilder();

        foreach (SortedEntry<TKey, TSortKey> entry in leaving ?? [])
        {
            ordering.Remove(entry);
            map.Remove(entry.Key);
        }

        foreach (TKey key in coming ?? [])
        {
            // This throws an exception for a key that the snapshot does not hold. See
            // ProjectedKeyOrder.Project.
            SortedEntry<TKey, TSortKey> entry = this.order.EntryOf(key: key, snapshot: snapshot);

            if (!ordering.Add(entry))
            {
                entry = this.order.FileTie(ordering: ordering, map: map, entry: entry, snapshot: snapshot);
            }

            map[key] = entry;
        }

        return new SortedKeys<TKey, TIdentity, TState, TSortKey>(
            order: this.order,
            entries: ordering.ToImmutable(),
            byKey: map.ToImmutable());
    }

    /// <summary>
    ///     <see cref="Add" />, with the result as this type. A set read from its end
    ///     adds through this method and keeps the result as its source.
    /// </summary>
    internal SortedKeys<TKey, TIdentity, TState, TSortKey> AddSorted(
        TKey key,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
    {
        // This throws an exception for a key that the snapshot does not hold. See
        // ProjectedKeyOrder.Project.
        TSortKey sortValue = this.order.Project(key: key, snapshot: snapshot);

        // This code sorts a key in the set again, and does not add it a second time. The map holds
        // one entry for each key and the ordering holds one entry for each sort value. An add of a
        // key in the set, at a different value, leaves the previous entry in the ordering with no
        // key. The set then counts that entry, gives the key two times, and does not agree with its
        // own map. A second sort of a stage comes here with a key that is in the set.
        if (!this.byKey.TryGet(key: key, value: out SortedEntry<TKey, TSortKey>? filed))
        {
            SortedEntry<TKey, TSortKey> added =
                new(key: key, sortValue: sortValue, arrival: this.order.ArrivalOf(key: key, snapshot: snapshot));

            ImmutableSortedSet<SortedEntry<TKey, TSortKey>> withAdded = this.entries.Add(added);

            // The set gives itself back when it does not take the entry. That is a tie. See FileTie.
            return ReferenceEquals(objA: withAdded, objB: this.entries)
                ? this.WithTie(entries: this.entries, byKey: this.byKey, entry: added, snapshot: snapshot)
                : new SortedKeys<TKey, TIdentity, TState, TSortKey>(
                    order: this.order,
                    entries: withAdded,
                    byKey: this.byKey.Add(key: key, value: added));
        }

        // A value that the comparer finds equal puts the key at the same position. Each read of a
        // sort value goes through this comparer, thus the filed entry can stay. The usual update
        // does not change the sort value, and this keeps the two trees with no copy.
        if (this.SortComparer.Compare(x: filed.SortValue, y: sortValue) == 0)
        {
            return this;
        }

        // An update is not an arrival, thus the key keeps the arrival of its entry. A stage removes
        // a key that an edit replaced before it adds that key again. That add makes a new entry
        // above, with the new arrival.
        SortedEntry<TKey, TSortKey> entry = new(key: key, sortValue: sortValue, arrival: filed.Arrival);
        ImmutableSortedSet<SortedEntry<TKey, TSortKey>> withoutFiled = this.entries.Remove(filed);
        ImmutableSortedSet<SortedEntry<TKey, TSortKey>> withEntry = withoutFiled.Add(entry);

        return ReferenceEquals(objA: withEntry, objB: withoutFiled)
            ? this.WithTie(entries: withoutFiled, byKey: this.byKey, entry: entry, snapshot: snapshot)
            : new SortedKeys<TKey, TIdentity, TState, TSortKey>(
                order: this.order,
                entries: withEntry,
                byKey: this.byKey.SetItem(key: key, value: entry));
    }

    /// <summary>
    ///     The set with an entry that <paramref name="entries" /> did not take,
    ///     because it ties with an entry there. See
    ///     <see cref="ProjectedKeyOrder{TKey,TIdentity,TState,TSortKey}.FileTie" />.
    /// </summary>
    private SortedKeys<TKey, TIdentity, TState, TSortKey> WithTie(
        ImmutableSortedSet<SortedEntry<TKey, TSortKey>> entries,
        ImmutableDictionary<TKey, SortedEntry<TKey, TSortKey>> byKey,
        SortedEntry<TKey, TSortKey> entry,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
    {
        ImmutableSortedSet<SortedEntry<TKey, TSortKey>>.Builder ordering = entries.ToBuilder();
        ImmutableDictionary<TKey, SortedEntry<TKey, TSortKey>>.Builder map = byKey.ToBuilder();
        map[entry.Key] = this.order.FileTie(ordering: ordering, map: map, entry: entry, snapshot: snapshot);

        return new SortedKeys<TKey, TIdentity, TState, TSortKey>(
            order: this.order,
            entries: ordering.ToImmutable(),
            byKey: map.ToImmutable());
    }

    /// <summary><see cref="Remove" />, with the result as this type.</summary>
    internal SortedKeys<TKey, TIdentity, TState, TSortKey> RemoveSorted(TKey key) =>
        this.byKey.TryGet(key: key, value: out SortedEntry<TKey, TSortKey>? entry)
            ? new SortedKeys<TKey, TIdentity, TState, TSortKey>(
                order: this.order,
                entries: this.entries.Remove(entry),
                byKey: this.byKey.Remove(key))
            : this;

    /// <summary>This set without the entries that fail, with one builder for each tree.</summary>
    /// <param name="failed">The first entries of this set that fail.</param>
    /// <param name="later">The positions of the next entries that fail, or null.</param>
    /// <returns>The set without the entries that fail.</returns>
    /// <remarks>
    ///     <para>
    ///         A builder copies a node of a frozen tree at its first write, and then
    ///         writes into the copy. Thus, two removals near each other copy their
    ///         shared path one time. Each node of the result is a node of this set,
    ///         or one copy of a node.
    ///     </para>
    ///     <para>
    ///         The indexer of the set finds the entry at each position of
    ///         <paramref name="later" /> at a cost of <c>O(log n)</c>, and does not
    ///         read the other entries. A second walk reads each entry, which costs
    ///         more than those lookups when few keys fail. Thus, this code uses the
    ///         indexer.
    ///     </para>
    /// </remarks>
    private SortedKeys<TKey, TIdentity, TState, TSortKey> Without(
        List<SortedEntry<TKey, TSortKey>> failed,
        PositionSet? later)
    {
        ImmutableSortedSet<SortedEntry<TKey, TSortKey>>.Builder ordering = this.entries.ToBuilder();
        ImmutableDictionary<TKey, SortedEntry<TKey, TSortKey>>.Builder map = this.byKey.ToBuilder();

        foreach (SortedEntry<TKey, TSortKey> entry in failed)
        {
            ordering.Remove(entry);
            map.Remove(entry.Key);
        }

        int cursor = 0;

        while (later is not null && later.TryNext(cursor: ref cursor, position: out int position))
        {
            SortedEntry<TKey, TSortKey> entry = this.entries[position];
            ordering.Remove(entry);
            map.Remove(entry.Key);
        }

        return new SortedKeys<TKey, TIdentity, TState, TSortKey>(
            order: this.order,
            entries: ordering.ToImmutable(),
            byKey: map.ToImmutable());
    }

    /// <summary>A new set of the entries of this set that did not fail.</summary>
    /// <param name="failed">The first entries of this set that fail, in the order of this set.</param>
    /// <param name="later">The positions of the next entries that fail, or null.</param>
    /// <returns>The set of the other entries.</returns>
    /// <remarks>
    ///     The entries that fail come in the order of this set. Thus, one walk of
    ///     the two skips each entry that fails, with no second test and no lookup.
    ///     The walk counts the positions only when <paramref name="later" /> holds
    ///     some.
    /// </remarks>
    private SortedKeys<TKey, TIdentity, TState, TSortKey> OnlyAround(
        // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the list, which the one caller
        // gives, and the indexer of a List<T> costs less than the indexer of the interface.
        List<SortedEntry<TKey, TSortKey>> failed,
        PositionSet? later)
    {
        ImmutableSortedSet<SortedEntry<TKey, TSortKey>>.Builder ordering =
            ImmutableSortedSet.CreateBuilder(this.order.EntryComparer);

        ImmutableDictionary<TKey, SortedEntry<TKey, TSortKey>>.Builder map =
            ImmutableDictionary.CreateBuilder<TKey, SortedEntry<TKey, TSortKey>>(this.byKey.KeyComparer);

        int next = 0;

        if (later is null)
        {
            foreach (SortedEntry<TKey, TSortKey> entry in this.entries)
            {
                if (next < failed.Count && ReferenceEquals(objA: entry, objB: failed[next]))
                {
                    next++;
                    continue;
                }

                ordering.Add(entry);
                map[entry.Key] = entry;
            }
        }
        else
        {
            int position = 0;

            foreach (SortedEntry<TKey, TSortKey> entry in this.entries)
            {
                int at = position++;

                if (next < failed.Count && ReferenceEquals(objA: entry, objB: failed[next]))
                {
                    next++;
                    continue;
                }

                if (later.Contains(at))
                {
                    continue;
                }

                ordering.Add(entry);
                map[entry.Key] = entry;
            }
        }

        return new SortedKeys<TKey, TIdentity, TState, TSortKey>(
            order: this.order,
            entries: ordering.ToImmutable(),
            byKey: map.ToImmutable());
    }
}

/// <summary>
///     A sorted set read from its end to its start, with no copy of that set. A
///     sort stage holds one of these when its order becomes the same order in the
///     opposite direction. The stage then sorts no key again.
/// </summary>
/// <remarks>
///     <para>
///         This is not the inner set in the opposite sequence. The key breaks a
///         tie in ascending order at each direction of a sort. Thus, two keys with
///         equal sort values keep their sequence when the direction changes. This
///         set reads the runs of equal sort values from the last run to the first,
///         and reads each run from its start. A build of the set in the new order
///         gives the same sequence, and the tests compare the two.
///     </para>
///     <para>
///         A position in this set maps to a position in the inner set through the
///         run that holds it. The inner set gives the entry at a position at a cost
///         of <c>O(log n)</c>. <see cref="SortedRuns" /> finds the two ends of a
///         run from the position, at the same cost. Thus, a read of one position
///         costs <c>O(log n)</c>, and a read of all the keys costs <c>O(n)</c>.
///         Before, the stage copied the set into a new
///         sorted set at each change of direction. That cost <c>O(n log n)</c> and
///         one allocation for each key.
///     </para>
/// </remarks>
// ReSharper disable once InheritdocConsiderUsage
file sealed class ReversedKeys<TKey, TIdentity, TState, TSortKey> : OrderedKeys<TKey, TIdentity, TState>
    where TKey : notnull
    where TIdentity : notnull
{
    private readonly ProjectedKeyOrder<TKey, TIdentity, TState, TSortKey> order;

    internal ReversedKeys(
        SortedKeys<TKey, TIdentity, TState, TSortKey> source,
        ProjectedKeyOrder<TKey, TIdentity, TState, TSortKey> order)
    {
        this.Source = source;
        this.order = order;
    }

    /// <summary>The set in its own direction.</summary>
    internal SortedKeys<TKey, TIdentity, TState, TSortKey> Source { get; }

    internal override KeyOrder<TKey, TIdentity, TState> Order => this.order;

    /// <inheritdoc />
    internal override IEnumerable<KeyValuePair<TKey, long>>? Arrivals() => this.Source.Arrivals();

    public override int Count => this.Source.Count;

    public override TKey this[int index]
    {
        get
        {
            if (index < 0 || index >= this.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            // The runs mirror as blocks, thus the entry at the mirrored position is in the run that
            // holds the answer. The answer is at the same distance from the start of that run as
            // this index is from the start of the mirrored block.
            (int first, int last) = this.Source.RunAround(this.Count - 1 - index);

            return this.Source.EntryAt(first + index - (this.Count - 1 - last)).Key;
        }
    }

    public override bool Contains(TKey key) => this.Source.Contains(key);

    internal override bool TryGetKey(TKey named, out TKey key) => this.Source.TryGetKey(named: named, key: out key);

    internal override int IndexOfInternal(TKey key)
    {
        int index = this.Source.IndexOfInternal(key);

        if (index < 0)
        {
            return -1;
        }

        (int first, int last) = this.Source.RunAround(index);

        return this.Count - 1 - last + index - first;
    }

    internal override OrderedKeys<TKey, TIdentity, TState> Add(
        TKey key,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
    {
        SortedKeys<TKey, TIdentity, TState, TSortKey> source = this.Source.AddSorted(key: key, snapshot: snapshot);

        return ReferenceEquals(objA: source, objB: this.Source)
            ? this
            : new ReversedKeys<TKey, TIdentity, TState, TSortKey>(source: source, order: this.order);
    }

    internal override OrderedKeys<TKey, TIdentity, TState> Remove(TKey key)
    {
        SortedKeys<TKey, TIdentity, TState, TSortKey> source = this.Source.RemoveSorted(key);

        return ReferenceEquals(objA: source, objB: this.Source)
            ? this
            : new ReversedKeys<TKey, TIdentity, TState, TSortKey>(source: source, order: this.order);
    }

    /// <inheritdoc />
    /// <remarks>
    ///     A filter keeps some of the entries of this set. The set in its own
    ///     direction holds those entries, thus it keeps them, and this view reads
    ///     the result from its end. No key gets a new entry or a new sort.
    /// </remarks>
    internal override OrderedKeys<TKey, TIdentity, TState> Keep(
        Func<TKey, bool> keeps,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
    {
        SortedKeys<TKey, TIdentity, TState, TSortKey> source = this.Source.KeepSorted(keeps);

        return ReferenceEquals(objA: source, objB: this.Source)
            ? this
            : new ReversedKeys<TKey, TIdentity, TState, TSortKey>(source: source, order: this.order);
    }

    /// <inheritdoc />
    /// <remarks>
    ///     The set in its own direction keeps the entries, and this view reads them
    ///     from the end. Thus, the edits go to that set, as each add goes there.
    /// </remarks>
    internal override OrderedKeys<TKey, TIdentity, TState>? Rebase(
        OrderedKeys<TKey, TIdentity, TState> members,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
    {
        SortedKeys<TKey, TIdentity, TState, TSortKey>? source = this.Source.RebaseSorted(members: members, snapshot: snapshot);

        return source is null
            ? null
            : ReferenceEquals(objA: source, objB: this.Source)
                ? this
                : new ReversedKeys<TKey, TIdentity, TState, TSortKey>(source: source, order: this.order);
    }

    public override IEnumerator<TKey> GetEnumerator()
    {
        // The inner set gives its entries from its end. This code collects one run, and gives the
        // run from its start when the next entry has a different sort value.
        List<TKey> run = [];
        SortedEntry<TKey, TSortKey>? previous = null;

        foreach (SortedEntry<TKey, TSortKey> entry in this.Source.EntriesFromEnd())
        {
            if (previous is not null
                && this.Source.SortComparer.Compare(x: entry.SortValue, y: previous.SortValue) != 0)
            {
                for (int index = run.Count - 1; index >= 0; index--)
                {
                    yield return run[index];
                }

                run.Clear();
            }

            run.Add(entry.Key);
            previous = entry;
        }

        for (int index = run.Count - 1; index >= 0; index--)
        {
            yield return run[index];
        }
    }
}

/// <summary>
///     Finds the run of equal sort values that holds a position of a sorted set.
/// </summary>
/// <remarks>
///     <para>
///         The set can find the entry at a position, and the position of an entry,
///         at a cost of <c>O(log n)</c> for each. It cannot find the ends of a run
///         by position. Thus, this code makes a probe entry with the sort value of
///         the run. The entry comparer puts the probe before all the entries of the
///         run, or after them. The set does not hold the probe, and gives the
///         position where it can put the probe. That position is one end of the
///         run, at the cost of one search, for a run of each length.
///     </para>
///     <para>
///         The probe has an arrival of <see cref="long.MinValue" /> or
///         <see cref="long.MaxValue" />. When one of two arrivals is that of a
///         probe, <see cref="SortedEntryComparer{TKey,TSortKey}" /> compares the
///         arrivals, and not the keys. An entry of the set has an arrival number
///         of zero or more, <see cref="SortedEntry.NoArrival" />, or
///         <see cref="SortedEntry.LeavingArrival" />. The snapshot checks the
///         increment of an arrival number for an overflow. Thus, no entry of the
///         set has the arrival of a probe, and no entry is equal to a probe.
///     </para>
///     <para>
///         Most runs have one entry. Thus, the search reads the two neighbors
///         first, and makes a probe only on a side where the neighbor is in the run.
///     </para>
/// </remarks>
internal static class SortedRuns
{
    /// <summary>
    ///     The first and the last position of the run of equal sort values that holds
    ///     <paramref name="index" />.
    /// </summary>
    /// <param name="entries">The sorted set.</param>
    /// <param name="comparer">The sort comparer of the entry comparer of the set.</param>
    /// <param name="index">A position in the set.</param>
    internal static (int First, int Last) Around<TKey, TSortKey>(
        ImmutableSortedSet<SortedEntry<TKey, TSortKey>> entries,
        IComparer<TSortKey> comparer,
        int index)
        where TKey : notnull
    {
        SortedEntry<TKey, TSortKey> entry = entries[index];

        int first =
            index > 0 && comparer.Compare(x: entries[index - 1].SortValue, y: entry.SortValue) == 0
                ? PositionOfProbe(entries: entries, entry: entry, arrival: long.MinValue)
                : index;

        // The probe after the run goes at the position after the last entry of the run.
        int last =
            index < entries.Count - 1 && comparer.Compare(x: entries[index + 1].SortValue, y: entry.SortValue) == 0
                ? PositionOfProbe(entries: entries, entry: entry, arrival: long.MaxValue) - 1
                : index;

        return (first, last);
    }

    /// <summary>
    ///     The position where the set can put a probe with the sort value of
    ///     <paramref name="entry" /> and the given arrival.
    /// </summary>
    private static int PositionOfProbe<TKey, TSortKey>(
        ImmutableSortedSet<SortedEntry<TKey, TSortKey>> entries,
        SortedEntry<TKey, TSortKey> entry,
        long arrival)
        where TKey : notnull
    {
        SortedEntry<TKey, TSortKey> probe = new(key: entry.Key, sortValue: entry.SortValue, arrival: arrival);

        // The set does not hold the probe. Thus, IndexOf gives the complement of that position.
        return ~entries.IndexOf(probe);
    }
}

/// <summary>
///     A continuous window of a second ordered set, with no copy of that set. A
///     <c>Slice</c> stage holds one of these windows, and a <c>Take</c> stage also
///     holds one, because <c>Take</c> is a window that starts at zero. Thus, a
///     stage after one of those stages reads an ordered set and can find a
///     position in it at a cost of <c>O(log n)</c>.
/// </summary>
/// <remarks>
///     The window has a limit. The step of the stage reads the keys that the
///     operations from above name, and the keys at the edges of the two windows.
///     Thus, it does not read the full window. A skip has no limit, and for that
///     cause there is no stage for a skip.
/// </remarks>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class RangeKeys<TKey, TIdentity, TState> : OrderedKeys<TKey, TIdentity, TState>
    where TKey : notnull
    where TIdentity : notnull
{
    private readonly int limit;
    private readonly int offset;
    private readonly OrderedKeys<TKey, TIdentity, TState> source;

    internal RangeKeys(OrderedKeys<TKey, TIdentity, TState> source, int offset, int limit)
    {
        this.source = source;

        // A negative value counts as zero. The constant overloads of Take and Slice throw before
        // this point. A cell can move to a negative value in a transaction, and a throw here
        // fails that transaction.
        this.offset = Math.Max(val1: offset, val2: 0);
        this.limit = Math.Max(val1: limit, val2: 0);
    }

    internal override KeyOrder<TKey, TIdentity, TState> Order => this.source.Order;

    public override int Count =>
        Math.Min(val1: Math.Max(val1: this.source.Count - this.offset, val2: 0), val2: this.limit);

    public override TKey this[int index] =>
        index >= 0 && index < this.Count
            ? this.source[index + this.offset]
            : throw new ArgumentOutOfRangeException(nameof(index));

    public override bool Contains(TKey key) => this.IndexOfInternal(key) >= 0;

    internal override int IndexOfInternal(TKey key) => this.Shift(this.source.IndexOfInternal(key));

    /// <summary>
    ///     Whether each of two ranges holds a key. Two ranges of one source share one
    ///     search of that source for the key.
    /// </summary>
    /// <returns>
    ///     <see langword="false" /> when the two ranges read different sources. Then the
    ///     two outputs are <see langword="false" />, and the caller tests each range.
    /// </returns>
    /// <remarks>
    ///     A new page and a scroll each keep the source and change the bounds. The
    ///     search of the source is the cost of each test, thus this halves the cost of
    ///     a reset of a page.
    /// </remarks>
    internal static bool TryContains(
        RangeKeys<TKey, TIdentity, TState> first,
        RangeKeys<TKey, TIdentity, TState> second,
        TKey key,
        out bool inFirst,
        out bool inSecond)
    {
        if (!ReferenceEquals(objA: first.source, objB: second.source))
        {
            inFirst = false;
            inSecond = false;

            return false;
        }

        int index = first.source.IndexOfInternal(key);
        inFirst = first.Shift(index) >= 0;
        inSecond = second.Shift(index) >= 0;

        return true;
    }

    /// <summary>The position in this range for a position in the source, or -1.</summary>
    private int Shift(int index)
    {
        if (index < this.offset)
        {
            return -1;
        }

        int shifted = index - this.offset;

        return shifted < this.Count ? shifted : -1;
    }

    internal override OrderedKeys<TKey, TIdentity, TState> Add(
        TKey key,
        CollectionSnapshot<TKey, TIdentity, TState> snapshot)
    {
        OrderedKeys<TKey, TIdentity, TState> source = this.source.Add(key: key, snapshot: snapshot);

        return ReferenceEquals(objA: source, objB: this.source)
            ? this
            : new RangeKeys<TKey, TIdentity, TState>(source: source, offset: this.offset, limit: this.limit);
    }

    internal override OrderedKeys<TKey, TIdentity, TState> Remove(TKey key) =>
        new RangeKeys<TKey, TIdentity, TState>(source: this.source.Remove(key), offset: this.offset, limit: this.limit);

    public override IEnumerator<TKey> GetEnumerator()
    {
        int count = this.Count;

        for (int index = 0; index < count; index++)
        {
            yield return this.source[index + this.offset];
        }
    }
}
