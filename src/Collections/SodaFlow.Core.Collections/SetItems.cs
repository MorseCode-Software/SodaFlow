using System;
using System.Collections;
using System.Collections.Generic;

namespace SodaFlow.Collections;

/// <summary>The type of a part of an edit with sets.</summary>
internal enum SetKind
{
    /// <summary>Items that the edit adds.</summary>
    Add,

    /// <summary>Items that the edit sets.</summary>
    Set,

    /// <summary>The full content that the edit sets.</summary>
    SetContents
}

/// <summary>A part of an edit with sets: items of one type, from one edit.</summary>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
internal readonly struct SetPart<TIdentity, TState>
    where TIdentity : notnull
{
    internal SetPart(
        IReadOnlyCollection<Item<TIdentity, TState>> items,
        SetKind kind,
        IEqualityComparer<TIdentity>? identityComparer)
    {
        this.Items = items;
        this.Kind = kind;
        this.IdentityComparer = identityComparer;
    }

    /// <summary>The items of this part.</summary>
    internal IReadOnlyCollection<Item<TIdentity, TState>> Items { get; }

    /// <summary>The type of this part.</summary>
    internal SetKind Kind { get; }

    /// <summary>
    ///     The comparer that finds the same identity for a set, or null. With null, a
    ///     set uses the comparer of the store.
    /// </summary>
    internal IEqualityComparer<TIdentity>? IdentityComparer { get; }
}

/// <summary>
///     The adds of an edit that also sets items. An edit keeps its sets here and
///     not in a field of its own. Thus, an edit with no sets is not larger, and
///     the resolution of such an edit tests one type only.
/// </summary>
/// <remarks>
///     <para>
///         An enumeration gives only the adds. Thus, a reader of
///         <see cref="CollectionEdit{TKey,TIdentity,TState}.Adds" /> sees the adds
///         of the edit and not its sets.
///     </para>
///     <para>
///         The parts are in the sequence of the edits, which is the sequence of
///         the streams. The items that arrive come at the end of the collection in
///         that sequence, as the adds of edits from more than one stream do.
///     </para>
/// </remarks>
/// <typeparam name="TIdentity">The type of the immutable part of an item.</typeparam>
/// <typeparam name="TState">The type of the mutable part of an item.</typeparam>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class SetItems<TIdentity, TState> : IReadOnlyCollection<Item<TIdentity, TState>>
    where TIdentity : notnull
{
    private SetItems(IReadOnlyList<SetPart<TIdentity, TState>> parts)
    {
        this.Parts = parts;

        foreach (SetPart<TIdentity, TState> part in parts)
        {
            switch (part.Kind)
            {
                case SetKind.Add:
                    this.Count += part.Items.Count;
                    break;
                case SetKind.SetContents:
                    // Each SetContents removes the keys that the other one names. The result then depends on
                    // the sequence of the merge, and SodaFlow gives no sequence to that merge.
                    if (this.Contents != null)
                    {
                        throw new InvalidOperationException(
                            "Two SetContents edits in one transaction. Merge order is arbitrary, so the result has "
                            + "no defined value. Send one SetContents in a transaction.");
                    }

                    this.Contents = part.Items;
                    this.ContentsIdentityComparer = part.IdentityComparer;
                    break;
                case SetKind.Set:
                    break;
                default:
                    throw new ArgumentOutOfRangeException(paramName: nameof(parts), message: "Unknown kind.");
            }
        }
    }

    /// <summary>The parts of the edit, in the sequence of the edits.</summary>
    internal IReadOnlyList<SetPart<TIdentity, TState>> Parts { get; }

    /// <summary>
    ///     The full content that the edit sets, or null. Each key in the store that
    ///     this does not name goes out of the collection.
    /// </summary>
    internal IReadOnlyCollection<Item<TIdentity, TState>>? Contents { get; }

    /// <summary>The comparer of the identities of <see cref="Contents" />, or null.</summary>
    internal IEqualityComparer<TIdentity>? ContentsIdentityComparer { get; }

    /// <inheritdoc />
    public int Count { get; }

    /// <inheritdoc />
    public IEnumerator<Item<TIdentity, TState>> GetEnumerator()
    {
        // ReSharper disable once LoopCanBeConvertedToQuery - A query makes an enumerator and a delegate for each part, and the iterator already makes one enumerator.
        foreach (SetPart<TIdentity, TState> part in this.Parts)
        {
            if (part.Kind != SetKind.Add)
            {
                continue;
            }

            foreach (Item<TIdentity, TState> item in part.Items)
            {
                yield return item;
            }
        }
    }

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();

    /// <summary>The adds of an edit with one part.</summary>
    /// <param name="items">The items of the part.</param>
    /// <param name="kind">The type of the part.</param>
    /// <param name="identityComparer">
    ///     The comparer that finds the same identity, or null for the comparer of
    ///     the store.
    /// </param>
    /// <returns>The adds of the edit.</returns>
    internal static SetItems<TIdentity, TState> Of(
        IReadOnlyCollection<Item<TIdentity, TState>> items,
        SetKind kind,
        IEqualityComparer<TIdentity>? identityComparer) =>
        new([new SetPart<TIdentity, TState>(items: items, kind: kind, identityComparer: identityComparer)]);

    /// <summary>
    ///     The adds of two edits of one transaction, of which one or two have sets.
    /// </summary>
    /// <param name="first">The adds of the first edit.</param>
    /// <param name="second">The adds of the second edit.</param>
    /// <returns>The parts of the two edits, in their sequence.</returns>
    /// <exception cref="InvalidOperationException">Each edit is a SetContents.</exception>
    internal static SetItems<TIdentity, TState> Combine(
        IReadOnlyCollection<Item<TIdentity, TState>> first,
        IReadOnlyCollection<Item<TIdentity, TState>> second)
    {
        List<SetPart<TIdentity, TState>> parts = [];
        AddParts(parts: parts, adds: first);
        AddParts(parts: parts, adds: second);

        return new SetItems<TIdentity, TState>(parts);
    }

    private static void AddParts(List<SetPart<TIdentity, TState>> parts, IReadOnlyCollection<Item<TIdentity, TState>> adds)
    {
        if (adds is SetItems<TIdentity, TState> setItems)
        {
            parts.AddRange(setItems.Parts);
        }
        else if (adds.Count > 0)
        {
            parts.Add(new SetPart<TIdentity, TState>(items: adds, kind: SetKind.Add, identityComparer: null));
        }
    }
}
