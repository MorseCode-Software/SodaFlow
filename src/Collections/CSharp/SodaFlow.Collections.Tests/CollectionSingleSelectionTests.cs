using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

public sealed class CollectionSingleSelectionTests
{
    // Each kind of source, each with a selection that can be empty and with one that selects the neighbor.
    [Test]
    public async Task EachSelectionFollowsAModelOfItsCollection()
    {
        int failures =
            DerivedCollectionModel.Run(
                seeds: 40,
                prepare: static model =>
                {
                    Requests requests = new();
                    model.MoreSends.Add(requests.SendSome);

                    // This throws for the item that a transaction of the model adds to fail.
                    requests.Checks =
                        model.Sources[0]
                            .MapStates(static (_, state) =>
                            {
                                DerivedCollectionModel.CheckItem(state);

                                return state.Score;
                            })
                            .ItemChangesStream.Listen(static _ => { });

                    return requests;
                },
                build: static (model, requests) =>
                {
                    List<Action> watches =
                    [
                        .. model.Sources.SelectMany(source =>
                            ((bool[])[false, true]).Select(hasFallback =>
                                WatchSelection(model: model, requests: requests, source: source, hasFallback: hasFallback)))
                    ];

                    return () => watches.ForEach(static watch => watch());
                });

        await Assert.That(failures).IsGreaterThan(40);
    }

    // The order of the new keys must be the one after the transaction, also where the transaction only moves an item.
    [Test]
    public async Task TheCallbackGetsTheOrderAfterATransactionThatOnlyMovesAnItem()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        StreamSink<Maybe<int>> selectionsStreamSink = Stream.CreateSink<Maybe<int>>();

        SingleSelection<int> selection =
            Create(editsStream: editsStreamSink, numbers: [1, 2, 3])
                .SortBy(static (_, state) => state.Score)
                .CreateSingleSelection(
                    initialSelection: Maybe.Some(2),
                    selectionsStream: selectionsStreamSink,
                    chooseSelection: static fallback => fallback.Items[0]);

