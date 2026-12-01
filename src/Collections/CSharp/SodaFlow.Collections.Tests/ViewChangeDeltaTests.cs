using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     Tests the delta of a view change, as the page on reactive collections
///     shows it. On a view, <c>Before</c> and <c>After</c> hold the items of
///     that view, thus a key that enters or leaves the view is on one side
///     only.
/// </summary>
public sealed class ViewChangeDeltaTests
{
    // An edit that brings a key into the view adds its full value, and an edit that takes a key out
    // of the view takes off its full value.
    [Test]
    public async Task TheDeltaOfAKeyThatEntersOrLeavesAViewIsItsFullValue()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> edits =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems:
                [
                    TestUtil.Item(number: 1, name: "one", score: 10),
                    TestUtil.Item(number: 2, name: "two", score: 30)
                ],
                edits);

        ReactiveCollection<int, ItemIdentity, ItemState> passing =
            collection.Filter(static (_, state) => state.Score >= 20);

        List<int> deltas = [];

        using IListener l =
            passing.KeyChangesStream.Listen(change =>
            {
                foreach (ViewOperation<int> operation in change.Operations)
                {
                    deltas.Add(DeltaOf(change: change, key: operation.Key));
                }
            });

        edits.Send(TestUtil.Score(key: 1, score: 30));
        edits.Send(TestUtil.Score(key: 2, score: 5));

        await Assert.That(deltas).IsEquivalentTo(expected: [30, -30], ordering: CollectionOrdering.Matching);
    }

    // A key out of the view gives false, and no value of the store.
    [Test]
    public async Task AReadOfAKeyOutOfTheViewGivesNoValue()
    {
        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems:
                [
                    TestUtil.Item(number: 1, name: "one", score: 10),
                    TestUtil.Item(number: 2, name: "two", score: 30)
                ],
                Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>());

        CollectionSnapshot<int, ItemIdentity, ItemState> view =
            collection.Filter(static (_, state) => state.Score >= 20).SnapshotCell.Sample();

        bool hasState = view.States.TryGetState(key: 1, state: out ItemState? state);
        bool hasIdentity = view.Identities.TryGetValue(key: 1, value: out ItemIdentity? identity);

        await Assert.That(hasState).IsFalse();
        await Assert.That(state).IsNull();
        await Assert.That(hasIdentity).IsFalse();
        await Assert.That(identity).IsNull();
    }

    // The helper of the page, for this domain.
    private static int DeltaOf(CollectionViewChange<int, ItemIdentity, ItemState> change, int key)
    {
        int was = change.Before.States.TryGetState(key, out ItemState? before) ? before.Score : 0;
        int now = change.After.States.TryGetState(key, out ItemState? after) ? after.Score : 0;

        return now - was;
    }
}
