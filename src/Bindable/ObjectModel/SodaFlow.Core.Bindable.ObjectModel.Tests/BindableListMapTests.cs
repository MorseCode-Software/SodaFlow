using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Collections;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Tests a bindable list over the rows of <c>Map</c>, as a list control binds
///     to them: random edits of a sorted view, a dialog in a handler, and a
///     dispose of the rows while the list is bound.
/// </summary>
public sealed class BindableListMapTests
{
    private static ReactiveCollection<int, int, int> Create(
        IEnumerable<KeyValuePair<int, int>> scores,
        Stream<CollectionEdit<int, int, int>> editsStream) =>
        ReactiveCollection<int, int, int>.Create(
            keySelector: static identity => identity,
            initialItems: [.. scores.Select(static pair => new Item<int, int>(identity: pair.Key, state: pair.Value))],
            editsStream);

    private static StreamSink<CollectionEdit<int, int, int>> CreateEditsStreamSink() =>
        Stream.CreateSink<CollectionEdit<int, int, int>>(coalesce: static (left, right) => left.CombineWith(right));

    private static CollectionEdit<int, int, int> Add(int key, int score) =>
        CollectionEdit<int, int, int>.Add(new Item<int, int>(identity: key, state: score));

    private static KeyValuePair<int, int> Score(int key, int value) => new(key: key, value: value);

    // BindingScheduler.Immediate raises each event of a send before the send returns.
    [Test]
    public async Task AnEditRaisesItsEventsBeforeTheSendReturns()
    {
        StreamSink<CollectionEdit<int, int, int>> editsStreamSink = CreateEditsStreamSink();

        using MappedItems<Row> rowsList =
            Create(scores: [Score(key: 1, value: 10), Score(key: 2, value: 20)], editsStream: editsStreamSink)
                .SortBy(static (_, state) => state)
                .Map(project: static key => new Row(key));

        using IBindableList<Row> rows = rowsList.ToBindableListImpl(BindingScheduler.Immediate);
        using ListMirror<Row> mirror = new(rows);

        editsStreamSink.Send(Add(key: 3, score: 15));
        IReadOnlyList<string> afterTheAdd = mirror.TakeLog();
        editsStreamSink.Send(CollectionEdit<int, int, int>.Update(key: 1, transform: static _ => 30));
        IReadOnlyList<string> afterTheMove = mirror.TakeLog();

        await Assert.That(afterTheAdd)
            .IsEquivalentTo(expected: ["Add 1 row 3", "Count", "Item[]"], ordering: CollectionOrdering.Matching);

        await Assert.That(afterTheMove)
            .IsEquivalentTo(expected: ["Move 0 2 row 1", "Item[]"], ordering: CollectionOrdering.Matching);

        await Assert.That(rows.Select(static row => row.Key))
            .IsEquivalentTo(expected: [3, 2, 1], ordering: CollectionOrdering.Matching);
    }

