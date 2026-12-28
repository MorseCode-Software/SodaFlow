using System;
using System.Collections.Generic;
using System.Linq;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using JetBrains.Annotations;
using SodaFlow.Collections;
using SodaFlow.Functional;

namespace SodaFlow.Benchmarks;

/// <summary>
///     What one edit costs below an operator that makes a collection from the items
///     of a different one: <c>MapStates</c>, a fold for each group, a view for each
///     group, <c>LeftJoin</c>, and <c>Union</c>.
/// </summary>
/// <remarks>
///     <para>
///         The first arm is the edit with no operator. Each other arm includes that
///         cost.
///     </para>
///     <para>
///         <see cref="GroupCount" /> is the number of groups, and also the number of
///         items on the right side of the join. An edit of an item must cost about the
///         same at each count, because an operator moves only the groups of that item.
///         The arm with a filter for each group is the shape that a user writes with no
///         <c>GroupBy</c>, and it grows with the count.
///     </para>
///     <para>
///         An edit of the right side of the join makes a new state for each item that
///         names it. Thus, that arm costs less at more groups.
///     </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net472)]
[SimpleJob(RuntimeMoniker.Net10_0)]
// Not sealed, and not private to this file: BenchmarkDotNet derives from this and finds it by
// reflection. See BindableValueBenchmarks.
// ReSharper disable once ClassCanBeSealed.Global
// ReSharper disable once MemberCanBeFileLocal
public class DerivedCollectionBenchmarks
{
    private const int ItemCount = 10_000;

    private Shape filterForEachGroup = Shape.Empty;
    private Shape foldOfTheGroups = Shape.Empty;
    private Shape join = Shape.Empty;
    private Shape mappedStates = Shape.Empty;
    private Shape source = Shape.Empty;
    private Shape union = Shape.Empty;
    private Shape viewForEachGroup = Shape.Empty;

    /// <summary>The number of groups, with the same number of items in each one.</summary>
    [Params(1, 100, 1_000)]
    public int GroupCount { get; [UsedImplicitly] set; }

    /// <summary>
    ///     Builds each arm over a collection of its own, and refuses to run unless the
    ///     fold, the views, and the filters agree after an edit.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        int groupCount = this.GroupCount;

        this.source = Shape.Create(groupCount: groupCount, build: static (_, _) => []);

        this.mappedStates =
            Shape.Create(
                groupCount: groupCount,
                build: static (collection, _) => [Listen(collection.MapStates(static (_, state) => state.Score))]);

        this.foldOfTheGroups =
            Shape.Create(
                groupCount: groupCount,
                build: static (collection, _) => [Listen(FoldGroups(collection))]);

        this.viewForEachGroup =
            Shape.Create(
                groupCount: groupCount,
                build: (collection, _) =>
                {
                    CollectionGroups<string, int, ItemIdentity, ItemState> groups = collection.GroupBy(GroupOf);

                    return
                    [
                        .. Enumerable.Range(start: 0, count: groupCount)
                            .Select(group => ListenToKeys(groups.Group(Shape.NameOf(group))))
                    ];
                });

        this.filterForEachGroup =
            Shape.Create(
                groupCount: groupCount,
                build: (collection, _) =>
                [
                    .. Enumerable.Range(start: 0, count: groupCount)
                        .Select(Shape.NameOf)
                        .Select(name => ListenToKeys(collection.Filter((_, state) => state.Name == name)))
                ]);

        this.join =
            Shape.Create(
                groupCount: groupCount,
                build: static (collection, factors) =>
                [
                    Listen(
                        collection.LeftJoin(
                            other: factors,
                            otherKeySelector: GroupOf,
                            f: static (_, state, factor) =>
                                state.Score * factor.Match(onSome: static item => item.State, onNone: static () => 0)))
                ]);

        this.union =
            Shape.Create(
                groupCount: groupCount,
                build: static (collection, _) =>
                    [Listen(collection.Union(other: collection, coalesce: static (first, _) => first))]);

