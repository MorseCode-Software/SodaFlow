using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

/// <summary>
///     Covers <c>OrElseStreams</c> and <c>MergeStreams</c> on plain cells: a cell of
///     an interface, of a list class, of an immutable list, and of a hash set. It
///     also checks each method against the idiom that it replaces, on random steps.
/// </summary>
public sealed class OrElseStreamsAndMergeStreamsTests
{
    [Test]
    public async Task OrElseStreamsOnACellOfAReadOnlyListGivesTheFirstFiringOfTheEarliestItem()
    {
        StreamSink<string> a = Stream.CreateSink<string>();
        StreamSink<string> b = Stream.CreateSink<string>();
        StreamSink<string> c = Stream.CreateSink<string>();
        CellSink<IReadOnlyList<Item>> items = Cell.CreateSink<IReadOnlyList<Item>>([new Item(a), new Item(b), new Item(c)]);
        List<string> seen = [];
        using IListener listener = items.OrElseStreams(static item => item.Events).Listen(seen.Add);

        Transaction.RunVoid(() =>
        {
            c.Send("c");
            b.Send("b");
        });

        a.Send("a");

        await Assert.That(seen).IsEquivalentTo(expected: ["b", "a"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task OrElseStreamsTakesACellOfAListClassAndOfAnImmutableList()
    {
        StreamSink<string> a = Stream.CreateSink<string>();
        StreamSink<string> b = Stream.CreateSink<string>();
        CellSink<List<Item>> list = Cell.CreateSink<List<Item>>([new Item(a), new Item(b)]);
        CellSink<ImmutableList<Item>> immutable = Cell.CreateSink(ImmutableList.Create(new Item(b), new Item(a)));
        List<string> fromTheList = [];
        List<string> fromTheImmutableList = [];
        using IListener listListener = list.OrElseStreams(static item => item.Events).Listen(fromTheList.Add);

        using IListener immutableListener =
            immutable.OrElseStreams(static item => item.Events).Listen(fromTheImmutableList.Add);

        Transaction.RunVoid(() =>
        {
            a.Send("a");
            b.Send("b");
        });

        await Assert.That(fromTheList).IsEquivalentTo(expected: ["a"], ordering: CollectionOrdering.Matching);
        await Assert.That(fromTheImmutableList).IsEquivalentTo(expected: ["b"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task MergeStreamsGivesEachFiringOfTheTransactionInTheOrderOfTheItems()
    {
        StreamSink<string> a = Stream.CreateSink<string>();
        StreamSink<string> b = Stream.CreateSink<string>();
        StreamSink<string> c = Stream.CreateSink<string>();

        CellSink<IReadOnlyCollection<Item>> items =
            Cell.CreateSink<IReadOnlyCollection<Item>>([new Item(a), new Item(b), new Item(c)]);

        List<string> seen = [];
        using IListener listener = items.MergeStreams(static item => item.Events).Listen(values => seen.Add(Joined(values)));

        Transaction.RunVoid(() =>
        {
            c.Send("c");
            a.Send("a");
        });

        b.Send("b");

        await Assert.That(seen).IsEquivalentTo(expected: ["a|c", "b"], ordering: CollectionOrdering.Matching);
    }

    // Each listener gets the same collection. Thus, it is read-only: not an array, and not a list
    // or a collection that a cast can change.
    [Test]
    public async Task MergeStreamsSendsACollectionThatACastCannotChange()
    {
        StreamSink<string> a = Stream.CreateSink<string>();
        CellSink<IReadOnlyCollection<Item>> items = Cell.CreateSink<IReadOnlyCollection<Item>>([new Item(a)]);
        List<IReadOnlyCollection<string>> sent = [];
        using IListener listener = items.MergeStreams(static item => item.Events).Listen(sent.Add);

        a.Send("a");

        await Assert.That(sent.Count).IsEqualTo(1);
        await Assert.That(sent[0] is string[]).IsFalse();
        await Assert.That(sent[0] is ICollection<string>).IsFalse();
        await Assert.That(sent[0] is IList<string>).IsFalse();
        await Assert.That(sent[0]).IsEquivalentTo(expected: ["a"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task MergeStreamsTakesACellOfAnImmutableListAndOfAHashSet()
    {
        StreamSink<string> a = Stream.CreateSink<string>();
        StreamSink<string> b = Stream.CreateSink<string>();
        CellSink<ImmutableList<Item>> immutable = Cell.CreateSink(ImmutableList.Create(new Item(b), new Item(a)));
        CellSink<HashSet<Item>> set = Cell.CreateSink<HashSet<Item>>([new Item(a)]);
        List<string> fromTheImmutableList = [];
        List<string> fromTheSet = [];

        using IListener immutableListener =
            immutable.MergeStreams(static item => item.Events).Listen(values => fromTheImmutableList.Add(Joined(values)));

        using IListener setListener =
            set.MergeStreams(static item => item.Events).Listen(values => fromTheSet.Add(Joined(values)));

        Transaction.RunVoid(() =>
        {
            a.Send("a");
            b.Send("b");
        });

        set.Send([new Item(b)]);
        a.Send("a after it left");
        b.Send("b");

        await Assert.That(fromTheImmutableList)
            .IsEquivalentTo(expected: ["b|a", "a after it left", "b"], ordering: CollectionOrdering.Matching);

        await Assert.That(fromTheSet).IsEquivalentTo(expected: ["a", "b"], ordering: CollectionOrdering.Matching);
    }

    // Each new list holds new objects. The merge keys its links by stream. Thus, a stream that a new
    // object gives again keeps its link. Its firing in the transaction of the change comes out.
    [Test]
    public async Task ANewListOfNewObjectsKeepsTheLinkOfEachStreamThatStays()
    {
        StreamSink<string> a = Stream.CreateSink<string>();
        StreamSink<string> b = Stream.CreateSink<string>();
        CellSink<IReadOnlyList<Item>> items = Cell.CreateSink<IReadOnlyList<Item>>([new Item(a), new Item(b)]);
        List<string> first = [];
        List<string> all = [];
        using IListener firstListener = items.OrElseStreams(static item => item.Events).Listen(first.Add);

        using IListener allListener =
            items.MergeStreams(static item => item.Events).Listen(values => all.Add(Joined(values)));

        Transaction.RunVoid(() =>
        {
            items.Send([new Item(b), new Item(a)]);
            a.Send("a");
            b.Send("b");
        });

        Transaction.RunVoid(() =>
        {
            a.Send("a again");
            b.Send("b again");
        });

        await Assert.That(first).IsEquivalentTo(expected: ["a", "b again"], ordering: CollectionOrdering.Matching);

        await Assert.That(all)
            .IsEquivalentTo(expected: ["a|b", "b again|a again"], ordering: CollectionOrdering.Matching);

        await Assert.That(LinkCount(a)).IsEqualTo(2);
        await Assert.That(LinkCount(b)).IsEqualTo(2);
    }

    // Two items give one stream. Each merge links it one time, and gives its firing one time.
    [Test]
    public async Task AStreamThatTwoItemsShareGivesOneValueAndStaysLinkedOnce()
    {
        StreamSink<string> shared = Stream.CreateSink<string>();
        StreamSink<string> other = Stream.CreateSink<string>();

        CellSink<IReadOnlyList<Item>> items =
            Cell.CreateSink<IReadOnlyList<Item>>([new Item(shared), new Item(other), new Item(shared)]);

        List<string> first = [];
        List<string> all = [];
        using IListener firstListener = items.OrElseStreams(static item => item.Events).Listen(first.Add);

        using IListener allListener =
            items.MergeStreams(static item => item.Events).Listen(values => all.Add(Joined(values)));

        Transaction.RunVoid(() =>
        {
            shared.Send("shared");
            other.Send("other");
        });

        await Assert.That(LinkCount(shared)).IsEqualTo(2);

        // The first item leaves, and the third stays. Thus, the stream keeps its link at its new
        // position, after the other stream.
        items.Send([new Item(other), new Item(shared)]);

        Transaction.RunVoid(() =>
        {
            shared.Send("shared again");
            other.Send("other again");
        });

        await Assert.That(first).IsEquivalentTo(expected: ["shared", "other again"], ordering: CollectionOrdering.Matching);

        await Assert.That(all)
            .IsEquivalentTo(
                expected: ["shared|other", "other again|shared again"],
                ordering: CollectionOrdering.Matching);

        await Assert.That(LinkCount(shared)).IsEqualTo(2);
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task OrElseStreamsGivesWhatTheSwitchOfAnOrElseGives(int seed) =>
        await CompareWithTheIdiom(
            seed: seed,
            merge: static items => items.OrElseStreams(static item => item.Events),
            idiom: static items => items
                .Map(static list => list.Select(static item => item.Events).OrElse())
                .SwitchS());

    // The idiom maps each stream to a collection of one value, and merges with a concatenation. Two
    // items that give one stream give it one time, thus the idiom takes each stream one time.
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task MergeStreamsGivesWhatTheSwitchOfAMergeWithAConcatenationGives(int seed) =>
        await CompareWithTheIdiom(
            seed: seed,
            merge: static items => items.MergeStreams(static item => item.Events).Map(Joined),
            idiom: static items => items
                .Map(static list => list
                    .Select(static item => item.Events)
                    .Distinct()
                    .Select(static events => events.Map(static IReadOnlyCollection<string> (value) => [value]))
                    .Merge(static IReadOnlyCollection<string> (left, right) => [.. left, .. right]))
                .SwitchS()
                .Map(Joined));

    // Each step is one transaction. It can send a new list of new objects, in a random order, with
    // a stream that two objects share. It fires each stream one time at most, before or after the
    // new list.
    private static async Task CompareWithTheIdiom(
        int seed,
        Func<Cell<IReadOnlyList<Item>>, Stream<string>> merge,
        Func<Cell<IReadOnlyList<Item>>, Stream<string>> idiom)
    {
        Random random = new(seed);
        StreamSink<string>[] sinks = [.. Enumerable.Range(start: 0, count: 8).Select(static _ => Stream.CreateSink<string>())];
        CellSink<IReadOnlyList<Item>> items = Cell.CreateSink<IReadOnlyList<Item>>([.. sinks.Select(static sink => new Item(sink))]);
        List<string> merged = [];
        List<string> expected = [];
        using IListener mergeListener = merge(items).Listen(merged.Add);
        using IListener idiomListener = idiom(items).Listen(expected.Add);

        for (int step = 0; step < 400; step++)
        {
            List<Action> actions = [];

            if (random.Next(3) == 0)
            {
                Item[] list =
                [
                    .. Enumerable.Range(start: 0, count: random.Next(10))
                        .Select(_ => new Item(sinks[random.Next(sinks.Length)]))
                ];

                actions.Add(() => items.Send(list));
            }

            foreach (int index in Enumerable.Range(start: 0, count: sinks.Length).Where(_ => random.Next(3) == 0))
            {
                string value = $"{step}:{index}";
                actions.Insert(index: random.Next(actions.Count + 1), item: () => sinks[index].Send(value));
            }

            Transaction.RunVoid(() =>
            {
                foreach (Action action in actions)
                {
                    action();
                }
            });
        }

        await Assert.That(merged.Count).IsGreaterThan(100);
        await Assert.That(merged).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    private static string Joined(IReadOnlyCollection<string> values) => string.Join(separator: "|", values: values);

    // The count of the links into the node of a stream.
    private static int LinkCount<T>(Stream<T> stream)
    {
        object node =
            typeof(Stream<T>)
                .GetField(name: "Node", bindingAttr: BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(stream)
            ?? throw new InvalidOperationException("The stream has no field with the name Node.");

        object targets =
            node.GetType()
                .GetMethod(name: "GetListenersCopy", bindingAttr: BindingFlags.Instance | BindingFlags.NonPublic)
                ?.Invoke(obj: node, parameters: null)
            ?? throw new InvalidOperationException("The node has no method with the name GetListenersCopy.");

        return targets.GetType()
                .GetProperty(name: "Count", bindingAttr: BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(targets) is int count
            ? count
            : throw new InvalidOperationException("The targets have no Count.");
    }

    // A class, thus two objects with one stream are two different items.
    private sealed class Item(Stream<string> events)
    {
        internal Stream<string> Events { get; } = events;
    }
}
