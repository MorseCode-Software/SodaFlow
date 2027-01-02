using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     The operations of a window: a model check over random edits, and the
///     edits that give the fewest operations.
/// </summary>
/// <remarks>
///     <para>
///         A consumer applies the operations of a change in sequence to its list
///         of keys. The model check does that for the window and for two stages
///         below it, and compares each list with the keys of its stage after each
///         step. It also compares the window with the keys of the stage above it.
///     </para>
///     <para>
///         The window names a key only when the key enters, leaves, moves, or
///         changes. Thus, a key that stays in the window, and that no edit of the
///         step changed, gets no operation. A key that an edit changed, and that
///         stays, gets an operation, or the stages below do not learn of it. A key
///         gets one operation, or a removal and then an insert when an edit
///         replaced its item.
///     </para>
/// </remarks>
public sealed class WindowOperationTests
{
    private const int Seeds = 300;
    private const int StepsForEachSeed = 60;

    private static readonly KeyOrder<int, ItemIdentity, ItemState>[] Orders =
    [
        KeyOrder<int, ItemIdentity, ItemState>.By(static (_, state) => state.Score),
        KeyOrder<int, ItemIdentity, ItemState>.By(static (_, state) => -state.Score),
        KeyOrder<int, ItemIdentity, ItemState>.ByKey()
    ];

