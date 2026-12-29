using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Collections;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Tests the two-way property that shows if one row is selected. The selection is
///     in a collection, with the number of the row as the key and as the identity.
/// </summary>
public sealed class BindableIsSelectedTests
{
    [Test]
    public async Task AWriteSelectsOrDeselectsItsRowAndNoOtherOne()
    {
        MultipleSelection<int> selection = Rows().CreateMultipleSelection(initialSelection: [1]);
        BindableFactory factory = new(BindingScheduler.Immediate);
        using ITwoWayBindableValue<bool> first = factory.CreateIsSelected(selection: selection, value: 1);
        using ITwoWayBindableValue<bool> second = factory.CreateIsSelected(selection: selection, value: 2);

        await Assert.That((first.Value, second.Value)).IsEqualTo((true, false));

        second.Value = true;
        await Assert.That(Text(selection)).IsEqualTo("1,2");

        // A control can write the value that it has. That is not a toggle.
        second.Value = true;
        await Assert.That(Text(selection)).IsEqualTo("1,2");

        first.Value = false;
        await Assert.That(Text(selection)).IsEqualTo("2");
        await Assert.That((first.Value, second.Value)).IsEqualTo((false, true));
    }

    [Test]
    public async Task AChangeOfTheSelectionRaisesOnlyTheRowsThatChange()
    {
        StreamSink<SelectionEdit<int>> selectionsStreamSink = Stream.CreateSink<SelectionEdit<int>>();
        MultipleSelection<int> selection = Rows().CreateMultipleSelection(initialSelection: [1], selectionsStreamSink);
        BindableFactory factory = new(BindingScheduler.Immediate);
        List<string> raises = [];

        List<ITwoWayBindableValue<bool>> rows =
        [
            .. Enumerable.Range(start: 1, count: 4).Select(row => factory.CreateIsSelected(selection: selection, value: row))
        ];

        for (int index = 0; index < rows.Count; index++)
        {
            ITwoWayBindableValue<bool> row = rows[index];
            int number = index + 1;
            row.PropertyChanged += (_, _) => raises.Add($"{number} {row.Value}");
        }

        selectionsStreamSink.Send(SelectionEdit<int>.Replace(2, 3));

        await Assert.That(
                string.Join(
                    separator: ", ",
                    values: raises.OrderBy(keySelector: static raise => raise, comparer: StringComparer.Ordinal)))
            .IsEqualTo("1 False, 2 True, 3 True");

        rows.ForEach(static row => row.Dispose());
    }

    // The graph selects the row, and the check box does not show it yet. The user checks the box. A toggle then deselects
    // the row.
    [Test]
    public async Task ACheckOfABoxThatIsBehindTheGraphKeepsTheRowSelected()
    {
        StreamSink<SelectionEdit<int>> selectionsStreamSink = Stream.CreateSink<SelectionEdit<int>>();
        MultipleSelection<int> selection = Rows().CreateMultipleSelection(initialSelection: [], selectionsStreamSink);
        QueueScheduler scheduler = new();
        using ITwoWayBindableValue<bool> row = new BindableFactory(scheduler).CreateIsSelected(selection: selection, value: 2);
        await Assert.That(row.Value).IsFalse();

        selectionsStreamSink.Send(SelectionEdit<int>.Select(2));
        await Assert.That(row.Value).IsFalse();

        row.Value = true;
        scheduler.RunAll();

        await Assert.That(Text(selection)).IsEqualTo("2");
        await Assert.That(row.Value).IsTrue();
    }

    // The row was made with an old spelling of its key, which the comparer of the collection finds equal. A write selects the
    // key that the collection has now.
    [Test]
    public async Task ARowWithAnOldSpellingSelectsTheKeyOfTheCollection()
    {
        StreamSink<CollectionEdit<string, string, int>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, string, int>>();

        MultipleSelection<string> selection =
            ReactiveCollection<string, string, int>.Create(
                    keySelector: static name => name,
                    keyEqualityComparer: StringComparer.OrdinalIgnoreCase,
                    initialItems: [new Item<string, int>(identity: "Anna", state: 0)],
                    editsStreamSink)
                .CreateMultipleSelection(initialSelection: []);

        using ITwoWayBindableValue<bool> row =
            new BindableFactory(BindingScheduler.Immediate).CreateIsSelected(selection: selection, value: "Anna");

        editsStreamSink.Send(
            CollectionEdit<string, string, int>.Remove("Anna")
                .CombineWith(CollectionEdit<string, string, int>.Add(new Item<string, int>(identity: "ANNA", state: 0))));

        row.Value = true;

        await Assert.That(row.Value).IsTrue();
        await Assert.That(string.Join(separator: ",", values: selection.SelectedCell.Sample())).IsEqualTo("ANNA");

        // The key gets a new spelling while it is selected. The row stays selected, and an uncheck finds the key.
        editsStreamSink.Send(
            CollectionEdit<string, string, int>.Remove("ANNA")
                .CombineWith(CollectionEdit<string, string, int>.Add(new Item<string, int>(identity: "anna", state: 0))));

        await Assert.That(row.Value).IsTrue();
        row.Value = false;
        await Assert.That(selection.SelectedCell.Sample().Count).IsEqualTo(0);
    }

