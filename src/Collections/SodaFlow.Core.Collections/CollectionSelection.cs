using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace SodaFlow.Collections;

/// <summary>The selected keys of a collection.</summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The summary says what this set holds, which the base does not.
internal sealed class SelectedKeys<TKey>(in ImmutableHashSet<TKey> keys) : SelectedValues<TKey>
    where TKey : notnull
{
    public override int Count => this.Keys.Count;

    internal ImmutableHashSet<TKey> Keys { get; } = keys;

    public override bool Contains(TKey value) => this.Keys.Contains(value);

    public override IEnumerator<TKey> GetEnumerator() => this.Keys.GetEnumerator();
}

/// <summary>Sends each change of a selection only to the cells of the values that it names.</summary>
/// <typeparam name="T">The type of the selected values.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The summary says what the router does, which the base action does not.
internal sealed class SelectionRouter<T>(
    in TransactionInternal transaction,
    in Stream<SelectionChange<T>> sourceStream,
    in IEqualityComparer<T> comparer)
    : KeyedRouter<T, SelectionChange<T>>(
        transaction: transaction,
        sourceStream: sourceStream,
        comparer: comparer)
    where T : notnull
{
    private protected override int NamedKeyCost(SelectionChange<T> change) => change.ChangedValues.Count;

    private protected override void RouteNamedKeys(TransactionInternal transaction, SelectionChange<T> change)
    {
        // ReSharper disable once ForCanBeConvertedToForeach - An index does not box an enumerator of the interface.
        for (int index = 0; index < change.ChangedValues.Count; index++)
        {
            this.RouteKey(transaction: transaction, change: change, key: change.ChangedValues[index]);
        }
    }
}

