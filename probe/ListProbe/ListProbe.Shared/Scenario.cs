using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using SodaFlow;
using SodaFlow.Bindable.ObjectModel;
using SodaFlow.Collections;

namespace ListProbe;

/// <summary>The view between the collection and Map.</summary>
public enum ViewShape
{
    /// <summary>Sorted by score.</summary>
    Sorted,

    /// <summary>Sorted by the order in <see cref="Scenario.OrderCellSink" />.</summary>
    Ordered,

    /// <summary>The keys that the modulus in <see cref="Scenario.ModulusCellSink" /> does not divide, sorted.</summary>
    Filtered,

    /// <summary>Sorted, and a page of <see cref="Scenario.PageSize" /> from <see cref="Scenario.OffsetCellSink" />.</summary>
    Sliced,

    /// <summary>Sorted, and the first <see cref="Scenario.PageSize" />.</summary>
    Taken
}

/// <summary>
///     One collection, one view, one Map, and the two bindings of the rows: the list
///     of the left box and the one-way value of the right box. Item k has the score
///     10 k at the start, thus the row at index i is the item i + 1.
/// </summary>
public sealed class Scenario : IDisposable
{
    public const int PageSize = 50;

    private readonly Dictionary<int, int> scores = [];
    private readonly NotifyCollectionChangedEventHandler logHandler;
    private int nextKey;

    public Scenario(IBindableFactory factory, int count, ViewShape shape, bool keepsSelection = false)
    {
        this.nextKey = count + 1;

        for (int key = 1; key <= count; key++)
        {
            this.scores[key] = 10 * key;
        }

        this.EditsStreamSink =
            Stream.CreateSink<CollectionEdit<int, int, RowState>>(coalesce: static (left, right) => left.CombineWith(right));

        ReactiveCollection<int, int, RowState> collection =
            ReactiveCollection<int, int, RowState>.Create(
                keySelector: static key => key,
                initialItems:
                [
                    .. Enumerable.Range(start: 1, count: count)
                        .Select(static key => new Item<int, RowState>(identity: key, state: new RowState(10 * key, "name")))
                ],
                this.EditsStreamSink);

        ReactiveCollection<int, int, RowState> view = shape switch
        {
            ViewShape.Ordered => collection.SortBy(this.OrderCellSink),
            ViewShape.Filtered => collection
                .Filter(criteriaCell: this.ModulusCellSink, predicate: static (modulus, key, _) => key % modulus != 0)
                .SortBy(static (_, state) => state.Score),
            ViewShape.Sliced => collection
                .SortBy(static (_, state) => state.Score)
                .Slice(offsetCell: this.OffsetCellSink, limitCell: Cell.Constant(PageSize)),
            ViewShape.Taken => collection.SortBy(static (_, state) => state.Score).Take(PageSize),
            _ => collection.SortBy(static (_, state) => state.Score)
        };

        this.RowsList = view.Map(project: static key => new RowViewModel(key), onEvicted: row => this.Evicted?.Invoke(row));
        this.Rows = factory.CreateList(this.RowsList);
        this.RowsValue = factory.CreateOneWay(this.RowsList.ItemsCell);
        if (keepsSelection)
        {
            // An edit of null keeps the selected row while that row is still a key of the view. A list box
            // that loses its selection at a move writes null, and the graph refuses it. The binding then puts
            // the row back. Each other edit is taken, also a null after the row left the view.
            Cell<RowViewModel?> selectedCell =
                this.SelectedEditsStreamSink
                    .Snapshot(view.KeysCell, static (edit, keys) => (Edit: edit, Keys: keys))
                    .Accum<(RowViewModel? Edit, OrderedKeys<int, int, RowState> Keys), RowViewModel?>(
                        initialState: null,
                        f: static (pair, current) =>
                            pair.Edit == null && current != null && pair.Keys.Contains(current.Key) ? current : pair.Edit);

            this.SelectedCell = selectedCell;
            this.SelectedValue = factory.CreateTwoWay(cell: selectedCell, editsStreamSink: this.SelectedEditsStreamSink);
        }
        else
        {
            this.SelectedCell = this.SelectedCellSink;
            this.SelectedValue = factory.CreateTwoWay(this.SelectedCellSink);
        }

        this.logHandler = this.OnCollectionChanged;
        this.Rows.CollectionChanged += this.logHandler;
        this.RowsValue.PropertyChanged += (_, _) => this.Log.Add("Value");
    }

    public static KeyOrder<int, int, RowState> ByScore { get; } =
        KeyOrder<int, int, RowState>.By(static (_, state) => state.Score);

    public static KeyOrder<int, int, RowState> ByScoreDescending { get; } =
        KeyOrder<int, int, RowState>.By(static (_, state) => -state.Score);

    public StreamSink<CollectionEdit<int, int, RowState>> EditsStreamSink { get; }

    public CellSink<KeyOrder<int, int, RowState>> OrderCellSink { get; } = Cell.CreateSink(ByScore);

