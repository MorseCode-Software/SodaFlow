using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using JetBrains.Annotations;

namespace SodaFlow.Collections;

// This class holds the default here, thus the two language surfaces name one
// value.
/// <summary>The position of the default limit of a projection.</summary>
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

// This is a class, as the status of MapAsync is. A copy of it is the same
// projection and not a second handle to dispose, and no default value exists
// whose disposal throws.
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
///         Bind to <see cref="ItemsCell" /> or to <see cref="ListChangesStream" />,
///         and put this object with the other resources of the caller.
///     </para>
/// </remarks>
/// <typeparam name="TResult">What each key is projected to.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public sealed class MappedItems<TResult> : ReactiveList<TResult>, IDisposable
{
    private readonly Action dispose;

    internal MappedItems(
        Cell<IReadOnlyList<TResult>> itemsCell,
        Stream<ListChange<TResult>> listChangesStream,
        Action dispose)
    {
        this.ItemsCell = itemsCell;
        this.ListChangesStream = listChangesStream;
        this.dispose = dispose;
    }

    /// <summary>One object per key, in the collection's order.</summary>
    /// <remarks>
    ///     The list is built at a read: a sample, or a listener or a cell that reads
    ///     this cell. A state edit that moves no key does not change it.
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage - This says when the list is built, and the base does not.
    public override Cell<IReadOnlyList<TResult>> ItemsCell { get; }

    /// <summary>
    ///     The change of the rows in each transaction that adds, removes, or moves
    ///     one.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A state edit that moves no key gives no change: each row keeps its
    ///         object, and the row reads its own state. A reset of the view gives
    ///         operations when few rows differ, and a reset otherwise.
    ///     </para>
    ///     <para>
    ///         A plain <c>Listen</c> on this stream runs in the transaction, before
    ///         the commit. Thus, a copy of the rows that such a listener keeps can
    ///         get the change of a transaction that then fails.
    ///         <c>ListenOn</c> with a binding scheduler runs the handler after the
    ///         commit, in the sequence of the transactions.
    ///     </para>
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage - This says which transactions give a change.
    public override Stream<ListChange<TResult>> ListChangesStream { get; }

    /// <inheritdoc />
    /// <remarks>
    ///     Releases each object that the projection holds, which is each object that
    ///     it built and did not remove. This code calls the eviction callback for each
    ///     one. Thus, a projection that builds objects with resources releases all of
    ///     them in one position, at each time of their departure. The callbacks run
    ///     after the transaction of the call ends, as the callbacks of an eviction do.
    ///     Where no transaction was open, that is before this call returns.
    ///     <para>
    ///         After this call, the projection does not run again, and
    ///         <see cref="ItemsCell" /> is empty in the transaction of the call.
    ///         <see cref="ListChangesStream" /> gives a reset with no items in that
    ///         transaction. Thus, a list that stays bound shows no object that this
    ///         call released.
    ///     </para>
    ///     <para>
    ///         A call in a callback, such as a listener or an eviction callback, makes
    ///         <see cref="ItemsCell" /> empty in a transaction after the current one. No
    ///         transaction on a different thread runs between the two. Until then,
    ///         <see cref="ItemsCell" /> keeps the objects that this call released.
    ///     </para>
    ///     <para>
    ///         The call runs in the transaction that is open, or in a new one. Thus,
    ///         it cannot occur during a change of the keys on a different thread. A
    ///         second call does nothing.
    ///     </para>
    /// </remarks>
    public void Dispose() => this.dispose();
}

/// <summary>One row of a projection: a key and its object.</summary>
/// <param name="key">The key of the row.</param>
/// <param name="value">The object that the projection built for the key.</param>
internal readonly struct MappedRow<TKey, TResult>(in TKey key, in TResult value)
{
    internal TKey Key { get; } = key;

    internal TResult Value { get; } = value;
}

