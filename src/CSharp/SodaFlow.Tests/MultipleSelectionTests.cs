using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

/// <summary>
///     Covers a selection of several items of a list. The tests of the collections
///     package cover a selection of several items of a collection.
/// </summary>
public sealed class MultipleSelectionTests
{
    // Random lists with equal items, and random requests from two streams. Each second transaction has the two together.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASelectionFollowsAModelOfItsList(bool hasIdComparer)
    {
        for (int seed = 0; seed < 60; seed++)
        {
            Random random = new(seed);
            IEqualityComparer<Item> comparer = hasIdComparer ? new IdComparer() : EqualityComparer<Item>.Default;
            CellSink<IReadOnlyList<Item>> itemsCellSink = Cell.CreateSink(NewList(random));
            StreamSink<SelectionEdit<Item>> firstStreamSink = Stream.CreateSink<SelectionEdit<Item>>();
            StreamSink<SelectionEdit<Item>> secondStreamSink = Stream.CreateSink<SelectionEdit<Item>>();
            Item[] initialItems = [NewItem(random), NewItem(random), NewItem(random)];

            MultipleSelection<Item> selection =
                MultipleSelection.Create(
                    itemsCell: itemsCellSink,
                    initialSelection: initialItems,
                    comparer: comparer,
                    firstStreamSink,
                    secondStreamSink);

            Item[] rows =
            [
                .. Enumerable.Range(start: 0, count: 8)
                    .SelectMany(static id => ((int[])[0, 1]).Select(score => new Item(Id: id, Score: score)))
            ];

            List<bool>[] heard = [.. rows.Select(static _ => new List<bool>())];

            IListener[] listeners =
                [.. rows.Select((row, index) => selection.IsSelectedCell(row).Updates().Listen(heard[index].Add))];

            List<Item> model = Valid(list: itemsCellSink.Sample(), wanted: initialItems);

            for (int step = 0; step < 50; step++)
            {
                IReadOnlyList<Item>? newList = random.Next(2) == 0 ? NewList(random) : null;
                List<SelectionEdit<Item>> edits = [];
                List<Item> before = model;
                IReadOnlyList<Item> list = newList ?? itemsCellSink.Sample();
                model = Valid(list: list, wanted: model);

                for (int request = 0; request < 2; request++)
                {
                    (SelectionEdit<Item> edit, IEnumerable<Item> after) = NewRequest(list: list, selected: model);
                    edits.Add(edit);
                    model = Valid(list: list, wanted: after);
                }

                Transaction.RunVoid(() =>
                {
                    secondStreamSink.Send(edits[1]);

                    if (newList is not null)
                    {
                        itemsCellSink.Send(newList);
                    }

                    firstStreamSink.Send(edits[0]);
                });

                SelectedValues<Item> selected = selection.SelectedCell.Sample();
                await Assert.That(Text(selected)).IsEqualTo(Text(model));
                await Assert.That(selected.Count).IsEqualTo(model.Count);

                // The selection has the objects of the list, and not equal ones.
                await Assert.That(selected.All(item => list.Any(other => ReferenceEquals(objA: item, objB: other)))).IsTrue();

                for (int index = 0; index < rows.Length; index++)
                {
                    bool wasSelected = before.Contains(value: rows[index], comparer: comparer);
                    bool isSelected = model.Contains(value: rows[index], comparer: comparer);
                    await Assert.That(heard[index].Count).IsEqualTo(wasSelected == isSelected ? 0 : 1);
                    await Assert.That(selection.IsSelectedCell(rows[index]).Sample()).IsEqualTo(isSelected);
                    heard[index].Clear();
                }
            }

            GC.KeepAlive(listeners);

            continue;

            List<Item> Valid(IEnumerable<Item> list, IEnumerable<Item> wanted)
            {
                HashSet<Item> set = [with(comparer: comparer), .. wanted];

                return [.. list.Where(set.Contains).Distinct(comparer)];
            }

            (SelectionEdit<Item> Edit, IEnumerable<Item> After) NewRequest(
                IEnumerable<Item> list,
                IReadOnlyCollection<Item> selected)
            {
                Item[] some = [.. Enumerable.Range(start: 0, count: 1 + random.Next(3)).Select(_ => NewItem(random))];

                return random.Next(7) switch
                {
                    0 => (SelectionEdit<Item>.Select(some), selected.Concat(some)),
                    1 => (SelectionEdit<Item>.Deselect(some),
                        selected.Where(item => !some.Contains(value: item, comparer: comparer))),
                    2 => (SelectionEdit<Item>.Replace(some), some),
                    3 => (SelectionEdit<Item>.Clear(), []),
                    4 => (SelectionEdit<Item>.SelectAll(), list),
                    5 => (SelectionEdit<Item>.Clear().Then(SelectionEdit<Item>.Toggle(some[0])), [some[0]]),
                    _ => (SelectionEdit<Item>.Toggle(some[0]),
                        selected.Contains(value: some[0], comparer: comparer)
                            ? selected.Where(item => !comparer.Equals(x: item, y: some[0]))
                            : selected.Append(some[0]))
                };
            }
        }
    }

