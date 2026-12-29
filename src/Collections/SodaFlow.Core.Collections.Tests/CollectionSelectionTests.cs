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
///     Covers the parts of a selection that only the packages of the library see: the
///     requests of the user, and the router of the cells.
/// </summary>
public sealed class CollectionSelectionTests
{
    [Test]
    public async Task TheRequestsOfTheUserApplyAfterTheRequestsOfTheGraph()
    {
        StreamSink<SelectionEdit<int>> selectionsStreamSink = Stream.CreateSink<SelectionEdit<int>>();
        MultipleSelection<int> selection = Create(selectionsStreamSink);

        // The sequence of the sends is the opposite one.
        Transaction.RunVoid(() =>
        {
            selection.Select(SelectionEdit<int>.Toggle(3));
            selectionsStreamSink.Send(SelectionEdit<int>.Clear());
        });

        await Assert.That(Text(selection)).IsEqualTo("3");

        // Two requests of the user in one transaction apply in the sequence of the calls.
        Transaction.RunVoid(() =>
        {
            selection.Select(SelectionEdit<int>.Clear());
            selection.Select(SelectionEdit<int>.Select(1));
        });

        await Assert.That(Text(selection)).IsEqualTo("1");
    }

    [Test]
    public async Task AChangeNamesOnlyTheKeysThatEnterOrLeave()
    {
        StreamSink<SelectionEdit<int>> selectionsStreamSink = Stream.CreateSink<SelectionEdit<int>>();
        MultipleSelection<int> selection = Create(selectionsStreamSink);
        List<string> changes = [];

        using IListener listener =
            selection.ChangesStream.Listen(change =>
                changes.Add(string.Join(separator: ",", values: change.ChangedValues.OrderBy(static key => key))));

        selectionsStreamSink.Send(SelectionEdit<int>.Toggle(1));
        selectionsStreamSink.Send(SelectionEdit<int>.Select(1, 2, 9));
        selectionsStreamSink.Send(SelectionEdit<int>.Replace(2, 3));
        selectionsStreamSink.Send(SelectionEdit<int>.Deselect(1));
        selectionsStreamSink.Send(SelectionEdit<int>.SelectAll());

        await Assert.That(string.Join(separator: " | ", values: changes)).IsEqualTo("1 | 2 | 1,3 | 1,4");
    }

    // The keys of each kind of view answer a selection of one key with no search. The keys of a window have their own indexes.
    [Test]
    public async Task TheKeysOfAViewGiveTheIndexOfAKey()
    {
        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: ((int[])[3, 1, 4, 5, 9]).Select(static number =>
                    TestUtil.Item(number: number, name: "a", score: number % 2)));

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink =
            Cell.CreateSink(KeyOrder<int, ItemIdentity, ItemState>.By(static (_, state) => state.Score));

        ReactiveCollection<int, ItemIdentity, ItemState> sorted =
            CollectionViewUtility.SortByImpl(upstream: collection, orderCell: orderCellSink);

        ReactiveCollection<int, ItemIdentity, ItemState> window =
            CollectionViewUtility.SliceImpl(upstream: sorted, offset: 1, limit: 3);

        using IListener listener = window.KeysCell.Listen(static _ => { });
        await Assert.That(Agree(collection) && Agree(sorted) && Agree(window)).IsTrue();

        orderCellSink.Send(KeyOrder<int, ItemIdentity, ItemState>.ByDescending(static (_, state) => state.Score));
        await Assert.That(Agree(sorted) && Agree(window)).IsTrue();

        return;

        static bool Agree(ReactiveCollection<int, ItemIdentity, ItemState> view)
        {
            OrderedKeys<int, ItemIdentity, ItemState> keys = view.KeysCell.Sample();
            IIndexedItems<int> indexedKeys = keys;
            List<int> list = [.. keys];

            return Enumerable.Range(start: 0, count: 10).All(key => indexedKeys.IndexOf(key) == list.IndexOf(key));
        }
    }

    // A comparer that ignores case makes two spellings one key. A new spelling is a new value of the selection, and no key
    // entered or left.
    [Test]
    public async Task ANewSpellingNamesNoKey()
    {
        StreamSink<CollectionEdit<string, string, int>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, string, int>>();

        StreamSink<SelectionEdit<string>> selectionsStreamSink = Stream.CreateSink<SelectionEdit<string>>();

        MultipleSelection<string> selection =
            CollectionViewUtility.CreateMultipleSelectionImpl(
                collection: ReactiveCollection<string, string, int>.Create(
                    keySelector: static name => name,
                    keyEqualityComparer: StringComparer.OrdinalIgnoreCase,
                    initialItems:
                    [
                        new Item<string, int>(identity: "Anna", state: 0), new Item<string, int>(identity: "Ben", state: 0)
                    ],
                    editStreams: editsStreamSink),
                initialSelection: ["Anna", "Ben"],
                selectionsStreams: [selectionsStreamSink]);

        List<string> changes = [];

        using IListener listener =
            selection.ChangesStream.Listen(change =>
                changes.Add(
                    $"{string.Join(separator: ",", values: change.After.OrderBy(keySelector: static key => key, comparer: StringComparer.OrdinalIgnoreCase))}"
                    + $" names {change.ChangedValues.Count}"));

        // The request selects a key that the selection has, thus it changes nothing.
        Transaction.RunVoid(() =>
        {
            selectionsStreamSink.Send(SelectionEdit<string>.Select("BEN"));

            editsStreamSink.Send(
                CollectionEdit<string, string, int>.Remove("Anna")
                    .CombineWith(CollectionEdit<string, string, int>.Add(new Item<string, int>(identity: "anna", state: 0))));
        });

        await Assert.That(string.Join(separator: " | ", values: changes)).IsEqualTo("anna,Ben names 0");
    }

    [Test]
    public async Task TheRouterHoldsNoCellThatNothingReads()
    {
        CollectionSelection<int> selection = (CollectionSelection<int>)Create(Stream.Never<SelectionEdit<int>>());
        await Assert.That(selection.RoutedKeyCount).IsEqualTo(0);

        MakeCells(selection);
        await Assert.That(selection.RoutedKeyCount).IsEqualTo(2);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        selection.Select(SelectionEdit<int>.SelectAll());

        await Assert.That(selection.RoutedKeyCount).IsEqualTo(0);
    }

    private static MultipleSelection<int> Create(Stream<SelectionEdit<int>> selectionsStream) =>
        CollectionViewUtility.CreateMultipleSelectionImpl(
            collection: ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems: Enumerable.Range(start: 1, count: 4)
                    .Select(static number => TestUtil.Item(number: number, name: "a", score: 0))),
            initialSelection: [],
            selectionsStreams: [selectionsStream]);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void MakeCells(MultipleSelection<int> selection)
    {
        selection.IsSelectedCell(1);
        selection.IsSelectedCell(2);
    }

    private static string Text(MultipleSelection<int> selection) =>
        string.Join(separator: ",", values: selection.SelectedCell.Sample().OrderBy(static key => key));
}
