using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     A sort whose key comparer ranks two different keys equal, here a comparer
///     that ignores case over keys that the collection compares with their case.
///     The sort keeps each key, and puts the keys of a tie in the sequence of their
///     arrival, as LINQ <c>OrderBy</c> does.
/// </summary>
public sealed class SortTieTests
{
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

    /// <summary>A build of a sort by key keeps each key of a tie, in the sequence of the arrivals.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ABuildKeepsEachKeyOfATie(bool isDescending)
    {
        using Graph graph = new("b", "readme", "a", "README", "Readme", "c");
        ReactiveCollection<string, Document, int> sorted = graph.Root.SortByKey(keyComparer: IgnoreCase, isDescending: isDescending);

        await graph.AssertSortedByKey(view: sorted, isDescending: isDescending);
        await Assert.That(sorted.KeysCell.Sample().Count).IsEqualTo(6);
    }

    /// <summary>An add makes a tie with one key, and then with the two keys of that tie.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AnAddKeepsEachKeyOfATie(bool isDescending)
    {
        using Graph graph = new("readme", "a", "z");
        ReactiveCollection<string, Document, int> sorted = graph.Root.SortByKey(keyComparer: IgnoreCase, isDescending: isDescending);
        graph.Keep(sorted);

        graph.Add("README");
        await graph.AssertSortedByKey(view: sorted, isDescending: isDescending);

        graph.Add("Readme");
        await graph.AssertSortedByKey(view: sorted, isDescending: isDescending);
        await Assert.That(sorted.KeysCell.Sample().Count).IsEqualTo(5);
    }

