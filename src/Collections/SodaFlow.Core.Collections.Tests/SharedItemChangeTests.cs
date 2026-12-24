using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     A fold reads the item edits of a stage, and other code can read the item
///     changes of the same stage. These tests hold that the two streams share one
///     item change in a transaction, and that a stage holds no item change after
///     the transaction.
/// </summary>
public sealed class SharedItemChangeTests
{
    private const int ItemCount = 10;

    /// <summary>
    ///     An edit gives the two streams the same item change, in each sequence of
    ///     their first reads and of their listeners.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task TheTwoItemStreamsOfAStageGetOneItemChangeForAnEdit(bool readTheChangesFirst)
    {
        using Graph graph = Graph.Build(readTheChangesFirst);

        graph.Edit(TestUtil.Score(key: 3, score: 13));

        await Assert.That(graph.Changes.Count).IsEqualTo(1);
        await Assert.That(graph.Edits.Count).IsEqualTo(1);
        await Assert.That(ReferenceEquals(objA: graph.Changes[0], objB: graph.Edits[0])).IsTrue();
        await Assert.That(graph.Changes[0].NewStates[3].Score).IsEqualTo(13);
    }

    /// <summary>
    ///     Each transaction makes its own item change, with the states of that
    ///     transaction.
    /// </summary>
    [Test]
    public async Task EachEditGetsAnItemChangeOfItsOwn()
    {
        using Graph graph = Graph.Build(readTheChangesFirst: true);

        graph.Edit(TestUtil.Score(key: 3, score: 13));
        graph.Edit(TestUtil.Score(key: 4, score: 14));

        await Assert.That(ReferenceEquals(objA: graph.Changes[0], objB: graph.Changes[1])).IsFalse();
        await Assert.That(ReferenceEquals(objA: graph.Changes[1], objB: graph.Edits[1])).IsTrue();
        await Assert.That(graph.Changes[1].NewStates.Keys.ToList()).IsEquivalentTo([4]);
        await Assert.That(graph.Edits[1].NewStates[4].Score).IsEqualTo(14);
    }

    /// <summary>
    ///     A reverse goes to the item changes and not to the item edits.
    /// </summary>
    [Test]
    public async Task AReverseGoesOnlyToTheItemChanges()
    {
        using Graph graph = Graph.Build(readTheChangesFirst: true);

        graph.Reverse();

        await Assert.That(graph.Changes.Count).IsEqualTo(1);
        await Assert.That(graph.Changes[0].IsReset).IsTrue();
        await Assert.That(graph.Edits.Count).IsEqualTo(0);
    }

    /// <summary>
    ///     A reader of the item changes that comes in the transaction of a reverse,
    ///     after the stage made no item change for it, gets the reset of the
    ///     reverse. The item edits do not get it.
    /// </summary>
    [Test]
    public async Task AReaderInTheTransactionOfAReverseGetsTheReset()
    {
        using Graph graph = Graph.Build(readTheChangesFirst: false, readTheEdits: true, readTheChanges: false);
        List<ItemChange<int, ItemIdentity, ItemState>> changes = [];
        IListener? changesListener = null;
        ReactiveCollection<int, ItemIdentity, ItemState> sorted = graph.Sorted;

        // Two maps rank this listener after the step of the stage. Thus, the step has the change, and
        // made no item change for it, when the reader comes.
        using IListener adderListener =
            sorted.KeyChangesStream.Map(static change => change)
                .Map(static change => change)
                .Listen(_ => changesListener ??= sorted.ItemChangesStream.Listen(changes.Add));

        graph.Reverse();

        using IListener listener = changesListener ?? throw new InvalidOperationException("The reverse made no listener.");

        await Assert.That(changes.Count).IsEqualTo(1);
        await Assert.That(changes[0].IsReset).IsTrue();
        await Assert.That(changes[0].NewStates.Count).IsEqualTo(ItemCount);
        await Assert.That(graph.Edits).IsEmpty();
    }

