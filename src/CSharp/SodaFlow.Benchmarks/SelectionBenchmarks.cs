using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using JetBrains.Annotations;
using SodaFlow.Collections;

namespace SodaFlow.Benchmarks;

/// <summary>
///     What a selection of several rows costs. The arms toggle one row, edit a row
///     that is not selected, and remove a selected row. Each listened row has a cell
///     that shows if it is selected.
/// </summary>
/// <remarks>
///     <para>
///         The first arm is the selection of the library. The second one also has the
///         selected items as a view, with a total of them. The third arm is the form
///         that a user writes with no such type. It is an immutable set in a cell, and a
///         map of that cell for each row. Each toggle then goes to each listened row.
///         Thus, it grows with <see cref="RowCount" />.
///     </para>
///     <para>
///         The arms with no selection are the edits by themselves.
///     </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net472)]
[SimpleJob(RuntimeMoniker.Net10_0)]
// Not sealed, and not private to this file: BenchmarkDotNet derives from this and finds it by
// reflection. See BindableValueBenchmarks.
// ReSharper disable once ClassCanBeSealed.Global
// ReSharper disable once MemberCanBeFileLocal
public class SelectionBenchmarks
{
    private const int EditedKey = 60_001;

    private const int ItemCount = 100_000;

    private const int ToggledKey = 5;

    private static readonly SelectionEdit<int> Toggled = SelectionEdit<int>.Toggle(ToggledKey);

    private Shape noSelection = Shape.Empty;
    private Shape selection = Shape.Empty;
    private Shape selectionWithATotal = Shape.Empty;
    private Shape setInACell = Shape.Empty;

    /// <summary>The number of rows with a listened cell.</summary>
    [Params(20, 1_000)]
    public int RowCount { get; [UsedImplicitly] set; }

    /// <summary>
    ///     Builds each arm over a collection of its own. It refuses to run unless the
    ///     three selections agree after a toggle and after a removal.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        int rowCount = this.RowCount;
        this.noSelection = Shape.Create(static (_, _) => (Listeners: [], SelectedKeys: static () => []));

        this.selection =
            Shape.Create((collection, editsStream) =>
            {
                MultipleSelection<int> made = collection.CreateMultipleSelection(initialSelection: FirstKeys(), editsStream);

                return (Listeners: ListenToRows(selection: made, rowCount: rowCount), SelectedKeys: made.SelectedCell.Sample);
            });

        this.selectionWithATotal =
            Shape.Create((collection, editsStream) =>
            {
                MultipleSelection<int> made = collection.CreateMultipleSelection(initialSelection: FirstKeys(), editsStream);
                ReactiveCollection<int, ItemIdentity, ItemState> selected = collection.Selected(made);

                Cell<long> totalCell =
                    selected.UnorderedFold(
                        select: static (_, state) => state.Score,
                        zero: 0L,
                        add: static (a, b) => a + b,
                        subtract: static (a, b) => a - b);

                return (
                    Listeners:
                    [
                        .. ListenToRows(selection: made, rowCount: rowCount), totalCell.Updates().Listen(static _ => { })
                    ],
                    SelectedKeys: () => selected.KeysCell.Sample());
            });

        this.setInACell =
            Shape.Create((collection, editsStream) =>
            {
                Cell<ImmutableHashSet<int>> selectedCell = SelectedSet(collection: collection, editsStream: editsStream);

                return (
                    Listeners:
                    [
                        .. Enumerable.Range(start: 0, count: rowCount)
                            .Select(key =>
                                selectedCell.Map(selected => selected.Contains(key)).Calm().Updates().Listen(static _ => { }))
                    ],
                    SelectedKeys: selectedCell.Sample);
            });

