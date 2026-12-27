using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace SodaFlow.Collections;

/// <summary>
///     Sends each change of a collection or a view stage only to the per-key
///     streams of the keys that the change names.
/// </summary>
/// <remarks>
///     <para>
///         Before, each per-key cell was a filter on the full change stream. Thus,
///         each change went to each per-key cell, and each cell tested the change
///         for its key. The cost of a change was in proportion to the number of
///         cells and not to the number of keys that it changed. A cell that nothing
///         reads also got each change until a collection and a sweep released it.
///     </para>
///     <para>
///         The router has one link on the change stream, and a dictionary from each
///         key to its per-key streams. The dictionary holds each per-key action
///         through the weak reference of its link on the anchor, thus it keeps no
///         cell alive. Each per-key action holds the
///         router, thus a cell keeps the router alive, as the filter kept the
///         change stream alive.
///     </para>
///     <para>
///         Each per-key stream links from an anchor stream on the node of the
///         router, and not from the change stream. The anchor never fires. The link
///         gives the per-key stream a rank above the router, and no work.
///     </para>
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TChange">The type of the changes.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The summary says what the router does, which the base action does not.
internal abstract class KeyedRouter<TKey, TChange> : StreamAction<TChange>
    where TKey : notnull
{
    /// <summary>The smallest number of keys at which a registration prunes dead routes.</summary>
    private const int MinPruneThreshold = 64;

    private readonly Stream<TChange> anchorStream;

    /// <summary>
    ///     The routes of each key: the weak reference of its one route, or a
    ///     <see cref="Bucket" /> when the key has two or more. Most keys have one
    ///     cell. Thus, most keys cost no bucket and no list.
    /// </summary>
    private readonly Dictionary<TKey, object> buckets;

    /// <summary>The keys whose buckets a change emptied, for removal after the change.</summary>
    private readonly List<TKey> emptied = [];

    private readonly Stream<TChange> sourceStream;

    /// <summary>
    ///     A new value for each change. A bucket, or the one route of a key, records
    ///     the value of the last change that visited it. Thus, a key that a change
    ///     names two times gets one value.
    /// </summary>
    private long generation;

    private int pruneThreshold = MinPruneThreshold;

    /// <summary>
    ///     The number of changes that this router sent in the transaction of
    ///     <see cref="routedTransactionId" />.
    /// </summary>
    private int routedFirings;

    /// <summary>The transaction of the last change, or zero. No transaction has the id zero.</summary>
    private long routedTransactionId;

    private protected KeyedRouter(
        TransactionInternal transaction,
        Stream<TChange> sourceStream,
        IEqualityComparer<TKey> comparer)
    {
        this.sourceStream = sourceStream;
        this.buckets = new Dictionary<TKey, object>(comparer);
        this.anchorStream = new Stream<TChange>(sourceStream.KeepListenersAlive);

        this.anchorStream.UnsafeAttachListener(
            sourceStream.Listen(
                target: this.anchorStream.Node,
                transaction: transaction,
                action: this,
                suppressEarlierFirings: false));
    }

    /// <summary>The number of keys that have a bucket. Tests read it.</summary>
    internal int KeyCount => this.buckets.Count;

    public override void Fire(TransactionInternal transaction, TChange value)
    {
        if (transaction.Id != this.routedTransactionId)
        {
            this.routedTransactionId = transaction.Id;
            this.routedFirings = 0;
        }

        this.routedFirings++;

        if (this.buckets.Count == 0)
        {
            return;
        }

        // A change that failed in the walk leaves the keys that it found empty. A later cell of such a key
        // can be in its bucket now, thus the removal below must not remove that bucket.
        if (this.emptied.Count > 0)
        {
            this.emptied.Clear();
        }

        // A route or a bucket compares generations only for equality, thus a wrap does no harm
        // before 2^64 changes. The increment checks for an overflow, as for each other count of
        // the library, because no router gets to long.MaxValue.
        this.generation = checked(this.generation + 1);

        if (this.NamedKeyCost(value) <= this.buckets.Count)
        {
            this.RouteNamedKeys(transaction: transaction, change: value);
        }
        else
        {
            // A change that names more keys than have buckets, such as a reset of a large view, visits each
            // bucket. The projection of each stream then tests its own key, as the filter did.
            foreach (KeyValuePair<TKey, object> pair in this.buckets)
            {
                this.RouteEntry(transaction: transaction, change: value, key: pair.Key, entry: pair.Value);
            }
        }

        // The removal is after the routes, because a removal during the enumeration above is not
        // permitted.
        // ReSharper disable once ForCanBeConvertedToForeach - The list is a field, and an index does not box an enumerator.
        for (int index = 0; index < this.emptied.Count; index++)
        {
            this.buckets.Remove(this.emptied[index]);
        }

        this.emptied.Clear();
    }

    /// <summary>
    ///     Makes the stream of one key. The caller holds the stream, through the hold
    ///     of a cell.
    /// </summary>
    /// <remarks>
    ///     A stream that a transaction makes after a change in the same transaction
    ///     gets that change again, as a filter on the change stream did.
    /// </remarks>
    internal Stream<TProjected> StreamFor<TProjected>(
        TransactionInternal transaction,
        TKey key,
        Func<TChange, MaybeInternal<TProjected>> project)
    {
        Stream<TProjected> outStream = new(this.anchorStream.KeepListenersAlive);
        PerKey<TProjected> perKey = new(router: this, outStream: outStream, project: project);

        outStream.UnsafeAttachListener(
            this.anchorStream.Listen(
                target: outStream.Node,
                transaction: transaction,
                action: perKey,
                suppressEarlierFirings: true));

        // The link on the anchor holds the action weakly. The router uses that reference, and does not
        // make a second one, because each weak reference is a handle that each collection examines.
        this.Register(key: key, route: ((Node<TChange>.Target)perKey.GetListenerWithWeakReference()).Action);

        if (this.routedTransactionId == transaction.Id)
        {
            this.sourceStream.ReplayEarlierFirings(transaction: transaction, target: outStream.Node, action: perKey, count: this.routedFirings);
        }

        return outStream;
    }

    /// <summary>
    ///     The cost of a route of the keys that a change names, as a number of visits
    ///     of a key with a cell. The value is <see cref="int.MaxValue" /> when the
    ///     change names no list of keys.
    /// </summary>
    private protected abstract int NamedKeyCost(TChange change);

    /// <summary>Calls <see cref="RouteKey" /> for each key that the change names. A key can occur two or more times.</summary>
    private protected abstract void RouteNamedKeys(TransactionInternal transaction, TChange change);

    private protected void RouteKey(TransactionInternal transaction, TChange change, TKey key)
    {
        if (this.buckets.TryGetValue(key: key, value: out object? entry))
        {
            this.RouteEntry(transaction: transaction, change: change, key: key, entry: entry);
        }
    }

    private void Register(TKey key, WeakReference<object> route)
    {
        this.Prune();

        if (!this.buckets.TryGetValue(key: key, value: out object? entry))
        {
            this.buckets.Add(key: key, value: route);

            return;
        }

        if (entry is Bucket bucket)
        {
            bucket.Routes.Add(route);

            return;
        }

        // The second route of a key makes its bucket. A dead first route goes, and the key keeps one.
        WeakReference<object> first = (WeakReference<object>)entry;
        this.buckets[key] = first.TryGetTarget(out _) ? new Bucket(first: first, second: route) : route;
    }

    private void RouteEntry(TransactionInternal transaction, TChange change, TKey key, object entry)
    {
        if (entry is Bucket bucket)
        {
            this.RouteBucket(transaction: transaction, change: change, key: key, bucket: bucket);

            return;
        }

        if (!((WeakReference<object>)entry).TryGetTarget(out object? target))
        {
            this.emptied.Add(key);

            return;
        }

        Route route = (Route)target;

        if (route.Generation == this.generation)
        {
            return;
        }

        route.Generation = this.generation;
        route.RouteChange(transaction: transaction, change: change);
    }

    private void RouteBucket(TransactionInternal transaction, TChange change, TKey key, Bucket bucket)
    {
        if (bucket.Generation == this.generation)
        {
            return;
        }

        bucket.Generation = this.generation;
        List<WeakReference<object>> routes = bucket.Routes;

        // The loop goes from the end, thus a removal does not move a route that the loop did not visit.
        for (int index = routes.Count - 1; index >= 0; index--)
        {
            if (routes[index].TryGetTarget(out object? route))
            {
                ((Route)route).RouteChange(transaction: transaction, change: change);
            }
            else
            {
                routes.RemoveAt(index);
            }
        }

        if (routes.Count == 0)
        {
            this.emptied.Add(key);
        }
    }

    /// <summary>
    ///     Removes the dead routes of each key when the number of keys reaches the
    ///     threshold. Then, it sets the threshold to two times the number of keys
    ///     that stay. <see cref="ProjectedCellCache{TKey, TProjected}" /> prunes with
    ///     the same procedure.
    /// </summary>
    /// <remarks>
    ///     A change removes the dead routes of each key that it visits. This removes
    ///     those of keys that no change names.
    /// </remarks>
    private void Prune()
    {
        if (this.buckets.Count < this.pruneThreshold)
        {
            return;
        }

        List<TKey> dead = [];

        foreach (KeyValuePair<TKey, object> pair in this.buckets)
        {
            if (pair.Value is Bucket bucket)
            {
                bucket.Routes.RemoveAll(static reference => !reference.TryGetTarget(out _));

                if (bucket.Routes.Count == 0)
                {
                    dead.Add(pair.Key);
                }
            }
            else if (!((WeakReference<object>)pair.Value).TryGetTarget(out _))
            {
                dead.Add(pair.Key);
            }
        }

        foreach (TKey key in dead)
        {
            this.buckets.Remove(key);
        }

        this.pruneThreshold = Math.Max(val1: MinPruneThreshold, val2: 2 * this.buckets.Count);
    }

    /// <summary>The routes of a key that has two or more.</summary>
    private sealed class Bucket(WeakReference<object> first, WeakReference<object> second)
    {
        internal readonly List<WeakReference<object>> Routes = [first, second];

        /// <summary>The generation of the last change that visited this bucket.</summary>
        internal long Generation = -1;
    }

    /// <summary>The per-key action, as the router sees it.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what a route is, which the base action does not.
    private abstract class Route : StreamAction<TChange>
    {
        /// <summary>
        ///     The generation of the last change that visited this route, when it is
        ///     the one route of its key.
        /// </summary>
        internal long Generation = -1;

        internal abstract void RouteChange(TransactionInternal transaction, TChange change);
    }

    /// <summary>The action of one per-key stream.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this action does, which the base action does not.
    private sealed class PerKey<TProjected>(
        in KeyedRouter<TKey, TChange> router,
        in Stream<TProjected> outStream,
        in Func<TChange, MaybeInternal<TProjected>> project) : Route
    {
        private readonly Stream<TProjected> outStream = outStream;
        private readonly Func<TChange, MaybeInternal<TProjected>> project = project;

        /// <summary>
        ///     This holds the router, thus a cell keeps the router and its link alive.
        ///     The dictionary of the router holds this action weakly.
        /// </summary>
        // ReSharper disable once UnusedMember.Local - The field is a strong reference and nothing reads it.
        private readonly KeyedRouter<TKey, TChange> router = router;

        internal override void RouteChange(TransactionInternal transaction, TChange change)
        {
            if (this.project(change).TryGetValue(out TProjected value))
            {
                this.outStream.Send(transaction: transaction, a: value);
            }
        }

        // The anchor never fires. A replay of the changes of the current transaction comes here.
        public override void Fire(TransactionInternal transaction, TChange value) =>
            this.RouteChange(transaction: transaction, change: value);
    }
}