/// <summary>A selection of several keys of a collection.</summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <remarks>
///     It holds only the set of the selected keys. The items stay in the collection,
///     and <see cref="CollectionViewUtility.SelectedImpl{TKey,TIdentity,TState}" />
///     makes a view of them. Thus, a selection costs nothing for each item, and an
///     edit of an item does no work here.
/// </remarks>
// ReSharper disable once InheritdocConsiderUsage - The summary says what the selection is in, which the base does not.
internal sealed class CollectionSelection<TKey> : MultipleSelection<TKey>
    where TKey : notnull
{
    private readonly object cacheGate = new();

    private readonly StreamSink<SelectionEdit<TKey>> editsStreamSink;

    private readonly ProjectedCellCache<TKey, bool> isSelectedCells;

    // The first per-key cell makes it. See KeyedRouter.
    private SelectionRouter<TKey>? router;

    private CollectionSelection(
        IEqualityComparer<TKey> keyEqualityComparer,
        Cell<SelectedValues<TKey>> selectedCell,
        Stream<SelectionChange<TKey>> changesStream,
        StreamSink<SelectionEdit<TKey>> editsStreamSink)
    {
        this.EqualityComparer = keyEqualityComparer;
        this.SelectedCell = selectedCell;
        this.ChangesStream = changesStream;
        this.editsStreamSink = editsStreamSink;
        this.isSelectedCells = new ProjectedCellCache<TKey, bool>(keyEqualityComparer);
    }

    public override Cell<SelectedValues<TKey>> SelectedCell { get; }

    internal override Stream<SelectionChange<TKey>> ChangesStream { get; }

    internal override IEqualityComparer<TKey> EqualityComparer { get; }

    /// <summary>The number of keys with a cell. The tests read this.</summary>
    internal int RoutedKeyCount => this.router?.KeyCount ?? 0;

    public override Cell<bool> IsSelectedCell(TKey value)
    {
        lock (this.cacheGate)
        {
            Cell<bool>? cachedCell = this.isSelectedCells.Get(value);

            if (cachedCell is not null)
            {
                return cachedCell;
            }
        }

        return TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                state.Self.CreateIsSelectedCell(transaction: transaction, key: state.Key),
            state: (Self: this, Key: value));
    }

    internal override void Select(SelectionEdit<TKey> edit) => this.editsStreamSink.SendImpl(edit);

    /// <summary>Makes a selection from the changes and the content of a collection.</summary>
    /// <typeparam name="TChange">The type of the changes.</typeparam>
    /// <typeparam name="TContent">The type of the content, which finds a key.</typeparam>
    /// <param name="transaction">The transaction of the construction.</param>
    /// <param name="source">Reads the changes and the content.</param>
    /// <param name="keyEqualityComparer">The equality comparer of the collection.</param>
    /// <param name="initialSelection">
    ///     The first selection. A key that the collection does not have is left out.
    /// </param>
    /// <param name="selectionsStreams">The requests of the graph.</param>
    internal static CollectionSelection<TKey> Create<TChange, TContent>(
        TransactionInternal transaction,
        SelectionSource<TKey, TChange, TContent> source,
        IEqualityComparer<TKey> keyEqualityComparer,
        IEnumerable<TKey> initialSelection,
        IEnumerable<Stream<SelectionEdit<TKey>>> selectionsStreams)
    {
        StreamSink<SelectionEdit<TKey>> editsStreamSink = new(static (first, second) => first.Then(second));

        // The requests of the user come last. Thus, a click has its result also where the graph changes the selection in
        // the same transaction.
        Stream<SelectionEdit<TKey>> selectionsStream =
            selectionsStreams.Append(editsStreamSink)
                .MergeImpl<SelectionEdit<TKey>, Stream<SelectionEdit<TKey>>>(
                    f: static (first, second) => first.Then(second),
                    paramName: nameof(selectionsStreams));

        // The transaction forces this at its close. Thus, a loop block can make a selection before the loop closes.
        LazySample<SelectedValues<TKey>> initial =
            source.ContentCell.SampleLazyMapped<SelectedValues<TKey>>(
                transaction: transaction,
                f: content =>
                    new SelectedKeys<TKey>(
                        source.KeysOf(content: content, named: initialSelection, keyEqualityComparer: keyEqualityComparer)));

        (Cell<SelectedValues<TKey>> selectedCell, Stream<SelectionChange<TKey>> changesStream) =
            LoopedCell<SelectedValues<TKey>>.WithCapturesImpl(
                transaction: transaction,
                state: (Source: source, SelectionsStream: selectionsStream, Initial: initial),
                f: static (selectedLoopCell, state) =>
                {
                    SelectionSource<TKey, TChange, TContent> source = state.Source;

                    Stream<SelectionChange<TKey>> changesStream =
                        source.ChangesStream
                            .MergeMaybesImpl(
                                secondStream: state.SelectionsStream,
                                f: static (change, edit) => (Change: change, Edit: edit))
                            .SnapshotImpl(
                                firstBehavior: selectedLoopCell,
                                secondBehavior: source.ContentCell,
                                f: (input, selected, contentBefore) =>
                                    Next(
                                        source: source,
                                        before: (SelectedKeys<TKey>)selected,
                                        contentBefore: contentBefore,
                                        change: input.Change,
                                        edit: input.Edit.TryGetValue(out SelectionEdit<TKey> edit) ? edit : null))
                            .FilterSomeInternal();

                    Cell<SelectedValues<TKey>> selectedCell =
                        changesStream.MapImpl(static change => change.After).HoldLazyImpl(state.Initial);

                    return (Cell: selectedCell, Captures: changesStream);
                });

        return new CollectionSelection<TKey>(
            keyEqualityComparer: keyEqualityComparer,
            selectedCell: selectedCell,
            changesStream: changesStream,
            editsStreamSink: editsStreamSink);
    }

    /// <summary>Applies one step of a request to a set of keys.</summary>
    private static ImmutableHashSet<TKey> Apply<TChange, TContent>(
        SelectionSource<TKey, TChange, TContent> source,
        TContent content,
        ImmutableHashSet<TKey> selected,
        SelectionEdit<TKey> step)
    {
        switch (step.Kind)
        {
            case SelectionStepKind.SelectAll:
                return ImmutableHashSet.CreateRange(equalityComparer: selected.KeyComparer, items: source.KeysOf(content));

            case SelectionStepKind.Replace:
                return source.KeysOf(content: content, named: step.Values, keyEqualityComparer: selected.KeyComparer);

            case SelectionStepKind.Select:
            case SelectionStepKind.Deselect:
            case SelectionStepKind.Toggle:
                // A builder costs more than one write.
                if (step.Values.Length == 1)
                {
                    TKey only = step.Values[0];

                    return !Selects(selected.Contains(only)) ? selected.Remove(only)
                        : source.TryGetKey(content: content, named: only, key: out TKey found) ? selected.Add(found)
                        : selected;
                }

                ImmutableHashSet<TKey>.Builder builder = selected.ToBuilder();

                foreach (TKey named in step.Values)
                {
                    if (!Selects(builder.Contains(named)))
                    {
                        builder.Remove(named);
                    }
                    else if (source.TryGetKey(content: content, named: named, key: out TKey key))
                    {
                        builder.Add(key);
                    }
                }

                return builder.ToImmutable();

            default:
                throw new InvalidOperationException("Unhandled step of a selection edit: " + step.Kind);
        }

        bool Selects(bool isSelected) =>
            step.Kind == SelectionStepKind.Select || (step.Kind == SelectionStepKind.Toggle && !isSelected);
    }

    /// <summary>The keys that one of the two sets has and the other does not have.</summary>
    /// <param name="before">The selection before the transaction.</param>
    /// <param name="after">The selection after it.</param>
    /// <param name="leftKeys">The selected keys that left the collection.</param>
    /// <param name="isRespelled">True when a selected key got a different spelling.</param>
    /// <param name="edit">The request, or null.</param>
    /// <remarks>
    ///     A user can select many rows, and each toggle or removal then must not walk
    ///     them. Thus, this tests only the keys that left and that a request names. A
    ///     step that gives a new selection names each key, and the two sets then get a
    ///     full walk.
    /// </remarks>
    private static IReadOnlyList<TKey> ChangedKeys(
        ImmutableHashSet<TKey> before,
        ImmutableHashSet<TKey> after,
        // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the class, which the one caller gives.
        List<TKey> leftKeys,
        bool isRespelled,
        SelectionEdit<TKey>? edit)
    {
        if (edit is null)
        {
            return leftKeys;
        }

        // The usual request. The caller found two different sets. With no other cause, they differ in this key.
        if (leftKeys.Count == 0
            && !isRespelled
            && edit is { StepCount: 1, Kind: not SelectionStepKind.Replace, Values.Length: 1 })
        {
            return edit.Values;
        }

        // ReSharper disable once UseCollectionExpression - The constructor makes the set with room for each key, and a spread makes it grow.
        HashSet<TKey> named = new(collection: leftKeys, comparer: before.KeyComparer);

        for (int index = 0; index < edit.StepCount; index++)
        {
            SelectionEdit<TKey> step = edit.Step(index);

            if (step.Kind is SelectionStepKind.Replace or SelectionStepKind.SelectAll)
            {
                return [.. before.Where(key => !after.Contains(key)), .. after.Where(key => !before.Contains(key))];
            }

            named.UnionWith(step.Values);
        }

        return [.. named.Where(key => before.Contains(key) != after.Contains(key))];
    }

    /// <summary>
    ///     The selection after a transaction, or nothing when it did not change.
    /// </summary>
    /// <remarks>
    ///     The change of the collection applies first, and each request then reads the
    ///     collection after the transaction. Thus, no value of the cell has a key that
    ///     the collection does not have in the same transaction. The work is in
    ///     proportion to the keys that leave and that a request names. After a reset, it
    ///     is in proportion to the selected keys.
    /// </remarks>
    private static MaybeInternal<SelectionChange<TKey>> Next<TChange, TContent>(
        SelectionSource<TKey, TChange, TContent> source,
        SelectedKeys<TKey> before,
        TContent contentBefore,
        MaybeInternal<TChange> change,
        SelectionEdit<TKey>? edit)
    {
        ImmutableHashSet<TKey> selected = before.Keys;
        bool hasChange = change.TryGetValue(out TChange changeOfTheSource);
        TContent content = hasChange ? source.ContentAfter(changeOfTheSource) : contentBefore;
        bool isRespelled = false;
        List<TKey> leftKeys = [];

        if (hasChange && !selected.IsEmpty)
        {
            // A change that cannot name the keys that left is a reset. Each selected key then gets a test.
            foreach (TKey named in source.RemovedKeys(changeOfTheSource) ?? before.Keys)
            {
                if (!selected.TryGetValue(equalValue: named, actualValue: out TKey key))
                {
                    continue;
                }

                if (!source.TryGetKey(content: content, named: key, key: out TKey keyAfter))
                {
                    selected = selected.Remove(key);
                    leftKeys.Add(key);
                }
                else if (!EqualityComparer<TKey>.Default.Equals(x: key, y: keyAfter))
                {
                    // One transaction replaced the item, and the new key has a different spelling. The selection keeps the
                    // spelling of the collection, as each view does.
                    selected = selected.Remove(key).Add(keyAfter);
                    isRespelled = true;
                }
            }
        }

        for (int index = 0; index < (edit?.StepCount ?? 0); index++)
        {
            // ReSharper disable once NullableWarningSuppressionIsUsed - The loop has no step with no request.
            selected = Apply(source: source, content: content, selected: selected, step: edit!.Step(index));
        }

        if (ReferenceEquals(objA: selected, objB: before.Keys))
        {
            return MaybeInternal<SelectionChange<TKey>>.None;
        }

        IReadOnlyList<TKey> changedKeys =
            ChangedKeys(
                before: before.Keys,
                after: selected,
                leftKeys: leftKeys,
                isRespelled: isRespelled,
                edit: edit);

        return changedKeys.Count == 0 && !isRespelled
            ? MaybeInternal<SelectionChange<TKey>>.None
            : MaybeInternal.Some(
                new SelectionChange<TKey>(
                    before: before,
                    after: new SelectedKeys<TKey>(selected),
                    changedValues: changedKeys));
    }

    private Cell<bool> CreateIsSelectedCell(TransactionInternal transaction, TKey key)
    {
        lock (this.cacheGate)
        {
            Cell<bool>? cachedCell = this.isSelectedCells.Get(key);

            if (cachedCell is not null)
            {
                return cachedCell;
            }

            this.router ??=
                new SelectionRouter<TKey>(
                    transaction: transaction,
                    sourceStream: this.ChangesStream,
                    comparer: this.EqualityComparer);

            // The router can visit a cell whose key did not change, when a change names more keys than have cells.
            Cell<bool> createdCell =
                this.router
                    .StreamFor(
                        transaction: transaction,
                        key: key,
                        project: change =>
                        {
                            bool isSelected = change.After.Contains(key);

                            return isSelected == change.Before.Contains(key)
                                ? MaybeInternal<bool>.None
                                : MaybeInternal.Some(isSelected);
                        })
                    .HoldLazyImpl(
                        this.SelectedCell.SampleLazyMapped(
                            transaction: transaction,
                            f: selected => selected.Contains(key)));

            this.isSelectedCells.Set(key: key, cell: createdCell);

            return createdCell;
        }
    }
}