    // With the default comparer, a record with a different field is a different item. A comparer of the id keeps it.
    [Test]
    public async Task AnEditedItemStaysSelectedOnlyWithAComparerOfItsId()
    {
        CellSink<IReadOnlyList<Item>> itemsCellSink =
            Cell.CreateSink<IReadOnlyList<Item>>([new Item(Id: 1, Score: 0), new Item(Id: 2, Score: 0)]);

        Item[] initialSelection = [new(Id: 1, Score: 0)];
        MultipleSelection<Item> byValue = MultipleSelection.Create(itemsCell: itemsCellSink, initialSelection: initialSelection);

        MultipleSelection<Item> byId =
            MultipleSelection.Create(itemsCell: itemsCellSink, initialSelection: initialSelection, comparer: new IdComparer());

        List<string> values = [];
        List<bool> cellValues = [];
        using IListener listener = byId.SelectedCell.Updates().Listen(selected => values.Add(Text(selected)));
        using IListener cellListener = byId.IsSelectedCell(new Item(Id: 1, Score: 9)).Updates().Listen(cellValues.Add);
        using IListener byValueListener = byValue.SelectedCell.Listen(static _ => { });

        itemsCellSink.Send([new Item(Id: 1, Score: 5), new Item(Id: 2, Score: 0)]);

        await Assert.That(byValue.SelectedCell.Sample().Count).IsEqualTo(0);

        // The selection has the new object, and the item did not enter or leave.
        await Assert.That(string.Join(separator: " | ", values: values)).IsEqualTo("1:5");
        await Assert.That(cellValues).IsEmpty();
    }

    // The comparer of the id finds the two values equal, thus only the values tell that the selected one is new.
    [Test]
    public async Task ANewValueOfASelectedStructComesToTheSelection()
    {
        CellSink<IReadOnlyList<StructItem>> itemsCellSink =
            Cell.CreateSink<IReadOnlyList<StructItem>>([new StructItem(Id: 1, Score: 0)]);

        MultipleSelection<StructItem> selection =
            MultipleSelection.Create(
                itemsCell: itemsCellSink,
                initialSelection: [new StructItem(Id: 1, Score: 0)],
                comparer: new StructIdComparer());

        int updates = 0;
        using IListener listener = selection.SelectedCell.Updates().Listen(_ => updates++);

        itemsCellSink.Send([new StructItem(Id: 1, Score: 5)]);
        await Assert.That(selection.SelectedCell.Sample().Single().Score).IsEqualTo(5);

        itemsCellSink.Send([new StructItem(Id: 2, Score: 0), new StructItem(Id: 1, Score: 5)]);
        await Assert.That(updates).IsEqualTo(1);
    }

    [Test]
    public async Task EqualItemsOfAListAreOneItem()
    {
        StreamSink<SelectionEdit<string>> selectionsStreamSink = Stream.CreateSink<SelectionEdit<string>>();

        MultipleSelection<string> selection =
            MultipleSelection.Create(
                itemsCell: Cell.Constant<IReadOnlyList<string>>(["a", "b", "a", "c"]),
                initialSelection: [],
                selectionsStreamSink);

        using IListener listener = selection.SelectedCell.Listen(static _ => { });
        selectionsStreamSink.Send(SelectionEdit<string>.SelectAll());
        await Assert.That(selection.SelectedCell.Sample().Count).IsEqualTo(3);
        selectionsStreamSink.Send(SelectionEdit<string>.Toggle("a"));

        await Assert.That(
                selection.SelectedCell.Sample().OrderBy(keySelector: static item => item, comparer: StringComparer.Ordinal))
            .IsEquivalentTo(expected: ["b", "c"], ordering: CollectionOrdering.Matching);
    }

