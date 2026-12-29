using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

public sealed class MultipleSelectionTests
{
    // Each kind of source: a root, a filter, a sort, a window, and a page. Each one has a selection of its own, and each
    // selection gives the selected items of each source.
    [Test]
    public async Task EachSelectionFollowsAModelOfItsCollection()
    {
        int failures =
            DerivedCollectionModel.Run(
                seeds: 24,
                prepare: static model =>
                {
                    Requests requests = new();
                    model.MoreSends.Add(requests.SendSome);

                    // This throws for the item that a transaction of the model adds to fail.
                    requests.Checks =
                        model.Sources[0]
                            .MapStates(static (_, state) =>
                            {
                                DerivedCollectionModel.CheckItem(state);

                                return state.Score;
                            })
                            .ItemChangesStream.Listen(static _ => { });

                    return requests;
                },
                build: static (model, requests) =>
                {
                    List<Action> watches =
                    [
                        .. model.Sources.Select((source, index) =>
                            WatchSelection(model: model, requests: requests, source: source, cellCount: index % 2 == 0 ? 26 : 2))
                    ];

                    return () => watches.ForEach(static watch => watch());
                });

        await Assert.That(failures).IsGreaterThan(24);
    }

    [Test]
    public async Task ARequestReadsTheCollectionAfterItsTransaction()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        StreamSink<SelectionEdit<int>> selectionsStreamSink = Stream.CreateSink<SelectionEdit<int>>();

        MultipleSelection<int> selection =
            Create(editsStream: editsStreamSink, numbers: [1, 2, 3])
                .CreateMultipleSelection(initialSelection: [1, 9], selectionsStreamSink);

        await Assert.That(Text(selection)).IsEqualTo("1");

        Transaction.RunVoid(() =>
        {
            selectionsStreamSink.Send(SelectionEdit<int>.Select(2, 4, 9));
            editsStreamSink.Send(TestUtil.Remove(2).CombineWith(TestUtil.Add(TestUtil.Item(number: 4, name: "d", score: 0))));
        });

        // The transaction removed 2 and added 4. No item has the key 9.
        await Assert.That(Text(selection)).IsEqualTo("1,4");

