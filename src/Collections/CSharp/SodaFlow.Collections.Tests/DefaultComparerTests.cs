using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     Covers an order whose caller gives no comparer. A string compares by
///     ordinal, and not by the culture of the thread. Thus, a sorted view has one
///     order on each thread.
/// </summary>
public sealed class DefaultComparerTests
{
    // In ordinal order an uppercase letter comes before each lowercase letter. In the order of a
    // culture, "a" and "b" come before "C".
    private static readonly string[] Names = ["b", "C", "a"];

    // Letters that the Swedish order puts after "z", and the English order puts near "a" and "o".
    private static readonly string[] Letters = ["a", "å", "ä", "o", "ö", "z", "A", "Å", "Ä", "O"];

    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);

    [Test]
    public async Task ASortWithNoComparerOrdersAStringByOrdinal()
    {
        ReactiveCollection<int, ItemIdentity, ItemState> collection = ByNumber();

        List<int> ascending = Keys(collection.SortBy(static (_, state) => state.Name));
        List<int> descending = Keys(collection.SortByDescending(static (_, state) => state.Name));
        List<int> byIdentity = Keys(collection.SortByIdentity(static identity => identity.Code));

        List<int> byOrder = Keys(
            collection.SortBy(KeyOrder<int, ItemIdentity, ItemState>.By(static (_, state) => state.Name)));

        await Assert.That(ascending).IsEquivalentTo(expected: [2, 3, 1], ordering: CollectionOrdering.Matching);
        await Assert.That(descending).IsEquivalentTo(expected: [1, 3, 2], ordering: CollectionOrdering.Matching);
        await Assert.That(byIdentity).IsEquivalentTo(expected: [2, 3, 1], ordering: CollectionOrdering.Matching);
        await Assert.That(byOrder).IsEquivalentTo(expected: [2, 3, 1], ordering: CollectionOrdering.Matching);
    }

    // An order by key with no comparer compares a string key by ordinal also. An order by a value
    // compares no two keys: see ArrivalTieBreakTests.
    [Test]
    public async Task AStringKeyWithNoComparerComparesByOrdinal()
    {
        ReactiveCollection<string, ItemIdentity, ItemState> collection = ByCode();

        List<string> byKey = [.. collection.SortByKey().KeysCell.Sample()];
        List<string> byKeyDescending = [.. collection.SortByKeyDescending().KeysCell.Sample()];
        List<string> byOrder = [.. collection.SortBy(KeyOrder<string, ItemIdentity, ItemState>.ByKey()).KeysCell.Sample()];

        await Assert.That(byKey).IsEquivalentTo(expected: ["C", "a", "b"], ordering: CollectionOrdering.Matching);

        await Assert.That(byKeyDescending)
            .IsEquivalentTo(expected: ["b", "a", "C"], ordering: CollectionOrdering.Matching);

        await Assert.That(byOrder).IsEquivalentTo(expected: ["C", "a", "b"], ordering: CollectionOrdering.Matching);
    }

    // A thread with the English culture builds the view, and a thread with the Swedish culture
    // renames each item. The two cultures do not agree on the order of the names. Before, the
    // second thread searched the tree of the view with a different order. An edit then failed, or
    // put its key in the view a second time.
    [Test]
    public async Task ASortWithNoComparerHasOneOrderOnThreadsWithDifferentCultures()
    {
        StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        Item<ItemIdentity, ItemState>[] items =
        [
            .. Enumerable.Range(start: 0, count: 2 * Letters.Length)
                .Select(static index => TestUtil.Item(number: index, name: Name(index), score: 0))
        ];

        ReactiveCollection<int, ItemIdentity, ItemState>? view = null;
        IListener? listener = null;
        List<Exception> failures = [];

        Thread builder = WithCulture(
            name: "en-US",
            action: () =>
            {
                view = ReactiveCollection<int, ItemIdentity, ItemState>
                    .Create(keySelector: TestUtil.KeyOf, initialItems: items, editsStreamSink)
                    .SortBy(static (_, state) => state.Name);

                listener = view.KeyChangesStream.Listen(static _ => { });
            });

        builder.Start();
        bool built = builder.Join(Watchdog);

        Thread editor = WithCulture(
            name: "sv-SE",
            action: () =>
            {
                for (int index = 0; index < items.Length; index++)
                {
                    try
                    {
                        editsStreamSink.Send(TestUtil.Rename(key: index, name: Name(index + 3)));
                    }
                    catch (InvalidOperationException e)
                    {
                        failures.Add(e);
                    }
                }
            });

        editor.Start();
        bool edited = editor.Join(Watchdog);

        List<int> keys = view is null ? [] : Keys(view);
        listener?.Dispose();

        List<int> expected =
        [
            .. Enumerable.Range(start: 0, count: items.Length)
                .OrderBy(keySelector: static index => Name(index + 3), comparer: StringComparer.Ordinal)
                .ThenBy(static index => index)
        ];

        await Assert.That(built).IsTrue();
        await Assert.That(edited).IsTrue();
        await Assert.That(failures).IsEmpty();
        await Assert.That(keys).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    private static ReactiveCollection<int, ItemIdentity, ItemState> ByNumber() =>
        ReactiveCollection<int, ItemIdentity, ItemState>.Create(
            keySelector: TestUtil.KeyOf,
            initialItems: [.. Names.Select(static (name, index) => Named(number: index + 1, name: name))],
            Stream.Never<CollectionEdit<int, ItemIdentity, ItemState>>());

    private static ReactiveCollection<string, ItemIdentity, ItemState> ByCode() =>
        ReactiveCollection<string, ItemIdentity, ItemState>.Create(
            keySelector: static identity => identity.Code,
            initialItems: [.. Names.Select(static (name, index) => Named(number: index + 1, name: name))],
            Stream.Never<CollectionEdit<string, ItemIdentity, ItemState>>());

    // The name is also the code, thus one item serves an order by the state, by the identity, and
    // by the key.
    private static Item<ItemIdentity, ItemState> Named(int number, string name) =>
        new(identity: new ItemIdentity(Number: number, Code: name), state: new ItemState(Name: name, Score: 0));

    private static List<int> Keys(ReactiveCollection<int, ItemIdentity, ItemState> view) =>
        TestUtil.Keys(view.KeysCell.Sample());

    // Twenty names: each letter two times, with a digit after it.
    private static string Name(int index) => Letters[index % Letters.Length] + index / Letters.Length % 2;

    private static Thread WithCulture(string name, Action action) =>
        new(() =>
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(name);
            action();
        }) { IsBackground = true };
}
