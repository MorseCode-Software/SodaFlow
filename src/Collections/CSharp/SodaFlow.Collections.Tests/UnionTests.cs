using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>The union of two collections, with a function for a key that the two have.</summary>
public sealed class UnionTests
{
    // Each function here gives the item for a key of the two sides in a different way: the first one, the second one, the
    // one with the higher score, the sum in the first identity, and the sum in a new identity.
    private static readonly IReadOnlyList<Func<Item<ItemIdentity, ItemState>, Item<ItemIdentity, ItemState>, Item<ItemIdentity, ItemState>>>
        Functions =
        [
            static (first, _) => first,
            static (_, second) => second,
            static (first, second) => second.State.Score > first.State.Score ? second : first,
            static (first, second) => new Item<ItemIdentity, ItemState>(identity: first.Identity, state: Add(first: first.State, second: second.State)),
            static (first, second) =>
                new Item<ItemIdentity, ItemState>(
                    identity: first.Identity with { Code = $"{first.Identity.Code} {second.Identity.Code}" },
                    state: Add(first: first.State, second: second.State))
        ];

    // The views of the union read its keys, its states, and its identities.
    [Test]
    public async Task EachUnionFollowsAModelOfItsTwoSides()
    {
        int failures =
            DerivedCollectionModel.Run(
                seeds: 12,
                prepare: static model =>
                {
                    StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
                        Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

                    // A transaction of the model that must fail adds the key 100. It is here also, thus the function runs.
                    ReactiveCollection<int, ItemIdentity, ItemState> other =
                        Create(editsStream: editsStreamSink, numbers: [6, 9, 14, 17, 20, 23, 100]);

                    model.MoreSends.Add(random =>
                    {
                        if (random.Next(2) == 0)
                        {
                            editsStreamSink.Send(NewEdit(random: random, collection: other));
                        }
                    });

                    return other;
                },
                build: static (model, other) =>
                {
                    List<Action> watches =
                    [
                        .. model.Sources.SelectMany(source =>
                            Functions.Select(coalesce =>
                                WatchUnion(model: model, source: source, other: other, coalesce: coalesce)))
                    ];

                    return () => watches.ForEach(static watch => watch());
                });

        await Assert.That(failures).IsGreaterThan(12);
    }

    [Test]
    public async Task TheFunctionRunsOnlyForAKeyOfTheTwoSidesThatAnEditNames()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> firstStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> secondStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        List<int> calls = [];

        ReactiveCollection<int, ItemIdentity, ItemState> union =
            Create(editsStream: firstStreamSink, numbers: [1, 2, 3])
                .Union(
                    other: Create(editsStream: secondStreamSink, numbers: [2, 3, 4]),
                    coalesce: (first, _) =>
                    {
                        calls.Add(first.Identity.Number);

                        return first;
                    });

        int changes = 0;
        using IListener listener = union.ItemChangesStream.Listen(_ => changes++);
        await Assert.That(string.Join(separator: ",", values: calls.OrderBy(static key => key))).IsEqualTo("2,3");
        calls.Clear();

        firstStreamSink.Send(TestUtil.Score(key: 1, score: 9));
        secondStreamSink.Send(TestUtil.Score(key: 4, score: 9));
        await Assert.That(calls).IsEmpty();
        await Assert.That(changes).IsEqualTo(2);

        // The function gives the first item, which did not change. Thus, the union has no change.
        secondStreamSink.Send(TestUtil.Score(key: 3, score: 9));
        await Assert.That(string.Join(separator: ",", values: calls)).IsEqualTo("3");
        await Assert.That(changes).IsEqualTo(2);
        calls.Clear();

