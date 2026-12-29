using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace SodaFlow.Collections;

/// <summary>The selected keys of a collection.</summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The summary says what this set holds, which the base does not.
file sealed class SelectedKeys<TKey>(in ImmutableHashSet<TKey> keys) : SelectedValues<TKey>
    where TKey : notnull
{
    public override int Count => this.Keys.Count;

    internal ImmutableHashSet<TKey> Keys { get; } = keys;

    public override bool Contains(TKey value) => this.Keys.Contains(value);

    public override IEnumerator<TKey> GetEnumerator() => this.Keys.GetEnumerator();
}

/// <summary>
///     A selection of several keys of a collection: the changes that move a key into
///     the collection or out of it, the keys, and the next selection.
/// </summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TChange">The type of the changes.</typeparam>
/// <typeparam name="TContent">The type of the content.</typeparam>
/// <remarks>
///     <para>
///         A selection holds only the set of the selected keys. The items stay in the
///         collection, and <see cref="CollectionViewUtility.SelectedImpl{TKey,TIdentity,TState}" />
///         makes a view of them. Thus, a selection costs nothing for each item, and an
///         edit of an item does no work here.
///     </para>
///     <para>
///         A root and a view each have an implementation. A root finds a key in its
///         store. A read of the ordered keys of a root makes the root sort itself, which
///         a selection does not need.
///     </para>
/// </remarks>
// ReSharper disable once InheritdocConsiderUsage - The summary says what the source is, which the base does not.
internal abstract class CollectionSelectionSource<TKey, TChange, TContent>(in IEqualityComparer<TKey> keyEqualityComparer)
    : SelectionSource<TKey, TChange, TContent>
    where TKey : notnull
{
    private readonly IEqualityComparer<TKey> keyEqualityComparer = keyEqualityComparer;

    // The changes of each implementation have no change that moves no key into the collection or out of it. Thus, an edit
    // of a state stops at the first node.

    /// <inheritdoc />
    internal sealed override SelectedValues<TKey> First(TContent content, IEnumerable<TKey> initialSelection) =>
        new SelectedKeys<TKey>(this.KeysOf(content: content, named: initialSelection));

    protected abstract TContent ContentAfter(TChange change);

    /// <summary>Each key of the collection.</summary>
    protected abstract IEnumerable<TKey> KeysOf(TContent content);

    /// <summary>The keys that a change removes, or null for a change that does not name them.</summary>
    protected abstract IEnumerable<TKey>? RemovedKeys(TChange change);

    /// <summary>Finds a key, and gives it in the spelling of the collection.</summary>
    protected abstract bool TryGetKey(TContent content, TKey named, out TKey key);

    /// <summary>The keys of the collection that a list names.</summary>
    private ImmutableHashSet<TKey> KeysOf(TContent content, IEnumerable<TKey> named)
    {
        ImmutableHashSet<TKey>.Builder keys = ImmutableHashSet.CreateBuilder(this.keyEqualityComparer);

        foreach (TKey namedKey in named)
        {
            if (this.TryGetKey(content: content, named: namedKey, key: out TKey key))
            {
                keys.Add(key);
            }
        }

        return keys.ToImmutable();
    }

    /// <summary>Applies one step of a request to a set of keys.</summary>
    private ImmutableHashSet<TKey> Apply(
        TContent content,
        ImmutableHashSet<TKey> selected,
        SelectionEdit<TKey> step)
    {
        switch (step.Kind)
        {
            case SelectionStepKind.SelectAll:
                return ImmutableHashSet.CreateRange(equalityComparer: this.keyEqualityComparer, items: this.KeysOf(content));

            case SelectionStepKind.Replace:
                return this.KeysOf(content: content, named: step.Values);

            case SelectionStepKind.Select:
            case SelectionStepKind.Deselect:
            case SelectionStepKind.Toggle:
                // A builder costs more than one write.
                if (step.Values.Length == 1)
                {
                    TKey only = step.Values[0];

                    return !Selects(selected.Contains(only)) ? selected.Remove(only)
                        : this.TryGetKey(content: content, named: only, key: out TKey found) ? selected.Add(found)
                        : selected;
                }

                ImmutableHashSet<TKey>.Builder builder = selected.ToBuilder();

                foreach (TKey named in step.Values)
                {
                    if (!Selects(builder.Contains(named)))
                    {
                        builder.Remove(named);
                    }
                    else if (this.TryGetKey(content: content, named: named, key: out TKey key))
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

    /// <remarks>
    ///     The work is in proportion to the keys that leave and that a request names.
    ///     After a reset, it is in proportion to the selected keys.
    /// </remarks>
    /// <inheritdoc />
    internal sealed override MaybeInternal<SelectionChange<TKey>> Next(
        SelectedValues<TKey> before,
        TContent contentBefore,
        MaybeInternal<TChange> change,
        SelectionEdit<TKey>? edit)
    {
        ImmutableHashSet<TKey> keysBefore = ((SelectedKeys<TKey>)before).Keys;
        ImmutableHashSet<TKey> selected = keysBefore;
        bool hasChange = change.TryGetValue(out TChange changeOfTheSource);
        TContent content = hasChange ? this.ContentAfter(changeOfTheSource) : contentBefore;
        bool isRespelled = false;
        List<TKey> leftKeys = [];

        if (hasChange && !selected.IsEmpty)
        {
            // A change that cannot name the keys that left is a reset. Each selected key then gets a test.
            foreach (TKey named in this.RemovedKeys(changeOfTheSource) ?? keysBefore)
            {
                if (!selected.TryGetValue(equalValue: named, actualValue: out TKey key))
                {
                    continue;
                }

                if (!this.TryGetKey(content: content, named: key, key: out TKey keyAfter))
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
            selected = this.Apply(content: content, selected: selected, step: edit!.Step(index));
        }

        if (ReferenceEquals(objA: selected, objB: keysBefore))
        {
            return MaybeInternal<SelectionChange<TKey>>.None;
        }

        IReadOnlyList<TKey> changedKeys =
            ChangedKeys(
                before: keysBefore,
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
}

/// <summary>Reads the keys of a root.</summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The summary says which collection this reads.
internal sealed class RootSelectionSource<TKey, TIdentity, TState>(in RootCollection<TKey, TIdentity, TState> root)
    : CollectionSelectionSource<TKey, ItemChange<TKey, TIdentity, TState>, CollectionSnapshot<TKey, TIdentity, TState>>(
        root.KeyEqualityComparer)
    where TKey : notnull
    where TIdentity : notnull
{
    internal override Stream<ItemChange<TKey, TIdentity, TState>> ChangesStream { get; } =
        root.ItemChangesStream.FilterImpl(static change => change.IsStructural);

    internal override Cell<CollectionSnapshot<TKey, TIdentity, TState>> ContentCell { get; } = root.SnapshotCell;

    protected override CollectionSnapshot<TKey, TIdentity, TState> ContentAfter(ItemChange<TKey, TIdentity, TState> change) =>
        change.After;

    protected override IEnumerable<TKey> KeysOf(CollectionSnapshot<TKey, TIdentity, TState> content) =>
        content.IdentitiesImpl.Keys;

    // An add that replaces an item can give its key a different spelling, and the edit then does not name a removal.
    protected override IEnumerable<TKey> RemovedKeys(ItemChange<TKey, TIdentity, TState> change) =>
        change.Added.Count == 0 ? change.RemovedSet : change.RemovedSet.Concat(change.AddedSet);

    protected override bool TryGetKey(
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
    : CollectionSelectionSource<TKey, CollectionViewChange<TKey, TIdentity, TState>, OrderedKeys<TKey, TIdentity, TState>>(
        view.Root.KeyEqualityComparer)
    where TKey : notnull
    where TIdentity : notnull
{
    internal override Stream<CollectionViewChange<TKey, TIdentity, TState>> ChangesStream { get; } =
        view.KeyChangesStream.FilterImpl(static change => change.ChangesMembership);

    internal override Cell<OrderedKeys<TKey, TIdentity, TState>> ContentCell { get; } = view.CurrentKeysCell;

    protected override OrderedKeys<TKey, TIdentity, TState> ContentAfter(CollectionViewChange<TKey, TIdentity, TState> change) =>
        change.Keys;

    protected override IEnumerable<TKey> KeysOf(OrderedKeys<TKey, TIdentity, TState> content) => content;

    protected override IEnumerable<TKey>? RemovedKeys(CollectionViewChange<TKey, TIdentity, TState> change) =>
        change.IsReset
            ? null
            : change.Operations.OfType<ViewRemove<TKey>>().Select(static operation => operation.Key);

    protected override bool TryGetKey(OrderedKeys<TKey, TIdentity, TState> content, TKey named, out TKey key) =>
        content.TryGetKey(named: named, key: out key);
}
