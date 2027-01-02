using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     A new offset or a new limit of a slice. When the two windows share
///     sufficient keys, the slice lists the keys that enter and leave. A larger
///     change is a reset.
/// </summary>
public sealed class SliceScrollTests
{
    /// <summary>
    ///     A slice of three keys over the keys 0 to 7, sorted by key, with a cell
    ///     for each bound. Each change that the slice sends goes to the list.
    /// </summary>
    private sealed class Scroll
    {
        internal Scroll(int offset, int limit, int count = 8)
        {
            this.EditsStreamSink = Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();
            this.OffsetCellSink = Cell.CreateSink(offset);
            this.LimitCellSink = Cell.CreateSink(limit);
            this.OrderCellSink = Cell.CreateSink(KeyOrder<int, ItemIdentity, ItemState>.ByKey());

            ReactiveCollection<int, ItemIdentity, ItemState> collection =
                ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                    keySelector: TestUtil.KeyOf,
                    initialItems: Enumerable.Range(start: 0, count: count)
                        .Select(static n => TestUtil.Item(number: n, name: $"n{n}", score: n)),
                    this.EditsStreamSink);

            this.Window =
                CollectionViewUtility.SliceImpl(
                    upstream: CollectionViewUtility.SortByImpl(upstream: collection, orderCell: this.OrderCellSink),
                    offsetCell: this.OffsetCellSink,
                    limitCell: this.LimitCellSink);

            this.Listener = this.Window.KeyChangesStream.Listen(this.Changes.Add);
        }

        internal StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> EditsStreamSink { get; }

        internal CellSink<int> OffsetCellSink { get; }

        internal CellSink<int> LimitCellSink { get; }

        internal CellSink<KeyOrder<int, ItemIdentity, ItemState>> OrderCellSink { get; }

        private ReactiveCollection<int, ItemIdentity, ItemState> Window { get; }

        internal List<CollectionViewChange<int, ItemIdentity, ItemState>> Changes { get; } = [];

        // The test that makes this disposes it.
        private IListener Listener { get; }

        internal List<int> Keys => TestUtil.Keys(this.Window.KeysCell.Sample());

        /// <summary>The last change.</summary>
        internal CollectionViewChange<int, ItemIdentity, ItemState> LastChange =>
            // ReSharper disable once UseIndexFromEndExpression - .NET Framework has no System.Index.
            this.Changes[this.Changes.Count - 1];

        /// <summary>The operations of the last change, or "reset".</summary>
        internal List<string> Last =>
            this.LastChange.IsReset ? ["reset"] : [.. this.LastChange.Operations.Select(Describe)];