    /// <summary>
    ///     A remove of one key of a tie leaves the others. Then an update and a remove
    ///     of each other key of the tie work.
    /// </summary>
    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    public async Task ARemoveOfEachKeyOfATieLeavesTheOthers(int first)
    {
        string[] tie = ["readme", "README", "Readme"];
        using Graph graph = new("a", tie[0], "z", tie[1], tie[2]);
        ReactiveCollection<string, Document, int> sorted = graph.Root.SortByKey(keyComparer: IgnoreCase, isDescending: false);
        graph.Keep(sorted);

        graph.Remove(tie[first]);
        await graph.AssertSortedByKey(view: sorted, isDescending: false);

        foreach (string key in tie.Where((_, index) => index != first))
        {
            graph.Resize(key: key, size: 99);
            await graph.AssertSortedByKey(view: sorted, isDescending: false);

            graph.Remove(key);
            await graph.AssertSortedByKey(view: sorted, isDescending: false);
        }

        await Assert.That(sorted.KeysCell.Sample().ToList()).IsEquivalentTo(expected: ["a", "z"], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A sort by size with a key comparer that ignores case. The three keys of a
    ///     tie start at three sizes, thus the sort starts with no tie. An update moves
    ///     a key into a run where a key ties with it, out of that run, and back. Each
    ///     step keeps the sequence of LINQ.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AnUpdateThatMovesAKeyOfATieKeepsEachKey(bool isDescending)
    {
        using Graph graph = new("readme", "a", "README", "b", "Readme");
        graph.Resize(key: "README", size: 2);
        graph.Resize(key: "Readme", size: 3);

        ReactiveCollection<string, Document, int> sorted =
            graph.Root.SortBy(selector: static (_, size) => size, sortComparer: Comparer<int>.Default, keyComparer: IgnoreCase, isDescending: isDescending);

        graph.Keep(sorted);

        // These updates make runs that hold ties and break them.
        (string Key, int Size)[] steps = [("README", 1), ("Readme", 1), ("README", 3), ("readme", 3), ("Readme", 2), ("README", 2)];

        foreach ((string key, int size) in steps)
        {
            graph.Resize(key: key, size: size);
            await graph.AssertSortedBySize(view: sorted, isDescending: isDescending);
        }
    }

    /// <summary>
    ///     A sort with an order cell that changes direction, which reads its set from
    ///     the end, and back. Each run of equal sizes holds a tie at one of its two
    ///     ends, where a read of a run puts its probes.
    /// </summary>
    [Test]
    public async Task AReversedOrderKeepsEachKeyOfATie()
    {
        using Graph graph = new("readme", "a", "README", "b", "B", "c");
        graph.Resize(key: "a", size: 2);
        graph.Resize(key: "c", size: 2);

        CellSink<KeyOrder<string, Document, int>> orderCellSink = Cell.CreateSink(BySize(isDescending: false));
        ReactiveCollection<string, Document, int> sorted = graph.Root.SortBy(orderCellSink);
        graph.Keep(sorted);

        foreach (bool isDescending in new[] { true, false, true })
        {
            orderCellSink.Send(BySize(isDescending));
            await graph.AssertSortedBySize(view: sorted, isDescending: isDescending);

            OrderedKeys<string, Document, int> keys = sorted.KeysCell.Sample();

            for (int index = 0; index < keys.Count; index++)
            {
                await Assert.That(keys.IndexOf(keys[index]).Match(onSome: static position => position, onNone: static () => -1)).IsEqualTo(index);
            }
        }

        graph.Add("Readme");
        await graph.AssertSortedBySize(view: sorted, isDescending: true);
        graph.Remove("readme");
        await graph.AssertSortedBySize(view: sorted, isDescending: true);
    }

    /// <summary>
    ///     A new predicate of a filter above the sort brings in a few keys. The sort
    ///     adds them to its set, and each one ties with a key of the set.
    /// </summary>
    [Test]
    public async Task ANewPredicateAboveTheSortKeepsEachKeyOfATie()
    {
        using Graph graph = new("a", "b", "readme", "c", "README", "d", "Readme", "e", "f");
        graph.Resize(key: "README", size: 5);
        graph.Resize(key: "Readme", size: 7);

        CellSink<int> thresholdCellSink = Cell.CreateSink(3);

        ReactiveCollection<string, Document, int> sorted =
            graph.Root.Filter(criteriaCell: thresholdCellSink, predicate: static (threshold, _, size) => size < threshold)
                .SortByKey(keyComparer: IgnoreCase, isDescending: false);

        graph.Keep(sorted);

        foreach (int threshold in (int[])[6, 10, 3, 10])
        {
            thresholdCellSink.Send(threshold);
            await graph.AssertSortedByKey(view: sorted, isDescending: false, keeps: size => size < threshold);
        }
    }

    /// <summary>
    ///     A new limit of a window above the sort brings in a few keys, as inserts or,
    ///     for a larger change, as a reset of the window. The sort adds them to the set
    ///     that it holds, and each one ties with a key of the set. The limits 5 and 7
    ///     give inserts, and the limits 3 and 9 give resets.
    /// </summary>
    [Test]
    public async Task ANewLimitAboveTheSortKeepsEachKeyOfATie()
    {
        using Graph graph = new("a", "b", "readme", "c", "README", "d", "Readme", "e", "f");
        CellSink<int> limitCellSink = Cell.CreateSink(3);

        ReactiveCollection<string, Document, int> sorted =
            graph.Root.Take(limitCellSink).SortByKey(keyComparer: IgnoreCase, isDescending: false);

        graph.Keep(sorted);

        foreach (int limit in (int[])[5, 7, 3, 9])
        {
            limitCellSink.Send(limit);

            await Assert.That(sorted.KeysCell.Sample().ToList())
                .IsEquivalentTo(
                    expected: graph.Arrivals().Take(limit).OrderBy(keySelector: static key => key, comparer: IgnoreCase),
                    ordering: CollectionOrdering.Matching);
        }
    }

    /// <summary>
    ///     One edit moves README into the run of readme, and takes readme out of the
    ///     filter above the sort. When the sort moves README first, readme is still
    ///     in its set, and the snapshot of the filter does not hold readme. Each
    ///     order of the two updates keeps each key that stays.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AKeyOfATieThatLeavesInTheSameEditDoesNotStopTheSort(bool movesFirst)
    {
        using Graph graph = new("readme", "README", "license");
        graph.Resize(key: "README", size: 2);

        ReactiveCollection<string, Document, int> sorted =
            graph.Root.Filter(static (_, size) => size != 7)
                .SortBy(selector: static (_, size) => size, sortComparer: Comparer<int>.Default, keyComparer: IgnoreCase, isDescending: false);

        graph.Keep(sorted);

        // A dictionary with no removal gives its pairs in the sequence of their adds.
        Dictionary<string, Func<int, int>> updates =
            movesFirst
                ? new Dictionary<string, Func<int, int>> { ["README"] = static _ => 1, ["readme"] = static _ => 7 }
                : new Dictionary<string, Func<int, int>> { ["readme"] = static _ => 7, ["README"] = static _ => 1 };

        graph.Send(new CollectionEdit<string, Document, int>(updates: updates, adds: [], removes: []));

        await Assert.That(sorted.KeysCell.Sample().ToList()).IsEquivalentTo(expected: ["license", "README"], ordering: CollectionOrdering.Matching);

        graph.Resize(key: "readme", size: 1);

        await Assert.That(sorted.KeysCell.Sample().ToList())
            .IsEquivalentTo(expected: ["license", "readme", "README"], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A filter and a window above the sort and below it. Each view keeps the keys
    ///     of each tie through adds, an update, and removes.
    /// </summary>
    [Test]
    public async Task AFilterAndAWindowAboveAndBelowTheSortKeepEachKeyOfATie()
    {
        using Graph graph = new("readme", "x", "README", "a", "Readme", "y");
        ReactiveCollection<string, Document, int> sorted = graph.Root.SortByKey(keyComparer: IgnoreCase, isDescending: false);

        ReactiveCollection<string, Document, int> filteredAbove =
            graph.Root.Filter(static (_, size) => size < 50).SortByKey(keyComparer: IgnoreCase, isDescending: false);

        ReactiveCollection<string, Document, int> filteredBelow = sorted.Filter(static (_, size) => size < 50);
        ReactiveCollection<string, Document, int> windowAbove = graph.Root.Take(5).SortByKey(keyComparer: IgnoreCase, isDescending: false);
        ReactiveCollection<string, Document, int> windowBelow = sorted.Take(4);
        graph.Keep(filteredAbove, filteredBelow, windowAbove, windowBelow);

        // A size of zero is an add, a size of -1 is a remove, and each other size is an update.
        (string Key, int Size)[] steps = [("ReadMe", 0), ("README", 60), ("README", 1), ("readme", -1), ("readme", 0)];

        foreach ((string key, int size) in steps)
        {
            switch (size)
            {
                case 0:
                    graph.Add(key);
                    break;
                case -1:
                    graph.Remove(key);
                    break;
                default:
                    graph.Resize(key: key, size: size);
                    break;
            }

            using (Assert.Multiple())
            {
                await graph.AssertSortedByKey(view: filteredAbove, isDescending: false, keeps: static size => size < 50);
                await graph.AssertSortedByKey(view: filteredBelow, isDescending: false, keeps: static size => size < 50);

                await Assert.That(windowBelow.KeysCell.Sample().ToList())
                    .IsEquivalentTo(expected: graph.ExpectedByKey(isDescending: false).Take(4), ordering: CollectionOrdering.Matching);

                await Assert.That(windowAbove.KeysCell.Sample().ToList())
                    .IsEquivalentTo(
                        expected: graph.Arrivals().Take(5).OrderBy(keySelector: static key => key, comparer: IgnoreCase),
                        ordering: CollectionOrdering.Matching);
            }
        }
    }

    private static KeyOrder<string, Document, int> BySize(bool isDescending) =>
        KeyOrder<string, Document, int>.By(
            selector: static (_, size) => size,
            sortComparer: Comparer<int>.Default,
            keyComparer: IgnoreCase,
            isDescending: isDescending);

    /// <summary>The identity of a document. The key is its name.</summary>
    private sealed record Document(string Name);

    /// <summary>
    ///     A collection of documents whose state is a size, with a key comparer that
    ///     tells case apart.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this graph holds, and the interface's summary does not.
    private sealed class Graph : IDisposable
    {
        private readonly StreamSink<CollectionEdit<string, Document, int>> editsStreamSink;

        private readonly List<IListener> listeners = [];

        internal Graph(params string[] names)
        {
            this.editsStreamSink = Stream.CreateSink<CollectionEdit<string, Document, int>>();

            this.Root =
                ReactiveCollection<string, Document, int>.Create(
                    keySelector: static document => document.Name,
                    keyEqualityComparer: StringComparer.Ordinal,
                    initialItems: [.. names.Select(static name => new Item<Document, int>(identity: new Document(name), state: 1))],
                    this.editsStreamSink);
        }

        internal ReactiveCollection<string, Document, int> Root { get; }

        public void Dispose()
        {
            foreach (IListener listener in this.listeners)
            {
                listener.Dispose();
            }
        }

        /// <summary>Listens to the keys of each view, thus each one is live.</summary>
        internal void Keep(params ReactiveCollection<string, Document, int>[] views)
        {
            foreach (ReactiveCollection<string, Document, int> view in views)
            {
                this.listeners.Add(view.KeysCell.Updates().Listen(static _ => { }));
            }
        }

        internal void Add(string name) =>
            this.editsStreamSink.Send(CollectionEdit<string, Document, int>.Add(new Item<Document, int>(identity: new Document(name), state: 1)));

        internal void Remove(string name) => this.editsStreamSink.Send(CollectionEdit<string, Document, int>.Remove(name));

        internal void Send(CollectionEdit<string, Document, int> edit) => this.editsStreamSink.Send(edit);

        internal void Resize(string key, int size) =>
            this.editsStreamSink.Send(CollectionEdit<string, Document, int>.Update(key: key, transform: _ => size));

        /// <summary>The keys of the root, in the sequence of their arrival.</summary>
        internal List<string> Arrivals() => [.. this.Root.KeysCell.Sample()];

        /// <summary>The keys that LINQ gives for a sort by key, with ties in the sequence of the arrivals.</summary>
        internal IEnumerable<string> ExpectedByKey(bool isDescending, Func<int, bool>? keeps = null)
        {
            IEnumerable<string> kept = this.Kept(keeps);

            return isDescending
                ? kept.OrderByDescending(keySelector: static key => key, comparer: IgnoreCase)
                : kept.OrderBy(keySelector: static key => key, comparer: IgnoreCase);
        }

        internal async Task AssertSortedByKey(
            ReactiveCollection<string, Document, int> view,
            bool isDescending,
            Func<int, bool>? keeps = null) =>
            await AssertKeys(view: view, expected: this.ExpectedByKey(isDescending: isDescending, keeps: keeps));

        /// <summary>
        ///     The keys that LINQ gives for a sort by size, then by key with ties in the
        ///     sequence of the arrivals. The key level is ascending in each direction.
        /// </summary>
        internal async Task AssertSortedBySize(ReactiveCollection<string, Document, int> view, bool isDescending)
        {
            IOrderedEnumerable<string> bySize =
                isDescending
                    ? this.Kept(null).OrderByDescending(this.SizeOf)
                    : this.Kept(null).OrderBy(this.SizeOf);

            await AssertKeys(view: view, expected: bySize.ThenBy(keySelector: static key => key, comparer: IgnoreCase));
        }

        private static async Task AssertKeys(ReactiveCollection<string, Document, int> view, IEnumerable<string> expected)
        {
            OrderedKeys<string, Document, int> keys = view.KeysCell.Sample();
            List<string> expectedKeys = [.. expected];

            await Assert.That(keys.ToList()).IsEquivalentTo(expected: expectedKeys, ordering: CollectionOrdering.Matching);
            await Assert.That(keys.Count).IsEqualTo(expectedKeys.Count);

            foreach (string key in expectedKeys)
            {
                await Assert.That(keys.Contains(key)).IsTrue();
            }
        }

        private IEnumerable<string> Kept(Func<int, bool>? keeps) =>
            keeps is null ? this.Arrivals() : this.Arrivals().Where(key => keeps(this.SizeOf(key)));

        private int SizeOf(string key) =>
            this.Root.SnapshotCell.Sample().States.TryGetState(key: key, state: out int size)
                ? size
                : throw new InvalidOperationException($"The snapshot does not hold the key {key}.");
    }
}
