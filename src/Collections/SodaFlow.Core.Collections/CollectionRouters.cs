using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace SodaFlow.Collections;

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