    public CellSink<int> ModulusCellSink { get; } = Cell.CreateSink(7);

    public CellSink<int> OffsetCellSink { get; } = Cell.CreateSink(0);

    public CellSink<RowViewModel?> SelectedCellSink { get; } = Cell.CreateSink<RowViewModel?>(null);

    /// <summary>The writes of the selected item, for the scenario that keeps the selection.</summary>
    public StreamSink<RowViewModel?> SelectedEditsStreamSink { get; } = Stream.CreateSink<RowViewModel?>();

    /// <summary>The selected item that the graph holds.</summary>
    public Cell<RowViewModel?> SelectedCell { get; }

    public MappedItems<RowViewModel> RowsList { get; }

    public IBindableList<RowViewModel> Rows { get; }

    public IOneWayBindableValue<IReadOnlyList<RowViewModel>> RowsValue { get; }

    public ITwoWayBindableValue<RowViewModel?> SelectedValue { get; }

    /// <summary>The events of the left list, as "Add 3 row 7", and "Value" for each change of the right one.</summary>
    public List<string> Log { get; } = [];

    /// <summary>The rows as the events of the left list give them.</summary>
    public List<RowViewModel> Mirror { get; } = [];

    /// <summary>The number of events where the mirror and the left list disagreed.</summary>
    public int Disagreements { get; private set; }

    public event Action<RowViewModel>? Evicted;

    /// <summary>The row at an index of the committed items.</summary>
    public RowViewModel RowAt(int index) => this.RowsList.ItemsCell.Sample()[index];

    public int ScoreOf(int key)
    {
        lock (this.scores)
        {
            return this.scores[key];
        }
    }

    /// <summary>Adds an item with a new key and the score, and gives the key.</summary>
    public int Insert(int score)
    {
        int key;

        lock (this.scores)
        {
            key = this.nextKey++;
            this.scores[key] = score;
        }

        this.EditsStreamSink.Send(
            CollectionEdit<int, int, RowState>.Add(new Item<int, RowState>(identity: key, state: new RowState(score, "name"))));

        return key;
    }

    public void Remove(int key)
    {
        lock (this.scores)
        {
            this.scores.Remove(key);
        }

        this.EditsStreamSink.Send(CollectionEdit<int, int, RowState>.Remove(key));
    }

    public void SetScore(int key, int score)
    {
        lock (this.scores)
        {
            this.scores[key] = score;
        }

        this.EditsStreamSink.Send(
            CollectionEdit<int, int, RowState>.Update(key: key, transform: state => state with { Score = score }));
    }

    public void Rename(int key, string name) =>
        this.EditsStreamSink.Send(
            CollectionEdit<int, int, RowState>.Update(key: key, transform: state => state with { Name = name }));

    /// <summary>
    ///     Disposes the binding of the other side, thus a job of the probe measures one
    ///     binding only.
    /// </summary>
    public void KeepOnly(Side side)
    {
        if (side != Side.Right)
        {
            this.RowsValue.Dispose();

            return;
        }

        this.Rows.CollectionChanged -= this.logHandler;
        this.Rows.Dispose();
    }

    /// <summary>Starts the mirror from the content of the left list. Call it on the UI thread.</summary>
    public void StartMirror()
    {
        this.Mirror.Clear();
        this.Mirror.AddRange(this.Rows);
        this.Log.Clear();
        this.Disagreements = 0;
    }

    public void Dispose()
    {
        this.Rows.Dispose();
        this.RowsValue.Dispose();
        this.SelectedValue.Dispose();
        this.RowsList.Dispose();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                this.Mirror.Insert(e.NewStartingIndex, (RowViewModel)e.NewItems![0]!);
                this.Log.Add($"Add {e.NewStartingIndex} {e.NewItems[0]}");
                break;
            case NotifyCollectionChangedAction.Remove:
                this.Mirror.RemoveAt(e.OldStartingIndex);
                this.Log.Add($"Remove {e.OldStartingIndex} {e.OldItems![0]}");
                break;
            case NotifyCollectionChangedAction.Move:
                this.Mirror.RemoveAt(e.OldStartingIndex);
                this.Mirror.Insert(e.NewStartingIndex, (RowViewModel)e.NewItems![0]!);
                this.Log.Add($"Move {e.OldStartingIndex} {e.NewStartingIndex} {e.NewItems[0]}");
                break;
            case NotifyCollectionChangedAction.Replace:
                this.Mirror[e.NewStartingIndex] = (RowViewModel)e.NewItems![0]!;
                this.Log.Add($"Replace {e.NewStartingIndex} {e.NewItems[0]}");
                break;
            default:
                this.Mirror.Clear();
                this.Mirror.AddRange(this.Rows);
                this.Log.Add("Reset");
                break;
        }

        if (!this.Mirror.SequenceEqual(this.Rows))
        {
            this.Disagreements++;
        }
    }
}
