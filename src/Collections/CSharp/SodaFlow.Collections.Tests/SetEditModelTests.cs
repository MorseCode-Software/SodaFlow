using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     Random edits of Set, SetAll, Add, Remove, and Update against a model, which
///     is a dictionary and a list of the keys in the sequence of their arrival. The
///     model finds the same identity and the same state by reference, as the store
///     does, or the same identity by value for an edit with a comparer of the
///     identities. A filter and a sort below the root follow the model also.
/// </summary>
public sealed class SetEditModelTests
{
    private const int Seeds = 300;

    private const int Steps = 40;

    private const int KeySpace = 10;

    [Test]
    public async Task RandomEditsAgreeWithAModel()
    {
        List<string> failures = [];

        for (int seed = 0; seed < Seeds; seed++)
        {
            string? failure = new Run(seed).Check();

            if (failure != null)
            {
                failures.Add(failure);
            }
        }

        await Assert.That(failures).IsEmpty();
    }

    private sealed class Run
    {
        private const string NoThrow = "conflict that did not throw";

        private readonly Random random;

        private readonly int seed;

        private readonly Dictionary<int, Item<ItemIdentity, ItemState>> items = [];

        private readonly List<int> order = [];

        private readonly StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> firstStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        private readonly StreamSink<CollectionEdit<int, ItemIdentity, ItemState>> secondStreamSink =
            Stream.CreateSink<CollectionEdit<int, ItemIdentity, ItemState>>();

        private int next;

        public Run(int seed)
        {
            this.seed = seed;
            this.random = new Random(seed);
        }

        public string? Check()
        {
            foreach (int key in Enumerable.Range(start: 0, count: KeySpace).Where(_ => this.random.Next(2) == 0))
            {
                this.Arrive(this.NewItem(key));
            }

            ReactiveCollection<int, ItemIdentity, ItemState> collection =
                ReactiveCollection<int, ItemIdentity, ItemState>.Create(
                    keySelector: TestUtil.KeyOf,
                    initialItems: [.. this.order.Select(key => this.items[key])],
                    this.firstStreamSink,
                    this.secondStreamSink);

            ReactiveCollection<int, ItemIdentity, ItemState> filtered = collection.Filter(static (_, state) => state.Score % 2 == 0);
            ReactiveCollection<int, ItemIdentity, ItemState> sorted = filtered.SortBy(static (_, state) => state.Score);
            Cell<int> totalCell = collection.Fold(select: static (_, state) => state.Score, zero: 0, add: static (a, b) => a + b, subtract: static (a, b) => a - b);
            IListener sortedListener = sorted.KeysCell.Listen(static _ => { });
            IListener totalListener = totalCell.Listen(static _ => { });

            try
            {
                for (int step = 0; step < Steps; step++)
                {
                    string operation = this.Step();

                    string? failure =
                        operation == NoThrow
                            ? "no exception"
                            : this.Compare(collection: collection, sorted: sorted, totalCell: totalCell);

                    if (failure != null)
                    {
                        return $"seed {this.seed}, step {step}, {operation}: {failure}";
                    }
                }

                return null;
            }
            finally
            {
                sortedListener.Dispose();
                totalListener.Dispose();
            }
        }

        private Item<ItemIdentity, ItemState> NewItem(int key) =>
            new(identity: new ItemIdentity(Number: key, Code: $"C{key}"), state: this.NewState());

        private ItemState NewState() => new(Name: $"n{this.next++}", Score: this.random.Next(6));

        private int RandomKey() => this.random.Next(KeySpace);

        private int? RandomPresentKey() =>
            this.order.Count == 0 ? null : this.order[this.random.Next(this.order.Count)];

        private int? RandomAbsentKey()
        {
            List<int> absent = [.. Enumerable.Range(start: 0, count: KeySpace).Where(key => !this.items.ContainsKey(key))];

            return absent.Count == 0 ? null : absent[this.random.Next(absent.Count)];
        }

        // An item for a Set of the key: a new key, the same item, a new state, a state that is equal
        // and a new instance, or a new identity that is equal and a new instance.
        private Item<ItemIdentity, ItemState> SetItemFor(int key)
        {
            if (!this.items.TryGetValue(key: key, value: out Item<ItemIdentity, ItemState>? item))
            {
                return this.NewItem(key);
            }

            return this.random.Next(5) switch
            {
                0 => new Item<ItemIdentity, ItemState>(identity: item.Identity, state: item.State),
                1 => new Item<ItemIdentity, ItemState>(identity: item.Identity, state: item.State with { }),
                2 => new Item<ItemIdentity, ItemState>(identity: item.Identity with { }, state: item.State),
                _ => new Item<ItemIdentity, ItemState>(identity: item.Identity, state: this.NewState())
            };
        }

        private List<Item<ItemIdentity, ItemState>> SetItemsFor(IEnumerable<int> keys) => [.. keys.Distinct().Select(this.SetItemFor)];