    private static ReactiveCollection<int, ItemIdentity, ItemState> Create(
        Stream<CollectionEdit<int, ItemIdentity, ItemState>> editsStream,
        IEnumerable<Item<ItemIdentity, ItemState>> initial) =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems: initial,
            editsStream);

    private static ReactiveCollection<int, ItemIdentity, ItemState> ByScoreDescending(
        ReactiveCollection<int, ItemIdentity, ItemState> upstream) =>
        CollectionViewUtility.SortByImpl(
            upstream: upstream,
            selector: static (_, state) => state.Score,
            sortComparer: Comparer<int>.Default,
            keyComparer: Comparer<int>.Default,
            isDescending: true);

    private static bool PassesBelow(ItemState state) => state.Score % 3 != 0;

    [Test]
    public async Task TheOperationsOfAWindowAddUpToItsKeysAndNameOnlyTheKeysThatChange()
    {
        List<string> failures = [];

        for (int seed = 0; seed < Seeds && failures.Count == 0; seed++)
        {
            failures.AddRange(Run(seed).Select(failure => $"seed {seed}: {failure}"));
        }

        await Assert.That(failures).IsEmpty();
    }

    /// <summary>
    ///     The key with the lowest score moves to the top of a window of five over
    ///     ten keys. One key enters and one key leaves. The four keys that only
    ///     shift get no operation.
    /// </summary>
    [Test]
    public async Task AKeyThatMovesToTheTopOfATakeGivesOneInsertAndOneRemoval()
    {
        List<string> operations = Operations(edit: TestUtil.Score(key: 1, score: 1_000), limit: 5);

        await Assert.That(operations)
            .IsEquivalentTo(expected: ["ViewRemove:6@4", "ViewInsert:1@0"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnEditBelowAWindowGivesNoOperation()
    {
        // The key with the score 20 moves under the key with the score 10. The two are below the window.
        List<string> operations = Operations(edit: TestUtil.Score(key: 2, score: 5), limit: 5);

        await Assert.That(operations).IsEmpty();
    }

    [Test]
    public async Task AKeyThatMovesInAWindowGivesOneMove()
    {
        // The window holds the keys 10, 9, 8, 7, and 6. Key 7 moves above key 9.
        List<string> operations = Operations(edit: TestUtil.Score(key: 7, score: 95), limit: 5);

        await Assert.That(operations)
            .IsEquivalentTo(expected: ["ViewMove:7@3->1"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnItemThatAnEditReplacesInAWindowGivesARemovalAndAnInsertAtItsPosition()
    {
        CollectionEdit<int, ItemIdentity, ItemState> replace =
            TestUtil.Remove(8).CombineWith(TestUtil.Add(TestUtil.Item(number: 8, name: "new", score: 80)));

        List<string> operations = Operations(edit: replace, limit: 5);

        await Assert.That(operations)
            .IsEquivalentTo(expected: ["ViewRemove:8@2", "ViewInsert:8@2"], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A removal above a slice moves keys out of its front and into its back.
    ///     Below the limit of operations, the slice lists those keys. Above it, the
    ///     slice builds again.
    /// </summary>
    [Test]
    [Arguments(400, false)]
    [Arguments(900, true)]
    public async Task ARemovalAboveASliceListsTheKeysThatCrossItsEdgesOrBuildsAgain(int removed, bool resets)
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial: Enumerable.Range(start: 0, count: 4_000)
                    .Select(static n => TestUtil.Item(number: n, name: $"n{n}", score: n)));

        ReactiveCollection<int, ItemIdentity, ItemState> window =
            CollectionViewUtility.SliceImpl(upstream: collection, offset: 1_000, limit: 2_000);

        List<int> model = TestUtil.Keys(window.KeysCell.Sample());
        List<CollectionViewChange<int, ItemIdentity, ItemState>> changes = [];

        using IListener listener = window.KeyChangesStream.Listen(changes.Add);

        editsStreamSink.Send(TestUtil.Remove([.. Enumerable.Range(start: 0, count: removed)]));

        await Assert.That(changes.Count).IsEqualTo(1);
        await Assert.That(changes[0].IsReset).IsEqualTo(resets);

        if (!resets)
        {
            await Assert.That(changes[0].Operations.Count).IsEqualTo(2 * removed);

            await Assert.That(changes[0].Operations.All(operation => ApplyOne(model: model, operation: operation)))
                .IsTrue();

            await Assert.That(model)
                .IsEquivalentTo(
                    expected: TestUtil.Keys(window.KeysCell.Sample()),
                    ordering: CollectionOrdering.Matching);
        }

        await Assert.That(TestUtil.Keys(window.KeysCell.Sample()))
            .IsEquivalentTo(
                expected: Enumerable.Range(start: 1_000 + removed, count: 2_000),
                ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     The operations of one edit on a window of the highest scores over ten
    ///     keys, where key n has the score 10 n.
    /// </summary>
    private static List<string> Operations(CollectionEdit<int, ItemIdentity, ItemState> edit, int limit)
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(
                editsStream: editsStreamSink,
                initial: Enumerable.Range(start: 1, count: 10)
                    .Select(static n => TestUtil.Item(number: n, name: $"n{n}", score: n * 10)));

        ReactiveCollection<int, ItemIdentity, ItemState> window =
            CollectionViewUtility.TakeImpl(upstream: ByScoreDescending(collection), limit: limit);

        List<string> operations = [];

        using IListener listener =
            window.KeyChangesStream.Listen(change => operations.AddRange(change.Operations.Select(Describe)));

        editsStreamSink.Send(edit);

        return operations;
    }

    private static string Describe(ViewOperation<int> operation) =>
        operation switch
        {
            ViewInsert<int> insert => $"ViewInsert:{insert.Key}@{insert.Index}",
            ViewRemove<int> remove => $"ViewRemove:{remove.Key}@{remove.Index}",
            ViewMove<int> move => $"ViewMove:{move.Key}@{move.FromIndex}->{move.ToIndex}",
            ViewUpdate<int> update => $"ViewUpdate:{update.Key}@{update.Index}",
            _ => operation.GetType().Name
        };

    /// <summary>One random chain and its random steps.</summary>
    /// <returns>Each failure, or nothing.</returns>
    private static List<string> Run(int seed)
    {
        Random random = new(Seed: seed);

        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        // The states of the items, which the model reads for the predicate below the window.
        Dictionary<int, ItemState> states = [];
        int nextKey = 0;

        List<Item<ItemIdentity, ItemState>> initial = [];

        for (int count = random.Next(maxValue: 25); count > 0; count--)
        {
            initial.Add(NewItem());
        }

        ReactiveCollection<int, ItemIdentity, ItemState> collection =
            Create(editsStream: editsStreamSink, initial: initial);

        bool changesOrder = random.Next(maxValue: 2) == 0;

        CellSink<KeyOrder<int, ItemIdentity, ItemState>> orderCellSink =
            Cell.CreateSink(Orders[random.Next(maxValue: Orders.Length)]);

        Cell<KeyOrder<int, ItemIdentity, ItemState>> orderCell =
            changesOrder ? orderCellSink : Cell.Constant(orderCellSink.Sample());

        Cell<Func<ItemIdentity, ItemState, bool>> predicateCell =
            Cell.Constant<Func<ItemIdentity, ItemState, bool>>(static (_, state) => state.Score % 4 != 0);

        ReactiveCollection<int, ItemIdentity, ItemState> above =
            random.Next(maxValue: 4) switch
            {
                0 => collection,
                1 => CollectionViewUtility.SortByImpl(upstream: collection, orderCell: orderCell),
                2 => CollectionViewUtility.FilterImpl(
                    upstream: CollectionViewUtility.SortByImpl(upstream: collection, orderCell: orderCell),
                    predicateCell: predicateCell),
                _ => CollectionViewUtility.SortByImpl(
                    upstream: CollectionViewUtility.FilterImpl(upstream: collection, predicateCell: predicateCell),
                    orderCell: orderCell)
            };

        bool changesBounds = random.Next(maxValue: 2) == 0;
        CellSink<int> offsetCellSink = Cell.CreateSink(random.Next(maxValue: 3) == 0 ? 0 : random.Next(maxValue: 6));
        CellSink<int> limitCellSink = Cell.CreateSink(random.Next(maxValue: 12));

        ReactiveCollection<int, ItemIdentity, ItemState> window =
            changesBounds
                ? CollectionViewUtility.SliceImpl(upstream: above, offsetCell: offsetCellSink, limitCell: limitCellSink)
                : offsetCellSink.Sample() == 0
                    ? CollectionViewUtility.TakeImpl(upstream: above, limit: limitCellSink.Sample())
                    : CollectionViewUtility.SliceImpl(
                        upstream: above,
                        offset: offsetCellSink.Sample(),
                        limit: limitCellSink.Sample());

        ReactiveCollection<int, ItemIdentity, ItemState> filterBelow =
            CollectionViewUtility.FilterImpl(
                upstream: window,
                predicateCell: Cell.Constant<Func<ItemIdentity, ItemState, bool>>(static (_, state) =>
                    PassesBelow(state)));

        ReactiveCollection<int, ItemIdentity, ItemState> sortBelow =
            CollectionViewUtility.SortByImpl(
                upstream: window,
                orderCell: Cell.Constant(KeyOrder<int, ItemIdentity, ItemState>.ByKey()));

        List<string> failures = [];

        // The keys that the edit of a step changed, and the keys that it replaced.
        HashSet<int> changed = [];
        HashSet<int> replaced = [];
        int step = 0;

        List<(string Name, ReactiveCollection<int, ItemIdentity, ItemState> View, List<int> Model)> stages =
        [
            ("window", window, TestUtil.Keys(window.KeysCell.Sample())),
            ("filterBelow", filterBelow, TestUtil.Keys(filterBelow.KeysCell.Sample())),
            ("sortBelow", sortBelow, TestUtil.Keys(sortBelow.KeysCell.Sample()))
        ];

        List<IListener> listeners =
        [
            .. stages.Select(stage =>
                stage.View.KeyChangesStream.Listen(change => Apply(name: stage.Name, model: stage.Model, change: change)))
        ];

        try
        {
            for (; step < StepsForEachSeed && failures.Count == 0; step++)
            {
                changed.Clear();
                replaced.Clear();

                int action = random.Next(maxValue: 10);

                try
                {
                    if (action < 7)
                    {
                        editsStreamSink.Send(NewEdit(action));
                    }
                    else
                    {
                        Transaction.RunVoid(() =>
                        {
                            if (action == 9 || random.Next(maxValue: 2) == 0)
                            {
                                editsStreamSink.Send(NewEdit(random.Next(maxValue: 7)));
                            }

                            if (changesBounds && action != 8)
                            {
                                if (random.Next(maxValue: 2) == 0)
                                {
                                    // A scroll moves the offset by at most two keys, and it can move the
                                    // limit by as much. It keeps most keys of the window.
                                    offsetCellSink.Send(offsetCellSink.Sample() + random.Next(maxValue: 5) - 2);

                                    if (random.Next(maxValue: 2) == 0)
                                    {
                                        limitCellSink.Send(limitCellSink.Sample() + random.Next(maxValue: 5) - 2);
                                    }
                                }
                                else
                                {
                                    offsetCellSink.Send(random.Next(maxValue: 7) - 1);
                                    limitCellSink.Send(random.Next(maxValue: 12) - 1);
                                }
                            }

                            if (changesOrder && action != 7)
                            {
                                orderCellSink.Send(Orders[random.Next(maxValue: Orders.Length)]);
                            }
                        });
                    }
                }
                catch (Exception exception)
                {
                    failures.Add($"step {step}: the send threw {exception}");

                    break;
                }

                Compare();
            }
        }
        finally
        {
            foreach (IListener listener in listeners)
            {
                listener.Dispose();
            }
        }

        return failures;

        Item<ItemIdentity, ItemState> NewItem()
        {
            int key = nextKey++;

            Item<ItemIdentity, ItemState> item =
                TestUtil.Item(number: key, name: $"n{key}", score: random.Next(maxValue: 12));

            states[key] = item.State;

            return item;
        }

        // One edit. Each edit with more than one part names each key one time.
        CollectionEdit<int, ItemIdentity, ItemState> NewEdit(int kind)
        {
            List<int> keys = [.. states.Keys];
            CollectionEdit<int, ItemIdentity, ItemState> edit = CollectionEdit<int, ItemIdentity, ItemState>.Empty;
            HashSet<int> named = [];
            int parts = kind == 6 ? 2 + random.Next(maxValue: 3) : 1;

            for (int part = 0; part < parts; part++)
            {
                int partKind = kind == 6 ? random.Next(maxValue: 6) : kind;
                int key = keys.Count == 0 ? -1 : keys[random.Next(maxValue: keys.Count)];

                if (partKind != 0 && (key < 0 || !named.Add(key)))
                {
                    continue;
                }

                switch (partKind)
                {
                    case 0:
                        edit = edit.CombineWith(TestUtil.Add(NewItem()));

                        break;

                    case 1:
                        states.Remove(key);
                        edit = edit.CombineWith(TestUtil.Remove(key));

                        break;

                    case 2:
                    case 3:
                    {
                        int score = random.Next(maxValue: 12);
                        states[key] = states[key] with { Score = score };
                        changed.Add(key);
                        edit = edit.CombineWith(TestUtil.Score(key: key, score: score));

                        break;
                    }

                    case 4:
                    {
                        string name = $"s{step}k{key}";
                        states[key] = states[key] with { Name = name };
                        changed.Add(key);

                        edit = edit.CombineWith(
                            CollectionEdit<int, ItemIdentity, ItemState>.Update(
                                key: key,
                                transform: state => state with { Name = name }));

                        break;
                    }

                    default:
                    {
                        Item<ItemIdentity, ItemState> item =
                            TestUtil.Item(number: key, name: $"r{step}", score: random.Next(maxValue: 12));

                        states[key] = item.State;
                        changed.Add(key);
                        replaced.Add(key);
                        edit = edit.CombineWith(TestUtil.Remove(key)).CombineWith(TestUtil.Add(item));

                        break;
                    }
                }
            }

            return edit;
        }

        void Apply(string name, List<int> model, CollectionViewChange<int, ItemIdentity, ItemState> change)
        {
            // The listener runs in the send of the current step, thus it must read the step that the loop has
            // now.
            // ReSharper disable once AccessToModifiedClosure - The report names the step of the send.
            int current = step;

            List<int> after = TestUtil.Keys(change.Keys);

            if (change.IsReset)
            {
                model.Clear();
                model.AddRange(after);

                return;
            }

            HashSet<int> before = [.. model];
            Dictionary<int, List<ViewOperation<int>>> byKey = [];

            foreach (ViewOperation<int> operation in change.Operations)
            {
                if (!byKey.TryGetValue(key: operation.Key, value: out List<ViewOperation<int>>? named))
                {
                    byKey[operation.Key] = named = [];
                }

                named.Add(operation);

                if (!ApplyOne(model: model, operation: operation))
                {
                    failures.Add(
                        $"step {current}, {name}: {Describe(operation)} does not apply to "
                        + $"[{string.Join(separator: ", ", values: model)}]");

                    return;
                }
            }

            if (!model.SequenceEqual(after))
            {
                failures.Add(
                    $"step {current}, {name}: the operations give [{string.Join(separator: ", ", values: model)}] "
                    + $"and the keys are [{string.Join(separator: ", ", values: after)}]");
            }

            HashSet<int> stays = [.. after.Where(before.Contains)];

            // ReSharper disable once UseDeconstruction - .NET Framework has no Deconstruct for KeyValuePair.
            foreach (KeyValuePair<int, List<ViewOperation<int>>> pair in byKey)
            {
                int key = pair.Key;
                List<ViewOperation<int>> named = pair.Value;

                bool replacement =
                    named.Count == 2 && named[0] is ViewRemove<int> && named[1] is ViewInsert<int> && replaced.Contains(key);

                if (named.Count > 1 && !replacement)
                {
                    failures.Add(
                        $"step {current}, {name}: key {key} has "
                        + string.Join(separator: ", ", values: named.Select(Describe)));
                }

                if (stays.Contains(key) && !changed.Contains(key))
                {
                    failures.Add($"step {current}, {name}: key {key} only shifts and has {Describe(named[0])}");
                }
            }

            failures.AddRange(
                stays
                    .Where(key => changed.Contains(key) && !byKey.ContainsKey(key))
                    .Select(key => $"step {current}, {name}: key {key} changed, stays, and has no operation"));
        }

        // The stages against their models, and each stage against the stage above it.
        void Compare()
        {
            foreach ((string name, ReactiveCollection<int, ItemIdentity, ItemState> view, List<int> model) in stages)
            {
                List<int> keys = TestUtil.Keys(view.KeysCell.Sample());

                if (!keys.SequenceEqual(model))
                {
                    failures.Add(
                        $"step {step}, {name}: the model is [{string.Join(separator: ", ", values: model)}] "
                        + $"and the keys are [{string.Join(separator: ", ", values: keys)}]");
                }
            }

            int offset = changesBounds ? Math.Max(val1: offsetCellSink.Sample(), val2: 0) : offsetCellSink.Sample();
            int limit = changesBounds ? Math.Max(val1: limitCellSink.Sample(), val2: 0) : limitCellSink.Sample();
            List<int> windowKeys = TestUtil.Keys(window.KeysCell.Sample());
            List<int> expected = [.. above.KeysCell.Sample().Skip(offset).Take(limit)];

            if (!windowKeys.SequenceEqual(expected))
            {
                failures.Add(
                    $"step {step}: the window is [{string.Join(separator: ", ", values: windowKeys)}] "
                    + $"and the keys above give [{string.Join(separator: ", ", values: expected)}]");
            }

            List<int> filtered = [.. windowKeys.Where(key => PassesBelow(states[key]))];

            if (!TestUtil.Keys(filterBelow.KeysCell.Sample()).SequenceEqual(filtered))
            {
                failures.Add($"step {step}: the filter below does not hold the keys of the window that pass");
            }

            if (!TestUtil.Keys(sortBelow.KeysCell.Sample()).SequenceEqual(windowKeys.OrderBy(static key => key)))
            {
                failures.Add($"step {step}: the sort below does not hold the keys of the window");
            }
        }
    }

    /// <summary>Applies one operation to a list, and reports false when its index is not correct.</summary>
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the class, which each caller gives.
    private static bool ApplyOne(List<int> model, ViewOperation<int> operation)
    {
        switch (operation)
        {
            case ViewInsert<int> { Index: >= 0 } insert when insert.Index <= model.Count:
                model.Insert(index: insert.Index, item: insert.Key);

                return true;

            case ViewRemove<int> remove when At(index: remove.Index, key: remove.Key):
                model.RemoveAt(remove.Index);

                return true;

            case ViewMove<int> move when At(index: move.FromIndex, key: move.Key):
                model.RemoveAt(move.FromIndex);

                if (move.ToIndex < 0 || move.ToIndex > model.Count)
                {
                    return false;
                }

                model.Insert(index: move.ToIndex, item: move.Key);

                return true;

            case ViewUpdate<int> update:
                return At(index: update.Index, key: update.Key);

            default:
                return false;
        }

        bool At(int index, int key) => index >= 0 && index < model.Count && model[index] == key;
    }
}
