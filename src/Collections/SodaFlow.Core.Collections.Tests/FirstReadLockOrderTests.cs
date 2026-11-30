using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     Covers the members of a collection that their first read builds. They are
///     the keys and the key changes of the collection itself, and the snapshot,
///     the item changes, and the shape of a view. A first read takes only the
///     transaction lock.
/// </summary>
public sealed class FirstReadLockOrderTests
{
    private const string RootKeys = "the keys of the collection, from the two threads";

    private const string RootKeysAndAView = "the keys of the collection, and a view that the transaction builds";

    private const string ViewSnapshot = "the snapshot of a view";

    private const string ViewItemChanges = "the item changes of a view";

    private const string ViewShape = "the shape of a view";

    private const int Readers = 8;

    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);

    // Thread A reads the member first with no transaction open. Thread B holds a transaction, and
    // reads the member after thread A waits for a lock. Before, the member had a lock of its own.
    // Thread A took that lock and then waited for the transaction lock. Thread B held the
    // transaction lock and waited for the lock of the member.
    //
    // If this test fails, a stuck thread holds the transaction lock. The threads are background
    // threads, thus the process can still end, but each test after this one waits for that lock.
    [Test]
    [Arguments(RootKeys)]
    [Arguments(RootKeysAndAView)]
    [Arguments(ViewSnapshot)]
    [Arguments(ViewItemChanges)]
    [Arguments(ViewShape)]
    public async Task AFirstReadOutsideATransactionAndOneInsideItDoNotDeadlock(string member)
    {
        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create();

        // A view reads the key changes of the collection when it is built, which is the first read
        // of the keys of the collection. Thus, only a case of a view builds one before the reads.
        (Action outsideRead, Action insideRead) = member switch
        {
            RootKeys => (Read(() => collection.KeysCell), Read(() => collection.KeysCell)),
            RootKeysAndAView => (Read(() => collection.KeysCell.Sample()), Read(() => Filter(collection))),
            ViewSnapshot => OfView(view: Filter(collection), read: static view => view.SnapshotCell),
            ViewItemChanges => OfView(view: Filter(collection), read: static view => view.ItemChangesStream),
            ViewShape => OfView(view: Filter(collection), read: static view => view.ShapeCell),
            _ => throw new ArgumentOutOfRangeException(paramName: nameof(member), actualValue: member, message: null)
        };

        TaskCompletionSource<bool> inTransaction = new();
        TaskCompletionSource<bool> outsideReads = new();

        Thread outside = new(() =>
        {
            inTransaction.Task.Wait();
            outsideReads.SetResult(true);
            outsideRead();
        }) { IsBackground = true };

        Thread inside = new(() =>
            Transaction.RunVoid(() =>
            {
                inTransaction.SetResult(true);
                outsideReads.Task.Wait();
                WaitUntilBlocked(outside);
                insideRead();
            })) { IsBackground = true };

        outside.Start();
        inside.Start();

        bool outsideFinished = outside.Join(Watchdog);
        bool insideFinished = inside.Join(Watchdog);

        await Assert.That(outsideFinished).IsTrue().Because("the thread with no transaction is stuck");
        await Assert.That(insideFinished).IsTrue().Because("the thread in a transaction is stuck");
    }

    // Each reader misses the field while this thread holds the transaction lock, and then waits
    // for that lock. The first one in builds the value. Each other one must find it there, and
    // must not build a second value.
    [Test]
    public async Task ReadersThatMissTogetherGetOneValue()
    {
        ReactiveCollection<int, ItemIdentity, ItemState> view = Filter(Create());
        object?[] values = new object?[Readers];

        Thread[] readers =
        [
            .. Enumerable.Range(start: 0, count: Readers)
                .Select(index => new Thread(() => values[index] = view.SnapshotCell) { IsBackground = true })
        ];

        Transaction.RunVoid(() =>
        {
            foreach (Thread reader in readers)
            {
                reader.Start();
            }

            foreach (Thread reader in readers)
            {
                WaitUntilBlocked(reader);
            }
        });

        bool finished = readers.All(static reader => reader.Join(Watchdog));

        await Assert.That(finished).IsTrue();
        await Assert.That(values.Distinct().Count()).IsEqualTo(1);
        await Assert.That(ReferenceEquals(objA: values[0], objB: view.SnapshotCell)).IsTrue();
    }

    private static ReactiveCollection<int, ItemIdentity, ItemState> Create() =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems: [TestUtil.Item(number: 1, name: "one", score: 10)],
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>());

    private static ReactiveCollection<int, ItemIdentity, ItemState> Filter(
        ReactiveCollection<int, ItemIdentity, ItemState> collection) =>
        CollectionViewUtility.FilterImpl(
            upstream: collection,
            predicateCell: Cell.Constant<Func<ItemIdentity, ItemState, bool>>(static (_, state) => state.Score > 0));

    private static Action Read<T>(Func<T> read) => () => read();

    private static (Action OutsideRead, Action InsideRead) OfView<T>(
        ReactiveCollection<int, ItemIdentity, ItemState> view,
        Func<ReactiveCollection<int, ItemIdentity, ItemState>, T> read) =>
        (Read(() => read(view)), Read(() => read(view)));

    // A thread that waits for a lock is in this state. The limit is for a thread that finished,
    // or that the scheduler did not run in time. The test then proves less, and does not fail.
    private static void WaitUntilBlocked(Thread thread) =>
        SpinWait.SpinUntil(
            condition: () => !thread.IsAlive || (thread.ThreadState & ThreadState.WaitSleepJoin) != 0,
            timeout: TimeSpan.FromSeconds(2));
}
