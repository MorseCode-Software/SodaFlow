using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     Covers the eviction callback of <c>Map</c>: the transaction that it follows,
///     what it can do, and a callback that throws.
/// </summary>
public sealed class MapEvictionTests
{
    private static ReactiveCollection<int, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream,
        int count) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems:
            [
                .. Enumerable.Range(start: 1, count: count)
                    .Select(static number => TestUtil.Item(number: number, name: "item " + number, score: 10 * number))
            ],
            editsStream);

    // A listener of the items throws while it is on. It runs after the projection, in the drain, thus
    // it fails a transaction after its projection ran.
    private static IListener FailWhile(MappedItems<string> mapped, Func<bool> on) =>
        mapped.ItemsCell.Updates()
            .Listen(_ =>
            {
                if (on())
                {
                    throw new InvalidOperationException("fail");
                }
            });

    // The limit keeps no key that left. A removal fails after its projection ran. Before, the
    // projection evicted the row immediately, and the items kept the list from before, with the row
    // that the callback released.
    [Test]
    public async Task ATransactionThatFailsEvictsNoRowThatTheItemsHold()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStream: editsStreamSink, count: 3);
        List<string> evicted = [];
        StrongBox<bool> fail = new(true);

        using MappedItems<string> mapped =
            collection.Map(project: static key => "row " + key, retainedBeyondTheView: 0, onEvicted: evicted.Add);

        using IListener failureListener = FailWhile(mapped: mapped, on: () => fail.Value);
        IReadOnlyList<string> before = mapped.ItemsCell.Sample();

        await Assert.That(() => editsStreamSink.Send(TestUtil.Remove(2))).ThrowsExactly<InvalidOperationException>();

        List<string> evictedByTheFailure = [.. evicted];
        IReadOnlyList<string> afterTheFailure = mapped.ItemsCell.Sample();
        fail.Value = false;
        editsStreamSink.Send(TestUtil.Remove(2));

        await Assert.That(evictedByTheFailure).IsEmpty();
        await Assert.That(ReferenceEquals(objA: afterTheFailure, objB: before)).IsTrue();
        await Assert.That(evicted).IsEquivalentTo(expected: ["row 2"], ordering: CollectionOrdering.Matching);

        await Assert.That(mapped.ItemsCell.Sample())
            .IsEquivalentTo(expected: ["row 1", "row 3"], ordering: CollectionOrdering.Matching);
    }

    // The same with a page of three rows across eight items, and a limit of two keys that left. The
    // turn to the third page fails. The rows of the second page must stay.
    [Test]
    public async Task APageTurnThatFailsEvictsNoRowOfThePageThatStays()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<int> offsetCellSink = Cell.CreateSink(0);
        List<string> evicted = [];
        StrongBox<bool> fail = new(false);

        using MappedItems<string> mapped =
            Create(editsStream: editsStreamSink, count: 8)
                .Slice(offsetCell: offsetCellSink, limitCell: Cell.Constant(3))
                .Map(project: static key => "row " + key, retainedBeyondTheView: 2, onEvicted: evicted.Add);

        using IListener failureListener = FailWhile(mapped: mapped, on: () => fail.Value);

        offsetCellSink.Send(3);
        List<string> evictedByTheSecondPage = [.. evicted];
        fail.Value = true;

        await Assert.That(() => offsetCellSink.Send(6)).ThrowsExactly<InvalidOperationException>();

        await Assert.That(evictedByTheSecondPage)
            .IsEquivalentTo(expected: ["row 1"], ordering: CollectionOrdering.Matching);

        // The turn that failed built the rows of the third page. They are in no list, thus they are
        // keys that left, and the limit of two evicts one of the three.
        await Assert.That(evicted.Contains("row 4") || evicted.Contains("row 5") || evicted.Contains("row 6"))
            .IsFalse();

        await Assert.That(mapped.ItemsCell.Sample())
            .IsEquivalentTo(expected: ["row 4", "row 5", "row 6"], ordering: CollectionOrdering.Matching);
    }

    // A transaction that fails built a row that no list holds. With a limit that keeps it, the next
    // transaction uses that row. With no such limit, the callback releases it, and the next
    // transaction builds one again.
    [Test]
    [Arguments(0)]
    [Arguments(4)]
    public async Task ARowThatAFailedTransactionBuiltIsUsedAgainOrReleased(int retainedBeyondTheView)
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        List<object> built = [];
        List<object> evicted = [];
        StrongBox<bool> fail = new(true);

        using MappedItems<object> mapped =
            Create(editsStream: editsStreamSink, count: 2)
                .Map(
                    project: _ =>
                    {
                        object row = new();
                        built.Add(row);

                        return row;
                    },
                    retainedBeyondTheView: retainedBeyondTheView,
                    onEvicted: evicted.Add);

        using IListener failureListener =
            mapped.ItemsCell.Updates()
                .Listen(_ =>
                {
                    if (fail.Value)
                    {
                        throw new InvalidOperationException("fail");
                    }
                });

        _ = mapped.ItemsCell.Sample();

        Item<ItemIdentity, ItemState> third = TestUtil.Item(number: 3, name: "three", score: 30);

        await Assert.That(() => editsStreamSink.Send(TestUtil.Add(third))).ThrowsExactly<InvalidOperationException>();

        object builtByTheFailure = built.Last();
        int evictedByTheFailure = evicted.Count;
        fail.Value = false;
        editsStreamSink.Send(TestUtil.Add(third));

        bool keeps = retainedBeyondTheView > 0;

        await Assert.That(mapped.ItemsCell.Sample().Count).IsEqualTo(3);
        await Assert.That(evictedByTheFailure).IsEqualTo(keeps ? 0 : 1);
        await Assert.That(built.Count).IsEqualTo(keeps ? 3 : 4);
        await Assert.That(ReferenceEquals(objA: mapped.ItemsCell.Sample()[2], objB: builtByTheFailure)).IsEqualTo(keeps);
    }

    // A projection made in a transaction builds a row for each key of its first read. A removal in
    // the same transaction takes one key out of the view at the commit. The row of that key is in no
    // list, thus it is a key that left, and the limit of zero releases it after the transaction.
    [Test]
    public async Task AProjectionMadeInTheTransactionOfARemovalReleasesTheRowOfThatKey()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStream: editsStreamSink, count: 3);
        List<string> evicted = [];
        List<string> firstRead = [];

        MappedItems<string> mapped =
            Transaction.Run(() =>
            {
                MappedItems<string> made =
                    collection.Map(
                        project: static key => "row " + key,
                        retainedBeyondTheView: 0,
                        onEvicted: evicted.Add);

                firstRead.AddRange(made.Items.Sample());
                editsStreamSink.Send(TestUtil.Remove(2));

                return made;
            });

        List<string> evictedBeforeTheDisposal = [.. evicted];
        IReadOnlyList<string> items = mapped.Items.Sample();
        mapped.Dispose();

        await Assert.That(firstRead)
            .IsEquivalentTo(expected: ["row 1", "row 2", "row 3"], ordering: CollectionOrdering.Matching);

        await Assert.That(items).IsEquivalentTo(expected: ["row 1", "row 3"], ordering: CollectionOrdering.Matching);

        await Assert.That(evictedBeforeTheDisposal)
            .IsEquivalentTo(expected: ["row 2"], ordering: CollectionOrdering.Matching);
    }

    // The callback of an eviction runs after the transaction that evicted the row, with no
    // transaction open. Thus, it can send, and two rows that go out together are two sends into one
    // sink. Before, the send threw and failed the edit.
    [Test]
    public async Task AnEvictionCallbackCanSend()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        StreamSink<string> releasedStreamSink = Stream.CreateSink<string>();
        List<string> received = [];
        using IListener listener = releasedStreamSink.Listen(received.Add);
        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStream: editsStreamSink, count: 3);

        using MappedItems<string> mapped =
            collection.Map(
                project: static key => "row " + key,
                retainedBeyondTheView: 0,
                onEvicted: releasedStreamSink.Send);

        _ = mapped.ItemsCell.Sample();
        editsStreamSink.Send(TestUtil.Remove(2, 3));

        await Assert.That(received.OrderBy(keySelector: static row => row, comparer: StringComparer.Ordinal))
            .IsEquivalentTo(expected: ["row 2", "row 3"], ordering: CollectionOrdering.Matching);

        await Assert.That(collection.SnapshotCell.Sample().Count).IsEqualTo(1);
    }

    // A callback that throws does not fail the edit that evicted its row, and does not stop the
    // callback of the next row. The exception comes out of the send, after the commit.
    [Test]
    public async Task AnEvictionCallbackThatThrowsDoesNotFailTheEdit()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        List<string> released = [];
        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStream: editsStreamSink, count: 3);

        using MappedItems<string> mapped =
            collection.Map(
                project: static key => "row " + key,
                retainedBeyondTheView: 0,
                onEvicted: row =>
                {
                    released.Add(row);

                    if (row == "row 2")
                    {
                        throw new InvalidOperationException("release");
                    }
                });

        _ = mapped.ItemsCell.Sample();

        await Assert.That(() => editsStreamSink.Send(TestUtil.Remove(2, 3))).ThrowsExactly<InvalidOperationException>();

        await Assert.That(TestUtil.Keys(collection.KeysCell.Sample()))
            .IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);

        await Assert.That(mapped.ItemsCell.Sample())
            .IsEquivalentTo(expected: ["row 1"], ordering: CollectionOrdering.Matching);

        await Assert.That(released.OrderBy(keySelector: static row => row, comparer: StringComparer.Ordinal))
            .IsEquivalentTo(expected: ["row 2", "row 3"], ordering: CollectionOrdering.Matching);
    }

    // A disposal empties the cache before the first callback runs. Before, a callback that threw left
    // each row in the cache. The projection then ran again, and a second disposal released the first
    // rows a second time.
    [Test]
    public async Task ADisposalReleasesEachRowOneTimeWhenACallbackThrows()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        List<string> released = [];
        int projections = 0;

        MappedItems<string> mapped =
            Create(editsStream: editsStreamSink, count: 4)
                .Map(
                    project: key =>
                    {
                        projections++;

                        return "row " + key;
                    },
                    onEvicted: row =>
                    {
                        released.Add(row);

                        if (row == "row 2")
                        {
                            throw new InvalidOperationException("release");
                        }
                    });

        _ = mapped.ItemsCell.Sample();

        await Assert.That(mapped.Dispose).ThrowsExactly<InvalidOperationException>();

        List<string> releasedByTheFirst = [.. released];
        IReadOnlyList<string> itemsAfterTheFirst = mapped.ItemsCell.Sample();
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 9, name: "nine", score: 90)));
        mapped.Dispose();

        await Assert.That(releasedByTheFirst.OrderBy(keySelector: static row => row, comparer: StringComparer.Ordinal))
            .IsEquivalentTo(expected: ["row 1", "row 2", "row 3", "row 4"], ordering: CollectionOrdering.Matching);

        await Assert.That(itemsAfterTheFirst).IsEmpty();
        await Assert.That(mapped.ItemsCell.Sample()).IsEmpty();
        await Assert.That(projections).IsEqualTo(4);
        await Assert.That(released.Count).IsEqualTo(4);
    }

    // The projection of a Map disposes its own items while it builds the second of three new rows.
    // The disposal releases the rows that the cache holds. The row that the projection then gives
    // goes to the callback too, and no row comes after it. Before, that row and each row after it
    // went into the released cache, and no callback ran for them.
    [Test]
    public async Task ADisposalInTheProjectionReleasesEachRowThatItBuilt()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStream: editsStreamSink, count: 3);
        List<string> built = [];
        List<string> evicted = [];
        StrongBox<MappedItems<string>?> mappedBox = new(null);

        MappedItems<string> mapped =
            collection.Map(
                project: key =>
                {
                    if (key == 8)
                    {
                        mappedBox.Value?.Dispose();
                    }

                    string row = "row " + key;
                    built.Add(row);

                    return row;
                },
                onEvicted: evicted.Add);

        mappedBox.Value = mapped;

        using IListener itemsListener = mapped.Items.Updates().Listen(static _ => { });

        editsStreamSink.Send(
            new CollectionEdit<int, ItemIdentity, ItemState>(
                updates: new Dictionary<int, Func<ItemState, ItemState>>(),
                adds: [.. Enumerable.Range(start: 7, count: 3).Select(static number => TestUtil.Item(number: number, name: "item " + number, score: 10 * number))],
                removes: []));

        mapped.Dispose();

        using (Assert.Multiple())
        {
            await Assert.That(evicted.OrderBy(keySelector: static row => row, comparer: StringComparer.Ordinal))
                .IsEquivalentTo(expected: built.OrderBy(keySelector: static row => row, comparer: StringComparer.Ordinal), ordering: CollectionOrdering.Matching)
                .Because("each row that the projection built is released one time");

            await Assert.That(built).DoesNotContain("row 9").Because("the projection stops after the disposal");
            await Assert.That(mapped.Items.Sample()).IsEmpty();
        }
    }

    // A disposal in a listener cannot send in the transaction of that listener. Its callbacks run
    // after that transaction, as the callbacks of an eviction do. Thus, a callback can send there
    // also.
    [Test]
    public async Task ADisposalInAListenerRunsCallbacksThatCanSend()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        StreamSink<int> triggerStreamSink = Stream.CreateSink<int>();
        StreamSink<string> releasedStreamSink = Stream.CreateSink<string>();
        List<string> received = [];
        using IListener listener = releasedStreamSink.Listen(received.Add);

        MappedItems<string> mapped =
            Create(editsStream: editsStreamSink, count: 2)
                .Map(project: static key => "row " + key, onEvicted: releasedStreamSink.Send);

        _ = mapped.ItemsCell.Sample();
        using IListener disposerListener = triggerStreamSink.Listen(_ => mapped.Dispose());
        triggerStreamSink.Send(1);

        await Assert.That(received.OrderBy(keySelector: static row => row, comparer: StringComparer.Ordinal))
            .IsEquivalentTo(expected: ["row 1", "row 2"], ordering: CollectionOrdering.Matching);

        await Assert.That(mapped.ItemsCell.Sample()).IsEmpty();
    }

    // A disposal in the function of a lift runs in the drain, where a send throws. Thus, the
    // release goes in a posted action, as in a listener. Before, the release sent in the drain,
    // and the transaction failed after its last actions.
    [Test]
    public async Task ADisposalInTheFunctionOfALiftRunsCallbacksThatCanSend()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<int> triggerCellSink = Cell.CreateSink(0);
        StreamSink<string> releasedStreamSink = Stream.CreateSink<string>();
        List<string> received = [];
        using IListener listener = releasedStreamSink.Listen(received.Add);

        MappedItems<string> mapped =
            Create(editsStream: editsStreamSink, count: 2)
                .Map(project: static key => "row " + key, onEvicted: releasedStreamSink.Send);

        _ = mapped.Items.Sample();

        Cell<int> disposerCell = triggerCellSink.Lift(
            cell2: Cell.Constant(0),
            f: (trigger, _) =>
            {
                if (trigger == 1)
                {
                    mapped.Dispose();
                }

                return trigger;
            });

        using IListener disposerListener = disposerCell.Listen(static _ => { });
        triggerCellSink.Send(1);

        await Assert.That(received.OrderBy(keySelector: static row => row, comparer: StringComparer.Ordinal))
            .IsEquivalentTo(expected: ["row 1", "row 2"], ordering: CollectionOrdering.Matching);

        await Assert.That(mapped.Items.Sample()).IsEmpty();
        await Assert.That(triggerCellSink.Sample()).IsEqualTo(1);
    }
}