/// <summary>
///     What a selection reads of a collection: the changes that move a key into the
///     collection or out of it, and the keys.
/// </summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TChange">The type of the changes.</typeparam>
/// <typeparam name="TContent">The type of the content.</typeparam>
/// <remarks>
///     A root and a view each have an implementation. A root finds a key in its store.
///     A read of the ordered keys of a root makes the root sort itself, which a
///     selection does not need.
/// </remarks>
internal abstract class SelectionSource<TKey, TChange, TContent>
    where TKey : notnull
{
    /// <summary>
    ///     The changes. A change that moves no key into the collection or out of it is
    ///     not here. Thus, an edit of a state stops at the first node.
    /// </summary>
    internal abstract Stream<TChange> ChangesStream { get; }

    internal abstract Cell<TContent> ContentCell { get; }

    internal abstract TContent ContentAfter(TChange change);

    /// <summary>Each key of the collection.</summary>
    internal abstract IEnumerable<TKey> KeysOf(TContent content);

    /// <summary>The keys that a change removes, or null for a change that does not name them.</summary>
    internal abstract IEnumerable<TKey>? RemovedKeys(TChange change);

    /// <summary>Finds a key, and gives it in the spelling of the collection.</summary>
    internal abstract bool TryGetKey(TContent content, TKey named, out TKey key);

    /// <summary>The keys of the collection that a list names.</summary>
    internal ImmutableHashSet<TKey> KeysOf(
        TContent content,
        IEnumerable<TKey> named,
        IEqualityComparer<TKey> keyEqualityComparer)
    {
        ImmutableHashSet<TKey>.Builder keys = ImmutableHashSet.CreateBuilder(keyEqualityComparer);

        foreach (TKey namedKey in named)
        {
            if (this.TryGetKey(content: content, named: namedKey, key: out TKey key))
            {
                keys.Add(key);
            }
        }

        return keys.ToImmutable();
    }
}

