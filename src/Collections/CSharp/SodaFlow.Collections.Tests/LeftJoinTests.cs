using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>The left join. The score of a state names a price, which has a number as its key.</summary>
public sealed class LeftJoinTests
{
    // The prices are a root, and a filter whose criteria changes. An edit of the items and an edit of the prices can
    // come in one transaction.
    [Test]
    public async Task EachJoinFollowsAModelOfItsTwoSides()
    {
        int failures =
            DerivedCollectionModel.Run(
                seeds: 20,
                prepare: static model =>
                {
                    StreamSink<CollectionEdit<int, PriceId, int>> pricesStreamSink =
                        Stream.CreateSink<CollectionEdit<int, PriceId, int>>();

                    CellSink<int> minimumCellSink = Cell.CreateSink(0);
                    ReactiveCollection<int, PriceId, int> prices = CreatePrices(editsStream: pricesStreamSink, count: 5);

                    model.MoreSends.Add(random =>
                    {
                        if (random.Next(2) == 0)
                        {
                            pricesStreamSink.Send(NewPriceEdit(random: random, prices: prices));
                        }

                        if (random.Next(10) == 0)
                        {
                            minimumCellSink.Send(random.Next(40));
                        }
                    });

                    return new[]
                    {
                        prices,
                        prices.Filter(
                            criteriaCell: minimumCellSink,
                            predicate: static (minimum, _, price) => price >= minimum)
                    };
                },
                build: static (model, others) =>
                {
                    List<Action> watches =
                    [
                        .. model.Sources.SelectMany(source =>
                            others.SelectMany(other =>
                                new[]
                                {
                                    WatchJoin(
                                        model: model,
                                        source: source,
                                        other: other,
                                        joined: source.LeftJoin(other: other, otherKeySelector: PriceOf, f: Describe),
                                        keyOf: static item => Maybe.Some(PriceOf(identity: item.Identity, state: item.State))),
                                    WatchJoin(
                                        model: model,
                                        source: source,
                                        other: other,
                                        joined: source.LeftJoin(other: other, otherKeySelector: OptionalPriceOf, f: Describe),
                                        keyOf: static item => OptionalPriceOf(identity: item.Identity, state: item.State))
                                }))
                    ];

                    return () => watches.ForEach(static watch => watch());
                });

        await Assert.That(failures).IsGreaterThan(20);
    }

    [Test]
    public async Task AnItemStaysWithNoPriceAndGetsThePriceThatComesLater()
    {
        StreamSink<CollectionEdit<int, PriceId, int>> pricesStreamSink = Stream.CreateSink<CollectionEdit<int, PriceId, int>>();

        ReactiveCollection<int, ItemIdentity, string> joined =
            CreateItems(Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>())
                .LeftJoin(
                    other: CreatePrices(editsStream: pricesStreamSink, count: 2),
                    otherKeySelector: static (_, state) => state.Score,
                    f: static (_, state, price) =>
                        state.Name + price.Match(onSome: static item => $" {item.State}", onNone: static () => " none"));

        using IListener listener = joined.KeysCell.Listen(static _ => { });
        await Assert.That(Text(joined)).IsEqualTo("b 10, a 0, c none");

        pricesStreamSink.Send(CollectionEdit<int, PriceId, int>.Add(new Item<PriceId, int>(identity: new PriceId(2), state: 7)));
        await Assert.That(Text(joined)).IsEqualTo("b 10, a 0, c 7");

        pricesStreamSink.Send(CollectionEdit<int, PriceId, int>.Remove(1));
        await Assert.That(Text(joined)).IsEqualTo("b none, a 0, c 7");
    }

    // Each side alone would give a second value for one item, or a value from before the edit of the other side.
    [Test]
    public async Task ATransactionThatEditsTheTwoSidesRunsTheFunctionOneTimeForEachItem()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        StreamSink<CollectionEdit<int, PriceId, int>> pricesStreamSink = Stream.CreateSink<CollectionEdit<int, PriceId, int>>();
        List<string> calls = [];

        ReactiveCollection<int, ItemIdentity, int> joined =
            CreateItems(editsStreamSink)
                .LeftJoin(
                    other: CreatePrices(editsStream: pricesStreamSink, count: 3),
                    otherKeySelector: static (_, state) => state.Score,
                    f: (identity, state, price) =>
                    {
                        int value = price.Match(onSome: static item => item.State, onNone: static () => -1);
                        calls.Add($"{identity.Number} {state.Name} {value}");

                        return value;
                    });

        int changes = 0;
        using IListener listener = joined.ItemChangesStream.Listen(_ => changes++);
        calls.Clear();