    // The same for a list with a comparer of the id. The row was made with an old object, and the selection gets the new one.
    [Test]
    public async Task ARowWithAnOldItemSelectsTheItemOfTheList()
    {
        CellSink<IReadOnlyList<Item<int, string>>> itemsCellSink =
            Cell.CreateSink<IReadOnlyList<Item<int, string>>>([new Item<int, string>(identity: 1, state: "old")]);

        MultipleSelection<Item<int, string>> selection =
            MultipleSelection.Create(itemsCell: itemsCellSink, initialSelection: [], comparer: new IdComparer());

        using ITwoWayBindableValue<bool> row =
            new BindableFactory(BindingScheduler.Immediate).CreateIsSelected(selection: selection, value: itemsCellSink.Sample()[0]);

        itemsCellSink.Send([new Item<int, string>(identity: 1, state: "new")]);
        row.Value = true;

        await Assert.That(row.Value).IsTrue();
        await Assert.That(selection.SelectedCell.Sample().Single().State).IsEqualTo("new");

        // The selected item gets a new object. The row stays selected, and the selection has the new object.
        itemsCellSink.Send([new Item<int, string>(identity: 1, state: "newer")]);
        await Assert.That(row.Value).IsTrue();
        await Assert.That(selection.SelectedCell.Sample().Single().State).IsEqualTo("newer");
    }

    // A view can show a row that left the collection for a moment.
    [Test]
    public async Task AWriteForARowThatTheCollectionDoesNotHaveGoesBack()
    {
        StreamSink<CollectionEdit<int, int, string>> editsStreamSink = Stream.CreateSink<CollectionEdit<int, int, string>>();
        MultipleSelection<int> selection = Rows(editsStreamSink).CreateMultipleSelection(initialSelection: [2]);

        using ITwoWayBindableValue<bool> row =
            new BindableFactory(BindingScheduler.Immediate).CreateIsSelected(selection: selection, value: 2);

        editsStreamSink.Send(CollectionEdit<int, int, string>.Remove(2));
        await Assert.That(row.Value).IsFalse();

        row.Value = true;
        await Assert.That(row.Value).IsFalse();
        await Assert.That(Text(selection)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task AWriteThatTheGraphThrowsOnGoesToTheHandlerOfTheFactory()
    {
        InvalidOperationException defect = new("The graph refused the row.");
        List<BindableWriteFailure> failures = [];
        BindableFactory factory = new(bindingScheduler: BindingScheduler.Immediate, handleWriteFailure: failures.Add);
        MultipleSelection<int> selection = Rows().CreateMultipleSelection(initialSelection: []);
        Cell<int> checkedCell = selection.SelectedCell.Map(selected => selected.Contains(3) ? throw defect : selected.Count);

        // The listener keeps the map linked, thus a change of the selection runs it.
        using IListener listener = checkedCell.Listen(static _ => { });
        using ITwoWayBindableValue<bool> row = factory.CreateIsSelected(selection: selection, value: 3);

        row.Value = true;

        await Assert.That(failures.Count).IsEqualTo(1);
        await Assert.That(failures[0].Value is true).IsTrue();
        await Assert.That(row.Value).IsFalse();
        await Assert.That(Text(selection)).IsEqualTo(string.Empty);
    }

    private static ReactiveCollection<int, int, string> Rows(params Stream<CollectionEdit<int, int, string>>[] editStreams) =>
        ReactiveCollection<int, int, string>.Create(
            keySelector: static number => number,
            initialItems: Enumerable.Range(start: 1, count: 4)
                .Select(static number => new Item<int, string>(identity: number, state: "a")),
            editStreams: editStreams);

    private static string Text(MultipleSelection<int> selection) =>
        string.Join(separator: ",", values: selection.SelectedCell.Sample().OrderBy(static row => row));

    /// <summary>Two items with one id are one item.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what the comparer compares.
    private sealed class IdComparer : IEqualityComparer<Item<int, string>>
    {
        public bool Equals(Item<int, string>? x, Item<int, string>? y) => x?.Identity == y?.Identity;

        public int GetHashCode(Item<int, string> obj) => obj.Identity;
    }

    /// <summary>A binding thread that runs its work only when the test tells it.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says when the work runs.
    private sealed class QueueScheduler : IBindingScheduler
    {
        private readonly Queue<Action> actions = new();

        /// <inheritdoc />
        public bool CheckAccess() => true;

        /// <inheritdoc />
        public void Post(Action action) => this.actions.Enqueue(action);

        internal void RunAll()
        {
            while (this.actions.Count > 0)
            {
                this.actions.Dequeue()();
            }
        }
    }
}