/// <summary>
///     One object for each key, and the rows of the view in order. This code keeps
///     the objects, thus a key in the view keeps its object.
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
///         The rows follow the operations of the view. An insert, a removal, and a
///         move of the view change one row each, and an update changes none. Thus,
///         a change costs the size of the change and not the size of the view. The
///         list of the items is built only for a reader, from the rows. A reset of
///         the view is a diff of the keys when the two sides are small, and a new
///         list of rows otherwise.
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
///         fail. A transaction that fails discards the change of the rows: this code
///         applies the opposite of each step, from the last to the first. Thus, the
///         items keep the list from before, and a projection only builds the
///         objects that it does not have. Each other change of the cache waits for
///         the commit of the transaction: the keys that left, the keys that came
///         back, and the evictions. Before, the projection evicted immediately, and
///         the list from before then showed an object that the callback released.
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
    /// <summary>
    ///     The largest number of rows on each side of a reset of the view that this
    ///     code diffs. A larger reset gives a reset of the list.
    /// </summary>
    private const int MaxRowsToDiff = 1024;

    /// <summary>
    ///     The largest number of operations that a diff of a reset gives. A diff with
    ///     more gives a reset of the list.
    /// </summary>
    private const int MaxOperationsOfADiff = 64;

    /// <summary>The keys no longer in the view, most recently departed at the front.</summary>
    private readonly LinkedList<TKey> departed = new();

    /// <summary>
    ///     The position of each key that left. Thus, a departure and a return each
    ///     cost <c>O(1)</c>.
    /// </summary>
    private readonly Dictionary<TKey, LinkedListNode<TKey>> departedNodes;

    /// <summary>The diff of a reset of the view. It keeps its buffers for the next one.</summary>
    private readonly KeyListDiff<TKey> diff;

    private readonly IEqualityComparer<TKey> keyEqualityComparer;

    private readonly Action<TResult>? onEvicted;

    /// <summary>The operations of the change that this code builds. It keeps its buffer.</summary>
    private readonly List<ListOperation<TResult>> operations = [];

    /// <summary>The keys whose objects the open transaction built.</summary>
    private readonly List<TKey> pendingBuilt = [];

    /// <summary>The keys of a reset of the view, read one time. It keeps its buffer.</summary>
    private readonly List<TKey> resetKeys = [];

    private readonly Func<TKey, TResult> project;

    /// <summary>
    ///     Each projected object that an eviction did not remove, in the view and out
    ///     of it.
    /// </summary>
    private readonly Dictionary<TKey, TResult> projected;

    private readonly int retainedBeyondTheView;

    /// <summary>The keys of the rows. Thus, a test of a key in the view costs <c>O(1)</c>.</summary>
    private readonly HashSet<TKey> inView;

    /// <summary>The keys of <see cref="rows" />, in the sequence of the rows, for the diff.</summary>
    private readonly RowKeys rowKeys;

    /// <summary>
    ///     Each step that the open transaction made to the rows, in sequence. A
    ///     failure applies the opposite of each one, from the last to the first.
    /// </summary>
    private readonly List<Step> steps = [];


    /// <summary>
    ///     The sample of the keys from before the first transaction. The first need
    ///     of the rows forces it, or the sample phase of that transaction reads it.
    /// </summary>
    private LazySample<UnitInternal>? initialRows;

    /// <summary>
    ///     <see langword="true" /> while the transaction has this object in its queue
    ///     of last actions.
    /// </summary>
    private bool isQueued;

    /// <summary>The change that this code gave last. It is not committed while a step is open.</summary>
    private ListChange<TResult> lastChange;

    /// <summary>
    ///     <see langword="true" /> after <see cref="Release" />. The projection then
    ///     builds no object.
    /// </summary>
    private bool released;

    /// <summary>The rows of the view, in order, with the steps of the open transaction.</summary>
    private List<MappedRow<TKey, TResult>> rows = [];

    /// <summary>
    ///     A list of rows that a commit no longer needs, for the next reset. Thus, a
    ///     reset of the same size does not allocate a list.
    /// </summary>
    private List<MappedRow<TKey, TResult>>? spareRows;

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
        this.inView = new HashSet<TKey>(keyEqualityComparer);
        this.diff = new KeyListDiff<TKey>(keyEqualityComparer);
        this.rowKeys = new RowKeys(this);
        this.CommittedChange = ListChange<TResult>.FromOperations(operations: [], count: 0);
        this.lastChange = this.CommittedChange;
    }

    private enum StepKind
    {
        Insert,
        Remove,
        Move,
        Reset
    }

    /// <summary>
    ///     The change that the last committed transaction gave. Before the first
    ///     change, it is the first value of the cell that holds the changes, and
    ///     <see cref="ItemsAt" /> reads it.
    /// </summary>
    internal ListChange<TResult> CommittedChange { get; private set; }

    /// <summary>
    ///     Sets the sample that builds the first rows. The caller makes it in the
    ///     transaction of the construction, from the keys of the view.
    /// </summary>
    internal void SetInitialRows(LazySample<UnitInternal> sample) => this.initialRows = sample;

    /// <summary>
    ///     Builds the first rows, from the keys of the view before the first
    ///     transaction. The first change, or the sample phase of that transaction,
    ///     calls this.
    /// </summary>
    internal UnitInternal Initialize(IReadOnlyList<TKey> keys)
    {
        // A release in the same transaction wins. The rows then stay empty.
        if (this.released)
        {
            return UnitInternal.Value;
        }

        this.rows.Capacity = keys.Count;

        // This code uses an index and not an enumeration, because keys has an interface type and a
        // foreach on one boxes an enumerator.
        // ReSharper disable once ForCanBeConvertedToForeach
        for (int index = 0; index < keys.Count; index++)
        {
            TKey key = keys[index];

            this.rows.Add(new MappedRow<TKey, TResult>(key: key, value: this.ObjectFor(key)));
            this.inView.Add(key);
        }

        return UnitInternal.Value;
    }

    /// <summary>
    ///     The change of the rows for one change of the view that moves a key, or
    ///     nothing when the rows do not change.
    /// </summary>
    /// <remarks>
    ///     A release can occur before a change of the keys in the same transaction.
    ///     The test and the change are one step. Thus, the cache gets no object
    ///     after the release, because no second release occurs to remove it.
    /// </remarks>
    /// <param name="keys">The keys of the view after the change.</param>
    /// <param name="keyMoves">
    ///     The operations of the change, which the node of the keys recorded in this
    ///     transaction.
    /// </param>
    internal MaybeInternal<ListChange<TResult>> ChangeFor(IReadOnlyList<TKey> keys, KeyMoves<TKey> keyMoves)
    {
        if (this.released)
        {
            return MaybeInternal<ListChange<TResult>>.None;
        }

        TransactionInternal transaction = TransactionInternal.CurrentTransaction();
        this.EnsureInitialized(transaction);

        ListChange<TResult>? listChange =
            keyMoves.IsReset ? this.ChangeForReset(keys) : this.ChangeForOperations(keyMoves.Operations);

        if (listChange is null)
        {
            return MaybeInternal<ListChange<TResult>>.None;
        }

        this.lastChange = listChange;

        return MaybeInternal.Some(listChange);
    }

    /// <summary>
    ///     The change at a release: a reset with no items. The rows are empty after
    ///     it.
    /// </summary>
    internal ListChange<TResult> ChangeForRelease()
    {
        TransactionInternal transaction = TransactionInternal.CurrentTransaction();

        // The rows are empty after this, thus the first rows must not come after it.
        this.EnsureInitialized(transaction);
        this.ResetRows(this.TakeSpareRows(0));

        ListChange<TResult> listChange = ListChange<TResult>.Reset([]);
        this.lastChange = listChange;

        return listChange;
    }

    /// <summary>
    ///     The items for one value of the cell that holds the changes. A read of the
    ///     items calls this, thus the list is built only for a reader.
    /// </summary>
    /// <remarks>
    ///     A read in a transaction that changed the rows can ask for the value from
    ///     before that transaction. This code then builds it from a copy of the rows,
    ///     with the opposite of each step of the transaction.
    /// </remarks>
    internal IReadOnlyList<TResult> ItemsAt(ListChange<TResult> change)
    {
        this.EnsureInitialized(TransactionInternal.CurrentTransaction());

        if (this.steps.Count > 0 && !ReferenceEquals(objA: change, objB: this.lastChange))
        {
            return this.ItemsBeforeTheSteps();
        }

        // The items of a reset are the rows, and the reset holds them already.
        if (change.IsReset && ReferenceEquals(objA: change, objB: this.lastChange))
        {
            return change.ResetItems;
        }

        return ValuesOf(this.rows);
    }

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
    ///     release called the callback again for the first objects. The rows stay.
    ///     The change of the release empties them in the graph, thus a failure of
    ///     its transaction gives them back with the items from before.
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
        this.pendingBuilt.Clear();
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

    // The transaction of the change committed, thus its rows are the rows of the items. The cache
    // now follows those rows.
    void ILastAction.Commit(TransactionInternal transaction)
    {
        this.isQueued = false;
        this.CommittedChange = this.lastChange;

        // A release in the same transaction emptied the cache.
        if (this.released)
        {
            this.ForgetTheSteps();

            return;
        }

        bool hasReset = false;

        // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
        for (int index = 0; index < this.steps.Count; index++)
        {
            Step step = this.steps[index];

            switch (step.Kind)
            {
                case StepKind.Insert:
                    // The key is in the view, thus an eviction cannot remove it.
                    if (this.inView.Contains(step.Row.Key))
                    {
                        this.Undepart(step.Row.Key);
                    }

                    break;
                case StepKind.Remove:
                    this.DepartRowUnlessInView(step.Row.Key);
                    break;
                case StepKind.Reset:
                    hasReset = true;

                    // ReSharper disable once NullableWarningSuppressionIsUsed - A reset step holds the rows from before it.
                    List<MappedRow<TKey, TResult>> before = step.SavedRows!;

                    // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
                    for (int row = 0; row < before.Count; row++)
                    {
                        this.DepartRowUnlessInView(before[row].Key);
                    }

                    break;
                case StepKind.Move:
                default:
                    break;
            }
        }

        if (hasReset)
        {
            // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
            for (int row = 0; row < this.rows.Count; row++)
            {
                this.Undepart(this.rows[row].Key);
            }
        }

        // A key that the transaction built and then removed is in no row.
        // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
        for (int index = 0; index < this.pendingBuilt.Count; index++)
        {
            this.DepartUnlessInView(this.pendingBuilt[index]);
        }

        this.ForgetTheSteps();

        if (this.Trim() is { } evicted)
        {
            // The objects are out of the cache, thus the callbacks run also when a subsequent step
            // of this transaction fails.
            TransactionInternal.AfterReleaseImpl(() => this.Evict(evicted));
        }
    }

    // The transaction of the change failed, thus the items keep the list from before. This code puts
    // the rows back, and the cache keeps each object of those rows. The objects that the transaction
    // built are in no row. They go to the keys that left. Thus, a projection after this can use them
    // again, and the limit on those keys evicts each one that it does not keep.
    void ILastAction.Discard(TransactionInternal transaction)
    {
        this.isQueued = false;
        this.lastChange = this.CommittedChange;
        this.UndoTheSteps();

        if (!this.released)
        {
            // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
            for (int index = 0; index < this.pendingBuilt.Count; index++)
            {
                this.DepartUnlessInView(this.pendingBuilt[index]);
            }
        }

        this.pendingBuilt.Clear();

        if (this.Trim() is { } evicted)
        {
            TransactionInternal.AfterReleaseImpl(() => this.Evict(evicted));
        }
    }

    // ReSharper disable once SuggestBaseTypeForParameter - A call on the list costs less than one on an interface.
    private static TResult[] ValuesOf(List<MappedRow<TKey, TResult>> source)
    {
        if (source.Count == 0)
        {
            return [];
        }

        TResult[] values = new TResult[source.Count];

        for (int index = 0; index < values.Length; index++)
        {
            values[index] = source[index].Value;
        }

        return values;
    }

    private void EnsureInitialized(TransactionInternal transaction) => _ = this.initialRows?.Force(transaction);

    /// <summary>The change of the rows for the operations of a view, in their sequence.</summary>
    /// <remarks>
    ///     A removal of a key, directly followed by an insert of that key, is the same
    ///     row object. It becomes one move, or nothing at the same index. With an
    ///     operation between the two, the change keeps both.
    /// </remarks>
    private ListChange<TResult>? ChangeForOperations(IReadOnlyList<ViewOperation<TKey>> viewOperations)
    {
        this.operations.Clear();

        // The index in the operations of the removal that the view operation before this one gave, or
        // -1, and the key of that removal. Only an insert directly after it can join it.
        int removalJustBefore = -1;
        TKey? removedKeyJustBefore = default;

        // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
        for (int index = 0; index < viewOperations.Count; index++)
        {
            int removal = removalJustBefore;
            TKey? removedKey = removedKeyJustBefore;
            removalJustBefore = -1;
            removedKeyJustBefore = default;

            switch (viewOperations[index])
            {
                case ViewInsert<TKey> insert:
                {
                    MappedRow<TKey, TResult> row = new(key: insert.Key, value: this.ObjectFor(insert.Key));
                    this.InsertRow(index: insert.Index, row: row);

                    if (removal >= 0
                        && removedKey is not null
                        && this.keyEqualityComparer.Equals(x: removedKey, y: insert.Key))
                    {
                        int from = this.operations[removal].Index;
                        this.operations.RemoveAt(removal);

                        if (from != insert.Index)
                        {
                            this.operations.Add(
                                ListOperation<TResult>.Move(oldIndex: from, index: insert.Index, item: row.Value));
                        }

                        break;
                    }

                    this.operations.Add(ListOperation<TResult>.Insert(index: insert.Index, item: row.Value));

                    break;
                }
                case ViewRemove<TKey> remove:
                {
                    MappedRow<TKey, TResult> row = this.RemoveRowAt(remove.Index);
                    removalJustBefore = this.operations.Count;
                    removedKeyJustBefore = row.Key;
                    this.operations.Add(ListOperation<TResult>.Remove(index: remove.Index, item: row.Value));

                    break;
                }
                case ViewMove<TKey> move when move.FromIndex != move.ToIndex:
                {
                    MappedRow<TKey, TResult> row = this.MoveRow(fromIndex: move.FromIndex, toIndex: move.ToIndex);

                    this.operations.Add(
                        ListOperation<TResult>.Move(oldIndex: move.FromIndex, index: move.ToIndex, item: row.Value));

                    break;
                }
            }
        }

        // ReSharper disable once UseCollectionExpression - For an interface, that puts the array in one more object.
        return this.operations.Count == 0
            ? null
            : ListChange<TResult>.FromOperations(operations: this.operations.ToArray(), count: this.rows.Count);
    }

    /// <summary>
    ///     The change of the rows for a reset of the view: the operations of a diff
    ///     when the two sides are small and few rows differ, and a reset otherwise.
    /// </summary>
    // The keys of a view can be a window over a tree, and a read of one key then walks the tree. The
    // diff reads a key more than one time. Thus, this code reads each key one time, into a buffer.
    private ListChange<TResult>? ChangeForReset(IReadOnlyList<TKey> viewKeys)
    {
        // ReSharper disable once InlineTemporaryVariable - The local reads the field one time, and not at each key.
        List<TKey> keys = this.resetKeys;

        // ReSharper disable once ForCanBeConvertedToForeach, LoopCanBeConvertedToQuery - A for loop makes no enumerator.
        for (int index = 0; index < viewKeys.Count; index++)
        {
            keys.Add(viewKeys[index]);
        }

        try
        {
            return this.ChangeForResetTo(keys);
        }
        finally
        {
            // The buffer keeps no key after the reset.
            keys.Clear();
        }
    }

    private ListChange<TResult>? ChangeForResetTo(List<TKey> keys)
    {
        int maxOperations = Math.Min(val1: MaxOperationsOfADiff, val2: Math.Max(val1: this.rows.Count, val2: keys.Count));

        if (this.rows.Count <= MaxRowsToDiff
            && keys.Count <= MaxRowsToDiff
            && this.diff.TryDiff(
                oldList: this.rowKeys,
                oldKeys: this.inView,
                newList: keys,
                maxOperations: maxOperations,
                operations: out IReadOnlyList<KeyListOperation> steps))
        {
            return this.ChangeForDiff(keys: keys, steps: steps);
        }

        List<MappedRow<TKey, TResult>> after = this.TakeSpareRows(keys.Count);
        TResult[] items = new TResult[keys.Count];

        for (int index = 0; index < keys.Count; index++)
        {
            TKey key = keys[index];
            TResult item = this.ObjectFor(key);

            after.Add(new MappedRow<TKey, TResult>(key: key, value: item));
            items[index] = item;
        }

        this.ResetRows(after);

        return ListChange<TResult>.Reset(items);
    }

    // ReSharper disable once SuggestBaseTypeForParameter - A call on the list costs less than one on an interface.
    private ListChange<TResult>? ChangeForDiff(List<TKey> keys, IReadOnlyList<KeyListOperation> steps)
    {
        if (steps.Count == 0)
        {
            return null;
        }

        this.operations.Clear();

        // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
        for (int index = 0; index < steps.Count; index++)
        {
            KeyListOperation step = steps[index];

            switch (step.Kind)
            {
                case ListOperationKind.Remove:
                    this.operations.Add(
                        ListOperation<TResult>.Remove(index: step.Index, item: this.RemoveRowAt(step.Index).Value));

                    break;
                case ListOperationKind.Move:
                    this.operations.Add(
                        ListOperation<TResult>.Move(
                            oldIndex: step.OldIndex,
                            index: step.Index,
                            item: this.MoveRow(fromIndex: step.OldIndex, toIndex: step.Index).Value));

                    break;
                case ListOperationKind.Insert:
                {
                    TKey key = keys[step.Index];
                    MappedRow<TKey, TResult> row = new(key: key, value: this.ObjectFor(key));
                    this.InsertRow(index: step.Index, row: row);
                    this.operations.Add(ListOperation<TResult>.Insert(index: step.Index, item: row.Value));

                    break;
                }
                case ListOperationKind.Replace:
                default:
                    throw new InvalidOperationException("A diff of keys gives no replacement.");
            }
        }

        // ReSharper disable once UseCollectionExpression - For an interface, that puts the array in one more object.
        return ListChange<TResult>.FromOperations(operations: this.operations.ToArray(), count: this.rows.Count);
    }

    /// <summary>
    ///     The object of a key: the one that the cache holds, or a new one. A new
    ///     one waits for the commit, as each other change of the cache does.
    /// </summary>
    private TResult ObjectFor(TKey key)
    {
        if (this.projected.TryGetValue(key: key, value: out TResult? existing))
        {
            return existing;
        }

        TResult created = this.project(key);
        this.projected.Add(key: key, value: created);
        this.pendingBuilt.Add(key);
        this.Queue();

        return created;
    }

    private void InsertRow(int index, MappedRow<TKey, TResult> row)
    {
        this.rows.Insert(index: index, item: row);
        this.inView.Add(row.Key);
        this.AddStep(new Step(kind: StepKind.Insert, index: index, oldIndex: index, row: row, savedRows: null));
    }

    private MappedRow<TKey, TResult> RemoveRowAt(int index)
    {
        MappedRow<TKey, TResult> row = this.rows[index];
        this.rows.RemoveAt(index);
        this.inView.Remove(row.Key);
        this.AddStep(new Step(kind: StepKind.Remove, index: index, oldIndex: index, row: row, savedRows: null));

        return row;
    }

    private MappedRow<TKey, TResult> MoveRow(int fromIndex, int toIndex)
    {
        MappedRow<TKey, TResult> row = this.rows[fromIndex];
        this.rows.RemoveAt(fromIndex);
        this.rows.Insert(index: toIndex, item: row);
        this.AddStep(new Step(kind: StepKind.Move, index: toIndex, oldIndex: fromIndex, row: row, savedRows: null));

        return row;
    }

    // The rows from before stay in the step, for a failure. The set of keys has no copy, because a
    // failure builds it again from the rows.
    private void ResetRows(List<MappedRow<TKey, TResult>> after)
    {
        this.AddStep(new Step(kind: StepKind.Reset, index: 0, oldIndex: 0, row: default, savedRows: this.rows));
        this.rows = after;
        this.inView.Clear();

        // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
        for (int index = 0; index < after.Count; index++)
        {
            this.inView.Add(after[index].Key);
        }
    }

    private List<MappedRow<TKey, TResult>> TakeSpareRows(int capacity)
    {
        List<MappedRow<TKey, TResult>>? spare = this.spareRows;
        this.spareRows = null;

        if (spare is null)
        {
            return new List<MappedRow<TKey, TResult>>(capacity);
        }

        if (spare.Capacity < capacity)
        {
            spare.Capacity = capacity;
        }

        return spare;
    }

    private void AddStep(Step step)
    {
        this.steps.Add(step);
        this.Queue();
    }

    // One last action for one transaction.
    private void Queue()
    {
        if (this.isQueued)
        {
            return;
        }

        this.isQueued = true;
        TransactionInternal.CurrentTransaction().Last(this);
    }

    // The rows of each reset step are no longer needed. One of them becomes the spare list.
    private void ForgetTheSteps()
    {
        // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
        for (int index = 0; index < this.steps.Count; index++)
        {
            if (this.steps[index].SavedRows is { } before)
            {
                before.Clear();
                this.spareRows = before;
            }
        }

        this.steps.Clear();
        this.pendingBuilt.Clear();
    }

    private void UndoTheSteps()
    {
        bool hasReset = false;

        for (int index = this.steps.Count - 1; index >= 0; index--)
        {
            Step step = this.steps[index];

            switch (step.Kind)
            {
                case StepKind.Insert:
                    this.rows.RemoveAt(step.Index);
                    this.inView.Remove(step.Row.Key);
                    break;
                case StepKind.Remove:
                    this.rows.Insert(index: step.Index, item: step.Row);
                    this.inView.Add(step.Row.Key);
                    break;
                case StepKind.Move:
                    this.rows.RemoveAt(step.Index);
                    this.rows.Insert(index: step.OldIndex, item: step.Row);
                    break;
                case StepKind.Reset:
                default:
                    hasReset = true;
                    this.rows.Clear();
                    this.spareRows = this.rows;

                    // ReSharper disable once NullableWarningSuppressionIsUsed - A reset step holds the rows from before it.
                    this.rows = step.SavedRows!;

                    break;
            }
        }

        this.steps.Clear();

        if (!hasReset)
        {
            return;
        }

        this.inView.Clear();

        // ReSharper disable once ForCanBeConvertedToForeach - A for loop makes no enumerator.
        for (int index = 0; index < this.rows.Count; index++)
        {
            this.inView.Add(this.rows[index].Key);
        }
    }

    // The rows from before the open transaction, for a read of the committed items in it. This copies
    // the rows. A read of that kind is rare, and a read of the items costs a copy in each case.
    private IReadOnlyList<TResult> ItemsBeforeTheSteps()
    {
        List<MappedRow<TKey, TResult>> before = [.. this.rows];

        for (int index = this.steps.Count - 1; index >= 0; index--)
        {
            Step step = this.steps[index];

            switch (step.Kind)
            {
                case StepKind.Insert:
                    before.RemoveAt(step.Index);
                    break;
                case StepKind.Remove:
                    before.Insert(index: step.Index, item: step.Row);
                    break;
                case StepKind.Move:
                    before.RemoveAt(step.Index);
                    before.Insert(index: step.OldIndex, item: step.Row);
                    break;
                case StepKind.Reset:
                default:
                    // ReSharper disable once NullableWarningSuppressionIsUsed - A reset step holds the rows from before it.
                    before = [.. step.SavedRows!];
                    break;
            }
        }

        return ValuesOf(before);
    }

    private void DepartUnlessInView(TKey key)
    {
        if (!this.inView.Contains(key) && this.projected.ContainsKey(key))
        {
            this.Depart(key);
        }
    }

    // A key of a row has its object in the cache: an eviction removes no key of a row, and a commit
    // after a release returns before this. Thus, this needs no test of the cache.
    private void DepartRowUnlessInView(TKey key)
    {
        if (!this.inView.Contains(key))
        {
            this.Depart(key);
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

    /// <summary>One step of the open transaction on the rows.</summary>
    /// <param name="kind">What the step did.</param>
    /// <param name="index">The position of the row after the step.</param>
    /// <param name="oldIndex">The position of the row before the step.</param>
    /// <param name="row">The row that the step inserted, removed, or moved.</param>
    /// <param name="savedRows">For a reset, the rows from before it.</param>
    private readonly struct Step(
        in StepKind kind,
        in int index,
        in int oldIndex,
        in MappedRow<TKey, TResult> row,
        in List<MappedRow<TKey, TResult>>? savedRows)
    {
        internal StepKind Kind { get; } = kind;

        internal int Index { get; } = index;

        internal int OldIndex { get; } = oldIndex;

        internal MappedRow<TKey, TResult> Row { get; } = row;

        internal List<MappedRow<TKey, TResult>>? SavedRows { get; } = savedRows;
    }

    /// <summary>The keys of the rows, as a list, for the diff. It reads the rows of its owner.</summary>
    /// <param name="owner">The cache whose rows it reads.</param>
    // ReSharper disable once InheritdocConsiderUsage - The type documents itself.
    private sealed class RowKeys(in MappedItemCache<TKey, TResult> owner) : IReadOnlyList<TKey>
    {
        private readonly MappedItemCache<TKey, TResult> owner = owner;

        public int Count => this.owner.rows.Count;

        public TKey this[int index] => this.owner.rows[index].Key;

        public IEnumerator<TKey> GetEnumerator()
        {
            // ReSharper disable once ForCanBeConvertedToForeach, LoopCanBeConvertedToQuery - The index reads the rows.
            for (int index = 0; index < this.owner.rows.Count; index++)
            {
                yield return this.owner.rows[index].Key;
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
    }
}
