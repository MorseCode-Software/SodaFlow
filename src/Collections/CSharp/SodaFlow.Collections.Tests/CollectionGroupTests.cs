using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>The groups of a collection. The name of a state is its group.</summary>
public sealed class CollectionGroupTests
{
    [Test]
    public async Task EachFoldOfTheGroupsFollowsAModelOfItsSource()
    {
        int failures =
            DerivedCollectionModel.Run(
                seeds: 60,
                build: static model =>
                {
                    List<Action> watches =
                    [
                        .. model.Sources.Select(source =>
                        {
                            ReactiveCollection<string, string, (int Total, int Count)> sorted = FoldNames(source).SortByKey();

                            return (Action)(() =>
                                model.Watch(
                                    name: "the fold of the groups",
                                    collection: sorted,
                                    expected: () =>
                                        DerivedCollectionModel.ItemsOf(source)
                                            .GroupBy(static item => item.State.Name)
                                            .OrderBy(keySelector: static group => group.Key, comparer: StringComparer.Ordinal)
                                            .Select(static group =>
                                                (group.Key, group.Key, (group.Sum(static item => item.State.Score), group.Count())))));
                        })
                    ];

                    return () => watches.ForEach(static watch => watch());
                });

        await Assert.That(failures).IsGreaterThan(60);
    }

    [Test]
    public async Task TheGroupsAreInTheOrderOfTheirFirstMembers()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<string, string, int> totals = Totals(Create(editsStreamSink));
        using IListener listener = totals.KeysCell.Listen(static _ => { });

        await Assert.That(Text(totals)).IsEqualTo("us=5, eu=2");

        // The one member of eu goes to us. The group leaves, and its cells give nothing.
        editsStreamSink.Send(TestUtil.Rename(key: 1, name: "us"));
        await Assert.That(Text(totals)).IsEqualTo("us=7");
        await Assert.That(totals.StateCell("eu").Sample()).IsEqualTo(Maybe<int>.None);

        editsStreamSink.Send(TestUtil.Rename(key: 1, name: "eu"));
        await Assert.That(Text(totals)).IsEqualTo("us=5, eu=2");