    /// <summary>
    ///     A reader of the item changes that comes in the transaction of an edit, and
    ///     replaces a reader of the same transaction, gets the item change one time.
    ///     The stage is linked and has no reader when the edit comes.
    /// </summary>
    [Test]
    public async Task AReaderThatReplacesAnotherInTheTransactionOfAnEditGetsTheItemChangeOneTime()
    {
        using Graph graph = Graph.Build(readTheChangesFirst: false, readTheEdits: false, readTheChanges: false);
        List<ItemChange<int, ItemIdentity, ItemState>> changes = [];
        IListener? changesListener = null;
        ReactiveCollection<int, ItemIdentity, ItemState> sorted = graph.Sorted;

        // The stage stays linked after its last reader goes, until the next change of the keys.
        sorted.ItemChangesStream.Listen(static _ => { }).Dispose();

        // Two maps rank this listener after the step of the stage. Thus, the step has the change, and
        // made no item change for it, when the readers come.
        using IListener adderListener =
            sorted.KeyChangesStream.Map(static change => change)
                .Map(static change => change)
                .Listen(_ =>
                {
                    if (changesListener is null)
                    {
                        sorted.ItemChangesStream.Listen(static _ => { }).Dispose();
                        changesListener = sorted.ItemChangesStream.Listen(changes.Add);
                    }
                });

        graph.Edit(TestUtil.Score(key: 3, score: 13));

        using IListener listener = changesListener ?? throw new InvalidOperationException("The edit made no listener.");

        await Assert.That(changes.Count).IsEqualTo(1);
        await Assert.That(changes[0].NewStates[3].Score).IsEqualTo(13);
    }

    /// <summary>
    ///     A transaction that fails gives the next transaction no item change of its
    ///     own. The two streams then share the item change of the next edit.
    /// </summary>
    [Test]
    public async Task AFailedTransactionLeavesTheNextEditItsOwnItemChange()
    {
        using Graph graph = Graph.Build(readTheChangesFirst: true);
        InvalidOperationException failure = new("The test fails this transaction.");
        bool[] fails = [true];
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editStreamSink = graph.EditStreamSink;

        using IListener throwerListener =
            graph.Sorted.ItemChangesStream.Listen(_ =>
            {
                if (fails[0])
                {
                    throw failure;
                }
            });

        await Assert.That(() => editStreamSink.Send(TestUtil.Score(key: 3, score: 13))).Throws<Exception>();

        fails[0] = false;
        graph.Changes.Clear();
        graph.Edits.Clear();

        graph.Edit(TestUtil.Score(key: 4, score: 14));

        await Assert.That(graph.Changes.Count).IsEqualTo(1);
        await Assert.That(ReferenceEquals(objA: graph.Changes[0], objB: graph.Edits[0])).IsTrue();
        await Assert.That(graph.Changes[0].NewStates.Keys.ToList()).IsEquivalentTo([4]);
    }

    /// <summary>
    ///     The stage forgets the item change at the end of the transaction, also when
    ///     the transaction fails. Thus, the item change and its snapshots can go.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AStageHoldsNoItemChangeAfterTheTransaction(bool fails)
    {
        using Graph graph = Graph.Build(readTheChangesFirst: true, keepsNothing: true);
        List<WeakReference> kept = [];

        using IListener keeperListener =
            graph.Sorted.ItemChangesStream.Listen(change =>
            {
                kept.Add(new WeakReference(change));

                if (fails)
                {
                    throw new InvalidOperationException("The test fails this transaction.");
                }
            });

        EditAndForget(graph: graph, fails: fails);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        await Assert.That(kept.Count).IsEqualTo(1);
        await Assert.That(kept[0].IsAlive).IsFalse();
    }