    // A button that removes the selected tags: the list depends on the selection, and the selection on the list.
    [Test]
    public async Task ASelectionCanBeBuiltInALoopBlock()
    {
        StreamSink<Unit> removesStreamSink = Stream.CreateSink<Unit>();

        (Cell<IReadOnlyList<string>> tagsCell, MultipleSelection<string> selection) =
            Cell.Loop<IReadOnlyList<string>>()
                .WithCaptures(tagsCellLoop =>
                {
                    MultipleSelection<string> made =
                        MultipleSelection.Create(itemsCell: tagsCellLoop.AsCell(), initialSelection: ["a", "c", "z"]);

                    Cell<IReadOnlyList<string>> definedCell =
                        removesStreamSink
                            .Snapshot(
                                cell1: made.SelectedCell,
                                cell2: tagsCellLoop.AsCell(),
                                f: static IReadOnlyList<string> (_, selected, tags) =>
                                    [.. tags.Where(tag => !selected.Contains(tag))])
                            .Hold(["a", "b", "c"]);

                    return (Cell: definedCell, Captures: made);
                });

        await Assert.That(selection.SelectedCell.Sample().Count).IsEqualTo(2);
        removesStreamSink.Send(Unit.Value);
        await Assert.That(string.Join(separator: ",", values: tagsCell.Sample())).IsEqualTo("b");
        await Assert.That(selection.SelectedCell.Sample().Count).IsEqualTo(0);
    }

    // A list in a cell can be long, and a transaction that selects nothing must not walk it.
    [Test]
    public async Task ANewListWithNoSelectedItemIsNotRead()
    {
        CountedList list = new();
        CellSink<IReadOnlyList<string>> itemsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["a"]);
        MultipleSelection<string> selection = MultipleSelection.Create(itemsCell: itemsCellSink, initialSelection: []);
        using IListener listener = selection.SelectedCell.Listen(static _ => { });

        itemsCellSink.Send(list);

        await Assert.That(list.Reads).IsEqualTo(0);
    }

    [Test]
    public async Task ANullArgumentThrowsAtTheCall()
    {
        Cell<IReadOnlyList<string>> itemsCell = Cell.Constant<IReadOnlyList<string>>(["a"]);

        // ReSharper disable NullableWarningSuppressionIsUsed - Testing for exception on null.
        ArgumentNullException? comparer =
            await Assert.That(() => MultipleSelection.Create(itemsCell: itemsCell, initialSelection: [], comparer: null!))
                .ThrowsExactly<ArgumentNullException>();

        ArgumentException? stream =
            await Assert.That(() =>
                    MultipleSelection.Create(itemsCell: itemsCell, initialSelection: [], (Stream<SelectionEdit<string>>)null!))
                .Throws<ArgumentException>();

        // ReSharper restore NullableWarningSuppressionIsUsed
        await Assert.That(comparer?.ParamName).IsEqualTo("comparer");
        await Assert.That(stream?.ParamName).IsEqualTo("selectionsStreams");
    }

    private static Item NewItem(Random random) => new(Id: random.Next(8), Score: random.Next(2));

    private static IReadOnlyList<Item> NewList(Random random) =>
        [.. Enumerable.Range(start: 0, count: random.Next(9)).Select(_ => NewItem(random))];

    private static string Text(IEnumerable<Item> items) =>
        string.Join(
            separator: ",",
            values: items.Select(static item => $"{item.Id}:{item.Score}")
                .OrderBy(keySelector: static text => text, comparer: StringComparer.Ordinal));

    private sealed record Item(int Id, int Score);

    private readonly record struct StructItem(int Id, int Score);

    /// <summary>Two items with one id are one item.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what the comparer compares.
    private sealed class IdComparer : IEqualityComparer<Item>
    {
        public bool Equals(Item? x, Item? y) => x?.Id == y?.Id;

        public int GetHashCode(Item obj) => obj.Id;
    }

    /// <summary>The same for the struct.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what the comparer compares.
    private sealed class StructIdComparer : IEqualityComparer<StructItem>
    {
        public bool Equals(StructItem x, StructItem y) => x.Id == y.Id;

        public int GetHashCode(StructItem obj) => obj.Id;
    }

    /// <summary>A list that counts the reads of its items.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what the list counts.
    private sealed class CountedList : IReadOnlyList<string>
    {
        internal int Reads { get; private set; }

        public int Count => 3;

        public string this[int index]
        {
            get
            {
                this.Reads++;

                return "a";
            }
        }

        public IEnumerator<string> GetEnumerator()
        {
            this.Reads++;

            return Enumerable.Repeat(element: "a", count: this.Count).GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => this.GetEnumerator();
    }
}
