using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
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

    // The new list holds a stream that depends on the output, thus its link throws. The cell then
    // keeps the list from before, and the merge keeps its links and their order.
    [Test]
    public async Task OrElseStreamsKeepsTheListThatTheCellKeepsWhenALinkThrows() =>
        await KeepTheListThatTheCellKeeps(
            merge: static (items, selector) => items.OrElseStreams(selector),
            idiom: static (items, selector) => items.Map(list => list.Select(selector).OrElse()).SwitchS(),
            expected: ["a1", "a3", "c4"]);

    [Test]
    public async Task MergeStreamsKeepsTheListThatTheCellKeepsWhenALinkThrows() =>
        await KeepTheListThatTheCellKeeps(
            merge: static (items, selector) => items.MergeStreams(selector).Map(Joined),
            idiom: static (items, selector) => items
                .Map(list => list
                    .Select(selector)
                    .Distinct()
                    .Select(static events => events.Map(static IReadOnlyCollection<string> (value) => [value]))
                    .Merge(static IReadOnlyCollection<string> (left, right) => [.. left, .. right]))
                .SwitchS()
                .Map(Joined),
            expected: ["a1|b1", "a3", "c4|b4"]);

    // The output links again, and the list of the cell holds the cycle. Thus, the selection of that
    // link throws. Each link of that selection goes, and the next list links as usual.
    [Test]
    public async Task ALinkAgainThatThrowsRemovesEachLinkOfItsSelection()
    {
        StreamSink<string> a = Stream.CreateSink<string>();
        StreamSink<string> b = Stream.CreateSink<string>();
        Dictionary<string, Stream<string>> streams = new() { ["a"] = a, ["b"] = b };
        CellSink<IReadOnlyList<string>> items = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        Stream<string> mergedStream = items.OrElseStreams(key => streams[key]);
        streams["cycle"] = mergedStream.Filter(static _ => false);
        List<string> merged = [];

        using (mergedStream.Listen(merged.Add))
        {
            a.Send("a1");
        }

        // A firing with no listener unlinks the output. Thus, it takes the next list with no link.
        a.Send("no listener");
        items.Send(["a", "cycle", "b"]);

        await Assert.That(() => mergedStream.Listen(merged.Add)).Throws<DependencyCycleException>();
        await Assert.That(LinkCount(a)).IsEqualTo(0);

        items.Send(["b", "a"]);

        using (mergedStream.Listen(merged.Add))
        {
            Transaction.RunVoid(() =>
            {
                a.Send("a2");
                b.Send("b2");
            });

            await Assert.That(LinkCount(a)).IsEqualTo(1);
        }

        await Assert.That(merged).IsEquivalentTo(expected: ["a1", "b2"], ordering: CollectionOrdering.Matching);
    }

    // The merge keeps the previous list until its transaction closes, for an undo. After that, it
    // keeps no stream that left. Thus, the garbage collector can free a stream that left.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TheMergeKeepsNoStreamThatLeftTheList(bool mergeStreams)
    {
        StreamSink<string> a = Stream.CreateSink<string>();
        CellSink<IReadOnlyList<Item>> items = Cell.CreateSink<IReadOnlyList<Item>>([new Item(a)]);
        Stream<string> mergedStream = Merged(items: items, mergeStreams: mergeStreams);
        List<string> merged = [];
        using IListener listener = mergedStream.Listen(merged.Add);

        WeakReference left = AddAndRemove(items: items, stays: a);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        await Assert.That(left.IsAlive).IsFalse();

        a.Send("a");

        await Assert.That(merged).IsEquivalentTo(expected: ["a"], ordering: CollectionOrdering.Matching);
    }

    // In a method of its own, so that no local of the test keeps the stream that leaves.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference AddAndRemove(CellSink<IReadOnlyList<Item>> items, Stream<string> stays)
    {
        StreamSink<string> leaves = Stream.CreateSink<string>();
        items.Send([new Item(stays), new Item(leaves)]);
        items.Send([new Item(stays)]);

        return new WeakReference(leaves);
    }

    // The link of a second merge makes a cycle before the link of the new list runs. The discard of
    // the link action then clears the new list. Thus, the merge keeps no stream of it.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TheMergeKeepsNoStreamOfAListAfterAnEarlierLinkThatThrows(bool mergeStreams) =>
        await KeepNoStreamOfAFailedList(mergeStreams: mergeStreams, cycleFirst: true);

    // The merge links the new list, and the link of a second merge then makes a cycle. The undo
    // links the previous list again, and the last action of the merge then clears the new list.
    // Thus, the merge keeps no stream of the new list.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TheMergeKeepsNoStreamOfAListThatALaterLinkUndoes(bool mergeStreams) =>
        await KeepNoStreamOfAFailedList(mergeStreams: mergeStreams, cycleFirst: false);

    private static Stream<string> Merged(ICell<IReadOnlyList<Item>> items, bool mergeStreams) =>
        mergeStreams
            ? items.MergeStreams(static item => item.Events).Map(Joined)
            : items.OrElseStreams(static item => item.Events);

    // The link actions run in the sequence of the sends. Thus, cycleFirst sets which link comes
    // first.
    private static async Task KeepNoStreamOfAFailedList(bool mergeStreams, bool cycleFirst)
    {
        StreamSink<string> a = Stream.CreateSink<string>();
        CellSink<IReadOnlyList<Item>> items = Cell.CreateSink<IReadOnlyList<Item>>([new Item(a)]);
        Stream<string> mergedStream = Merged(items: items, mergeStreams: mergeStreams);
        StreamSink<string> b = Stream.CreateSink<string>();
        CellSink<IReadOnlyList<Stream<string>>> otherItems = Cell.CreateSink<IReadOnlyList<Stream<string>>>([b]);
        Stream<string> otherStream = otherItems.OrElseStreams(static stream => stream);
        List<string> merged = [];
        using IListener listener = mergedStream.Listen(merged.Add);
        using IListener otherListener = otherStream.Listen(static _ => { });

        (WeakReference failed, Exception? thrown) = SendWithACycle(
            items: items,
            stays: a,
            otherItems: otherItems,
            otherStream: otherStream,
            cycleFirst: cycleFirst);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        await Assert.That(thrown).IsTypeOf<DependencyCycleException>();
        await Assert.That(failed.IsAlive).IsFalse();

        a.Send("a");

        await Assert.That(merged).IsEquivalentTo(expected: ["a"], ordering: CollectionOrdering.Matching);
    }

    // In a method of its own, so that no local of the test keeps the stream of the failed list.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Failed, Exception? Thrown) SendWithACycle(
        CellSink<IReadOnlyList<Item>> items,
        Stream<string> stays,
        CellSink<IReadOnlyList<Stream<string>>> otherItems,
        Stream<string> otherStream,
        bool cycleFirst)
    {
        StreamSink<string> failed = Stream.CreateSink<string>();

        try
        {
#pragma warning disable SF1002 // The cycle is the subject of this test.
            Transaction.RunVoid(() =>
            {
                if (cycleFirst)
                {
                    otherItems.Send([otherStream.Map(static value => value + "!")]);
                }

                items.Send([new Item(stays), new Item(failed)]);

                if (!cycleFirst)
                {
                    otherItems.Send([otherStream.Map(static value => value + "!")]);
                }
            });
#pragma warning restore SF1002 // The cycle is the subject of this test.
        }
        catch (DependencyCycleException e)
        {
            return (Failed: new WeakReference(failed), Thrown: e);
        }

        return (Failed: new WeakReference(failed), Thrown: null);
    }

    // The selector reads a dictionary. Thus, the stream of the cycle can come after the merge. It
    // never fires. Thus, a link that the failed listen leaves in a node gives nothing.
    private static async Task KeepTheListThatTheCellKeeps(
        Func<Cell<IReadOnlyList<string>>, Func<string, Stream<string>>, Stream<string>> merge,
        Func<Cell<IReadOnlyList<string>>, Func<string, Stream<string>>, Stream<string>> idiom,
        string[] expected)
    {
        StreamSink<string> a = Stream.CreateSink<string>();
        StreamSink<string> b = Stream.CreateSink<string>();
        StreamSink<string> c = Stream.CreateSink<string>();
        Dictionary<string, Stream<string>> streams = new() { ["a"] = a, ["b"] = b, ["c"] = c };
        CellSink<IReadOnlyList<string>> items = Cell.CreateSink<IReadOnlyList<string>>(["a", "b"]);
        Stream<string> mergedStream = merge(arg1: items, arg2: key => streams[key]);
        Stream<string> idiomStream = idiom(arg1: items, arg2: key => streams[key]);
        streams["cycle"] = mergedStream.Filter(static _ => false);
        List<string> merged = [];
        List<string> fromTheIdiom = [];
        using IListener mergeListener = mergedStream.Listen(merged.Add);
        using IListener idiomListener = idiomStream.Listen(fromTheIdiom.Add);

        await Assert.That(() => items.Send(["b", "cycle", "c"])).Throws<DependencyCycleException>();
        await Assert.That(items.Sample()).IsEquivalentTo(expected: ["a", "b"], ordering: CollectionOrdering.Matching);

        Transaction.RunVoid(() =>
        {
            b.Send("b1");
            a.Send("a1");
        });

        // The stream of the failed list gives nothing, and the stream that it did not hold stays.
        c.Send("c2");
        a.Send("a3");

        items.Send(["c", "b"]);

        Transaction.RunVoid(() =>
        {
            a.Send("a4");
            b.Send("b4");
            c.Send("c4");
        });

        await Assert.That(merged).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
        await Assert.That(fromTheIdiom).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
        await Assert.That(LinkCount(a)).IsEqualTo(0);
    }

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
