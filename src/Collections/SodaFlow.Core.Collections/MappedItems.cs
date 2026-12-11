using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using JetBrains.Annotations;

namespace SodaFlow.Collections;

/// <summary>
///     The position of the default limit of a projection. Thus, the two language
///     surfaces name one value.
/// </summary>
[PublicAPI]
public static class MappedItems
{
    /// <summary>
    ///     The default number of keys that left for which a projection keeps objects.
    /// </summary>
    /// <remarks>
    ///     This value is for the usual shape: a screen with tens of rows and pages
    ///     across thousands of items. It covers many pages on each side of the current
    ///     page. It also limits a projection across one hundred thousand items to the
    ///     rows that a screen showed, and not to the content of the collection.
    /// </remarks>
    public const int DefaultRetainedBeyondTheView = 512;
}

/// <summary>
///     The result of a projection across a collection: the projected objects, and
///     the path to release them.
/// </summary>
/// <remarks>
///     <para>
///         This is the shape of <c>MapAsync</c>. A projection continues after each
///         version of its input, thus other code must release it and a GC cannot
///         collect it. An object in a projection can hold resources, and the
///         callback that releases one object at an eviction does not run for the
///         objects that the projection holds at its end.
///     </para>
///     <para>
///         Bind to <see cref="Items" />, and put this object with the other
///         resources of the caller.
///     </para>
///     <para>
///         This is a class, as the status of <c>MapAsync</c> is. A copy of it is
///         the same projection and not a second handle to dispose, and no default
///         value exists whose disposal throws.
///     </para>
/// </remarks>
/// <typeparam name="TResult">What each key is projected to.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public sealed class MappedItems<TResult> : IDisposable
{
    private readonly Action dispose;

    internal MappedItems(Cell<IReadOnlyList<TResult>> items, Action dispose)
    {
        this.Items = items;
        this.dispose = dispose;
    }

    /// <summary>One object per key, in the collection's order.</summary>
    public Cell<IReadOnlyList<TResult>> Items { get; }

    /// <summary>
    ///     Merges one stream from each object of <see cref="Items" /> into one stream.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         This gives what
    ///         <c>Items.Map(items => items.Select(selector).OrElse()).SwitchS()</c>
    ///         gives, at a lower cost. That switch builds a new merge at each new
    ///         list, with one link for each object, and removes each link of the
    ///         previous merge. Here, a new list links only each stream that is new and
    ///         removes only each stream that left. A stream that stays keeps its link.
    ///     </para>
    ///     <para>
    ///         A new list takes effect at the commit of its transaction, as in the
    ///         switch. Thus, an object that left gives its firing of that transaction,
    ///         and an object that came gives none. Where two streams fire in one
    ///         transaction, the stream of the object earlier in the list wins, as in
    ///         <c>OrElse</c>. Two objects that give the same stream give it one time,
    ///         at the position of the first.
    ///     </para>
    ///     <para>
    ///         <paramref name="selector" /> runs for each object of each new list, in
    ///         the transaction of that list, as the select of the switch does. Thus,
    ///         give the stream that the object holds, and do not build a stream in it.
    ///         A throw fails that transaction, and the merge keeps the list from
    ///         before. The selector also runs for each object of the list each time
    ///         the merge links again after it had no listener. A throw there comes out
    ///         of the call to <c>Listen</c>.
    ///     </para>
    ///     <para>
    ///         Each call gives a new merge. The merge follows <see cref="Items" />,
    ///         thus after <see cref="Dispose" /> it has no stream and gives nothing.
    ///     </para>
    /// </remarks>
    /// <param name="selector">Gives the stream of one object.</param>
    /// <typeparam name="TEvent">The type of the values of the streams.</typeparam>
    /// <returns>The first firing of each transaction, from the earliest object that fires.</returns>
    public Stream<TEvent> MergeStreams<TEvent>(Func<TResult, Stream<TEvent>> selector) =>
        MergedItemStreams.Create(
            items: this.Items,
            selector: selector ?? throw new ArgumentNullException(nameof(selector)));

    /// <inheritdoc />
    /// <remarks>
    ///     Releases each object that the projection holds, which is each object that
    ///     it built and did not remove. This code calls the eviction callback for each
    ///     one, also after a callback throws. Thus, a projection that builds objects
    ///     with resources releases all of them in one position, at each time of their
    ///     departure. The callbacks run after the transaction of the call releases
    ///     the lock, as the callbacks of an eviction do. Where no transaction was
    ///     open, that is before this call returns. An exception from a callback then
    ///     comes out of this call, after the last callback. Two or more come out in
    ///     an <see cref="AggregateException" />.
    ///     <para>
    ///         After this call, the projection does not run again, and
    ///         <see cref="Items" /> is empty in the transaction of the call. Thus, a
    ///         list that stays bound shows no object that this call released.
    ///     </para>
    ///     <para>
    ///         A call in a callback, such as a listener or an eviction callback, makes
    ///         <see cref="Items" /> empty in a transaction after the current one. No
    ///         transaction on a different thread runs between the two. Until then,
    ///         <see cref="Items" /> keeps the objects that this call released.
    ///     </para>
    ///     <para>
    ///         When the transaction of the call fails, <see cref="Items" /> becomes
    ///         empty in a transaction after the failure. A transaction on a different
    ///         thread can run first.
    ///     </para>
    ///     <para>
    ///         The call runs in the transaction that is open, or in a new one. Thus,
    ///         it cannot occur during a change of the keys on a different thread. A
    ///         second call does nothing.
    ///     </para>
    /// </remarks>
    public void Dispose() => this.dispose();
}