    // A seeded model check. Random edits, bursts, and failed transactions go through a sorted view and
    // Map. After each job, the events applied to a copy give the bindable list, and the list is the
    // value of ItemsCell. The context runs at random points, thus one job often takes many transactions.
    [Test]
    [Arguments(1, false)]
    [Arguments(2, false)]
    [Arguments(3, false)]
    [Arguments(1, true)]
    [Arguments(2, true)]
    [Arguments(3, true)]
    public async Task TheEventsOfEachJobGiveTheItemsOfTheList(int seed, bool usesAContext)
    {
        Random random = new(seed);
        QueueingContext context = new();

        IBindingScheduler scheduler =
            usesAContext ? new SynchronizationContextBindingScheduler(context) : BindingScheduler.Immediate;

        Dictionary<int, int> scores = Enumerable.Range(start: 1, count: 40).ToDictionary(
            keySelector: static key => key,
            elementSelector: _ => random.Next(1_000));

        StreamSink<CollectionEdit<int, int, int>> editsStreamSink = CreateEditsStreamSink();

        using MappedItems<Row> rowsList =
            Create(scores: scores, editsStream: editsStreamSink)
                .SortBy(static (_, state) => state)
                .Map(project: static key => new Row(key));

        using IBindableList<Row> rows = rowsList.ToBindableListImpl(scheduler);
        using ListMirror<Row> mirror = new(rows);
        int nextKey = 1_000;
        int checks = 0;
        int mismatches = 0;
        int failedTransactions = 0;

        for (int step = 0; step < 400; step++)
        {
            switch (random.Next(100))
            {
                case < 10:
                    try
                    {
                        Transaction.RunVoid(() =>
                        {
                            editsStreamSink.Send(NextEdit(touched: new HashSet<int>(), commits: false));

                            throw new InvalidOperationException("fails");
                        });
                    }
                    catch (InvalidOperationException)
                    {
                        failedTransactions++;
                    }

                    break;

                case < 25:
                {
                    // A rare burst above the limit of a job, and otherwise one below it.
                    int edits = random.Next(15) == 0
                        ? BindableCoreExtensionMethods.MaxOperationsOfAJob + random.Next(minValue: 1, maxValue: 40)
                        : random.Next(minValue: 10, maxValue: 130);

                    Transaction.RunVoid(() =>
                    {
                        HashSet<int> touched = [];

                        for (int edit = 0; edit < edits; edit++)
                        {
                            editsStreamSink.Send(NextEdit(touched: touched, commits: true));
                        }
                    });

                    break;
                }

                default:
                    editsStreamSink.Send(NextEdit(touched: new HashSet<int>(), commits: true));

                    break;
            }

            if (!usesAContext || random.Next(3) == 0)
            {
                Check();
            }
        }

        Check();
        IReadOnlyList<string> log = mirror.Log;

        await Assert.That(mismatches).IsEqualTo(0);
        await Assert.That(mirror.Disagreements).IsEqualTo(0);
        await Assert.That(mirror.IncorrectEvents).IsEqualTo(0);
        await Assert.That(checks).IsGreaterThan(50);
        await Assert.That(failedTransactions).IsGreaterThan(0);
        await Assert.That(log).Contains("Reset").Because("a burst or a job above the limit gives a reset");

        await Assert.That(log.Any(static entry => entry.StartsWith(value: "Move", comparisonType: StringComparison.Ordinal)))
            .IsTrue()
            .Because("a new score moves a row");

        return;

        void Check()
        {
            context.RunAll();
            checks++;

            if (!mirror.Items.SequenceEqual(rows) || !rows.SequenceEqual(rowsList.ItemsCell.Sample()))
            {
                mismatches++;
            }
        }

        // An add, a removal, or a new score, for a key that the open transaction did not touch. The
        // record of the scores changes only for an edit of a transaction that commits.
        CollectionEdit<int, int, int> NextEdit(ISet<int> touched, bool commits)
        {
            int kind = scores.Count < 10 ? 0 : random.Next(3);
            int score = random.Next(1_000);

            if (kind != 0)
            {
                int[] free = [.. scores.Keys.Where(key => !touched.Contains(key))];

                // With no free key, the edit is an add.
                if (free.Length > 0)
                {
                    int key = free[random.Next(free.Length)];
                    touched.Add(key);

                    if (kind == 1)
                    {
                        if (commits)
                        {
                            scores.Remove(key);
                        }

                        return CollectionEdit<int, int, int>.Remove(key);
                    }

                    if (commits)
                    {
                        scores[key] = score;
                    }

                    return CollectionEdit<int, int, int>.Update(key: key, transform: _ => score);
                }
            }

            int added = nextKey++;
            touched.Add(added);

            if (commits)
            {
                scores[added] = score;
            }

            return Add(key: added, score: score);
        }
    }

    // A handler can open a dialog, which runs a nested message loop. The user adds rows in it. The
    // nested job continues from the next operation of the outer job, thus each operation raises one
    // event, in sequence.
    [Test]
    public async Task ADialogInAHandlerLosesAndDoublesNoEvent()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        StreamSink<CollectionEdit<int, int, int>> editsStreamSink = CreateEditsStreamSink();

        using MappedItems<Row> rowsList =
            Create(scores: [Score(key: 1, value: 10), Score(key: 2, value: 20)], editsStream: editsStreamSink)
                .SortBy(static (_, state) => state)
                .Map(project: static key => new Row(key));

        using IBindableList<Row> rows = rowsList.ToBindableListImpl(scheduler);
        using ListMirror<Row> mirror = new(rows);
        bool opened = false;

        mirror.Applied += _ =>
        {
            if (opened)
            {
                return;
            }

            opened = true;

            // The dialog adds two rows, runs its loop, and adds two more.
            editsStreamSink.Send(Add(key: 10, score: 5));
            editsStreamSink.Send(Add(key: 11, score: 25));
            context.RunAll();
            editsStreamSink.Send(Add(key: 12, score: 15));
            context.RunAll();
            editsStreamSink.Send(Add(key: 13, score: 35));
        };

        Transaction.RunVoid(() =>
        {
            editsStreamSink.Send(Add(key: 3, score: 30));
            editsStreamSink.Send(Add(key: 4, score: 40));
            editsStreamSink.Send(Add(key: 5, score: 0));
        });

        context.RunAll();
        List<int> keys = [.. rows.Select(static row => row.Key)];
        bool matchesTheItemsCell = rows.SequenceEqual(rowsList.ItemsCell.Sample());