        internal void Stop() => this.Listener.Dispose();
    }

    private static string Describe(ViewOperation<int> operation) =>
        operation switch
        {
            ViewInsert<int> insert => $"ViewInsert:{insert.Key}@{insert.Index}",
            ViewRemove<int> remove => $"ViewRemove:{remove.Key}@{remove.Index}",
            ViewMove<int> move => $"ViewMove:{move.Key}@{move.FromIndex}->{move.ToIndex}",
            ViewUpdate<int> update => $"ViewUpdate:{update.Key}@{update.Index}",
            _ => operation.GetType().Name
        };

    /// <summary>
    ///     A scroll by one key gives one removal and one insert, in each direction.
    ///     The two keys that stay get no operation.
    /// </summary>
    [Test]
    public async Task AScrollByOneKeyGivesOneRemovalAndOneInsert()
    {
        Scroll scroll = new(offset: 0, limit: 3);

        scroll.OffsetCellSink.Send(1);
        List<string> down = scroll.Last;

        scroll.OffsetCellSink.Send(0);
        List<string> up = scroll.Last;

        scroll.Stop();

        using (Assert.Multiple())
        {
            await Assert.That(down)
                .IsEquivalentTo(expected: ["ViewRemove:0@0", "ViewInsert:3@2"], ordering: CollectionOrdering.Matching);

            await Assert.That(up)
                .IsEquivalentTo(expected: ["ViewRemove:3@2", "ViewInsert:0@0"], ordering: CollectionOrdering.Matching);

            await Assert.That(scroll.Keys).IsEquivalentTo(expected: [0, 1, 2], ordering: CollectionOrdering.Matching);
        }
    }

    /// <summary>A page turn shares no key, and it is a reset.</summary>
    [Test]
    public async Task APageTurnIsAReset()
    {
        Scroll scroll = new(offset: 0, limit: 3);

        scroll.OffsetCellSink.Send(3);
        scroll.Stop();

        using (Assert.Multiple())
        {
            await Assert.That(scroll.Last).IsEquivalentTo(expected: ["reset"], ordering: CollectionOrdering.Matching);
            await Assert.That(scroll.Keys).IsEquivalentTo(expected: [3, 4, 5], ordering: CollectionOrdering.Matching);
        }
    }

    /// <summary>
    ///     A new limit alone changes the window at its end. The keys that enter go
    ///     in from the first position, and the keys that leave go out from the last.
    ///     A limit that removes over half of the window is a reset.
    /// </summary>
    [Test]
    public async Task ANewLimitAddsOrRemovesKeysAtTheEnd()
    {
        Scroll scroll = new(offset: 2, limit: 3);

        scroll.LimitCellSink.Send(5);
        List<string> grows = scroll.Last;

        scroll.LimitCellSink.Send(3);
        List<string> shrinks = scroll.Last;

        // Four of five keys leave, over half of the window.
        scroll.LimitCellSink.Send(5);
        scroll.LimitCellSink.Send(1);
        List<string> resets = scroll.Last;

        scroll.Stop();

        using (Assert.Multiple())
        {
            await Assert.That(grows)
                .IsEquivalentTo(expected: ["ViewInsert:5@3", "ViewInsert:6@4"], ordering: CollectionOrdering.Matching);

            await Assert.That(shrinks)
                .IsEquivalentTo(expected: ["ViewRemove:6@4", "ViewRemove:5@3"], ordering: CollectionOrdering.Matching);

            await Assert.That(resets).IsEquivalentTo(expected: ["reset"], ordering: CollectionOrdering.Matching);
            await Assert.That(scroll.Keys).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
        }
    }

    /// <summary>
    ///     A window at the end of the keys. A scroll that keeps one key removes the
    ///     other one. A window that then holds no key, and one that moves further,
    ///     share no key: the first is a reset, and the second sends nothing.
    /// </summary>
    [Test]
    public async Task AWindowAtTheEndOfTheKeysGivesOperationsOrNothing()
    {
        Scroll scroll = new(offset: 6, limit: 5);

        scroll.OffsetCellSink.Send(7);
        List<string> first = scroll.Last;

        scroll.OffsetCellSink.Send(20);
        List<string> empty = scroll.Last;
        int count = scroll.Changes.Count;

        scroll.OffsetCellSink.Send(30);
        scroll.Stop();

        using (Assert.Multiple())
        {
            await Assert.That(first)
                .IsEquivalentTo(expected: ["ViewRemove:6@0"], ordering: CollectionOrdering.Matching);

            await Assert.That(empty).IsEquivalentTo(expected: ["reset"], ordering: CollectionOrdering.Matching);
            await Assert.That(scroll.Changes.Count).IsEqualTo(count);
            await Assert.That(scroll.Keys).IsEmpty();
        }
    }

    /// <summary>A negative offset counts as zero, as at a reset.</summary>
    [Test]
    public async Task ANegativeOffsetCountsAsZero()
    {
        Scroll scroll = new(offset: 1, limit: 3);

        scroll.OffsetCellSink.Send(-1);
        scroll.Stop();

        using (Assert.Multiple())
        {
            await Assert.That(scroll.Last)
                .IsEquivalentTo(expected: ["ViewRemove:3@2", "ViewInsert:0@0"], ordering: CollectionOrdering.Matching);

            await Assert.That(scroll.Keys).IsEquivalentTo(expected: [0, 1, 2], ordering: CollectionOrdering.Matching);
        }
    }

    /// <summary>
    ///     A scroll with no change from above moves keys and changes the members,
    ///     and carries no edit. Each side has the keys of its window.
    /// </summary>
    [Test]
    public async Task AScrollGivesTheFlagsAndTheSidesOfItsWindows()
    {
        Scroll scroll = new(offset: 0, limit: 3);

        scroll.OffsetCellSink.Send(1);
        scroll.Stop();

        CollectionViewChange<int, ItemIdentity, ItemState> change = scroll.LastChange;

        using (Assert.Multiple())
        {
            await Assert.That(change.IsReset).IsFalse();
            await Assert.That(change.MovesKeys).IsTrue();
            await Assert.That(change.ChangesMembership).IsTrue();
            await Assert.That(change.Edit).IsNull();

            await Assert.That(change.Before.Identities.Keys.OrderBy(static key => key))
                .IsEquivalentTo(expected: [0, 1, 2], ordering: CollectionOrdering.Matching);

            await Assert.That(change.After.Identities.Keys.OrderBy(static key => key))
                .IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
        }
    }

    /// <summary>
    ///     A scroll and an edit in one transaction. The key that stays and that
    ///     the edit changes gets its update. A key that the edit replaces gets a
    ///     removal and an insert.
    /// </summary>
    [Test]
    public async Task AScrollWithAnEditGivesTheOperationsOfEach()
    {
        Scroll updated = new(offset: 0, limit: 3);

        Transaction.RunVoid(() =>
        {
            updated.EditsStreamSink.Send(
                CollectionEdit<int, ItemIdentity, ItemState>.Update(
                    key: 2,
                    transform: static state => state with { Name = "new" }));

            updated.OffsetCellSink.Send(1);
        });

        updated.Stop();

        Scroll replaced = new(offset: 0, limit: 3);

        Transaction.RunVoid(() =>
        {
            replaced.EditsStreamSink.Send(
                TestUtil.Remove(2).CombineWith(TestUtil.Add(TestUtil.Item(number: 2, name: "new", score: 2))));

            replaced.OffsetCellSink.Send(1);
        });

        replaced.Stop();

        using (Assert.Multiple())
        {
            await Assert.That(updated.Last)
                .IsEquivalentTo(
                    expected: ["ViewRemove:0@0", "ViewInsert:3@2", "ViewUpdate:2@1"],
                    ordering: CollectionOrdering.Matching);

            await Assert.That(replaced.Last)
                .IsEquivalentTo(
                    expected: ["ViewRemove:2@2", "ViewRemove:0@0", "ViewInsert:2@1", "ViewInsert:3@2"],
                    ordering: CollectionOrdering.Matching);

            await Assert.That(replaced.Keys).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
        }
    }

    /// <summary>
    ///     The operations of a scroll come at the first read. Two threads that read
    ///     them at one time get the same operations, and each one is correct.
    /// </summary>
    [Test]
    public async Task TwoThreadsThatReadTheOperationsOfAScrollGetTheSameOperations()
    {
        Scroll scroll = new(offset: 0, limit: 40, count: 100);

        scroll.OffsetCellSink.Send(5);
        scroll.Stop();

        CollectionViewChange<int, ItemIdentity, ItemState> change = scroll.LastChange;
        int count = change.Operations.Count;

        using Barrier barrier = new(participantCount: 2);

        List<string>[] read = await Task.WhenAll(
            Task.Run(Read),
            Task.Run(Read));

        List<string> expected =
        [
            .. Enumerable.Range(start: 0, count: 5).Select(static n => $"ViewRemove:{4 - n}@{4 - n}"),
            .. Enumerable.Range(start: 0, count: 5).Select(static n => $"ViewInsert:{40 + n}@{35 + n}")
        ];

        using (Assert.Multiple())
        {
            await Assert.That(count).IsEqualTo(10);
            await Assert.That(read[0]).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
            await Assert.That(read[1]).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
        }

        return;

        List<string> Read()
        {
            // ReSharper disable once AccessToDisposedClosure - The two tasks end before the barrier goes.
            barrier.SignalAndWait();

            return [.. change.Operations.Select(Describe)];
        }
    }

    /// <summary>
    ///     A slice below a slice. An edit of a key out of the upper window gives no
    ///     change from the upper slice, and its keys take a new version. A scroll of
    ///     the lower slice after it is still a list of operations.
    /// </summary>
    [Test]
    [Arguments("update")]
    [Arguments("a new score in the same place")]
    [Arguments("a move far out of the window")]
    public async Task AScrollOfASliceBelowASliceAfterAnEditOutOfTheUpperWindowGivesOperations(string edit)
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<int> offsetCellSink = Cell.CreateSink(0);

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: Enumerable.Range(start: 0, count: 101)
                    .Select(static n => TestUtil.Item(number: n, name: $"n{n}", score: n)),
                editsStreamSink);

        // The upper window holds the scores 100 to 41, and the lower window the first 20 of them.
        ReactiveCollection<int, ItemIdentity, ItemState> lower =
            CollectionViewUtility.SliceImpl(
                upstream: CollectionViewUtility.SliceImpl(
                    upstream: CollectionViewUtility.SortByImpl(
                        upstream: collection,
                        selector: static (_, state) => state.Score,
                        sortComparer: Comparer<int>.Default,
                        keyComparer: Comparer<int>.Default,
                        isDescending: true),
                    offset: 0,
                    limit: 60),
                offsetCell: offsetCellSink,
                limitCell: Cell.Constant(20));

        List<CollectionViewChange<int, ItemIdentity, ItemState>> changes = [];

        using (lower.KeyChangesStream.Listen(changes.Add))
        {
            editsStreamSink.Send(
                edit switch
                {
                    "update" => CollectionEdit<int, ItemIdentity, ItemState>.Update(
                        key: 0,
                        transform: static state => state with { Name = "new" }),
                    "a new score in the same place" => TestUtil.Score(key: 0, score: -1),
                    _ => TestUtil.Score(key: 5, score: 20)
                });

            offsetCellSink.Send(1);
        }

        using (Assert.Multiple())
        {
            await Assert.That(changes.Count).IsEqualTo(1);
            await Assert.That(changes[0].IsReset).IsFalse();

            await Assert.That(changes[0].Operations.Select(Describe))
                .IsEquivalentTo(expected: ["ViewRemove:100@0", "ViewInsert:80@19"], ordering: CollectionOrdering.Matching);

            await Assert.That(TestUtil.Keys(lower.KeysCell.Sample()))
                .IsEquivalentTo(expected: Enumerable.Range(start: 80, count: 20).Reverse(), ordering: CollectionOrdering.Matching);
        }
    }

    /// <summary>A new order above the slice in the transaction of a scroll is a reset, as before.</summary>
    [Test]
    public async Task AScrollWithAResetFromAboveIsAReset()
    {
        Scroll scroll = new(offset: 0, limit: 3);

        Transaction.RunVoid(() =>
        {
            scroll.OrderCellSink.Send(KeyOrder<int, ItemIdentity, ItemState>.ByKeyDescending());
            scroll.OffsetCellSink.Send(1);
        });

        scroll.Stop();

        using (Assert.Multiple())
        {
            await Assert.That(scroll.Last).IsEquivalentTo(expected: ["reset"], ordering: CollectionOrdering.Matching);
            await Assert.That(scroll.Keys).IsEquivalentTo(expected: [6, 5, 4], ordering: CollectionOrdering.Matching);
        }
    }
}