        // A group that comes back is a new arrival.
        editsStreamSink.Send(TestUtil.Rename(key: 5, name: "af").CombineWith(TestUtil.Rename(key: 3, name: "af")));
        editsStreamSink.Send(TestUtil.Rename(key: 5, name: "us"));
        await Assert.That(Text(totals)).IsEqualTo("eu=2, af=4, us=1");
    }

    // A total of zero does not say that the group has no member.
    [Test]
    public async Task AGroupStaysWhileItHasAMemberAlsoWithATotalOfZero()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<string, string, int> totals = Totals(Create(editsStreamSink));
        using IListener listener = totals.KeysCell.Listen(static _ => { });

        editsStreamSink.Send(TestUtil.Score(key: 1, score: 0));
        await Assert.That(Text(totals)).IsEqualTo("us=5, eu=0");

        editsStreamSink.Send(TestUtil.Remove(1));
        await Assert.That(Text(totals)).IsEqualTo("us=5");
    }

    [Test]
    public async Task AMoveToADifferentGroupIsOneChangeOfTheTwoGroups()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<string, string, int> totals = Totals(Create(editsStreamSink));
        List<string> changes = [];

        using IListener listener =
            totals.ItemChangesStream.Listen(change =>
                changes.Add(
                    string.Join(
                        separator: ", ",
                        values: change.NewStates.OrderBy(keySelector: static pair => pair.Key, comparer: StringComparer.Ordinal))
                    + $" added {string.Join(separator: ",", values: change.Added)}"
                    + $" removed {string.Join(separator: ",", values: change.Removed)}"));

        editsStreamSink.Send(TestUtil.Rename(key: 5, name: "eu"));
        editsStreamSink.Send(TestUtil.Rename(key: 5, name: "af"));
        editsStreamSink.Send(TestUtil.Rename(key: 5, name: "us"));

        // The one member of eu goes out and comes back as a different item. The group does not leave.
        editsStreamSink.Send(
            TestUtil.Remove(1).CombineWith(TestUtil.Add(new Item<ItemIdentity, ItemState>(
                identity: new ItemIdentity(Number: 1, Code: "new"),
                state: new ItemState(Name: "eu", Score: 9)))));

        await Assert.That(string.Join(separator: "; ", values: changes))
            .IsEqualTo(
                "[eu, 3], [us, 4] added  removed ; "
                + "[af, 1], [eu, 2] added af removed ; "
                + "[us, 5] added  removed af; "
                + "[eu, 9] added  removed ");
    }

    [Test]
    public async Task WithAComparerAGroupKeepsTheSpellingOfItsFirstMember()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<string, string, int> totals =
            Create(editsStreamSink)
                .GroupBy(groupSelector: static (_, state) => state.Name, groupEqualityComparer: StringComparer.OrdinalIgnoreCase)
                .UnorderedFold(
                    select: static (_, state) => state.Score,
                    zero: 0,
                    add: static (a, b) => a + b,
                    subtract: static (a, b) => a - b);

        using IListener listener = totals.KeysCell.Listen(static _ => { });

        editsStreamSink.Send(TestUtil.Rename(key: 1, name: "US"));
        await Assert.That(Text(totals)).IsEqualTo("us=7");

        // Each member has a different spelling now, but the group had a member all the time.
        editsStreamSink.Send(TestUtil.Rename(key: 5, name: "Us").CombineWith(TestUtil.Rename(key: 3, name: "Us")));
        await Assert.That(Text(totals)).IsEqualTo("us=7");
        await Assert.That(string.Join(separator: ",", values: totals.SnapshotCell.Sample().States.Keys)).IsEqualTo("us");

        editsStreamSink.Send(TestUtil.Remove(1, 3, 5));
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 7, name: "US", score: 3)));
        await Assert.That(Text(totals)).IsEqualTo("US=3");
        await Assert.That(totals.StateCell("us").Sample()).IsEqualTo(Maybe.Some(3));
    }

    [Test]
    public async Task AResetReadsOnlyTheItemsThatEnterLeaveOrChange()
    {
        CellSink<int> offsetCellSink = Cell.CreateSink(0);
        List<int> selected = [];

        ReactiveCollection<string, string, int> totals =
            Create(Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>())
                .Slice(offsetCell: offsetCellSink, limitCell: Cell.Constant(2))
                .GroupBy(static (_, state) => state.Name)
                .UnorderedFold(
                    select: (identity, state) =>
                    {
                        selected.Add(identity.Number);

                        return state.Score;
                    },
                    zero: 0,
                    add: static (a, b) => a + b,
                    subtract: static (a, b) => a - b);

        using IListener listener = totals.KeysCell.Listen(static _ => { });
        selected.Clear();

        // The page of 5 and 1 becomes the page of 1 and 3.
        offsetCellSink.Send(1);

        await Assert.That(string.Join(separator: ",", values: selected.OrderBy(static key => key))).IsEqualTo("3,5");

        // us had 5 and has 3, thus it had a member all the time.
        await Assert.That(Text(totals)).IsEqualTo("us=4, eu=2");
    }

    // The fold takes the old value of an item from the group that the function gives for it. In the first three cases, no
    // group has the name that the function gives now. In the last one, a different group gets more removals than members.
    [Test]
    [Arguments("an update")]
    [Arguments("a move")]
    [Arguments("a removal")]
    [Arguments("two removals")]
    public async Task AFunctionThatGivesADifferentGroupForTheSameItemFailsTheTransaction(string edit)
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        string? group = null;

        ReactiveCollection<string, string, int> totals =
            Create(editsStreamSink)
                // ReSharper disable once AccessToModifiedClosure - The change of the group gives one item a second answer.
                .GroupBy((_, state) => group ?? state.Name)
                .UnorderedFold(
                    select: static (_, state) => state.Score,
                    zero: 0,
                    add: static (a, b) => a + b,
                    subtract: static (a, b) => a - b);

        using IListener listener = totals.KeysCell.Listen(static _ => { });
        group = edit == "two removals" ? "eu" : "af";

        InvalidOperationException? e =
            await Assert.That(() =>
                    editsStreamSink.Send(
                        edit switch
                        {
                            "an update" => TestUtil.Score(key: 1, score: 9),
                            "a move" => TestUtil.Rename(key: 1, name: "us"),
                            "a removal" => TestUtil.Remove(1),
                            _ => TestUtil.Remove(5, 3)
                        }))
                .Throws<InvalidOperationException>();

        await Assert.That(e?.Message).Contains("two different groups for one item");
        await Assert.That(Text(totals)).IsEqualTo("us=5, eu=2");
    }

    [Test]
    public async Task ANullGroupThrowsAndNamesTheCause()
    {
        CollectionGroups<string, int, ItemIdentity, ItemState> groups =
            Create(Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>())
                // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                .GroupBy<int, ItemIdentity, ItemState, string>(static (_, _) => null!);

        InvalidOperationException? e =
            await Assert.That(() =>
                    groups.UnorderedFold(
                        select: static (_, _) => 1,
                        zero: 0,
                        add: static (a, b) => a + b,
                        subtract: static (a, b) => a - b))
                .Throws<InvalidOperationException>();

        await Assert.That(e?.Message).Contains("gave null");
    }

    // 5 and 3 are in us, and 1 is in eu.
    private static ReactiveCollection<int, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems:
            [
                TestUtil.Item(number: 5, name: "us", score: 1),
                TestUtil.Item(number: 1, name: "eu", score: 2),
                TestUtil.Item(number: 3, name: "us", score: 4)
            ],
            editStreams: editsStream);

    private static ReactiveCollection<string, string, (int Total, int Count)> FoldNames(
        ReactiveCollection<int, ItemIdentity, ItemState> source) =>
        source
            .GroupBy(static (_, state) => state.Name)
            .UnorderedFold(
                select: static (_, state) =>
                {
                    DerivedCollectionModel.CheckItem(state);

                    return (Total: state.Score, Count: 1);
                },
                zero: (Total: 0, Count: 0),
                add: static (a, b) => (Total: a.Total + b.Total, Count: a.Count + b.Count),
                subtract: static (a, b) => (Total: a.Total - b.Total, Count: a.Count - b.Count));

    private static string Text(ReactiveCollection<string, string, int> totals) =>
        string.Join(
            separator: ", ",
            values: DerivedCollectionModel.ItemsOf(totals).Select(static item => $"{item.Key}={item.State}"));

    private static ReactiveCollection<string, string, int> Totals(
        ReactiveCollection<int, ItemIdentity, ItemState> collection) =>
        collection
            .GroupBy(static (_, state) => state.Name)
            .UnorderedFold(
                select: static (_, state) => state.Score,
                zero: 0,
                add: static (a, b) => a + b,
                subtract: static (a, b) => a - b);
}