        List<string> added =
        [
            .. mirror.Log.Where(static entry => entry.StartsWith(value: "Add", comparisonType: StringComparison.Ordinal))
        ];

        await Assert.That(keys).IsEquivalentTo(expected: [5, 10, 1, 12, 2, 11, 3, 13, 4], ordering: CollectionOrdering.Matching);
        await Assert.That(matchesTheItemsCell).IsTrue();
        await Assert.That(added.Count).IsEqualTo(7);
        await Assert.That(added.Distinct().Count()).IsEqualTo(7);
        await Assert.That(mirror.Log).DoesNotContain("Reset");
        await Assert.That(mirror.Disagreements).IsEqualTo(0);
        await Assert.That(mirror.IncorrectEvents).IsEqualTo(0);
    }

    // A control gets its new rows before its new selected item, in either sequence of the posts (B163).
    // The selected value posts first here, because the rows of Map are deeper in the graph. The answer of
    // the control to the rows then does not replace the selection.
    [Test]
    public async Task TheRowsComeBeforeTheSelectedItemOfTheSameTransaction()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        StreamSink<CollectionEdit<int, int, int>> editsStreamSink = CreateEditsStreamSink();

        Dictionary<int, Row> rowsByKey =
            Enumerable.Range(start: 1, count: 3)
                .ToDictionary(keySelector: static key => key, elementSelector: static key => new Row(key));

        CellSink<Row?> selectedCellSink = Cell.CreateSink<Row?>(rowsByKey[2]);
        List<string> order = [];

        using ITwoWayBindableValue<Row?> selectedValue = selectedCellSink.ToTwoWayImpl(scheduler: scheduler);

        using MappedItems<Row> rowsList =
            Create(scores: [Score(key: 1, value: 10), Score(key: 2, value: 20)], editsStream: editsStreamSink)
                .SortBy(static (_, state) => state)
                .Map(project: key => rowsByKey[key]);

        using IBindableList<Row> rows = rowsList.ToBindableListImpl(scheduler);
        Row? selected = selectedValue.Value;

        // A list box writes null when its list loses the selected item. It takes a new selected item only
        // from its list.
        // ReSharper disable AccessToDisposedClosure - The handler runs only in RunAll, before the dispose.
        rows.CollectionChanged += (_, e) =>
        {
            order.Add("rows " + e.Action);

            if (selected != null && !rows.Contains(selected))
            {
                selected = null;
                selectedValue.Value = null;
            }
        };
        // ReSharper restore AccessToDisposedClosure

        // ReSharper disable AccessToDisposedClosure - The handler runs only in RunAll, before the dispose.
        selectedValue.PropertyChanged += (_, _) =>
        {
            order.Add("selected " + selectedValue.Value);
            selected = selectedValue.Value is { } value && rows.Contains(value) ? value : null;
        };
        // ReSharper restore AccessToDisposedClosure

        Transaction.RunVoid(() =>
        {
            selectedCellSink.Send(rowsByKey[3]);
            editsStreamSink.Send(CollectionEdit<int, int, int>.Remove(2));
            editsStreamSink.Send(Add(key: 3, score: 30));
        });

        context.RunAll();

        await Assert.That(order)
            .IsEquivalentTo(
                expected: ["rows Remove", "rows Add", "selected row 3"],
                ordering: CollectionOrdering.Matching);

        await Assert.That(selected).IsSameReferenceAs(rowsByKey[3]);
        await Assert.That(selectedCellSink.Sample()).IsSameReferenceAs(rowsByKey[3]);
    }

    // A dispose of the rows sends a reset with no items. The bound list shows no row that the dispose
    // released.
    [Test]
    public async Task ADisposeOfTheRowsRaisesOneReset()
    {
        MappedItems<Row> rowsList =
            Create(scores: [Score(key: 1, value: 10)], editsStream: Stream.Never<CollectionEdit<int, int, int>>())
                .Map(project: static key => new Row(key));

        using IBindableList<Row> rows = rowsList.ToBindableListImpl(BindingScheduler.Immediate);
        using ListMirror<Row> mirror = new(rows);

        rowsList.Dispose();

        await Assert.That(mirror.Log)
            .IsEquivalentTo(expected: ["Reset", "Count", "Item[]"], ordering: CollectionOrdering.Matching);

        await Assert.That(rows.Count).IsEqualTo(0);
    }

    /// <summary>A row of the view, one object for each key.</summary>
    private sealed class Row(in int key)
    {
        internal int Key { get; } = key;

        public override string ToString() => "row " + this.Key.ToString(CultureInfo.InvariantCulture);
    }
}