/// <summary>
///     One projected object for each key. This code keeps them, thus a key in the
///     view keeps its object.
/// </summary>
/// <remarks>
///     <para>
///         A screen with a list needs this, and the collection alone does not give
///         it. The collection has the ordered keys and the cells for one item.
///         Other code must give the object that a row binds to, and that object
///         must be the same object at the next read, or the list builds again
///         below the view.
///     </para>
///     <para>
///         This has a limit, because a projection across a large collection that
///         keeps each object holds one object for each key that it showed. The
///         limit applies to the keys that <i>left</i> the view. This code keeps
///         each key in the view, at each value of the limit.
///         Without that rule, a limit below the size of the view removes rows that
///         the code reads again immediately, and a cache is then worse than no
///         cache.
///     </para>
///     <para>
///         The keys that left go out in the sequence of their departure, and the
///         first key to go out is the key with the longest interval since it left.
///         This code does not use the time of the projection. A key that leaves
///         and returns moves to the front, and that keeps the cost of a move
///         between two pages low.
///     </para>
///     <para>
///         A projection runs in a function of the graph, in a transaction that can
///         fail. A transaction that fails discards the list that the projection
///         gave, and the items keep the list from before. Thus, a projection only
///         builds the objects that it does not have. Each other change of the
///         cache waits for the commit of the transaction: the keys that left, the
///         keys that came back, and the evictions. Before, the projection evicted
///         immediately, and the list from before then showed an object that the
///         callback released.
///     </para>
///     <para>
///         The eviction callback runs after that transaction releases the lock,
///         with no transaction open. Thus, it can send, and each send is a
///         transaction of its own. A callback that throws does not fail the
///         transaction that evicted its object, and does not stop the callbacks
///         after it. A posted action is not sufficient, because it is one
///         transaction. A callback that sends into a sink then throws when two
///         objects go out together.
///     </para>
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TResult">What each key is projected to.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
internal sealed class MappedItemCache<TKey, TResult> : ILastAction
    where TKey : notnull
{
    /// <summary>The keys no longer in the view, most recently departed at the front.</summary>
    private readonly LinkedList<TKey> departed = new();

    /// <summary>
    ///     The position of each key that left. Thus, a departure and a return each
    ///     cost <c>O(1)</c>.
    /// </summary>
    private readonly Dictionary<TKey, LinkedListNode<TKey>> departedNodes;

    private readonly IEqualityComparer<TKey> keyEqualityComparer;

    private readonly Action<TResult>? onEvicted;
    private readonly Func<TKey, TResult> project;

    /// <summary>
    ///     Each projected object that an eviction did not remove, in the view and out
    ///     of it.
    /// </summary>
    private readonly Dictionary<TKey, TResult> projected;

    private readonly int retainedBeyondTheView;

    /// <summary>What the view held at the last commit, to tell what has left it since.</summary>
    private HashSet<TKey> inView;

    /// <summary>The keys whose objects the open transaction built.</summary>
    private List<TKey>? pendingBuilt;

    /// <summary>
    ///     The keys of the newest projection of the open transaction, or null when
    ///     that transaction made no projection.
    /// </summary>
    private HashSet<TKey>? pendingView;

    /// <summary>
    ///     <see langword="true" /> after <see cref="Release" />. The projection then
    ///     builds no object.
    /// </summary>
    private bool released;

    internal MappedItemCache(
        IEqualityComparer<TKey> keyEqualityComparer,
        Func<TKey, TResult> project,
        int retainedBeyondTheView,
        Action<TResult>? onEvicted)
    {
        this.keyEqualityComparer = keyEqualityComparer;
        this.project = project;
        this.retainedBeyondTheView = retainedBeyondTheView;
        this.onEvicted = onEvicted;

        this.departedNodes = new Dictionary<TKey, LinkedListNode<TKey>>(keyEqualityComparer);
        this.projected = new Dictionary<TKey, TResult>(keyEqualityComparer);
        this.inView = new HashSet<TKey>(this.keyEqualityComparer);
    }

    /// <summary>
    ///     The projection of one version of the view's keys, or nothing after
    ///     <see cref="Release" />.
    /// </summary>
    /// <remarks>
    ///     A release can occur before a change of the keys in the same transaction.
    ///     The test and the projection are one step. Thus, the cache gets no object
    ///     after the release, because no second release occurs to remove it.
    /// </remarks>
    internal MaybeInternal<IReadOnlyList<TResult>> ProjectUnlessReleased(IReadOnlyList<TKey> keys) =>
        this.released
            ? MaybeInternal<IReadOnlyList<TResult>>.None
            : MaybeInternal<IReadOnlyList<TResult>>.Some(this.Project(keys));

    /// <summary>
    ///     Removes each object that this code holds, and gives the objects, for which
    ///     the caller must call <see cref="Evict" />. After this, the projection
    ///     builds no object.
    /// </summary>
    /// <returns>
    ///     The objects, or null when an earlier call released them. Then this call
    ///     does nothing.
    /// </returns>
    /// <remarks>
    ///     The cache is empty before a callback runs. Before, a callback that threw
    ///     left each object in the cache. The projection then ran again, and a second
    ///     release called the callback again for the first objects.
    /// </remarks>
    internal List<TResult>? Release()
    {
        if (this.released)
        {
            return null;
        }

        List<TResult> held = [.. this.projected.Values];

        this.projected.Clear();
        this.departed.Clear();
        this.departedNodes.Clear();
        this.inView = new HashSet<TKey>(this.keyEqualityComparer);
        this.pendingBuilt = null;
        this.pendingView = null;
        this.released = true;

        return held;
    }

    /// <summary>
    ///     Calls the eviction callback for each object, also after a callback
    ///     throws. One exception comes out as it is, and two or more come out in an
    ///     <see cref="AggregateException" />, after the last callback.
    /// </summary>
    internal void Evict(List<TResult> evicted)
    {
        if (this.onEvicted is null)
        {
            return;
        }

        List<Exception>? failures = null;

        // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
        for (int index = 0; index < evicted.Count; index++)
        {
            try
            {
                this.onEvicted(evicted[index]);
            }
            catch (Exception e)
            {
                (failures ??= []).Add(e);
            }
        }

        if (failures is null)
        {
            return;
        }

        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }

        throw new AggregateException(failures);
    }

    // The transaction of the projection committed, thus its list is the list of the items. The cache
    // now follows that list.
    void ILastAction.Commit(TransactionInternal trans)
    {
        HashSet<TKey>? view = this.pendingView;
        List<TKey>? built = this.pendingBuilt;

        this.pendingView = null;
        this.pendingBuilt = null;

        // A release in the same transaction emptied the cache and cleared the two fields.
        if (view is null)
        {
            return;
        }

        foreach (TKey key in view)
        {
            // The key is in the view, thus an eviction cannot remove it.
            this.Undepart(key);
        }

        // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator
        foreach (TKey key in this.inView)
        {
            if (!view.Contains(key))
            {
                this.Depart(key);
            }
        }

        // A transaction with two projections built an object for a key that only the first one had.
        this.DepartEachNotIn(keys: built, view: view);
        this.inView = view;

        if (this.Trim() is { } evicted)
        {
            // The objects are out of the cache, thus the callbacks run also when a subsequent step
            // of this transaction fails.
            TransactionInternal.AfterReleaseImpl(() => this.Evict(evicted));
        }
    }

    // The transaction of the projection failed, thus the items keep the list from before, and the
    // cache keeps each object of that list. The objects that the transaction built are in no list.
    // They go to the keys that left. Thus, a projection after this can use them again, and the limit
    // on those keys evicts each one that it does not keep.
    void ILastAction.Discard(TransactionInternal trans)
    {
        List<TKey>? built = this.pendingBuilt;

        this.pendingView = null;
        this.pendingBuilt = null;
        this.DepartEachNotIn(keys: built, view: this.inView);

        if (this.Trim() is { } evicted)
        {
            TransactionInternal.AfterReleaseImpl(() => this.Evict(evicted));
        }
    }

    /// <summary>
    ///     The projection of one version of the view's keys, in their order. It
    ///     builds the objects that the cache does not have, and changes nothing else
    ///     until the commit.
    /// </summary>
    private List<TResult> Project(IReadOnlyList<TKey> keys)
    {
        List<TResult> results = new(keys.Count);
        HashSet<TKey> current = new(this.keyEqualityComparer);

        // This code uses an index and not an enumeration, because keys has an interface type and a
        // foreach on one boxes an enumerator at each version of the view.
        // ReSharper disable once ForCanBeConvertedToForeach
        for (int index = 0; index < keys.Count; index++)
        {
            TKey key = keys[index];

            current.Add(key);

            if (this.projected.TryGetValue(key: key, value: out TResult? existing))
            {
                results.Add(existing);

                continue;
            }

            TResult created = this.project(key);
            this.projected.Add(key: key, value: created);
            (this.pendingBuilt ??= []).Add(key);
            results.Add(created);
        }

        // One last action for one transaction. A second projection in the transaction gives the
        // view of the commit, and the last action is in the queue at that time.
        if (this.pendingView is null)
        {
            TransactionInternal.CurrentTransaction().Last(this);
        }

        this.pendingView = current;

        return results;
    }

    // ReSharper disable once SuggestBaseTypeForParameter - Each caller gives a HashSet, and its calls cost less than calls through an interface.
    private void DepartEachNotIn(List<TKey>? keys, HashSet<TKey> view)
    {
        if (keys is null)
        {
            return;
        }

        // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
        for (int index = 0; index < keys.Count; index++)
        {
            if (!view.Contains(keys[index]) && this.projected.ContainsKey(keys[index]))
            {
                this.Depart(keys[index]);
            }
        }
    }

    private void Depart(TKey key)
    {
        if (this.departedNodes.ContainsKey(key))
        {
            return;
        }

        this.departedNodes.Add(key: key, value: this.departed.AddFirst(key));
    }

    private void Undepart(TKey key)
    {
        if (!this.departedNodes.TryGetValue(key: key, value: out LinkedListNode<TKey>? node))
        {
            return;
        }

        this.departed.Remove(node);
        this.departedNodes.Remove(key);
    }

    // Removes the objects of the keys that left over the limit, and gives them, or null when it
    // removed none. The caller runs the callbacks.
    private List<TResult>? Trim()
    {
        List<TResult>? evicted = null;

        while (this.departed.Count > this.retainedBeyondTheView)
        {
            LinkedListNode<TKey>? oldest = this.departed.Last;

            if (oldest is null)
            {
                break;
            }

            TKey key = oldest.Value;

            this.departed.RemoveLast();
            this.departedNodes.Remove(key);

            // This code uses two calls and not the Remove overload that returns the value that it
            // removed. netstandard2.0 and net472 do not have that overload.
            // ReSharper disable once CanSimplifyDictionaryRemovingWithSingleCall
            if (this.projected.TryGetValue(key: key, value: out TResult? removed))
            {
                this.projected.Remove(key);
                (evicted ??= []).Add(removed);
            }
        }

        return evicted;
    }
}
