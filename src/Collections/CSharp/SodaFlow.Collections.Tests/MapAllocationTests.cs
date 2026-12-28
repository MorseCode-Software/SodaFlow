// The reference assemblies of net472 do not have the read of the bytes that a thread allocated, and the
// numbers below are for .NET 10. Thus, these tests are for net10.0 only, and the file is empty on each
// other target.

#if NET10_0_OR_GREATER

using System;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Bindable.ObjectModel;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     Holds the bytes of the paths of <c>Map</c> that must not allocate more: each
///     test measures the path with <c>Map</c> and the same view with no
///     <c>Map</c>, and asserts on the difference.
/// </summary>
/// <remarks>
///     <para>
///         The bytes of a view change with its own work, such as 5,064 against
///         4,752 bytes for one state edit at 1,000 and 10,000 rows. The difference
///         between the two paths does not change with it. Thus, each test gives the
///         two paths the same warm-up and the same edits.
///     </para>
///     <para>
///         The bytes of one job of a bindable list are in the tests of the
///         bindables. A one-way and a two-way bindable value do not change here.
///     </para>
/// </remarks>
public sealed class MapAllocationTests
{
    private const int WarmUpEdits = 200;
    private const int MeasuredEdits = 400;

    // The differences below come from this harness on the base of this change (release/start-7.0.0, with
    // ItemsCell and the smallest change of a window), on .NET 10, on 2026-12-28. Before, Map built the
    // list of the items and a set of the keys again at each move of the keys.
    private const long MoveInAPageBefore = 3_824;
    private const long ScrollOfOneRowBefore = 3_872;
    private const long PageTurnBefore = 6_224;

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

    private static ReactiveCollection<int, ItemIdentity, ItemState> Sorted(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream,
        int count) =>
        Create(editsStream: editsStream, count: count).SortBy(static (_, state) => state.Score);

    // The edits alternate. Thus, the key moves by one position at each edit, or each edit renames it.
    private static Action<int> Move(StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink) =>
        edit => editsStreamSink.Send(TestUtil.Score(key: 10, score: edit % 2 == 0 ? 115 : 100));

    private static Action<int> Rename(StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink) =>
        edit => editsStreamSink.Send(TestUtil.Rename(key: 10, name: edit % 2 == 0 ? "a" : "b"));

    // The first edits pay for the code that the runtime compiles and for each buffer that grows.
    private static long BytesForOneEdit(Action<int> edit)
    {
        for (int index = 0; index < WarmUpEdits; index++)
        {
            edit(index);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int index = 0; index < MeasuredEdits; index++)
        {
            edit(WarmUpEdits + index);
        }

        return (GC.GetAllocatedBytesForCurrentThread() - before) / MeasuredEdits;
    }

    // The view with a listener on its keys, which is the base of each path.
    private static long BytesOfTheView(
        Func<Stream<CollectionEdit<int, ItemIdentity, ItemState>>, ReactiveCollection<int, ItemIdentity, ItemState>>
            makeView,
        Func<StreamSink<CollectionEdit<int, ItemIdentity, ItemState>>, Action<int>> makeEdit)
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        using IListener keysListener = makeView(editsStreamSink).KeysCell.Listen(static _ => { });