/// <summary>The router of the per-key streams of a root collection.</summary>
// ReSharper disable once InheritdocConsiderUsage - The summary says what the router does, which the base action does not.
internal sealed class ItemChangeRouter<TKey, TIdentity, TState>(
    in TransactionInternal transaction,
    in Stream<ItemChange<TKey, TIdentity, TState>> sourceStream,
    in IEqualityComparer<TKey> comparer)
    : KeyedRouter<TKey, ItemChange<TKey, TIdentity, TState>>(
        transaction: transaction,
        sourceStream: sourceStream,
        comparer: comparer)
    where TKey : notnull
    where TIdentity : notnull
{
    // The projections of ItemChange give a value only for a key in NewStates, Removed, or Added. This
    // router is only for the root, and the root puts each key that it adds in NewStates with its state
    // (RootCollection.Resolve). Thus, the keys of Added are in NewStates, and a count or a visit of
    // Added counts or visits each add two times.
    private protected override int NamedKeyCost(ItemChange<TKey, TIdentity, TState> change) =>
        change.NewStates.Count + change.Removed.Count;

    private protected override void RouteNamedKeys(TransactionInternal transaction, ItemChange<TKey, TIdentity, TState> change)
    {
        CheckAddsHaveStates(change);

        // A foreach on an interface boxes its enumerator. The root gives a Dictionary and a HashSet, thus
        // these loops box nothing. A walk of the buckets also boxes nothing, and this route must not cost
        // more bytes than that walk.
        if (change.NewStates is Dictionary<TKey, TState> newStates)
        {
            foreach (KeyValuePair<TKey, TState> pair in newStates)
            {
                this.RouteKey(transaction: transaction, change: change, key: pair.Key);
            }
        }
        else
        {
            foreach (KeyValuePair<TKey, TState> pair in change.NewStates)
            {
                this.RouteKey(transaction: transaction, change: change, key: pair.Key);
            }
        }

        foreach (TKey key in change.RemovedSet)
        {
            this.RouteKey(transaction: transaction, change: change, key: key);
        }
    }

    /// <summary>
    ///     Makes sure that each key of <see cref="ItemChange{TKey,TIdentity,TState}.Added" />
    ///     is in <see cref="ItemChange{TKey,TIdentity,TState}.NewStates" />. A change
    ///     that breaks this rule fails the tests, because the routes above omit Added.
    /// </summary>
    [Conditional("DEBUG")]
    private static void CheckAddsHaveStates(ItemChange<TKey, TIdentity, TState> change)
    {
        // ReSharper disable once LoopCanBePartlyConvertedToQuery - The loop names the key that has no state.
        foreach (TKey key in change.Added)
        {
            if (!change.NewStates.ContainsKey(key))
            {
                throw new InvalidOperationException($"The root added the key {key} and gave it no state.");
            }
        }
    }
}