    /// <summary>
    ///     The item edits, first read in the transaction of an edit after the item
    ///     changes fired, still give each later edit the shared item change.
    /// </summary>
    [Test]
    public async Task AnItemEditsStreamFirstReadInTheTransactionOfAnEditSharesTheNextItemChange()
    {
        using Graph graph = Graph.Build(readTheChangesFirst: true, readTheEdits: false);
        List<ItemChange<int, ItemIdentity, ItemState>> edits = [];
        IListener? editsListener = null;

        Transaction.RunVoid(() =>
        {
            graph.Edit(TestUtil.Score(key: 3, score: 13));
            editsListener = graph.Sorted.ItemEditsStream.Listen(edits.Add);
        });

        using IListener listener = editsListener ?? throw new InvalidOperationException("The transaction made no listener.");

        graph.Edit(TestUtil.Score(key: 4, score: 14));

        // ReSharper disable UseIndexFromEndExpression - net472 has no System.Index.
        ItemChange<int, ItemIdentity, ItemState> last = edits[edits.Count - 1];

        await Assert.That(ReferenceEquals(objA: graph.Changes[graph.Changes.Count - 1], objB: last)).IsTrue();

        // ReSharper restore UseIndexFromEndExpression
        await Assert.That(last.NewStates.Keys.ToList()).IsEquivalentTo([4]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void EditAndForget(Graph graph, bool fails)
    {
        try
        {
            graph.Edit(TestUtil.Score(key: 3, score: 13));
        }
        catch (Exception) when (fails)
        {
            // The listener fails the transaction.
        }
    }

    /// <summary>A root, a sort by score, and a listener on each item stream of the sort.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what the graph holds, which IDisposable does not.
    private sealed class Graph : IDisposable
    {
        private readonly KeyOrder<int, ItemIdentity, ItemState> ascending;
        private readonly KeyOrder<int, ItemIdentity, ItemState> descending;
        private readonly List<IListener> listeners = [];
        private readonly CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink;
        private bool isDescending;

        private Graph(bool readTheChangesFirst, bool readTheEdits, bool readTheChanges, bool keepsNothing)
        {
            Func<ItemIdentity, ItemState, int> byScore = static (_, state) => state.Score;

            this.ascending =
                KeyOrder<int, ItemIdentity, ItemState>.By(selector: byScore, sortComparer: Comparer<int>.Default, isDescending: false);

            this.descending =
                KeyOrder<int, ItemIdentity, ItemState>.By(selector: byScore, sortComparer: Comparer<int>.Default, isDescending: true);

            this.orderCellSink = Cell.CreateSink(this.ascending);
            this.EditStreamSink = Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

            ReactiveCollection<int, ItemIdentity, ItemState> root =
                ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                    keySelector: TestUtil.KeyOf,
                    keyEqualityComparer: EqualityComparer<int>.Default,
                    initialItems:
                    [
                        .. Enumerable.Range(start: 0, count: ItemCount)
                            .Select(static number => TestUtil.Item(number: number, name: "n" + number, score: number))
                    ],
                    this.EditStreamSink);

            this.Sorted = CollectionViewUtility.SortByImpl(upstream: root, orderCell: this.orderCellSink);

            // A graph that keeps nothing reads the two streams and does not record what they send.
            Action<ItemChange<int, ItemIdentity, ItemState>> addChange = keepsNothing ? static _ => { } : this.Changes.Add;
            Action<ItemChange<int, ItemIdentity, ItemState>> addEdit = keepsNothing ? static _ => { } : this.Edits.Add;

            if (readTheChanges && readTheChangesFirst)
            {
                this.listeners.Add(this.Sorted.ItemChangesStream.Listen(addChange));
            }

            if (readTheEdits)
            {
                this.listeners.Add(this.Sorted.ItemEditsStream.Listen(addEdit));
            }

            if (readTheChanges && !readTheChangesFirst)
            {
                this.listeners.Add(this.Sorted.ItemChangesStream.Listen(addChange));
            }
        }

        internal ReactiveCollection<int, ItemIdentity, ItemState> Sorted { get; }

        internal StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> EditStreamSink { get; }

        internal List<ItemChange<int, ItemIdentity, ItemState>> Changes { get; } = [];

        internal List<ItemChange<int, ItemIdentity, ItemState>> Edits { get; } = [];

        public void Dispose()
        {
            foreach (IListener listener in this.listeners)
            {
                listener.Dispose();
            }
        }

        internal static Graph Build(
            bool readTheChangesFirst,
            bool readTheEdits = true,
            bool readTheChanges = true,
            bool keepsNothing = false) =>
            new(
                readTheChangesFirst: readTheChangesFirst,
                readTheEdits: readTheEdits,
                readTheChanges: readTheChanges,
                keepsNothing: keepsNothing);

        internal void Edit(CollectionEdit<int, ItemIdentity, ItemState> edit) => this.EditStreamSink.Send(edit);

        /// <summary>Sends the order of the sort in the other direction.</summary>
        internal void Reverse()
        {
            this.isDescending = !this.isDescending;
            this.orderCellSink.Send(this.isDescending ? this.descending : this.ascending);
        }
    }
}
