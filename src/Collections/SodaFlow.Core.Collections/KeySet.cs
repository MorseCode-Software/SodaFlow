using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace SodaFlow.Collections;

/// <summary>
///     One key or more, which no code changes. One key needs no set. In a join of
///     one to one, each right key has one left key. A set for each one then costs as
///     much memory as the states of the join.
/// </summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
internal readonly struct KeySet<TKey>
    where TKey : notnull
{
    /// <summary>The two keys or more, or null when <see cref="one" /> is the one key.</summary>
    private readonly ImmutableHashSet<TKey>? many;

    private readonly TKey one;

    private KeySet(TKey one, ImmutableHashSet<TKey>? many)
    {
        this.one = one;
        this.many = many;
    }

    internal IEnumerable<TKey> Keys => (IEnumerable<TKey>?)this.many ?? [this.one];

    /// <summary>The keys of a list that has one key or more, and no key two times.</summary>
    internal static KeySet<TKey> Create(List<TKey> keys, IEqualityComparer<TKey> keyEqualityComparer) =>
        new(
            one: keys[0],
            many: keys.Count == 1
                ? null
                : ImmutableHashSet.CreateRange(equalityComparer: keyEqualityComparer, items: keys));

    internal static KeySet<TKey> Of(TKey key) => new(one: key, many: null);

    /// <summary>These keys and a key that is not one of them.</summary>
    internal KeySet<TKey> Add(TKey key, IEqualityComparer<TKey> keyEqualityComparer) =>
        new(
            one: this.one,
            many: this.many?.Add(key) ?? ImmutableHashSet.Create(equalityComparer: keyEqualityComparer, this.one, key));

    internal bool Contains(TKey key, IEqualityComparer<TKey> keyEqualityComparer) =>
        this.many?.Contains(key) ?? keyEqualityComparer.Equals(x: this.one, y: key);

    /// <summary>These keys with no <paramref name="key" />, or nothing when it is the one key.</summary>
    /// <param name="key">One of these keys.</param>
    internal MaybeInternal<KeySet<TKey>> Remove(TKey key)
    {
        if (this.many is null)
        {
            return MaybeInternal<KeySet<TKey>>.None;
        }

        ImmutableHashSet<TKey> rest = this.many.Remove(key);
        TKey first = rest.First();

        return MaybeInternal.Some(new KeySet<TKey>(one: first, many: rest.Count == 1 ? null : rest));
    }
}
