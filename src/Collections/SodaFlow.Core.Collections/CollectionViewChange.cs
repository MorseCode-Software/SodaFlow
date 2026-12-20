using System;
using System.Collections.Generic;
using System.Linq;
#if NET
using System.Runtime.InteropServices;
#endif
using JetBrains.Annotations;

namespace SodaFlow.Collections;

// This type is also the protocol between two stages. The next stage does not
// sample the results. A stage below runs in the same transaction, and a sample
// of a cell there gives the value from before the transaction. Thus, the event
// must hold the results, or the chain does not agree with itself.
/// <summary>
///     The result of one stage of a view chain in a transaction. It is the public
///     change notification.
/// </summary>
/// <remarks>
///     <para>
///         The event holds its result <see cref="Keys" /> and the store on the two
///         sides of the change, which are <see cref="Before" /> and
///         <see cref="After" />. Read them from the event and do not sample a
///         cell. In a transaction, a sample of a cell gives the value from before
///         the transaction. A consumer can make a delta with no copy of the
///         previous values.
///     </para>
///     <para>
///         The index of an operation is correct for a consumer that applies the
///         operations in sequence to the previous key list.
///     </para>
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
[PublicAPI]
public sealed class CollectionViewChange<TKey, TIdentity, TState>
    where TKey : notnull
    where TIdentity : notnull
{
    /// <summary>
    ///     The fewest operations that the index is for. A scan of fewer costs less
    ///     than one read of a dictionary.
    /// </summary>
    internal const int MinimumOperationsForIndex = 8;

    /// <summary>
    ///     How many lookups a change answers with a scan before it builds the index.
    ///     An index costs one write for each operation, and one observer does not get
    ///     that back. The scans before the index cost at most this many times the
    ///     cost of the index, whatever the number of observers.
    /// </summary>
    internal const int LookupsBeforeIndex = 8;

    private Dictionary<TKey, Naming>? index;
    private int lookups;

    internal CollectionViewChange(
        CollectionSnapshot<TKey, TIdentity, TState> before,
        CollectionSnapshot<TKey, TIdentity, TState> after,
        OrderedKeys<TKey, TIdentity, TState> keys,
        IReadOnlyList<ViewOperation<TKey>> operations,
        bool isReset,
        bool movesKeys,
        bool changesMembership,
        bool reordersOnly,
        IEqualityComparer<TKey> keyEqualityComparer)
    {
        this.Before = before;
        this.After = after;
        this.Keys = keys;
        this.Operations = operations;
        this.IsReset = isReset;
        this.MovesKeys = movesKeys;
        this.ChangesMembership = changesMembership;
        this.ReordersOnly = reordersOnly;
        this.KeyEqualityComparer = keyEqualityComparer;
    }

    /// <summary>The content of this collection as this transaction left it.</summary>
    /// <remarks>
    ///     On the root, this is the store. On a view, it holds the items of this view
    ///     only, thus a key out of the view is not in it. <see cref="Keys" /> gives
    ///     the same keys in the sequence of the view. It comes with
    ///     <see cref="Before" />, the same content from before the transaction. Thus,
    ///     a delta across a value of an item needs no other data.
    /// </remarks>
    public CollectionSnapshot<TKey, TIdentity, TState> After { get; }

    // On the root, a listener on a sequence of these changes keeps no more memory
    // than a listener on their After alone.
    /// <summary>The content of this collection as this transaction found it.</summary>
    /// <remarks>
    ///     On a view, it holds the items of this view from before the transaction. On
    ///     the root, this is the same instance as the <see cref="After" /> of the
    ///     previous change. On the root, a transaction that changes only a criteria
    ///     does not change the store, and this field and <see cref="After" /> are
    ///     then the same object.
    /// </remarks>
    public CollectionSnapshot<TKey, TIdentity, TState> Before { get; }

    /// <summary>This stage's keys after the change.</summary>
    public OrderedKeys<TKey, TIdentity, TState> Keys { get; }

    /// <summary>The operations to apply, in order, to the previous key list.</summary>
    public IReadOnlyList<ViewOperation<TKey>> Operations { get; }

    /// <summary>
    ///     The stage built its keys again and did not change them incrementally.
    ///     <see cref="Operations" /> is empty. Read all of <see cref="Keys" />.
    /// </summary>
    /// <remarks>
    ///     A stage resets at a change of its order, and it always resets then and
    ///     never reports moves. It also resets at a change of the limits of its
    ///     window, at a change that is too large for a list of operations, and at a
    ///     reset in the stage above it. A change of the predicate alone comes as the
    ///     adds and the removals from it, and it is a reset only when it is that
    ///     large.
    /// </remarks>
    public bool IsReset { get; }

    /// <summary>
    ///     Whether this change alters what the view holds, or the order it holds
    ///     it in.
    /// </summary>
    internal bool MovesKeys { get; }

    /// <summary>
    ///     Whether this change alters what the view holds, rather than only
    ///     where.
    /// </summary>
    /// <remarks>
    ///     A change of order is not a change of the members, thus a cell on the shape
    ///     sends no value at one.
    /// </remarks>
    internal bool ChangesMembership { get; }

    /// <summary>
    ///     True when this is a reset that changed only the order. The stage holds the
    ///     keys that it held, and no value of those keys changed.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A sort reports this at a new order, when no other change came to it in
    ///         the transaction. A stage below, with no change of its own criteria,
    ///         then keeps its content and does not build again from the stage above. A
    ///         filter moves its members to the new order and does not test its
    ///         predicate again, because no value that changes the answer changed. A
    ///         sort keeps its list, because its members and its own order did not
    ///         change. The two stages report the same change, thus the next stage
    ///         below can do the same.
    ///     </para>
    ///     <para>
    ///         A window cannot do that. A change of the order above it changes the
    ///         keys in the window, thus a slice builds again and reports a usual
    ///         reset, and the stages below it also build again.
    ///     </para>
    /// </remarks>
    internal bool ReordersOnly { get; }

    internal IEqualityComparer<TKey> KeyEqualityComparer { get; }

    /// <summary>True when the change built its index. The tests read this.</summary>
    internal bool IsIndexed => this.index is not null;

    /// <summary>
    ///     The result of this change for one key, or nothing when the change has no
    ///     result for it.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         This is the equivalent, for a view, of the projection for one item on
    ///         the root. A cell for one item on a view can thus use this stream, and
    ///         not a lift against the keys of the view. An observer from this stream
    ///         is a stream node that removes itself when the change does not name its
    ///         key. An observer from a lift is a cell node that the graph reads at
    ///         each change of the view, and measurements show approximately four times
    ///         the cost.
    ///     </para>
    ///     <para>
    ///         A reset has no operations, because each position can be different.
    ///         Thus, this code calculates the answer again from the store, and only
    ///         for a key that one of the two sides holds.
    ///     </para>
    ///     <para>
    ///         A window reports a removal and an insert for each key from the first
    ///         position that differs. Most of those keys stay in the window with
    ///         equal parts. Thus, a key that a removal and then an insert name gets
    ///         the test of a reset, and an equal key gives nothing.
    ///     </para>
    ///     <para>
    ///         A change answers its first lookups with a scan of its operations. A
    ///         small change costs one comparison for each operation, which is less
    ///         than one read of a dictionary. A wide change with many observers costs
    ///         the product of the two, and almost each comparison finds nothing. Thus,
    ///         a change with <see cref="MinimumOperationsForIndex" /> operations or
    ///         more builds a dictionary from each key to its
    ///         <see cref="Naming" />, at its first lookup after
    ///         <see cref="LookupsBeforeIndex" /> scans. Each lookup after that is one
    ///         read of the dictionary. The three projections share the count and the
    ///         dictionary.
    ///     </para>
    /// </remarks>
    internal MaybeInternal<TProjected> ProjectChangeFor<TProjected>(
        TKey key,
        Func<TState, TProjected> onPresent,
        Func<TProjected> onAbsent) =>
        this.Changes(key: key, identity: false, state: true)
            ? this.Project(key: key, onPresent: onPresent, onAbsent: onAbsent)
            : MaybeInternal<TProjected>.None;

    /// <summary>
    ///     The result of this change for the identity of one key, as this view reads
    ///     it, or nothing.
    /// </summary>
    /// <remarks>
    ///     An update is a new state and a move is a new position. The two are not a
    ///     new identity, thus an observer of the identity sends no value for them. The
    ///     identity changes when the key enters this view or leaves it. On a view, and
    ///     not on the collection, that also occurs when a criteria gives a different
    ///     answer for an item that no edit changed.
    /// </remarks>
    internal MaybeInternal<TProjected> ProjectIdentityChangeFor<TProjected>(
        TKey key,
        Func<TIdentity, TProjected> onPresent,
        Func<TProjected> onAbsent) =>
        this.Changes(key: key, identity: true, state: false)
            ? this.ProjectIdentity(key: key, onPresent: onPresent, onAbsent: onAbsent)
            : MaybeInternal<TProjected>.None;

    /// <summary>
    ///     The result of this change for the two parts of one key together, as this
    ///     view reads them, or nothing.
    /// </summary>
    /// <remarks>
    ///     This takes each operation that names the key, as the state projection does,
    ///     because an item holds the state. An update and a move thus send a value
    ///     from one of these, and an observer of the identity alone sleeps through the
    ///     two.
    /// </remarks>
    internal MaybeInternal<TProjected> ProjectItemChangeFor<TProjected>(
        TKey key,
        Func<Item<TIdentity, TState>, TProjected> onPresent,
        Func<TProjected> onAbsent) =>
        this.Changes(key: key, identity: true, state: true)
            ? this.ProjectItem(key: key, onPresent: onPresent, onAbsent: onAbsent)
            : MaybeInternal<TProjected>.None;

    /// <summary>
    ///     True when this change gives a value to a projection of the key. The
    ///     projection reads the identity, the state, or the two.
    /// </summary>
    /// <remarks>
    ///     The lookups run in the transaction that sends the change, on the thread
    ///     that runs it. Thus, no lock is necessary for the count or the index.
    /// </remarks>
    private bool Changes(TKey key, bool identity, bool state)
    {
        if (this.IsReset)
        {
            return this.SidesDiffer(key: key, identity: identity, state: state);
        }

        Mention mention;

        if (this.index is null)
        {
            this.lookups++;

            if (this.Operations.Count < MinimumOperationsForIndex || this.lookups <= LookupsBeforeIndex)
            {
                // Only the identity projection does not read the state.
                mention = state ? this.Scan(key) : this.ScanMembership(key);
            }
            else
            {
                this.index = this.BuildIndex();
                mention = Find(index: this.index, key: key, state: state);
            }
        }
        else
        {
            mention = Find(index: this.index, key: key, state: state);
        }

        return mention == Mention.Value
            || (mention == Mention.Test && this.SidesDiffer(key: key, identity: identity, state: state));
    }

    /// <summary>What the operations say about a key, for a projection that reads the state.</summary>
    /// <remarks>
    ///     The first operation that names the key decides. A removal needs one more
    ///     scan, because an insert after it keeps the key in the view.
    /// </remarks>
    private Mention Scan(TKey key)
    {
        // This code uses an index and not an enumeration. Operations has an interface type, thus
        // a foreach boxes an enumerator one time for each observer and for each change. This method
        // keeps that cost low. A LINQ query also boxes one.
        // ReSharper disable once ForCanBeConvertedToForeach
        for (int index = 0; index < this.Operations.Count; index++)
        {
            ViewOperation<TKey> operation = this.Operations[index];

            if (this.KeyEqualityComparer.Equals(x: operation.Key, y: key))
            {
                return operation is ViewRemove<TKey> ? this.ScanForInsert(start: index + 1, key: key) : Mention.Value;
            }
        }

        return Mention.None;
    }

    /// <summary>
    ///     What the inserts and the removals say about a key, for the projection of
    ///     the identity.
    /// </summary>
    private Mention ScanMembership(TKey key)
    {
        // ReSharper disable once ForCanBeConvertedToForeach
        for (int index = 0; index < this.Operations.Count; index++)
        {
            ViewOperation<TKey> operation = this.Operations[index];

            if (operation is ViewUpdate<TKey> or ViewMove<TKey>
                || !this.KeyEqualityComparer.Equals(x: operation.Key, y: key))
            {
                continue;
            }

            return operation is ViewRemove<TKey> ? this.ScanForInsert(start: index + 1, key: key) : Mention.Value;
        }

        return Mention.None;
    }

    /// <summary>
    ///     The answer for a key when the first insert or removal that names it is a
    ///     removal.
    /// </summary>
    private Mention ScanForInsert(int start, TKey key)
    {
        // ReSharper disable once ForCanBeConvertedToForeach
        // ReSharper disable once LoopCanBeConvertedToQuery
        for (int index = start; index < this.Operations.Count; index++)
        {
            ViewOperation<TKey> operation = this.Operations[index];

            if (operation is ViewInsert<TKey> && this.KeyEqualityComparer.Equals(x: operation.Key, y: key))
            {
                return Mention.Test;
            }
        }

        return Mention.Value;
    }

    /// <summary>
    ///     The answer of the index for a key. It agrees with <see cref="Scan" /> and
    ///     with <see cref="ScanMembership" /> for each sequence of operations.
    /// </summary>
    private static Mention Find(Dictionary<TKey, Naming> index, TKey key, bool state)
    {
        if (!index.TryGetValue(key: key, value: out Naming naming))
        {
            return Mention.None;
        }

        if (state)
        {
            return (naming & Naming.UpdateFirst) != 0 || (naming & Naming.Reinsertion) == 0
                ? Mention.Value
                : Mention.Test;
        }

        return (naming & Naming.Membership) == 0 ? Mention.None
            : (naming & Naming.Reinsertion) == 0 ? Mention.Value
            : Mention.Test;
    }

    /// <summary>Each key that an operation names, with what the operations say about it.</summary>
    private Dictionary<TKey, Naming> BuildIndex()
    {
        Dictionary<TKey, Naming> index = new(capacity: this.Operations.Count, comparer: this.KeyEqualityComparer);

        // ReSharper disable once ForCanBeConvertedToForeach
        for (int position = 0; position < this.Operations.Count; position++)
        {
            ViewOperation<TKey> operation = this.Operations[position];

#if NET
            // This is one lookup for each operation. The other targets do not have this method, thus they
            // use two lookups.
            ref Naming naming =
                ref CollectionsMarshal.GetValueRefOrAddDefault(dictionary: index, key: operation.Key, exists: out _);

            naming = Next(naming: naming, operation: operation);
#else
            index.TryGetValue(key: operation.Key, value: out Naming naming);
            index[operation.Key] = Next(naming: naming, operation: operation);
#endif
        }

        return index;
    }

    /// <summary>What the operations say about a key, after one more operation that names it.</summary>
    private static Naming Next(Naming naming, ViewOperation<TKey> operation) =>
        operation switch
        {
            ViewRemove<TKey> when (naming & Naming.Membership) == 0 =>
                naming | Naming.Membership | Naming.RemovalFirst,
            ViewInsert<TKey> when (naming & Naming.Membership) == 0 => naming | Naming.Membership,
            ViewInsert<TKey> when (naming & Naming.RemovalFirst) != 0 => naming | Naming.Reinsertion,
            ViewUpdate<TKey> or ViewMove<TKey> when naming == Naming.None => Naming.UpdateFirst,
            _ => naming
        };

    /// <summary>
    ///     True when only one side of this change holds the key. Also true when a
    ///     part that the caller reads is not equal on the two sides.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A reset names no key, thus each key on its two sides comes here. A
    ///         change with operations sends here a key that a removal and then an
    ///         insert name. A new order, a new page, or a window that moves leaves
    ///         most keys with equal parts, and those keys have no change. The default
    ///         equality comparer of each part decides. Thus, a record or a value type
    ///         compares by value, and a class with no override of Equals compares by
    ///         reference.
    ///     </para>
    ///     <para>
    ///         The test of each scope is first, and it is the largest cost for a page.
    ///         Thus, a key that leaves a page or enters it costs one search of the
    ///         order and no lookup. A key on the two sides costs no lookup when the
    ///         two sides share their maps. That is the usual reset, because a new page
    ///         or a new order changes no item.
    ///     </para>
    /// </remarks>
    private bool SidesDiffer(TKey key, bool identity, bool state)
    {
        CollectionSnapshot<TKey, TIdentity, TState>.Admit(
            first: this.Before,
            second: this.After,
            key: key,
            inFirst: out bool admittedBefore,
            inSecond: out bool admittedAfter);

        // A snapshot of the root has no scope, thus its two sides admit each key. A stage gives a scope
        // to its two sides. Each scope admits only keys that the snapshot of its side holds. Thus, when
        // one side does not admit the key, the other side gives the answer with no lookup.
        if (!admittedBefore)
        {
            // The key enters, or it is on neither side.
            return admittedAfter;
        }

        if (!admittedAfter)
        {
            // The key leaves.
            return true;
        }

        // The two scopes admit the key. When the two sides share a map, that map gives equal
        // answers on the two sides.
        if (ReferenceEquals(objA: this.Before.IdentitiesImpl, objB: this.After.IdentitiesImpl)
            && (!state || ReferenceEquals(objA: this.Before.StatesImpl, objB: this.After.StatesImpl)))
        {
            return false;
        }

        if (!this.Before.IdentitiesImpl.TryGet(key: key, value: out TIdentity? identityBefore))
        {
            return this.After.IdentitiesImpl.ContainsKey(key);
        }

        if (!this.After.IdentitiesImpl.TryGet(key: key, value: out TIdentity? identityAfter))
        {
            return true;
        }

        if (identity && !EqualityComparer<TIdentity>.Default.Equals(x: identityBefore, y: identityAfter))
        {
            return true;
        }

        return state
            && (!this.Before.StatesImpl.TryGetState(key: key, state: out TState? stateBefore)
                || !this.After.StatesImpl.TryGetState(key: key, state: out TState? stateAfter)
                || !EqualityComparer<TState>.Default.Equals(x: stateBefore, y: stateAfter));
    }

    /// <summary>The key's two parts as this change left them, or their absence.</summary>
    private MaybeInternal<TProjected> ProjectItem<TProjected>(
        TKey key,
        Func<Item<TIdentity, TState>, TProjected> onPresent,
        Func<TProjected> onAbsent) =>
        MaybeInternal.Some(
            this.After.TryGetItem(key: key, item: out Item<TIdentity, TState>? item)
                ? onPresent(item)
                : onAbsent());

    /// <summary>The key's identity as this change left it, or its absence.</summary>
    private MaybeInternal<TProjected> ProjectIdentity<TProjected>(
        TKey key,
        Func<TIdentity, TProjected> onPresent,
        Func<TProjected> onAbsent) =>
        MaybeInternal.Some(
            this.After.TryGetIdentity(key: key, identity: out TIdentity? identity)
                ? onPresent(identity)
                : onAbsent());

    /// <summary>This change as keyed deltas, which is what an item change is.</summary>
    /// <remarks>
    ///     This changes the shape of the data and does not calculate it again. A view
    ///     change names the keys that entered, the keys that left, and the keys that
    ///     changed, and it holds the store on the two sides for their values. A reset
    ///     names no key, thus this code reads the current content and the previous
    ///     content of the view. That cost is the size of the view and not the size of
    ///     the collection, and it occurs only at a change of criteria.
    /// </remarks>
    internal ItemChange<TKey, TIdentity, TState> ToItemChange(IEqualityComparer<TKey> keyEqualityComparer)
    {
        HashSet<TKey> added = new(keyEqualityComparer);
        HashSet<TKey> removed = new(keyEqualityComparer);
        Dictionary<TKey, TState> newStates = new(keyEqualityComparer);

        if (this.IsReset)
        {
            foreach (TKey key in this.Keys)
            {
                if (!this.Before.ContainsKey(key))
                {
                    added.Add(key);
                }

                if (this.After.States.TryGetState(key: key, state: out TState? state))
                {
                    newStates[key] = state;
                }
            }

            foreach (TKey key in this.Before.Identities.Keys.Where(key => !this.After.ContainsKey(key)))
            {
                removed.Add(key);
            }

            return new ItemChange<TKey, TIdentity, TState>(
                before: this.Before,
                after: this.After,
                newStates: newStates,
                added: added,
                removed: removed,
                isReset: true);
        }

        // ReSharper disable once ForCanBeConvertedToForeach
        for (int index = 0; index < this.Operations.Count; index++)
        {
            ViewOperation<TKey> operation = this.Operations[index];

            switch (operation)
            {
                case ViewInsert<TKey>:
                    added.Add(operation.Key);

                    break;

                case ViewRemove<TKey>:
                    removed.Add(operation.Key);

                    continue;

                case ViewUpdate<TKey>:
                case ViewMove<TKey>:
                    break;

                default:
                    continue;
            }

            if (this.After.States.TryGetState(key: operation.Key, state: out TState? state))
            {
                newStates[operation.Key] = state;
            }
        }

        return new ItemChange<TKey, TIdentity, TState>(
            before: this.Before,
            after: this.After,
            newStates: newStates,
            added: added,
            removed: removed,
            isReset: false);
    }

    /// <summary>The key's value as this change left it, or its absence.</summary>
    private MaybeInternal<TProjected> Project<TProjected>(
        TKey key,
        Func<TState, TProjected> onPresent,
        Func<TProjected> onAbsent) =>
        MaybeInternal.Some(
            this.After.TryGetHalves(key: key, identity: out _, state: out TState? state)
                ? onPresent(state)
                : onAbsent());

    /// <summary>What the operations of a change say about one key, for one projection.</summary>
    private enum Mention : byte
    {
        /// <summary>No operation that the projection reads names the key.</summary>
        None,

        /// <summary>The projection gives a value.</summary>
        Value,

        /// <summary>
        ///     A removal and then an insert name the key. The projection gives a value
        ///     only when <see cref="SidesDiffer" /> is true.
        /// </summary>
        Test
    }

    /// <summary>What the operations of a change say about one key, for each projection.</summary>
    [Flags]
    private enum Naming : byte
    {
        /// <summary>No operation names the key.</summary>
        None = 0,

        /// <summary>The first operation that names the key is an update or a move.</summary>
        UpdateFirst = 1,

        /// <summary>An insert or a removal names the key.</summary>
        Membership = 2,

        /// <summary>The first insert or removal that names the key is a removal.</summary>
        RemovalFirst = 4,

        /// <summary>An insert names the key after that first removal.</summary>
        Reinsertion = 8
    }
}