        return BytesForOneEdit(makeEdit(editsStreamSink));
    }

    // The same view with Map, and a listener on ItemsCell, as a binding of the items has.
    private static long BytesOfTheMap(
        Func<Stream<CollectionEdit<int, ItemIdentity, ItemState>>, ReactiveCollection<int, ItemIdentity, ItemState>>
            makeView,
        Func<StreamSink<CollectionEdit<int, ItemIdentity, ItemState>>, Action<int>> makeEdit)
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        using MappedItems<object> rows = makeView(editsStreamSink).Map(static key => (object)key);
        using IListener itemsListener = rows.ItemsCell.Listen(static _ => { });

        return BytesForOneEdit(makeEdit(editsStreamSink));
    }

    // Path 1: a move with a reader of the items builds one array of the rows, and nothing else that grows
    // with the view. Before, it built a list of the rows and a set of the keys.
    [Test]
    [Arguments(1_000)]
    [Arguments(10_000)]
    public async Task AMoveWithAReaderCostsTheViewAndOneArrayOfTheRows(int count)
    {
        long forTheView = BytesOfTheView(makeView: stream => Sorted(editsStream: stream, count: count), makeEdit: Move);
        long forTheMap = BytesOfTheMap(makeView: stream => Sorted(editsStream: stream, count: count), makeEdit: Move);

        await Assert.That(forTheView).IsGreaterThan(0).Because("the measurement can see an allocation");
        await Assert.That(forTheMap - forTheView).IsLessThanOrEqualTo(8L * count + 2_048);
    }

    // Path 2: a move in a page of fifty rows.
    [Test]
    public async Task AMoveInAPageCostsNoMoreThanBefore()
    {
        long forTheView =
            BytesOfTheView(
                makeView: static stream => Sorted(editsStream: stream, count: 1_000).Take(50),
                makeEdit: Move);

        long forTheMap =
            BytesOfTheMap(
                makeView: static stream => Sorted(editsStream: stream, count: 1_000).Take(50),
                makeEdit: Move);

        await Assert.That(forTheMap - forTheView).IsLessThanOrEqualTo(MoveInAPageBefore);
    }

    // Path 3: a state edit that moves no key gives no change of the rows, thus Map adds nothing to the
    // view. Before the rows followed the node of KeysCell, a second node on the results of the stage cost
    // 80 bytes here.
    [Test]
    [Arguments(1_000)]
    [Arguments(10_000)]
    public async Task AStateEditThatMovesNoKeyCostsNothingOverTheView(int count)
    {
        long forTheView = BytesOfTheView(makeView: stream => Sorted(editsStream: stream, count: count), makeEdit: Rename);
        long forTheMap = BytesOfTheMap(makeView: stream => Sorted(editsStream: stream, count: count), makeEdit: Rename);

        await Assert.That(forTheView).IsGreaterThan(0).Because("the measurement can see an allocation");
        await Assert.That(forTheMap - forTheView).IsLessThanOrEqualTo(0);
    }

    // Path 4: a scroll of a slice by one row is a diff, and a page turn is a reset.
    [Test]
    [Arguments(1)]
    [Arguments(50)]
    public async Task AScrollOfASliceCostsNoMoreThanBefore(int rows)
    {
        long forTheView = BytesOfASlice(rows: rows, withMap: false);
        long forTheMap = BytesOfASlice(rows: rows, withMap: true);

        await Assert.That(forTheMap - forTheView).IsLessThanOrEqualTo(rows == 1 ? ScrollOfOneRowBefore : PageTurnBefore);

        return;

        static long BytesOfASlice(int rows, bool withMap)
        {
            CellSink<int> offsetCellSink = Cell.CreateSink(0);

            ReactiveCollection<int, ItemIdentity, ItemState> pageCollection =
                Sorted(editsStream: Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>(), count: 1_000)
                    .Slice(offsetCell: offsetCellSink, limitCell: Cell.Constant(50));

            Action<int> scroll = edit => offsetCellSink.Send(edit % 2 == 0 ? rows : 0);

            if (!withMap)
            {
                using IListener keysListener = pageCollection.KeysCell.Listen(static _ => { });

                return BytesForOneEdit(scroll);
            }

            using MappedItems<object> mapped = pageCollection.Map(static key => (object)key);
            using IListener itemsListener = mapped.ItemsCell.Listen(static _ => { });

            return BytesForOneEdit(scroll);
        }
    }

    // Path 5: a bindable list reads ListChangesStream only, thus a move costs the size of the change and not
    // the size of the view. With BindingScheduler.Immediate, the job of the list runs in the edit, and the
    // handler gets the arguments of one event.
    [Test]
    public async Task AMoveWithABindableListCostsTheSameAtEachSize()
    {
        long small = BytesOverTheView(1_000);
        long large = BytesOverTheView(10_000);

        await Assert.That(small).IsLessThanOrEqualTo(1_024);
        await Assert.That(large).IsLessThanOrEqualTo(1_024);
        await Assert.That(Math.Abs(large - small)).IsLessThanOrEqualTo(1_024);

        return;

        static long BytesOverTheView(int count)
        {
            long forTheView = BytesOfTheView(makeView: stream => Sorted(editsStream: stream, count: count), makeEdit: Move);

            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
                Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

            using MappedItems<object> rows = Sorted(editsStream: editsStreamSink, count: count).Map(static key => (object)key);
            using IBindableList<object> boundRows = new BindableFactory(BindingScheduler.Immediate).CreateList(rows);
            boundRows.CollectionChanged += static (_, _) => { };

            return BytesForOneEdit(Move(editsStreamSink)) - forTheView;
        }
    }
}
#endif