        this.CheckTheGroups();
    }

    /// <summary>The edit with no operator.</summary>
    [Benchmark(Description = "an edit, no operator", Baseline = true)]
    public void EditTheSource() => this.source.Edit();

    /// <summary>The edit below a map of the states.</summary>
    [Benchmark(Description = "an edit, MapStates")]
    public void EditMappedStates() => this.mappedStates.Edit();

    /// <summary>The edit below one fold of all the groups.</summary>
    [Benchmark(Description = "an edit, a fold of the groups")]
    public void EditTheFoldOfTheGroups() => this.foldOfTheGroups.Edit();

    /// <summary>The edit below a view of each group.</summary>
    [Benchmark(Description = "an edit, a view for each group")]
    public void EditTheViewsOfTheGroups() => this.viewForEachGroup.Edit();

    /// <summary>The edit below a filter for each group.</summary>
    [Benchmark(Description = "an edit, a filter for each group")]
    public void EditTheFiltersOfTheGroups() => this.filterForEachGroup.Edit();

    /// <summary>The edit of an item of the left side of a join.</summary>
    [Benchmark(Description = "an edit, LeftJoin")]
    public void EditTheJoin() => this.join.Edit();

    /// <summary>The edit of an item of the right side of a join.</summary>
    [Benchmark(Description = "an edit of the other side, LeftJoin")]
    public void EditTheOtherSideOfTheJoin() => this.join.EditTheFactor();

    /// <summary>The edit of a key that the two sides of a union have.</summary>
    [Benchmark(Description = "an edit, Union")]
    public void EditTheUnion() => this.union.Edit();

    private static ReactiveCollection<string, string, int> FoldGroups(
        ReactiveCollection<int, ItemIdentity, ItemState> collection) =>
        collection
            .GroupBy(GroupOf)
            .UnorderedFold(
                select: static (_, state) => state.Score,
                zero: 0,
                add: static (a, b) => a + b,
                subtract: static (a, b) => a - b);

    private static string GroupOf(ItemIdentity identity, ItemState state) => state.Name;

    private static IListener Listen<TKey, TIdentity, TState>(ReactiveCollection<TKey, TIdentity, TState> collection)
        where TKey : notnull
        where TIdentity : notnull =>
        collection.ItemChangesStream.Listen(static _ => { });

    private static IListener ListenToKeys(ReactiveCollection<int, ItemIdentity, ItemState> collection) =>
        collection.KeyChangesStream.Listen(static _ => { });

    private void CheckTheGroups()
    {
        Shape shape = Shape.Create(groupCount: this.GroupCount, build: static (_, _) => []);
        ReactiveCollection<string, string, int> totals = FoldGroups(shape.Collection);

        ReactiveCollection<int, ItemIdentity, ItemState> members =
            shape.Collection.GroupBy(GroupOf).Group(Shape.NameOf(0));

        ReactiveCollection<int, ItemIdentity, ItemState> filtered =
            shape.Collection.Filter(static (_, state) => state.Name == Shape.NameOf(0));

        using IListener totalsListener = Listen(totals);
        using IListener membersListener = Listen(members);
        using IListener filteredListener = Listen(filtered);
        shape.Edit();

        int expected = filtered.SnapshotCell.Sample().States.Pairs.Sum(static pair => pair.Value.Score);
        int total = totals.StateCell(Shape.NameOf(0)).Sample().ValueOr(-1);

        if (total != expected || !members.KeysCell.Sample().SequenceEqual(filtered.KeysCell.Sample()))
        {
            throw new InvalidOperationException(
                $"The fold gives {total} for the first group, and the filter gives {expected}, or the two views "
                + "differ. A compare of their times would then compare different work.");
        }
    }

    /// <summary>One collection, its edits, and the listeners of one arm.</summary>
    private sealed class Shape
    {
        private readonly StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink;
        private readonly StreamSink<CollectionEdit<string, string, int>> factorEditsStreamSink;

        // ReSharper disable once NotAccessedField.Local - The field keeps the listeners alive.
        private readonly IReadOnlyList<IListener> listeners;

        private int editCount;

        private Shape(
            ReactiveCollection<int, ItemIdentity, ItemState> collection,
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink,
            StreamSink<CollectionEdit<string, string, int>> factorEditsStreamSink,
            IReadOnlyList<IListener> listeners)
        {
            this.Collection = collection;
            this.editsStreamSink = editsStreamSink;
            this.factorEditsStreamSink = factorEditsStreamSink;
            this.listeners = listeners;
        }

        /// <summary>The value of each field before the setup, thus no field is nullable.</summary>
        internal static Shape Empty { get; } = Create(groupCount: 1, build: static (_, _) => []);

        internal ReactiveCollection<int, ItemIdentity, ItemState> Collection { get; }

        internal static Shape Create(
            int groupCount,
            Func<
                ReactiveCollection<int, ItemIdentity, ItemState>,
                ReactiveCollection<string, string, int>,
                IReadOnlyList<IListener>> build)
        {
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
                Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

            StreamSink<CollectionEdit<string, string, int>> factorEditsStreamSink =
                Stream.CreateSink<CollectionEdit<string, string, int>>();

            ReactiveCollection<int, ItemIdentity, ItemState> collection =
                ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                    keySelector: static identity => identity.Number,
                    initialItems: Enumerable.Range(start: 0, count: ItemCount)
                        .Select(number =>
                            new Item<ItemIdentity, ItemState>(
                                identity: new ItemIdentity(number: number, code: "C"),
                                state: new ItemState(
                                    name: NameOf(number % groupCount),
                                    score: number,
                                    isFrozen: false))),
                    editStreams: editsStreamSink);

            ReactiveCollection<string, string, int> factors =
                ReactiveCollection<string, string, int>.Create(
                    keySelector: static name => name,
                    initialItems: Enumerable.Range(start: 0, count: groupCount)
                        .Select(static group => new Item<string, int>(identity: NameOf(group), state: 1)),
                    editStreams: factorEditsStreamSink);

            return new Shape(
                collection: collection,
                editsStreamSink: editsStreamSink,
                factorEditsStreamSink: factorEditsStreamSink,
                listeners:
                [
                    Listen(collection), Listen(factors), .. build(arg1: collection, arg2: factors)
                ]);
        }

        internal static string NameOf(int group) => $"G{group}";

        // The score goes up by one and down by one, thus the totals stay small.
        internal void Edit()
        {
            int change = (this.editCount++ & 1) == 0 ? 1 : -1;

            this.editsStreamSink.Send(
                CollectionEdit<int, ItemIdentity, ItemState>.Update(
                    key: 0,
                    transform: state =>
                        new ItemState(name: state.Name, score: state.Score + change, isFrozen: state.IsFrozen)));
        }

        internal void EditTheFactor()
        {
            int change = (this.editCount++ & 1) == 0 ? 1 : -1;

            this.factorEditsStreamSink.Send(
                CollectionEdit<string, string, int>.Update(key: NameOf(0), transform: factor => factor + change));
        }
    }
}