/// <summary>One change to a view's key list.</summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
[PublicAPI]
public abstract class ViewOperation<TKey>
    where TKey : notnull
{
    private protected ViewOperation(TKey key) => this.Key = key;

    /// <summary>The key this operation concerns.</summary>
    public TKey Key { get; }
}

/// <summary>The key entered the view at <see cref="Index" />.</summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public sealed class ViewInsert<TKey> : ViewOperation<TKey>
    where TKey : notnull
{
    internal ViewInsert(TKey key, int index)
        : base(key) =>
        this.Index = index;

    /// <summary>The position the key was inserted at.</summary>
    public int Index { get; }
}

/// <summary>The key left the view from <see cref="Index" />.</summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public sealed class ViewRemove<TKey> : ViewOperation<TKey>
    where TKey : notnull
{
    internal ViewRemove(TKey key, int index)
        : base(key) =>
        this.Index = index;

    /// <summary>The position the key was removed from.</summary>
    public int Index { get; }
}

// A change of order is not a set of moves, because the stages read a move as a
// change of value. A filter keeps the order of its upstream collection and
// sorts a key that moved in the order that it holds. Thus, a move from a new
// order leaves the filter in the previous order. Each stage below also sorts
// the key again, and a cell for one item sends a value. For a change of order
// alone, that is work with no result. A stage below must sort on a move.
/// <summary>
///     The key stayed and its position changed. It is equivalent to a removal at
///     <see cref="FromIndex" /> and then an add at <see cref="ToIndex" />. This
///     code reports one operation, thus a bound list can move the row and keep its
///     selection.
/// </summary>
/// <remarks>
///     <para>
///         A move comes only from a change to the value of the key, in an order
///         that reads that value. The move is the sort, and no
///         <see cref="ViewUpdate{TKey}" /> comes with it. A consumer that makes a
///         delta must read this as an update that also moved the key.
///     </para>
///     <para>
///         A change of order is never a set of moves, at each count of the keys
///         that move. It is always a reset, with
///         <see cref="CollectionViewChange{TKey,TIdentity,TState}.IsReset" /> set.
///     </para>
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public sealed class ViewMove<TKey> : ViewOperation<TKey>
    where TKey : notnull
{
    internal ViewMove(TKey key, int fromIndex, int toIndex)
        : base(key)
    {
        this.FromIndex = fromIndex;
        this.ToIndex = toIndex;
    }

    /// <summary>The position the key moved from.</summary>
    public int FromIndex { get; }

    /// <summary>The position the key moved to.</summary>
    public int ToIndex { get; }
}

// This operation makes a chain possible. A filter below, and a sort below, must
// test an item again when its state changed, also when the stage above saw no
// change of position. This operation gives that message.
/// <summary>
///     The item at <see cref="Index" /> changed, and it did not enter the view, go
///     out of the view, or move.
/// </summary>
/// <remarks>
///     A UI consumer can ignore it, because the <c>StateCell</c> of the row
///     reports the value.
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public sealed class ViewUpdate<TKey> : ViewOperation<TKey>
    where TKey : notnull
{
    internal ViewUpdate(TKey key, int index)
        : base(key) =>
        this.Index = index;

    /// <summary>The position of the item that changed.</summary>
    public int Index { get; }
}
