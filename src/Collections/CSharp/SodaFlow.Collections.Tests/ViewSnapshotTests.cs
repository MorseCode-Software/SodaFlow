using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     The snapshot of a view changes only at a change of the view. An edit of an
///     item that the view does not hold sends nothing.
/// </summary>
public sealed class ViewSnapshotTests
{
    /// <summary>
    ///     A filter holds the scores of 30 and more. Edits, adds, and removals out of
    ///     the filter send no snapshot. Each one in the filter sends one, with its new
    ///     content.
    /// </summary>
    [Test]
    public async Task TheSnapshotOfAFilterSendsOnlyAtAChangeOfTheFilter()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStreamSink);
        ReactiveCollection<int, ItemIdentity, ItemState> high = collection.Filter(static (_, state) => state.Score >= 30);

        List<string> sent = [];
        using IListener snapshotListener = high.SnapshotCell.Updates().Listen(snapshot => sent.Add(Describe(snapshot)));

        editsStreamSink.Send(TestUtil.Score(key: 1, score: 11));
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 6, name: "six", score: 5)));
        editsStreamSink.Send(TestUtil.Remove(1));

        await Assert.That(sent).IsEmpty().Because("each of these edits is out of the filter");

        editsStreamSink.Send(TestUtil.Score(key: 3, score: 31));
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 5, name: "five", score: 50)));
        editsStreamSink.Send(TestUtil.Remove(4));

        await Assert.That(sent)
            .IsEquivalentTo(expected: ["3:31 4:40", "3:31 4:40 5:50", "3:31 5:50"], ordering: CollectionOrdering.Matching);

        await Assert.That(Describe(high.SnapshotCell.Sample())).IsEqualTo("3:31 5:50");
    }

    /// <summary>
    ///     The same for a chain of a filter, a sort, and a window. An edit far below the
    ///     window sends no snapshot of the window.
    /// </summary>
    [Test]
    public async Task TheSnapshotOfAWindowSendsNothingForAnEditOutOfIt()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> page =
            Create(editsStreamSink)
                .Filter(static (_, state) => state.Score > 0)
                .SortBy(static (_, state) => state.Score)
                .Take(2);

        int sent = 0;
        using IListener snapshotListener = page.SnapshotCell.Updates().Listen(_ => sent++);

        editsStreamSink.Send(TestUtil.Score(key: 4, score: 41));

        await Assert.That(sent).IsEqualTo(0);

        editsStreamSink.Send(TestUtil.Score(key: 1, score: 12));

        await Assert.That(sent).IsEqualTo(1);
        await Assert.That(Describe(page.SnapshotCell.Sample())).IsEqualTo("1:12 2:20");
    }

    private static string Describe(CollectionSnapshot<int, ItemIdentity, ItemState> snapshot) =>
        string.Join(
            separator: " ",
            values: snapshot.States.Pairs.OrderBy(static pair => pair.Key).Select(static pair => $"{pair.Key}:{pair.Value.Score}"));

    private static ReactiveCollection<int, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems:
            [
                TestUtil.Item(number: 1, name: "one", score: 10),
                TestUtil.Item(number: 2, name: "two", score: 20),
                TestUtil.Item(number: 3, name: "three", score: 30),
                TestUtil.Item(number: 4, name: "four", score: 40)
            ],
            editsStream);
}