/// <summary>Reads the keys of a root.</summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The summary says which collection this reads.
internal sealed class RootSelectionSource<TKey, TIdentity, TState>(in RootCollection<TKey, TIdentity, TState> root)
    : SelectionSource<TKey, ItemChange<TKey, TIdentity, TState>, CollectionSnapshot<TKey, TIdentity, TState>>
    where TKey : notnull
    where TIdentity : notnull
{
    internal override Stream<ItemChange<TKey, TIdentity, TState>> ChangesStream { get; } =
        root.ItemChangesStream.FilterImpl(static change => change.IsStructural);

    internal override Cell<CollectionSnapshot<TKey, TIdentity, TState>> ContentCell { get; } = root.SnapshotCell;

    internal override CollectionSnapshot<TKey, TIdentity, TState> ContentAfter(ItemChange<TKey, TIdentity, TState> change) =>
        change.After;

    internal override IEnumerable<TKey> KeysOf(CollectionSnapshot<TKey, TIdentity, TState> content) =>
        content.IdentitiesImpl.Keys;

    // An add that replaces an item can give its key a different spelling, and the edit then does not name a removal.
    internal override IEnumerable<TKey> RemovedKeys(ItemChange<TKey, TIdentity, TState> change) =>
        change.Added.Count == 0 ? change.RemovedSet : change.RemovedSet.Concat(change.AddedSet);

    internal override bool TryGetKey(
        CollectionSnapshot<TKey, TIdentity, TState> content,
        TKey named,
        out TKey key) =>
        content.IdentitiesImpl.TryGetKey(equalKey: named, actualKey: out key);
}