        Transaction.RunVoid(() =>
        {
            selectionsStreamSink.Send(Maybe<int>.None);
            editsStreamSink.Send(TestUtil.Score(key: 1, score: 99));
        });

        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe.Some(2));
    }

    // Only the comparer of the collection finds the key. A search with the default comparer does not.
    [Test]
    public async Task TheSelectionUsesTheComparerAndTheSpellingOfTheCollection()
    {
        StreamSink<Maybe<string>> selectionsStreamSink = Stream.CreateSink<Maybe<string>>();

        ReactiveCollection<string, string, int> collection =
            ReactiveCollection<string, string, int>.Create(
                keySelector: static name => name,
                keyEqualityComparer: StringComparer.OrdinalIgnoreCase,
                initialItems: ((string[])["Anna", "Ben"]).Select(static name => new Item<string, int>(identity: name, state: 1)));

        SingleSelection<string> selection =
            collection.CreateSingleSelection(initialSelection: Maybe.Some("ANNA"), selectionsStream: selectionsStreamSink);

        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe.Some("Anna"));
        selectionsStreamSink.Send(Maybe.Some("ben"));
        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe.Some("Ben"));
        selectionsStreamSink.Send(Maybe.Some("Cleo"));
        await Assert.That(selection.SelectedCell.Sample()).IsEqualTo(Maybe<string>.None);
    }

    [Test]
    public async Task ASelectionSendsAValueOnlyWhenItChanges()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        SingleSelection<int> selection =
            Create(editsStream: editsStreamSink, numbers: [1, 2, 3, 4])
                .CreateSingleSelection(
                    initialSelection: Maybe.Some(3),
                    chooseSelection: static fallback =>
                        fallback.Items[Math.Max(val1: 0, val2: Math.Min(val1: fallback.LostIndex, val2: fallback.Items.Count - 1))]);

        List<Maybe<int>> values = [];
        using IListener listener = selection.SelectedCell.Updates().Listen(values.Add);

        editsStreamSink.Send(TestUtil.Score(key: 3, score: 50));
        editsStreamSink.Send(TestUtil.Remove(1));
        await Assert.That(values).IsEmpty();

        // The items are 2, 3, and 4. The neighbor of 3 is 4, and the neighbor of 4 is then 2.
        editsStreamSink.Send(TestUtil.Remove(3));
        editsStreamSink.Send(TestUtil.Remove(4));
        editsStreamSink.Send(TestUtil.Remove(2));

        await Assert.That(string.Join(separator: ",", values: values.Select(static value => value.ToString())))
            .IsEqualTo(string.Join(separator: ",", values: ((Maybe<int>[])[Maybe.Some(4), Maybe.Some(2), Maybe<int>.None]).Select(static value => value.ToString())));
    }

    private static ReactiveCollection<int, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream,
        IEnumerable<int> numbers) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems: numbers.Select(static number => TestUtil.Item(number: number, name: "a", score: number)),
            editStreams: editsStream);

    // The item that took the place of the one that left, or the last one.
    private static int Neighbor(IReadOnlyList<int> items, int lostIndex) =>
        items[Math.Max(val1: 0, val2: Math.Min(val1: lostIndex, val2: items.Count - 1))];

    private static Action WatchSelection(
        DerivedCollectionModel model,
        Requests requests,
        ReactiveCollection<int, ItemIdentity, ItemState> source,
        bool hasFallback)
    {
        List<int> keysBefore = [.. source.KeysCell.Sample()];
        Maybe<int> expected = Decide(keys: keysBefore, before: keysBefore, wanted: Maybe.Some(5));
        bool hasFailed = false;

        SingleSelection<int> selection =
            hasFallback
                ? source.CreateSingleSelection(
                    initialSelection: Maybe.Some(5),
                    selectionsStream: requests.StreamSink,
                    chooseSelection: static fallback => Neighbor(items: fallback.Items, lostIndex: fallback.LostIndex))
                : source.CreateSingleSelection(initialSelection: Maybe.Some(5), selectionsStream: requests.StreamSink);

        List<bool> validities = [];

        IListener listener =
            selection.SelectedCell
                .Lift(
                    cell2: source.KeysCell,
                    f: static (selected, keys) => selected.Match(onSome: keys.Contains, onNone: static () => true))
                .Listen(validities.Add);

        return () =>
            model.Check(
                verify: Verify,
                recover: () =>
                {
                    hasFailed = true;
                    validities.Clear();
                });

        void Verify()
        {
            List<int> keys = [.. source.KeysCell.Sample()];

            Maybe<int> wanted =
                hasFailed ? expected : requests.Sent.Match(onSome: static request => request, onNone: () => expected);

            expected = Decide(keys: keys, before: keysBefore, wanted: wanted);
            keysBefore = keys;
            hasFailed = false;

            DerivedCollectionModel.Require(
                name: "a selection of one item",
                what: hasFallback ? "the neighbor" : "the key",
                expected: expected,
                actual: selection.SelectedCell.Sample());

            DerivedCollectionModel.Require(
                name: "a selection of one item",
                what: "a key that the collection does not have",
                expected: false,
                actual: validities.Contains(false));

            validities.Clear();
            GC.KeepAlive(listener);
        }

        Maybe<int> Decide(
            List<int> keys,
            // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the class, which each caller gives.
            List<int> before,
            Maybe<int> wanted) =>
            wanted.Match(onSome: keys.Contains, onNone: static () => false) ? wanted
            : !hasFallback || keys.Count == 0 ? Maybe<int>.None
            : Maybe.Some(Neighbor(items: keys, lostIndex: wanted.Match(onSome: before.IndexOf, onNone: static () => -1)));
    }

    /// <summary>The random request of one transaction.</summary>
    private sealed class Requests
    {
        // ReSharper disable once UnusedAutoPropertyAccessor.Local - The property keeps the listener alive.
        internal IListener? Checks { get; set; }

        /// <summary>The request of the last transaction, or no value.</summary>
        internal Maybe<Maybe<int>> Sent { get; private set; } = Maybe<Maybe<int>>.None;

        internal StreamSink<Maybe<int>> StreamSink { get; } = Stream.CreateSink<Maybe<int>>();

        internal void SendSome(Random random)
        {
            this.Sent =
                random.Next(3) switch
                {
                    0 => Maybe<Maybe<int>>.None,
                    _ => Maybe.Some(random.Next(5) == 0 ? Maybe<int>.None : Maybe.Some(random.Next(26)))
                };

            this.Sent.MatchVoid(onSome: this.StreamSink.Send, onNone: static () => { });
        }
    }
}
