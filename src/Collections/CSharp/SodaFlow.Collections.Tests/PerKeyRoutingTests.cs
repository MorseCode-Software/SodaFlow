using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     A change goes only to the per-key cells of the keys that it names. These
///     tests hold the per-key cells to the values and the firings that a filter on
///     the full change stream gave.
/// </summary>
public sealed class PerKeyRoutingTests
{
    private const int KeyCount = 16;

    private static ReactiveCollection<int, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream,
        params Item<ItemIdentity, ItemState>[] initial) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems: initial,
            editsStream);

    private static string NameOf(Maybe<ItemState> state) =>
        state.Match(onSome: static s => s.Name + ":" + s.Score, onNone: static () => "none");

    /// <summary>
    ///     A cell that a transaction makes after the change of its key gets that
    ///     change. Here the router exists before the change and sends it. Thus, the
    ///     new cell gets the change again from the firings of the change stream.
    /// </summary>
    [Test]
    public async Task ACellMadeAfterTheRouterSentTheChangeGetsTheChange()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                TestUtil.Item(number: 1, name: "one", score: 10),
                TestUtil.Item(number: 2, name: "two", score: 20));

        // The cell of key 1 makes the router. Its updates come after the router sent the change.
        Cell<Maybe<ItemState>> oneCell = collection.StateCell(1);
        List<string> seen = [];
        Cell<Maybe<ItemState>>? twoCell = null;
        IListener? innerListener = null;

        IListener outerListener =
            oneCell.Updates()
                .Listen(_ =>
                {
                    if (twoCell is not null)
                    {
                        return;
                    }

                    twoCell = collection.StateCell(2);
                    innerListener = twoCell.Updates().Listen(state => seen.Add(NameOf(state)));
                });

        editsStreamSink.Send(TestUtil.Score(key: 1, score: 11).CombineWith(TestUtil.Rename(key: 2, name: "two again")));
        editsStreamSink.Send(TestUtil.Rename(key: 2, name: "two later"));

        outerListener.Dispose();
        innerListener?.Dispose();

        await Assert.That(seen)
            .IsEquivalentTo(expected: ["two again:20", "two later:20"], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     The same, when the new cell is the first per-key cell of the collection.
    ///     Thus, the transaction makes the router after the change.
    /// </summary>
    [Test]
    public async Task TheFirstCellMadeAfterTheChangeGetsTheChange()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, TestUtil.Item(number: 2, name: "two", score: 20));

        List<string> seen = [];
        Cell<Maybe<ItemState>>? twoCell = null;
        IListener? innerListener = null;

        IListener outerListener =
            collection.ItemChangesStream.Listen(_ =>
            {
                if (twoCell is not null)
                {
                    return;
                }

                twoCell = collection.StateCell(2);
                innerListener = twoCell.Updates().Listen(state => seen.Add(NameOf(state)));
            });

        editsStreamSink.Send(TestUtil.Rename(key: 2, name: "two again"));
        editsStreamSink.Send(TestUtil.Rename(key: 2, name: "two later"));

        outerListener.Dispose();
        innerListener?.Dispose();

        await Assert.That(seen)
            .IsEquivalentTo(expected: ["two again:20", "two later:20"], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     An add and an update of the same key in one edit name that key two times.
    ///     The cell of the key fires one time, with the value after the two edits.
    /// </summary>
    [Test]
    public async Task AKeyThatAChangeNamesTwoTimesFiresOneTime()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, TestUtil.Item(number: 1, name: "one", score: 10));

        List<string> seen = [];
        IListener listener = collection.StateCell(3).Updates().Listen(state => seen.Add(NameOf(state)));

        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 3, name: "three", score: 30)).CombineWith(TestUtil.Score(key: 3, score: 33)));

        listener.Dispose();

        await Assert.That(seen).IsEquivalentTo(expected: ["three:33"], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     Random edits, each checked against a filter on the full change stream,
    ///     which is how a per-key cell was made before. The state cell of each key
    ///     must fire the same values in the same transactions as the filter.
    /// </summary>
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task StateCellsOfTheCollectionFireAsAFilterOnTheChangeStream(int seed)
    {
        Random random = new(seed);

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial: [.. Enumerable.Range(start: 0, count: KeyCount / 2).Select(static n => TestUtil.Item(number: n * 2, name: "n" + n, score: n))]);

        List<string> routed = [];
        List<string> filtered = [];
        List<IListener> listeners = [];

        // A box, thus each listener reads the step of the transaction that runs it.
        StrongBox<int> step = new(0);

        for (int key = 0; key < KeyCount; key++)
        {
            int k = key;
            Cell<Maybe<ItemState>> cell = collection.StateCell(k);

            Cell<Maybe<ItemState>> filterCell =
                collection.ItemChangesStream
                    .Filter(change => change.WasChanged(k))
                    .Map(change => change.TryGetNewState(key: k, state: out ItemState? state) ? Maybe.Some(state) : Maybe<ItemState>.None)
                    .Hold(cell.Sample());

            listeners.Add(cell.Updates().Listen(state => routed.Add(step.Value + " " + k + " " + NameOf(state))));

            listeners.Add(
                filterCell.Updates().Listen(state => filtered.Add(step.Value + " " + k + " " + NameOf(state))));
        }

        HashSet<int> present = [.. Enumerable.Range(start: 0, count: KeyCount / 2).Select(static n => n * 2)];

        for (step.Value = 1; step.Value <= 200; step.Value++)
        {
            editsStreamSink.Send(RandomEdit(random: random, present: present));
        }

        listeners.ForEach(static listener => listener.Dispose());

        // The cells of different keys fire at the same instant, and SodaFlow defines no sequence
        // between them. The filters fired in the sequence of their construction, and the router fires in the
        // sequence of the keys in the change. Thus, the two lists hold the same entries in a different
        // sequence. Each entry starts with its transaction, thus an entry in a different transaction is not in the other list.
        await Assert.That(routed.Count).IsGreaterThan(100);
        await Assert.That(routed).IsEquivalentTo(expected: filtered, ordering: CollectionOrdering.Any);
    }

    /// <summary>
    ///     Random edits and moves of the criteria, the sort, and the page, each
    ///     checked against the keys of each view. After each transaction, each cell
    ///     of each key has the value of that key in the view. No cell fires two or
    ///     more times in a transaction.
    /// </summary>
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task PerKeyCellsOfEachViewAgreeWithTheViewAfterEachTransaction(int seed)
    {
        Random random = new(seed);

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        CellSink<bool> evenOnlyCellSink = Cell.CreateSink(false);
        CellSink<int> offsetCellSink = Cell.CreateSink(0);

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial: [.. Enumerable.Range(start: 0, count: KeyCount / 2).Select(static n => TestUtil.Item(number: n * 2, name: "n" + n, score: n))]);

        ReactiveCollection<int, ItemIdentity, ItemState> filtered =
            collection.Filter(
                criteriaCell: evenOnlyCellSink,
                predicate: static (even, identity, _) => !even || identity.Number % 2 == 0);

        ReactiveCollection<int, ItemIdentity, ItemState>[] views =
        [
            collection,
            filtered,
            collection.SortBy(static (_, state) => state.Score),
            filtered.SortBy(static (_, state) => state.Score),
            collection.SortByKey().Slice(offsetCell: offsetCellSink, limitCell: Cell.Constant(5))
        ];

        List<(ReactiveCollection<int, ItemIdentity, ItemState> View, int Key, Cell<Maybe<ItemState>> State, Cell<Maybe<ItemIdentity>> Identity, Cell<Maybe<Item<ItemIdentity, ItemState>>> Item)> cells = [];
        List<IListener> listeners = [];
        HashSet<string> firedInStep = [];
        List<string> twice = [];

        // A box, thus each listener reads the step of the transaction that runs it.
        StrongBox<int> step = new(0);

        foreach (ReactiveCollection<int, ItemIdentity, ItemState> view in views)
        {
            for (int key = 0; key < KeyCount; key++)
            {
                int k = key;
                string name = Array.IndexOf(array: views, value: view) + "/" + k;
                Cell<Maybe<ItemState>> stateCell = view.StateCell(k);
                Cell<Maybe<ItemIdentity>> identityCell = view.IdentityCell(k);
                Cell<Maybe<Item<ItemIdentity, ItemState>>> itemCell = view.ItemCell(k);

                cells.Add((view, k, stateCell, identityCell, itemCell));

                // Half of the keys have listeners, and the other half are only held.
                if (k % 2 == 0)
                {
                    listeners.Add(stateCell.Updates().Listen(_ => Fired(name + " state")));
                    listeners.Add(identityCell.Updates().Listen(_ => Fired(name + " identity")));
                    listeners.Add(itemCell.Updates().Listen(_ => Fired(name + " item")));
                }
            }
        }

        HashSet<int> present = [.. Enumerable.Range(start: 0, count: KeyCount / 2).Select(static n => n * 2)];
        List<string> mismatches = [];

        for (step.Value = 1; step.Value <= 150; step.Value++)
        {
            int choice = random.Next(6);
            bool edit = choice <= 3;
            bool flip = choice is 3 or 4;
            bool page = choice is 2 or 5;

            Transaction.RunVoid(() =>
            {
                if (edit)
                {
                    editsStreamSink.Send(RandomEdit(random: random, present: present));
                }

                if (flip)
                {
                    evenOnlyCellSink.Send(!evenOnlyCellSink.Sample());
                }

                if (page)
                {
                    offsetCellSink.Send(random.Next(3) * 5);
                }
            });

            CollectionSnapshot<int, ItemIdentity, ItemState> root = collection.SnapshotCell.Sample();

            // A reset of a view reads its scope and not its maps for a key on one side only. That is correct
            // only when each key of each view is a key of the store.
            mismatches.AddRange(
                views.SelectMany((view, index) =>
                    view.KeysCell.Sample()
                        .Where(key => !root.ContainsKey(key))
                        .Select(key => $"step {step.Value} view {index} key {key}: not in the store")));

            foreach ((ReactiveCollection<int, ItemIdentity, ItemState> view, int key, Cell<Maybe<ItemState>> stateCell, Cell<Maybe<ItemIdentity>> identityCell, Cell<Maybe<Item<ItemIdentity, ItemState>>> itemCell) in cells)
            {
                Item<ItemIdentity, ItemState>? expected =
                    view.KeysCell.Sample().Contains(key) && root.TryGetItem(key: key, item: out Item<ItemIdentity, ItemState>? found)
                        ? found
                        : null;

                string expectedState = expected is null ? "none" : expected.State.Name + ":" + expected.State.Score;
                string expectedIdentity = expected is null ? "none" : expected.Identity.Code;

                string actualState = NameOf(stateCell.Sample());
                string actualIdentity = identityCell.Sample().Match(onSome: static i => i.Code, onNone: static () => "none");
                string actualItem = itemCell.Sample().Match(onSome: static i => i.State.Name + ":" + i.State.Score, onNone: static () => "none");

                if (actualState != expectedState || actualIdentity != expectedIdentity || actualItem != expectedState)
                {
                    mismatches.Add($"step {step.Value} view {Array.IndexOf(array: views, value: view)} key {key}: {actualState} {actualIdentity} {actualItem}, expected {expectedState} {expectedIdentity}");
                }
            }

            firedInStep.Clear();
        }

        listeners.ForEach(static listener => listener.Dispose());

        await Assert.That(mismatches).IsEmpty();
        await Assert.That(twice).IsEmpty();

        return;

        void Fired(string what)
        {
            if (!firedInStep.Add(what))
            {
                twice.Add("step " + step.Value + ": " + what);
            }
        }
    }

    /// <summary>
    ///     A reset names no key, thus it goes to the cell of each key on its two sides.
    ///     A key that stays in the view with an equal identity and an equal state has
    ///     no change, and its cells do not fire. A new order, a new page, and an edit
    ///     that moves many other keys each give a reset here.
    /// </summary>
    [Test]
    public async Task AResetDoesNotFireTheCellsOfAKeyThatItLeavesAsItWas()
    {
        const int count = 3000;
        const int watched = 10;

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    .. Enumerable.Range(start: 1, count: count)
                        .Select(static n => TestUtil.Item(number: n, name: "n", score: n))
                ]);

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink =
            Cell.CreateSink(KeyOrder<int, ItemIdentity, ItemState>.By(static (_, state) => state.Score));

        CellSink<int> offsetCellSink = Cell.CreateSink(0);

        ReactiveCollection<int, ItemIdentity, ItemState> page =
            collection.SortBy(orderCellSink).Slice(offsetCell: offsetCellSink, limitCell: Cell.Constant(count));

        List<string> fired = [];

        using IListener identityListener = page.IdentityCell(watched).Updates().Listen(_ => fired.Add("identity"));
        using IListener stateListener = page.StateCell(watched).Updates().Listen(_ => fired.Add("state"));
        using IListener itemListener = page.ItemCell(watched).Updates().Listen(_ => fired.Add("item"));

        orderCellSink.Send(KeyOrder<int, ItemIdentity, ItemState>.ByDescending(static (_, s) => s.Score));

        await Assert.That(fired).IsEmpty().Because("a new order leaves the key in the page");

        offsetCellSink.Send(1);

        await Assert.That(fired).IsEmpty().Because("a new page that keeps the key leaves it as it was");

        editsStreamSink.Send(
            Enumerable.Range(start: 1001, count: count / 2)
                .Select(static n => TestUtil.Score(key: n, score: n + count))
                .Aggregate(static (all, edit) => all.CombineWith(edit)));

        await Assert.That(fired).IsEmpty().Because("an edit of other keys leaves the key as it was");
        await Assert.That(page.KeysCell.Sample().Contains(watched)).IsTrue();

        // A key that the reset changes fires its cells.
        offsetCellSink.Send(count - watched + 1);

        await Assert.That(fired)
            .IsEquivalentTo(expected: ["identity", "state", "item"], ordering: CollectionOrdering.Any)
            .Because("the new page does not hold the key");
    }

    /// <summary>
    ///     A value type has no instance. The default comparer of the state decides,
    ///     thus a state that keeps an equal value through a reset does not fire.
    /// </summary>
    [Test]
    public async Task AResetDoesNotFireTheCellsOfAKeyWhoseValueTypeStateStaysEqual()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, int>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, int>>();

        ReactiveCollection<int, ItemIdentity, int> collection =
            ReactiveCollection<int, ItemIdentity, int>.Create(
                keySelector: TestUtil.KeyOf,
                initialItems:
                [
                    .. Enumerable.Range(start: 1, count: 20)
                        .Select(static n =>
                            new Item<ItemIdentity, int>(identity: new ItemIdentity(Number: n, Code: $"C{n}"), state: n))
                ],
                editsStreamSink);

        CellSink<KeyOrder<int, ItemIdentity, int>> orderCellSink =
            Cell.CreateSink(KeyOrder<int, ItemIdentity, int>.By(static (_, state) => state));

        ReactiveCollection<int, ItemIdentity, int> page =
            collection.SortBy(orderCellSink).Slice(offsetCell: Cell.Constant(0), limitCell: Cell.Constant(20));

        List<string> fired = [];

        using IListener identityListener = page.IdentityCell(10).Updates().Listen(_ => fired.Add("identity"));
        using IListener stateListener = page.StateCell(10).Updates().Listen(_ => fired.Add("state"));
        using IListener itemListener = page.ItemCell(10).Updates().Listen(_ => fired.Add("item"));

        orderCellSink.Send(KeyOrder<int, ItemIdentity, int>.ByDescending(static (_, s) => s));

        await Assert.That(fired).IsEmpty().Because("the state of the key keeps an equal value");

        // A changed value fires the state and the item, and not the identity.
        Transaction.RunVoid(() =>
        {
            orderCellSink.Send(KeyOrder<int, ItemIdentity, int>.By(static (_, s) => s));

            editsStreamSink.Send(
                CollectionEdit<int, ItemIdentity, int>.Update(key: 10, transform: static s => s + 100));
        });

        await Assert.That(fired)
            .IsEquivalentTo(expected: ["state", "item"], ordering: CollectionOrdering.Any)
            .Because("the reset gives the key a different state");
    }

    /// <summary>
    ///     The cells of a view of a key that stays in the view fire for the same edits
    ///     as the cells of the collection: for each edit that writes the key, also
    ///     with the instances that it has, and for no other edit. A new order in the
    ///     transaction of the edit makes no difference.
    /// </summary>
    [Test]
    [Arguments("update to the same state", false, 1, 0, 1)]
    [Arguments("update to the same state", true, 1, 0, 1)]
    [Arguments("update to an equal state", false, 1, 0, 1)]
    [Arguments("update to an equal state", true, 1, 0, 1)]
    [Arguments("replacement with the same item", false, 1, 1, 1)]
    [Arguments("replacement with the same item", true, 1, 1, 1)]
    [Arguments("replacement with a new identity and the same state", false, 1, 1, 1)]
    [Arguments("replacement with a new identity and the same state", true, 1, 1, 1)]
    [Arguments("replacement with an equal item", false, 1, 1, 1)]
    [Arguments("replacement with an equal item", true, 1, 1, 1)]
    [Arguments("add of a key that goes before it", false, 0, 0, 0)]
    [Arguments("add of a key that goes before it", true, 0, 0, 0)]
    public async Task TheCellsOfAViewFireForTheEditsThatFireTheCellsOfTheCollection(
        string editName,
        bool withNewOrder,
        int stateFirings,
        int identityFirings,
        int itemFirings)
    {
        const int watched = 2;

        ItemIdentity identity = new(Number: watched, Code: "code");
        ItemState state = new(Name: "n", Score: watched);

        CollectionEdit<int, ItemIdentity, ItemState> edit =
            editName switch
            {
                "update to the same state" => Update(static before => before),
                "update to an equal state" => Update(static before => new ItemState(Name: before.Name, Score: before.Score)),
                "replacement with the same item" => Replace(identity: identity, state: state),
                "replacement with a new identity and the same state" =>
                    Replace(identity: identity with { Code = "new" }, state: state),
                "replacement with an equal item" =>
                    Replace(
                        identity: new ItemIdentity(Number: watched, Code: "code"),
                        state: new ItemState(Name: "n", Score: watched)),
                "add of a key that goes before it" => TestUtil.Add(TestUtil.Item(number: 0, name: "n", score: 0)),
                _ => throw new ArgumentOutOfRangeException(paramName: nameof(editName), actualValue: editName, message: null)
            };

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    TestUtil.Item(number: 1, name: "n", score: 1),
                    new Item<ItemIdentity, ItemState>(identity: identity, state: state),
                    TestUtil.Item(number: 3, name: "n", score: 3)
                ]);

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink =
            Cell.CreateSink(KeyOrder<int, ItemIdentity, ItemState>.By(static (_, itemState) => itemState.Score));

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(orderCellSink);

        (string Name, ReactiveCollection<int, ItemIdentity, ItemState> Collection)[] places =
        [
            (Name: "collection", Collection: collection),
            (Name: "filter", Collection: collection.Filter(static (_, itemState) => itemState.Score < 10)),
            (Name: "sort", Collection: sorted),
            (Name: "slice", Collection: sorted.Slice(offset: 0, limit: 4)),
            (Name: "filter of a slice", Collection: sorted.Take(4).Filter(static (_, itemState) => itemState.Score < 10))
        ];

        List<string> fired = [];
        List<IListener> listeners = [];

        foreach ((string name, ReactiveCollection<int, ItemIdentity, ItemState> place) in places)
        {
            listeners.Add(place.StateCell(watched).Updates().Listen(_ => fired.Add(name + " state")));
            listeners.Add(place.IdentityCell(watched).Updates().Listen(_ => fired.Add(name + " identity")));
            listeners.Add(place.ItemCell(watched).Updates().Listen(_ => fired.Add(name + " item")));
        }

        Transaction.RunVoid(() =>
        {
            editsStreamSink.Send(edit);

            if (withNewOrder)
            {
                orderCellSink.Send(KeyOrder<int, ItemIdentity, ItemState>.ByDescending(static (_, itemState) => itemState.Score));
            }
        });

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }

        string[] expected =
        [
            .. places.SelectMany(place =>
                Enumerable.Repeat(element: place.Name + " state", count: stateFirings)
                    .Concat(Enumerable.Repeat(element: place.Name + " identity", count: identityFirings))
                    .Concat(Enumerable.Repeat(element: place.Name + " item", count: itemFirings)))
        ];

        await Assert.That(fired).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Any);

        return;

        static CollectionEdit<int, ItemIdentity, ItemState> Update(Func<ItemState, ItemState> transform) =>
            CollectionEdit<int, ItemIdentity, ItemState>.Update(key: watched, transform: transform);

        static CollectionEdit<int, ItemIdentity, ItemState> Replace(ItemIdentity identity, ItemState state) =>
            TestUtil.Remove(watched)
                .CombineWith(TestUtil.Add(new Item<ItemIdentity, ItemState>(identity: identity, state: state)));
    }

    /// <summary>
    ///     An edit removes a key and adds it again in the transaction of a reset. That
    ///     writes the key, thus its cells fire one time each, as the cells of the
    ///     collection do. It makes no difference if the records are the same
    ///     instances or equal new ones.
    /// </summary>
    [Test]
    public async Task AResetFiresTheCellsOfAKeyThatItsEditReplaces()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    .. Enumerable.Range(start: 1, count: 20)
                        .Select(static n => TestUtil.Item(number: n, name: "n", score: n))
                ]);

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink =
            Cell.CreateSink(KeyOrder<int, ItemIdentity, ItemState>.By(static (_, state) => state.Score));

        ReactiveCollection<int, ItemIdentity, ItemState> page =
            collection.SortBy(orderCellSink).Slice(offsetCell: Cell.Constant(0), limitCell: Cell.Constant(20));

        List<string> fired = [];

        using IListener identityListener = page.IdentityCell(10).Updates().Listen(_ => fired.Add("identity"));
        using IListener stateListener = page.StateCell(10).Updates().Listen(_ => fired.Add("state"));
        using IListener itemListener = page.ItemCell(10).Updates().Listen(_ => fired.Add("item"));

        Item<ItemIdentity, ItemState> sameItem =
            collection.SnapshotCell.Sample().TryGetItem(key: 10, item: out Item<ItemIdentity, ItemState>? item)
                ? item
                : throw new InvalidOperationException("The snapshot does not hold key 10.");

        Transaction.RunVoid(() =>
        {
            orderCellSink.Send(KeyOrder<int, ItemIdentity, ItemState>.ByDescending(static (_, s) => s.Score));
            editsStreamSink.Send(TestUtil.Remove(10).CombineWith(TestUtil.Add(sameItem)));
        });

        await Assert.That(fired)
            .IsEquivalentTo(expected: ["identity", "state", "item"], ordering: CollectionOrdering.Any)
            .Because("the edit writes the key, with the records that it had");

        fired.Clear();

        Transaction.RunVoid(() =>
        {
            orderCellSink.Send(KeyOrder<int, ItemIdentity, ItemState>.By(static (_, s) => s.Score));

            editsStreamSink.Send(
                TestUtil.Remove(10).CombineWith(TestUtil.Add(TestUtil.Item(number: 10, name: "n", score: 10))));
        });

        await Assert.That(fired)
            .IsEquivalentTo(expected: ["identity", "state", "item"], ordering: CollectionOrdering.Any)
            .Because("the reset gives the key new records, which are equal to the records before them");
    }

    /// <summary>
    ///     A window that moves is not a reset. It reports a removal and an insert for
    ///     each key from the first position that differs. A key that stays in the
    ///     window with an equal identity and an equal state has no change, and its
    ///     cells do not fire. The cells of a key that enters, leaves, or gets a
    ///     different state fire. Few cells read the change with a scan of its
    ///     operations, and many cells read it with its index.
    /// </summary>
    [Test]
    [Arguments("take", false)]
    [Arguments("take", true)]
    [Arguments("slice", false)]
    [Arguments("slice", true)]
    [Arguments("filter below take", false)]
    [Arguments("filter below take", true)]
    public async Task AWindowThatMovesFiresOnlyTheCellsOfAKeyThatChanges(string stage, bool manyCells)
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    .. Enumerable.Range(start: 1, count: 10)
                        .Select(static n => TestUtil.Item(number: n, name: "n", score: n * 10))
                ]);

        ReactiveCollection<int, ItemIdentity, ItemState> sorted = collection.SortBy(static (_, state) => state.Score);

        ReactiveCollection<int, ItemIdentity, ItemState> view = stage switch
        {
            "take" => sorted.Take(5),
            "slice" => sorted.Slice(offset: 1, limit: 5),
            _ => sorted.Take(5).Filter(static (_, state) => state.Score < 1000)
        };

        // The keys that enter the window or go out of it at the first two steps. The window of the slice
        // starts one key lower.
        int[] moved = stage == "slice" ? [1, 6] : [5, 99];

        // With few cells, each change gets fewer lookups than the count that builds the index.
        int[] watched = manyCells ? [1, 2, 3, 4, 5, 6, 99] : [4, moved[0]];

        List<string> fired = [];
        List<IListener> listeners = WatchCells(view: view, keys: watched, fired: fired.Add);

        // A key enters above the window, thus each key of the window moves one position.
        editsStreamSink.Send(TestUtil.Add(TestUtil.Item(number: 99, name: "n", score: 5)));

        await Assert.That(fired)
            .IsEquivalentTo(expected: AllCellsOf(keys: moved, watched: watched), ordering: CollectionOrdering.Any)
            .Because("only a key that enters or leaves the window changes");

        fired.Clear();
        editsStreamSink.Send(TestUtil.Remove(99));

        await Assert.That(fired)
            .IsEquivalentTo(expected: AllCellsOf(keys: moved, watched: watched), ordering: CollectionOrdering.Any)
            .Because("only a key that enters or leaves the window changes");

        fired.Clear();
        editsStreamSink.Send(TestUtil.Score(key: 4, score: 15));

        listeners.ForEach(static listener => listener.Dispose());

        await Assert.That(fired)
            .IsEquivalentTo(expected: ["4 state", "4 item"], ordering: CollectionOrdering.Any)
            .Because("the key that moves in the window has a different state, and the other keys stay equal");
    }

    /// <summary>
    ///     A key that only an update names fires its state and its item, also with an
    ///     equal state, as on the collection. A window that moves in the same change
    ///     does not fire the cells of the keys that it leaves as they were.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AKeyThatOnlyAnUpdateNamesFiresWhenTheWindowMoves(bool manyCells)
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial:
                [
                    .. Enumerable.Range(start: 1, count: 12)
                        .Select(static n => TestUtil.Item(number: n, name: "n", score: n * 10))
                ]);

        ReactiveCollection<int, ItemIdentity, ItemState> top =
            collection.SortBy(static (_, state) => state.Score).Take(10);

        // With many cells, the change of the window has eight updates and four more operations. Thus,
        // it builds its index.
        int[] watched = manyCells ? [.. Enumerable.Range(start: 1, count: 10)] : [1, 9];

        List<string> fired = [];
        List<IListener> listeners = WatchCells(view: top, keys: watched, fired: fired.Add);

        // Key 98 goes between keys 8 and 9. Thus, key 9 moves one position, and key 10 leaves the window. The
        // updates give equal states.
        editsStreamSink.Send(
            Enumerable.Range(start: 1, count: 8)
                .Select(static n => TestUtil.Score(key: n, score: n * 10))
                .Aggregate(
                    seed: TestUtil.Add(TestUtil.Item(number: 98, name: "n", score: 85)),
                    func: static (all, edit) => all.CombineWith(edit)));

        listeners.ForEach(static listener => listener.Dispose());

        string[] expected =
        [
            .. watched.Where(static key => key <= 8).SelectMany(static key => new[] { key + " state", key + " item" }),
            .. AllCellsOf(keys: [10], watched: watched)
        ];

        await Assert.That(fired)
            .IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Any)
            .Because("an update fires the cells of its key, and key 9 stays in the window as it was");
    }

    /// <summary>The name of each cell of each key that is in the two lists.</summary>
    private static string[] AllCellsOf(IEnumerable<int> keys, IEnumerable<int> watched) =>
    [
        .. keys.Intersect(watched).SelectMany(static key => new[] { key + " identity", key + " state", key + " item" })
    ];

    /// <summary>Gives the name of each cell of the keys to the action when the cell fires.</summary>
    private static List<IListener> WatchCells(
        ReactiveCollection<int, ItemIdentity, ItemState> view,
        IEnumerable<int> keys,
        Action<string> fired)
    {
        List<IListener> listeners = [];

        foreach (int key in keys)
        {
            listeners.Add(view.IdentityCell(key).Updates().Listen(_ => fired(key + " identity")));
            listeners.Add(view.StateCell(key).Updates().Listen(_ => fired(key + " state")));
            listeners.Add(view.ItemCell(key).Updates().Listen(_ => fired(key + " item")));
        }

        return listeners;
    }

    /// <summary>
    ///     Per-key cells that nothing holds, on many keys, then a collection, and then
    ///     more cells. The new cells make the router prune the dead routes. A cell
    ///     that something holds continues to get its changes.
    /// </summary>
    [Test]
    public async Task AHeldCellKeepsItsChangesAfterTheCellsAroundItAreCollected()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial: [.. Enumerable.Range(start: 0, count: 300).Select(static n => TestUtil.Item(number: n, name: "n" + n, score: n))]);

        List<string> seen = [];
        IListener listener = collection.StateCell(5).Updates().Listen(state => seen.Add(NameOf(state)));

        MakeCells(collection: collection, from: 100, count: 100);
        Collect();
        MakeCells(collection: collection, from: 200, count: 100);

        editsStreamSink.Send(
            TestUtil.Rename(key: 5, name: "five")
                .CombineWith(TestUtil.Rename(key: 150, name: "gone"))
                .CombineWith(TestUtil.Rename(key: 250, name: "new")));

        editsStreamSink.Send(TestUtil.Remove(5));

        listener.Dispose();

        await Assert.That(seen).IsEquivalentTo(expected: ["five:5", "none"], ordering: CollectionOrdering.Matching);
        await Assert.That(NameOf(collection.StateCell(250).Sample())).IsEqualTo("new:250");
    }

    /// <summary>
    ///     A cell that nothing holds goes to the collector, while a cell of the same
    ///     collection keeps the router alive.
    /// </summary>
    [Test]
    public async Task APerKeyCellThatNothingHoldsIsCollectedWhileTheRouterLives()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                TestUtil.Item(number: 1, name: "one", score: 10),
                TestUtil.Item(number: 2, name: "two", score: 20));

        Cell<Maybe<ItemState>> heldCell = collection.StateCell(1);
        WeakReference dropped = MakeDroppedCell(collection: collection, key: 2);

        Collect();

        // A change of the key visits the dead route and removes it. The collector then removes the cell.
        editsStreamSink.Send(TestUtil.Rename(key: 2, name: "two again"));

        Collect();

        await Assert.That(dropped.IsAlive).IsFalse();
        await Assert.That(NameOf(heldCell.Sample())).IsEqualTo("one:10");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference MakeDroppedCell(ReactiveCollection<int, ItemIdentity, ItemState> collection, int key) =>
        new(collection.StateCell(key));

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    // Not inline, thus the JIT holds no reference to a cell after the return.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void MakeCells(ReactiveCollection<int, ItemIdentity, ItemState> collection, int from, int count)
    {
        for (int key = from; key < from + count; key++)
        {
            _ = collection.StateCell(key).Sample();
        }
    }

    /// <summary>
    ///     One to three edits of keys in the range, combined in one edit, each to a
    ///     different key. Sometimes the edit adds a key and updates it again, which
    ///     names the key two times.
    /// </summary>
    // ReSharper disable once SuggestBaseTypeForParameter - The callers give a HashSet, and its calls cost less than calls through an interface.
    private static CollectionEdit<int, ItemIdentity, ItemState> RandomEdit(Random random, HashSet<int> present)
    {
        List<CollectionEdit<int, ItemIdentity, ItemState>> parts = [];
        HashSet<int> used = [];
        int count = 1 + random.Next(3);

        for (int i = 0; i < count; i++)
        {
            int key = random.Next(KeyCount);

            if (!used.Add(key))
            {
                continue;
            }

            CollectionEdit<int, ItemIdentity, ItemState> one;

            if (!present.Contains(key))
            {
                one = TestUtil.Add(TestUtil.Item(number: key, name: "k" + key, score: random.Next(100)));

                if (random.Next(3) == 0)
                {
                    one = one.CombineWith(TestUtil.Score(key: key, score: random.Next(100)));
                }

                present.Add(key);
            }
            else
            {
                switch (random.Next(3))
                {
                    case 0:
                        one = TestUtil.Remove(key);
                        present.Remove(key);

                        break;
                    case 1:
                        one = TestUtil.Score(key: key, score: random.Next(100));

                        break;
                    default:
                        one = TestUtil.Rename(key: key, name: "r" + random.Next(100));

                        break;
                }
            }

            parts.Add(one);
        }

        // The loop always makes the first edit, because the loop uses no key before it. Thus, the list is
        // not empty.
        return parts.Aggregate(static (first, second) => first.CombineWith(second));
    }
}