/// <summary>Reads the keys of a view.</summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The summary says which collection this reads.
internal sealed class ViewSelectionSource<TKey, TIdentity, TState>(in ReactiveCollection<TKey, TIdentity, TState> view)
    : SelectionSource<TKey, CollectionViewChange<TKey, TIdentity, TState>, OrderedKeys<TKey, TIdentity, TState>>
    where TKey : notnull
    where TIdentity : notnull
{
    internal override Stream<CollectionViewChange<TKey, TIdentity, TState>> ChangesStream { get; } =
        view.KeyChangesStream.FilterImpl(static change => change.ChangesMembership);

    internal override Cell<OrderedKeys<TKey, TIdentity, TState>> ContentCell { get; } = view.CurrentKeysCell;

    internal override OrderedKeys<TKey, TIdentity, TState> ContentAfter(CollectionViewChange<TKey, TIdentity, TState> change) =>
        change.Keys;

    internal override IEnumerable<TKey> KeysOf(OrderedKeys<TKey, TIdentity, TState> content) => content;

    internal override IEnumerable<TKey>? RemovedKeys(CollectionViewChange<TKey, TIdentity, TState> change) =>
        change.IsReset
            ? null
            : change.Operations.OfType<ViewRemove<TKey>>().Select(static operation => operation.Key);

    internal override bool TryGetKey(OrderedKeys<TKey, TIdentity, TState> content, TKey named, out TKey key) =>
        content.TryGetKey(named: named, key: out key);
}