        // One transaction that names the key on the two sides runs it one time.
        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(TestUtil.Score(key: 2, score: 5));
            secondStreamSink.Send(TestUtil.Score(key: 2, score: 6));
        });

        await Assert.That(string.Join(separator: ",", values: calls)).IsEqualTo("2");
        await Assert.That(changes).IsEqualTo(3);
        calls.Clear();

        // The same with two updates that change nothing, and thus with no change of the union.
        Transaction.RunVoid(() =>
        {
            secondStreamSink.Send(CollectionEdit<int, ItemIdentity, ItemState>.Update(key: 2, transform: static state => state));
            firstStreamSink.Send(CollectionEdit<int, ItemIdentity, ItemState>.Update(key: 2, transform: static state => state));
        });

        await Assert.That(string.Join(separator: ",", values: calls)).IsEqualTo("2");
        await Assert.That(changes).IsEqualTo(3);
        calls.Clear();

        // The key 3 has one side now.
        secondStreamSink.Send(TestUtil.Remove(3));
        await Assert.That(calls).IsEmpty();
        await Assert.That(changes).IsEqualTo(3);
    }

    // The page of 1 and 2 becomes the page of 2 and 3. The key 2 stays with the same item.
    [Test]
    public async Task APageTurnRunsTheFunctionOnlyForTheKeysThatEnter()
    {
        CellSink<int> offsetCellSink = Cell.CreateSink(0);
        List<int> calls = [];

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>(), numbers: [1, 2, 3]);

        ReactiveCollection<int, ItemIdentity, ItemState> union =
            collection
                .Slice(offsetCell: offsetCellSink, limitCell: Cell.Constant(2))
                .Union(
                    other: collection,
                    coalesce: (first, _) =>
                    {
                        calls.Add(first.Identity.Number);

                        return first;
                    });

        using IListener listener = union.KeysCell.Listen(static _ => { });
        calls.Clear();
        offsetCellSink.Send(1);

        await Assert.That(string.Join(separator: ",", values: calls)).IsEqualTo("3");
        await Assert.That(Keys(union)).IsEqualTo("1,2,3");
    }

    [Test]
    public async Task AKeyKeepsItsPositionWhileOneSideHasIt()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> firstStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> secondStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        // This function makes a new identity at each run.
        ReactiveCollection<int, ItemIdentity, ItemState> union =
            Create(editsStream: firstStreamSink, numbers: [5, 1])
                .Union(other: Create(editsStream: secondStreamSink, numbers: [1, 4, 2]), coalesce: Functions[4]);

        using IListener listener = union.KeysCell.Listen(static _ => { });
        await Assert.That(Keys(union)).IsEqualTo("5,1,4,2");

        firstStreamSink.Send(TestUtil.Score(key: 1, score: 8));
        await Assert.That(Keys(union)).IsEqualTo("5,1,4,2");

        // The key goes from the two sides to the second one, and to the two again.
        firstStreamSink.Send(TestUtil.Remove(1));
        firstStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 1, name: "a", score: 1), TestUtil.Item(number: 4, name: "a", score: 1)));
        await Assert.That(Keys(union)).IsEqualTo("5,1,4,2");

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(TestUtil.Remove(1));
            secondStreamSink.Send(TestUtil.Remove(1));
        });

        secondStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 1, name: "a", score: 1)));
        await Assert.That(Keys(union)).IsEqualTo("5,4,2,1");
    }

    // An operator over the union must see the new item of a key that keeps its arrival number.
    [Test]
    public async Task AnOperatorOverAViewOfTheUnionGetsTheNewIdentityOfAKeyThatStays()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<int> limitCellSink = Cell.CreateSink(5);

        ReactiveCollection<int, ItemIdentity, int> scores =
            Create(editsStream: editsStreamSink, numbers: [1])
                .Union(
                    other: Create(editsStream: Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>(), numbers: [1]),
                    coalesce: static (first, second) => first.State.Score > 5 ? first : second)
                .Take(limitCellSink)
                .MapStates(static (_, state) => state.Score);

        using IListener listener = scores.SnapshotCell.Listen(static _ => { });

        Transaction.RunVoid(() =>
        {
            limitCellSink.Send(6);

            editsStreamSink.Send(
                TestUtil.Remove(1)
                    .CombineWith(
                        TestUtil.Add(
                            new Item<ItemIdentity, ItemState>(
                                identity: new ItemIdentity(Number: 1, Code: "new"),
                                state: new ItemState(Name: "a", Score: 9)))));
        });

        await Assert.That(scores.SnapshotCell.Sample().Identities[1].Code).IsEqualTo("new");
        await Assert.That(scores.StateCell(1).Sample()).IsEqualTo(Maybe.Some(9));
    }

    [Test]
    public async Task AThrowFromTheFunctionFailsTheTransactionOfTheEdit()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> first = Create(editsStream: editsStreamSink, numbers: [1]);

        ReactiveCollection<int, ItemIdentity, ItemState> union =
            first.Union(
                other: Create(editsStream: Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>(), numbers: [2]),
                coalesce: static (item, _) => throw new NotSupportedException($"{item.Identity.Number} is on the two sides."));

        using IListener listener = union.KeysCell.Listen(static _ => { });

        NotSupportedException? e =
            await Assert.That(() => editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 2, name: "b", score: 0))))
                .Throws<NotSupportedException>();

        await Assert.That(e?.Message).IsEqualTo("2 is on the two sides.");
        await Assert.That(Keys(union)).IsEqualTo("1,2");
        await Assert.That(Keys(first)).IsEqualTo("1");
    }

    [Test]
    public async Task AFunctionThatGivesNullThrowsAndNamesTheCause()
    {
        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>(), numbers: [1]);

        InvalidOperationException? e =
            await Assert.That(() =>
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    collection.Union(other: collection, coalesce: static (_, _) => null!))
                .Throws<InvalidOperationException>();

        await Assert.That(e?.Message).Contains("gave null");
    }

    [Test]
    public async Task AFunctionThatGivesADifferentKeyFailsTheTransaction()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> union =
            Create(editsStream: editsStreamSink, numbers: [1])
                .Union(
                    other: Create(editsStream: Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>(), numbers: [2]),
                    coalesce: static (first, _) =>
                        new Item<ItemIdentity, ItemState>(identity: first.Identity with { Number = 7 }, state: first.State));

        using IListener listener = union.KeysCell.Listen(static _ => { });

        InvalidOperationException? e =
            await Assert.That(() => editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 2, name: "b", score: 0))))
                .Throws<InvalidOperationException>();

        await Assert.That(e?.Message).Contains("a different key for the key '2'");
        await Assert.That(Keys(union)).IsEqualTo("1,2");
    }

    // Each operator gives its result the function that makes the key. Thus, a union of two results can check a new identity.
    [Test]
    public async Task AUnionOfTheResultsOfOperatorsTakesANewIdentity()
    {
        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>(), numbers: [1, 2]);

        ReactiveCollection<int, ItemIdentity, int> scores = collection.MapStates(static (_, state) => state.Score);

        ReactiveCollection<int, ItemIdentity, int> joined =
            collection.LeftJoin(
                other: collection,
                otherKeySelector: static (identity, _) => identity.Number,
                f: static (_, state, _) => state.Score + 1);

        ReactiveCollection<string, string, int> counts =
            collection.GroupBy(static (_, state) => state.Name)
                .UnorderedFold(select: static (_, _) => 1, zero: 0, add: static (a, b) => a + b, subtract: static (a, b) => a - b);

        ReactiveCollection<int, ItemIdentity, int> union =
            scores.Union(
                other: joined,
                coalesce: static (first, second) =>
                    new Item<ItemIdentity, int>(
                        identity: first.Identity with { Code = "new" },
                        state: first.State + second.State));

        ReactiveCollection<string, string, int> groups =
            counts.Union(
                other: counts,
                coalesce: static (first, second) =>
                    new Item<string, int>(identity: new string(first.Identity.ToCharArray()), state: first.State + second.State));

        await Assert.That(union.StateCell(2).Sample()).IsEqualTo(Maybe.Some(3));
        await Assert.That(groups.StateCell("a").Sample()).IsEqualTo(Maybe.Some(4));

        await Assert.That(() =>
                joined.Union(
                    other: scores,
                    coalesce: static (first, _) =>
                        new Item<ItemIdentity, int>(identity: first.Identity with { Number = 9 }, state: first.State)))
            .Throws<InvalidOperationException>();

        await Assert.That(() =>
                counts.Union(other: counts, coalesce: static (first, _) => new Item<string, int>(identity: "z", state: first.State)))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task TwoComparersOfTheKeysThrowAtTheCall()
    {
        ReactiveCollection<string, string, int> ordinal =
            ReactiveCollection<string, string, int>.Create(keySelector: static name => name, initialItems: []);

        ReactiveCollection<string, string, int> ignoresCase =
            ReactiveCollection<string, string, int>.Create(
                keySelector: static name => name,
                keyEqualityComparer: StringComparer.OrdinalIgnoreCase,
                initialItems: [new Item<string, int>(identity: "a", state: 1)]);

        ArgumentException? e =
            await Assert.That(() => ordinal.Union(other: ignoresCase, coalesce: static (first, _) => first))
                .Throws<ArgumentException>();

        await Assert.That(e?.ParamName).IsEqualTo("other");

        StreamSink<CollectionEdit<string, string, int>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, string, int>>();

        ReactiveCollection<string, string, int> other =
            ReactiveCollection<string, string, int>.Create(
                keySelector: static name => name,
                keyEqualityComparer: StringComparer.OrdinalIgnoreCase,
                initialItems: [new Item<string, int>(identity: "A", state: 2)],
                editStreams: editsStreamSink);

        // The key keeps the spelling of the first collection, also when an edit of the second one names it.
        ReactiveCollection<string, string, int> union = ignoresCase.Union(other: other, coalesce: static (_, second) => second);
        using IListener listener = union.KeysCell.Listen(static _ => { });
        await Assert.That(string.Join(separator: ",", values: union.KeysCell.Sample())).IsEqualTo("a");
        await Assert.That(union.StateCell("A").Sample()).IsEqualTo(Maybe.Some(2));

        editsStreamSink.Send(CollectionEdit<string, string, int>.Update(key: "A", transform: static state => state + 1));
        await Assert.That(string.Join(separator: ",", values: union.SnapshotCell.Sample().States.Keys)).IsEqualTo("a");
        await Assert.That(union.StateCell("a").Sample()).IsEqualTo(Maybe.Some(3));
    }

    // An identity with a reference in a value type has no instance to compare. An update of a state writes no identity.
    [Test]
    public async Task AnUpdateOfAStateSendsNoIdentityForAKeyOfOneSide()
    {
        StreamSink<CollectionEdit<int, Label, int>> editsStreamSink = Stream.CreateSink<CollectionEdit<int, Label, int>>();

        ReactiveCollection<int, Label, int> union =
            ReactiveCollection<int, Label, int>.Create(
                    keySelector: static label => label.Number,
                    initialItems: [new Item<Label, int>(identity: new Label(Number: 1, Text: "a"), state: 1)],
                    editStreams: editsStreamSink)
                .Union(
                    other: ReactiveCollection<int, Label, int>.Create(keySelector: static label => label.Number, initialItems: []),
                    coalesce: static (first, _) => first);

        int identities = 0;
        using IListener listener = union.IdentityCell(1).Updates().Listen(_ => identities++);
        editsStreamSink.Send(CollectionEdit<int, Label, int>.Update(key: 1, transform: static state => state + 1));

        await Assert.That(identities).IsEqualTo(0);
        await Assert.That(union.IdentityCell(1).Sample().Map(static label => label.Text)).IsEqualTo(Maybe.Some("a"));
        await Assert.That(union.StateCell(1).Sample()).IsEqualTo(Maybe.Some(2));
    }

    private static ItemState Add(ItemState first, ItemState second) =>
        new(Name: first.Name + second.Name, Score: first.Score + second.Score);

    private static Func<Item<ItemIdentity, ItemState>, Item<ItemIdentity, ItemState>, Item<ItemIdentity, ItemState>> Checked(
        Func<Item<ItemIdentity, ItemState>, Item<ItemIdentity, ItemState>, Item<ItemIdentity, ItemState>> coalesce) =>
        (first, second) =>
        {
            DerivedCollectionModel.CheckItem(first.State);

            return coalesce(arg1: first, arg2: second);
        };

    private static ReactiveCollection<int, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream,
        IEnumerable<int> numbers) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems: numbers.Select(static number => TestUtil.Item(number: number, name: "a", score: 1)),
            editStreams: editsStream);

    private static string Keys(ReactiveCollection<int, ItemIdentity, ItemState> collection) =>
        string.Join(separator: ",", values: collection.KeysCell.Sample());

    private static CollectionEdit<int, ItemIdentity, ItemState> NewEdit(
        Random random,
        ReactiveCollection<int, ItemIdentity, ItemState> collection)
    {
        int number = random.Next(24);
        ItemState state = new(Name: DerivedCollectionModel.Names[random.Next(4)], Score: random.Next(70));

        Item<ItemIdentity, ItemState> item =
            new(identity: new ItemIdentity(Number: number, Code: $"D{random.Next(1000)}"), state: state);

        if (!collection.SnapshotCell.Sample().ContainsKey(number))
        {
            return TestUtil.Add(item);
        }

        return random.Next(4) switch
        {
            0 => TestUtil.Remove(number),
            1 => TestUtil.Remove(number).CombineWith(TestUtil.Add(item)),
            _ => CollectionEdit<int, ItemIdentity, ItemState>.Update(key: number, transform: _ => state)
        };
    }

    private static string OrderOf(ItemIdentity identity) => $"{identity.Code} {identity.Number}";

    // Gives an action that watches a union by its keys, a sort of it by its identities, and a filter of its identities.
    private static Action WatchUnion(
        DerivedCollectionModel model,
        ReactiveCollection<int, ItemIdentity, ItemState> source,
        ReactiveCollection<int, ItemIdentity, ItemState> other,
        Func<Item<ItemIdentity, ItemState>, Item<ItemIdentity, ItemState>, Item<ItemIdentity, ItemState>> coalesce)
    {
        ReactiveCollection<int, ItemIdentity, ItemState> union = source.Union(other: other, coalesce: Checked(coalesce));
        ReactiveCollection<int, ItemIdentity, ItemState> byKey = union.SortByKey();
        ReactiveCollection<int, ItemIdentity, ItemState> byIdentity = union.SortByIdentity(OrderOf);

        ReactiveCollection<int, ItemIdentity, ItemState> filtered =
            union.FilterByIdentity(static identity => identity.Code.Length % 2 == 0).SortByKey();

        return () =>
        {
            model.Watch(name: "a union", collection: byKey, expected: United);

            model.Watch(
                name: "a union by its identities",
                collection: byIdentity,
                expected: () =>
                    United().OrderBy(keySelector: static item => OrderOf(item.Identity), comparer: StringComparer.Ordinal));

            model.Watch(
                name: "a filter of the identities of a union",
                collection: filtered,
                expected: () => United().Where(static item => item.Identity.Code.Length % 2 == 0));
        };

        IEnumerable<(int Key, ItemIdentity Identity, ItemState State)> United()
        {
            CollectionSnapshot<int, ItemIdentity, ItemState> first = source.SnapshotCell.Sample();
            CollectionSnapshot<int, ItemIdentity, ItemState> second = other.SnapshotCell.Sample();

            return first.Identities.Keys.Union(second.Identities.Keys)
                .OrderBy(static key => key)
                .Select(key =>
                {
                    Maybe<Item<ItemIdentity, ItemState>> secondItem = second.Lookup(key);

                    Item<ItemIdentity, ItemState> item =
                        first.Lookup(key)
                            .Match(
                                onSome: found =>
                                    secondItem.Match(
                                        onSome: otherItem => coalesce(arg1: found, arg2: otherItem),
                                        onNone: () => found),
                                onNone: () =>
                                    secondItem.Match(
                                        onSome: static otherItem => otherItem,
                                        onNone: static () => throw new InvalidOperationException("No side has the key.")));

                    return (key, item.Identity, item.State);
                });
        }
    }

    private readonly record struct Label(int Number, string Text);
}