/// <summary>The router of the per-key streams of a view stage.</summary>
// ReSharper disable once InheritdocConsiderUsage - The summary says what the router does, which the base action does not.
internal sealed class ViewChangeRouter<TKey, TIdentity, TState>(
    in TransactionInternal transaction,
    in Stream<CollectionViewChange<TKey, TIdentity, TState>> sourceStream,
    in IEqualityComparer<TKey> comparer)
    : KeyedRouter<TKey, CollectionViewChange<TKey, TIdentity, TState>>(
        transaction: transaction,
        sourceStream: sourceStream,
        comparer: comparer)
    where TKey : notnull
    where TIdentity : notnull
{
    // The projections of CollectionViewChange give a value for a key that an operation names. After a
    // reset, they can give a value for a key that one of the two sides holds, and for no other key.
    // Thus, a reset names the keys of its two sides. A key on the two sides gets one visit, through the
    // generation check of the router.
    //
    // A key of a reset costs more than a visit of a key with a cell. Its projection calls SidesDiffer
    // in the two paths, and the walk adds a step through the sorted keys and a lookup of the bucket. Thus,
    // the router walks the two sides only when they hold at most half the keys with a cell. On .NET 10,
    // a page turn with a cell on each key of the two pages was 6% slower with a walk at equal counts.
    // With two times the cells, the walk was 11% faster. See O56 in the benchmarks README.
    //
    // A reset that only changes the order is the exception. Its two sides hold the same keys over the
    // same store, thus no projection gives a value for it, and it names no key. A visit of each key
    // gives the same result at a cost in proportion to the cells.
    private protected override int NamedKeyCost(CollectionViewChange<TKey, TIdentity, TState> change) =>
        !change.IsReset ? change.Operations.Count
        : change.ReordersOnly ? 0
        : change.Before.Visible is { } before
            ? (int)Math.Min(val1: 2L * (before.Count + (long)change.Keys.Count), val2: int.MaxValue)
        : int.MaxValue;

    private protected override void RouteNamedKeys(
        TransactionInternal transaction,
        CollectionViewChange<TKey, TIdentity, TState> change)
    {
        if (change.IsReset)
        {
            // A stage gives a scope to each side of its reset, thus Before always has one here.
            if (change is { ReordersOnly: false, Before.Visible: { } before })
            {
                this.RouteEach(transaction: transaction, change: change, keys: before);
                this.RouteEach(transaction: transaction, change: change, keys: change.Keys);
            }

            return;
        }

        IReadOnlyList<ViewOperation<TKey>> operations = change.Operations;

        // ReSharper disable once ForCanBeConvertedToForeach - An index does not box an enumerator of the interface.
        for (int index = 0; index < operations.Count; index++)
        {
            this.RouteKey(transaction: transaction, change: change, key: operations[index].Key);
        }
    }

    private void RouteEach(
        TransactionInternal transaction,
        CollectionViewChange<TKey, TIdentity, TState> change,
        OrderedKeys<TKey, TIdentity, TState> keys)
    {
        foreach (TKey key in keys)
        {
            this.RouteKey(transaction: transaction, change: change, key: key);
        }
    }
}