        editsStreamSink.Send(TestUtil.Remove(1));
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 1, name: "a", score: 0)));
        await Assert.That(Text(selection)).IsEqualTo("4");
    }

    [Test]
    public async Task EachRequestDoesWhatItsNameSays()
    {
        StreamSink<SelectionEdit<int>> selectionsStreamSink = Stream.CreateSink<SelectionEdit<int>>();

        MultipleSelection<int> selection =
            Create(editsStream: Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>(), numbers: [1, 2, 3, 4, 5])
                .CreateMultipleSelection(initialSelection: [], selectionsStreamSink);

        List<string> values = [];
        using IListener listener = selection.SelectedCell.Listen(selected => values.Add(Text(selected)));

        foreach (SelectionEdit<int> edit in (SelectionEdit<int>[])
                 [
                     SelectionEdit<int>.Select(1, 2),
                     SelectionEdit<int>.Toggle(2, 3),
                     SelectionEdit<int>.Toggle(3, 3),
                     SelectionEdit<int>.Deselect(1, 5),
                     SelectionEdit<int>.Replace(4, 9),
                     SelectionEdit<int>.SelectAll(),
                     SelectionEdit<int>.Replace(8, 9),
                     SelectionEdit<int>.Clear().Then(SelectionEdit<int>.Select(new List<int> { 5 })),
                     SelectionEdit<int>.Replace(new List<int> { 5 }),
                     SelectionEdit<int>.Clear()
                 ])
        {
            selectionsStreamSink.Send(edit);
        }

        // The third request and the ninth one change nothing. Thus, the cell sends nothing for them.
        await Assert.That(string.Join(separator: " | ", values: values)).IsEqualTo(" | 1,2 | 1,3 | 3 | 4 | 1,2,3,4,5 |  | 5 | ");
    }

    [Test]
    public async Task TheRequestsOfOneTransactionApplyInTheSequenceOfTheStreams()
    {
        StreamSink<SelectionEdit<int>> firstStreamSink = Stream.CreateSink<SelectionEdit<int>>();
        StreamSink<SelectionEdit<int>> secondStreamSink = Stream.CreateSink<SelectionEdit<int>>();

        MultipleSelection<int> selection =
            Create(editsStream: Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>(), numbers: [1, 2, 3])
                .CreateMultipleSelection(initialSelection: [1], firstStreamSink, secondStreamSink);

        // The sequence of the sends is the opposite one.
        Transaction.RunVoid(() =>
        {
            secondStreamSink.Send(SelectionEdit<int>.Toggle(2, 3));
            firstStreamSink.Send(SelectionEdit<int>.Replace(2));
        });

        await Assert.That(Text(selection)).IsEqualTo("3");
    }

    [Test]
    public async Task ARequestKeepsACopyOfItsValues()
    {
        int[] keys = [1, 2];
        List<int> initialKeys = [3];
        SelectionEdit<int> edit = SelectionEdit<int>.Select(keys);
        keys[0] = 3;
        StreamSink<SelectionEdit<int>> selectionsStreamSink = Stream.CreateSink<SelectionEdit<int>>();

        MultipleSelection<int> selection =
            Transaction.Run(() =>
            {
                MultipleSelection<int> made =
                    Create(editsStream: Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>(), numbers: [1, 2, 3, 4])
                        .CreateMultipleSelection(initialSelection: initialKeys, selectionsStreamSink);

                initialKeys[0] = 4;

                return made;
            });

        await Assert.That(Text(selection)).IsEqualTo("3");
        selectionsStreamSink.Send(edit);
        await Assert.That(Text(selection)).IsEqualTo("1,2,3");
    }

    [Test]
    public async Task ANullArgumentOfARequestThrowsAtTheCall()
    {
        // ReSharper disable NullableWarningSuppressionIsUsed - Testing for exception on null.
        // ReSharper disable RedundantCast - The cast selects the overload.
        foreach (Func<SelectionEdit<string>> make in (Func<SelectionEdit<string>>[])
                 [
                     static () => SelectionEdit<string>.Select((string[])null!),
                     static () => SelectionEdit<string>.Select((IEnumerable<string>)null!),
                     static () => SelectionEdit<string>.Deselect((string[])null!),
                     static () => SelectionEdit<string>.Deselect((IEnumerable<string>)null!),
                     static () => SelectionEdit<string>.Toggle((string[])null!),
                     static () => SelectionEdit<string>.Toggle((IEnumerable<string>)null!),
                     static () => SelectionEdit<string>.Replace((string[])null!),
                     static () => SelectionEdit<string>.Replace((IEnumerable<string>)null!)
                 ])
        {
            ArgumentNullException? e = await Assert.That(() => make()).ThrowsExactly<ArgumentNullException>();
            await Assert.That(e?.ParamName).IsEqualTo("values");
        }

        ArgumentNullException? next =
            await Assert.That(static () => SelectionEdit<string>.Clear().Then(null!)).ThrowsExactly<ArgumentNullException>();

        // ReSharper restore RedundantCast
        // ReSharper restore NullableWarningSuppressionIsUsed
        await Assert.That(next?.ParamName).IsEqualTo("next");
    }

    // The two ways to select below a filter. The caller picks one with the collection that gets the selection.
    [Test]
    public async Task AFilterHidesASelectedItemOrDeselectsIt()
    {
        CellSink<int> minimumCellSink = Cell.CreateSink(0);

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>(), numbers: [1, 2, 3]);

        ReactiveCollection<int, ItemIdentity, ItemState> visible =
            collection.FilterByIdentity(
                criteriaCell: minimumCellSink,
                predicate: static (minimum, identity) => identity.Number >= minimum);

        MultipleSelection<int> inTheSource = collection.CreateMultipleSelection([1, 3]);
        MultipleSelection<int> inTheView = visible.CreateMultipleSelection([1, 3]);
        ReactiveCollection<int, ItemIdentity, ItemState> visibleSelected = visible.Selected(inTheSource);
        using IListener listener = visibleSelected.KeysCell.Listen(static _ => { });

        minimumCellSink.Send(2);
        await Assert.That(Text(inTheSource)).IsEqualTo("1,3");
        await Assert.That(Text(inTheView)).IsEqualTo("3");
        await Assert.That(Keys(visibleSelected)).IsEqualTo("3");

        minimumCellSink.Send(0);
        await Assert.That(Text(inTheSource)).IsEqualTo("1,3");
        await Assert.That(Text(inTheView)).IsEqualTo("3");
        await Assert.That(Keys(visibleSelected)).IsEqualTo("1,3");
    }

    // Before, each row that shows if it is selected heard each change of the selection.
    [Test]
    public async Task ARequestReachesOnlyTheCellsOfTheKeysThatChange()
    {
        StreamSink<SelectionEdit<int>> selectionsStreamSink = Stream.CreateSink<SelectionEdit<int>>();

        MultipleSelection<int> selection =
            Create(
                    editsStream: Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>(),
                    numbers: Enumerable.Range(start: 0, count: 50))
                .CreateMultipleSelection(initialSelection: [1], selectionsStreamSink);

        List<string> values = [];

        List<IListener> listeners =
        [
            .. Enumerable.Range(start: 0, count: 50)
                .Select(key => selection.IsSelectedCell(key).Updates().Listen(isSelected => values.Add($"{key} {isSelected}")))
        ];

        selectionsStreamSink.Send(SelectionEdit<int>.Toggle(7));
        selectionsStreamSink.Send(SelectionEdit<int>.Select(7, 1));
        selectionsStreamSink.Send(SelectionEdit<int>.Replace(1, 8));

        await Assert.That(values.OrderBy(keySelector: static value => value, comparer: StringComparer.Ordinal))
            .IsEquivalentTo(expected: ["7 False", "7 True", "8 True"], ordering: CollectionOrdering.Matching);

        // Each call for one key gives one cell.
        Cell<bool> firstCell = selection.IsSelectedCell(7);
        Cell<bool> secondCell = selection.IsSelectedCell(7);
        await Assert.That(ReferenceEquals(objA: firstCell, objB: secondCell)).IsTrue();
        listeners.ForEach(static listener => listener.Dispose());
    }

    // While this was new, a removal compared the full selection from before with the one after it.
    [Test]
    public async Task TheWorkOfAChangeOfAFewKeysDoesNotGrowWithTheSelection()
    {
        await Assert.That(Reads(count: 4000)).IsLessThan(Reads(count: 40) * 2);

        return;

        // Counts the keys that the comparer hashes for a removal, a toggle, a request of two steps, and the two together.
        static int Reads(int count)
        {
            CountingComparer comparer = new();

            StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
                Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

            StreamSink<SelectionEdit<int>> selectionsStreamSink = Stream.CreateSink<SelectionEdit<int>>();

            ReactiveCollection<int, ItemIdentity, ItemState> collection =
                ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                    keySelector: TestUtil.KeyOf,
                    keyEqualityComparer: comparer,
                    initialItems: Enumerable.Range(start: 0, count: count)
                        .Select(static number => TestUtil.Item(number: number, name: "a", score: 0)),
                    editStreams: editsStreamSink);

            MultipleSelection<int> selection =
                collection.CreateMultipleSelection(
                    initialSelection: Enumerable.Range(start: 0, count: count),
                    selectionsStreamSink);

            using IListener listener = selection.SelectedCell.Listen(static _ => { });
            comparer.Reads = 0;

            editsStreamSink.Send(TestUtil.Remove(1));
            selectionsStreamSink.Send(SelectionEdit<int>.Toggle(2));
            selectionsStreamSink.Send(SelectionEdit<int>.Toggle(2, 3).Then(SelectionEdit<int>.Deselect(4)));

            Transaction.RunVoid(() =>
            {
                editsStreamSink.Send(TestUtil.Remove(5));
                selectionsStreamSink.Send(SelectionEdit<int>.Deselect(6));
            });

            return comparer.Reads;
        }
    }

    [Test]
    public async Task AnUpdateOfAnItemThatIsNotSelectedGivesNoChangeOfTheSelectedItems()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection = Create(editsStream: editsStreamSink, numbers: [1, 2, 3]);
        MultipleSelection<int> selection = collection.CreateMultipleSelection([2, 3]);
        ReactiveCollection<int, ItemIdentity, ItemState> selected = collection.Selected(selection);

        Cell<int> totalCell =
            selected.UnorderedFold(
                select: static (_, state) => state.Score,
                zero: 0,
                add: static (a, b) => a + b,
                subtract: static (a, b) => a - b);

        int changes = 0;
        int selections = 0;
        using IListener changesListener = selected.KeyChangesStream.Listen(_ => changes++);
        using IListener selectionsListener = selection.SelectedCell.Updates().Listen(_ => selections++);
        using IListener totalListener = totalCell.Listen(static _ => { });

        editsStreamSink.Send(TestUtil.Score(key: 1, score: 50));
        await Assert.That((changes, selections, totalCell.Sample())).IsEqualTo((0, 0, 2));

        editsStreamSink.Send(TestUtil.Score(key: 3, score: 50));
        await Assert.That((changes, selections, totalCell.Sample())).IsEqualTo((1, 0, 51));
    }

    // The requests of a Shift click, as the page of the collections shows them.
    [Test]
    public async Task AShiftClickSelectsTheKeysBetweenTheAnchorAndTheClick()
    {
        CellSink<int> minimumCellSink = Cell.CreateSink(0);
        StreamSink<(int Key, bool Shift)> clicksStreamSink = Stream.CreateSink<(int Key, bool Shift)>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>(), numbers: [1, 2, 3, 4, 5, 6]);

        ReactiveCollection<int, ItemIdentity, ItemState> visible =
            collection.SortByKeyDescending()
                .FilterByIdentity(
                    criteriaCell: minimumCellSink,
                    predicate: static (minimum, identity) => identity.Number >= minimum);

        Cell<Maybe<int>> anchorCell =
            clicksStreamSink.Filter(static click => !click.Shift)
                .Map(static click => Maybe.Some(click.Key))
                .Hold(Maybe<int>.None);

        MultipleSelection<int> selection =
            collection.CreateMultipleSelection(
                initialSelection: [],
                clicksStreamSink.Snapshot(
                    cell1: anchorCell,
                    cell2: visible.KeysCell,
                    f: static (click, anchor, keys) =>
                        click.Shift
                            ? SelectionEdit<int>.Replace(keys.Between(first: anchor.ValueOr(click.Key), second: click.Key))
                            : SelectionEdit<int>.Replace(click.Key)));

        clicksStreamSink.Send((Key: 4, Shift: true));
        await Assert.That(Text(selection)).IsEqualTo("4");
        clicksStreamSink.Send((Key: 3, Shift: false));
        clicksStreamSink.Send((Key: 5, Shift: true));
        await Assert.That(Text(selection)).IsEqualTo("3,4,5");
        clicksStreamSink.Send((Key: 2, Shift: true));
        await Assert.That(Text(selection)).IsEqualTo("2,3");

        // The filter hides the anchor.
        minimumCellSink.Send(4);
        clicksStreamSink.Send((Key: 5, Shift: true));
        await Assert.That(Text(selection)).IsEqualTo("5");
    }

    [Test]
    public async Task BetweenGivesTheKeysInTheOrderOfTheSetFromEachEnd()
    {
        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>(), numbers: [3, 1, 4, 5, 9, 2]);

        OrderedKeys<int, ItemIdentity, ItemState> arrivals = collection.KeysCell.Sample();

        OrderedKeys<int, ItemIdentity, ItemState> window =
            collection.SortByKeyDescending().Slice(offset: 1, limit: 4).KeysCell.Sample();

        await Assert.That(string.Join(separator: ",", values: arrivals.Between(first: 1, second: 9))).IsEqualTo("1,4,5,9");
        await Assert.That(string.Join(separator: ",", values: arrivals.Between(first: 9, second: 1))).IsEqualTo("1,4,5,9");
        await Assert.That(string.Join(separator: ",", values: arrivals.Between(first: 4, second: 4))).IsEqualTo("4");
        await Assert.That(string.Join(separator: ",", values: arrivals.Between(first: 7, second: 4))).IsEqualTo("4");
        await Assert.That(arrivals.Between(first: 4, second: 7)).IsEmpty();
        await Assert.That(string.Join(separator: ",", values: window.Between(first: 2, second: 4))).IsEqualTo("4,3,2");
        await Assert.That(string.Join(separator: ",", values: window.Between(first: 9, second: 4))).IsEqualTo("4");
    }

    // A command removes the selected items. The removal depends on the selection, and the selection on the collection.
    [Test]
    public async Task ASelectionCanBeBuiltInALoopBlock()
    {
        StreamSink<Unit> removesStreamSink = Stream.CreateSink<Unit>();
        StreamSink<SelectionEdit<int>> selectionsStreamSink = Stream.CreateSink<SelectionEdit<int>>();

        MultipleSelection<int> selection =
            Stream.Loop<CollectionEdit<int, ItemIdentity, ItemState>>()
                .WithCaptures(editsStream =>
                {
                    MultipleSelection<int> made =
                        Create(editsStream: editsStream, numbers: [1, 2, 3, 4])
                            .CreateMultipleSelection(initialSelection: [1, 2], selectionsStreamSink);

                    return (
                        Stream: removesStreamSink.Snapshot(
                            cell: made.SelectedCell,
                            f: static (_, selected) => TestUtil.Remove([.. selected])),
                        Captures: made);
                })
                .Captures;

        await Assert.That(Text(selection)).IsEqualTo("1,2");
        removesStreamSink.Send(Unit.Value);
        await Assert.That(Text(selection)).IsEqualTo(string.Empty);
        selectionsStreamSink.Send(SelectionEdit<int>.SelectAll());
        await Assert.That(Text(selection)).IsEqualTo("3,4");
    }

    // One thread edits, one sends requests, and two read the selection and the keys in one transaction.
    [Test]
    public async Task NoThreadSeesASelectedKeyThatTheCollectionDoesNotHave()
    {
        const int count = 40;
        StreamSink<SelectionEdit<int>> selectionsStreamSink = Stream.CreateSink<SelectionEdit<int>>();

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<int> minimumCellSink = Cell.CreateSink(0);

        ReactiveCollection<int, ItemIdentity, ItemState> visible =
            Create(editsStream: editsStreamSink, numbers: Enumerable.Range(start: 0, count: count))
                .FilterByIdentity(
                    criteriaCell: minimumCellSink,
                    predicate: static (minimum, identity) => identity.Number >= minimum);

        MultipleSelection<int> selection = visible.CreateMultipleSelection(initialSelection: [], selectionsStreamSink);
        using CancellationTokenSource stopSource = new();
        CancellationToken stop = stopSource.Token;
        int[] invalid = new int[2];
        int[] selected = new int[2];

        Task[] tasks =
        [
            RunUntilTheStop(random =>
            {
                int key = random.Next(count);
                editsStreamSink.Send(TestUtil.Remove(key));
                minimumCellSink.Send(random.Next(count / 2));
                editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: key, name: "a", score: 0)));
            }),
            RunUntilTheStop(random =>
                selectionsStreamSink.Send(
                    random.Next(3) == 0 ? SelectionEdit<int>.SelectAll() : SelectionEdit<int>.Toggle(random.Next(count)))),
            RunUntilTheStop(_ => Read(0)),
            RunUntilTheStop(_ => Read(1))
        ];

        await Task.WhenAny(
            tasks: [Task.WhenAll(tasks), Task.Delay(delay: TimeSpan.FromSeconds(1), cancellationToken: stop)]);

        // ReSharper disable once MethodHasAsyncOverload - .NET Framework has no asynchronous one.
        stopSource.Cancel();
        await Task.WhenAll(tasks);

        await Assert.That(invalid.Sum()).IsEqualTo(0);
        await Assert.That(selected.Sum()).IsGreaterThan(0);

        return;

        void Read(int reader)
        {
            (SelectedValues<int> values, OrderedKeys<int, ItemIdentity, ItemState> keys) =
                Transaction.Run(() => (selection.SelectedCell.Sample(), visible.KeysCell.Sample()));

            invalid[reader] += values.Count(key => !keys.Contains(key));
            selected[reader] += values.Count;
        }

        Task RunUntilTheStop(Action<Random> step) =>
            // A task with the token does not run at all when the stop comes first.
            Task.Run(
                action: () =>
                {
                    Random random = new(7);

                    while (!stop.IsCancellationRequested)
                    {
                        step(random);
                    }
                },
                cancellationToken: CancellationToken.None);
    }

    // A comparer that ignores case makes two spellings one key. The selection has the spelling of the collection.
    [Test]
    public async Task ASelectedKeyHasTheSpellingOfTheCollection()
    {
        StreamSink<CollectionEdit<string, string, int>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<string, string, int>>();

        StreamSink<SelectionEdit<string>> selectionsStreamSink = Stream.CreateSink<SelectionEdit<string>>();

        ReactiveCollection<string, string, int> collection =
            ReactiveCollection<string, string, int>.Create(
                keySelector: static name => name,
                keyEqualityComparer: StringComparer.OrdinalIgnoreCase,
                initialItems: ((string[])["Anna", "Ben", "Cleo"])
                    .Select(static name => new Item<string, int>(identity: name, state: 1)),
                editStreams: editsStreamSink);

        MultipleSelection<string> inTheRoot = collection.CreateMultipleSelection(initialSelection: ["ANNA"], selectionsStreamSink);

        MultipleSelection<string> inAView =
            collection.SortByDescending(static (name, _) => name)
                .CreateMultipleSelection(initialSelection: ["anna"], selectionsStreamSink);

        ReactiveCollection<string, string, int> selected = collection.Selected(inAView);
        using IListener listener = selected.KeysCell.Listen(static _ => { });
        List<bool> values = [];
        using IListener annaListener = inTheRoot.IsSelectedCell("aNNa").Updates().Listen(values.Add);

        selectionsStreamSink.Send(SelectionEdit<string>.Toggle("ben"));
        await Assert.That(Text(inTheRoot)).IsEqualTo("Anna,Ben");
        await Assert.That(Text(inAView)).IsEqualTo("Anna,Ben");

        // The replacement gives the key a different spelling, and the item stays selected.
        editsStreamSink.Send(
            CollectionEdit<string, string, int>.Remove("Anna")
                .CombineWith(CollectionEdit<string, string, int>.Add(new Item<string, int>(identity: "anna", state: 2))));

        await Assert.That(Text(inTheRoot)).IsEqualTo("anna,Ben");
        await Assert.That(Text(inAView)).IsEqualTo("anna,Ben");
        await Assert.That(string.Join(separator: ",", values: selected.KeysCell.Sample())).IsEqualTo("Ben,anna");
        await Assert.That(values).IsEmpty();

        selectionsStreamSink.Send(SelectionEdit<string>.Deselect("ANNA", "BEN"));
        await Assert.That(Text(inTheRoot)).IsEqualTo(string.Empty);
        await Assert.That(values.Count).IsEqualTo(1);
    }

    [Test]
    public async Task TwoComparersOfTheKeysThrowAtTheCall()
    {
        ReactiveCollection<string, string, int> collection =
            ReactiveCollection<string, string, int>.Create(keySelector: static name => name, initialItems: []);

        ReactiveCollection<string, string, int> ignoresCase =
            ReactiveCollection<string, string, int>.Create(
                keySelector: static name => name,
                keyEqualityComparer: StringComparer.OrdinalIgnoreCase,
                initialItems: []);

        MultipleSelection<string> selection = ignoresCase.CreateMultipleSelection([]);

        ArgumentException? e = await Assert.That(() => collection.Selected(selection)).ThrowsExactly<ArgumentException>();
        await Assert.That(e?.ParamName).IsEqualTo("selection");
    }

    private static ReactiveCollection<int, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream,
        IEnumerable<int> numbers) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems: numbers.Select(static number => TestUtil.Item(number: number, name: "a", score: 1)),
            editStreams: editsStream);

    private static string Keys(ReactiveCollection<int, ItemIdentity, ItemState> collection) =>
        string.Join(separator: ",", values: collection.KeysCell.Sample());

    private static string Text<T>(MultipleSelection<T> selection)
        where T : notnull =>
        Text(selection.SelectedCell.Sample());

    private static string Text<T>(IEnumerable<T> values) =>
        string.Join(separator: ",", values: values.OrderBy(static value => value));

    // Gives an action that watches a selection in a source, and the selected items of each source of the model.
    private static Action WatchSelection(
        DerivedCollectionModel model,
        Requests requests,
        ReactiveCollection<int, ItemIdentity, ItemState> source,
        int cellCount)
    {
        int[] initialKeys = [0, 3, 5, 7, 11, 23];
        HashSet<int> expected = [.. initialKeys.Where(source.KeysCell.Sample().Contains)];

        MultipleSelection<int> selection =
            source.CreateMultipleSelection(
                initialSelection: initialKeys,
                requests.FirstStreamSink,
                requests.SecondStreamSink);

        List<ReactiveCollection<int, ItemIdentity, ItemState>> selectedItems =
            [.. model.Sources.Select(collection => collection.Selected(selection))];

        List<bool>[] values = [.. Enumerable.Range(start: 0, count: cellCount).Select(static _ => new List<bool>())];
        List<bool> validities = [];
        bool hasFailed = false;

        IListener[] listeners =
        [
            .. values.Select((heard, key) => selection.IsSelectedCell(key).Updates().Listen(heard.Add)),
            selection.SelectedCell
                .Lift(cell2: source.KeysCell, f: static (selected, keys) => selected.All(keys.Contains))
                .Listen(validities.Add)
        ];

        return () =>
        {
            model.Check(verify: Verify, recover: Recover);

            foreach ((ReactiveCollection<int, ItemIdentity, ItemState> collection,
                         ReactiveCollection<int, ItemIdentity, ItemState> selected) in model.Sources.Zip(
                         second: selectedItems,
                         resultSelector: static (collection, selected) => (collection, selected)))
            {
                model.Watch(
                    name: "the selected items",
                    collection: selected,
                    expected: () =>
                        DerivedCollectionModel.ItemsOf(collection).Where(item => expected.Contains(item.Key)));
            }
        };

        // A listener of a transaction that fails can run before the failure.
        void Recover()
        {
            hasFailed = true;
            Forget();
        }

        void Forget()
        {
            validities.Clear();

            foreach (List<bool> heard in values)
            {
                heard.Clear();
            }
        }

        void Verify()
        {
            HashSet<int> before = [.. expected];
            HashSet<int> keys = [.. source.KeysCell.Sample()];
            expected.IntersectWith(keys);

            foreach (Action<HashSet<int>, HashSet<int>> request in hasFailed ? [] : requests.Sent)
            {
                request(arg1: expected, arg2: keys);
            }

            DerivedCollectionModel.Require(
                name: "a selection",
                what: "the keys",
                expected: Text(expected),
                actual: Text(selection));

            DerivedCollectionModel.Require(
                name: "a selection",
                what: "the count",
                expected: expected.Count,
                actual: selection.SelectedCell.Sample().Count);

            DerivedCollectionModel.Require(
                name: "a selection",
                what: "a key that the collection does not have",
                expected: false,
                actual: validities.Contains(false));

            for (int key = 0; key < values.Length; key++)
            {
                DerivedCollectionModel.Require(
                    name: "a selection",
                    what: $"the values of the cell of {key}",
                    expected: before.Contains(key) == expected.Contains(key) ? string.Empty : expected.Contains(key).ToString(),
                    actual: string.Join(separator: ",", values: values[key]));

                DerivedCollectionModel.Require(
                    name: "a selection",
                    what: $"the cell of {key}",
                    expected: expected.Contains(key),
                    actual: selection.IsSelectedCell(key).Sample());
            }

            hasFailed = false;
            Forget();
            GC.KeepAlive(listeners);
        }
    }

    /// <summary>The default comparer, with a count of the keys that it hashes.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this comparer adds.
    private sealed class CountingComparer : IEqualityComparer<int>
    {
        internal int Reads { get; set; }

        public bool Equals(int x, int y) => x == y;

        public int GetHashCode(int obj)
        {
            this.Reads++;

            return obj;
        }
    }

    /// <summary>The random requests of one transaction, and what each one does to a plain set.</summary>
    private sealed class Requests
    {
        // ReSharper disable once UnusedAutoPropertyAccessor.Local - The property keeps the listener alive.
        internal IListener? Checks { get; set; }

        internal StreamSink<SelectionEdit<int>> FirstStreamSink { get; } = Stream.CreateSink<SelectionEdit<int>>();

        internal StreamSink<SelectionEdit<int>> SecondStreamSink { get; } = Stream.CreateSink<SelectionEdit<int>>();

        /// <summary>
        ///     The requests of the last transaction in their sequence. Each one gets the
        ///     selection and the keys of the collection.
        /// </summary>
        internal List<Action<HashSet<int>, HashSet<int>>> Sent { get; } = [];

        internal void SendSome(Random random)
        {
            this.Sent.Clear();
            this.Send(random: random, streamSink: this.FirstStreamSink);
            this.Send(random: random, streamSink: this.SecondStreamSink);
        }

        private static (SelectionEdit<int> Edit, Action<HashSet<int>, HashSet<int>> Apply) NewRequest(Random random)
        {
            int[] some = [.. Enumerable.Range(start: 0, count: 1 + random.Next(4)).Select(_ => random.Next(26))];

            return random.Next(8) switch
            {
                0 => (SelectionEdit<int>.Select(some), (selected, keys) => selected.UnionWith(some.Where(keys.Contains))),
                1 => (SelectionEdit<int>.Deselect(some), (selected, _) => selected.ExceptWith(some)),
                2 => (SelectionEdit<int>.Replace(some), (selected, keys) =>
                {
                    selected.Clear();
                    selected.UnionWith(some.Where(keys.Contains));
                }),
                3 => (SelectionEdit<int>.Clear(), static (selected, _) => selected.Clear()),
                4 => (SelectionEdit<int>.SelectAll(), static (selected, keys) => selected.UnionWith(keys)),
                5 => (SelectionEdit<int>.Toggle(some), (selected, keys) => Toggle(selected: selected, keys: keys, toggled: some)),
                _ => (SelectionEdit<int>.Toggle(some[0]),
                    (selected, keys) => Toggle(selected: selected, keys: keys, toggled: [some[0]]))
            };
        }

        private static void Toggle(
            // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the class, which each caller gives.
            HashSet<int> selected,
            // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the class, which each caller gives.
            HashSet<int> keys,
            IEnumerable<int> toggled)
        {
            // ReSharper disable once LoopCanBePartlyConvertedToQuery - The test of one key changes the set for the next one.
            foreach (int key in toggled)
            {
                if (!selected.Remove(key) && keys.Contains(key))
                {
                    selected.Add(key);
                }
            }
        }

        private void Send(Random random, StreamSink<SelectionEdit<int>> streamSink)
        {
            if (random.Next(3) == 0)
            {
                return;
            }

            (SelectionEdit<int> edit, Action<HashSet<int>, HashSet<int>> apply) = NewRequest(random);
            this.Sent.Add(apply);

            if (random.Next(4) == 0)
            {
                (SelectionEdit<int> next, Action<HashSet<int>, HashSet<int>> applyNext) = NewRequest(random);
                edit = edit.Then(next);
                this.Sent.Add(applyNext);
            }

            streamSink.Send(edit);
        }
    }
}