        this.CheckTheSelections();
    }

    /// <summary>A toggle of one row.</summary>
    [Benchmark(Description = "toggle, a selection", Baseline = true)]
    public void ToggleSelection() => this.selection.Toggle();

    /// <summary>The same with a total of the selected rows.</summary>
    [Benchmark(Description = "toggle, a selection and a total")]
    public void ToggleSelectionWithATotal() => this.selectionWithATotal.Toggle();

    /// <summary>The same with a set in a cell.</summary>
    [Benchmark(Description = "toggle, a set in a cell")]
    public void ToggleSetInACell() => this.setInACell.Toggle();

    /// <summary>An edit of a row, with no selection.</summary>
    [Benchmark(Description = "an edit, no selection")]
    public void EditNoSelection() => this.noSelection.Edit();

    /// <summary>An edit of a row that is not selected.</summary>
    [Benchmark(Description = "an edit, a selection")]
    public void EditSelection() => this.selection.Edit();

    /// <summary>The same with a total of the selected rows.</summary>
    [Benchmark(Description = "an edit, a selection and a total")]
    public void EditSelectionWithATotal() => this.selectionWithATotal.Edit();

    /// <summary>The same with a set in a cell.</summary>
    [Benchmark(Description = "an edit, a set in a cell")]
    public void EditSetInACell() => this.setInACell.Edit();

    /// <summary>A selected row leaves and comes back, and a toggle selects it again.</summary>
    [Benchmark(Description = "a selected row leaves and comes back, a selection")]
    public void ReplaceSelection() => this.selection.RemoveAndAdd();

    /// <summary>The same with a set in a cell.</summary>
    [Benchmark(Description = "a selected row leaves and comes back, a set in a cell")]
    public void ReplaceSetInACell() => this.setInACell.RemoveAndAdd();

    private static IEnumerable<int> FirstKeys() => Enumerable.Range(start: 0, count: 20).Select(static key => key * 7);

    private static IReadOnlyList<IListener> ListenToRows(MultipleSelection<int> selection, int rowCount) =>
    [
        .. Enumerable.Range(start: 0, count: rowCount)
            .Select(key => selection.IsSelectedCell(key).Updates().Listen(static _ => { }))
    ];

    // Each request here is a toggle of the one key. A user of this form writes the other requests also.
    private static Cell<ImmutableHashSet<int>> SelectedSet(
        ReactiveCollection<int, ItemIdentity, ItemState> collection,
        Stream<SelectionEdit<int>> editsStream) =>
        Cell.Loop<ImmutableHashSet<int>>()
            .WithoutCaptures(selectedCell =>
                editsStream
                    .Snapshot(
                        cell1: selectedCell,
                        cell2: collection.ShapeCell,
                        f: static (_, selected, items) =>
                        {
                            ImmutableHashSet<int> others = selected.Remove(ToggledKey);

                            return !ReferenceEquals(objA: others, objB: selected) ? others
                                : items.ContainsKey(ToggledKey) ? selected.Add(ToggledKey)
                                : selected;
                        })
                    .OrElse(
                        collection.ShapeCell.Updates()
                            .Snapshot(
                                cell: selectedCell,
                                f: static (items, selected) =>
                                    selected.Except(selected.Where(key => !items.ContainsKey(key)))))
                    .Hold(ImmutableHashSet.CreateRange(FirstKeys())));

    private void CheckTheSelections()
    {
        Shape[] shapes = [this.selection, this.selectionWithATotal, this.setInACell];

        Agree("at the start");

        foreach (Shape shape in shapes)
        {
            shape.Toggle();
        }

        Agree("after a toggle");

        foreach (Shape shape in shapes)
        {
            shape.RemoveAndAdd();
            shape.Toggle();
        }

        Agree("after a removal of the selected row");

        return;

        void Agree(string when)
        {
            if (shapes.Select(static shape => shape.SelectedText()).Distinct().Skip(1).Any())
            {
                throw new InvalidOperationException(
                    $"The selections differ {when}. A compare of their times would then compare different work.");
            }
        }
    }

    /// <summary>One collection, its edits, its requests, and the listeners of one arm.</summary>
    private sealed class Shape
    {
        private readonly StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink;

        // ReSharper disable once NotAccessedField.Local - The field keeps the listeners alive.
        private readonly IReadOnlyList<IListener> listeners;

        private readonly Func<IEnumerable<int>> selectedKeys;
        private readonly StreamSink<SelectionEdit<int>> selectionsStreamSink;

        private int editCount;

        private Shape(
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink,
            StreamSink<SelectionEdit<int>> selectionsStreamSink,
            IReadOnlyList<IListener> listeners,
            Func<IEnumerable<int>> selectedKeys)
        {
            this.editsStreamSink = editsStreamSink;
            this.selectionsStreamSink = selectionsStreamSink;
            this.listeners = listeners;
            this.selectedKeys = selectedKeys;
        }

        /// <summary>The value of each field before the setup, thus no field is nullable.</summary>
        internal static Shape Empty { get; } =
            new(
                editsStreamSink: Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>(),
                selectionsStreamSink: Stream.CreateSink<SelectionEdit<int>>(),
                listeners: [],
                selectedKeys: static () => []);

        internal static Shape Create(
            Func<
                ReactiveCollection<int, ItemIdentity, ItemState>,
                Stream<SelectionEdit<int>>,
                (IReadOnlyList<IListener> Listeners, Func<IEnumerable<int>> SelectedKeys)> build)
        {
            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
                Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

            StreamSink<SelectionEdit<int>> selectionsStreamSink = Stream.CreateSink<SelectionEdit<int>>();

            ReactiveCollection<int, ItemIdentity, ItemState> collection =
                ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                    keySelector: static identity => identity.Number,
                    initialItems: Enumerable.Range(start: 0, count: ItemCount).Select(NewItem),
                    editStreams: editsStreamSink);

            (IReadOnlyList<IListener> listeners, Func<IEnumerable<int>> selectedKeys) =
                build(arg1: collection, arg2: selectionsStreamSink);

            return new Shape(
                editsStreamSink: editsStreamSink,
                selectionsStreamSink: selectionsStreamSink,
                listeners: [collection.ItemChangesStream.Listen(static _ => { }), .. listeners],
                selectedKeys: selectedKeys);
        }

        // The score goes up by one and down by one, thus the total stays small.
        internal void Edit()
        {
            int change = (this.editCount++ & 1) == 0 ? 1 : -1;

            this.editsStreamSink.Send(
                CollectionEdit<int, ItemIdentity, ItemState>.Update(
                    key: EditedKey,
                    transform: state =>
                        new ItemState(name: state.Name, score: state.Score + change, isFrozen: state.IsFrozen)));
        }

        internal void RemoveAndAdd()
        {
            this.editsStreamSink.Send(CollectionEdit<int, ItemIdentity, ItemState>.Remove(ToggledKey));
            this.editsStreamSink.Send(CollectionEdit<int, ItemIdentity, ItemState>.Add(NewItem(ToggledKey)));
            this.Toggle();
        }

        internal string SelectedText() =>
            string.Join(separator: ",", values: this.selectedKeys().OrderBy(static key => key));

        internal void Toggle() => this.selectionsStreamSink.Send(Toggled);

        private static Item<ItemIdentity, ItemState> NewItem(int number) =>
            new(
                identity: new ItemIdentity(number: number, code: "C"),
                state: new ItemState(name: "a", score: number, isFrozen: false));
    }
}