        // The item 1 names the price 0 and gets a new name. The item 2 goes from the price 1 to the price 0.
        Transaction.RunVoid(() =>
        {
            editsStreamSink.Send(TestUtil.Rename(key: 1, name: "z").CombineWith(TestUtil.Score(key: 2, score: 0)));
            pricesStreamSink.Send(CollectionEdit<int, PriceId, int>.Update(key: 0, transform: static _ => 5));
        });

        await Assert.That(string.Join(separator: "; ", values: calls.OrderBy(keySelector: static call => call, comparer: StringComparer.Ordinal)))
            .IsEqualTo("1 z 5; 2 b 5");

        await Assert.That(changes).IsEqualTo(1);
        calls.Clear();

        // The price 1 has no item now, thus its edit runs nothing.
        pricesStreamSink.Send(CollectionEdit<int, PriceId, int>.Update(key: 1, transform: static _ => 6));
        await Assert.That(calls).IsEmpty();
        await Assert.That(changes).IsEqualTo(1);
    }

    [Test]
    public async Task ACollectionCanJoinItselfAndTheFoldOfItsGroups()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> items = CreateItems(editsStreamSink);

        // The score of an item is the number of the item before it.
        ReactiveCollection<int, ItemIdentity, string> pairs =
            items.LeftJoin(
                other: items,
                otherKeySelector: static (_, state) => state.Score,
                f: static (_, state, item) =>
                    state.Name + item.Match(onSome: static found => found.State.Name, onNone: static () => "-"));

        ReactiveCollection<int, ItemIdentity, string> counts =
            items.LeftJoin(
                other: items.GroupBy(static (_, state) => state.Name)
                    .UnorderedFold(select: static (_, _) => 1, zero: 0, add: static (a, b) => a + b, subtract: static (a, b) => a - b),
                otherKeySelector: static (_, state) => state.Name,
                f: static (_, state, group) =>
                    state.Name + group.Match(onSome: static found => found.State, onNone: static () => 0));

        List<string> heard = [];
        using IListener pairsListener = pairs.SnapshotCell.Listen(_ => heard.Add("pairs"));
        using IListener countsListener = counts.SnapshotCell.Listen(_ => heard.Add("counts"));
        await Assert.That(Text(pairs)).IsEqualTo("ba, a-, cb");
        heard.Clear();

        editsStreamSink.Send(TestUtil.Rename(key: 1, name: "b"));

        await Assert.That(Text(pairs)).IsEqualTo("bb, b-, cb");
        await Assert.That(Text(counts)).IsEqualTo("b2, b2, c1");
        await Assert.That(heard.Count).IsEqualTo(2);
    }

    [Test]
    public async Task AResetOfTheOtherSideRunsTheFunctionOnlyForThePricesThatChanged()
    {
        CellSink<int> limitCellSink = Cell.CreateSink(1);
        List<int> calls = [];

        ReactiveCollection<int, ItemIdentity, int> joined =
            CreateItems(Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>())
                .LeftJoin(
                    other: CreatePrices(editsStream: Stream.Never<CollectionEdit<int, PriceId, int>>(), count: 3).Take(limitCellSink),
                    otherKeySelector: static (_, state) => state.Score,
                    f: (identity, _, price) =>
                    {
                        calls.Add(identity.Number);

                        return price.Match(onSome: static item => item.State, onNone: static () => -1);
                    });

        using IListener listener = joined.KeysCell.Listen(static _ => { });
        calls.Clear();
        limitCellSink.Send(2);

        await Assert.That(string.Join(separator: ",", values: calls)).IsEqualTo("2");
        await Assert.That(joined.StateCell(2).Sample()).IsEqualTo(Maybe.Some(10));
    }

    [Test]
    public async Task AFunctionThatGivesADifferentKeyForTheSameItemFailsTheTransaction()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        int shift = 0;

        ReactiveCollection<int, ItemIdentity, string> joined =
            CreateItems(editsStreamSink)
                .LeftJoin(
                    other: CreatePrices(editsStream: Stream.Never<CollectionEdit<int, PriceId, int>>(), count: 3),
                    // ReSharper disable once AccessToModifiedClosure - The change of the shift gives one item a second answer.
                    otherKeySelector: (_, state) => state.Score + shift,
                    f: static (_, state, _) => state.Name);

        using IListener listener = joined.KeysCell.Listen(static _ => { });
        shift = 5;

        InvalidOperationException? e =
            await Assert.That(() => editsStreamSink.Send(TestUtil.Remove(1))).Throws<InvalidOperationException>();

        await Assert.That(e?.Message).Contains("two different keys for one item");
        await Assert.That(Text(joined)).IsEqualTo("b, a, c");
    }

    [Test]
    public async Task ANullKeyThrowsAndNamesTheOptionalForm()
    {
        ReactiveCollection<int, ItemIdentity, ItemState> items =
            CreateItems(Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>());

        ReactiveCollection<string, string, int> other =
            ReactiveCollection<string, string, int>.Create(keySelector: static name => name, initialItems: []);

        InvalidOperationException? e =
            await Assert.That(() =>
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    items.LeftJoin(other: other, otherKeySelector: static string (_, _) => null!, f: static (_, _, _) => 0))
                .Throws<InvalidOperationException>();

        await Assert.That(e?.Message).Contains("optional key");
    }

    private static ReactiveCollection<int, ItemIdentity, ItemState> CreateItems(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems:
            [
                TestUtil.Item(number: 2, name: "b", score: 1),
                TestUtil.Item(number: 1, name: "a", score: 0),
                TestUtil.Item(number: 3, name: "c", score: 2)
            ],
            editStreams: editsStream);

    // The price of a number is ten times that number.
    private static ReactiveCollection<int, PriceId, int> CreatePrices(
        Stream<CollectionEdit<int, PriceId, int>> editsStream,
        int count) =>
        ReactiveCollection<int, PriceId, int>.Create(
            keySelector: static identity => identity.Number,
            initialItems: Enumerable.Range(start: 0, count: count)
                .Select(static number => new Item<PriceId, int>(identity: new PriceId(number), state: 10 * number)),
            editStreams: editsStream);

    private static string Describe(ItemIdentity identity, ItemState state, Maybe<Item<PriceId, int>> price)
    {
        DerivedCollectionModel.CheckItem(state);

        return $"{state.Name}{state.Score} {identity.Code} {price}";
    }

    private static CollectionEdit<int, PriceId, int> NewPriceEdit(Random random, ReactiveCollection<int, PriceId, int> prices)
    {
        int number = random.Next(8);
        int price = random.Next(50);

        if (!prices.SnapshotCell.Sample().ContainsKey(number))
        {
            return CollectionEdit<int, PriceId, int>.Add(new Item<PriceId, int>(identity: new PriceId(number), state: price));
        }

        return random.Next(4) == 0
            ? CollectionEdit<int, PriceId, int>.Remove(number)
            : CollectionEdit<int, PriceId, int>.Update(key: number, transform: _ => price);
    }

    private static Maybe<int> OptionalPriceOf(ItemIdentity identity, ItemState state) =>
        state.Name == DerivedCollectionModel.Names[0] ? Maybe<int>.None : Maybe.Some(PriceOf(identity: identity, state: state));

    // The number of the item is also in the key, thus the function reads the two parts.
    private static int PriceOf(ItemIdentity identity, ItemState state) => (identity.Number + state.Score) % 8;

    private static string Text(ReactiveCollection<int, ItemIdentity, string> collection) =>
        string.Join(separator: ", ", values: DerivedCollectionModel.ItemsOf(collection).Select(static item => item.State));

    // Gives an action that watches a join, and a window of a sort over it.
    private static Action WatchJoin(
        DerivedCollectionModel model,
        ReactiveCollection<int, ItemIdentity, ItemState> source,
        ReactiveCollection<int, PriceId, int> other,
        ReactiveCollection<int, ItemIdentity, string> joined,
        Func<(int Key, ItemIdentity Identity, ItemState State), Maybe<int>> keyOf)
    {
        ReactiveCollection<int, ItemIdentity, string> sorted = joined.SortBy(static (_, text) => text).Take(4);

        return () =>
        {
            model.Watch(name: "a join", collection: joined, expected: Joined);

            model.Watch(
                name: "a window of a sort of a join",
                collection: sorted,
                expected: () =>
                    Joined().OrderBy(keySelector: static item => item.State, comparer: StringComparer.Ordinal).Take(4));
        };

        IEnumerable<(int Key, ItemIdentity Identity, string State)> Joined()
        {
            CollectionSnapshot<int, PriceId, int> prices = other.SnapshotCell.Sample();

            return model.ItemsByArrival(source)
                .Select(item =>
                    (item.Key,
                        item.Identity,
                        Describe(
                            identity: item.Identity,
                            state: item.State,
                            price: keyOf(item)
                                .Match(onSome: prices.Lookup, onNone: static () => Maybe<Item<PriceId, int>>.None))));
        }
    }

    private sealed record PriceId(int Number);
}
