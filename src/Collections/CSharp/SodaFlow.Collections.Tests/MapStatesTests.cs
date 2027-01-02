using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>The map of the states of a collection.</summary>
public sealed class MapStatesTests
{
    [Test]
    public async Task EachResultFollowsAModelOfItsSource()
    {
        int failures =
            DerivedCollectionModel.Run(
                seeds: 40,
                build: static model =>
                {
                    List<Action> watches =
                    [
                        .. model.Sources.Select(source =>
                        {
                            ReactiveCollection<int, ItemIdentity, string> mapped = source.MapStates(Describe);

                            ReactiveCollection<int, ItemIdentity, string> sorted =
                                mapped.SortBy(static (_, text) => text).Take(4);

                            return (Action)(() =>
                            {
                                model.Watch(name: "the map", collection: mapped, expected: Mapped);

                                model.Watch(
                                    name: "a window of a sort of the map",
                                    collection: sorted,
                                    expected: () =>
                                        Mapped()
                                            .OrderBy(keySelector: static item => item.State, comparer: StringComparer.Ordinal)
                                            .Take(4));
                            });

                            IEnumerable<(int Key, ItemIdentity Identity, string State)> Mapped() =>
                                model.ItemsByArrival(source)
                                    .Select(static item =>
                                        (item.Key, item.Identity, Describe(identity: item.Identity, state: item.State)));
                        })
                    ];

                    return () => watches.ForEach(static watch => watch());
                });

        await Assert.That(failures).IsGreaterThan(40);
    }