        private void Arrive(Item<ItemIdentity, ItemState> item)
        {
            int key = item.Identity.Number;
            this.order.Remove(key);
            this.order.Add(key);
            this.items[key] = item;
        }

        private void ModelRemove(int key)
        {
            if (this.items.Remove(key))
            {
                this.order.Remove(key);
            }
        }

        // With byValue, the edit has a comparer of the identities that compares their values. An
        // identity that is equal by value is then the same, and the model keeps the stored one.
        private void ModelSet(Item<ItemIdentity, ItemState> item, bool byValue = false)
        {
            int key = item.Identity.Number;

            if (!this.items.TryGetValue(key: key, value: out Item<ItemIdentity, ItemState>? current)
                || !(byValue ? current.Identity.Equals(item.Identity) : ReferenceEquals(objA: current.Identity, objB: item.Identity)))
            {
                this.Arrive(item);
            }
            else if (!ReferenceEquals(objA: current.State, objB: item.State))
            {
                this.items[key] = new Item<ItemIdentity, ItemState>(identity: current.Identity, state: item.State);
            }
        }

        private void ModelSetAll(IReadOnlyCollection<Item<ItemIdentity, ItemState>> setItems, bool byValue = false)
        {
            foreach (Item<ItemIdentity, ItemState> item in setItems)
            {
                this.ModelSet(item: item, byValue: byValue);
            }

            HashSet<int> named = [.. setItems.Select(static item => item.Identity.Number)];

            foreach (int key in this.order.Where(key => !named.Contains(key)).ToList())
            {
                this.ModelRemove(key);
            }
        }

        private string Step()
        {
            switch (this.random.Next(8))
            {
                case 0:
                {
                    List<Item<ItemIdentity, ItemState>> setItems = this.SetItemsFor(Enumerable.Range(start: 0, count: 1 + this.random.Next(3)).Select(_ => this.RandomKey()));
                    this.firstStreamSink.Send(CollectionEdit<int, ItemIdentity, ItemState>.Set([.. setItems]));
                    setItems.ForEach(item => this.ModelSet(item));

                    return "Set";
                }
                case 1:
                {
                    List<Item<ItemIdentity, ItemState>> setItems = this.SetItemsFor(Enumerable.Range(start: 0, count: 1 + this.random.Next(3)).Select(_ => this.RandomKey()));
                    this.firstStreamSink.Send(CollectionEdit<int, ItemIdentity, ItemState>.Set(EqualityComparer<ItemIdentity>.Default, [.. setItems]));
                    setItems.ForEach(item => this.ModelSet(item: item, byValue: true));

                    return "Set with a comparer";
                }
                case 2:
                {
                    bool byValue = this.random.Next(2) == 0;
                    List<Item<ItemIdentity, ItemState>> setItems = this.SetItemsFor(Enumerable.Range(start: 0, count: this.random.Next(KeySpace)).Select(_ => this.RandomKey()));

                    this.secondStreamSink.Send(
                        byValue
                            ? CollectionEdit<int, ItemIdentity, ItemState>.SetAll(identityComparer: EqualityComparer<ItemIdentity>.Default, items: setItems)
                            : CollectionEdit<int, ItemIdentity, ItemState>.SetAll(setItems));

                    this.ModelSetAll(setItems: setItems, byValue: byValue);

                    return byValue ? "SetAll with a comparer" : "SetAll";
                }
                case 3:
                {
                    if (this.RandomAbsentKey() is not { } key)
                    {
                        return "no Add";
                    }

                    Item<ItemIdentity, ItemState> item = this.NewItem(key);
                    this.firstStreamSink.Send(TestUtil.Add(item));
                    this.Arrive(item);

                    return "Add";
                }
                case 4:
                {
                    int key = this.RandomKey();
                    this.secondStreamSink.Send(TestUtil.Remove(key));
                    this.ModelRemove(key);

                    return "Remove";
                }
                case 5:
                {
                    if (this.RandomPresentKey() is not { } key)
                    {
                        return "no Update";
                    }

                    ItemState state = this.NewState();
                    this.firstStreamSink.Send(CollectionEdit<int, ItemIdentity, ItemState>.Update(key: key, transform: _ => state));
                    this.items[key] = new Item<ItemIdentity, ItemState>(identity: this.items[key].Identity, state: state);

                    return "Update";
                }
                case 6:
                    return this.TwoStreams();
                default:
                    return this.Conflict();
            }
        }

        // A Set or a SetAll on the first stream and a different edit on the second stream, in one
        // transaction, with no key that the two edits both name.
        private string TwoStreams()
        {
            if (this.random.Next(2) == 0)
            {
                int setKey = this.RandomKey();
                Item<ItemIdentity, ItemState> setItem = this.SetItemFor(setKey);
                int? otherKey = this.RandomAbsentKey();

                if (otherKey == null || otherKey == setKey)
                {
                    return "no Set and Add";
                }

                Item<ItemIdentity, ItemState> newItem = this.NewItem(otherKey.Value);

                Transaction.RunVoid(() =>
                {
                    this.firstStreamSink.Send(CollectionEdit<int, ItemIdentity, ItemState>.Set(setItem));
                    this.secondStreamSink.Send(TestUtil.Add(newItem));
                });

                this.ModelSet(setItem);
                this.Arrive(newItem);

                return "Set and Add";
            }

            // A SetAll of the keys that are there, but one. A different edit removes that one, or an
            // add of a new key comes with the SetAll.
            List<int> keys = [.. this.order];
            int? removedKey = keys.Count == 0 ? null : keys[this.random.Next(keys.Count)];

            List<Item<ItemIdentity, ItemState>> setItems =
                this.SetItemsFor(keys.Where(key => key != removedKey).Where(_ => this.random.Next(4) != 0));

            int? addedKey = this.RandomAbsentKey();
            CollectionEdit<int, ItemIdentity, ItemState> other;
            Item<ItemIdentity, ItemState>? addItem = null;

            if (addedKey != null && this.random.Next(2) == 0)
            {
                addItem = this.NewItem(addedKey.Value);
                other = TestUtil.Add(addItem);
            }
            else if (removedKey != null)
            {
                other = TestUtil.Remove(removedKey.Value);
            }
            else
            {
                return "no SetAll and a different edit";
            }

            Transaction.RunVoid(() =>
            {
                this.firstStreamSink.Send(CollectionEdit<int, ItemIdentity, ItemState>.SetAll(setItems));
                this.secondStreamSink.Send(other);
            });

            this.ModelSetAll(setItems);

            if (addItem != null)
            {
                this.Arrive(addItem);
            }

            return addItem != null ? "SetAll and Add" : "SetAll and Remove";
        }

        // A Set of a key that is there and a different edit of the same key in one transaction. The
        // transaction throws, and the model does not change.
        private string Conflict()
        {
            if (this.RandomPresentKey() is not { } key)
            {
                return "no conflict";
            }

            CollectionEdit<int, ItemIdentity, ItemState> other =
                this.random.Next(4) switch
                {
                    0 => TestUtil.Remove(key),
                    1 => TestUtil.Score(key: key, score: 1),
                    2 => CollectionEdit<int, ItemIdentity, ItemState>.Set(this.SetItemFor(key)),
                    _ => CollectionEdit<int, ItemIdentity, ItemState>.SetAll([this.SetItemFor(key)])
                };

            try
            {
                Transaction.RunVoid(() =>
                {
                    this.firstStreamSink.Send(CollectionEdit<int, ItemIdentity, ItemState>.Set(this.SetItemFor(key)));
                    this.secondStreamSink.Send(other);
                });
            }
            catch (InvalidOperationException)
            {
                return "conflict";
            }

            return NoThrow;
        }

        private string? Compare(
            ReactiveCollection<int, ItemIdentity, ItemState> collection,
            ReactiveCollection<int, ItemIdentity, ItemState> sorted,
            Cell<int> totalCell)
        {
            CollectionSnapshot<int, ItemIdentity, ItemState> snapshot = collection.SnapshotCell.Sample();
            List<int> keys = TestUtil.Keys(collection.KeysCell.Sample());

            if (!keys.SequenceEqual(this.order))
            {
                return $"keys [{string.Join(separator: ", ", values: keys)}], model [{string.Join(separator: ", ", values: this.order)}]";
            }

            if (snapshot.Count != this.items.Count || snapshot.States.Count != this.items.Count || collection.ShapeCell.Sample().Count != this.items.Count)
            {
                return "count";
            }

            foreach (KeyValuePair<int, Item<ItemIdentity, ItemState>> pair in this.items)
            {
                if (!snapshot.TryGetItem(key: pair.Key, item: out Item<ItemIdentity, ItemState>? item)
                    || !ReferenceEquals(objA: item.Identity, objB: pair.Value.Identity)
                    || !ReferenceEquals(objA: item.State, objB: pair.Value.State)
                    || !ReferenceEquals(objA: collection.ShapeCell.Sample()[pair.Key], objB: pair.Value.Identity))
                {
                    return $"item {pair.Key}";
                }
            }

            List<int> expectedSorted =
            [
                .. this.order
                    .Where(key => this.items[key].State.Score % 2 == 0)
                    .OrderBy(key => this.items[key].State.Score)
            ];

            List<int> sortedKeys = TestUtil.Keys(sorted.KeysCell.Sample());

            if (!sortedKeys.SequenceEqual(expectedSorted))
            {
                return $"sorted [{string.Join(separator: ", ", values: sortedKeys)}], model [{string.Join(separator: ", ", values: expectedSorted)}]";
            }

            int total = this.items.Values.Sum(static item => item.State.Score);

            return totalCell.Sample() != total ? $"total {totalCell.Sample()}, model {total}" : null;
        }
    }
}