    [Test]
    public async Task TheResultHasTheKeysAndTheIdentitiesOfItsSource()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStreamSink);
        ReactiveCollection<int, ItemIdentity, int> scores = collection.MapStates(static (_, state) => state.Score);

        editsStreamSink.Send(TestUtil.Score(key: 2, score: 21));

        await Assert.That(string.Join(separator: ",", values: scores.KeysCell.Sample())).IsEqualTo("3,1,2");
        await Assert.That(scores.StateCell(2).Sample()).IsEqualTo(Maybe.Some(21));
        await Assert.That(scores.IdentityCell(2).Sample()).IsEqualTo(collection.IdentityCell(2).Sample());

        await Assert.That(scores.ItemCell(4).Sample()).IsEqualTo(Maybe<Item<ItemIdentity, int>>.None);
    }

    // The result does not follow the order of the view. An item that leaves the view and comes back has its
    // position again, as it has in an order by arrival of the view.
    [Test]
    public async Task TheResultIsInTheOrderOfArrivalAlsoOverASortedView()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, int> scores =
            Create(editsStreamSink)
                .SortBy(static (_, state) => state.Score)
                .Filter(static (_, state) => state.Score < 100)
                .MapStates(static (_, state) => state.Score);

        await Assert.That(string.Join(separator: ",", values: scores.KeysCell.Sample())).IsEqualTo("3,1,2");

        editsStreamSink.Send(TestUtil.Score(key: 3, score: 100));
        await Assert.That(string.Join(separator: ",", values: scores.KeysCell.Sample())).IsEqualTo("1,2");

        editsStreamSink.Send(TestUtil.Score(key: 3, score: 5));
        await Assert.That(string.Join(separator: ",", values: scores.KeysCell.Sample())).IsEqualTo("3,1,2");
    }

    [Test]
    public async Task AResetRunsTheFunctionOnlyForTheItemsThatChanged()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<int> offsetCellSink = Cell.CreateSink(0);
        List<int> calls = [];

        ReactiveCollection<int, ItemIdentity, int> scores =
            Create(editsStreamSink)
                .Slice(offsetCell: offsetCellSink, limitCell: Cell.Constant(2))
                .MapStates((identity, state) =>
                {
                    calls.Add(identity.Number);

                    return state.Score;
                });

        using IListener listener = scores.KeysCell.Listen(static _ => { });
        calls.Clear();

        // The page of 3 and 1 becomes the page of 1 and 2.
        offsetCellSink.Send(1);
        await Assert.That(string.Join(separator: ",", values: calls)).IsEqualTo("2");
        calls.Clear();

        // The page of 1 and 2 becomes the page of 3 and 1 in the transaction of an edit of 1.
        Transaction.RunVoid(() =>
        {
            offsetCellSink.Send(0);
            editsStreamSink.Send(TestUtil.Score(key: 1, score: 11));
        });

        await Assert.That(string.Join(separator: ",", values: calls.OrderBy(static key => key))).IsEqualTo("1,3");
        await Assert.That(scores.StateCell(1).Sample()).IsEqualTo(Maybe.Some(11));
    }

    // A reset does not tell which items an edit replaced. The identity here has a reference in a value type, thus
    // the store cannot tell that two of them are the same.
    [Test]
    public async Task AReplacementInTheTransactionOfAResetGivesTheNewIdentity()
    {
        StreamSink<CollectionEdit<int, Label, int>> editsStreamSink = Stream.CreateSink<CollectionEdit<int, Label, int>>();
        CellSink<int> limitCellSink = Cell.CreateSink(1);

        ReactiveCollection<int, Label, int> doubled =
            ReactiveCollection<int, Label, int>.Create(
                    keySelector: static label => label.Number,
                    initialItems: [new Item<Label, int>(identity: new Label(Number: 1, Text: "old"), state: 1)],
                    editStreams: editsStreamSink)
                .Take(limitCellSink)
                .MapStates(static (_, state) => 2 * state);

        Cell<Maybe<Label>> labelCell = doubled.IdentityCell(1);
        List<Maybe<Label>> labels = [];
        using IListener listener = labelCell.Listen(labels.Add);

        Transaction.RunVoid(() =>
        {
            limitCellSink.Send(2);

            editsStreamSink.Send(
                CollectionEdit<int, Label, int>.Remove(1)
                    .CombineWith(
                        CollectionEdit<int, Label, int>.Add(
                            new Item<Label, int>(identity: new Label(Number: 1, Text: "new"), state: 1))));
        });

        await Assert.That(labels.Last()).IsEqualTo(Maybe.Some(new Label(Number: 1, Text: "new")));
        await Assert.That(doubled.SnapshotCell.Sample().Identities[1].Text).IsEqualTo("new");
        await Assert.That(doubled.StateCell(1).Sample()).IsEqualTo(Maybe.Some(2));
    }

    // The comparer of the source is the comparer of the result, and a key keeps the spelling of its item.
    [Test]
    public async Task TheResultComparesKeysAsItsSourceDoes()
    {
        StreamSink<CollectionEdit<string, string, int>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, string, int>>();

        ReactiveCollection<string, string, int> collection =
            ReactiveCollection<string, string, int>.Create(
                keySelector: static name => name,
                keyEqualityComparer: StringComparer.OrdinalIgnoreCase,
                initialItems: [new Item<string, int>(identity: "a", state: 1)],
                editStreams: editsStreamSink);

        ReactiveCollection<string, string, int>[] results =
        [
            collection.MapStates(static (_, state) => 2 * state),
            collection.Filter(static (_, _) => true).MapStates(static (_, state) => 2 * state)
        ];

        using IListener rootListener = results[0].KeysCell.Listen(static _ => { });
        using IListener viewListener = results[1].KeysCell.Listen(static _ => { });

        editsStreamSink.Send(CollectionEdit<string, string, int>.Update(key: "A", transform: static state => state + 1));

        foreach (ReactiveCollection<string, string, int> result in results)
        {
            await Assert.That(string.Join(separator: ",", values: result.SnapshotCell.Sample().States.Keys)).IsEqualTo("a");
            await Assert.That(result.StateCell("A").Sample()).IsEqualTo(Maybe.Some(4));
        }

        editsStreamSink.Send(
            CollectionEdit<string, string, int>.Remove("a")
                .CombineWith(CollectionEdit<string, string, int>.Add(new Item<string, int>(identity: "A", state: 5))));

        foreach (ReactiveCollection<string, string, int> result in results)
        {
            await Assert.That(string.Join(separator: ",", values: result.SnapshotCell.Sample().States.Keys)).IsEqualTo("A");
            await Assert.That(string.Join(separator: ",", values: result.KeysCell.Sample())).IsEqualTo("A");
            await Assert.That(result.StateCell("a").Sample()).IsEqualTo(Maybe.Some(10));
        }
    }

    // The edits of the collection come from its own map through a loop.
    [Test]
    public async Task TheResultCanBeInTheLoopOfItsSource()
    {
        StreamSink<int> doublesStreamSink = Stream.CreateSink<int>();

        ReactiveCollection<int, ItemIdentity, int> scores =
            Stream.Loop<CollectionEdit<int, ItemIdentity, ItemState>>()
                .WithCaptures(editsStreamLoop =>
                {
                    ReactiveCollection<int, ItemIdentity, int> mapped =
                        Create(editsStreamLoop).MapStates(static (_, state) => state.Score);

                    Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream =
                        doublesStreamSink.Snapshot(
                            cell: mapped.SnapshotCell,
                            f: static (key, snapshot) =>
                                TestUtil.Score(key: key, score: 2 * snapshot.States.Lookup(key).Match(onSome: static score => score, onNone: static () => 0)));

                    return (Stream: editsStream, Captures: mapped);
                })
                .Captures;

        using IListener listener = scores.SnapshotCell.Listen(static _ => { });
        doublesStreamSink.Send(3);
        doublesStreamSink.Send(3);

        await Assert.That(scores.StateCell(3).Sample()).IsEqualTo(Maybe.Some(120));
    }

    private static ReactiveCollection<int, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems:
            [
                TestUtil.Item(number: 3, name: "c", score: 30),
                TestUtil.Item(number: 1, name: "a", score: 10),
                TestUtil.Item(number: 2, name: "b", score: 20)
            ],
            editStreams: editsStream);

    private static string Describe(ItemIdentity identity, ItemState state)
    {
        DerivedCollectionModel.CheckItem(state);

        return $"{state.Name}{state.Score} {identity.Code}";
    }

    private readonly record struct Label(int Number, string Text);
}
